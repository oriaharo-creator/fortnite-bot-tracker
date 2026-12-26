@echo off
rem Makes "dist\Fortnite Bot Tracker Setup.exe" from the source files.
setlocal
cd /d "%~dp0"
set F=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
set W=C:\Windows\System32\WinMetadata
set P=build\app
if exist build rmdir /s /q build
mkdir build\app
if not exist dist mkdir dist
"%F%\csc.exe" /nologo /out:build\MakeIcon.exe setup\MakeIcon.cs live\Look.cs || exit /b 1
build\MakeIcon.exe build\app.ico || exit /b 1
start "" /b cmd /c "dotnet publish tracker -c Release --nologo -v q -p:DebugType=none -o %P%\reader > build\reader.log 2>&1 & echo done > build\reader.done"
"%F%\csc.exe" /nologo /optimize /platform:x64 /target:winexe /main:App /win32icon:build\app.ico /resource:build\app.ico,icon "/out:%P%\Fortnite Bot Tracker.exe" /r:"%F%\System.Runtime.dll" /r:"%F%\System.Threading.Tasks.dll" /r:"%F%\System.Runtime.WindowsRuntime.dll" /r:"%W%\Windows.Foundation.winmd" /r:"%W%\Windows.Media.winmd" /r:"%W%\Windows.Graphics.winmd" /r:"%W%\Windows.Globalization.winmd" /r:"%W%\Windows.Storage.winmd" /r:"%W%\Windows.Security.winmd" live\*.cs setup\About.cs || exit /b 1
copy setup\botnames.txt "%P%\botnames.txt" >nul || exit /b 1
copy THIRD-PARTY-NOTICES.txt "%P%\" >nul || exit /b 1
:wait
if not exist build\reader.done (ping -n 2 127.0.0.1 >nul & goto wait)
if not exist "%P%\reader\BotTracker.exe" (type build\reader.log & exit /b 1)
powershell -NoProfile -Command "Add-Type -A System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::CreateFromDirectory('%CD%\%P%', '%CD%\build\payload.zip')" || exit /b 1
"%F%\csc.exe" /nologo /optimize /platform:x64 /target:winexe /win32icon:build\app.ico /resource:build\payload.zip,payload /r:"%F%\System.IO.Compression.dll" /r:"%F%\System.IO.Compression.FileSystem.dll" "/out:dist\Fortnite Bot Tracker Setup.exe" setup\Setup.cs setup\About.cs live\Look.cs live\Monitors.cs || exit /b 1
echo Made dist\Fortnite Bot Tracker Setup.exe
