"""Checks the Windows half of the flash tool without sending anything to a keyboard.

The read/write code runs against a local named pipe; device listing only reads descriptors.
"""
import _winapi
import os
import pathlib
import sys
import threading
import time

sys.dont_write_bytecode = True
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2] / "firmware" / "flash"))
import rt75_flash as tool

w = tool.Windows()
name = rf"\\.\pipe\rt75test{os.getpid()}"
server = _winapi.CreateNamedPipe(name, 3, 0, 1, 4096, 4096, 0, 0)
h = tool._Handle(w, {"page": 0xFF60, "path": name})
got = []
t = threading.Thread(target=lambda: got.append(_winapi.ReadFile(server, 33)[0]))
t.start()
h.write(bytes(range(32)))
t.join(3)
assert got == [b"\0" + bytes(range(32))]
start = time.monotonic()
assert h.read(0.3) is None and 0.25 < time.monotonic() - start < 1      # nothing to read: times out
_winapi.WriteFile(server, b"\0" + bytes(range(32, 64)))
assert h.read(1) == bytes(range(32, 64))                                 # and the next read still works
_winapi.CloseHandle(server)
for call in (lambda: h.read(0.3), lambda: h.write(bytes(32))):
    try:
        call()
        raise SystemExit("FAIL: a vanished device went unnoticed")
    except OSError:
        pass
h.close()
print("PASS read, write, timeout and disconnect handling")

try:
    w.open({"page": 0xFFFF, "path": r"\\?\hid#vid_3151&pid_dead"})
    raise SystemExit("FAIL: opened a device that does not exist")
except OSError:
    print("PASS missing device is reported")

for d in w.list():
    print(f"  {d['pid']:04X}  page {d['page']:04X}  usage {d['usage']:02X}  feature {d['feature']}")
k = tool.Keyboard(w, None)
print("keyboard state:", k.state(), "| live colour interface:", bool(k.find(tool.NORMAL, 0xFF60)))
print("programs that would have to be closed:", tool.running_programs())
for kind in tool.IMAGES:
    f = tool.Firmware(kind)
    print(f"{f.name}: {len(f.chunks)} chunks, sum 0x{f.sum:06X}")
