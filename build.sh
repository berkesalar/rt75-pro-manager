#!/bin/sh
# Builds RT75 Pro Manager for Linux from this source, into the folder "build-linux":
#   ./build.sh           an AppImage, which brings its own .NET, so the computer it runs on does not need .NET
#   ./build.sh test      the tests first (a few minutes), then the AppImage
#   ./build.sh arch      an Arch Linux package, made with makepkg from this folder as it is (uncommitted changes included).
#                        It uses the system's .NET and installs the udev rule. Anything after "arch" goes to makepkg, e.g. -si.
# Needs the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0 (on Arch: dotnet-sdk-10.0); for the AppImage also curl.
#
# The first time, it downloads appimagetool and the AppImage runtime from github.com/AppImage, at fixed versions, and checks them against the
# checksums below before using them. They are kept in ~/.cache/rt75-pro-manager-build.
set -e
cd "$(dirname "$0")"
if [ "$1" = "arch" ]; then
    shift
    command -v makepkg >/dev/null 2>&1 || { echo "makepkg is needed, which Arch Linux and distributions based on it have."; exit 1; }
    # The version: the last release tag and the commits since (1.0.0.r3.gabc1234), else the commits so far (r7.abc1234), else the PKGBUILD's.
    if version=$(git describe --tags --long --match 'v[0-9]*' 2>/dev/null); then
        version=$(echo "${version#v}" | sed 's/-\([0-9]*\)-/.r\1./')
    elif count=$(git rev-list --count HEAD 2>/dev/null); then
        version="r$count.$(git rev-parse --short=7 HEAD)"
    else
        version=$(sed -n 's/^pkgver=//p' packaging/aur/rt75-pro-manager/PKGBUILD)
    fi
    # The release's PKGBUILD, with this folder as its source instead of the release on GitHub.
    work="$PWD/build-linux/arch"
    rm -rf "$work"
    mkdir -p "$work"
    tar -czf "$work/rt75-pro-manager-$version.tar.gz" --exclude=bin --exclude=obj --transform "s|^|rt75-pro-manager-$version/|" app LICENSE
    sed -e "s|^pkgver=.*|pkgver=$version|" -e "s|^pkgrel=.*|pkgrel=1|" \
        -e "s|^source=.*|source=(\"rt75-pro-manager-$version.tar.gz\")|" -e "s|^sha256sums=.*|sha256sums=('SKIP')|" \
        packaging/aur/rt75-pro-manager/PKGBUILD > "$work/PKGBUILD"
    export PKGDEST="$PWD/build-linux" SRCDEST="$work" BUILDDIR="$work"
    # makepkg itself checks for the .NET SDK (dotnet-sdk-10.0); with -s it installs it.
    (cd "$work" && makepkg -f "$@")
    package=$(cd "$work" && makepkg --packagelist)
    rm -rf "$work"
    echo
    echo "Done: ${package#"$PWD/"}"
    echo "Install it with: sudo pacman -U ${package#"$PWD/"}"
    exit 0
fi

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
