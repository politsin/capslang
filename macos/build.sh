#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
app=build/CapsLang.app
mkdir -p "$app/Contents/MacOS"
cp Info.plist "$app/Contents/"
xcrun swiftc -O -target "$(uname -m)-apple-macos13.0" main.swift -o "$app/Contents/MacOS/CapsLang"
codesign --force --sign - "$app"
ditto -c -k --keepParent "$app" build/CapsLang-macOS-$(uname -m).zip
