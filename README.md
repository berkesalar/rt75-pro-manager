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

1. **The app.** Build it from this source (below) or download the release. It is portable: one file, `RT75 Pro Manager.exe`. Put it in a folder of your own choosing, for example
   in Documents, and start it there. It keeps everything in that folder. Needs the
   [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0); Windows offers the link if it is missing.
2. **YUNZII's firmware file**, for the custom firmware. Download YUNZII's updater "RT75PRO UPGRADE 251211" from
   [yunzii.com/pages/manuals](https://www.yunzii.com/pages/manuals) (RT75 PRO, "Update/Refresh Firmware"). Do not run it. In the app, open the
   **Firmware** tab, click **Choose YUNZII's file...** and pick the zip file as downloaded. The app takes the firmware out of it, checks that it is
   exactly the expected file, and makes the custom firmware from it. Then **Install the custom firmware, version 6...**

Without the custom firmware the app still changes every setting that YUNZII's firmware has. Lighting from the app, a working polling rate, SOCD
groups and the battery level by cable need it.

## Building from source

```
git clone https://github.com/berkesalar/rt75-pro-manager.git
cd rt75-pro-manager
.\build.cmd
```

Needs Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), nothing else. The app ends up in `build\`.
`.\build.cmd test` runs the tests first. Neither touches a keyboard.

## Why portable

The app keeps the user's layers, presets, profile copies and YUNZII's firmware file next to itself. An installed app in `Program Files` could not
write there and would scatter them into other folders; a portable one is copied, backed up or removed as one folder. An installer would also need
a tool of its own to build, while this builds with the .NET SDK alone. What an installer would add, starting with Windows, the app does itself
(**Start with Windows** in its tray menu).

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
