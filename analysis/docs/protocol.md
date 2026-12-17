# The RT75 PRO over USB

What the keyboard understands by cable, found in YUNZII's firmware 0x0511 (device 2865) and checked as marked:
**[real]** on a real keyboard, **[emulated]** the real firmware code running in Ghidra's emulator (`../emulator`), **[code]** read from the
disassembly only, **[unverified]** an assumption. Function names such as `FUN_08013490` are Ghidra's, at their flash address.
The 2.4 GHz receiver: [wireless.md](wireless.md). The custom firmware's own commands: [../../firmware/README.md](../../firmware/README.md).

## The keyboard

| | |
|---|---|
| Model | YUNZII RT75 PRO, magnetic switches, device ID 2865, firmware 0x0511 [real] |
| Chip | Artery AT32F405 (Cortex-M4, 216 MHz), sold by the maker as RY5088 |
| USB | `3151:5030` by cable, `3151:5038` the 2.4 GHz receiver, `3151:502A` update mode [real] |
| Keys | 81 with one LED each, plus 3 indicator LEDs. Slot = column × 6 + row. Table: `../../firmware/keyboard/rt75-led-map.json` |

HID collections by cable [real]. Choose them by usage page, not by interface number:

| Usage page : usage | Use |
|---|---|
| `FFFF:02`, 64-byte **feature** reports (65 with report ID 0) | YUNZII's commands, below |
| `FFFF:01`, 32-byte input | Reports from the keyboard, probably key travel while command `1B` is on [unverified] |
| `FF60:61`, 32-byte input and output | Live colours. Custom firmware only |

## Flash map [code]

| Address | Contents |
|---|---|
| `08000000` | Bootloader |
| `08004800` | 2 KB, blank in the official firmware. Update-mode marker; the custom firmware's trial confirmation |
| `08005000`-`08023CEB` | Official program. `08005000` holds the label `AT32F405 8KMKB` |
| `08023D00` onwards | Free; the custom firmware's code |
| `08027800` | Free; the custom firmware's SOCD groups, 512 bytes per profile |
| `08028000` | Settings, 0xEC bytes |
| `08028800` | Key maps: 4 profiles × 4 layers × 128 keys × 4 bytes |
| `0802A800` | Fn layers |
| `0802B800` | Macros, 256 bytes each |
| `0802F800` | Custom pictures: 5 × 384 bytes RGB |
| `08032000`, `08032800` | Switch calibration |
| `08033000` | Switch type per key |
| `08033800` | Magnetic switch settings, 0x1000 per profile |

## YUNZII's commands

Decoded from the command handler `FUN_08013490` [code], and the ones the app uses tried in the emulator with the official firmware. Names are
descriptions, not YUNZII's own; some fields are still unknown.

**Packet:** byte 0 = command, byte 7 makes bytes 0-7 add up to 0xFF. For `07` and `08` the checksum is byte 8, over bytes 0-8. Data starts at
byte 8. Send a feature report, wait, read a feature report. There is **one shared buffer**: an unhandled command, or a read that is too early,
returns your own request. So ask with a value the keyboard must overwrite (for example `83 00 FF`), and read plain data twice.
Two programs asking at once get each other's answers.

| Set / get | Fields | Meaning |
|---|---|---|
| `8F` | reply bytes 1-4 device ID, 7-8 version | Identify. Check for 2865 / 0x0511 first |
| `01` | - | **Factory reset** [emulated]: settings (profile 0, 8000 Hz, sleep, lighting), key maps, Fn layers, macros, pictures, switch settings of all profiles. Switch types and calibration stay |
| `02` / `82` | set byte 1; reply byte 3 | Setting 0xE2, default 30. Meaning unknown |
| `03` / `83` | set **byte 2**; reply byte 2 | Polling rate: 0 = 8000 Hz, each step halves it, 6 = 125 Hz. **The official firmware ignores it for key presses** (below) |
| `04` / `84` | byte 1 | Active profile, 0-3. Not checked: never send more. **Every set erases a flash sector**, also for the same profile. It releases held keys and loads the maps and switch settings of the profile [emulated] |
| `05` / `85` | bytes 1, 2 | Two on/off options, meaning unknown |
| `06` / `86` | byte 1 | Setting 9, probably debounce |
| `07` / `87` | byte 1 mode, 2 speed, 3 brightness 0-4, 4 option (low half) and picture slot (high half), 5-7 RGB | Built-in lighting. Modes 0-24; 13 = custom picture; 25 and up are dark |
| `08` / `88` | bytes 1-7 | Second lighting block, probably the side light |
| `09` / `89` | bytes 1-5 | Keyboard options. Byte 2 chooses the Fn layer set |
| `0A` / `8A` | below | Key maps |
| `0B` / `8B` | below | Macros |
| `0C` / `8C` | byte 1 slot, 2 key or FF = all, 3 page, 4 length, 5 = 1 on the last page (page 6) | Custom picture. **Erases flash each time: useless for animation** |
| `0E` | bytes 1-3 RGB | Temporary colour value |
| `10` / `90` | set: byte 1 table 0/1, 2 variant, 3 key or FF, 4 page, 5 length, 6 = 1 on the last page (page 9). get: bytes 1-4 | Fn layers |
| `11` / `91` | 16-bit at bytes 8, 10, 12, 14 | Sleep times in seconds: Bluetooth, 2.4 GHz, Bluetooth deep sleep (counted from falling asleep), unused. Defaults 120, 120, 1800, 1800. 0 = never for the first two; for deep sleep it would mean at once |
| `1B` | byte 1 on/off | Live key travel reports. `E5 FE` (below) does the same on request |
| `1C`, `1E` | byte 1 = 1 start, 0 finish and save | Switch calibration, two stages, below |
| `65` / `E5` | below | Magnetic switch settings |
| `C5 3A`, `7F 55 AA 55 AA` | | **Update mode. Erases the firmware at once** (below) |

`0D` feeds the music effect. `12` (animation upload in YUNZII's web driver), `80` and `E6` do not exist in this firmware.

**Traps:** the firmware checks almost no index, so a wrong slot, page or profile writes outside its table: check everything before sending.
Every save erases a flash sector, so save once, not while a slider moves. How many erasures the chip survives is in Artery's AT32F405 datasheet.

### Polling rate

Stored at `0x20007FCE`. In the official firmware only `FUN_08011bcc` reads it: a built-in test that moves the mouse in a circle, sending
every `1 << value` ticks of the 8 kHz timer. Key reports (`FUN_080132c4`) go out as soon as the USB endpoint is free, and the endpoint's
interval is fixed at 1 (125 µs at high speed). So the setting does nothing for typing [real: a timing test at 125 Hz saw gaps of 1.5 ms].
Found with `../tools/readers.py`. The custom firmware makes it count.

### Key maps

Set: byte 1 profile, 2 key slot or FF, 3 page (56 bytes each), 4 length, 5 = 1 to save, 6 layer, data from byte 8.
Get: byte 1 profile, 2 slot or FF, 3 page (64 bytes each), 4 layer; with FF the whole 64-byte reply is data, without a header.

Each key is 4 bytes `type, b1, b2, b3`: type 0 = normal key with the USB key code in b2, 3 = media key with the code in b2-b3,
10 = Fn (b1 = 1), Win lock (b1 = 3) and other special keys, 13 = lighting, 14 = connection, 8 = profile (b2 = 4: profile b3; b2 = 3: next),
1 = mouse (b2 = F0-F4), 9 = macro. A type 0 entry holds **up to three key codes in b1-b3, pressed together**, so `00 E0 E1 29` is
Ctrl + Shift + Esc. All zeros = nothing; on the Fn layer = the same as without Fn. The knob is slots 91 (pressed), 92 (left), 93 (right).
The app's complete list: `../../app/Engine/KeyMap.cs`.

- A get reads flash, so it shows changes only after saving. Fn layer tables: byte 1 = 1 on a Mac (`89` byte 1), byte 2 = the set (`89` byte 2); all profiles share them.
- **Trap:** a set changes the *active* profile's map in memory, and saving copies that whole map to the profile in byte 1. To edit another
  profile, switch to it first.

### Macros

Set: byte 1 number, 2 page, 3 length, 4 = 1 on the last page, data from byte 8. Stored every 256 bytes, but the get command steps
512 bytes per number: read macro n with byte 1 = n >> 1, byte 2 = (n & 1) × 4 + page. The event format is not decoded.

### Magnetic switch settings [emulated]

Set `65 type mode key/page save`, data from byte 8; mode 0 = one key, 1 = a page. Get `E5 type 1 page`: 64 bytes of data from byte 0, without a header.

| Type | Value per key | Set / get per page | Default | YUNZII's range |
|---|---|---|---|---|
| 0, 1 | Press (actuation) point, release point | 16-bit, 28 / 32 | 400 | 20-660 |
| 2, 3 | Rapid trigger: distance down to press, distance up to release | 16-bit, 28 / 32 | 60 | 1-400 |
| 6 | Bottom dead zone | 16-bit, 28 / 32 | 60 | 0-200 |
| `FB` | Top dead zone | 8-bit, 56 / 64 | 0 | 0-200 |
| 7 | Mode: bit 7 = rapid trigger; low 3 bits 0 = normal, 2 = several actions by depth, 3 = tap or hold, 4 and 5 = toggle, 7 = YUNZII's SOCD pair | 8-bit, 56 / 64 | 0 | |
| 9 | SOCD partner slot, FF = none | 8-bit, one key at a time | FF | |
| `FC` | Switch type, below | 8-bit, 56 / 64 | 0 | |

- **200 = 1 mm.** Types 5 and 8 (one key at a time, 4 bytes) belong to the special modes and are not decoded.
- Normal: pressed at the press point, released above the release point. Rapid trigger: first press at the press point; then released after
  moving up by the release distance and pressed again after moving down by the press distance, anywhere. It starts over in the top 0.1 mm;
  the release point is not used. The top dead zone is added to the press and release points. Inside the bottom dead zone a key always counts as pressed.
- **All types except `FC` belong to the active profile.** There is no way to read or set another profile without switching to it.
- Values count only after a command with byte 4 = 1, which saves the whole profile. Types 0-7 are reported back at once, **`FB` and `FC` only after saving**.
- **`FC` traps:** saving stores a working copy that the keyboard does not fill in itself, so setting one key resets all others. A third page
  spills over into the top dead zones of slots 0-39 (YUNZII's driver does this). Send the whole list as page 0 (byte 4 = 0) and page 1 (byte 4 = 1):
  that covers slots 0-111, and the highest key is 89.
- **Switch types**, numbered as in YUNZII's driver, with the firmware's travel curve and full travel. Some choices behave alike:

| Outemu 0, Red Sky Axis 46 | Magnetic Jade 1, Pro 2, Gaming 3 | Magneto 5 | Heavenly King 4 |
|---|---|---|---|
| curve 0, 3.65 mm | curve 1, 3.55 mm | curve 2, 3.50 mm | curve 6, 3.50 mm |

- **Live depth:** `E5 FE 1 page` gives the depth of every slot, 32 per page, in the same units; below 0.1 mm it is 0. `E5 FF 1 page` gives the raw
  sensor reading, smaller when deeper. Pages 0-2 cover all keys. Current depth per key in RAM: 16-bit at `0x20002440`.
- **Calibration:** `1C 1`, nobody touches a key for some seconds, `1C 0` saves the average as the top. A key without a single sample gets 0 and stops
  working, so leave seconds between the two; large keys (slots 4, 41, 76, 79, 81) are measured less often. `1C 1` again starts over. Then `1E 1`,
  press every key fully, `1E 0` saves the deepest reading of every key that moved more than 500 from its top; others keep their bottom. There is no
  cancel: unplugging forgets an unfinished stage. Valid for all profiles. Actuation points, dead zones and rapid trigger play no part in it [code].
- **SOCD in the official firmware [code]:** last key pressed wins; pressing a key releases its one partner, and letting go presses the partner again
  if it is still held. Several separate pairs fit in this format; groups of three or more do not.
- All key presses and releases go through `FUN_08011ffc(column, row, layer, pressed)`.

## Update mode [real]

All 64-byte feature reports:
- Enter: `C5 3A`, then `7F 55 AA 55 AA`, each with the byte 7 checksum. **The program is erased at once.** The keyboard comes back as `3151:502A`.
- In update mode: `BA FF` → `AB FF`; `BA C0 count16 size24` → `AB C0`; 64-byte chunks of the file from offset 0x5000, 8 ms apart;
  `BA C2 count16 sum24` → `AB C2 .. 55 sum24`.
- The bootloader checks only the byte sum and the label `AT32F405 8KMKB`. **It accepts broken firmware.** It stays in update mode while the
  marker at `08004800` says so, which is how a failed install can always be repaired by writing the official firmware.
- Entering also erases the settings sector `08028000` and `08033800`-`080377FF`. Key maps and macros are reset when the firmware starts with empty
  settings; calibration is kept.

## Live colours (custom firmware)

32-byte reports on `FF60:61`, one reply per request, write then read. With report ID 0 in front the Windows buffer is 33 bytes.
This is the lighting part of the VialRGB protocol, so OpenRGB can use it too.

| Request | Result |
|---|---|
| `07 41 01 00` | Take control of the LEDs ("Direct"). Starts black |
| `07 42 first16 count` + count × `H S V` | Set up to 9 LEDs; 9 messages make a full picture |
| `08 43`; `08 44 index16` | LED count (81); position, row, column of one LED |
| `FE 00` | Identity: bytes 4-11 `RT75LIVE`, byte 12 = 1, byte 13 bit 0 = the polling rate works |
| `08 41` | Active effect: 0 = the keyboard's own lighting, 1 = Direct |

- One round trip takes about 0.4 ms [real], so a picture takes 3 to 4 ms. The keyboard redraws at most 74 times a second ([lighting.md](lighting.md)).
- Colours are 8-bit HSV, up to 8 of 255 off. Brightness steps are coarse: about 128 for red, 64 for green and blue.
- Choose Direct again after replugging, or after an effect was chosen with Fn.
- The interface does not report key presses; the app watches the keyboard through Windows (Raw Input) for effects that react to them.
