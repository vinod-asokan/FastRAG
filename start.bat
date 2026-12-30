@echo off
rem Installs anything FastRAG needs, starts Ollama and opens the app.
rem "start.bat test" runs the accuracy and speed test instead.
setlocal
title FastRAG
cd /d "%~dp0"

rem A program installed below is not on this window's PATH yet, so add the usual folders.
set "PATH=%PATH%;%ProgramFiles%\dotnet;%LOCALAPPDATA%\Programs\Ollama"

call :apprunning
if errorlevel 1 goto checks
if "%~1"=="test" (
    echo Close the FastRAG window first, then run the test again.
    pause
    exit /b 1
)
echo FastRAG is already running, and it may be an older version.
set "answer="
set /p "answer=Restart it with the latest version? This clears any open chat. (Y/N) "
if /i "%answer%"=="N" (
    start "" http://localhost:5246
    exit /b 0
)
taskkill /f /im FastRag.exe >nul 2>nul
for /l %%i in (1,1,10) do (
    call :apprunning
    if errorlevel 1 goto checks
    ping -n 2 127.0.0.1 >nul
)
echo The old FastRAG could not be stopped. Close its window, then run this file again.
goto failed

:checks
rem ---- .NET 10 SDK ----
dotnet --list-sdks 2>nul | findstr /b /l "10." >nul
if not errorlevel 1 goto runtime
call :install "the .NET 10 SDK" Microsoft.DotNet.SDK.10 https://dotnet.microsoft.com/download/dotnet/10.0
if errorlevel 1 goto failed
dotnet --list-sdks 2>nul | findstr /b /l "10." >nul
if errorlevel 1 goto reopen

:runtime
rem ---- Visual C++ runtime, for reading scans and for the search database ----
if exist "%SystemRoot%\System32\msvcp140_1.dll" if exist "%SystemRoot%\System32\vcruntime140_1.dll" goto ollama
call :install "the Microsoft Visual C++ runtime" Microsoft.VCRedist.2015+.x64 https://aka.ms/vs/17/release/vc_redist.x64.exe
if errorlevel 1 goto failed

:ollama
where ollama >nul 2>nul
if not errorlevel 1 goto startollama
call :install "Ollama" Ollama.Ollama https://ollama.com/download
if errorlevel 1 goto failed
where ollama >nul 2>nul
if errorlevel 1 goto reopen

:startollama
call :ollamaready
if not errorlevel 1 goto run
echo Starting Ollama...
if exist "%LOCALAPPDATA%\Programs\Ollama\ollama app.exe" (
    start "" "%LOCALAPPDATA%\Programs\Ollama\ollama app.exe"
) else (
    start "Ollama" /min ollama serve
)
for /l %%i in (1,1,30) do (
    call :ollamaready
    if not errorlevel 1 goto run
    ping -n 2 127.0.0.1 >nul
)
echo Ollama did not start. Open it from the Start menu, then run this file again.
goto failed

:run
if "%~1"=="test" goto test
echo Starting FastRAG. The first start takes longer.
echo Keep this window open while you use FastRAG. Close it to stop.
rem One line, because this file may be updated while the app runs and Windows would then resume in the wrong place.
(dotnet run --project src\FastRag -c Release -- --OpenBrowser true || (echo. & echo FastRAG has stopped. & pause)) & exit

:test
echo Testing the models. By default, both run with and without the GPU. This can take an hour or more.
dotnet run --project tests\FastRag.Evaluation -c Release -- %2 %3 %4 %5
if errorlevel 1 goto failed
pause
exit /b 0

:apprunning
curl.exe -s -o nul -m 2 http://127.0.0.1:5246/
exit /b %errorlevel%

:ollamaready
curl.exe -s -o nul -m 2 http://127.0.0.1:11434/api/version
exit /b %errorlevel%

rem Usage: call :install "name" winget-id download-page
:install
echo FastRAG needs %~1, which is not installed.
where winget >nul 2>nul
if errorlevel 1 (
    echo Install it from %3 and run this file again.
    start "" %3
    exit /b 1
)
set "answer="
set /p "answer=Install it now? (Y/N) "
if /i not "%answer%"=="Y" exit /b 1
winget install --id %2 --exact --source winget
exit /b %errorlevel%

:reopen
echo The installation finished. Close this window and run this file again.
pause
exit /b 0

:failed
echo.
echo FastRAG is not running.
pause
exit /b 1
