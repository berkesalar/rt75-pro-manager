# The RT75 PRO through its 2.4 GHz receiver

Labels as in [protocol.md](protocol.md). The receiver's own firmware is not changed by this project.

## How the connection works

```
PC -> USB 3151:5038, FFFF:02 -> receiver -> radio -> keyboard (SPI3, app_vec28) -> the same command handler as by cable
                                keeps ONE answer <- radio <- only for commands 80 and up
```

- The receiver has three interfaces. `FFFF:02` with 64-byte feature reports is there, like by cable. **`FF60:61` is not** [real], so live colours
  need commands of their own by radio (the custom firmware's `6B`).
- The keyboard copies the 64 bytes from a radio packet of type 0 into the same buffer and calls the same handler, `FUN_08013490` [code].
  Saving to flash happens in the main loop in every mode [code].
- **Only commands with bit 7 set (`80` and up) are answered by radio** [code: `app_vec28`]. A set command gets no answer, so check by reading back.
- In any mode but wired the keyboard disconnects itself from USB, even with the cable in [code: `FUN_080150a0` -> `FUN_08018cb6`]. So `5030`
  present means wired mode, and a program can always prefer it [real].
- Measured [real]: a question and its answer take 14.9 ms (median of 40; shortest 13.9, longest 156), so about 67 packets a second.

### Commands the receiver answers itself

[real] for `F7`, `F6` and `FC`; the rest from other projects with the same receiver (sources below).

| Command | Meaning |
|---|---|
| `F7` | Status, without using the radio: byte 0 an answer is waiting, 1 battery in %, 5 ready for a command. Byte 3 is not "charging" on this keyboard [real] |
| `F6 0A` | Commands are for the keyboard. Harmless |
| `FC` | Hand over the waiting answer; the next feature read returns it |
| `F8` pairing, `7A`, `7F` update mode, `FE` | **Never send.** The app refuses them |

One exchange: wait for `F7` byte 5 = 1, `F6 0A`, the command, wait for `F7` byte 0 = 1, `FC`, read.

## Traps

1. **Late answers.** The receiver keeps one answer. Pages of switch settings (`E5`) and key maps (`8A`, `90`) come back without a header, so the late
   answer to page 0 looks exactly like page 1. Wait for the answer still due or throw it away, and read such tables twice. The app sends `8F` with a
   number in bytes 10-11, which the firmware leaves alone [code], to recognise late answers.
2. **Lost packets.** A set command can vanish without a sign. Dangerous for switch types (`FC`): if page 0 is lost, page 1 saves a wrong list and resets
   other keys. The app changes switch types by cable only, and notices a lost "save" of other switch settings by also changing an unused top dead zone.
3. **Sleep.** Every command by radio restarts the keyboard's sleep timer [code: `20000480`]. Anything that asks regularly keeps it awake and drains
   the battery. `F7` does not, because it stays in the receiver; neither does the custom firmware's `EB`.
4. **A sleeping keyboard hears nothing.** Only a key press wakes it. "No answer" is normal there, not an error.
5. Receivers of this maker share USB IDs with other keyboards. Always check `8F` for device 2865 through the radio.

## Battery and charging [code]

- The percentage is at `20000494`, worked out by `FUN_08016edc` every second or so, but **not in wired mode** (compare at `08016EE6`). The official
  firmware tells it by radio only.
- Pin PC13 low = USB power present, PC14 high = still charging; `20000495` = power was present. While plugged in the percentage only rises, and stays
  at 99 until PC14 says full. At 5 % the keyboard switches its lights off.
- The keyboard tells the receiver a percentage only (radio packet `90`, one byte), never "charging". The custom firmware's `EB` tells all of it, by cable and by radio.

## Reports by radio [code]

`FUN_08017a7c` hands one packet at a time to the radio chip, over SPI3. It only checks that two steps of the 125 µs timer have passed since the last
packet (20 with Bluetooth), so 4000 a second at most, and it never looks at the polling rate. It also sends answers, the battery level and messages for
the radio chip. `200004A7` counts 125 µs steps and is free while not in wired mode. How often the receiver passes reports on to the PC is not known;
the name of the firmware's revision ends in "8k_1k", which suggests 1000 a second. `../../app/Tools/KeyTiming` measures it.

## Sources

- [monsgeek-akko-linux, PROTOCOL.md](https://github.com/echtzeit-solutions/monsgeek-akko-linux/blob/master/docs/PROTOCOL.md): a receiver with the same USB ID 3151:5038 and the same three interfaces
- [monsgeek-akko-linux, FIRMWARE_PATCH.md](https://github.com/echtzeit-solutions/monsgeek-akko-linux/blob/master/docs/FIRMWARE_PATCH.md): colours streamed at about 30 pictures a second
- [sharkfin, PROTOCOL.md](https://github.com/dniminenn/sharkfin/blob/master/docs/PROTOCOL.md): the exchange, tried on a receiver 3151:4011. Not every receiver relays
