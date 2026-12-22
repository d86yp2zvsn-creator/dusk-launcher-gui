# A REAL Duskbloods.exe --start-game on a mock package, with a harmless stand-in for the emulator (tests\StandIn.cs,
# compiled here, copied as eglantine-netpatch.exe: prints its arguments, folder and environment, exits with 3).
# Checks what only the real start does: -g <game> in the package folder, stdout + stderr in run\P1\console.log, the
# environment really reaching the emulator, eden_log.txt copied to run\P1\emulator.log, exit code 0, no message box.
# Never the real emulator.
param([Parameter(Mandatory = $true)][string]$Exe)
$ErrorActionPreference = 'Stop'
$t = Join-Path $env:TEMP ('dusk-start-real-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
foreach ($d in 'user\duskbloods_test\nand', 'user\duskbloods_test\save', 'user\duskbloods_test\pki', 'user\keys', 'user\config', 'user\log', 'game\base\exefs') { New-Item -ItemType Directory -Force (Join-Path $t $d) | Out-Null }
Set-Content (Join-Path $t 'user\duskbloods_test\pki\ca.der') 'ca'; Set-Content (Join-Path $t 'user\keys\prod.keys') 'k'
Set-Content (Join-Path $t 'user\config\qt-config.ini') "[UI]`r`nairplane_mode=true`r`ncheck_for_updates=true"; Set-Content (Join-Path $t 'user\log\eden_log.txt') 'EMULATOR LOG MARKER'
Set-Content (Join-Path $t 'game\base\exefs\main') 'main'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$t\lichii.exe" "$PSScriptRoot\StandIn.cs" | Out-Null
# Also place legacy eden.exe and dusk_nx2_plugin.dll to verify lichii.exe + dusk_plugin.dll win priority
Copy-Item "$t\lichii.exe" "$t\eden.exe"
Set-Content (Join-Path $t 'dusk_plugin.dll') 'official-plugin'
Set-Content (Join-Path $t 'dusk_nx2_plugin.dll') 'legacy-plugin'
$env:DUSK_GAME = Join-Path $t 'game\base\exefs\main'; $env:DUSK_ZT_IP = '192.0.2.10'
$env:EDEN_NX2_DUSK_SHARE = 'net://192.0.2.1:27030/lab'; $env:EDEN_NX2_UDP_TRACE = 'outer-must-lose'
$env:SDL_AUDIODRIVER = 'dummy'; $env:EDEN_NATIVE_X = 'dropped'
$p = Start-Process -FilePath $Exe -ArgumentList '--start-game', '--join', '192.0.2.77', '--root', "`"$t`"" -PassThru
if (-not $p.WaitForExit(30000)) { $p.Kill(); "FAIL start-game did not finish (a message box?)"; exit 1 }
$run = Get-ChildItem (Join-Path $t 'user\duskbloods_test\runs') -Directory | Select-Object -First 1
$console = [string](Get-Content (Join-Path $run.FullName 'P1\console.log') -Raw -ErrorAction SilentlyContinue)
$emu = [string](Get-Content (Join-Path $run.FullName 'P1\emulator.log') -Raw -ErrorAction SilentlyContinue)
$cfg = [string](Get-Content (Join-Path $t 'user\config\qt-config.ini') -Raw)
$fails = 0
function Check($what, $ok) { if ($ok) { "PASS $what" } else { "FAIL $what"; $script:fails++ } }
function Has($text) { return $console.Contains($text) }
Check "exit code 0 although the emulator exits with 3 (as the original) ($($p.ExitCode))" ($p.ExitCode -eq 0)
Check "stdout + stderr captured in run\P1\console.log" ((Has 'STANDIN args=') -and (Has 'STANDIN stderr line'))
Check "lichii.exe prioritized over eden.exe and started as '-g <game>' in the package folder" ((Has ("STANDIN exe=" + $t + "\lichii.exe")) -and (Has ("STANDIN args=-g " + $t + "\game\base\exefs\main")) -and (Has ("STANDIN cwd=" + $t)))
Check "dusk_plugin.dll prioritized over legacy aliases and passed via EDEN_NX2_PLUGIN" (Has ("STANDIN EDEN_NX2_PLUGIN=" + $t + "\dusk_plugin.dll"))
Check "environment reached the emulator: server, bind address, the package's share" ((Has 'EDEN_NX2_ONLINE_SERVER=192.0.2.77:18443') -and (Has 'EDEN_NX2_BIND_IP=192.0.2.10') -and (Has 'EDEN_NX2_DUSK_SHARE=net://192.0.2.1:27030/lab'))
Check "fixed key wins over the outer one, SDL_AUDIODRIVER / EDEN_NATIVE_* removed, DUSK_GDB_MAX_HITS=30" ((Has 'EDEN_NX2_UDP_TRACE=all') -and (Has 'SDL_AUDIODRIVER=<unset>') -and (Has 'EDEN_NATIVE_X=<unset>') -and (Has 'DUSK_GDB_MAX_HITS=30'))
Check "eden_log.txt copied to run\P1\emulator.log" ($emu.Contains('EMULATOR LOG MARKER'))
Check "qt-config.ini: airplane_mode=false and check_for_updates preserved" ($cfg.Contains('airplane_mode=false') -and $cfg.Contains('check_for_updates=true'))
Check "two_instances.log written" (Test-Path (Join-Path $run.FullName 'two_instances.log'))
if ($fails) { "console.log was:"; $console }
Remove-Item -Recurse -Force $t
"$fails failure(s)"
exit $fails
