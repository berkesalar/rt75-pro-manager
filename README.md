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

## What you need

### Release file
If you opt for the release file you will need the following

1. [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0); You will be prompted to download it if it's missing.
2. YUNZII's original firmware for this keyboard. Either obtain it yourself by reading the firmware off the keyboard or from YUNZII directly in [resources/x1](https://mega.nz/folder/bIcTnBBB#cKXn5n-eQbwsUVDg-Q_iUw/folder/nc0FzBSR).

### Building from source

In addition to .NET 10 Desktop Runtime you will need Python and Git. Once obtained run the following commands in a terminal

```
git clone https://github.com/berkesalar/rt75-pro-manager.git
cd rt75-pro-manager
.\build.cmd
```

The application ends up in `build\`.
`.\build.cmd test` runs the tests first.

## Motivation

YUNZII's soft- and firmware are quite limited and rudimentary. The hardware and build quality of this keyboard make it a great value, however its software suite and the pre-loaded firmware leave much to be desired. Analysis of the original firmware exposes a great plethora of problems:

1. The reportrate over the wireless 2.4 GHz connection is at most 4 kHz. The web driver is quite misleading in this regard as it lists this at 8 KHz. The realised maximum reportrate might be even lower, this has not been tested. The polling rate over a wired connection is at most 8 KHz.
2. Configuring a different polling rate does not change the actual polling rate of the device. The firmware currently presents the set pollingrate without altering the internal logic.
3. 

## The repository

| Folder | What it is |
|---|---|
| [app/](app/README.md) | The app, its tests and tools (C#) |
| [firmware/](firmware/README.md) | The custom firmware: source, build script, command-line installer |
| [analysis/](analysis/README.md) | How YUNZII's firmware and USB commands work, and the emulator tests |

YUNZII's firmware and anything taken out of it are not in this repository: they contain YUNZII's code. The app works with the file you download.

## Licence

GPL-2.0-or-later, see [LICENSE](LICENSE). The effects in `app/Engine/Effects/` are ported from
[OpenRGB's Effects plugin](https://gitlab.com/OpenRGBDevelopers/OpenRGBEffectsPlugin) 1.1, which has the same licence. Most of this was written with Claude Code.
