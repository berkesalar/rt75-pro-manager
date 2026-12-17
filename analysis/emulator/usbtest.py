"""Scenario and checks for the firmware emulator (RyDirect.java).

  usbtest.py make  <script.txt>                     write what Windows and OpenRGB 1.1 would send
  usbtest.py check <script.txt> <stock.tsv> <patched.tsv>
Expected values are worked out here from OpenRGB's source and the LED map, not from the firmware.
"""
import json
import pathlib
import random
import re
import struct
import sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT / "firmware" / "keyboard"))
import layout

KEYS = sorted(layout.load_keys(), key=lambda k: k["cell"])
LED = {k["slot"]: k["led"] for k in json.loads((ROOT / "firmware" / "keyboard" / "rt75-led-map.json").read_text("utf-8-sig"))["keys"]}
CODES = {k["slot"]: k["b2"] for k in json.loads((ROOT / "firmware" / "keyboard" / "keymap.json").read_text("utf-8-sig"))}
MODE, LEVELS, LEDSTATE, PICTURE, PACKET, DIRTY = 0x20007FD4, 0x2000800E, 0x20009084, 0x20008CB8, 0x20008E38, 0x200000F0
N = len(KEYS)
ops, tags = [], []
UDEV = 0x20007868                       # USB library state
EXPECTED_RAM = {"handler tables": (UDEV + 4, UDEV + 12), "endpoint 4 state": (UDEV + 0xBC, UDEV + 0xE8)}


def op(tag, text):
    ops.append(text)
    tags.append(tag)


def setup(tag, t, r, v, i, n, data=None):
    op(tag, "SETUP " + struct.pack("<BBHHH", t, r, v, i, n).hex() + (" " + data.hex() if data else ""))


def report(tag, data, collect=True):
    """hid_write (SET_REPORT, because there is no interrupt OUT endpoint) followed by hid_read"""
    data = bytes(data) + bytes(32 - len(data))
    setup(tag + ":write", 0x21, 9, 0x0200, 3, 32, data)
    if collect:
        op(tag, "COLLECT 4")


def rgb2hsv(r, g, b):               # OpenRGB qt/hsv.cpp, then CmdSendLEDs' scaling
    m, top = min(r, g, b), max(r, g, b)
    d = top - m
    if d == 0:
        return 0, 0, top
    trunc = lambda a: int(a * 60 / d)
    h = trunc(g - b) if r == top else trunc(b - r) + 120 if g == top else trunc(r - g) + 240
    h += 360 if h < 0 else 0
    return int(h * (256 / 360)) & 255, int((256 * d - 8) / top), top


def picture(seed):
    if seed == "basic":
        base = [(255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 255), (0, 0, 0), (255, 110, 0), (128, 128, 128),
                (255, 0, 255), (0, 255, 255), (255, 255, 0), (10, 5, 1)]
        return [base[i % len(base)] for i in range(N)]
    r = random.Random(seed)
    return [tuple(r.randrange(256) for _ in range(3)) for _ in range(N)]


def send_leds(tag, colours):
    for s in range(0, N, 9):
        part = colours[s:s + 9]
        report(f"{tag}:{s}", [7, 0x42, s & 255, s >> 8, len(part)] + [x for c in part for x in rgb2hsv(*c)])


BURSTS = []                             # (arguments of BURST)
RATES = []                              # (arguments of RATE, in usbtest's order)


def rate_steps():
    """Key changes far faster than the slow rates, then slower; see rate() in RyDirect.java"""
    def rate(setting, first=100, speed=0, every=1, ep=1, busy=1):
        interval = 1 << setting >> (3 if speed else 0) if setting <= 6 else 1
        quiet = max(interval, 1) + busy + 8
        active = 300 if every != 1 or busy > 1 else max(24, 4 * interval)
        RATES.append((setting, active + quiet, first, speed, every, ep, busy, quiet))
        op(f"rate{len(RATES) - 1}", "RATE " + " ".join(map(str, RATES[-1])))
    for setting in range(7):
        rate(setting)
    for setting in (3, 6):
        rate(setting, ep=2)
    for setting in (7, 8, 30, 255):     # nonsense in the settings: stock behaviour
        rate(setting)
    for setting in (3, 6):
        rate(setting, first=16384 - 20)             # the frame number wraps
        rate(setting, every=100)                    # slower than the rate: every change goes out at once
        rate(setting, speed=3)                      # full speed, steps of 1 ms
        rate(setting, busy=90)                      # the PC collects late
        rate(setting, every=0)                      # nothing to send
    rate(0, every=100)
    rate(0, speed=3)
    for kind in ("knob", "macro"):      # 3 clicks or letters: press and release 1 ms apart
        for setting, skip in [(s, 0) for s in range(7)] + [(6, 1)]:
            BURSTS.append((kind, setting, 3, 64 + 7 * max(8, 1 << setting), skip))
            op(f"burst{len(BURSTS) - 1}", "BURST " + " ".join(map(str, BURSTS[-1])))


SAVED = 0x08027800                      # where our firmware keeps the groups, 512 bytes per profile
LAST, FIRST, NONE, ORDER, DEEPEST = range(1, 6)
SLOT = {}                               # slots by key name, the left one of two
for k in KEYS:
    SLOT.setdefault(k["name"].upper(), k["slot"])
W, A, S, D, Q, E, SPACE = (SLOT[n] for n in ("W", "A", "S", "D", "Q", "E", "SPACE"))
SOCD = []                               # (name, groups of each profile, events)


def groups_block(groups, on=1):
    """The bytes our firmware saves for one profile. groups: [(rule, slots)]"""
    body = b"".join(bytes([rule, len(slots), 1, 2, 3, *slots]) for rule, slots in groups)
    return (b"SCD1" + struct.pack("<BBH", on, 0, len(body)) + body).ljust(512, b"\xFF")


def socd_steps():
    keymap = bytearray(0x200)
    for k in json.loads((ROOT / "firmware" / "keyboard" / "keymap.json").read_text("utf-8-sig")):
        struct.pack_into("<I", keymap, k["slot"] * 4, k["type"] | k["b1"] << 8 | k["b2"] << 16 | k["b3"] << 24)
    plain = [s for s in (k["slot"] for k in KEYS) if CODES.get(s, 0) and CODES[s] < 0xE0 and 4 <= CODES[s] < 0x65]

    def run(name, profiles, events):
        SOCD.append((name, profiles, events))
        op(f"socd{len(SOCD) - 1}:map", "KEYMAP " + keymap.hex())
        blob = b"".join(b"\xFF" * 512 if p is None else groups_block(*p) if isinstance(p, tuple) else groups_block(p) for p in profiles)
        op(f"socd{len(SOCD) - 1}:save", f"POKE {SAVED:x} {blob.hex()}")
        op(f"socd{len(SOCD) - 1}:keys", "KEYS " + ",".join(events))

    def random_presses(r, pool, n, most=6):
        held, out = [], []
        for _ in range(n):
            if held and (len(held) == min(most, len(pool)) or r.random() < 0.45):
                out.append(f"{held.pop(r.randrange(len(held)))}:0")
            else:
                s = r.choice([s for s in pool if s not in held])
                held.append(s)
                out.append(f"{s}:1")
        return out + [f"{s}:0" for s in held]

    r = random.Random(1)
    for rule in (LAST, FIRST, NONE, ORDER):
        run(f"pair, rule {rule}", [[(rule, [A, D])]] + [None] * 3, ["%d:1" % A, "%d:1" % D, "%d:0" % D, "%d:1" % D, "%d:0" % A, "%d:0" % D])
        run(f"five keys, rule {rule}", [[(rule, [W, A, S, D, SPACE])]] + [None] * 3, random_presses(r, [W, A, S, D, SPACE, Q], 60))
        some = r.sample(plain, 24)
        cut = [some[:2], some[2:5], some[5:9], some[9:16]]
        run(f"four groups, rule {rule} and others", [[(rule if i % 2 == 0 else r.randint(1, 4), g) for i, g in enumerate(cut)]] + [None] * 3,
            random_presses(r, some, 80))
    many = r.sample(plain, 2 * (len(plain) // 2))
    run("the most groups there can be", [[(LAST, many[i:i + 2]) for i in range(0, len(many), 2)]] + [None] * 3, random_presses(r, many, 40))
    run("all keys in one group", [[(LAST, many)]] + [None] * 3, random_presses(r, many, 40))
    for name, profiles in (("no groups", [None] * 4), ("switched off", [([(LAST, [A, D])], 0)] * 4), ("other keys", [[(LAST, [W, S])]] * 4),
                           ("only in another profile", [None, [(LAST, [A, D, Q, E])], None, None])):
        run("like stock: " + name, profiles, random_presses(random.Random(5), [A, D, Q, E, SPACE], 40))
    run("each profile its own", [[(LAST, [A, D])], [(FIRST, [A, D])], None, [(NONE, [A, D])]],
        [x for p in range(4) for x in (f"p{p}", f"{A}:1", f"{D}:1", f"{A}:0", f"{D}:0")])
    run("profile changed while keys are held", [[(LAST, [A, D])], None, None, None],
        [f"{A}:1", f"{D}:1", "p1", f"{D}:0", f"{A}:0", f"{A}:1", f"{D}:1", "p0", f"{A}:0", f"{D}:0", f"{A}:1", f"{A}:0"])
    # from key travel: the stock code decides what is pressed, in normal mode and with rapid trigger
    for mode in ("00", "80"):
        for rule in (LAST, DEEPEST):
            depth, ev = dict.fromkeys((A, D, W), 0), [f"M{s}={mode}" for s in (A, D, W)]
            for _ in range(70):
                s = r.choice((A, D, W))
                depth[s] = r.choice([d for d in range(0, 701, 70) if d != depth[s]])
                ev += [f"{s}@{depth[s]}", "m"]
            run(f"travel, mode {mode}, rule {rule}", [[(rule, [A, D])]] + [None] * 3, ev + [x for s in (A, D, W) for x in (f"{s}@0", "m")])
    a, d = (lambda v: f"{A}@{v}"), (lambda v: f"{D}@{v}")
    run("deepest: detail", [[(DEEPEST, [A, D])]] + [None] * 3,
        [a(600), "m", d(450), "m", d(575), "m", d(582), "m", d(572), "m", d(578), "m", d(566), "m", d(579), "m", d(581), "m", d(700), "m",
         a(700), "m", d(0), "m", a(0), "m"])


def make():
    op("boot", "BOOT")
    op("poke", f"POKE {MODE:x} 04")
    # Windows: enumeration of the three stock interfaces
    for tag, v, n in (("device", 0x100, 18), ("config9", 0x200, 9), ("config", 0x200, 255), ("qualifier", 0x600, 10),
                      ("lang", 0x300, 255), ("manufacturer", 0x301, 255), ("product", 0x302, 255), ("serial", 0x303, 255)):
        setup(tag, 0x80, 6, v, 0, n)
    setup("address", 0, 5, 7, 0, 0)
    setup("configure", 0, 9, 1, 0, 0)
    for i in (0, 1, 2):
        setup(f"idle{i}", 0x21, 0x0A, 0, i, 0)
        setup(f"hid{i}", 0x81, 6, 0x2100, i, 9)
        setup(f"report{i}", 0x81, 6, 0x2200, i, 255)
    op("ram", "MEM 20000000 56832")                     # every RAM byte is compared with stock, see EXPECTED_RAM
    op("irqmask", "MEM 4004081c 4")
    op("ep3ctl", "MEM 40040960 4")
    op("ep4ctl", "MEM 40040980 4")
    for i in (1, 2, 3):
        op(f"stock-in{i}", f"COLLECT {i}")
    for v in (1, 2, 0):
        setup("capslock", 0x21, 9, 0x200, 0, 1, bytes([v]))
    for body in ([0x8F], [0x87], [0x93], [0x8A, 0, 255, 1], [7, 5, 2, 3, 7, 1, 2, 3]):      # YUNZII's own commands
        p = bytearray(body + [0] * (64 - len(body)))
        ck = 8 if p[0] == 7 else 7
        p[ck] = 255 - sum(p[:ck]) & 255
        setup("vendor", 0x21, 9, 0x300, 2, 64, bytes(p))
        op("vendor-run", "HANDLER")
        setup("vendor-read", 0xA1, 1, 0x300, 2, 64)
    op("ram", "MEM 20000000 56832")
    op("poke", f"POKE {DIRTY:x} 00")
    op("poke", f"POKE {MODE:x} 04")
    # the new interface
    setup("idle3", 0x21, 0x0A, 0, 3, 0)
    setup("hid3", 0x81, 6, 0x2100, 3, 9)
    setup("report3", 0x81, 6, 0x2200, 3, 0x62)
    # OpenRGB: QMKVialRGBController constructor, in order
    report("via", [1])
    report("vial", [0xFE, 0])
    report("info", [8, 0x40])
    report("effects0", [8, 0x42, 0, 0])
    report("effects1", [8, 0x42, 41, 0])
    report("count", [8, 0x43])
    for i, k in enumerate(KEYS):
        report(f"led{i}", [8, 0x44, i, 0])
        report(f"key{i}", [4, 0, *divmod(k["cell"], 16)])
    report("mode-before", [8, 0x41])
    # Direct mode and two frames
    report("direct", [7, 0x41, 1, 0, 0, 0, 0, 0])
    op("black", f"MEM {PICTURE:x} 384")
    report("mode-after", [8, 0x41])
    op("state", f"MEM {MODE:x} 1")
    op("dirty", f"MEM {DIRTY:x} 1")
    for f in ("basic", 2):
        send_leds(f"frame-{f}", picture(f))
        op(f"pic-{f}", f"MEM {PICTURE:x} 384")
        op(f"leds-{f}", "RENDER")
    report("direct-again", [7, 0x41, 1, 0])
    op("kept", f"MEM {PICTURE:x} 384")
    # things that must be refused
    op("guard", "HASH")
    op("guard-a", f"MEM {PICTURE - 0xCB8:x} {0x1400}")
    for body in ([7, 0x42, 80, 0, 9], [7, 0x42, 0, 0, 10], [7, 0x42, 255, 255, 9], [7, 0x42, 0, 1, 9], [7, 0x41, 2, 0],
                 [5, 0, 0, 0, 1, 2], [6], [0x0A], [0x0B], [0xFE, 6], [0xFE, 7], [9, 0], [0x7F, 0x55, 0xAA, 0x55, 0xAA],
                 [0, 0], [8, 0x45], [0xFF], [0x7E, 1, 2, 3, 2],
                 [0x7E, 0x54, 0x52, 0x59, 3]):
        report("refused", body + [0x55] * (32 - len(body)))
    report("bad-led", [8, 0x44, 81, 0])
    report("bad-key", [4, 0, 9, 9])
    op("guard-b", f"MEM {PICTURE - 0xCB8:x} {0x1400}")
    for n in (64, 31, 33, 1):
        setup("stall", 0x21, 9, 0x200, 3, n, bytes(n))
    setup("stall", 0x81, 6, 0x2300, 3, 9)
    setup("stall", 0x81, 6, 0x2200, 4, 9)
    # reply not collected: next command is still obeyed, then everything recovers
    report("uncollected", [1], collect=False)
    report("uncollected2", [7, 0x42, 0, 0, 1, 0, 255, 200], collect=False)
    op("obeyed", f"MEM {PICTURE:x} 3")
    op("late", "COLLECT 4")
    report("recovered", [8, 0x43])
    # user changes effect on the keyboard; OpenRGB "Off"; replug
    op("poke", f"POKE {MODE:x} 05")
    report("mode-user", [8, 0x41])
    report("direct2", [7, 0x41, 1, 0])
    op("state2", f"MEM {MODE:x} 1")
    send_leds("again", picture(3))
    report("off", [7, 0x41, 0, 0])
    op("off-pic", f"MEM {PICTURE:x} 384")
    op("off-leds", "RENDER")
    report("mode-off", [8, 0x41])
    setup("deconfigure", 0, 9, 0, 0, 0)
    op("ep4closed", "MEM 40040980 4")
    setup("configure2", 0, 9, 1, 0, 0)
    report("via2", [1])
    setup("idle-k", 0x21, 0x0A, 0, 0, 0)
    op("stock-in1b", "COLLECT 1")
    report("direct3", [7, 0x41, 1, 0])
    rate_steps()
    socd_steps()


def check(stock_file, patched_file):
    load = lambda f: [ln.rstrip("\n").split("\t") for ln in open(f, encoding="utf-8")]
    stock, pat = load(stock_file), load(patched_file)
    assert len(stock) == len(pat) == len(tags) + 1, (len(stock), len(pat), len(tags))
    fails = 0

    def ok(label, good, note=""):
        nonlocal fails
        fails += not good
        print(("PASS " if good else "FAIL ") + label + (f"  ({note})" if note or not good else ""))

    ok("start-up unpacks the same RAM contents in both", stock[0] == pat[0] and stock[0][1].startswith("ret"))
    rows = [(t, s, p) for t, s, p in zip(tags, stock[1:], pat[1:])]
    find = lambda tag: next(p for t, s, p in rows if t == tag)
    data = lambda tag: bytes.fromhex(find(tag)[1].split()[-1] if find(tag)[1].strip() not in ("IN", "") else "")
    trouble = [(t, p) for t, s, p in rows if any(x in "\t".join(p) for x in ("BAD", "REG", " SP", "limit", "fault"))]
    ok("every call returned with registers and stack intact", not trouble, str(trouble[:2]) if trouble else f"{len(rows)} steps")

    # "steps" is only an instruction count, so it is left out of the comparison
    plain = lambda row: [re.sub(r"steps=\d+", "", x) for x in row]
    before = rows[:next(i for i, t in enumerate(tags) if t == "idle3")]
    same = [t for t, s, p in before if plain(s) != plain(p) and t not in ("ram", "irqmask", "ep4ctl", "boot")]
    ok("stock interfaces, strings, Caps Lock, YUNZII commands: same answers as official firmware except the configuration",
       same == ["config9", "config"], "differs: " + ", ".join(same))
    odd, seen_ram = set(), set()
    for t, s, p in before:
        if t == "ram":
            a, b = bytes.fromhex(s[1]), bytes.fromhex(p[1])
            assert len(a) == len(b) == 56832
            for n, (x, y) in enumerate(zip(a, b)):
                if x != y:
                    name = next((k for k, (lo, hi) in EXPECTED_RAM.items() if lo <= 0x20000000 + n < hi), None)
                    (seen_ram if name else odd).add(name or f"0x{0x20000000 + n:08X}")
    ok("all other RAM identical to official firmware after those", not odd and "handler tables" in seen_ram,
       "differs only in: " + ", ".join(sorted(seen_ram)) if not odd else str(sorted(odd)[:12]))
    word = lambda tag: struct.unpack("<I", data(tag))[0]
    ok("firmware itself opens endpoint 4 like endpoint 3 and enables its interrupt",
       word("irqmask") >> 4 & 1 == 1 and (word("ep3ctl") ^ word("ep4ctl")) & ~(0xF << 22) & 0x3FFCFFFF == 0
       and word("ep4ctl") >> 22 & 15 == 4 and word("ep4ctl") >> 15 & 1 == 1,
       f"mask {word('irqmask'):08x}, ep3 {word('ep3ctl'):08x}, ep4 {word('ep4ctl'):08x}")
    ok("endpoint 4 is closed again when deconfigured", word("ep4closed") >> 15 & 1 == 0, f"{word('ep4closed'):08x}")
    cfg, old = data("config"), bytes.fromhex(next(s for t, s, p in rows if t == "config")[1].split()[-1])
    ok("configuration = stock + one interface", cfg[9:84] == old[9:84] and len(cfg) == 109 == cfg[2] and cfg[4] == 4
       and data("config9") == cfg[:9] and (cfg[0:2], cfg[5:9]) == (old[0:2], old[5:9]),
       cfg[84:].hex(" "))
    i = cfg[84:]
    rd = data("report3")
    ok("new interface: number 3, HID, endpoint 84, report descriptor length",
       (i[2], i[4], i[5], i[20], i[16]) == (3, 1, 3, 0x84, len(rd)) and data("hid3") == i[9:18])
    ok("report descriptor: usage FF60:61, 32 bytes in and out, no report ID",
       rd[:5] == bytes.fromhex("0660ff0961") and rd.count(b"\x95\x20\x75\x08") == 2 and 0x85 not in rd[::1][5:] and rd[-1] == 0xC0)
    sends = [p for t, s, p in rows if len(p) > 2 and p[0] == "COLLECT" and not t.startswith(("stock-in", "late"))]
    ok("every reply: 32 bytes armed on endpoint 4, all reached the FIFO",
       all(p[2] == f"armed=true fill=true size=80020 count=32 fifo={int.from_bytes(bytes.fromhex(p[1])[28:], 'little'):08x}"
           for p in sends), f"{len(sends)} replies" if sends else "none")

    ok("VIA/Vial handshake accepted by OpenRGB", struct.unpack("<H", data("via")[2:4])[0] >= 9
       and struct.unpack("<I", data("vial")[:4])[0] >= 4 and data("vial")[12] & 1 == 1)
    ok("tells our app that the polling rate works", data("vial")[12:] == b"\1\1" + bytes(18))
    ok("effects: Direct, then end", data("effects0")[2:] == b"\x01\0" + b"\xff" * 28
       and data("effects1")[2:] == b"\xff" * 30)
    ok("81 keys reported", struct.unpack("<H", data("count")[2:4])[0] == N == 81)
    bad, seen = [], set()
    for n, k in enumerate(KEYS):
        info, key = data(f"led{n}")[2:8], data(f"key{n}")
        row, col = divmod(k["cell"], 16)
        want = 1 if k["name"] == "Fn" else CODES[k["slot"]]
        if (info[3], info[4], info[5]) != (row, col, 1) or info[0] > 224 or info[1] > 64 or key[5] | key[6] << 8 != want:
            bad.append(k["name"])
        seen.add((info[3], info[4]))
    ok("position and key name of every key", not bad and len(seen) == 81, str(bad))

    ok("before Direct: reports Off; after: Direct", data("mode-before")[2:4] == b"\0\0" and data("mode-after")[2:4] == b"\1\0")
    ok("Direct starts black, uses picture mode, does not request a flash save",
       not any(data("black")) and data("state")[0] == 13 and data("dirty")[0] == 0)

    def lit(spi, led):
        g, r, b = (int("".join("1" if x == 0xF0 else "0" for x in spi[led * 24 + j:led * 24 + j + 8]), 2) for j in (0, 8, 16))
        return r, g, b

    worst = 0
    for f in ("basic", 2):
        pic, spi, sent = data(f"pic-{f}"), bytes.fromhex(find(f"leds-{f}")[2]), picture(f)
        wrong = []
        for c, k in zip(sent, KEYS):
            got = pic[k["slot"] * 3:k["slot"] * 3 + 3]
            # OpenRGB rounds hue down to 1/256 turn: up to 6 steps at full brightness, plus rounding
            err = max(abs(a - b) for a, b in zip(c, got))
            worst = max(worst, err)
            out = ((got[0] * 75 * 0x369D + 0x369D) >> 21, got[1] * 75 // 300, got[2] * 75 // 300)
            if err > 9 or lit(spi, LED[k["slot"]]) != out:
                wrong.append((k["name"], c, tuple(got)))
        used = {k["slot"] for k in KEYS}
        ok(f"frame {f}: right colour on all 81 keys, nothing written elsewhere", not wrong and find(f"leds-{f}")[1] == "0"
           and not any(any(pic[s * 3:s * 3 + 3]) for s in range(128) if s not in used), str(wrong[:3]) if wrong else "")
    exact = all(tuple(data("pic-basic")[k["slot"] * 3:][:3]) == c for c, k in zip(picture("basic"), KEYS)
                if c in ((255, 255, 255), (0, 0, 0), (128, 128, 128)))
    ok("white, grey and black are exact", exact, f"largest colour error from OpenRGB's hue rounding: {worst} of 255")
    ok("choosing Direct again keeps the picture", data("kept") == data("pic-2"))

    refused = [bytes.fromhex(p[1]) for t, s, p in rows if t == "refused"]
    ok("unsupported or out-of-range commands refused without side effects", all(r[0] == 0xFF for r in refused)
       and data("guard-a") == data("guard-b") and data("bad-led")[5:7] == b"\xff\xff" and data("bad-key")[5] == 0, f"{len(refused)} commands")
    stalls = [p[1] for t, s, p in rows if t == "stall"]
    ok("wrong-size reports and unknown requests are stalled", set(stalls) == {"STALL"}, str(len(stalls)))
    ok("uncollected reply: command obeyed, first reply intact, then back to normal",
       data("obeyed")[0] == 200 and bytes.fromhex(find("late")[1])[:3] == b"\x01\x00\x09" and data("recovered")[2] == 81
       if find("late")[1] else False)
    ok("effect changed on the keyboard is noticed, Direct can be taken again",
       data("mode-user")[2] == 0 and data("state2")[0] == 13)
    spi = bytes.fromhex(find("off-leds")[2])
    ok("Off turns all keys dark", not any(data("off-pic")) and all(lit(spi, l) == (0, 0, 0) for l in LED.values())
       and data("mode-off")[2] == 0)
    ok("works again after reconnecting", data("via2")[:3] == b"\x01\x00\x09")

    # ---- polling rate
    def result(p):
        return [int(x) for x in p[1].split(",") if x], int(p[2]), bytes.fromhex(p[3]), p[4]

    stock_all, all_ = ([result(x[i]) for t, *x in rows if t.startswith("rate")] for i in (0, 1))
    gaps = lambda r: [b - a for a, b in zip(r[0], r[0][1:])]
    ok("report routine returned cleanly every time", all(r[3].isdigit() for r in stock_all + all_),
       f"{len(RATES)} runs, at most {max(int(r[3].split()[0]) for r in all_)} instructions with ours, "
       f"{max(int(r[3].split()[0]) for r in stock_all)} in the official firmware")
    fast, notes, wrong, lost, wait = [], [], [], [], []
    for args, s, o in zip(RATES, stock_all, all_):
        setting, steps, first, speed, every, ep, busy, quiet = args
        interval = (1 << setting >> (3 if speed else 0) or 1) if setting <= 6 else 1
        g = gaps(o)
        if setting in (0, 7, 8, 30, 255) and o[:3] != s[:3]:
            wrong.append(("not like stock", args))
        if every == 0:
            wrong += [("sent without a reason", args)] * bool(o[0])
            continue
        if every == 1 and busy == 1:
            if s[0] != list(range(steps - quiet)):
                fast.append(args)
            if set(g) != {interval}:
                wrong.append((args, sorted(set(g))))
            if not speed and first == 100 and ep == 1 and setting <= 6:
                notes.append(f"{8000 // interval} Hz: every {interval * 125} us")
        if min(g) < interval:
            wrong.append(("too close", args))
        if busy > interval and o[:3] != s[:3]:
            wrong.append(("slow PC", args))
        if every == 100 and [f % 100 for f in o[0][1:]] != [0] * (len(o[0]) - 1):
            wait.append(args)
        if every == 100 and len(o[0]) != (steps - quiet + 99) // 100:
            wait.append(args)
        if o[2][2] != o[1]:
            lost.append((args, o[1], o[2].hex()))
    ok("official firmware: full speed at every setting (this is what we fix)", not fast, str(fast[:2]) if fast else "")
    ok("ours: exactly the chosen distance between reports, on both endpoints, also when the frame number wraps", not wrong,
       "; ".join(notes) if not wrong else str(wrong[:4]))
    ok("the PC always ends up with the current state of the keys", not lost, str(lost[:2]) if lost else "")
    ok("a change after a pause is sent at once", not wait, str(wait[:3]) if wait else "")
    def burst(p):
        return [(int(x.split(":")[0]), x.split(":")[1]) for x in p[1].split(",") if x], p[2] if len(p) > 2 else ""
    stock_b, ours_b = ([burst(x[i]) for t, *x in rows if t.startswith("burst")] for i in (0, 1))
    letters = ["01" + (1 << 4 + i).to_bytes(15, "little").hex() for i in range(3)]
    for kind, name in (("knob", "every click of a fast-turned knob"), ("macro", "every key of a fast macro")):
        full = ["03e900", "030000"] * 3 if kind == "knob" else [x for a in letters for x in (a, "01" + "00" * 15)]
        mine = [(a, s, o) for a, s, o in zip(BURSTS, stock_b, ours_b) if a[0] == kind]
        bad = [(a, o) for a, s, o in mine if not a[4] and ([x for _, x in o[0]] != full or o[1]
               or min(y[0] - x[0] for x, y in zip(o[0], o[0][1:])) < 1 << a[1])]
        ok(f"{name} arrives, at the chosen rate, at all seven rates", not bad, str(bad[:1]) if bad else f"{len(full)} reports each")
        ok("    and the official firmware does the same at full speed", all([x for _, x in s[0]] == full and not s[1] for _, s, _ in mine),
           str(mine[0][1]) if any([x for _, x in s[0]] != full for _, s, _ in mine) else "")
        ok("    without our waiting they would be lost (the test can see it)", all([x for _, x in o[0]] != full for a, _, o in mine if a[4]))
    # ---- SOCD groups, against a model written separately from the firmware
    def model(groups, held, order):
        """The keys that count. held: in order of pressing. Rules 1-4 only."""
        out = {s for s in held if not any(s in g for _, g in groups)}
        for rule, g in groups:
            down = [s for s in held if s in g]
            if down and not (rule == NONE and len(down) > 1):
                out.add(down[-1] if rule == LAST else down[0] if rule in (FIRST, NONE) else min(down, key=g.index))
        return out

    def play(row):
        """[(events that reached the firmware, pressed keys, keys in the report)]"""
        steps = []
        for part in row[2].split(";"):
            log, bits, rep = part.split("|")
            bits, rep = bytes.fromhex(bits), bytes.fromhex(rep)
            steps.append((log.split(), {c * 6 + b for c in range(21) for b in range(6) if bits[c] >> b & 1}, {x for x in rep[2:] if x}, rep[0]))
        return steps

    total, same_as_stock, most = 0, [], [0, 0]
    for n, (name, profiles, events) in enumerate(SOCD):
        theirs, ours = next((s, p) for t, s, p in rows if t == f"socd{n}:keys")
        most = [max(most[0], int(theirs[1].split()[0])), max(most[1], int(ours[1].split()[0]))]
        if len(ours) < 3 or not ours[1].isdigit():
            ok(f"SOCD {name}", False, str(ours)[:200])
            continue
        steps, held, down, wrong, profile = play(ours), [], set(), [], 0
        for i, (ev, (log, bits, rep, _)) in enumerate(zip(events, steps)):
            profile = int(ev[1:]) if ev[0] == "p" else profile
            conf = profiles[profile]
            groups = conf if isinstance(conf, list) else []
            held = [s for s in held if s in bits] + [s for s in bits if s not in held]
            for x in log:                               # releases before presses, nothing twice
                s = int(x[1:])
                if (x[0] == "+") == (s in down) or x[0] == "-" and any(y[0] == "+" for y in log[:log.index(x)]):
                    wrong.append((i, ev, log, "order"))
                down ^= {s}
            if rep != {CODES[s] for s in down}:
                wrong.append((i, ev, log, "report", rep))
            if any(len(down & set(g)) > 1 for _, g in groups) and "held" not in name:
                wrong.append((i, ev, log, "two keys at once"))
            if "held" not in name and not any(rule == DEEPEST for rule, _ in groups) and down != model(groups, held, None):
                wrong.append((i, ev, log, sorted(down), sorted(model(groups, held, None))))
            if "rule 5" in name and ev == "m":          # random depths: 70 units apart or equal
                want = {W} & bits
                both = [s for s in held if s != W]
                if both:
                    deep = {s: next(int(e.split("@")[1]) for e in reversed(events[:i]) if e.startswith(f"{s}@")) for s in both}
                    want |= {max(both, key=lambda s: (deep[s], both.index(s)))}
                if down != want:
                    wrong.append((i, ev, deep, sorted(down), sorted(want)))
        total += len(events)
        if name.startswith("like stock") and theirs[2] != ours[2]:
            wrong.append("not like stock")
        if name == "deepest: detail":
            # D takes over within 0.1 mm of A, keeps it until 0.15 mm above, and A pressed equally deep stays the earlier one
            got = [next(iter(x), 0) for x in (steps[i][2] for i in range(1, len(steps), 2))]
            a, d = CODES[A], CODES[D]
            if got != [a, a, a, d, d, d, a, a, d, d, d, a, 0]:
                wrong.append(got)
        if "held" in name and (down or [" ".join(s[0]) for s in steps] != [f"+{A}", f"-{A} +{D}", "", f"-{D}", "", f"+{A}", f"+{D}", "",
                                                                         f"-{A}", f"-{D}", f"+{A}", f"-{A}"]):
            wrong.append([s[0] for s in steps])
        if down:
            wrong.append(("stuck", down))
        if theirs[2] != ours[2]:
            same_as_stock.append(name)
        ok(f"SOCD {name}", not wrong, str(wrong[:2]) if wrong else f"{len(events)} events")
    ok("the official firmware lets several keys of a group through (the test can see it)", len(same_as_stock) >= 18, f"{len(same_as_stock)} runs differ")
    ok("SOCD in total", total > 1000, f"{total} events, at most {most[1]} instructions per event, {most[0]} in the official firmware")
    print("RESULT:", "ALL PASS" if not fails else f"{fails} FAILED")
    return fails


make()
if sys.argv[1] == "make":
    pathlib.Path(sys.argv[2]).write_text("\n".join(ops) + "\n", encoding="ascii")
    print(len(ops), "steps")
else:
    sys.exit(bool(check(sys.argv[3], sys.argv[4])))
