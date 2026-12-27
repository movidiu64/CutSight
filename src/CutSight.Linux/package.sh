#!/usr/bin/env bash
# Makes the packages for Linux (x86-64) from a published viewer and the converter for STEP files:
#
#   src/CutSight.Linux/package.sh VERSION VIEWER STEP OUT
#
#   dotnet publish src/CutSight.Desktop -c Release -r linux-x64 --self-contained true -p:SatelliteResourceLanguages=en -p:DebugType=none -o out/viewer-linux
#   src/CutSight.Step/build.sh linux out/step-linux
#   src/CutSight.Linux/package.sh 0.10.0 out/viewer-linux out/step-linux out
#
# Needs dpkg-deb, mksquashfs (squashfs-tools) and python3.
set -euo pipefail
[ $# = 4 ] || { sed -n '2,9p' "$0"; exit 2; }
here="$(cd "$(dirname "$0")" && pwd)"
root="$here/../.."
version=$1 viewer=$2 step=$3
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "not a version: $version" >&2; exit 2; }
mkdir -p "$4"
out="$(cd "$4" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
umask 022

# ---- the files as they are installed
files="$work/files"
lib="$files/usr/lib/cutsight"
share="$files/usr/share"
mkdir -p "$lib" "$files/usr/bin" "$share/applications" "$share/mime/packages" "$share/icons/hicolor/scalable/apps" "$share/doc/cutsight"
cp -r "$viewer/." "$lib/"
cp "$step/cutsight-step" "$step/cutsight-step-licences.txt" "$lib/"
for file in CutSight libcoreclr.so cutsight-step cutsight-step-licences.txt viewer-licences.txt; do
  [ -f "$lib/$file" ] || { echo "missing: $file" >&2; exit 1; }
done
if other=$(cd "$lib" && ls -d *.exe Avalonia.Win32*.dll Avalonia.Native.dll 2> /dev/null); then
  echo "not for Linux: $other" >&2
  exit 1
fi
find "$lib" -type f -exec chmod 644 {} +
chmod 755 "$lib/CutSight" "$lib/cutsight-step"
[ ! -f "$lib/createdump" ] || chmod 755 "$lib/createdump"
ln -s ../lib/cutsight/CutSight "$files/usr/bin/cutsight"
cp "$here/cutsight.desktop" "$share/applications/"
cp "$here/cutsight.xml" "$share/mime/packages/"
cp "$root/docs/logo.svg" "$share/icons/hicolor/scalable/apps/cutsight.svg"
python3 - "$root/src/CutSight.Desktop/Assets/CutSight.ico" "$share/icons/hicolor" << 'PY'
import os, struct, sys
data = open(sys.argv[1], "rb").read()
for i in range(struct.unpack("<HHH", data[:6])[2]):
    size, _, _, _, _, _, length, start = struct.unpack("<BBBBHHII", data[6 + 16 * i:22 + 16 * i])
    picture = data[start:start + length]
    if picture[:8] != b"\x89PNG\r\n\x1a\n":
        sys.exit("CutSight.ico: a picture that is not PNG")
    size = size or 256
    if size == 20:
        continue  # not a size of the icon theme
    folder = os.path.join(sys.argv[2], f"{size}x{size}", "apps")
    os.makedirs(folder)
    open(os.path.join(folder, "cutsight.png"), "wb").write(picture)
PY
cat > "$share/doc/cutsight/copyright" << TEXT
CutSight $version, © 2026 Ovidiu (movidiu64). https://github.com/movidiu64/CutSight

GNU General Public License, version 3 only. On Debian its text is in /usr/share/common-licenses/GPL-3; it is also in LICENSE here.

The .NET runtime in /usr/lib/cutsight: MIT License, Microsoft, https://github.com/dotnet/runtime
Avalonia, which makes the window, and the other libraries, the font and the icons: viewer-licences.txt in /usr/lib/cutsight
solidcore, the 3D kernel of SolidCraft, and what else is in cutsight-step: cutsight-step-licences.txt in /usr/lib/cutsight
TEXT
cp "$root/LICENSE" "$share/doc/cutsight/LICENSE"

# ---- Debian, Ubuntu, Mint
deb="$work/deb"
cp -a "$files" "$deb"
mkdir "$deb/DEBIAN"
gzip -9n < "$root/CHANGELOG.md" > "$deb/usr/share/doc/cutsight/CHANGELOG.md.gz"
cat > "$deb/DEBIAN/control" << TEXT
Package: cutsight
Version: $version
Architecture: amd64
Maintainer: Ovidiu <movidiu64@users.noreply.github.com>
Installed-Size: $(du -sk "$deb/usr" | cut -f1)
Depends: libc6 (>= 2.28), libgcc-s1 | libgcc1, libstdc++6 (>= 6), libfontconfig1, libgl1, libx11-6, libxext6, libxi6, libxrandr2, libxcursor1, libice6, libsm6, libssl3t64 | libssl3 | libssl1.1
Recommends: xdg-utils, xdg-desktop-portal, libgl1-mesa-dri
Section: science
Priority: optional
Homepage: https://github.com/movidiu64/CutSight
Description: G-code simulator for milling, turning and wire EDM
 CutSight shows what a CNC program does before the machine does it: the path in
 3D beside the text of the program, the material that is cut, collisions,
 measuring, and checks for Fanuc, Haas, Heidenhain, Philips, LinuxCNC, Sodick
 and Charmilles controls. It has its own editor for CNC programs.
 .
 The viewer needs OpenGL 3.3.
TEXT
dpkg-deb --root-owner-group -Zxz --build "$deb" "$out/CutSight-$version-linux-x64.deb" > /dev/null

# ---- every other distribution: one file that starts by itself
app="$work/app"
cp -a "$files" "$app"
cp "$here/licences.txt" "$app/usr/share/doc/cutsight/appimage-licences.txt"
ln -s usr/lib/cutsight/CutSight "$app/AppRun"
cp "$here/cutsight.desktop" "$app/"
cp "$app/usr/share/icons/hicolor/256x256/apps/cutsight.png" "$app/cutsight.png"
ln -s cutsight.png "$app/.DirIcon"
# An AppImage is this small program with the files behind it, as a squashfs that it mounts.
runtime="$work/runtime"
curl -sSfL --retry 3 -o "$runtime" https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64
echo "2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d  $runtime" | sha256sum -c --quiet
mksquashfs "$app" "$work/app.squashfs" -root-owned -noappend -no-xattrs -comp zstd -Xcompression-level 19 -b 512K -quiet -no-progress
cat "$runtime" "$work/app.squashfs" > "$out/CutSight-$version-linux-x64.AppImage"
chmod 755 "$out/CutSight-$version-linux-x64.AppImage"
ls -l "$out/CutSight-$version-linux-x64".*
