@echo off
rem Runs the dev build on the DEMO store (made by make-demo-store.bat) at
rem http://localhost:5090 - beside your normal dev build on 5080, which keeps
rem using the real data. Its own build folder, so it doesn't fight the normal
rem dev build over locked files.
setlocal
set "ROOT=D:\CODE\pos\comicPOS"
set "DEMO=F:\ComicPos-Demo"
set "OUT=%ROOT%\ComicPos.Web\bin\demo"

if not exist "%DEMO%\DEMO-STORE.txt" (
    echo No demo store yet - run make-demo-store.bat first.
    pause
    exit /b 1
)

cd /d "%ROOT%" || (pause & exit /b 1)
echo === Building ComicPOS for the demo ===
dotnet build ComicPos.Web -o "%OUT%"
if errorlevel 1 (
    echo Build failed.
    pause
    exit /b 1
)

set "COMICPOS_DATA_DIR=%DEMO%"
set "COMICPOS_PORT=5090"
set "ASPNETCORE_ENVIRONMENT=Development"
title ComicPOS DEMO - http://localhost:5090
echo.
echo === Demo store running at http://localhost:5090  (Admin PIN is the same as your real store) ===
start "" http://localhost:5090
"%OUT%\ComicPos.Web.exe"
endlocal
