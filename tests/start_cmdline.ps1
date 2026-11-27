# The start line of the new PLAY-BETA.cmd, run by cmd.exe exactly as written there, against tests\StandIn.cs as the emulator:
#   start "" /wait "%~dp0Duskbloods.exe" --start-game --join %SERVER% --root "%~dp0." %CLIENTARG%
# for the normal client and for a test client (v430 with its own emulator; user\ as a junction to the package's user\).
param([Parameter(Mandatory = $true)][string]$Exe)
$ErrorActionPreference = 'Stop'
$t = Join-Path $env:TEMP ('dusk start cmdline ' + [guid]::NewGuid().ToString('N').Substring(0, 6))   # a space in the path on purpose
foreach ($d in 'user\duskbloods_test\nand', 'user\duskbloods_test\save', 'user\duskbloods_test\pki', 'user\keys', 'user\config', 'user\log', 'game\base\exefs', 'v430') { New-Item -ItemType Directory -Force (Join-Path $t $d) | Out-Null }
Set-Content (Join-Path $t 'user\duskbloods_test\pki\ca.der') 'ca'; Set-Content (Join-Path $t 'user\keys\prod.keys') 'k'
Set-Content (Join-Path $t 'user\config\qt-config.ini') "[UI]`r`nairplane_mode=true"; Set-Content (Join-Path $t 'game\base\exefs\main') 'main'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$t\eglantine-netpatch.exe" "$PSScriptRoot\StandIn.cs" | Out-Null
Copy-Item "$t\eglantine-netpatch.exe" "$t\v430\eglantine-netpatch.exe"
& cmd.exe /c mklink /J "$t\v430\user" "$t\user" | Out-Null
Copy-Item $Exe "$t\Duskbloods.exe"
$env:DUSK_GAME = "$t\game\base\exefs\main"; $env:DUSK_ZT_IP = '192.0.2.10'
$fails = 0
function Check($what, $ok) { if ($ok) { "PASS $what" } else { "FAIL $what"; $script:fails++ } }
foreach ($case in @(@('normal client', ''), @('test client v430', 'v430'))) {
    $bat = Join-Path $t 'start-line.cmd'
    $line = 'start "" /wait "%~dp0Duskbloods.exe" --start-game --join 192.0.2.77 --root "%~dp0." ' + $(if ($case[1]) { '--client ' + $case[1] } else { '' })
    Set-Content $bat "@echo off`r`n$line`r`nexit /b %errorlevel%" -Encoding ASCII
    & cmd.exe /c "`"$bat`""
    $nd = if ($case[1]) { Join-Path $t $case[1] } else { $t }
    $run = Get-ChildItem (Join-Path $t 'user\duskbloods_test\runs') -Directory | Sort-Object Name | Select-Object -Last 1
    $console = [string](Get-Content (Join-Path $run.FullName 'P1\console.log') -Raw -ErrorAction SilentlyContinue)
    Check ("{0}: emulator of that folder started in that folder, with the server" -f $case[0]) ($console.Contains("STANDIN cwd=$nd") -and $console.Contains('EDEN_NX2_ONLINE_SERVER=192.0.2.77:18443'))
    Remove-Item -Recurse -Force $run.FullName
    Start-Sleep -Milliseconds 1100   # a new run folder name (seconds)
}
& cmd.exe /c rmdir "$t\v430\user" | Out-Null
Remove-Item -Recurse -Force $t
"$fails failure(s)"
exit $fails
