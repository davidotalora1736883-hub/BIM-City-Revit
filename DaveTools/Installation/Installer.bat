@echo off
setlocal EnableExtensions
title BIM City - DaveTools installer / installation

echo.
echo  ==== BIM City (DaveTools) - Installation ====
echo.

if not exist "%~dp0DaveTools\DaveTools.App.dll" (
    echo  ERROR / ERREUR : the "DaveTools" folder is missing next to this file.
    echo  Extract the WHOLE zip first. / Decompresse tout le zip avant l'installation.
    echo.
    pause
    exit /b 1
)

tasklist /FI "IMAGENAME eq Revit.exe" 2>nul | find /I "Revit.exe" >nul
if not errorlevel 1 (
    echo  Revit is open. Close Revit, then run this installer again.
    echo  Revit est ouvert. Ferme Revit, puis relance cette installation.
    echo.
    pause
    exit /b 1
)

set "NB=0"
set "VERSIONS="
for %%Y in (2025 2026) do call :installer %%Y

if "%NB%"=="0" (
    echo  No Revit 2025 or 2026 found on this computer.
    echo  Aucun Revit 2025 ou 2026 trouve sur cet ordinateur.
    echo.
    pause
    exit /b 1
)

echo.
echo  DONE / C'EST INSTALLE : Revit%VERSIONS%
echo.
echo  Open Revit: the "DaveTools" tab appears in the ribbon, panel "Jeux", button "BIM City".
echo  Ouvre Revit : l'onglet "DaveTools" apparait dans le ruban, panneau "Jeux", bouton "BIM City".
echo  If Revit asks about the add-in, choose "Always Load" / "Toujours charger".
echo.
pause
exit /b 0

:installer
set "ANNEE=%~1"
if not exist "%ProgramFiles%\Autodesk\Revit %ANNEE%" if not exist "%APPDATA%\Autodesk\Revit\Addins\%ANNEE%" goto :eof

set "BASE=%APPDATA%\Autodesk\Revit\Addins\%ANNEE%"
set "DEST=%BASE%\DaveTools"
set "ADDIN=%BASE%\DaveTools.addin"

echo  Installing for Revit %ANNEE% ...
if not exist "%BASE%" mkdir "%BASE%"
if exist "%DEST%" rmdir /S /Q "%DEST%"
mkdir "%DEST%"
xcopy "%~dp0DaveTools\*" "%DEST%\" /E /I /Y /Q >nul
if errorlevel 1 (
    echo  ERROR while copying files for Revit %ANNEE%.
    goto :eof
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-ChildItem -LiteralPath '%DEST%' -Recurse -File | Unblock-File"
powershell -NoProfile -ExecutionPolicy Bypass -Command "(Get-Content -LiteralPath '%~dp0DaveTools.addin.modele' -Raw).Replace('{{CHEMIN}}', '%DEST%') | Set-Content -LiteralPath '%ADDIN%' -Encoding UTF8"
if not exist "%ADDIN%" (
    echo  ERROR: the .addin file could not be created for Revit %ANNEE%.
    goto :eof
)
set /a NB+=1
set "VERSIONS=%VERSIONS% %ANNEE%"
goto :eof
