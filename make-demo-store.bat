@echo off
rem Builds (or rebuilds) the DEMO store in F:\ComicPos-Demo:
rem a copy of the real catalog plus made-up customers, pull lists, holds and
rem two months of sales. Your real data (D:\CODE\pos\ComicPos-Data) is only
rem read. Run start-comicpos-demo.bat afterwards to use it.
setlocal
set "ROOT=D:\CODE\pos\comicPOS"
set "LIVE=D:\CODE\pos\ComicPos-Data"
set "DEMO=F:\ComicPos-Demo"
cd /d "%ROOT%" || (pause & exit /b 1)

echo === Building the demo database (tools\seed-demo.cs) ===
dotnet run tools\seed-demo.cs -- "%DEMO%"
if errorlevel 1 (
    echo.
    echo The demo was not built - see the message above.
    pause
    exit /b 1
)

rem The demo's own copy of the pictures, so nothing it does can move the
rem real store's files. /XO: a rebuild only copies pictures that are new.
echo.
echo === Copying cover and figure pictures (slow the first time) ===
robocopy "%LIVE%\CoverImages" "%DEMO%\CoverImages" /E /XO /MT:16 /R:1 /W:1 /NFL /NDL /NJH /NP
robocopy "%LIVE%\Figures" "%DEMO%\Figures" /E /XO /MT:16 /R:1 /W:1 /NFL /NDL /NJH /NP
if %errorlevel% GEQ 8 goto copyfailed
rem Most covers are filed with their series in the distributor archive.
robocopy "%LIVE%\DistributorArchive\Series" "%DEMO%\DistributorArchive\Series" /E /XO /MT:32 /R:1 /W:1 /NFL /NDL /NJH /NP
:copyfailed
if %errorlevel% GEQ 8 (
    echo Copying pictures failed.
    pause
    exit /b 1
)

echo.
echo Demo store ready. Start it with start-comicpos-demo.bat
pause
endlocal
