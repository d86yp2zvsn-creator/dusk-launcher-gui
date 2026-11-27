@echo off
rem build.cmd - Duskbloods.exe (GUI) + DuskSelftest.exe (console) on .NET Framework 4.8, which every Windows 10 / 11
rem already has. Needs only a C# compiler: the Roslyn csc of Visual Studio (Build Tools) 2019 / 2022 (no .NET SDK, no NuGet).
rem art\background.jpg (embedded) and art\app.ico come from make_icon.ps1 (art_incoming\launcher_background.jpg).
setlocal
cd /d "%~dp0"
set "CSC=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
if not exist "%CSC%" set "CSC=C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe"
if not exist "%CSC%" ( echo No Roslyn csc.exe found. & exit /b 1 )
if not exist art\background.jpg ( echo art\background.jpg missing - run make_icon.ps1 first. & exit /b 1 )
if not exist art\app.ico ( echo art\app.ico missing - run make_icon.ps1 first. & exit /b 1 )
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set REFS=-nostdlib -r:"%FW%\mscorlib.dll" -r:"%FW%\System.dll" -r:"%FW%\System.Core.dll" -r:"%FW%\System.Drawing.dll" -r:"%FW%\System.Windows.Forms.dll" -r:"%FW%\System.Web.Extensions.dll" -r:"%FW%\System.IO.Compression.dll" -r:"%FW%\System.IO.Compression.FileSystem.dll"
set COMMON=-nologo -optimize+ -deterministic -langversion:7.3 -platform:anycpu -warn:4 -nowarn:1701,1702 %REFS% -resource:art\background.jpg,DuskLauncher.background.jpg src\*.cs
if not exist out mkdir out
"%CSC%" %COMMON% -target:winexe -win32manifest:app.manifest -win32icon:art\app.ico -out:out\Duskbloods.exe || exit /b 1
"%CSC%" %COMMON% -target:exe -out:out\DuskSelftest.exe || exit /b 1
echo built out\Duskbloods.exe and out\DuskSelftest.exe
