#!/usr/bin/env bash
# Erzeugt winget-Manifeste (Version, Installer, Locale) für ein Release.
# Aufruf: make-manifests.sh <version> <sha256> <ausgabeordner>
set -euo pipefail
VERSION="$1"; SHA="$2"; OUT="$3"
ID="olegkel490.SonicScript"
mkdir -p "$OUT"
cat > "$OUT/$ID.yaml" <<YAML
PackageIdentifier: $ID
PackageVersion: $VERSION
DefaultLocale: de-DE
ManifestType: version
ManifestVersion: 1.6.0
YAML
cat > "$OUT/$ID.installer.yaml" <<YAML
PackageIdentifier: $ID
PackageVersion: $VERSION
InstallerType: portable
Commands:
- sonicscript
Installers:
- Architecture: x64
  InstallerUrl: https://github.com/olegkel490/SonicScript/releases/download/v$VERSION/SonicScript.exe
  InstallerSha256: ${SHA^^}
ManifestType: installer
ManifestVersion: 1.6.0
YAML
cat > "$OUT/$ID.locale.de-DE.yaml" <<YAML
PackageIdentifier: $ID
PackageVersion: $VERSION
PackageLocale: de-DE
Publisher: olegkel490
PublisherUrl: https://github.com/olegkel490
PackageName: SonicScript
PackageUrl: https://github.com/olegkel490/SonicScript
License: MIT
LicenseUrl: https://github.com/olegkel490/SonicScript/blob/main/LICENSE
ShortDescription: Diktieren in jeder Windows-App – lokal mit Whisper oder per Cloud, mit KI-Modi.
Tags:
- dictation
- speech-to-text
- whisper
- diktat
ReleaseNotesUrl: https://github.com/olegkel490/SonicScript/releases/tag/v$VERSION
ManifestType: defaultLocale
ManifestVersion: 1.6.0
YAML
echo "winget manifests written to $OUT"
