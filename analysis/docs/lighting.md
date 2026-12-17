# How the RT75 PRO lights its keys

Found in YUNZII's firmware 0x0511 ([firmware.md](firmware.md)), read-only, with Ghidra 12.2 and LLVM disassembly.
Addresses are flash (0x08xxxxxx) or RAM (0x20xxxxxx). The custom firmware's live colours write into the picture buffer described here.

## Data flow

```
PC (vendor HID, 64-byte feature reports)
  -> command handler FUN_08013490 (packet buffer 0x20008E38)
       0x07 set lighting  -> per-mode settings tables (config struct 0x20007FCC)
       0x0C picture page  -> staging 0x20008E7A -> flash 0x0802F800 (sector erase + program)
                                                 -> RAM picture buffer 0x20008CB8
  -> main loop FUN_080165d0
       -> mode renderer FUN_080082b8 (switch on mode 0..24; >= 25 draws nothing)
            mode 13 (picture) -> FUN_0800c924: redraws ONE key per step from 0x20008CB8
       -> overlays (caps lock, battery, pairing, Fn layer indicators)
  -> LED encoder FUN_080071fc(led 0..83, brightness, R, G, B) -> working SPI buffer 0x20000CA0
  -> main loop copies 0x20000CA0 to the DMA buffer 0x200004C0 every 10 ms (100 times a second)
  -> DMA1 channel 1 (DMAMUX request 13 = SPI2 TX) streams 0x200004C0 (2,016 bytes) to SPI2 (0x4000380C)
       2.4 ms per transfer, restarted shortly after each one finishes: ~390 times a second
  -> 84 WS2812-style LEDs, 24 SPI bytes each (0xC0 = bit 0, 0xF0 = bit 1)
```

## Key addresses

| What | Address | Notes |
|---|---|---|
| Vendor command handler | `FUN_08013490` | Called from the main loop. Packet at `0x20008E38`: [0] pending flag, [2] opcode = report byte 0, report byte *k* at +2+*k* |
| Header checksum | in handler | Bit7: bytes 0..7 of the report sum to 0xFF (Bit8 for 0x07/0x08). Bad checksum still reaches the shared exit |
| Shared exit | `0x08013C2C` | `strb r6,[r4]` + `pop.w {r4-r10,pc}` (6 bytes); r4 = packet, r6 = 0 |
| Jump tables | `0x0801353C` (ops 0x00–0x0C), `0x080135B4` (0x7F–0x8B), `0x08013594` (0x40–0x44) | Ghidra could not follow these; decoded by hand |
| 0x07 set lighting | `0x0801371C` | Stores per mode: speed `0x20007FEE+m`, brightness `+0x20`, option `+0x40`, RGB at config+0x82+3m. Tables sized for 32 modes |
| 0x0C picture page | `0x0801394E` | 7 pages × 56 bytes into staging `0x20008E7A`; last page sets status bit 0x40 (`0x200000F0`) |
| Picture commit | `FUN_08013c7c` | Reads 2 KB flash sector, merges, erases, programs, copies to `0x20008CB8`, sets reload flag. **One flash erase per upload** |
| Unhandled opcodes | e.g. 0x12, 0x13 | Fall straight to the shared exit (that is why animation uploads did nothing) |
| Mode renderer | `FUN_080082b8` | Runs once per main-loop pass when the tick counter `0x20009084` is non-zero (TMR6 increments it, capped at 3). TBB table `0x080082D6`, 25 cases |
| Picture renderer | `FUN_0800c924` (mode 13, case 0x0D) | RAM buffer `0x20008CB8`, 384 bytes: column × 18 + row × 3 (18 columns × 6 rows). Grid → LED via tables `0x08023715` and `0x080236A9` |
| LED encoder | `FUN_080071fc` | `(led, brightness, R, G, B)`; writes 24 bytes at `0x20000CA0 + led*24` in G, R, B order. R × brightness/150, G and B × brightness/300 |
| LED init / clear | `FUN_08008ac4` | Fills both SPI buffers with 0xC0 (all off), clears LED state struct `0x20009084` |
| DMA / SPI setup | `FUN_08014f94` | DMA1 ch1 `0x40026008`, 0x7E0 transfers from `0x200004C0` to SPI2 DT |
| Overlays | `FUN_080073ec`, `FUN_080160c0`, `FUN_080162fc`, `FUN_08016368`, `FUN_080163f4`, `FUN_0800d25c`, `FUN_080188c8` | Indicator LEDs include 0x38, 0x45, 0x47–0x49, 0x4F, 0x51–0x53 |
| Free flash | `0x08023CEC`–`0x08027FFF` | ~17 KB after the official image's end (per its scatter-load table) |

## Details

**Colour order.** The picture buffer holds R, G, B per key, in that order. The encoder sends the second byte first
(G), then the first (R), then the third (B), which is standard WS2812 order. The firmware's own 9-colour palette
(`0x08023A43`: red, orange, yellow, green, cyan, blue, magenta, white, off) agrees.

**Brightness.** Levels 0-4 map to 0, 20, 40, 60, 75 (table `0x08023A6A`). At level 4, full red is sent as 127 of 255
and full green or blue as 63 of 255. Streamed colours go through the same scaling, so fades have about 128 red steps
and 64 green/blue steps.

**Frame rate.** Timer dividers (216, i.e. a 1 MHz count) assume a 216 MHz timer clock. SPI2 at 108 MHz / 16 then gives
844 kHz per LED bit, right for WS2812, which supports that clock.

| Stage | Rate |
|---|---|
| Renderer step (TMR6, one grid position each) | 8,000 per second |
| Full pass over 108 positions in picture mode | 13.5 ms, at most 74 per second |
| Working buffer copied to DMA buffer (TMR4, every 2 ticks of 5 ms) | 100 per second |
| DMA transfers to the LEDs | ~390 per second |

So 74 complete frames per second is the ceiling. It is lower if the main loop misses ticks. 30-60 is a sensible target.

**What overwrites the picture buffer.** A reload from flash happens when flag `0x200090A0` is set:
- start-up or factory reset (`FUN_08012524`);
- a picture upload (`FUN_08013c7c`);
- the settings save that follows a 0x07 mode command or a lighting shortcut (`FUN_08013dac`);
- waking from USB suspend (`FUN_0801451c`) or wireless sleep (`FUN_08016ba4`, `FUN_08017114`).

There is no periodic reload. The on-keyboard colour editor also writes to the buffer, and saving from it would store
whatever is being shown. After a reload the next streamed frame simply takes over again.
A 0x07 command also rewrites the settings sector in flash, so send it once per session, not per frame or per effect.

**Key to LED map.** All 81 keys have exactly one LED each. Saved as `../../firmware/keyboard/rt75-led-map.json`
(picture slot = column × 6 + row; byte offset in the buffer = slot × 3). LEDs 81-83 are indicator lights that picture
mode cannot reach. Caps Lock (LED 56) and Win (LED 79) are drawn over by their lock indicators when active.

**Also checked**
- No pointer or constant in the firmware refers to `0x08024000`-`0x08027FFF`, so that flash is unused.
- No self-check of the program image was found in the application.
- Packets from the 2.4 GHz link (`app_vec28`) reach the same handler ([wireless.md](wireless.md)).
