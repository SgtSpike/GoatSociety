@echo off
rem Starts Goat Society 3D (the Godot remake). Builds it first if needed.
rem   play.bat           play
rem   play.bat rebuild   build again after changing the code or art, then play
rem   play.bat --load="C:\path\to\game.sav" --slot=0   open the game attached to a bug report
setlocal
set "ROOT=%~dp0remake"
set "EXE=%ROOT%\build\GoatSociety.exe"

set "ARGS=%*"
if /i "%~1"=="rebuild" set "ARGS="
if /i "%~1"=="rebuild" goto build
if exist "%EXE%" goto play

:build
if not defined GODOT if exist "C:\Godot\godot.exe" set "GODOT=C:\Godot\godot.exe"
if not defined GODOT for %%G in (godot.exe) do set "GODOT=%%~$PATH:G"
if not defined GODOT goto nogodot
where dotnet >nul 2>nul || goto nodotnet

echo Building Goat Society 3D. This takes about a minute...
if not exist "%ROOT%\build" mkdir "%ROOT%\build"
set "LOG=%ROOT%\build\build.log"
if exist "%EXE%" del "%EXE%"
if exist "%EXE%" goto inuse
start "" /wait /b "%GODOT%" --headless --path "%ROOT%\Game" --import >"%LOG%" 2>&1
start "" /wait /b "%GODOT%" --headless --path "%ROOT%\Game" --export-release Windows "%EXE%" >>"%LOG%" 2>&1
if not exist "%EXE%" goto failed
if not exist "%ROOT%\build\data_GoatSociety_windows_x86_64\GoatSociety.dll" goto failed
rem Bug reports say which commit the game was built from.
if exist "%ROOT%\build\version.txt" del "%ROOT%\build\version.txt"
set "EXTRA="
git -C "%ROOT%" diff --quiet HEAD 2>nul || set "EXTRA= (plus uncommitted changes)"
git -C "%ROOT%" log -1 --format="Commit: %%h %%s%EXTRA%" >"%ROOT%\build\version.txt" 2>nul

:play
start "" "%EXE%" -- %ARGS%
exit /b 0

:nogodot
echo Could not find Godot 4.6.2 (.NET edition).
echo Install it, then set GODOT to the full path of its .exe and try again.
goto stop
:nodotnet
echo Could not find the .NET SDK (version 8 or newer), which is needed to build the game.
goto stop
:inuse
echo The game is still running. Close it, then try again.
goto stop
:failed
echo The build failed. Details are in "%LOG%"
echo Godot also needs its 4.6.2 .NET export templates: Editor ^> Manage Export Templates.
if exist "%EXE%" del "%EXE%"
:stop
pause
exit /b 1
