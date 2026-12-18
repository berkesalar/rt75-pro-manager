#!/bin/sh
# Builds RT75 Pro Manager for Linux from this source, as an AppImage:
#   ./build.sh         the app, into the folder "build-linux"
#   ./build.sh test    the tests first (a few minutes), then the app
# Needs the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0 (or your distribution's dotnet-sdk package), and curl.
# The AppImage brings its own .NET, so the computer it runs on does not need .NET.
#
# The first time, it downloads appimagetool and the AppImage runtime from github.com/AppImage, at fixed versions, and checks them against the
# checksums below before using them. They are kept in ~/.cache/rt75-pro-manager-build.
set -e
cd "$(dirname "$0")"
command -v dotnet >/dev/null 2>&1 || { echo "The .NET 10 SDK is needed: https://dotnet.microsoft.com/download/dotnet/10.0"; exit 1; }
command -v curl >/dev/null 2>&1 || { echo "curl is needed."; exit 1; }

case "$(uname -m)" in
    aarch64|arm64)
        rid=linux-arm64; arch=aarch64
        tool_sum=f0837e7448a0c1e4e650a93bb3e85802546e60654ef287576f46c71c126a9158
        runtime_sum=00cbdfcf917cc6c0ff6d3347d59e0ca1f7f45a6df1a428a0d6d8a78664d87444 ;;
    x86_64|amd64)
        rid=linux-x64; arch=x86_64
        tool_sum=ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0
        runtime_sum=2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d ;;
    *) echo "Only x86_64 and aarch64 are supported, not $(uname -m)."; exit 1 ;;
esac
tool_version=1.9.1
runtime_version=20251108

# Downloads a file once, and refuses it unless its SHA-256 is the expected one.
fetch() {   # url, file, sha256
    if [ ! -f "$2" ] || ! echo "$3  $2" | sha256sum -c --status; then
        echo "Downloading $1"
        curl -fsSL -o "$2.part" "$1"
        if ! echo "$3  $2.part" | sha256sum -c --status; then
            rm -f "$2.part"
            echo "The download of $1 is not the expected file. Stopped."
            exit 1
        fi
        mv "$2.part" "$2"
    fi
}
cache="${XDG_CACHE_HOME:-$HOME/.cache}/rt75-pro-manager-build"
mkdir -p "$cache"
tool="$cache/appimagetool-$tool_version-$arch.AppImage"
runtime="$cache/runtime-$runtime_version-$arch"
fetch "https://github.com/AppImage/appimagetool/releases/download/$tool_version/appimagetool-$arch.AppImage" "$tool" "$tool_sum"
fetch "https://github.com/AppImage/type2-runtime/releases/download/$runtime_version/runtime-$arch" "$runtime" "$runtime_sum"
chmod +x "$tool"

if [ "$1" = "test" ]; then
    dotnet run --project app/Tests -c Release -p:EnableWindowsTargeting=true
fi

# The AppImage's contents: the app with its own .NET, its launcher, menu entry and icon.
appdir=build-linux/AppDir
rm -rf "$appdir"
mkdir -p "$appdir/usr/share/applications" "$appdir/usr/share/icons/hicolor/256x256/apps"
dotnet publish app/Linux/Linux.csproj -c Release -r "$rid" -o "$appdir/usr/bin" --nologo
cp app/Linux/AppRun "$appdir/AppRun"
chmod +x "$appdir/AppRun"
cp app/Linux/rt75-pro-manager.desktop "$appdir/"
cp app/Linux/rt75-pro-manager.desktop "$appdir/usr/share/applications/"
cp app/Linux/rt75-pro-manager.png "$appdir/"
cp app/Linux/rt75-pro-manager.png "$appdir/usr/share/icons/hicolor/256x256/apps/"
ln -sf rt75-pro-manager.png "$appdir/.DirIcon"

image="build-linux/RT75_Pro_Manager-$arch.AppImage"
rm -f "$image"
# Extracting appimagetool instead of mounting it: works without FUSE too, for example in a container.
ARCH=$arch APPIMAGE_EXTRACT_AND_RUN=1 "$tool" --no-appstream --runtime-file "$runtime" "$appdir" "$image"
rm -rf "$appdir"
cp app/Linux/70-rt75-pro.rules build-linux/

echo
echo "Done: $image"
echo "Once, so that it may use the keyboard without root:"
echo "  sudo cp build-linux/70-rt75-pro.rules /etc/udev/rules.d/ && sudo udevadm control --reload && sudo udevadm trigger"
echo "Then unplug the keyboard (and the receiver) and plug them in again."
