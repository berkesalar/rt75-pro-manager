# Analysis

How YUNZII's firmware for the RT75 PRO works, as far as this project needed it, and the tools that run it in an emulator. Nothing here talks to a
keyboard except `tools/rt75-probe.ps1`, which only asks questions.

| Document | What it covers |
|---|---|
| [docs/protocol.md](docs/protocol.md) | USB interfaces, flash map, every command of YUNZII's interface and its traps, update mode, live colours |
| [docs/wireless.md](docs/wireless.md) | The 2.4 GHz receiver: the exchange, its traps, battery and charging, reports by radio |
| [docs/firmware.md](docs/firmware.md) | YUNZII's image: where it comes from, how it is packed, its layout, findings |
| [docs/lighting.md](docs/lighting.md) | How the keyboard lights its keys: renderer, picture buffer, LED encoding, frame rate |

## Tools

| File | What it does |
|---|---|
| `tools/decode_x1.py` | Takes the firmware out of YUNZII's updater: `python decode_x1.py resources/x1 RT75PRO_official_251211.bin` |
| `tools/RyExport.java` | Ghidra script: decompiles every function into `decomp.c` and lists them in `functions.tsv` |
| `tools/readers.py` | Finds every instruction that reads or writes one RAM address, such as a setting. Needs the disassembly below |
| `tools/jt.py` | Decodes Thumb TBB/TBH jump tables, which Ghidra does not follow here |
| `tools/rt75-probe.ps1` | Asks the keyboard, by cable or receiver, who it is and a few settings; refuses every command that changes something. `-Timing` measures the receiver |

The disassembly and the decompiled code contain YUNZII's code and are not in the repository. `readers.py` expects both in this folder:
`rt75-firmware.asm`, the output of `llvm-objdump -d --triple=thumbv7em` for the image wrapped in an ELF file as section `.text` at `0x08000000`,
and `rt75-firmware-decompiled.c`, Ghidra's headless analyser with `emulator/RyPrep.java` and `tools/RyExport.java`.

## Emulator tests

`emulator/` runs the real bootloader and firmware code in Ghidra's p-code emulator, with flash that must be erased before writing, the watchdog,
restarts and power cuts. Nothing reaches a real keyboard.

| File | What it is |
|---|---|
| `RyPrep.java` | Prepares an image for Ghidra: memory map, Thumb mode, entry points |
| `RyKeyboard.java` | The keyboard in software, answering over a local socket: USB requests, the radio, time, power |
| `RyDirect.java`, `usbtest.py` | Replays an OpenRGB session and the polling rates on both images, and compares |
| `RyEmu.java` | Sweeps all 256 YUNZII commands on both images |
| `test_flash.py` | 45 scenarios: installs and restores with lost, damaged and repeated data, pulled cables, power cuts, killed installers, refused firmware; every command the app uses, by cable and by radio |
| `test_windows.py` | The Windows USB code of the command-line installer, against a local pipe |
| `run_tests.sh` | Runs them, 8 emulators at a time |

Needs Git Bash, Python 3, the .NET 10 SDK, Ghidra 12.2 and a JDK 25, and both images in the repository's folder
(`RT75PRO_official_251211.bin`, and `firmware/RT75PRO_custom_v6.bin` from `firmware/build.py`). Then, from the repository's folder:

```
export GHIDRA_HOME=/c/path/to/ghidra_12.2_PUBLIC JAVA_HOME=/c/path/to/jdk-25
bash analysis/emulator/run_tests.sh <empty scratch folder> [custom|flash|app|sweep]
```

`custom` checks the live colours and polling rates, `flash` the command-line installer, `app` the app's installer (`app/Tools/FlashTest`) with the
same scenarios, `sweep` that the custom firmware answers every other command exactly like the official one. All four take 15 to 20 minutes together.

What the emulator cannot show: the real chip's flash and USB timing, Windows setting up the new interface, typing, sleep, battery and the real radio.
