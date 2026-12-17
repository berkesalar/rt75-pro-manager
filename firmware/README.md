# Custom firmware for the RT75 PRO

YUNZII's official firmware 0x0511 for the RT75 PRO (device 2865), with about 6.5 KB of code added behind it. Version 6 adds:

- a live colour interface, by cable (VialRGB's lighting part, so OpenRGB can use it too) and by 2.4 GHz;
- a polling rate setting that really limits key presses, by cable and by 2.4 GHz;
- SOCD groups of any size, per profile;
- battery level and charging state, by cable and by 2.4 GHz;
- a trial start: new firmware undoes itself unless the installer confirms that it works.

Typing, media keys, YUNZII's own commands and the bootloader keep their official code. For device 2865, firmware 0x0511 only.

**Installing:** with the app's **Firmware** tab, which makes this firmware from YUNZII's file itself. Or with `flash/rt75_flash.py` (Python, no
packages), which needs both images next to it. Any other flashing tool would leave the firmware on trial, so it would undo itself after 26 seconds.

| File | What it is |
|---|---|
| `custom.c` | Source of the added code |
| `build.py` | Builds the image from YUNZII's official one and refuses any other. Also writes `../app/Engine/CustomFirmware.json`, the compiled code the app uses |
| `keyboard/` | Key positions, LED slots and key codes, which the build turns into the LED table (`layout.py`, `rt75-led-map.json`, `keymap.json`) |
| `flash/rt75_flash.py` | Command-line installer: `check`, `install`, `restore`. Windows, Python 3, no packages |

Neither YUNZII's image nor ours is in the repository, because both contain YUNZII's code. To build:

```
python firmware/build.py RT75PRO_official_251211.bin
```

with `RT75PRO_official_251211.bin` taken out of YUNZII's updater (`../analysis/tools/decode_x1.py`) and LLVM installed (`clang`, `ld.lld`,
`llvm-objcopy`, `llvm-nm`; set `LLVM` if they are not in `C:\Program Files\LLVM\bin`). It writes `RT75PRO_custom_v6.bin`, 153,197 bytes,
SHA-256 `F2F31BEA07CBDB14674C8798500DF8F53B0E6DD14339A613D0488CFD962E542A`.

**Changing it:** edit `custom.c`, raise `VERSION` in `build.py` and `Firmware.Version` in `../app/Engine/Firmware.cs`, build, put the new SHA-256 into
`IMAGES` in `flash/rt75_flash.py` and the file name into `../analysis/emulator/*.ps1`, run the emulator tests (`../analysis/README.md`), and commit
`CustomFirmware.json` with it. Keep the trial start, the `7E 'TRY'` commands and the VialRGB answers: both installers depend on them.

## What changed

- Two pointers (`0x080144EC`, `0x080144F0`) now lead the USB library to new handler tables.
- The start address (`0x08005204`) now leads through a short routine that starts the firmware on trial.
- Six calls in the main loop now lead to our routines: both places that send key reports (`0x0801665E`, `0x08006324`), the
  macro player (`0x08016676`), the knob (`0x0801667A`), the settings commands (`0x0801665A`) and the factory reset (`0x0800737E`).
- The routine that every key press and release goes through (`0x08011FFC`) starts with a jump to ours.
- Since version 5: the radio's jump to the settings commands (`0x080179F8`) and the main loop's call that saves settings (`0x08016706`) lead to ours.
- Since version 6: both places that hand packets to the radio chip (`0x08016662`, `0x0800631C`) lead to ours.
- 6,509 bytes of new code and data at `0x08023D00`, with 0xFF padding before it.
- Every other byte is identical to the official image, including the bootloader.

The keyboard gains a fourth USB interface that speaks the lighting part of the VialRGB protocol. Typing, media keys
and YUNZII's own interface keep their stock code. The new code has no key map, macro or bootloader commands.

**Trial start.** On its first start after flashing, the firmware puts the bootloader's "stay in update mode" marker back
and starts a 26-second watchdog. Unless the installer confirms that everything works, the keyboard restarts
into update mode, where the official firmware can be written. Its sector (`0x08004800`) is
written once on that first start and once when confirmed. The only other flash the new code writes is the SOCD groups' sector.

## Polling rate

The official firmware saves the polling rate chosen in YUNZII's driver (command `03`) but ignores it for key presses: they are
always sent as fast as USB allows, up to 8000 times a second. Confirmed on a real keyboard.

Versions 3 and later obey the setting. After a report, the next one waits until the interval has passed:

| Rate | 8000 Hz | 4000 | 2000 | 1000 | 500 | 250 | 125 |
|---|---|---|---|---|---|---|---|
| Shortest time between reports | 0.125 ms | 0.25 | 0.5 | 1 | 2 | 4 | 8 |

- At 8000 Hz (the default after flashing) our code passes every call straight on to the stock routines.
- The first key press after a pause goes out at once. Reports hold the current state of all keys, so several changes during one
  wait are sent together.
- The knob and macros can press and release within 1 ms, which would cancel out at a lower rate. Their next step therefore waits
  until the last report has been sent. Nothing is lost; a very fast macro runs slower at a low rate.
- A key that is pressed **and** released within one interval is not seen by the PC. At 125 Hz that means a tap shorter than 8 ms.
  This is normal for a low polling rate.
- Key presses, media keys, mouse keys and key travel reports share the limit. Lighting does not.
- Up to version 5, by USB cable only. Since version 6 also with the 2.4 GHz receiver, see below. Never with Bluetooth, which has its own, slower pace.
- Windows still *asks* 8000 times a second, so tools that read the USB descriptor show 8000 Hz. What changes is how often the
  keyboard answers. `../app/Tools/KeyTiming` shows the effect.
- VialRGB's `FE 00` reply has bit 0 of byte 13 set, so that the app knows the setting works.

**By 2.4 GHz (version 6).** The same setting counts. The official firmware ignores it there too and leaves two steps of 125 us between packets: at most 4000 a second.
So 8000 and 4000 Hz are the same by radio, and the other rates keep the intervals in the table. Answers to the app and the battery level do not wait for a report's turn.
How often the receiver passes reports on to the PC is not known; the firmware cannot change that. `EB` (below) tells that the limit works.

## SOCD groups

SOCD means simultaneous opposing directions: A and D held together, for example. The official firmware can tie a key to one
other key, last one pressed wins. Version 4 has groups: any number of them, with any number of keys. **Only one key of a group counts
as pressed at a time.** A key can be in one group. Each of the four profiles has its own groups.

| Rule | Which key counts while several are held |
|---|---|
| 1 | The last pressed. Releasing it brings back the one pressed before it, if that is still held |
| 2 | The first pressed, until it is released |
| 3 | None |
| 4 | The first in the group's own order |
| 5 | The deepest. Keys within 0.1 mm count as equally deep; then the last pressed. Checked every ms |

- A key that does not count is released for the rest of the firmware: no report, no macro, no Fn action. Both changes go out in one report.
- Actuation points and rapid trigger work as before, because they decide earlier whether a key is pressed.
- Keys outside a group behave exactly like the official firmware.
- If the profile changes while a key is held back, that key stays released until it is pressed again.
- Do not combine it with the SOCD setting of YUNZII's driver on the same keys: that one is applied first.

**Storage:** flash sector `0x08027800`, 512 bytes per profile: `SCD1`, on/off, 0, 16-bit length, then per group: rule, number of
keys, R, G, B (for the app only), slots in order. Erased by a factory reset and by flashing.

**Commands** on YUNZII's interface (`FFFF:02`, checksum in byte 7). Any other firmware leaves them unanswered and changes nothing:

| Request | Reply (byte 2: `A5` done, `EE` refused) |
|---|---|
| `EA profile 0 page` | 56 bytes of that profile from byte 8; byte 4 = active profile |
| `6A page`, 56 bytes from byte 8 | Draft in RAM. Page 0 starts a new one; trailing empty pages can be left out |
| `6A FF 0 profiles sum16` | Checks the draft and its byte sum, then saves it for the profiles whose bits are set. Writes nothing if nothing changed |

Version 5 also hears them by 2.4 GHz. `6A` gets no answer there, like every command below `80`, and saves a moment later, from the main loop: read back with `EA`.

## Lighting by 2.4 GHz, battery and charging (version 5)

On the same interface, by cable and by radio. Older firmware sends `EB` back unchanged and ignores `6B`.

| Request | What it does |
|---|---|
| `EB` | Reply: byte 1 = 1 (version of this command), byte 2 = `A5`, byte 3 battery in % (0 = not known yet), byte 4 bit 0 power from a cable, bit 1 still charging, bit 2 wired mode, bit 3 the polling rate counts by 2.4 GHz (version 6), byte 5 = 1 while colours from `6B` are shown. Bytes 8 and up come back as they were sent |
| `6B FF 1 fade` | Start showing colours. From one picture to the next the keyboard takes `fade` times 3 ms. Ignored while it saves settings, so ask `EB` whether it worked |
| `6B FF 0` | Stop. The user's own effect returns |
| `6B page`, page 0-2 | 28 lights from byte 8, two bytes each, low byte first: 5 bits red, 6 green, 5 blue |
| `6B 10` and `6B 11` | 40 2/3 lights each, 4 bits per channel, the low half of a byte first, in bytes 2-6 and from byte 8 |

- Steps are not linear: step n of m is the brightness n² / m². Lights are in the order of `leds[]`, which is `app/Engine/Keys.cs`.
- Neither command keeps the keyboard awake. Without colours for 3 seconds, the user's own effect returns by itself (not in wired mode).
- An effect chosen with Fn ends it. The keyboard then ignores colours until the next start.
- Live colours, by cable or radio, are no longer saved as the start-up effect. Version 4 does that when a setting is saved meanwhile.
- "Still charging" is the pin the official firmware uses for its own charging light. "Charging" and "full" are right on a real keyboard.

## Using it with OpenRGB instead of the app

1. **Settings** > **Manually Added Devices** > **Add Device...** > **QMK (VialRGB Protocol)**.
2. Name: `RT75 PRO`. USB VID: `3151`. USB PID: `5030`. Click **Save and Rescan**.
3. Select the keyboard and choose the **Direct** mode.

The 81 keys and their positions come from the keyboard, so there is no zone or matrix to fill in.
Layered effects need OpenRGB's separate Effects plugin.

## Good to know

- OpenRGB calculates the animation, so it has to be running while effects play. The last picture stays when it closes.
- OpenRGB works by cable only. By 2.4 GHz, only the app can show colours.
- After replugging, or changing the effect with Fn, choose Direct again in OpenRGB.
- Direct starts black until OpenRGB sends colours. "Off" is also a black picture; use Fn to go back to a built-in effect.
- With versions 1 to 4, saving a setting while in Direct makes the keyboard keep picture mode as its start-up effect. Version 5 does not.
- The protocol rounds hue to 1/256 of a turn, so colours can be up to 8 of 255 off. White and grey are exact.
- One picture takes 9 USB messages with replies. On the real keyboard one question and answer takes about 0.4 ms,
  so USB is not the limit; the keyboard itself redraws its keys at most about 74 times a second.

## Emulator results

`../analysis/emulator` runs the real firmware code in Ghidra 12.2's p-code emulator. Official and custom images ran the same 650 steps:

- Enumeration of the three stock interfaces, Caps Lock light and five YUNZII commands: same answers as official, apart
  from the configuration listing the extra interface. All other RAM identical except the USB library's entries for the
  new tables and endpoint.
- OpenRGB 1.1's start-up sequence, written from its source: every reply as expected, all 81 positions and key names right.
- Two full pictures: right LED signal on all 81 keys, nothing written elsewhere.
- 18 unsupported or out-of-range commands refused; wrong-size reports stalled; recovery after an uncollected reply,
  an effect change on the keyboard, and a reconnect.
- All seven polling rates: exactly the interval above between reports, on both key endpoints, also when the USB time wraps
  around and when the PC collects late. Invalid settings behave like the official firmware. The PC always ends up with the
  current key state. Knob clicks and macro keys 1 ms apart all arrive; a control run without our waiting loses them.
- SOCD groups: 1,524 key events in 25 runs, against a separately written model: every rule, up to 36 groups, all keys in one group,
  key travel in normal and rapid trigger mode, profiles changed while keys are held. Without groups: identical to the official
  firmware. Longest key event about 3,300 instructions, roughly 20 us.
- Version 5: colours in both formats by radio, fading, giving up after 3 s, effects chosen with Fn, settings and profiles saved while colours
  are shown, the sleep timer, SOCD groups by radio, battery and charging by cable and radio.
- Version 6: all seven rates by radio, the newest state in every report, two kinds of reports at once, a slow radio chip, the knob, answers and battery level in between. At
  8000 Hz and by Bluetooth: the same packets at the same moments as with the official firmware.
- Separate sweep of all 256 YUNZII command numbers (4 patterns each) and the enter-bootloader sequence: identical to
  official.

## Not covered by emulation

- Flashing, full start-up, the real USB hardware and its timing, and Windows accepting the new interface.
- OpenRGB itself: its traffic was recreated from source, the program was not run against this.
- Typing while colours stream, real LEDs, sleep and wake, the real radio, and what streaming costs the battery.

If the USB part fails on real hardware, the trial start brings the keyboard back to update mode, where the official firmware can be written.
The trial depends on about 50 instructions that run first; if the real chip rejected exactly those **and** the rest failed too, the keyboard
would not return to update mode by itself. Firmware that works during the trial but misbehaves later can still be replaced by cable.
