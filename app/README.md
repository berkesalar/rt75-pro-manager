# RT75 Pro Manager: the app

C#, .NET 10. The Windows app is WPF without NuGet packages: open `RT75 Pro Manager.slnx`, or run `../build.cmd`. The Linux app is Avalonia: `../build.sh`.

| Folder | What it is |
|---|---|
| `Engine/` | Keys, colours, effects, layers, and everything that talks to the keyboard. No window code |
| `App/` | The window: one file per tab, the preview, the tray icon, listening to the RT75's key presses (Raw Input) |
| `Linux/` | The same window for Linux, in Avalonia, file for file like `App/`: a change to a tab belongs in both. Key presses from evdev, the program in front from X11 or a KWin script, the udev rule `70-rt75-pro.rules`, and `AppRun`, the menu entry and the icon that `../build.sh` puts into the AppImage |
| `Tests/` | `dotnet run --project Tests -c Release`, about 3 minutes. Pretend keyboards that copy the firmware's oddities and refuse anything wrong |
| `Tools/WindowTest` | Works every control of the real window off screen, with pretend keyboards: `dotnet run --project Tools/WindowTest -c Release -- <folder for screenshots>`. Needs YUNZII's image in the repository's folder for the Firmware tab |
| `Tools/Snapshots` | Pictures of every effect |
| `Tools/FlashTest` | Lets `../analysis/emulator/test_flash.py` run the app's installer against the emulated keyboard |
| `Tools/KeyTiming` | "Key timing test": measures how often key presses really arrive, to check the polling rate. Only listens |

None of them touches a real keyboard.

## How it works

```
key press -> KeyListener (Raw Input, only this keyboard) -> LayerStack.KeyPressed -> Effect.KeyPressed
Player thread, 60 times a second: LayerStack.Render -> 81 colours -> LiveColours.Show -> HidPipe -> keyboard (cable)
                                                    \-> Latest -> RadioPlayer -> RadioColours -> ReceiverPipe -> receiver (2.4 GHz)
                                                    \-> Latest -> KeyboardPreview (30 times a second)
```

| File | What to know |
|---|---|
| `Engine/Keys.cs` | The 81 keys in firmware order, with positions in key widths. The order is checked on every connection |
| `Engine/Effect.cs`, `Engine/Effects/` | Effects and their settings; `Effects.Groups` is the list behind the Add menu |
| `Engine/Layers.cs`, `Player.cs` | Blending and the layer stack (lock `Sync` for every change); the thread that renders and sends |
| `Engine/LiveColours.cs`, `RadioColours.cs` | Live colours by cable and by radio |
| `Engine/KeyboardSettings*.cs`, `HidFeaturePipe.cs`, `ReceiverPipe.cs` | Everything saved in the keyboard, by cable or through the receiver |
| `Engine/Switches.cs`, `Socd.cs`, `KeyMap.cs`, `Calibration.cs`, `KeyboardBackup.cs` | Switch settings, SOCD groups, key functions, calibration, profiles in files |
| `Engine/LinkWatch.cs`, `KeyboardStatus.cs` | Which connection there is, the battery and charging |
| `Engine/Firmware.cs`, `CustomFirmware.cs`, `Flasher.cs`, `WindowsUsb.cs` | YUNZII's file, the custom firmware made from it, and installing |
| `Engine/LinuxHid.cs` | The same pipes on Linux, through /dev/hidraw. Describes every HID collection the way Windows does, so both find the keyboard by the same rules |
| `Engine/CustomFirmware.json` | Our compiled firmware code, written by `../firmware/build.py`. Not edited by hand |
| `Engine/AutoSwitch.cs`, `App/AutoSwitcher.cs` | Profile and lighting by the program in front |
| `Engine/LayerStore.cs`, `PresetFile.cs` | The files next to the app |

The keyboard's commands and traps: `../analysis/docs/protocol.md` and `wireless.md`.

## Safety

The keyboard believes almost everything it is sent, so the app checks first:

- **Three gates** with strict lists of what may pass: `LiveColours.Allowed` and `RadioColours.Allowed` (live colours only, nothing saved) and
  `KeyboardSettings.Allowed` (identify, and reading and setting what the tabs offer, each with its exact range). By radio, `ReceiverPipe` also refuses
  everything the receiver would obey itself, such as pairing and update mode. Add every new command to `KeyboardSettings.Allowed` with its range.
- **`Flasher`** alone can send the commands that erase the firmware (`C5 3A`, `7F 55 AA 55 AA`): by cable only, after the user's click and a question,
  only with YUNZII's verified image at hand as the way back, and only to write that image or the custom firmware made from it, whose SHA-256 must match.
  New firmware runs on trial until the user types `o`, `k` on the RT75 itself; otherwise the official one goes back on.
- Settings are saved in the keyboard's flash, which wears out, so the window writes only when the user clicks a button such as **Apply**.
  Automatic switching is the exception; it is off by default and warns before it is switched on.

## Effects

Ripple, Rain, Solid, and the 45 generated effects of OpenRGB's Effects plugin 1.1, ported to C# (GPL-2.0-or-later). Differences from the plugin, on purpose:
- Empty parts are transparent, so that lower layers show; "background colour" settings are gone (put a Solid layer below instead).
- Starting values suit 81 keys. Custom Blink has four drop-downs instead of a list to build. Fractal Motion's 12 inner constants and Noise Map's
  amplitude are not offered. Noise Map uses its own simplex noise.

**Adding one:** derive from `Effect` (or `FieldEffect` in `Engine/Effects/Tools.cs`, which asks for one colour per place), list its settings, and
add it to a group in `Effects.Groups`. Leave opacity 0 where it is empty. Window controls and saving follow from the settings. Never change the id
of an effect or setting, or the text of a choice: users' files contain them. The tests run every effect at both ends of every setting.

## Files next to the app

It is portable: everything stays in its own folder.

| File | What it is |
|---|---|
| `layers.json` | The current layers, saved automatically |
| `presets/` | One file per preset, same format |
| `settings.json` | Automatic switching, lighting by 2.4 GHz |
| `profiles/` | Copies of the keyboard's settings, with a checksum that keeps changed or damaged files out of the keyboard |
| `firmware/` | YUNZII's image, taken out of the file the user chose |
| `firmware-log.txt` | What happened during each firmware change |

If a folder named `RT75 Pro Studio` or `RT75 Lighting` (the app's earlier names) is next to its own and it has no layers yet, it copies these files
from there at its first start, and moves "Start with Windows" to itself. "Start with Windows" stores the program's full path, so moving the app
means ticking it again.
