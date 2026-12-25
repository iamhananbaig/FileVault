#!/usr/bin/env bash
# Makes a copy of File Vault that runs on a PC without .NET, in artifacts/release.
set -e
cd "$(dirname "$0")/.."
dotnet publish src/FileVault -c Release -r win-x64 --self-contained --artifacts-path artifacts/release-build -o artifacts/release --nologo -v q
echo "Ready: artifacts/release/FileVault.exe"
