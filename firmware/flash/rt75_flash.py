"""Flash-and-restore tool for the YUNZII RT75 PRO (device 2865, firmware 0x0511). USB cable only, Windows only.

  python rt75_flash.py check      look only: validates both firmware files and reports what is plugged in
  python rt75_flash.py install    write the custom firmware, test it, and put the official one back if it fails
  python rt75_flash.py restore    write YUNZII's official firmware

Only the two firmware files whose SHA-256 is listed below are ever written. Nothing to install: standard library only.
"""
import ctypes
import hashlib
import pathlib
import queue
import subprocess
import sys
import threading
import time
from ctypes import wintypes

HERE = pathlib.Path(__file__).resolve().parent
IMAGES = {
    "official": (HERE.parents[1] / "RT75PRO_official_251211.bin",
                 "0F4073EC9EB271F5511DD958DE1AAB7D76E55C60B550E1AEC4513E3DD81D7C78"),
    "custom": (HERE.parent / "RT75PRO_custom_v6.bin",
               "F2F31BEA07CBDB14674C8798500DF8F53B0E6DD14339A613D0488CFD962E542A"),
}
VID, NORMAL, UPDATE = 0x3151, 0x5030, 0x502A
DEVICE_ID, VERSION = 2865, 0x0511
APP, LIMIT, CHUNK = 0x5000, 0x28000, 64     # file offset of the program, where settings begin, transfer size
PACE = 0.008                                # pause per chunk; the keyboard needs about 3 ms to store one
BUSY_PROGRAMS = ("openrgb.exe", "iot_driver.exe", "iot-driver.exe", "ry_upgrade.exe")


class Problem(Exception):
    """Something the user has to know about; nothing is retried behind their back."""


class Firmware:
    def __init__(self, kind):
        path, sha = IMAGES[kind]
        try:
            image = path.read_bytes()
        except OSError as e:
            raise Problem(f"Cannot read {path.name}: {e}")
        if hashlib.sha256(image).hexdigest().upper() != sha:
            raise Problem(f"{path.name} is not the file this tool was tested with. Nothing was sent to the keyboard.")
        if image[APP:APP + 14] != b"AT32F405 8KMKB" or not APP < len(image) <= LIMIT:
            raise Problem(f"{path.name} does not look like RT75 PRO firmware.")
        self.kind, self.name = kind, path.name
        app = image[APP:]
        app += b"\xFF" * (-len(app) % CHUNK)
        self.chunks = [app[i:i + CHUNK] for i in range(0, len(app), CHUNK)]
        self.sum = sum(app) & 0xFFFFFF
        count = len(self.chunks).to_bytes(2, "little")
        self.begin = (b"\xBA\xC0" + count + len(app).to_bytes(3, "little")).ljust(64, b"\0")
        # The bytes after the checksum are ignored by the keyboard. They are chosen so that this packet, if it were ever
        # mistaken for firmware data after a lost chunk, could not make the byte sum come out right.
        sums = {sum(c) for c in self.chunks}
        head = b"\xBA\xC2" + count + self.sum.to_bytes(3, "little")
        self.end = next(p for p in (head + bytes([f]) * 57 for f in range(1, 256)) if sum(p) not in sums)


def vendor(*head):
    """YUNZII command: 64 bytes, the first eight add up to 0xFF."""
    p = bytearray(64)
    p[:len(head)] = bytes(head)
    p[7] = 0xFF - (sum(p[:7]) & 0xFF)
    return bytes(p)


IDENTIFY = vendor(0x8F)
PREPARE, ENTER_UPDATE = vendor(0xC5, 0x3A), vendor(0x7F, 0x55, 0xAA, 0x55, 0xAA)


class Keyboard:
    """Everything the tool does with the keyboard. `io` provides list/open/sleep/now, `ui` provides say/progress/ask."""

    def __init__(self, io, ui):
        self.io, self.ui = io, ui

    # ---- finding it
    def find(self, pid, page=None):
        hits = [d for d in self.io.list() if d["pid"] == pid and (
            d["page"] == page if page else d["page"] >= 0xFF00 and d["feature"] == 65)]
        if len(hits) > 1:
            raise Problem("More than one matching keyboard is connected. Unplug the other one.")
        return hits[0] if hits else None

    def state(self):
        if self.find(UPDATE):
            return "update"
        return "normal" if self.find(NORMAL) else None

    def wait_for(self, states, seconds):
        end = self.io.now() + seconds
        while self.io.now() < end:
            s = self.state()
            if s in states:
                self.io.sleep(1)            # let Windows finish setting it up
                if self.state() == s:
                    return s
            self.io.sleep(0.25)
        return None

    def feature(self, pid, *packets, read=True, gap=0.1):
        d = self.find(pid)
        if not d:
            raise OSError("keyboard is gone")
        h = self.io.open(d)
        try:
            for p in packets:
                h.set_feature(p)
                self.io.sleep(gap)
            return h.get_feature() if read else None
        finally:
            h.close()

    def identify(self):
        for _ in range(5):
            r = self.feature(NORMAL, IDENTIFY)
            if r[0] == 0x8F:
                return int.from_bytes(r[1:5], "little"), int.from_bytes(r[7:9], "little")
        raise Problem("The keyboard does not answer YUNZII's identify command.")

    # ---- normal <-> update mode
    def enter_update(self):
        self.ui.say("Switching the keyboard to update mode. Its keys stop working now.")
        try:
            self.feature(NORMAL, PREPARE, ENTER_UPDATE, read=False)
        except OSError:
            pass                            # it may vanish while the command is still being acknowledged
        if self.wait_for({"update"}, 30) != "update":
            raise Problem("The keyboard did not switch to update mode. If it still types, nothing has changed. "
                          "If not, unplug it, switch it off for 10 seconds, plug it in and run the restore.")

    def transfer_once(self, fw):
        h = self.io.open(self.find(UPDATE) or {})
        try:
            h.set_feature(b"\xBA\xFF".ljust(64, b"\0"))
            self.io.sleep(0.05)
            if h.get_feature()[:2] != b"\xAB\xFF":
                return "the keyboard is still busy with an earlier transfer"
            h.set_feature(fw.begin)
            self.io.sleep(0.05)
            if h.get_feature()[:4] != b"\xAB\xC0" + fw.begin[2:4]:
                return "the transfer was not accepted"
            for i, c in enumerate(fw.chunks, 1):
                h.set_feature(c)
                self.io.sleep(PACE)
                self.ui.progress(i, len(fw.chunks))
            self.io.sleep(0.1)
            return self.finish(h, fw)
        finally:
            h.close()

    def finish(self, h, fw):
        h.set_feature(fw.end)
        self.io.sleep(0.1)
        r = h.get_feature()
        if r[:2] != b"\xAB\xC2":
            return "the keyboard did not receive everything"
        if r[4] != 0x55 or int.from_bytes(r[5:8], "little") != fw.sum:
            return "the keyboard reports a checksum or storage error"
        return None

    def reset_transfer(self, fw):
        """After a failed attempt: get the keyboard to restart update mode, which also erases the partial program.

        Returns True if it turns out that only an answer was lost and the keyboard has accepted the firmware after all.
        """
        self.io.sleep(10)                   # it gives up by itself after about 4 s of silence
        try:
            d = self.find(UPDATE)
            if d:
                h = self.io.open(d)
                try:                        # on a restarted or incomplete transfer this is refused and restarts it
                    if self.finish(h, fw) is None:
                        return True
                finally:
                    h.close()
        except OSError:
            pass
        # It only ever leaves update mode by itself after accepting a complete firmware.
        return self.wait_for({"update", "normal"}, 30) == "normal"

    def write(self, fw):
        """Write a firmware, starting in update mode. Returns once the keyboard has accepted all of it."""
        for attempt in range(1, 5):
            if self.wait_for({"update"}, 30) != "update":
                raise Problem("The keyboard is not in update mode any more. Unplug it, plug it in and run the restore.")
            self.ui.say(f"Writing {fw.name}. Do not unplug the keyboard.")
            try:
                error = self.transfer_once(fw)
            except OSError as e:
                error = f"the connection dropped ({e})"
            if not error:
                self.ui.say("All data received and verified by the keyboard.")
                return
            self.ui.say(f"Attempt {attempt}: {error}. Checking what the keyboard has stored.")
            if self.reset_transfer(fw):
                self.ui.say("The keyboard had received and verified everything after all.")
                return
            self.ui.say("The firmware is incomplete. The keyboard is still in update mode, so it is sent again.")
        raise Problem("Writing failed four times. The keyboard is still in update mode and can be tried again: use "
                      "another USB port or cable, then run the restore.")

    # ---- the live colour interface
    def ask(self, h, *head, tries=3):
        p = bytes(head).ljust(32, b"\0")
        for _ in range(tries):
            h.write(p)
            for _ in range(8):
                r = h.read(1.0)
                if r is None:
                    break
                if r[:1] == p[:1] and (p[0] != 0x7E or r[4] == p[4]) or p[0] == 0xFE:
                    return r
        raise Problem("The live colour interface does not answer.")

    def trial(self, h, op):
        return self.ask(h, 0x7E, *b"TRY", op)[5]

    def paint(self, h, hue):
        for first in range(0, 81, 9):
            self.ask(h, 7, 0x42, first, 0, 9, *[hue, 255, 255] * 9)

    def test_new_firmware(self):
        """Runs during the trial. True only if everything works and the user confirms it."""
        if self.wait_for({"normal", "update"}, 60) != "normal":
            self.ui.say("The new firmware did not start properly.")
            return False
        d = self.find(NORMAL, 0xFF60)
        for _ in range(40):
            if d:
                break
            self.io.sleep(0.25)
            d = self.find(NORMAL, 0xFF60)
        if not d:
            self.ui.say("The live colour interface did not appear.")
            return False
        h = self.io.open(d)
        try:
            if self.trial(h, 1) != 1:
                self.ui.say("The new firmware is not in its trial state.")
                return False
            if self.identify() != (DEVICE_ID, VERSION):
                self.ui.say("The keyboard identifies itself wrongly.")
                return False
            if (self.ask(h, 1)[2:4] != b"\x09\0" or self.ask(h, 0xFE, 0)[12] != 1
                    or self.ask(h, 8, 0x43)[2:4] != b"\x51\0"):
                self.ui.say("The live colour interface gives wrong answers.")
                return False
            self.trial(h, 1)
            self.ask(h, 7, 0x41, 1, 0)
            self.ui.say("USB checks passed. Watch the keys: they should turn red, then green, then blue.")
            for hue in (0, 85, 171):
                self.paint(h, hue)
                self.io.sleep(2)
            keep_alive = lambda: self.trial(h, 1)
            if not self.ui.ask("If all keys changed colour, type  ok  on the RT75 itself and press Enter. "
                               "Anything else, or no answer for 2 minutes, puts the official firmware back: ",
                               "ok", 120, keep_alive):
                return False
            for _ in range(20):
                answer = self.trial(h, 2)
                if answer == 2:
                    return True
                self.io.sleep(0.25)
            self.ui.say("The keyboard could not store the confirmation.")
            return False
        except (OSError, Problem) as e:
            self.ui.say(f"Test failed: {e}")
            return False
        finally:
            h.close()

    def confirmed_after_restart(self):
        """The keyboard restarts itself about a second after confirming (26 s at most)."""
        self.ui.say("Confirmed. The keyboard restarts once more.")
        self.io.sleep(4)
        for _ in range(60):
            try:
                d = self.find(NORMAL, 0xFF60)
                if self.state() == "update":
                    return False
                if d:
                    h = self.io.open(d)
                    try:
                        if self.trial(h, 0) == 2:
                            return True
                    finally:
                        h.close()
            except (OSError, Problem):
                pass
            self.io.sleep(1)
        return False

    # ---- whole jobs
    def ready(self):
        """The keyboard's state, refusing anything that is not a known RT75 PRO."""
        s = self.state()
        if s is None:
            raise Problem("No RT75 PRO found. Plug it in with the USB cable and set it to wired mode.")
        if s == "normal":
            ident, version = self.identify()
            if (ident, version) != (DEVICE_ID, VERSION):
                raise Problem(f"This is device {ident}, firmware 0x{version:04X}, not the supported RT75 PRO "
                              f"({DEVICE_ID}, 0x{VERSION:04X}). Nothing was changed.")
        else:
            self.io.sleep(10)               # an interrupted transfer times out and restarts first
            if self.wait_for({"update"}, 30) != "update":
                raise Problem("The keyboard left update mode. Run this again.")
        return s

    def restore(self):
        official = Firmware("official")
        if self.ready() == "normal":
            self.enter_update()
        self.write(official)
        if self.wait_for({"normal"}, 60) != "normal":
            raise Problem("The official firmware was written, but the keyboard has not come back yet. Unplug it, switch "
                          "it off for 10 seconds and plug it in again.")
        if self.identify() != (DEVICE_ID, VERSION):
            raise Problem("The keyboard came back but identifies itself wrongly.")
        self.ui.say("Done. The official firmware is running.")

    def install(self):
        new = Firmware("custom")
        Firmware("official")                # the way back must be there before anything is erased
        if self.ready() == "normal":
            self.enter_update()
        self.write(new)
        if self.test_new_firmware() and self.confirmed_after_restart():
            self.ui.say("Done. The custom firmware is running and confirmed.")
            return True
        self.ui.say("Putting the official firmware back.")
        s = self.wait_for({"normal", "update"}, 45)
        if s == "normal":
            try:
                self.enter_update()
            except (Problem, OSError):
                self.ui.say("Waiting for the keyboard to restart itself.")
        if self.wait_for({"update"}, 45) != "update":
            raise Problem("The keyboard did not return to update mode by itself. Unplug it, switch it off for 10 seconds, "
                          "plug it in and run the restore.")
        self.restore()
        return False


# ---------------------------------------------------------------------------------------------------- Windows USB access
class _Guid(ctypes.Structure):
    _fields_ = [("a", wintypes.DWORD), ("b", wintypes.WORD), ("c", wintypes.WORD), ("d", ctypes.c_ubyte * 8)]


class _Interface(ctypes.Structure):
    _fields_ = [("cbSize", wintypes.DWORD), ("guid", _Guid), ("flags", wintypes.DWORD), ("reserved", ctypes.c_void_p)]


class _Attributes(ctypes.Structure):
    _fields_ = [("Size", wintypes.ULONG), ("vid", wintypes.USHORT), ("pid", wintypes.USHORT), ("ver", wintypes.USHORT)]


class _Caps(ctypes.Structure):
    _fields_ = [("usage", wintypes.USHORT), ("page", wintypes.USHORT), ("input", wintypes.USHORT),
                ("output", wintypes.USHORT), ("feature", wintypes.USHORT), ("rest", wintypes.USHORT * 27)]


class _Overlapped(ctypes.Structure):
    _fields_ = [("a", ctypes.c_void_p), ("b", ctypes.c_void_p), ("offset", ctypes.c_uint64), ("event", wintypes.HANDLE)]


class Windows:
    def __init__(self):
        self.k = k = ctypes.WinDLL("kernel32", use_last_error=True)
        self.h = h = ctypes.WinDLL("hid", use_last_error=True)
        self.s = s = ctypes.WinDLL("setupapi", use_last_error=True)
        H, P, D = wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD
        k.CreateFileW.restype, k.CreateFileW.argtypes = H, [wintypes.LPCWSTR, D, D, P, D, D, H]
        k.CreateEventW.restype, k.CreateEventW.argtypes = H, [P, wintypes.BOOL, wintypes.BOOL, wintypes.LPCWSTR]
        k.CloseHandle.argtypes = [H]
        k.ReadFile.argtypes = k.WriteFile.argtypes = [H, P, D, P, P]
        k.WaitForSingleObject.argtypes = [H, D]
        k.GetOverlappedResult.argtypes = [H, P, P, wintypes.BOOL]
        k.CancelIoEx.argtypes = [H, P]
        for f in (h.HidD_SetFeature, h.HidD_GetFeature):
            f.argtypes, f.restype = [H, P, wintypes.ULONG], wintypes.BOOLEAN
        for f in (h.HidD_GetAttributes, h.HidD_GetPreparsedData):
            f.argtypes, f.restype = [H, P], wintypes.BOOLEAN
        h.HidD_FreePreparsedData.argtypes = [P]
        h.HidP_GetCaps.argtypes = [P, P]
        s.SetupDiGetClassDevsW.restype, s.SetupDiGetClassDevsW.argtypes = H, [P, P, H, D]
        s.SetupDiEnumDeviceInterfaces.argtypes = [H, P, P, D, P]
        s.SetupDiGetDeviceInterfaceDetailW.argtypes = [H, P, P, D, P, P]
        s.SetupDiDestroyDeviceInfoList.argtypes = [H]
        k.SetThreadExecutionState.argtypes = [D]

    sleep, now = staticmethod(time.sleep), staticmethod(time.monotonic)

    def keep_awake(self):
        self.k.SetThreadExecutionState(0x80000001)

    def create(self, path, access, flags=0):
        h = self.k.CreateFileW(path, access, 3, None, 3, flags, None)
        return None if h in (None, ctypes.c_void_p(-1).value) else h

    def list(self):
        guid, found, i = _Guid(), [], 0
        self.h.HidD_GetHidGuid(ctypes.byref(guid))
        devs = self.s.SetupDiGetClassDevsW(ctypes.byref(guid), None, None, 0x12)
        try:
            while True:
                d = _Interface(cbSize=ctypes.sizeof(_Interface))
                if not self.s.SetupDiEnumDeviceInterfaces(devs, None, ctypes.byref(guid), i, ctypes.byref(d)):
                    return found
                i += 1
                need = wintypes.DWORD()
                self.s.SetupDiGetDeviceInterfaceDetailW(devs, ctypes.byref(d), None, 0, ctypes.byref(need), None)
                buf = ctypes.create_string_buffer(max(need.value, 8))
                ctypes.c_uint32.from_buffer(buf).value = 8 if ctypes.sizeof(ctypes.c_void_p) == 8 else 6
                if self.s.SetupDiGetDeviceInterfaceDetailW(devs, ctypes.byref(d), buf, need, None, None):
                    info = self.describe(ctypes.wstring_at(ctypes.addressof(buf) + 4))
                    if info:
                        found.append(info)
        finally:
            self.s.SetupDiDestroyDeviceInfoList(devs)

    def describe(self, path):
        """Descriptor details of one HID interface; opens it without read or write access."""
        if f"vid_{VID:04x}" not in path.lower():
            return None
        h = self.create(path, 0)
        if h is None:
            return None
        try:
            a, pp, caps = _Attributes(Size=ctypes.sizeof(_Attributes)), ctypes.c_void_p(), _Caps()
            if not self.h.HidD_GetAttributes(h, ctypes.byref(a)) or a.vid != VID:
                return None
            if not self.h.HidD_GetPreparsedData(h, ctypes.byref(pp)):
                return None
            self.h.HidP_GetCaps(pp, ctypes.byref(caps))
            self.h.HidD_FreePreparsedData(pp)
            return {"pid": a.pid, "page": caps.page, "usage": caps.usage, "feature": caps.feature, "path": path}
        finally:
            self.k.CloseHandle(h)

    def open(self, device):
        if not device:
            raise OSError("keyboard is gone")
        return _Handle(self, device)


class _Handle:
    def __init__(self, w, device):
        self.w = w
        self.streams = device["page"] == 0xFF60
        self.handle = w.create(device["path"], 0xC0000000, 0x40000000 if self.streams else 0)
        if self.handle is None:
            raise ctypes.WinError(ctypes.get_last_error())

    def set_feature(self, data):
        buf = ctypes.create_string_buffer(b"\0" + data, 65)
        if not self.w.h.HidD_SetFeature(self.handle, buf, 65):
            raise ctypes.WinError(ctypes.get_last_error())

    def get_feature(self):
        buf = ctypes.create_string_buffer(65)
        if not self.w.h.HidD_GetFeature(self.handle, buf, 65):
            raise ctypes.WinError(ctypes.get_last_error())
        return buf.raw[1:]

    def _io(self, call, buf, seconds):
        """Overlapped read or write, the way OpenRGB's HID library does it. False on timeout."""
        k, o, done = self.w.k, _Overlapped(), wintypes.DWORD()
        o.event = k.CreateEventW(None, True, False, None)
        try:
            if not call(self.handle, buf, 33, None, ctypes.byref(o)) and ctypes.get_last_error() != 997:
                raise ctypes.WinError(ctypes.get_last_error())
            late = k.WaitForSingleObject(o.event, int(seconds * 1000)) != 0
            if late:
                k.CancelIoEx(self.handle, ctypes.byref(o))
            ok = k.GetOverlappedResult(self.handle, ctypes.byref(o), ctypes.byref(done), True)
            if not ok and not late:
                raise ctypes.WinError(ctypes.get_last_error())
            return bool(ok)
        finally:
            k.CloseHandle(o.event)

    def write(self, data):
        if not self._io(self.w.k.WriteFile, ctypes.create_string_buffer(b"\0" + data, 33), 1.0):
            raise OSError("the keyboard did not accept a command in time")

    def read(self, seconds):
        buf = ctypes.create_string_buffer(33)
        return buf.raw[1:] if self._io(self.w.k.ReadFile, buf, seconds) else None

    def close(self):
        if self.handle is not None:
            self.w.k.CloseHandle(self.handle)
            self.handle = None


class Console:
    def __init__(self, io):
        self.io, self.log = io, open(HERE / "flash-log.txt", "a", encoding="utf-8")

    def say(self, text):
        print("\n" + text, flush=True)
        self.log.write(f"{time.strftime('%Y-%m-%d %H:%M:%S')} {text}\n")
        self.log.flush()

    def progress(self, done, total):
        if done % 20 == 0 or done == total:
            print(f"\r  {100 * done // total:3d}%", end="\n" if done == total else "", flush=True)

    def ask(self, question, wanted, seconds, keep_alive):
        """True if the wanted word is typed in time. Keeps the trial going meanwhile."""
        answers = queue.Queue()
        threading.Thread(target=lambda: answers.put(input("\n" + question)), daemon=True).start()
        end = self.io.now() + seconds
        while self.io.now() < end:
            try:
                return answers.get(timeout=3).strip().lower() == wanted
            except queue.Empty:
                keep_alive()
        self.say("No answer.")
        return False


def check(io, ui):
    """Looks only. The one thing sent is YUNZII's harmless identify command."""
    for kind in IMAGES:
        fw = Firmware(kind)
        ui.say(f"{fw.name}: correct file, {len(fw.chunks)} chunks, checksum 0x{fw.sum:06X}")
    kb = Keyboard(io, ui)
    s = kb.state()
    if s is None:
        return ui.say("No RT75 PRO on the USB cable.")
    if s == "update":
        return ui.say("A keyboard is in update mode. It has no working firmware until one is written: run the restore.")
    ident, version = kb.identify()
    known = (ident, version) == (DEVICE_ID, VERSION)
    ui.say(f"Keyboard found: device {ident}, firmware 0x{version:04X} - {'supported' if known else 'NOT supported'}.")
    ui.say("Live colour interface: " + ("present (modified firmware)" if kb.find(NORMAL, 0xFF60) else
                                    "not present (official firmware)"))


def running_programs():
    out = subprocess.run(["tasklist", "/fo", "csv", "/nh"], capture_output=True, text=True, errors="replace").stdout.lower()
    return [p for p in BUSY_PROGRAMS if f'"{p}"' in out]


def main(job):
    io = Windows()
    ui = Console(io)
    kb = Keyboard(io, ui)
    ui.log.write(f"--- {job}\n")
    if job == "check":
        return check(io, ui)
    busy = running_programs()
    if busy:
        raise Problem(f"Close these first, they may talk to the keyboard during the update: {', '.join(busy)}. "
                      "OpenRGB can also run as a Windows service; stop it in the Services app.")
    if job == "install":
        ui.say("This erases the keyboard's firmware and settings, and custom key maps and macros are reset. It writes the\n"
               "custom firmware, tests it, and puts the official firmware back if the test fails. Close YUNZII's website.\n"
               "Keep the cable in until it says Done.")
        if input("\nType FLASH to start, anything else to stop: ").strip() != "FLASH":
            return ui.say("Stopped. Nothing was changed.")
    elif kb.state() == "normal":
        ui.say("This erases the keyboard's firmware and settings (custom key maps and macros too) and writes YUNZII's\n"
               "official firmware. Keep the cable in until it says Done.")
        if input("\nType FLASH to start, anything else to stop: ").strip() != "FLASH":
            return ui.say("Stopped. Nothing was changed.")
    else:                                   # no keyboard to type on: needs no answer
        ui.say("Writing the official firmware in 10 seconds. Close this window to stop.")
        io.sleep(10)
    io.keep_awake()
    (kb.install if job == "install" else kb.restore)()


if __name__ == "__main__":
    if len(sys.argv) != 2 or sys.argv[1] not in ("check", "install", "restore"):
        sys.exit(__doc__)
    try:
        main(sys.argv[1])
    except (Problem, OSError) as e:
        print(f"\nPROBLEM: {e}")
        with open(HERE / "flash-log.txt", "a", encoding="utf-8") as f:
            f.write(f"PROBLEM: {e}\n")
        sys.exit(1)
