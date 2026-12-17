# YUNZII's firmware image

Analysed read-only: byte scans, LLVM disassembly at base 0x08000000, and Ghidra 12.2 (headless, 480 functions decompiled). Labels as in [protocol.md](protocol.md).

## Where it comes from

YUNZII's updater "RT75PRO UPGRADE 251211" (the "Update/Refresh Firmware" link in the RT75 PRO section of yunzii.com/pages/manuals). `ry_upgrade.exe` is
signed by Shenzhen Rongyuan Technology. Its `resources/x1` (63,044 bytes) is the keyboard's image: keep byte 0, drop the next 202 bytes, keep the last
byte, drop the 202 bytes before it, and inflate the rest as raw DEFLATE (`../tools/decode_x1.py`, and `Firmware.Import` in the app).
Result: 146,668 bytes, SHA-256 `0F4073EC9EB271F5511DD958DE1AAB7D76E55C60B550E1AEC4513E3DD81D7C78`. `x2` to `x7` (radio, display and so on) are empty.

Another copy found online had the same 146,668 bytes plus 2,522 bytes that no pointer leads to: leftovers of a flash read-out. The updater's file is the reference.

## Layout

A full flash image for the AT32F405, unencrypted:

| Range | Contents |
|---|---|
| `08000000`-`08004FFF` | Bootloader ("HID IAP Config", "USB KEYBOARD BOOT"), own vector table (SP `20004EB0`, reset `080002C1`) |
| `08005000` | Chip label `AT32F405 8KMKB` |
| `08005200`-`08023CEB` | The keyboard's program (SP `2000E078`, reset `080054F9`); USB strings "YUNZII RT75 PRO Keyboard", "YUNZII RT75 PRO BT1" |
| `08023CEC`-`08027FFF` | Not in the file: about 17 KB of free flash below the settings. No pointer or constant refers to it |
| `08028000` onwards | Not in the file: settings, key maps, macros, calibration ([protocol.md](protocol.md)) |

The identify handler (command `8F`, at `08013610`) answers with fixed bytes: `31 0B` = device 2865 and `11 05` = firmware 0x0511.
The initial RAM contents (including the USB handler tables) are packed by the Arm compiler; the scatter-load entry at `08023AC0` describes them, and
`firmware/build.py` unpacks them.

## Findings

- **No animation upload.** The vendor command dispatcher (`08013518`) checks `11`, then `1B`, `1C`, `1E`; `12` falls through to the default exit, so
  uploads from YUNZII's web driver are dropped.
- **The lighting renderer stops at mode 24.** All three effect dispatchers (`08008070`, `08008100`, `080082CC`) return for mode 25 and up, so those are dark.
- **The polling rate does not limit key presses** ([protocol.md](protocol.md)).
- **No self-check** of the program was found, and the bootloader checks only a byte sum: a changed program is accepted.
- How the lighting works: [lighting.md](lighting.md).
