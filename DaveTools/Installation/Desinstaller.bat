@echo off
setlocal EnableExtensions
title BIM City - DaveTools uninstall / desinstallation

echo.
echo  ==== BIM City (DaveTools) - Uninstall / Desinstallation ====
echo.

tasklist /FI "IMAGENAME eq Revit.exe" 2>nul | find /I "Revit.exe" >nul
if not errorlevel 1 (
    echo  Revit is open. Close Revit, then run this again.
    echo  Revit est ouvert. Ferme Revit, puis relance la desinstallation.
    echo.
    pause
    exit /b 1
)

for %%Y in (2025 2026) do (
    if exist "%APPDATA%\Autodesk\Revit\Addins\%%Y\DaveTools.addin" del /Q "%APPDATA%\Autodesk\Revit\Addins\%%Y\DaveTools.addin"
    if exist "%APPDATA%\Autodesk\Revit\Addins\%%Y\DaveTools" rmdir /S /Q "%APPDATA%\Autodesk\Revit\Addins\%%Y\DaveTools"
)
if exist "%LOCALAPPDATA%\DaveTools" rmdir /S /Q "%LOCALAPPDATA%\DaveTools"

echo  BIM City (DaveTools) is uninstalled. / est desinstalle.
echo.
pause
