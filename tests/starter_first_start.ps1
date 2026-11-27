# A brand-new player's FIRST start with the starter's PLAY-BETA.cmd (new layout: <top>\game\), run for real by cmd.exe,
# with the two network steps stubbed: beta\starter_update.ps1 (does nothing) and beta\beta_signin.ps1 (first call =
# "sign-in + package download": writes the pass and copies a stand-in emulator + Duskbloods.exe into game\).
# Expected: no "package incomplete" stop; the game is started through Duskbloods.exe --start-game on that same start.
# -Nup: the game is a mock Network Test .nup beside game\ (no extracted folder); -PlayBeta: use this PLAY-BETA.cmd instead.
param([Parameter(Mandatory = $true)][string]$StarterSet, [Parameter(Mandatory = $true)][string]$Launcher, [string]$PlayBeta, [switch]$Nup)
$ErrorActionPreference = 'Stop'
$top = Join-Path $env:TEMP ('dusk-starter-first-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
$g = Join-Path $top 'game'
New-Item -ItemType Directory -Force $g | Out-Null
Copy-Item -Recurse (Join-Path $StarterSet '*') $g
if ($PlayBeta) { Copy-Item $PlayBeta (Join-Path $g 'PLAY-BETA.cmd') }
foreach ($d in 'user\config', 'user\keys') { New-Item -ItemType Directory -Force (Join-Path $g $d) | Out-Null }
Set-Content (Join-Path $g 'user\keys\prod.keys') 'k'           # the player put the keys in first (READ ME FIRST step 3)
Set-Content (Join-Path $g 'user\config\qt-config.ini') "[UI]`r`nairplane_mode=true"
if ($Nup) {
    $gameMain = Join-Path $top 'Duskbloods Network Test.nup'
    & python -I (Join-Path $PSScriptRoot 'make_mock_nup.py') $gameMain 'reg' | Out-Null
} else {
    $gameDir = Join-Path $top 'THE DUSKBLOODS NETWORK TEST VER'
    foreach ($d in 'base\exefs', 'base\romfs') { New-Item -ItemType Directory -Force (Join-Path $gameDir $d) | Out-Null }
    Set-Content (Join-Path $gameDir 'base\exefs\main') 'main'; Set-Content (Join-Path $gameDir 'base\romfs\regulation_nt.bin') 'reg'
    $gameMain = $gameDir + '\base\exefs\main'
}
$standIn = Join-Path $top 'standin.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$standIn" "$PSScriptRoot\StandIn.cs" | Out-Null
# stubs for the two network steps
Set-Content (Join-Path $g 'beta\starter_update.ps1') 'param($Folder, $Server); Write-Host "STUB starter update"; exit 0'
@"
param(`$Server, `$Folder)
`$d = Join-Path `$Folder 'user\beta'; New-Item -ItemType Directory -Force `$d | Out-Null
if (-not (Test-Path (Join-Path `$d 'pass.txt'))) {
  Write-Host 'STUB sign-in: invite code accepted, downloading the package'
  Set-Content (Join-Path `$d 'pass.txt') 'stub-pass'; Set-Content (Join-Path `$d 'name.txt') 'newplayer'
  Copy-Item '$standIn' (Join-Path `$Folder 'eglantine-netpatch.exe')
  Copy-Item '$Launcher' (Join-Path `$Folder 'Duskbloods.exe')
} else { Write-Host 'STUB sign-in: checked in' }
Set-Content (Join-Path `$d 'frontdoor.txt') '127.0.0.1 18443'
exit 0
"@ | Set-Content (Join-Path $g 'beta\beta_signin.ps1')
$out = & cmd.exe /c "`"$g\PLAY-BETA.cmd`" < NUL" 2>&1 | Out-String
$fails = 0
function Check($what, $ok) { if ($ok) { "PASS $what" } else { "FAIL $what"; $script:fails++ } }
Check "first start signed in and 'downloaded' the package" ($out -match 'STUB sign-in: invite code accepted')
Check "no 'package incomplete' stop" ($out -notmatch 'package is incomplete')
$run = Get-ChildItem (Join-Path $g 'user\duskbloods_test\runs') -Directory -ErrorAction SilentlyContinue | Select-Object -First 1
$log = if ($run) { [IO.File]::ReadAllBytes((Join-Path $run.FullName 'two_instances.log')) } else { $null }
Check "the game was started on this first start" ($run -ne $null)
Check "... through Duskbloods.exe --start-game (LF log = the new start)" ($log -and -not ([Text.Encoding]::ASCII.GetString($log)).Contains("`r`n"))
Check "the regulation cache was filled" (Test-Path (Join-Path $g 'user\duskbloods_test\nand\system\save\bcat\0400D1D02399A000\Regulation\regulation_nt_1_0.bin'))
$console = if ($run) { [string](Get-Content (Join-Path $run.FullName 'P1\console.log') -Raw) } else { '' }
Check "the emulator got the package's server link and its game" (($console -match 'STANDIN args=-g (.+)') -and [IO.Path]::GetFullPath($Matches[1].Trim()) -eq $gameMain -and $console.Contains('EDEN_NX2_ONLINE_SERVER=127.0.0.1:18443'))
if ($fails) { "--- cmd output:"; $out }
Remove-Item -Recurse -Force $top
"$fails failure(s)"
exit $fails
