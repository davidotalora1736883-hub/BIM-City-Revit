@echo off
setlocal
REM  Cree le zip a partager / Builds the zip to share. Etapes / Steps:
REM   1. Dans Visual Studio, choisis "Release" (au lieu de "Debug") puis Ctrl+Maj+B (Revit ferme).
REM   2. Double-clique sur ce fichier / Double-click this file.
set "SRC=%~dp0..\DaveTools.App\bin\Release\net8.0-windows"
set "TMP_PAQUET=%TEMP%\DaveTools_paquet"
set "ZIP=%~dp0BIMCity-Revit2025-2026.zip"

if not exist "%SRC%\DaveTools.App.dll" (
    echo  ERREUR : compilation Release introuvable.
    echo  Dans Visual Studio, choisis "Release", fais Ctrl+Maj+B, puis relance ce fichier.
    echo.
    pause
    exit /b 1
)

if exist "%TMP_PAQUET%" rmdir /S /Q "%TMP_PAQUET%"
mkdir "%TMP_PAQUET%\DaveTools"
xcopy "%SRC%\*" "%TMP_PAQUET%\DaveTools\" /E /I /Y /Q >nul
copy /Y "%~dp0Installer.bat" "%TMP_PAQUET%\" >nul
copy /Y "%~dp0Desinstaller.bat" "%TMP_PAQUET%\" >nul
copy /Y "%~dp0README.txt" "%TMP_PAQUET%\" >nul
copy /Y "%~dp0LISEZMOI.txt" "%TMP_PAQUET%\" >nul
copy /Y "%~dp0DaveTools.addin.modele" "%TMP_PAQUET%\" >nul
if exist "%~dp0..\..\LICENSE" copy /Y "%~dp0..\..\LICENSE" "%TMP_PAQUET%\" >nul

if exist "%ZIP%" del /Q "%ZIP%"
powershell -NoProfile -ExecutionPolicy Bypass -Command "Compress-Archive -Path '%TMP_PAQUET%\*' -DestinationPath '%ZIP%'"

echo.
echo  Paquet cree / Package created : %ZIP%
echo.
pause
