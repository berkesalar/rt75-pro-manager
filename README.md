# RT75 Pro Manager

A Windows application for the [YUNZII RT75 Pro]([https://www.yunzii.com/pages/manuals](https://www.yunzii.com/collections/yunzii-rt-series/products/yunzii-rt75-pro-dual-8k-rapid-trigger-wireless-gaming-magnetic-keyboard)) keyboard, and a custom firmware for it. Serving as an alternative for YUNZII's web based driver and offering features which YUNZII doesn't:

- Layered RGB effects with blend modes and effects from [OpenRGB](https://openrgb.org/), both by cable and the 2.4 GHz transceiver
- Repairing the option to set a rate limit to the polling/reporting rate, up to 8KHz by cable and 4KHz by the 2.4 GHz transceiver
- Multiple Simultaneous Opposing Cardinal Direction (SOCD) groups of any size
- Actuation point, rapid trigger, dead zones, switch types, live key depth, key calibration
- Key functions and shortcuts
- Profiles: copying, copies on the PC, and program based switching
- Battery level and charging indicators, also by 2.4 GHz
- Installing the custom firmware, restoration installer of the original firmware

> **Unofficial, and at your own risk.** This project and application are not endorsed by YUNZII and is setup independent from it. Altering a device's custom firmware runs the risk of bricking said device, be aware of the risks!
> It is made for one keyboard: the RT75 PRO, device 2865, firmware 0x0511. This app refuses to flash the firmware of any other.

## Requirements

### Release file
If you opt for the release file you will need the following

1. [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0); You will be prompted to download it if it's missing.
2. YUNZII's original firmware for this keyboard. Either obtain it yourself by reading the firmware off the keyboard or from YUNZII directly in [resources/x1](https://mega.nz/folder/bIcTnBBB#cKXn5n-eQbwsUVDg-Q_iUw/folder/nc0FzBSR).

### Building from source

If you opt to compile it from source, then in addition to .NET 10 Desktop Runtime you will need Python and Git. Once obtained open a terminal and change to a directory of your choosing. Once there run the following commands in a terminal

```
git clone https://github.com/berkesalar/rt75-pro-manager.git
cd rt75-pro-manager
.\build.cmd
```

The application ends up in `build\`.
`.\build.cmd test` runs the tests first.

## Motivation

YUNZII's soft- and firmware are quite limited and rudimentary. The hardware and build quality of this keyboard make it a great value, however its software suite and the pre-loaded firmware leave much to be desired. Analysis of the original firmware exposes a great plethora of problems:

1. The report rate over the wireless 2.4 GHz connection is at most 4 kHz. The web driver is quite misleading in this regard as it lists this at 8 KHz. The realised maximum report rate might be even lower, as the receivers polling rate over USB has not been analysed. The polling rate over a wired connection is at most 8 KHz.
2. Configuring a different polling rate does not change the actual polling rate of the device. The firmware currently presents the set pollingrate without altering the internal logic. Thus the keyboard always reports with the same maximum pollingrate.
3. When the web driver install a firmware update only ever a byte sum and a text label is checked by the keyboard. That entails that a program could accidentally or on purpose write junk to the flash memory and scramble the internal logic. However since the keyboard doesn't check a signature it also allows for the passing of a custom firmware without specialised tools.
4. The keyboard keeps the switch type information in a 128 bytes table on the flash storage. Since USB reports 56 bytes of data at a time, updated information is send to the keyboard in three pages of 56 bytes. The firmware then place these three pages after each other starting at the first byte of the switch type information addresses in RAM. The total memory of these pages is 168 bytes so 40 bytes overflow onto the next table, which corresponds to the dead zone information of the first 40 keys. Thus causing an out-of-bounds write. The information is subsequently written from the RAM to the flash storage.
5. Magnetic Jade, Pro and Gaming share the same travel curve; Outemu and Red Sky Axis share another.

The custom firmware resolves the second issue, the application resolves the fourth issue.
## The repository

| Folder | What it is |
|---|---|
| [app/](app/README.md) | The app, its tests and tools (C#) |
| [firmware/](firmware/README.md) | The custom firmware: source, build script, command-line installer |
| [analysis/](analysis/README.md) | How YUNZII's firmware and USB commands work, and the emulator tests |

## Acknowledgement

Gratitude is extended to the team behind OpenRGB and the OpenRGB effects plugin for their keyboard RGB effects. The application and custom firmware have been composed using Claude Opus 5.5.

## Licence

GPL-2.0-or-later, see [LICENSE](LICENSE). The effects in `app/Engine/Effects/` are ported from
[OpenRGB's Effects plugin](https://gitlab.com/OpenRGBDevelopers/OpenRGBEffectsPlugin) 1.1, which has the same licence. 
