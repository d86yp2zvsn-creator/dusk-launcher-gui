# The game section of the new PLAY-BETA.cmd ("rem ---- your game" .. ":regdone", plus its DUSK_GAME lines), run by cmd.exe
# as written, in a stand-in package folder, for each kind of game: .nup found next to the package, .nup in game.txt,
# .nsp without / with a regulation cache, the extracted folder, and a wrong path (no answer at the prompt).
# Uses the built launcher for --extract-regulation; never starts an emulator.
param([Parameter(Mandatory = $true)][string]$PlayBeta, [Parameter(Mandatory = $true)][string]$Exe)
$ErrorActionPreference = 'Stop'
$lines = [IO.File]::ReadAllLines($PlayBeta)
$a = [Array]::FindIndex($lines, [Predicate[string]] { param($l) $l.StartsWith('rem ---- your game') })
$b = [Array]::FindIndex($lines, [Predicate[string]] { param($l) $l -eq ':regdone' })
$g = [Array]::FindIndex($lines, [Predicate[string]] { param($l) $l.StartsWith('set "DUSK_GAME=') })
if ($a -lt 0 -or $b -le $a -or $g -le $b) { throw 'markers not found' }
$body = @('@echo off') + $lines[$a..$b] + $lines[$g..($g + 1)] + @('echo RESULT GAMEMAIN=%GAMEMAIN%', 'echo RESULT DUSK_GAME=%DUSK_GAME%', 'exit /b 0')
$fails = 0
function Check($what, $ok) { if ($ok) { "PASS $what" } else { "FAIL $what"; $script:fails++ } }
function NewPkg {
    $t = Join-Path $env:TEMP ('dusk nup cmd ' + [guid]::NewGuid().ToString('N').Substring(0, 6))   # a space on purpose
    $p = Join-Path $t 'pkg'
    New-Item -ItemType Directory -Force (Join-Path $p 'user\beta') | Out-Null
    [IO.File]::WriteAllLines((Join-Path $p 'game-section.cmd'), $body)
    Copy-Item $Exe (Join-Path $p 'Duskbloods.exe')
    return $p
}
function RunIt($p) { & cmd.exe /c "`"$p\game-section.cmd`" < NUL" 2>&1 | Out-String }
function Reg($p) { Join-Path $p 'user\duskbloods_test\nand\system\save\bcat\0400D1D02399A000\Regulation\regulation_nt_1_0.bin' }
$mock = Join-Path $PSScriptRoot 'make_mock_nup.py'

# 1. a .nup next to the package folder, nothing chosen yet
$p = NewPkg; $nup = Join-Path (Split-Path $p) 'The Duskbloods NT.nup'
& python -I $mock $nup 'regulation one' | Out-Null
$o = RunIt $p
Check '.nup beside the package is found; the emulator gets the file' ($o -match [regex]::Escape("RESULT GAMEMAIN=$nup") -and $o -match [regex]::Escape("RESULT DUSK_GAME=$nup"))
Check '... regulation read out of the .nup' ((Test-Path (Reg $p)) -and [IO.File]::ReadAllText((Reg $p)) -eq 'regulation one')
Check '... game.txt remembers the file' (([IO.File]::ReadAllText((Join-Path $p 'user\beta\game.txt'))).Trim() -eq $nup)
Remove-Item -Recurse -Force (Split-Path $p)

# 2. a .nup chosen in game.txt (elsewhere)
$p = NewPkg; $nup = Join-Path (Split-Path $p) 'elsewhere\game.nup'; New-Item -ItemType Directory -Force (Split-Path $nup) | Out-Null
& python -I $mock $nup 'regulation two' | Out-Null
Set-Content (Join-Path $p 'user\beta\game.txt') $nup
$o = RunIt $p
Check '.nup from game.txt' ($o -match [regex]::Escape("RESULT DUSK_GAME=$nup") -and [IO.File]::ReadAllText((Reg $p)) -eq 'regulation two')
Remove-Item -Recurse -Force (Split-Path $p)

# 3. a .nsp, no regulation cache yet -> clear stop; 4. the same with a cache -> starts with the file
$p = NewPkg; $nsp = Join-Path (Split-Path $p) 'game.nsp'; Set-Content $nsp 'nsp'
Set-Content (Join-Path $p 'user\beta\game.txt') $nsp
$o = RunIt $p
Check '.nsp without a cache: stops and says why' ($o -match 'encrypted' -and $o -notmatch 'RESULT')
New-Item -ItemType Directory -Force (Split-Path (Reg $p)) | Out-Null; Set-Content (Reg $p) 'cached'
$o = RunIt $p
Check '.nsp with a cache: the emulator gets the file' ($o -match [regex]::Escape("RESULT DUSK_GAME=$nsp"))
Remove-Item -Recurse -Force (Split-Path $p)

# 5. the extracted folder (unchanged behaviour)
$p = NewPkg; $gf = Join-Path (Split-Path $p) 'THE DUSKBLOODS NETWORK TEST VER'
foreach ($d in 'base\exefs', 'base\romfs') { New-Item -ItemType Directory -Force (Join-Path $gf $d) | Out-Null }
Set-Content (Join-Path $gf 'base\exefs\main') 'main'; [IO.File]::WriteAllText((Join-Path $gf 'base\romfs\regulation_nt.bin'), 'folder reg')
$o = RunIt $p
$dg = if ($o -match 'RESULT DUSK_GAME=(.+)') { [IO.Path]::GetFullPath($Matches[1].Trim()) } else { '' }   # the cmd keeps "pkg\..\" (as today)
Check 'folder: DUSK_GAME = base\exefs\main, regulation copied' ($dg -eq "$gf\base\exefs\main" -and [IO.File]::ReadAllText((Reg $p)) -eq 'folder reg')
Remove-Item -Recurse -Force (Split-Path $p)

# 6. a wrong path in game.txt -> asks; no answer -> "No game given"
$p = NewPkg; Set-Content (Join-Path $p 'user\beta\game.txt') 'C:\nowhere\x.zip'
$o = RunIt $p
Check 'wrong path: explained, then asked' ($o -match 'neither the game folder' -and $o -match 'No game given' -and $o -notmatch 'RESULT')
Remove-Item -Recurse -Force (Split-Path $p)

"$fails failure(s)"
exit $fails
