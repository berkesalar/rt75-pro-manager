# Arch Linux packages (AUR)

Two packages; each folder is what goes into its own AUR repository (`PKGBUILD` and `.SRCINFO`):

| Package | Built from |
|---|---|
| `rt75-pro-manager` | A release: the tag `v<pkgver>` on GitHub |
| `rt75-pro-manager-git` | The newest commit on GitHub's default branch |

Both build the app in `app/Linux` against the system's .NET 10 (`dotnet-runtime-10.0`) instead of bringing their own, and install:

| Where | What |
|---|---|
| `/usr/lib/rt75-pro-manager/` | The program |
| `/usr/bin/rt75-pro-manager` | A link to it |
| `/usr/lib/udev/rules.d/70-rt75-pro.rules` | Access to the keyboard for the user at the computer; pacman's udev hook applies it on install |
| `/usr/share/applications/`, `/usr/share/icons/` | Menu entry and icon |

## Trying a package locally

`./build.sh arch` (at the top of the repository) builds the same package as `rt75-pro-manager`, but from the folder as it is instead of a release, into `build-linux/`. That is also the file to attach to a GitHub release, for `pacman -U`.

To try the PKGBUILDs themselves as the AUR would run them, with what is on GitHub:

```
cd packaging/aur/rt75-pro-manager-git
makepkg -si
```

## Publishing a release

As of December 2026 the AUR does not take new accounts ("New account registration is temporarily closed"), so steps 4 and on wait until it does. Until then, attach the package from `./build.sh arch` to the GitHub release.

1. Raise `pkgver` in `rt75-pro-manager/PKGBUILD`, set `pkgrel=1`, commit, then tag and push: `git tag v<pkgver> && git push origin v<pkgver>`.
2. In `rt75-pro-manager/`, run `updpkgsums` (from `pacman-contrib`), which replaces `SKIP` with the tarball's real checksum, then `makepkg --printsrcinfo > .SRCINFO`.
3. Build it once with `makepkg -f`, and check it with `namcap *.pkg.tar.zst` if you have it. Commit the new `PKGBUILD` and `.SRCINFO` to this repository.
4. Copy `PKGBUILD` and `.SRCINFO` into the AUR repository and push:

```
git clone ssh://aur@aur.archlinux.org/rt75-pro-manager.git aur-rt75-pro-manager
cp PKGBUILD .SRCINFO aur-rt75-pro-manager/
cd aur-rt75-pro-manager && git add PKGBUILD .SRCINFO && git commit -m "Update to <pkgver>" && git push
```

The first push creates the AUR package. It needs an account on aur.archlinux.org with your SSH public key added. `-git` is published the same way, but only once; after that it builds the newest commit by itself, and you only push it again when its `PKGBUILD` changes.
