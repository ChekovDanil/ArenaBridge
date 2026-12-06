#!/bin/bash
set -euo pipefail

project="$(cd "$(dirname "$0")" && pwd)"
bridge="$(dirname "$project")/bridge"
output="${1:-$project/dist}"
mkdir -p "$output"
output="$(cd "$output" && pwd)"
app="$output/Arena Bridge.app"
version="0.1.4"
arch="$(uname -m)"

if [[ -e "$app" ]]; then
    echo "Choose an output directory without an existing Arena Bridge.app" >&2
    exit 1
fi

swift build --package-path "$project" -c release
bin="$(swift build --package-path "$project" -c release --show-bin-path)"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
install -m 755 "$bin/ArenaBridge" "$app/Contents/MacOS/ArenaBridge"
install -m 644 "$bridge/bridge.py" "$bridge/project_tools.py" "$bridge/browser_mcp.py" "$bridge/context7_mcp.py" "$bridge/quick-tunnel.yml" "$app/Contents/Resources/"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
    <key>CFBundleExecutable</key><string>ArenaBridge</string>
    <key>CFBundleIdentifier</key><string>io.github.chekovdanil.arenabridge</string>
    <key>CFBundleName</key><string>Arena Bridge</string>
    <key>CFBundleDisplayName</key><string>Arena Bridge</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleVersion</key><string>5</string>
    <key>CFBundleShortVersionString</key><string>$version</string>
    <key>LSMinimumSystemVersion</key><string>15.0</string>
    <key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST

plutil -lint "$app/Contents/Info.plist"
codesign --force --sign - "$app"
codesign --verify --strict --verbose=2 "$app"
[[ "$(lipo -archs "$app/Contents/MacOS/ArenaBridge")" == "$arch" ]]
ditto -c -k --sequesterRsrc --keepParent "$app" "$output/Arena-Bridge-macOS-$arch.zip"
