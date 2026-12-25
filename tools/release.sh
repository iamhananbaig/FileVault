#!/usr/bin/env bash
# Makes a copy of Fincubed Vault that runs on a PC without .NET, in artifacts/release.
# tools/installer.sh turns it into an installer. VERSION and UPDATE_SOURCE are for that script.
set -e
cd "$(dirname "$0")/.."
dotnet publish src/FileVault -c Release -r win-x64 --self-contained --artifacts-path artifacts/release-build -o "${OUT:-artifacts/release}" --nologo -v q \
  ${VERSION:+-p:Version=$VERSION} ${UPDATE_SOURCE:+"-p:UpdateSource=$UPDATE_SOURCE"}
mv -f "${OUT:-artifacts/release}/FileVault.exe" "${OUT:-artifacts/release}/Fincubed Vault.exe"
echo "Ready: ${OUT:-artifacts/release}/Fincubed Vault.exe"
