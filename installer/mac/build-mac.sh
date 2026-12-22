#!/usr/bin/env bash
#
# Builds Blazor Studio Community for Mac:
#   artifacts/mac/Blazor Studio Community-<version>-arm64.dmg   (Apple silicon: M1, M2, M3, M4 ...)
#   artifacts/mac/Blazor Studio Community-<version>-x64.dmg     (older Intel Macs)
#
# Run it on a Mac (or the GitHub Actions Mac job):
#   ./installer/mac/build-mac.sh 1.0.1
#
# Signing is optional:
#   - With no settings, the app gets a free "ad-hoc" signature. It runs, but people must
#     right-click > Open the first time because Apple doesn't know who made it.
#   - Set MAC_SIGN_IDENTITY (your "Developer ID Application: ..." certificate name) to sign it properly.
#   - Also set APPLE_ID, APPLE_TEAM_ID and APPLE_APP_PASSWORD to notarize it, so it opens with no warning.
#
set -euo pipefail

VERSION="${1:-1.0.1}"

# Work from the repository root, wherever the script was started from.
cd "$(dirname "$0")/../.."
REPO_ROOT="$(pwd)"
MAC_FILES="$REPO_ROOT/installer/mac"
OUTPUT="$REPO_ROOT/artifacts/mac"

APP_NAME="Blazor Studio Community"
EXECUTABLE="BlazorStudio.Photino"

rm -rf "$OUTPUT"
mkdir -p "$OUTPUT"

# ---------------------------------------------------------------------------
# Step 1: publish the app as a self-contained Mac program (includes .NET, so users don't need the runtime to open it).
# ---------------------------------------------------------------------------
publish() {
    local rid="$1"
    local folder="$2"

    echo "==> Publishing for $rid"
    dotnet publish src/BlazorStudio.Photino \
        -c Release \
        -r "$rid" \
        --self-contained true \
        -p:Version="$VERSION" \
        -o "$folder"
}

# ---------------------------------------------------------------------------
# Step 2: wrap the published files in a .app folder, which is what a Mac app really is:
#   Blazor Studio.app/
#     Contents/
#       Info.plist     the app's name, version and start file
#       MacOS/         every published file
#       Resources/     the icon
# ---------------------------------------------------------------------------
make_app() {
    local published="$1"
    local app="$2"

    echo "==> Building $app"
    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

    cp -R "$published/." "$app/Contents/MacOS/"
    sed "s/__VERSION__/$VERSION/g" "$MAC_FILES/Info.plist" > "$app/Contents/Info.plist"

    # The icon is optional. Drop a BlazorStudio.icns next to this script to use one.
    if [ -f "$MAC_FILES/BlazorStudio.icns" ]; then
        cp "$MAC_FILES/BlazorStudio.icns" "$app/Contents/Resources/"
    fi

    # Debug symbols aren't needed by users and make the download bigger.
    find "$app/Contents/MacOS" -name "*.pdb" -delete

    chmod +x "$app/Contents/MacOS/$EXECUTABLE"
}

# ---------------------------------------------------------------------------
# Step 3: sign the app. Every program and library inside must be signed before the app itself.
# ---------------------------------------------------------------------------
sign_app() {
    local app="$1"

    if [ -z "${MAC_SIGN_IDENTITY:-}" ]; then
        echo "==> Ad-hoc signing (no MAC_SIGN_IDENTITY set)"
        codesign --force --deep --sign - "$app"
        return
    fi

    echo "==> Signing with: $MAC_SIGN_IDENTITY"

    # Sign each native file (programs and .dylib libraries). .NET .dll files are not native, so they are skipped.
    find "$app/Contents/MacOS" -type f | while read -r file; do
        if file "$file" | grep -q "Mach-O"; then
            codesign --force --timestamp --options runtime \
                --entitlements "$MAC_FILES/BlazorStudio.entitlements" \
                --sign "$MAC_SIGN_IDENTITY" "$file"
        fi
    done

    # Then the app as a whole.
    codesign --force --timestamp --options runtime \
        --entitlements "$MAC_FILES/BlazorStudio.entitlements" \
        --sign "$MAC_SIGN_IDENTITY" "$app"

    codesign --verify --strict --verbose=2 "$app"
}

# ---------------------------------------------------------------------------
# Step 4: put the app in a .dmg disk image with a shortcut to Applications, so people can drag it across.
# ---------------------------------------------------------------------------
make_dmg() {
    local app="$1"
    local dmg="$2"

    echo "==> Creating $dmg"
    local staging
    staging="$(mktemp -d)"
    cp -R "$app" "$staging/"
    ln -s /Applications "$staging/Applications"

    hdiutil create -volname "$APP_NAME" -srcfolder "$staging" -ov -format UDZO "$dmg"
    rm -rf "$staging"

    if [ -n "${MAC_SIGN_IDENTITY:-}" ]; then
        codesign --force --timestamp --sign "$MAC_SIGN_IDENTITY" "$dmg"
    fi
}

# ---------------------------------------------------------------------------
# Step 5 (optional): send the .dmg to Apple to be checked, then attach Apple's approval ("staple") to it.
# ---------------------------------------------------------------------------
notarize_dmg() {
    local dmg="$1"

    if [ -z "${MAC_SIGN_IDENTITY:-}" ] || [ -z "${APPLE_ID:-}" ] || [ -z "${APPLE_TEAM_ID:-}" ] || [ -z "${APPLE_APP_PASSWORD:-}" ]; then
        echo "==> Skipping notarization (signing identity or Apple ID settings not set)"
        return
    fi

    echo "==> Notarizing $dmg (this usually takes a few minutes)"
    xcrun notarytool submit "$dmg" \
        --apple-id "$APPLE_ID" \
        --team-id "$APPLE_TEAM_ID" \
        --password "$APPLE_APP_PASSWORD" \
        --wait

    xcrun stapler staple "$dmg"
}

# ---------------------------------------------------------------------------
# Build one .dmg per Mac processor type.
# ---------------------------------------------------------------------------
for arch in arm64 x64; do
    rid="osx-$arch"
    published="$OUTPUT/publish-$arch"
    app="$OUTPUT/$arch/$APP_NAME.app"
    dmg="$OUTPUT/$APP_NAME-$VERSION-$arch.dmg"

    publish "$rid" "$published"
    make_app "$published" "$app"
    sign_app "$app"
    make_dmg "$app" "$dmg"
    notarize_dmg "$dmg"
done

echo
echo "Done. Disk images:"
ls -lh "$OUTPUT"/*.dmg
