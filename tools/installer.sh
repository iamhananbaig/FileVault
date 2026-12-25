#!/usr/bin/env bash
# Makes the installer and the update files of one version, in artifacts/installer.
#   bash tools/installer.sh 1.1.0
# Upload everything that belongs to this version to a GitHub release named v1.1.0: installed copies then find it.
# Keep artifacts/installer, because small updates are made by comparing with the version before.
set -e
cd "$(dirname "$0")/.."
[[ "$1" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Give a version, such as: bash tools/installer.sh 1.1.0"; exit 1; }
export VERSION=$1 OUT=artifacts/release
INSTALLER=${INSTALLER:-artifacts/installer}
bash tools/release.sh
dotnet tool restore > /dev/null
# The id is also the folder it installs to, under %LOCALAPPDATA%, and removing the app deletes that folder.
# It must never be FileVault: that folder holds the app's records and waiting files.
dotnet vpk pack --packId FincubedVault --packVersion "$VERSION" --packDir "$OUT" --mainExe "Fincubed Vault.exe" \
  --runtime win-x64 --packTitle "Fincubed Vault" --packAuthors "Fincubed" --icon src/FileVault/Assets/filevault.ico --outputDir "$INSTALLER"
echo "Ready: $INSTALLER"
