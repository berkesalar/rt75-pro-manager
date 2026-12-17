"""Runs the real flash tool against the emulated keyboard (RyKeyboard.java), including things going wrong.

usage: test_flash.py <port file written by RyKeyboard.java> [test name part, or 2/4 for the second quarter] [FlashTest.exe]

With app/Tools/FlashTest as the last argument, the app's own Flasher does the flashing instead of rt75_flash.py. Then only the scenarios
about flashing run.
"""
import pathlib
import random
import socket
import subprocess
import sys
import time

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT / "firmware" / "flash"))
import rt75_flash as tool

FILES = {k: v[0].read_bytes() for k, v in tool.IMAGES.items()}
MARK, CONFIRM = bytes.fromhex("aa55aa55"), bytes.fromhex("37354f4b")


class Killed(BaseException):
    """The tool was closed at this point."""


class Emulated:
    """Stands in for the tool's Windows class. `faults`: {chunk or packet name: action}, each used once."""

    def __init__(self, port):
        s = socket.create_connection(("127.0.0.1", port))
        s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        self.f = s.makefile("rw", newline="\n")

    def q(self, *words):
        self.f.write(" ".join(map(str, words)) + "\n")
        self.f.flush()
        r = self.f.readline().strip()
        if r.startswith("error"):
            raise AssertionError(r)
        return r

    def fresh(self, kind="official"):
        self.q("LOAD", FILES_ON_DISK[kind])
        self.clock, self.faults, self.n, self.sent, self.extra, self.wrong_id = 0.0, {}, 0, 0, [], False
        self.deaf = False
        self.always, self.on_official, self.on_painted = {}, None, None

    def now(self):
        return self.clock

    def sleep(self, s):
        self.clock += s
        self.q("ADV", s * 1000)

    def list(self):
        s = self.q("LIST")
        if s == "boot":
            return [{"pid": 0x502A, "page": 0xFF01, "feature": 65}] + self.extra
        if s.startswith("app"):
            return [{"pid": 0x5030, "page": 0xFFFF, "feature": 65}, {"pid": 0x5030, "page": 0xFFFF, "feature": 0},
                    {"pid": 0x5030, "page": 1, "feature": 0}] + (
                [{"pid": 0x5030, "page": 0xFF60, "feature": 0}] if s == "app1" else []) + self.extra
        return list(self.extra)

    def open(self, d):
        if not d or d not in self.list():
            raise OSError("gone")
        return Handle(self, d)


class Handle:
    def __init__(self, io, d):
        self.io, self.d = io, d

    def alive(self):
        if self.d not in self.io.list():
            raise OSError("gone")

    def set_feature(self, p):
        io = self.io
        assert len(p) == 64
        self.alive()
        io.sent += 1
        key = None
        if self.d["pid"] == 0x502A:
            key = {b"\xBA\xC0": "begin", b"\xBA\xC2": "end", b"\xBA\xFF": "ping"}.get(p[:2])
            if key == "begin":
                io.n = 0
                io.faults.update(io.always)
                if io.on_official and p == tool.Firmware("official").begin:
                    io.on_official()
            elif key is None:
                io.n += 1
                key = io.n
        do = io.faults.pop(key, None)
        if do == "lose":
            return
        if do == "corrupt":
            p = bytes([p[0] ^ 4]) + p[1:]
        if do == "kill":
            raise Killed
        if do == "unplug":                              # power gone (battery switched off too), back after 5 s
            io.q("POWER")
            io.clock += 5
            raise OSError("unplugged")
        if io.q("SET", p.hex()) != "ok":
            raise OSError("refused")
        if do == "twice":
            io.q("SET", p.hex())
        io.deaf = do == "deaf"
        if do == "error":                               # delivered, but Windows reports a failure
            raise OSError("reported error")

    def get_feature(self):
        self.alive()
        r = self.io.q("GET")
        if self.io.deaf:                                # the keyboard answered, the PC did not get it
            self.io.deaf = False
            raise OSError("reply lost")
        if len(r) != 128:
            raise OSError(r)
        r = bytes.fromhex(r)
        return b"\x8F\x32" + r[2:] if self.io.wrong_id and r[0] == 0x8F else r

    def write(self, p):
        assert len(p) == 32
        self.painted = p[:3] == b"\x07\x42\x48"         # the last nine keys
        if self.io.q("WR3", p.hex()) != "ok":
            raise OSError("gone")

    def read(self, seconds):
        r = self.io.q("RD3")
        if r == "gone":
            raise OSError("gone")
        if self.painted and self.io.on_painted:
            self.io.on_painted()
        return None if r == "none" else bytes.fromhex(r)

    def close(self):
        pass


class User:
    def __init__(self, io, answer="ok"):
        self.io, self.answer, self.lines, self.colours = io, answer, [], []

    def say(self, text):
        self.lines.append(text)

    def progress(self, done, total):
        pass

    def ask(self, question, wanted, seconds, keep_alive):
        for _ in range(15):                             # thinks for 45 s, longer than the watchdog allows
            self.io.sleep(3)
            keep_alive()
        if self.answer == "kill":
            raise Killed
        return self.answer == wanted


class App(tool.Keyboard):
    """The app's Flasher, in a process of its own. Everything but the flashing itself still goes through the Python tool."""
    program = None

    def run(self, job):
        p = subprocess.Popen([self.program, job, *(str(tool.IMAGES[k][0]) for k in ("official", "custom"))], stdin=subprocess.PIPE,
                             stdout=subprocess.PIPE, text=True, encoding="utf-8", bufsize=1)
        self.parts, self.handles = [], {}
        try:
            for line in p.stdout:
                word, _, rest = line.rstrip("\n").partition(" ")
                if word == "RESULT":
                    return rest
                if word == "PROBLEM":
                    raise tool.Problem(rest)
                if word == "DROPPED":
                    raise OSError(rest)
                try:
                    answer = getattr(self, "do_" + word.lower())(*(rest.split(" ") if word not in ("SAY",) else [rest]))
                except OSError:
                    answer = "gone"
                p.stdin.write((answer or "ok") + "\n")
                p.stdin.flush()
            raise AssertionError("the app's program ended")
        finally:
            p.kill()
            p.communicate()

    def do_list(self, _):
        now = self.io.list()
        self.parts += [d for d in now if d not in self.parts]
        return ";".join(f"{d['pid']},{d['page']},{d['feature']},{self.parts.index(d)}" for d in now) or ";"

    def do_open(self, n):
        self.handles[n] = self.io.open(self.parts[int(n)])

    def do_set(self, n, data):
        self.handles[n].set_feature(bytes.fromhex(data))

    def do_get(self, n):
        return self.handles[n].get_feature().hex()

    def do_write(self, n, data):
        self.handles[n].write(bytes.fromhex(data))

    def do_read(self, n):
        r = self.handles[n].read(1)
        return "none" if r is None else r.hex()

    def do_now(self, _):
        return repr(float(self.io.now()))

    def do_sleep(self, seconds):
        self.io.sleep(float(seconds))

    def do_say(self, text):
        self.ui.say(text)

    def do_ask(self, _):
        self.asked = self.io.now()

    def do_answer(self, _):
        if self.io.now() - self.asked < 45:             # like User.ask
            return "none"
        if self.ui.answer == "kill":
            raise Killed
        return {"ok": "yes", "never": "none"}.get(self.ui.answer, "no")

    def install(self):
        return self.run("install") == "True"

    def restore(self):
        self.run("restore")

    def to_update(self):
        self.run("update")

    def write(self, fw):
        self.run("write-official" if fw.kind == "official" else "write-ours")


class Tool(tool.Keyboard):
    def to_update(self):
        self.ready()
        self.enter_update()


io = None
results = []


def flash_is(kind, mark=b"\xFF" * 8):
    """The whole flash below the settings area, compared with what it must be."""
    f = bytes.fromhex(io.q("READ", "0", hex(tool.LIMIT)[2:]))
    img = FILES[kind]
    want = img + b"\xFF" * (tool.LIMIT - len(img))
    want = want[:0x4800] + mark + want[0x4808:]
    return f == want


def info():
    return dict(x.split("=", 1) for x in io.q("INFO").replace("] ", "]_").split(" ") if "=" in x)


def healthy():
    return "trouble= " in io.q("INFO")


def kb(answer="ok"):
    u = User(io, answer)
    return (App if App.program else Tool)(io, u), u


CONFIRMED = b"\xFF" * 4 + CONFIRM
TRIAL = MARK + b"\xFF" * 4


def test_install_and_restore():
    k, u = kb()
    io.on_painted = lambda: (io.q("TMR", "90"), u.colours.append(io.q("RAM", "20008cb8", "3")))
    assert k.install() is True
    for got, want in zip(u.colours[:3], ("ff0000", "00ff00", "0000ff"), strict=True):     # hue steps of 1/256 turn
        assert all(abs(a - b) <= 2 for a, b in zip(bytes.fromhex(got), bytes.fromhex(want))), u.colours
    assert flash_is("custom", CONFIRMED) and io.q("LIST") == "app1" and info()["wdt"] == "false"
    io.q("POWER")
    assert io.q("LIST") == "app1" and info()["wdt"] == "false" and flash_is("custom", CONFIRMED)
    io.sleep(100)
    assert io.q("LIST") == "app1"
    k.restore()
    assert flash_is("official") and io.q("LIST") == "app0"


def test_polling_rate_setting():
    """Full speed after flashing; YUNZII's own command changes it, and the app can tell that it works here."""
    k, u = kb()
    assert k.install() is True
    assert k.feature(tool.NORMAL, tool.vendor(0x83, 0, 0xFF))[:3] == b"\x83\0\0"
    k.feature(tool.NORMAL, tool.vendor(0x03, 0, 3), read=False)
    assert k.feature(tool.NORMAL, tool.vendor(0x83, 0, 0xFF))[:3] == b"\x83\0\x03" and io.q("RAM", "20007fce", "1") == "03"
    h = io.open(k.find(tool.NORMAL, 0xFF60))
    assert k.ask(h, 0xFE, 0)[12:14] == b"\1\1"


SAVED = 0x27800


def groups(body, on=1, magic=b"SCD1"):
    """What the app sends for one profile: a head, then per group rule, number of keys, colour and slots."""
    return magic + bytes([on, 0]) + len(body).to_bytes(2, "little") + body + bytes(504 - len(body))


def send_groups(k, block, profiles, sum_=None, skip=()):
    for page in range(10):
        if page not in skip and (page == 0 or any(block[page * 56:][:56])):
            r = k.feature(tool.NORMAL, vendor8(0x6A, page, data=block[page * 56:][:56]))
            assert r[2] == 0xA5, r.hex()
    s = sum(block) if sum_ is None else sum_
    return k.feature(tool.NORMAL, vendor8(0x6A, 0xFF, 0, profiles, s & 255, s >> 8 & 255))[2]


def read_groups(k, profile):
    pages = [k.feature(tool.NORMAL, vendor8(0xEA, profile, 0, page)) for page in range(10)]
    assert all(p[:4] == bytes([0xEA, profile, 0xA5, n]) for n, p in enumerate(pages))
    return b"".join(p[8:] for p in pages)[:512]


def vendor8(*head, data=b""):
    p = bytearray(64)
    p[:len(head)] = bytes(head)
    p[7] = 255 - sum(p[:7]) & 255
    p[8:8 + len(data)] = data
    return bytes(p)


def test_socd_groups_saved():
    """SOCD groups: sent, saved per profile, refused when wrong, kept without power, gone after a factory reset."""
    k, u = kb()
    assert k.install() is True
    area = lambda: bytes.fromhex(io.q("READ", f"{SAVED:x}", "800"))
    assert area() == b"\xFF" * 2048 and read_groups(k, 0) == bytes(512)
    pair = groups(bytes([1, 2, 255, 0, 0, 15, 27]))
    most = groups(b"".join(bytes([1 + i % 5, 2, i, 0, 9, 2 * i, 2 * i + 1]) for i in range(63)))
    erases = lambda: int(io.q("INFO").split("erases=")[1].split()[0])
    start = erases()
    assert send_groups(k, pair, 0b0010) == 0xA5 and erases() == start + 1
    assert read_groups(k, 1) == pair and [read_groups(k, i) for i in (0, 2, 3)] == [bytes(512)] * 3
    assert send_groups(k, pair, 0b0010) == 0xA5 and erases() == start + 1           # nothing new, nothing written
    assert send_groups(k, most, 0b1000) == 0xA5 and erases() == start + 2
    assert [read_groups(k, i) for i in range(4)] == [bytes(512), pair, bytes(512), most]
    before = area()
    for bad in (groups(bytes([0, 2, 0, 0, 0, 1, 2])), groups(bytes([6, 2, 0, 0, 0, 1, 2])), groups(bytes([1, 0, 0, 0, 0])),    # rule, size
                groups(bytes([1, 2, 0, 0, 0, 1, 126])), groups(bytes([1, 2, 0, 0, 0, 7, 7])),                                  # key, twice
                groups(bytes([1, 2, 0, 0, 0, 1, 2, 1, 2, 0, 0, 0, 3, 2])), groups(bytes([1, 3, 0, 0, 0, 1, 2])),              # in two, cut off
                groups(bytes([1, 2, 0, 0, 0, 1, 2, 1, 2])), groups(b"", on=2), groups(b"", magic=b"SCD2"),
                b"SCD1\1\0\xF9\1" + bytes(504), b"SCD1\1\0\xFF\xFF" + bytes(504)):
        assert send_groups(k, bad, 1) == 0xEE and area() == before, bad[:24].hex()
    assert send_groups(k, pair, 1, sum_=1) == 0xEE and send_groups(k, pair, 0) == 0xEE and send_groups(k, pair, 0xF0) == 0xEE
    assert send_groups(k, most, 1, skip=(3,)) == 0xEE and area() == before                  # a page got lost
    assert k.feature(tool.NORMAL, vendor8(0x6A, 10))[2] == 0xEE and k.feature(tool.NORMAL, vendor8(0xEA, 4))[2] == 0xEE
    assert k.feature(tool.NORMAL, vendor8(0xEA, 0, 0, 10))[2] == 0xEE
    wrong = bytearray(vendor8(0xEA, 0))
    wrong[7] ^= 1
    assert k.feature(tool.NORMAL, bytes(wrong)) == wrong and area() == before               # wrong checksum: ignored
    assert send_groups(k, groups(b""), 0b1111) == 0xA5 and {read_groups(k, i) for i in range(4)} == {groups(b"")}     # apply globally
    assert send_groups(k, pair, 0b0101) == 0xA5
    io.q("POWER")
    io.sleep(1)
    assert [read_groups(k, i) for i in range(4)] == [pair, groups(b"")] * 2
    io.q("RPOKE", "20007fcc", "02")
    assert k.feature(tool.NORMAL, vendor8(0xEA, 0))[4] == 2                                 # tells which profile is active
    io.q("RPOKE", "20007fcc", "00")
    k.feature(tool.NORMAL, tool.vendor(0x01), read=False)
    for _ in range(2):
        io.q("RPOKE", "20000018", "00")
        assert io.q("CALL", "080072b0") == "ok"
    assert area() == b"\xFF" * 2048 and read_groups(k, 0) == bytes(512)
    assert send_groups(k, pair, 1) == 0xA5 and k.install() is True and area() == b"\xFF" * 2048      # flashing clears them too


def test_socd_commands_on_official_firmware():
    """The app may ask any firmware about groups: the official one leaves the question as it is and changes nothing."""
    k, u = kb()
    before, erased = io.q("READ", "4800", "3B800"), io.q("INFO").split("erases=")[1].split()[0]
    for q in (vendor8(0xEA, 0), vendor8(0x6A, 0, data=bytes(range(56))), vendor8(0x6A, 0xFF, 0, 15), vendor8(0xEB), vendor8(0x6B, 0xFF, 1, 14), vendor8(0x6B, 1)):
        assert k.feature(tool.NORMAL, q) == q
    io.q("RPOKE", "20000472", "05")
    assert io.q("RADIO", vendor8(0xEB).hex()) == vendor8(0xEB).hex() and io.q("RADIO", vendor8(0x6B, 0xFF, 1, 14).hex()) == "none"
    assert io.q("READ", "4800", "3B800") == before and io.q("INFO").split("erases=")[1].split()[0] == erased


EVERY_MS, SAVE = "8016676", "8016706"                   # two calls in the main loop
MODE, LEVEL, LIGHT, PICTURE = 0x20007FD4, 0x2000800E, 0x20009084 + 0x20, 0x20008CB8


def lights():
    """The slot of every light, in the order of the colours."""
    sys.path.insert(0, str(ROOT / "firmware" / "keyboard"))
    import layout
    return [key["slot"] for key in sorted(layout.load_keys(), key=lambda key: key["cell"])]


class Radio:
    """Our firmware with the keyboard switched to 2.4 GHz, its own lighting on effect 5."""

    def __init__(self):
        k, _ = kb()
        assert k.install() is True
        self.slots = lights()
        self.poke(0x20000472, 5), self.poke(MODE, 5), self.poke(LEVEL + 5, 2), self.poke(LEVEL + 13, 1), self.poke(LIGHT, 40)
        self.poke(0x28, 0)
        self.ms(1)

    poke = staticmethod(lambda at, *b: io.q("RPOKE", f"{at if at > 0xFFFF else 0x20000000 + at:x}", bytes(b).hex()))
    ram = staticmethod(lambda at, n=1: bytes.fromhex(io.q("RAM", f"{at:x}", f"{n:x}")))
    ms = staticmethod(lambda n: io.q("SITE", EVERY_MS, n))

    def tell(self, *head, data=b""):
        assert io.q("RADIO", vendor8(*head, data=data).hex()) == "none"

    def ask(self, *head):
        return bytes.fromhex(io.q("RADIO", vendor8(*head).hex()))

    def status(self):
        r = self.ask(0xEB)
        assert r[:3] == b"\xEB\1\xA5", r.hex()
        return r

    def picture(self):
        b = self.ram(PICTURE, 384)
        used = {s * 3 + c for s in self.slots for c in range(3)}
        assert not any(v for i, v in enumerate(b) if i not in used), "colours where there is no light"
        return [tuple(b[s * 3:][:3]) for s in self.slots]

    def own(self):
        return (self.ram(MODE)[0], self.ram(LEVEL + 13)[0], self.ram(LIGHT)[0])

    def send(self, colours, fine):
        """colours: three numbers per light, 0-31, 0-63, 0-31 or 0-15 each. Returns what the lights must show."""
        if fine:
            for page in range(3):
                self.tell(0x6B, page, data=b"".join((r << 11 | g << 5 | b).to_bytes(2, "little") for r, g, b in colours[page * 28:][:28]))
        else:
            half = [v for c in colours for v in c] + [0]
            packed = bytes(half[i] | half[i + 1] << 4 for i in range(0, 244, 2))
            for page in range(2):
                part = packed[page * 61:][:61]
                self.tell(0x6B, 0x10 + page, *part[:5], data=part[5:])
        most = (31, 63, 31) if fine else (15, 15, 15)
        return [tuple(-(-v * v * 255 // (m * m)) for v, m in zip(c, most)) for c in colours]


def test_radio_colours():
    """Colours through the receiver: both formats, fading, and everything that has to bring the user's own effect back."""
    r, dice = Radio(), random.Random(3)
    fine = lambda: [(dice.randrange(32), dice.randrange(64), dice.randrange(32)) for _ in r.slots]
    rough = lambda: [tuple(dice.randrange(16) for _ in range(3)) for _ in r.slots]
    before = r.ram(PICTURE, 384)
    r.tell(0x6B, 0, data=b"\xFF" * 56)                                     # nothing before the start
    r.ms(6)
    assert r.ram(PICTURE, 384) == before and r.own() == (5, 1, 40) and r.status()[5] == 0
    r.tell(0x6B, 0xFF, 1, 10)
    assert r.own() == (13, 4, 75) and r.status()[5] == 1 and not any(r.ram(PICTURE, 384))
    wrong = bytearray(vendor8(0x6B, 0, data=b"\xFF" * 56))
    wrong[7] ^= 1
    assert io.q("RADIO", wrong.hex()) == "none"
    for page in (3, 0x12, 0x20, 0xFE):
        r.tell(0x6B, page, data=b"\xFF" * 56)
    r.ms(40)
    assert not any(r.ram(PICTURE, 384)), "wrong pages"
    a = r.send(fine(), True)
    r.ms(15)
    half = r.picture()
    assert all(abs(h - g / 2) <= g / 10 + 10 for x, y in zip(half, a) for h, g in zip(x, y)), list(zip(half, a))[:5]
    r.ms(18)
    assert r.picture() == a
    b = r.send(rough(), False)
    r.ms(33)
    assert r.picture() == b
    r.tell(0x6B, 0xFF, 1, 1)                                                # again: keeps the picture, other fade
    assert r.picture() == b and r.status()[5] == 1
    c = r.send(rough(), False)
    r.ms(6)
    assert r.picture() == c
    for s in r.slots[:20]:
        r.poke(PICTURE + s * 3, 7, 7, 7)                                            # what the stock code does after sleeping
    r.ms(3)
    assert r.picture() == c
    # Fn chooses another effect: ours is over, and stays so
    r.poke(MODE, 7)
    assert r.status()[5] == 0
    r.send(fine(), True)
    r.ms(6)
    assert r.picture() == c and r.ram(MODE) == b"\7"
    r.poke(LIGHT, 60)
    r.tell(0x6B, 0xFF, 1, 1)
    assert r.own()[0] == 13
    # quiet for 3 s
    for _ in range(3):
        r.ms(1500)
        r.send(fine()[:81], True)
    r.ms(2990)
    assert r.own() == (13, 4, 75)
    r.ms(12)
    assert r.own() == (7, 4, 60) and r.status()[5] == 0 and r.ram(0x20009084 + 0x1C) == b"\1", r.own()
    assert r.ram(0x20000CA0, 2016) == b"\xC0" * 2016                         # dark until that effect draws
    # told to stop
    r.poke(tool_state("storing"), 1), r.tell(0x6B, 0xFF, 1, 1)              # not while the stock code saves
    assert r.own()[0] == 7 and r.status()[5] == 0
    r.poke(tool_state("storing"), 0)
    r.tell(0x6B, 0xFF, 1, 1), r.tell(0x6B, 0xFF, 0), r.ms(1)
    assert r.own()[0] == 7 and r.status()[5] == 0
    # colours by cable, then switched to 2.4 GHz without the app
    r.poke(0x20000472, 6)
    live = lambda *x: (io.q("WR3", bytes(x).ljust(32, b"\0").hex()), bytes.fromhex(io.q("RD3")))[1]
    live(7, 0x41, 1, 0)
    r.ms(3100)
    assert r.own()[0] == 13 and live(8, 0x41)[2] == 1
    live(7, 0x42, 0, 0, 1, 0, 0, 255)
    r.ms(6)
    assert r.picture()[0] == (255, 255, 255) and not any(map(any, r.picture()[1:]))
    r.poke(0x20000472, 5)
    r.ms(3002)
    assert r.own()[0] == 7
    # and from radio to cable
    r.tell(0x6B, 0xFF, 1, 1), r.send(fine(), True), r.ms(6)
    r.poke(0x20000472, 6)
    live(7, 0x41, 1, 0)
    assert live(8, 0x41)[2] == 1 and live(7, 0x42, 0, 0, 1, 0, 0, 255)[0] == 7
    r.ms(10)
    assert r.picture()[0] == (255, 255, 255)


class Air:
    """What the keyboard hands to its radio chip, 125 us at a time. Works with every firmware."""
    OUT, IN, FLAGS, LOOP, KNOB = 0x20007B98, 0x20007BEB, 0x20007C3E, "8016662", "801667a"

    def __init__(self, rate, link=5):
        self.poke, self.ram = Radio.poke, Radio.ram
        self.poke(0x20000472, link), self.poke(0x2000047A, 1), self.poke(0x20007FCE, rate), self.poke(0x20000018, 0)
        self.poke(0x40020C10, 4, 0, 0, 0), self.poke(0x40003C08, 0, 0, 0, 0)        # the chip has nothing to say and is not busy
        self.poke(self.OUT + 0x51, 0), self.poke(self.FLAGS, *bytes(15))
        self.now, self.sent = 0, []

    def press(self, number, bits=0x20):
        """A new state of the keys, in the reports of these kinds."""
        self.poke(0x20000048, 0, 0, number), self.poke(0x20007D69, number)
        self.poke(0x20000018, self.ram(0x20000018)[0] | bits)

    def step(self, late=0):
        """One step of the timer, then the main loop twice. The chip takes a packet within the step, or a few steps later."""
        self.now += 1
        io.q("TMR", 1)
        for _ in range(2):
            io.q("SITE", self.LOOP, 1)
            if self.ram(self.OUT + 0x51)[0]:
                p = self.ram(self.OUT, 12)
                value = p[4 if p[2] == 1 else 3] if p[0] == 0x81 else None
                self.sent.append((self.now, p[0], p[2], value))
                for _ in range(late):
                    self.now += 1
                    io.q("TMR", 1), io.q("SITE", self.LOOP, 1)
                self.poke(self.OUT + 0x51, 0), self.poke(self.IN + 0x51, 0), self.poke(self.FLAGS + 1, 0)

    def run(self, steps, every=1, bits=0x20, late=0):
        """Keys change all the time, then they rest."""
        for n in range(1, steps + 1):
            if n % every == 0:
                self.press(n // every & 255, bits)
            self.step(late)
        for _ in range(140):
            if not self.ram(0x20000018)[0]:
                break
            self.step()
        return self.sent


def test_polling_rate_by_radio():
    """The setting limits reports by 2.4 GHz too. At 8000 Hz everything is as with the official firmware."""
    k, u = kb()
    stock = {(link, rate): Air(rate, link).run(40) for link, rate in ((5, 0), (5, 6), (1, 6))}
    assert stock[5, 0] == stock[5, 6] and len(stock[5, 0]) >= 13, stock     # it ignores the setting
    assert k.install() is True
    assert Air(0).run(40) == stock[5, 0] and Air(6, 1).run(40) == stock[1, 6]
    assert Air(7).run(40) == stock[5, 0] and Air(255).run(40) == stock[5, 0]
    for rate in range(1, 7):
        interval = 1 << rate
        a = Air(rate)
        for _ in range(interval + 2):
            a.step()
        sent = a.run(max(40, interval * 5))
        times = [t for t, *_ in sent]
        assert times[0] == interval + 3, "the first one goes out at once"
        gaps = {y - x for x, y in zip(times, times[1:])}
        assert (gaps <= {2, 3} if rate == 1 else gaps == {interval}), (rate, gaps)
        assert all(v == (t - interval - 2) & 255 for t, *_, v in sent[:-1]), f"each has the keys as they are at that moment {rate} {sent[:12]}"
        assert sent[-1][3] == max(40, interval * 5) & 255, "the last state arrives"
        a = Air(rate)                                                       # slower than the limit: nothing waits
        for _ in range(70):
            a.step()
        sent = a.run(interval * 9, every=interval * 3)
        assert [(t - 70, v) for t, *_, v in sent] == [(interval * 3 * n, n) for n in (1, 2, 3)], (rate, sent)
    # two kinds of reports go together, and a chip that is slow to take them makes none disappear
    for late in (0, 5):
        a = Air(4)
        for _ in range(20):
            a.step()
        sent = a.run(60, bits=0x60, late=late)
        kinds = [p[2] for p in sent]
        assert kinds.count(1) == kinds.count(2) and a.ram(0x20000018)[0] == 0 and [p[3] for p in sent[-2:]] == [60, 60], sent
        starts = [p[0] for p in sent if p[2] == 1]
        assert all(16 <= y - x <= 16 + 2 * late + 4 for x, y in zip(starts, starts[1:])), starts
    # an answer to the app and the battery level do not wait for a report's turn
    a = Air(6)
    for _ in range(70):
        a.step()
    a.press(1), a.step(), a.press(2)
    a.poke(a.FLAGS + 0xD, 1), a.poke(a.FLAGS + 6, 1)
    for _ in range(10):
        a.step()
    assert [p[2] for p in a.sent[:2]] == [1, 6] and a.sent[2][1] == 0x90 and len(a.sent) == 3 and a.ram(0x20000018)[0] == 0x20, a.sent
    for _ in range(60):
        a.step()
    assert a.sent[3][3] == 2 and a.sent[3][0] - a.sent[0][0] == 64, a.sent
    # the knob and macros wait while a report does, but not for a receiver that is not there
    state = lambda: io.q("RAM", "20007fa4", "c")
    for connected, waits in ((1, True), (2, False)):
        a = Air(6)
        a.poke(0x2000047A, connected), a.press(1)
        a.poke(0x20007FA4, 0, 0, 0, 0, 0, 1, 0, 0)
        before = state()
        io.q("SITE", a.KNOB, 1)
        assert (state() == before) == waits, (connected, before, state())
    assert Radio.ask(None, 0xEB)[4] & 8


def test_radio_lets_the_keyboard_sleep():
    """Colours and questions about the battery must not count as using the keyboard. Keys and other commands do, as before."""
    r = Radio()
    idle = lambda: int.from_bytes(r.ram(0x20000480, 4), "little")
    r.poke(0x20000480, 50, 0, 0, 0), r.ms(1)
    r.tell(0x6B, 0xFF, 1, 1), r.status(), r.tell(0x6B, 0, data=bytes(56))
    assert idle() == 50
    r.poke(0x20000480, 51, 0, 0, 0), r.ms(1), r.status()
    assert idle() == 51
    r.poke(0x2000047A, 1)
    io.q("DEPTH", 9, 600), r.status()
    assert idle() == 0
    r.poke(0x20000480, 60, 0, 0, 0), r.ms(1)
    assert r.ask(0x8F)[:3] == bytes([0x8F]) + (2865).to_bytes(2, "little") and idle() == 0
    r.poke(0x20000480, 60, 0, 0, 0), r.ms(1), r.ask(0xEA, 0)
    assert idle() == 0


def test_radio_socd_groups():
    """Groups read and saved through the receiver. Only the main loop writes to the flash."""
    r, pair = Radio(), groups(bytes([1, 2, 255, 0, 0, 15, 27]))
    area = lambda: bytes.fromhex(io.q("READ", f"{SAVED:x}", "800"))
    read = lambda p: b"".join(r.ask(0xEA, p, 0, n)[8:] for n in range(10))[:512]
    def send(block, profiles, sum_):
        for page in range(10):
            r.tell(0x6A, page, data=block[page * 56:][:56])
        r.tell(0x6A, 0xFF, 0, profiles, sum_ & 255, sum_ >> 8 & 255)
    assert read(0) == bytes(512)
    send(pair, 0b0101, sum(pair))
    r.tell(0x6A, 0, data=b"\x55" * 56)                                      # too late for this draft
    assert area() == b"\xFF" * 2048
    r.ms(1)
    assert [read(p) for p in range(4)] == [pair, bytes(512)] * 2
    before = area()
    send(groups(b""), 15, 1)
    r.ms(1)
    send(groups(bytes([9, 2, 0, 0, 0, 1, 2])), 15, sum(groups(bytes([9, 2, 0, 0, 0, 1, 2]))))
    r.ms(1)
    assert area() == before
    send(groups(b""), 15, sum(groups(b"")))
    r.ms(1)
    assert {read(p) for p in range(4)} == {groups(b"")}


def test_battery():
    """Level and charging, as the stock code works them out by radio and as we do by cable."""
    r = Radio()
    pins = lambda power, full: r.poke(0x40020810, 0, (0 if power else 0x20) | (0 if full else 0x40), 0, 0)
    r.poke(0x20000494, 63)
    for power, full, want in (False, False, 0), (False, True, 0), (True, False, 3), (True, True, 1):
        pins(power, full)
        assert r.status()[3:5] == bytes([63, want | 8])
    r.poke(0x20000472, 6)
    k, _ = kb()
    cable = lambda: k.feature(tool.NORMAL, vendor8(0xEB, 0, 0, 0, 0, 0, data=b"\x77" * 56))
    def volts(v):
        for i in range(8):
            r.poke(0x20004946 + 42 * i, v & 255, v >> 8)
    pins(False, False)
    assert cable()[:6] == b"\xEB\1\xA5\0\x0c\0" and cable()[8:] == b"\x77" * 56
    volts(1400), r.poke(0x20005D4C, 100, 0), r.ms(1030)
    assert cable()[3] == 0                                                  # the sensors are not ready
    r.poke(0x20005D4C, 1000 & 255, 1000 >> 8, 0, 0)
    r.ms(1030)
    assert cable()[3] == 20 + 155 * 80 // 245
    stock = lambda v: 100 if v >= 1490 else 20 + (v - 1245) * 80 // 245 if v >= 1245 else 20 - (1245 - v) * 20 // 110 if v >= 1136 else 0
    for v in (1489, 1300, 1245, 1244, 1136, 1600):
        volts(v)
        for _ in range(24):
            r.ms(1024)
            if abs(int.from_bytes(volt_word(r), "little") - v) <= 3:
                break
        assert abs(cable()[3] - stock(v)) <= 2, (v, cable()[3], stock(v))
    assert cable()[3] == 100
    pins(True, False)
    assert cable()[3:5] == bytes([99, 7 | 8])
    pins(True, True)
    assert cable()[3:5] == bytes([100, 5 | 8])
    volts(20), r.ms(1024 * 12)
    assert cable()[3] == 0


def volt_word(r):
    """Where our firmware keeps what it measured: found by its place in struct state."""
    return r.ram(tool_state("volts"), 4)


def tool_state(name):
    """Addresses in struct state, worked out from firmware/custom.c."""
    text = (ROOT / "firmware" / "custom.c").read_text("utf-8")
    body = text[text.index("struct state {"):].split("};")[0]
    at, sizes = 0, {"uint8_t": 1, "uint16_t": 2, "uint32_t": 4}
    known = {"REPORT": 32, "SLOTS": 126, "NUM_LEDS": 81, "NUM_LEDS * 3": 243}
    import re
    for kind, names in re.findall(r"^\s+(uint\d+_t)\s+([^;]+);", body, re.M):
        for one in names.split(","):
            m = re.match(r"\s*(\w+)(?:\[(.+)\])?", one)
            at = -(-at // sizes[kind]) * sizes[kind]
            if m[1] == name:
                return 0x2000E100 + at
            at += sizes[kind] * (known[m[2]] if m[2] else 1)
    raise AssertionError(name)


def test_saving_during_live_colours():
    """Whatever the keyboard saves or loads meanwhile, its own effect stays the user's, and the colours stay on."""
    r = Radio()
    flash = lambda at, n=1: bytes.fromhex(io.q("READ", f"{at:x}", f"{n:x}"))
    def saved():
        for _ in range(4):
            r.poke(0x20000018, 0)
            io.q("SITE", SAVE, 1)
    r.tell(7, 5, 2, 2)                                                      # (the checksum is ignored here by the stock code)
    r.poke(0x200000F0, 4), saved()
    assert flash(0x28008) == b"\5" and r.ram(MODE) == b"\5", r.ram(MODE)
    level = r.ram(LEVEL + 13)[0]
    r.tell(0x6B, 0xFF, 1, 1)
    want = r.send([(31, 0, 31)] * 81, True)
    r.ms(6)
    r.tell(3, 0, 3), saved()
    assert flash(0x28002) == b"\3" and flash(0x28008) == b"\5" and flash(0x28042 + 13)[0] == level and r.own() == (13, 4, 75)
    r.poke(LEVEL + 13, 2), r.poke(LIGHT, 40)                                # dimmed with Fn
    r.tell(4, 1), saved()
    assert flash(0x28000) == b"\1" and flash(0x28008) == b"\5" and r.own() == (13, 2, 40) and r.status()[5] == 1
    r.ms(6)
    assert r.picture() == want
    r.ms(3002)
    assert r.own()[0] == 5 and r.ram(LIGHT)[0] == (0, 20, 40, 60, 75)[r.ram(LEVEL + 5)[0]]
    assert flash(0x28008) == b"\5"


def switch_settings():
    """Press and release points, rapid trigger, dead zones and switch types, with the commands the app sends."""
    k, _ = kb()
    ask = lambda *head, data=b"": k.feature(tool.NORMAL, vendor8(*head, data=data))
    table = lambda kind, pages: b"".join(ask(0xE5, kind, 1, p) for p in range(pages))
    words = lambda kind: [int.from_bytes(table(kind, 4)[i * 2:][:2], "little") for i in range(126)]

    def saved():                                        # what the main loop does after a command with the "save" mark
        for _ in range(4):
            io.q("RPOKE", "20000018", "00")
            assert io.q("CALL", "080072b0") == "ok"

    def put(kind, slot, value):                         # changes one key by sending the whole page it is on
        wide, per = kind not in (7, 0xFB), 28 if kind not in (7, 0xFB) else 56
        now, page = words(kind) if wide else list(table(kind, 2)[:126]), slot // per
        now[slot] = value
        part = (now + [0, 0])[page * per:][:per]
        ask(0x65, kind, 1, page, data=b"".join(v.to_bytes(2, "little") for v in part) if wide else bytes(part))
        if kind != 0xFB:                                # the top dead zone is reported only once it is saved
            assert (words(kind) if wide else list(table(kind, 2)[:126])) == now, (kind, slot)

    def save():
        ask(0x65, 7, 0, A, 1, data=table(7, 2)[A:A + 1])
        saved()

    A, D, LAST = 9, 21, 95
    assert io.q("CALL", "0800fac4") == "ok"             # part of the start that the emulator leaves out: loads the switch types
    depth = lambda slot, *d: io.q("DEPTH", slot, *d)
    assert [set(words(i)) for i in (0, 1, 2, 3, 6)] == [{400}, {400}, {60}, {60}, {60}]
    assert set(table(7, 2)[:126]) == set(table(0xFB, 2)[:126]) == set(table(0xFC, 2)[:126]) == {0}
    assert depth(A, 0, 399, 401, 600, 401, 399, 0) == "0011100"                 # 2.00 mm
    put(0, A, 100), put(1, A, 60), put(0, LAST, 100), put(1, LAST, 100)
    assert depth(A, 0, 101, 401, 0) == "0010"                                   # not before it is saved
    save()
    for slot in (A, LAST):
        assert depth(slot, 0, 99, 101, 600) == "0011", slot
    assert depth(A, 99, 61, 59, 0) == "1100" and depth(LAST, 101, 99, 0) == "100"       # release point
    assert depth(D, 0, 399, 401, 0) == "0010"
    # rapid trigger: 0.1 mm down, 0.2 mm up, only for A
    put(7, A, 0x80), put(2, A, 20), put(3, A, 40)
    save()
    assert depth(A, 0, 101, 300, 261, 259, 200, 219, 221, 182, 180, 60, 79, 81, 30) == "01110001100010"
    assert depth(A, 19, 40, 99, 101, 0) == "00010"                              # only the top 0.1 mm starts over
    assert depth(A, 0, 300, 669, 671, 720, 671, 669, 620, 0) == "011111000"     # never released in the bottom dead zone
    # dead zones
    put(0xFB, A, 60), put(6, D, 200)
    save()
    assert table(0xFB, 2)[A] == 60 and sum(table(0xFB, 2)[:126]) == 60
    assert depth(A, 0, 101, 159, 161, 300, 259, 100, 121, 81, 79, 100, 0) == "000110010000"      # comes on top of the press point
    assert depth(D, 0, 399, 401, 399, 0) == "00100"
    # Switch types. Every save stores a list that the keyboard does not fill in itself, so always send all of it. A third page
    # would spill over into the top dead zones; there are no keys there.
    top = table(0xFB, 2)
    for number, curve in (0, 0), (1, 1), (2, 1), (3, 1), (4, 6), (5, 2), (46, 0):
        now = bytearray(table(0xFC, 2)[:112])
        now[A] = now[LAST] = number
        ask(0x65, 0xFC, 1, 0, 0, data=now[:56])
        ask(0x65, 0xFC, 1, 1, 1, data=now[56:])
        saved()
        assert table(0xFC, 2)[:112] == now and sum(now) == 2 * number and table(0xFB, 2) == top, number
        assert int(io.q("RAM", f"{0x20001480 + 0x425D + A:x}", "1"), 16) == curve, number
    all_of_it = lambda: [words(i) for i in (0, 1, 2, 3, 6)] + [table(i, 2)[:112] for i in (7, 0xFB, 0xFC)]
    everything = all_of_it()
    # only the active profile changes, and all of it is still there without power
    h = io.open({"pid": 0x5030, "page": 0xFFFF, "feature": 65})
    for active in (0, 2, 0):                            # the app asks with a number that is never the answer, and reads twice
        io.q("RPOKE", "20007fcc", f"{active:02x}")
        assert ask(0x84, 0xFF)[:2] == bytes([0x84, active]) and h.get_feature()[:2] == bytes([0x84, active])
    h.close()
    io.q("POWER")
    io.sleep(1)
    assert io.q("CALL", "0800fac4") == "ok"
    assert all_of_it() == everything
    other = bytes.fromhex(io.q("READ", "34800", "200"))
    assert set(other[:126]) <= {0, 0xFF}


def test_switch_settings_official():
    switch_settings()


def test_switch_settings_ours():
    k, u = kb()
    assert k.install() is True
    switch_settings()


def app_commands(ours):
    """Profiles, sleep times, calibration, key depth, key maps and the factory reset, the way the app uses them."""
    k, _ = kb()
    if ours:
        k, _ = kb()
        assert k.install() is True
    ask = lambda *head, data=b"": k.feature(tool.NORMAL, vendor8(*head, data=data))
    words = lambda b: [int.from_bytes(b[i:i + 2], "little") for i in range(0, len(b), 2)]
    table = lambda kind, pages: b"".join(ask(0xE5, kind, 1, p) for p in range(pages))
    ram = lambda at, n: bytes.fromhex(io.q("RAM", f"{at:x}", f"{n:x}"))
    flash = lambda at, n: bytes.fromhex(io.q("READ", f"{at:x}", f"{n:x}"))

    def saved():
        for _ in range(6):
            io.q("RPOKE", "20000018", "00")
            assert io.q("CALL", "080072b0") == "ok"

    assert io.q("CALL", "0800fac4") == "ok"
    # profiles
    for p in (2, 3, 0):
        ask(0x04, p)
        saved()
        assert ask(0x84, 0xFF)[1] == p and flash(0x28000, 1)[0] == p
    # sleep times: Bluetooth, 2.4 GHz, Bluetooth deep, unused
    r = ask(0x91, 0xFF)
    assert r[1:3] == b"\0\0" and words(r[8:16]) == [120, 120, 1800, 1800], r.hex()
    ask(0x11, 0, 0, data=b"".join(v.to_bytes(2, "little") for v in (300, 0, 3600, 1800)))
    saved()
    assert words(ask(0x91, 0xFF)[8:16]) == [300, 0, 3600, 1800] and words(flash(0x28014, 10)) == [0, 300, 3600, 0, 1800]

    # calibration: all keys released, then each pressed to the bottom
    A, D, REST, DEEP = 9, 21, 2600, 1700
    before = flash(0x32000, 0x1000)
    ask(0x1C, 1)
    for slot in range(90):
        io.q("SENSE", slot, REST + slot, REST + slot + 2)
    ask(0x1C, 0)
    saved()
    rest = words(flash(0x32000, 180))
    assert rest == [REST + s + 1 for s in range(90)] and flash(0x327FD, 3) == b"\x01\x55\xaa"
    assert words(table(0xFF, 3))[:90] == rest, "readings"
    ask(0x1E, 1)
    print("pressing A:", io.q("SENSE", A, 2500, 2300, 2100, 1900, DEEP, DEEP, 1900, 2300, REST + A, REST + A))
    print("only a little:", io.q("SENSE", D, 2400, 2200, REST + D, REST + D))
    ask(0x1E, 0)
    saved()
    deep = words(flash(0x32800, 180))
    print("deepest", deep[A], deep[D], flash(0x32FFD, 3).hex())
    assert deep[A] == DEEP and deep[D] != 2200 and flash(0x32FFD, 3) == b"\x01\x55\xaa"
    # key depth, also in between
    d = [int(x) for x in io.q("SENSE", A, 2500, 2300, 2100, 1900, 1800, DEEP).split()]
    assert d == sorted(d) and d[-1] >= 690 and words(table(0xFE, 3))[A] == d[-1], d
    assert words(table(0xFF, 3))[A] == DEEP
    io.q("SENSE", A, 1900, 2300, REST + A, REST + A)
    assert set(table(0xFE, 3)) == {0}

    # key maps
    CAPS = 3
    def read(kind, *head):
        return b"".join(ask(kind, *(page if x is None else x for x in head)) for page in range(8))
    normal, fn = lambda p: read(0x8A, p, 0xFF, None, 0), lambda v=0: read(0x90, 0, v, 0xFF, None)
    old, oldfn = normal(0), fn()
    assert old[CAPS * 4:][:4].hex() == "00003900" and oldfn[A * 4:][:4] == bytes(4)
    def write(new, newfn=None):
        for page in range(10):
            part = new[page * 56:][:56]
            ask(0x0A, 0, 0xFF, page, len(part), 1 if page == 9 else 0, 0, data=part)
        saved()
        if newfn:
            for page in range(10):
                part = newfn[page * 56:][:56]
                ask(0x10, 0, 0, 0xFF, page, len(part), 1 if page == 9 else 0, data=part)
            saved()
    new, newfn = bytearray(old), bytearray(oldfn)
    new[CAPS * 4:CAPS * 4 + 4] = bytes.fromhex("0000e000")      # Caps: Ctrl
    new[A * 4:A * 4 + 4] = bytes.fromhex("00e0e106")            # A: Ctrl + Shift + C
    new[D * 4:D * 4 + 4] = bytes(4)                             # D: nothing
    newfn[A * 4:A * 4 + 4] = bytes.fromhex("0000003a")          # Fn + A: F1
    write(new, newfn)
    assert normal(0) == new and fn() == newfn and normal(1) == old and fn(1) == read(0x90, 0, 1, 0xFF, None)
    report = lambda: ram(0x20000048, 5).hex()
    press = lambda slot, want, back="0000000000": (io.q("DEPTH", slot, 600), report(), io.q("DEPTH", slot, 0), report())[1::2] == (want, back)
    assert press(CAPS, "0100000000") and press(D, "0000000000"), "Ctrl, nothing"
    assert press(A, "0300060000"), "shortcut"
    FN = 65
    io.q("DEPTH", FN, 600)
    assert press(A, "00003a0000"), "Fn + A"
    io.q("DEPTH", FN, 0)
    assert press(A, "0300060000")
    # each profile has its own map; the Fn layer is shared
    ask(0x04, 1)
    saved()
    assert press(CAPS, "0000390000") and normal(1) == old
    ask(0x04, 0)
    saved()
    assert press(CAPS, "0100000000")
    if ours:                                                    # live colours go on while the profile changes
        live = lambda *b: (io.q("WR3", bytes(b).ljust(32, b"\0").hex()), bytes.fromhex(io.q("RD3")))[1]
        live(0x07, 0x41, 1, 0)
        assert live(0x08, 0x41)[2] == 1
        ask(0x04, 1)
        saved()
        print("live colours after a profile change:", live(0x08, 0x41)[2], "saved effect", flash(0x28008, 1)[0])
        assert live(0x08, 0x41)[2] == 1
    # factory reset
    ask(0x03, 0, 3)
    saved()
    io.q("ADV", 100)
    ask(0x01)
    saved()
    assert ask(0x84, 0xFF)[1] == 0 and ask(0x83, 0, 0xFF)[2] == 0 and normal(0) == normal(1) == old and fn() == oldfn
    assert words(ask(0x91, 0xFF)[8:16]) == [120, 120, 1800, 1800]
    assert words(flash(0x32000, 180)) == rest and words(flash(0x32800, 180)) == deep, "calibration stays"


def test_app_commands_official():
    app_commands(False)


def test_app_commands_ours():
    app_commands(True)


def test_reinstall_over_itself():
    k, u = kb()
    assert k.install() and k.install() and flash_is("custom", CONFIRMED)


def undone(u, k):
    assert k.install() is False
    assert flash_is("official") and io.q("LIST") == "app0" and "official firmware is running" in u.lines[-1]


def test_new_firmware_has_no_usb():
    io.q("SICK", "nousb")
    k, u = kb()
    io.on_official = lambda: io.q("SICK")               # only the new firmware is broken
    undone(u, k)


def test_new_firmware_lacks_openrgb_interface():
    io.q("SICK", "noif3")
    k, u = kb()
    undone(u, k)


def test_user_says_no():
    k, u = kb("no")
    undone(u, k)


def test_user_says_nothing():
    """The Python tool's own question is replaced here, so only the app can show this."""
    if App.program:
        k, u = kb("never")
        undone(u, k)
        assert any("no answer" in x for x in u.lines)


def test_app_sees_the_firmware():
    if not App.program:
        return
    k, u = kb()
    look = lambda: k.run("look")
    assert "Kind = Official," in look(), look()
    io.wrong_id = True
    assert "Kind = NotSupported," in look(), look()
    io.wrong_id = False
    assert k.install() is True
    assert "Kind = Custom, Version = 6," in look(), look()
    k.to_update()
    assert "Kind = UpdateMode," in look(), look()
    io.sleep(60)
    k.restore()
    assert "Kind = Official," in look() and io.q("LIST") == "app0"


def test_tool_closed_during_trial():
    k, u = kb("kill")
    try:
        k.install()
        assert False
    except Killed:
        pass
    assert flash_is("custom", TRIAL) and io.q("LIST") == "app1"
    io.sleep(30)                                        # nobody keeps the trial alive
    assert io.q("LIST") == "boot"
    k.restore()
    assert flash_is("official") and io.q("LIST") == "app0"


def test_power_cut_during_trial():
    k, u = kb("kill")
    try:
        k.install()
    except Killed:
        pass
    io.q("POWER")
    assert io.q("LIST") == "boot"
    k.restore()
    assert flash_is("official")


def test_power_cut_while_confirming():
    k, u = kb("kill")
    try:
        k.install()
    except Killed:
        pass
    io.q("POKE", "4800", "ff" * 8)                      # marker erased, confirmation not written yet
    io.q("POWER")
    assert io.q("LIST") == "app1" and info()["wdt"] == "true" and flash_is("custom", TRIAL)
    io.sleep(30)
    assert io.q("LIST") == "boot"


def test_start_is_always_on_trial():
    """Between accepting the firmware and the first test nothing else may be possible than a trial."""
    k, u = kb()
    k.to_update()
    k.write(tool.Firmware("custom"))
    assert io.q("LIST") == "app1" and flash_is("custom", TRIAL) and info()["wdt"] == "true"
    io.sleep(24)
    assert io.q("LIST") == "app1"
    io.sleep(3)
    assert io.q("LIST") == "boot"


def faulty(faults, tick=2, only_reply=False):
    def run():
        io.q("TICK", tick)
        k, u = kb()
        io.faults = dict(faults)
        k.restore()
        assert not io.faults, "fault not reached"
        assert any("Attempt 1:" in x for x in u.lines)
        assert any("sent again" in x for x in u.lines) != only_reply, u.lines
        assert flash_is("official") and io.q("LIST") == "app0"
    return run


test_chunk_lost = faulty({700: "lose"})
test_chunk_lost_slow_timer = faulty({700: "lose"}, 4)
test_last_chunk_lost = faulty({1972: "lose"})
test_two_chunks_lost = faulty({5: "lose", 900: "lose"})
test_chunk_corrupted = faulty({1: "corrupt"})
test_chunk_twice = faulty({1200: "twice"})
test_start_packet_lost = faulty({"begin": "lose"})
test_end_packet_lost = faulty({"end": "lose"}, only_reply=True)
test_end_packet_error = faulty({"end": "error"}, only_reply=True)
test_end_reply_lost = faulty({"end": "deaf"}, only_reply=True)
test_windows_reports_error = faulty({300: "error"})
test_unplugged_while_writing = faulty({1500: "unplug"})


def test_gives_up_after_four():
    k, u = kb()
    io.always = {3: "lose"}
    short = tool.Firmware("official")
    try:
        k.to_update()
        k.write(short)
        assert False
    except tool.Problem as e:
        assert "four times" in str(e)
    io.always, io.faults = {}, {}
    assert io.q("LIST") == "boot"
    k.restore()
    assert flash_is("official")


def test_tool_killed_while_writing_then_restarted_at_once():
    k, u = kb()
    io.faults = {1000: "kill"}
    try:
        k.restore()
        assert False
    except Killed:
        pass
    kb()[0].restore()
    assert flash_is("official") and io.q("LIST") == "app0"


def nothing_sent(expect, sent=0):
    before = io.q("READ", "0", "28000"), io.sent
    try:
        kb()[0].install()
        assert False, "was not refused"
    except tool.Problem as e:
        assert expect in str(e), str(e)
    assert (io.q("READ", "0", "28000")) == before[0] and io.sent - before[1] <= sent


def test_refuses_other_device():
    io.wrong_id = True
    nothing_sent("not the supported", 1)


def test_refuses_two_keyboards():
    io.extra = [{"pid": 0x5030, "page": 0xFFFF, "feature": 65, "path": "second"}]
    nothing_sent("More than one")


def test_refuses_changed_file():
    path, sha = tool.IMAGES["custom"]
    try:
        tool.IMAGES["custom"] = (tool.IMAGES["official"][0], sha)
        nothing_sent("not the file")
    finally:
        tool.IMAGES["custom"] = (path, sha)


def random_faults(seed):
    """Whatever goes wrong, the keyboard must end up with complete firmware or in update mode."""
    r = random.Random(seed)
    for round_ in range(3):
        io.fresh()
        k, u = kb()
        io.faults = {r.randrange(1, 1973): r.choice(["lose", "corrupt", "twice", "error", "unplug"])
                     for _ in range(r.randrange(1, 4))}
        plan = dict(io.faults)
        try:
            k.restore()
            ok = flash_is("official") and io.q("LIST") == "app0"
        except tool.Problem:
            ok = io.q("LIST") == "boot"
        assert ok, plan


test_random_faults_1, test_random_faults_2, test_random_faults_3, test_random_faults_4 = (
    lambda s=s: random_faults(s) for s in (75, 76, 77, 78))


def main():
    global io, FILES_ON_DISK
    FILES_ON_DISK = {k: str(v[0]).replace("\\", "/") for k, v in tool.IMAGES.items()}
    port = pathlib.Path(sys.argv[1])
    for _ in range(240):
        if port.exists() and port.read_text():
            break
        time.sleep(0.25)
    io = Emulated(int(port.read_text()))
    failed = 0
    tests = [(n, t) for n, t in globals().items() if n.startswith("test_") and callable(t)]
    if len(sys.argv) > 3:
        App.program = sys.argv[3]
        about_settings = ("rate", "socd", "radio", "battery", "saving", "switch_settings", "app_commands")
        tests = [x for x in tests if not any(a in x[0] for a in about_settings)]
    if len(sys.argv) > 2:
        part, _, parts = sys.argv[2].partition("/")
        tests = tests[int(part) - 1::int(parts)] if parts else [x for x in tests if part in x[0]]
    for name, test in tests:
        start = time.time()
        io.fresh()
        try:
            test()
            assert healthy(), "emulator noticed: " + io.q("INFO")
            print(f"PASS {name}  ({time.time() - start:.0f} s)", flush=True)
        except (AssertionError, tool.Problem, OSError, Killed) as e:
            failed += 1
            tb = e.__traceback__
            while tb.tb_next:
                tb = tb.tb_next
            print(f"FAIL {name}: {type(e).__name__} {str(e)[:300]} (line {tb.tb_lineno}) {io.q('LIST')} {io.q('INFO')[:200]}", flush=True)
    print("RESULT:", "ALL PASS" if not failed else f"{failed} FAILED")
    io.f.write("QUIT\n")
    io.f.flush()


main()
