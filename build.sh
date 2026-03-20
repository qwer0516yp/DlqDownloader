#!/usr/bin/env bash
set -e
# ── Build self-contained single-file for Linux x64 ───────────────────────────
dotnet publish DlqDownloader.csproj /p:PublishProfile=linux-x64
echo ""
echo "Done! Binary is at: publish/linux-x64/DlqDownloader"
chmod +x publish/linux-x64/DlqDownloader 2>/dev/null || true
