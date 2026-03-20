@echo off
REM ── Build self-contained single-file for Windows x64 ─────────────────────
dotnet publish DlqDownloader.csproj /p:PublishProfile=win-x64
echo.
echo Done! Binary is at: publish\win-x64\DlqDownloader.exe
