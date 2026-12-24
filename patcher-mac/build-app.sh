#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PATCHER_DIR="$ROOT_DIR/patcher-mac"
APP_BUNDLE="$ROOT_DIR/dist/RoundsMacPatcher.app"
CACHE_DIR="$ROOT_DIR/.tools/swift-cache"
mkdir -p "$CACHE_DIR/module-cache" "$CACHE_DIR/tmp" "$ROOT_DIR/dist"

export CLANG_MODULE_CACHE_PATH="$CACHE_DIR/module-cache"
export SWIFT_MODULECACHE_PATH="$CACHE_DIR/module-cache"
export TMPDIR="$CACHE_DIR/tmp"

SDK_PATH="$(xcrun --show-sdk-path)"
BIN_PATH="$CACHE_DIR/RoundsMacPatcher"

echo "==> Building RoundsMacPatcher (release, arm64)..."
swiftc \
  -O \
  -parse-as-library \
  -target arm64-apple-macosx14.0 \
  -sdk "$SDK_PATH" \
  -module-cache-path "$CACHE_DIR/module-cache" \
  -framework AppKit \
  -framework SwiftUI \
  -framework UniformTypeIdentifiers \
  -framework CryptoKit \
  -o "$BIN_PATH" \
  "$PATCHER_DIR/Sources/RoundsMacPatcher/"*.swift

echo "==> Generating AppIcon.icns..."
ICONSET_DIR="$ROOT_DIR/dist/AppIcon.iconset"
rm -rf "$ICONSET_DIR"
mkdir -p "$ICONSET_DIR"

swift -sdk "$SDK_PATH" -module-cache-path "$CACHE_DIR/module-cache" - "$ICONSET_DIR" << 'SWIFT_ICON'
import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

let outDir = CommandLine.arguments[1]
let sizes: [(Int, String)] = [
    (16, "icon_16x16.png"),
    (32, "icon_16x16@2x.png"),
    (32, "icon_32x32.png"),
    (64, "icon_32x32@2x.png"),
    (128, "icon_128x128.png"),
    (256, "icon_128x128@2x.png"),
    (256, "icon_256x256.png"),
    (512, "icon_256x256@2x.png"),
    (512, "icon_512x512.png"),
    (1024, "icon_512x512@2x.png")
]

let bayer4: [[Double]] = [
    [0, 8, 2, 10],
    [12, 4, 14, 6],
    [3, 11, 1, 9],
    [15, 7, 13, 5]
]

let colorSpace = CGColorSpaceCreateDeviceRGB()

for (px, name) in sizes {
    let s = CGFloat(px)
    let ctx = CGContext(
        data: nil, width: px, height: px, bitsPerComponent: 8, bytesPerRow: 0,
        space: colorSpace, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
    )!

    // macOS squircle inset
    let inset = s * 0.08
    let rect = CGRect(x: inset, y: inset, width: s - inset * 2, height: s - inset * 2)
    let path = CGPath(roundedRect: rect, cornerWidth: rect.width * 0.225, cornerHeight: rect.height * 0.225, transform: nil)
    ctx.addPath(path)
    ctx.clip()

    // Ash background (#131619)
    ctx.setFillColor(red: 0.075, green: 0.086, blue: 0.098, alpha: 1.0)
    ctx.fill(rect)

    // Subtle corner Bayer dithertone in Bone (#ECE7DC)
    let cell = max(2.0, s / 64.0)
    ctx.setFillColor(red: 0.925, green: 0.906, blue: 0.863, alpha: 0.16)
    var y = rect.minY
    var ry = 0
    while y < rect.maxY {
        var x = rect.minX
        var rx = 0
        while x < rect.maxX {
            let nx = (x - rect.minX) / rect.width
            let ny = (y - rect.minY) / rect.height
            let dist = sqrt(pow(1.0 - nx, 2) + pow(ny, 2))
            let intensity = max(0.0, min(1.0, (1.0 - dist * 1.45)))
            let t = (bayer4[ry & 3][rx & 3] + 0.5) / 16.0
            if intensity > t {
                ctx.fill(CGRect(x: x, y: y, width: cell, height: cell))
            }
            x += cell; rx += 1
        }
        y += cell; ry += 1
    }

    // Center geometric ROUNDS twin-ring infinity emblem in Bone (#ECE7DC)
    let cx = s * 0.5
    let cy = s * 0.5
    let r = s * 0.175
    let offset = s * 0.135
    let strokeW = max(1.5, s * 0.068)

    ctx.setStrokeColor(red: 0.925, green: 0.906, blue: 0.863, alpha: 1.0)
    ctx.setLineWidth(strokeW)
    ctx.strokeEllipse(in: CGRect(x: cx - offset - r, y: cy - r, width: r * 2, height: r * 2))
    ctx.strokeEllipse(in: CGRect(x: cx + offset - r, y: cy - r, width: r * 2, height: r * 2))

    // Center warm amber dot representing stacked rounds
    let dotR = s * 0.055
    ctx.setFillColor(red: 0.93, green: 0.67, blue: 0.30, alpha: 1.0)
    ctx.fillEllipse(in: CGRect(x: cx - dotR, y: cy - dotR, width: dotR * 2, height: dotR * 2))

    // Crisp 1pt rim
    ctx.resetClip()
    ctx.addPath(path)
    ctx.setStrokeColor(red: 1.0, green: 1.0, blue: 1.0, alpha: 0.14)
    ctx.setLineWidth(max(1.0, s * 0.008))
    ctx.strokePath()

    let img = ctx.makeImage()!
    let dest = CGImageDestinationCreateWithURL(URL(fileURLWithPath: "\(outDir)/\(name)") as CFURL, UTType.png.identifier as CFString, 1, nil)!
    CGImageDestinationAddImage(dest, img, nil)
    CGImageDestinationFinalize(dest)
}
SWIFT_ICON

python3 - "$ICONSET_DIR" "$ROOT_DIR/dist/AppIcon.icns" << 'PY_ICNS'
import pathlib, struct, sys

iconset = pathlib.Path(sys.argv[1])
out = pathlib.Path(sys.argv[2])
entries = [
    (b"icp4", "icon_16x16.png"),
    (b"ic11", "icon_16x16@2x.png"),
    (b"icp5", "icon_32x32.png"),
    (b"ic12", "icon_32x32@2x.png"),
    (b"ic07", "icon_128x128.png"),
    (b"ic13", "icon_128x128@2x.png"),
    (b"ic08", "icon_256x256.png"),
    (b"ic14", "icon_256x256@2x.png"),
    (b"ic09", "icon_512x512.png"),
    (b"ic10", "icon_512x512@2x.png"),
]
chunks = []
for ostype, fname in entries:
    data = (iconset / fname).read_bytes()
    chunks.append(ostype + struct.pack(">I", len(data) + 8) + data)
body = b"".join(chunks)
out.write_bytes(b"icns" + struct.pack(">I", len(body) + 8) + body)
PY_ICNS
rm -rf "$ICONSET_DIR"

echo "==> Assembling $APP_BUNDLE ..."
rm -rf "$APP_BUNDLE"
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources/Payloads"

cp "$BIN_PATH" "$APP_BUNDLE/Contents/MacOS/RoundsMacPatcher"
cp "$ROOT_DIR/dist/AppIcon.icns" "$APP_BUNDLE/Contents/Resources/AppIcon.icns"
rm -f "$ROOT_DIR/dist/AppIcon.icns"

# Embed standalone payloads
cp "$ROOT_DIR/.tools/bepinex/BepInEx_macos_universal_5.4.23.6.zip" "$APP_BUNDLE/Contents/Resources/Payloads/"
cp "$ROOT_DIR/dist/plugins/RoundsUnlimitedContinue.dll" "$APP_BUNDLE/Contents/Resources/Payloads/"
cp "$ROOT_DIR/dist/plugins/RoundsMacFixes.dll" "$APP_BUNDLE/Contents/Resources/Payloads/"
cp "$ROOT_DIR/dist/plugins/RoundsNeuralBot.dll" "$APP_BUNDLE/Contents/Resources/Payloads/"
cp "$ROOT_DIR/dist/plugins/RoundsScriptedBot.dll" "$APP_BUNDLE/Contents/Resources/Payloads/"
cp "$ROOT_DIR/mods/RoundsNeuralBot/Payloads/best.json" "$APP_BUNDLE/Contents/Resources/Payloads/"
cp "$ROOT_DIR/mods/RoundsNeuralBot/Payloads/card-synergies.json" "$APP_BUNDLE/Contents/Resources/Payloads/"
cp "$ROOT_DIR/dist/plugins/RoundsTraceRecorder.dll" "$APP_BUNDLE/Contents/Resources/Payloads/"
cp "$ROOT_DIR/dist/RoundsUnlimited-Windows-Installer.zip" "$APP_BUNDLE/Contents/Resources/Payloads/"

cat > "$APP_BUNDLE/Contents/Info.plist" << 'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleDisplayName</key>
  <string>ROUNDS Mac Patcher</string>
  <key>CFBundleExecutable</key>
  <string>RoundsMacPatcher</string>
  <key>CFBundleIconFile</key>
  <string>AppIcon</string>
  <key>CFBundleIdentifier</key>
  <string>com.roundsmac.roundsmacpatcher</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>CFBundleName</key>
  <string>ROUNDS Mac Patcher</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>1.1.0</string>
  <key>CFBundleVersion</key>
  <string>1</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.games</string>
  <key>LSMinimumSystemVersion</key>
  <string>14.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>NSPrincipalClass</key>
  <string>NSApplication</string>
</dict>
</plist>
EOF

codesign --force --deep --sign - "$APP_BUNDLE" >/dev/null 2>&1 || true
echo "==> Done: $APP_BUNDLE ($(du -sh "$APP_BUNDLE" | awk '{print $1}'))"
