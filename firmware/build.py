r"""Builds the custom firmware from YUNZII's official image. Writes files only; never talks to the keyboard.

usage: python firmware/build.py <official.bin> [<custom.bin>]
Writes the image (default: firmware/RT75PRO_custom_v<VERSION>.bin) and app/Engine/CustomFirmware.json: our compiled code and where it goes, which
the app combines with YUNZII's file itself (app/Engine/CustomFirmware.cs does the same as main() below). Commit that file after a change.
Needs LLVM (clang, ld.lld, llvm-objcopy, llvm-nm): in C:\Program Files\LLVM\bin, or set LLVM to its bin folder.
Another LLVM version may give other bytes; the app then refuses the result until CustomFirmware.json is built again.
"""
import hashlib
import json
import os
import pathlib
import struct
import subprocess
import sys
import tempfile

LLVM = pathlib.Path(os.environ.get("LLVM", r"C:\Program Files\LLVM\bin"))
VERSION = 6                                     # what the Firmware tab calls it; custom.c answers 5 or 6 (radio_rate)
OFFICIAL_SHA = "0F4073EC9EB271F5511DD958DE1AAB7D76E55C60B550E1AEC4513E3DD81D7C78"
BASE, APP, PATCH, GROUPS = 0x08000000, 0x08005000, 0x08023D00, 0x08027800    # GROUPS: the sector where custom.c saves SOCD groups
# where the stock code keeps the addresses of its USB handler tables -> (stock RAM address, our table, entries)
POINTERS = {0x080144F0: (0x20000164, "class_table", 10), 0x080144EC: (0x2000018C, "desc_table", 11)}
RESET, STOCK_RESET = 0x08005204, 0x080054F9     # the application's start address
# calls in the main loop -> (instruction, where it led, our function, keeps a return address)
BRANCHES = {0x0801665E: ("f7fcfe31", 0x080132C4, "send_reports", True), 0x08006324: ("f00cbfce", 0x080132C4, "send_reports", False),
            0x08016676: ("f7f6ff85", 0x0800D584, "every_ms", True), 0x0801667A: ("f003ffd5", 0x0801A628, "turn_knob", True),
            0x0801665A: ("f7fcff19", 0x08013490, "settings_command", True), 0x0800737E: ("f00bfa4b", 0x08012818, "factory_reset", True),
            0x080179F8: ("f7fbbd4a", 0x08013490, "radio_command", False), 0x08016706: ("f7f0fdd3", 0x080072B0, "save_settings", True),
            0x08016662: ("f001fa0b", 0x08017A7C, "send_by_radio", True), 0x0800631C: ("f011bbae", 0x08017A7C, "send_by_radio", False)}
# first instruction of a stock routine -> (the instruction, our function that takes its place)
ENTRIES = {0x08011FFC: ("e92d47f0", "key_event")}
RAM_INIT_ENTRY = 0x08023AC0             # scatter-load entry that unpacks the stock tables: source, 0x20000000, size, ...
EXPECTED = {("class_table", 0): 0x0801491D, ("class_table", 1): 0x08014875, ("class_table", 2): 0x08014965,
            ("class_table", 4): 0x08014885, ("class_table", 5): 0x080148F5, ("desc_table", 2): 0x08015C81,
            ("desc_table", 10): 0x08015E41}

here = pathlib.Path(__file__).resolve().parent


def unpack_ram_init(img):
    """Undo the Arm compiler's compression of the initial RAM contents."""
    src, dst, size, _ = struct.unpack_from("<4I", img, RAM_INIT_ENTRY - BASE)
    assert dst == 0x20000000
    p, out = src - BASE, bytearray()

    def byte():
        nonlocal p
        p += 1
        return img[p - 1]

    while len(out) < size:
        token = byte()
        literals = token & 7 or byte()
        count = token >> 4 or byte()
        for _ in range(literals - 1):
            out.append(byte())
        if token & 8:
            distance = byte()
            for _ in range(count + 2):
                out.append(out[-distance])
        else:
            out += bytes(count)
    return bytes(out)


def branch(where, target, link):
    """Thumb-2 BL or B.W"""
    d = (target & ~1) - (where + 4)
    assert -(1 << 24) <= d < 1 << 24
    s = d >> 24 & 1
    j1, j2 = (~(d >> 23) ^ s) & 1, (~(d >> 22) ^ s) & 1
    return struct.pack("<HH", 0xF000 | s << 10 | d >> 12 & 0x3FF, (0xD000 if link else 0x9000) | j1 << 13 | j2 << 11 | d >> 1 & 0x7FF)


def led_table():
    """C initialisers: slot, x 0-224, y 0-64, row, col, key code; ordered like text, left to right."""
    sys.path.insert(0, str(here / "keyboard"))
    sys.dont_write_bytecode = True
    import layout
    codes = {k["slot"]: k for k in json.loads((here / "keyboard" / "keymap.json").read_text(encoding="utf-8-sig"))}
    rows = []
    for k in sorted(layout.load_keys(), key=lambda k: k["cell"]):
        c = codes[k["slot"]]
        code = 1 if k["name"] == "Fn" else c["b2"]      # 1 is what OpenRGB names "Right Function"
        if not code or (k["name"] != "Fn" and (c["type"], c["b1"], c["b3"]) != (0, 0, 0)):
            sys.exit(f"no plain key code for {k['name']}")
        row, col = divmod(k["cell"], layout.COLS)
        x = round((k["x"] + k["w"] / 2) * 224 / layout.COLS)
        rows.append(f"    {{{k['slot']}, {x}, {round(row * 64 / 5)}, {row}, {col}, {code}}},  /* {k['name']} */"
                    .replace("\\ */", "backslash */"))
    return ("#define NUM_LEDS %d\nstatic const struct { uint8_t slot, x, y, row, col, key; } leds[NUM_LEDS] = {\n%s\n};\n"
            % (len(rows), "\n".join(rows)))


def main():
    official = pathlib.Path(sys.argv[1]).read_bytes()
    out = pathlib.Path(sys.argv[2]) if len(sys.argv) > 2 else here / f"RT75PRO_custom_v{VERSION}.bin"
    if hashlib.sha256(official).hexdigest().upper() != OFFICIAL_SHA:
        sys.exit("input is not the official 251211 image, stopping")
    if len(official) > PATCH - BASE:
        sys.exit("patch address overlaps the official image")
    ram = unpack_ram_init(official)

    with tempfile.TemporaryDirectory() as tmp:
        t = pathlib.Path(tmp)
        (t / "leds.h").write_text(led_table())
        (t / "link.ld").write_text("ENTRY(class_table) SECTIONS { . = 0x%08X; .all : { *(.tables) *(.text*) *(.rodata*) } "
                                   "/DISCARD/ : { *(.ARM.exidx*) *(.comment) } "
                                   ".bad : { *(.data*) *(.bss*) } ASSERT(SIZEOF(.bad) == 0, \"no RAM sections\") }" % PATCH)
        subprocess.run([LLVM / "clang.exe", "--target=thumbv7em-none-eabi", "-mcpu=cortex-m4", "-mfloat-abi=soft", "-Os",
                        "-ffreestanding", "-fno-builtin", "-fomit-frame-pointer", "-Wall", "-Wextra", "-Werror",
                        "-I", t, "-c", here / "custom.c", "-o", t / "p.o"], check=True)
        subprocess.run([LLVM / "ld.lld.exe", "-T", t / "link.ld", "--no-undefined", t / "p.o", "-o", t / "p.elf"], check=True)
        subprocess.run([LLVM / "llvm-objcopy.exe", "-O", "binary", "-j", ".all", t / "p.elf", t / "p.bin"], check=True)
        nm = subprocess.run([LLVM / "llvm-nm.exe", t / "p.elf"], check=True, capture_output=True, text=True).stdout
        blob = bytearray((t / "p.bin").read_bytes())
    symbols = {f[2]: int(f[0], 16) for f in (ln.split() for ln in nm.splitlines()) if len(f) == 3}
    code = bytes(blob)                  # before the stock handlers are filled in: our code only

    img = bytearray(official)
    for where, (stock, name, entries) in POINTERS.items():
        if struct.unpack_from("<I", img, where - BASE)[0] != stock:
            sys.exit(f"unexpected pointer at 0x{where:08X}")
        stock_table = struct.unpack_from(f"<{entries}I", ram, stock - 0x20000000)
        o = symbols[name] - PATCH
        for i, (ours, theirs) in enumerate(zip(struct.unpack_from(f"<{entries}I", blob, o), stock_table)):
            if not ours:
                struct.pack_into("<I", blob, o + 4 * i, theirs)
            elif EXPECTED.pop((name, i)) != theirs:
                sys.exit(f"stock {name}[{i}] is not what the patch expects")
        struct.pack_into("<I", img, where - BASE, symbols[name])
    if struct.unpack_from("<I", img, RESET - BASE)[0] != STOCK_RESET:
        sys.exit("unexpected start address")
    struct.pack_into("<I", img, RESET - BASE, symbols["trial_start"] | 1)
    for where, (stock, target, name, link) in BRANCHES.items():
        stock = struct.pack("<HH", int(stock[:4], 16), int(stock[4:], 16))
        assert branch(where, target, link) == stock, "branch encoding"
        if img[where - BASE:where - BASE + 4] != stock:
            sys.exit(f"unexpected instruction at 0x{where:08X}")
        img[where - BASE:where - BASE + 4] = branch(where, symbols[name], link)
    for where, (stock, name) in ENTRIES.items():
        if img[where - BASE:where - BASE + 4] != struct.pack("<HH", int(stock[:4], 16), int(stock[4:], 16)):
            sys.exit(f"unexpected instruction at 0x{where:08X}")
        img[where - BASE:where - BASE + 4] = branch(where, symbols[name], False)
    assert not EXPECTED, f"handlers not replaced: {EXPECTED}"

    changed = [BASE + i for i in range(len(official)) if official[i] != img[i]]
    assert all(any(p <= a < p + 4 for p in [*POINTERS, RESET, *BRANCHES, *ENTRIES]) for a in changed), "bytes changed outside the listed places"
    img += b"\xFF" * (PATCH - BASE - len(img)) + blob
    if BASE + len(img) > GROUPS:
        sys.exit("image runs into the saved SOCD groups")
    out.write_bytes(img)
    names = sorted({*(p[1] for p in POINTERS.values()), "trial_start", *(b[2] for b in BRANCHES.values()), *(e[1] for e in ENTRIES.values())})
    patch = {"about": "Generated by firmware/build.py from firmware/custom.c. Our compiled code, without YUNZII's; the app puts it into YUNZII's image.",
             "version": VERSION, "sha256": hashlib.sha256(img).hexdigest().upper(), "address": PATCH,
             "symbols": {n: symbols[n] for n in names}, "code": code.hex().upper()}
    (here.parent / "app" / "Engine" / "CustomFirmware.json").write_text(json.dumps(patch, indent=1) + "\n", encoding="utf-8", newline="\n")

    app = bytes(img[APP - BASE:])
    app += b"\xFF" * (-len(app) % 64)
    print("stock bytes changed:", ", ".join(f"0x{a:08X}" for a in changed))
    print(f"new code  0x{PATCH:08X}: {len(blob)} bytes")
    print(f"image     {len(img)} bytes, ends 0x{BASE + len(img) - 1:08X}")
    print(f"sha256    {hashlib.sha256(img).hexdigest().upper()}")
    print(f"bootloader transfer sum 0x{sum(app) & 0xFFFFFF:06X} over {len(app) // 64} chunks")


main()
