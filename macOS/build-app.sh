#!/bin/sh
set -eu
cd "$(dirname "$0")"

if [ "$(uname -s)" != Darwin ]; then
    printf '%s\n' 'Build the macOS application on macOS.' >&2
    exit 1
fi

xcrun swift test
xcrun swift build -c release
bin_dir="$(xcrun swift build -c release --show-bin-path)"
app="dist/DesktopNotes.app"
mkdir -p "$app/Contents/MacOS"
cp "$bin_dir/DesktopNotesMac" "$app/Contents/MacOS/DesktopNotesMac"

cat > "$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>DesktopNotesMac</string>
<key>CFBundleIdentifier</key><string>com.cynthia9013.desktopnotes</string>
<key>CFBundleName</key><string>桌面便笺</string>
<key>CFBundleDisplayName</key><string>桌面便笺</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>0.2.0</string>
<key>CFBundleVersion</key><string>2</string>
<key>LSMinimumSystemVersion</key><string>13.0</string>
<key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST

codesign --force --sign - "$app"
codesign --verify "$app"
printf '%s\n' "$app"
