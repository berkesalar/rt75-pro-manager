# RT75 Pro Manager

A Windows app for the **YUNZII RT75 PRO** keyboard, and a custom firmware for it. Together they replace YUNZII's web driver and add what it does not offer:

- Layered lighting effects that blend and react to key presses, by cable and by 2.4 GHz
- A polling rate setting that really limits key presses (up to 8000 Hz by cable, 4000 Hz by 2.4 GHz)
- SOCD groups of any size, per profile
- Actuation point, rapid trigger, dead zones, switch types, live key depth, calibration
- Key functions and shortcuts, also with Fn
- Profiles: copying, copies on the PC, and switching by the program in front
- Battery level and charging, also by 2.4 GHz
- Installing the custom firmware, with a test and an automatic way back to YUNZII's

> **Unofficial, and at your own risk.** This project has nothing to do with YUNZII. Changing a keyboard's firmware can make it unusable.
> It is made for one keyboard: the RT75 PRO, device 2865, firmware 0x0511. The app refuses to change the firmware of any other.

## What you need

1. **The app.** Build it from this source (below). It is portable: one file, `RT75 Pro Manager.exe`. Put it in a folder of your own, for example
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
