r"""PLAY-BETA.cmd that accepts the game as a FILE (.nup / .nsp / .xci) besides the extracted folder (launcher 0.3.1), made
from the channel's PLAY-BETA.cmd (0.3.0, sha256 2ee4ecfd...):

  python -I make_playbeta_031.py <channel PLAY-BETA.cmd> <out folder>

  <out>\PLAY-BETA.cmd                                   the future channel version
  <out>\PLAY-BETA - game file test (TEST 0.3.1).cmd     the owner's side-by-side test file: no self-update swap lines,
                                                        Duskbloods.exe -> Duskbloods-0.3.1-test.exe
Changes:
  - GAME may be a folder (base\exefs\main) or an existing .nup / .nsp / .xci file; GAMEMAIN = what the emulator gets
    with -g (the folder's base\exefs\main, or the file itself); a .nup next to the package / its folder is found by itself
  - regulation cache: folder -> copy from romfs (as before); .nup -> Duskbloods.exe --extract-regulation (stored plainly,
    sha256-checked); .nsp / .xci -> encrypted, so a clear stop when no cache exists yet
  - set "DUSK_GAME=%GAMEMAIN%" (+ a fallback line for launchers older than 0.3.1, whose env parity does not pass GAMEMAIN)
"""
import sys
from pathlib import Path

src, out = Path(sys.argv[1]), Path(sys.argv[2])
raw = src.read_bytes()
assert b'\r\n' in raw and b'\n' not in raw.replace(b'\r\n', b''), 'expected CRLF'
s = raw.decode('ascii')


def rep(a, b, n=1):
    global s
    assert s.count(a) == n, (a[:70], s.count(a))
    s = s.replace(a, b)


rep('rem ---- your game folder (THE DUSKBLOODS NETWORK TEST VER, the one holding base\\exefs\\main) ----\r\n',
    'rem ---- your game: the folder THE DUSKBLOODS NETWORK TEST VER (the one holding base\\exefs\\main), or a Network Test\r\n'
    'rem      .nup / .nsp / .xci file (launcher 0.3.1; the emulator loads the file itself) ----\r\n')
rep('if not defined GAME if exist "%~dp0THE DUSKBLOODS NETWORK TEST VER\\base\\exefs\\main" set "GAME=%~dp0THE DUSKBLOODS NETWORK TEST VER"\r\n',
    'if not defined GAME if exist "%~dp0THE DUSKBLOODS NETWORK TEST VER\\base\\exefs\\main" set "GAME=%~dp0THE DUSKBLOODS NETWORK TEST VER"\r\n'
    'if not defined GAME for %%F in ("%~dp0*.nup") do if not defined GAME set "GAME=%%~fF"\r\n'
    'if not defined GAME for %%F in ("%~dp0..\\*.nup") do if not defined GAME set "GAME=%%~fF"\r\n')
rep('  echo Where is your game folder? Paste the full path of "THE DUSKBLOODS NETWORK TEST VER"\r\n'
    '  echo ^(the folder that holds base\\exefs\\main^), then press Enter.\r\n'
    '  set /p "GAME=Game folder: "\r\n',
    '  echo Where is your game? Paste the full path of the folder "THE DUSKBLOODS NETWORK TEST VER"\r\n'
    '  echo ^(the one that holds base\\exefs\\main^) or of your .nup / .nsp / .xci file, then press Enter.\r\n'
    '  set /p "GAME=Game folder or file: "\r\n')
rep('if not defined GAME ( echo No folder given. & pause & exit /b 1 )\r\n',
    'if not defined GAME ( echo No game given. & pause & exit /b 1 )\r\n')
rep('if not exist "%GAME%\\base\\exefs\\main" (\r\n'
    '  echo "%GAME%\\base\\exefs\\main" does not exist.\r\n'
    '  set "GAME="\r\n'
    '  goto askgame\r\n'
    ')\r\n',
    'set "GAMEMAIN="\r\n'
    'set "GEXT="\r\n'
    'for %%I in ("%GAME%") do set "GEXT=%%~xI"\r\n'
    'if exist "%GAME%" if not exist "%GAME%\\" for %%X in (.nup .nsp .xci) do if /i "%GEXT%"=="%%X" set "GAMEMAIN=%GAME%"\r\n'
    'if not defined GAMEMAIN if exist "%GAME%\\base\\exefs\\main" set "GAMEMAIN=%GAME%\\base\\exefs\\main"\r\n'
    'if not defined GAMEMAIN (\r\n'
    '  echo "%GAME%" is neither the game folder ^(with base\\exefs\\main^) nor a .nup / .nsp / .xci file.\r\n'
    '  set "GAME="\r\n'
    '  goto askgame\r\n'
    ')\r\n')
rep('if not exist "%BCAT%\\regulation_nt_1_0.bin" (\r\n'
    '  if not exist "%GAME%\\base\\romfs\\regulation_nt.bin" ( echo "%GAME%\\base\\romfs\\regulation_nt.bin" is missing - is the game folder complete? & pause & exit /b 1 )\r\n'
    '  if not exist "%BCAT%" mkdir "%BCAT%"\r\n'
    '  copy /y "%GAME%\\base\\romfs\\regulation_nt.bin" "%BCAT%\\regulation_nt_1_0.bin" >nul\r\n'
    ')\r\n',
    'if exist "%BCAT%\\regulation_nt_1_0.bin" goto regdone\r\n'
    'if not exist "%BCAT%" mkdir "%BCAT%"\r\n'
    'if not "%GAMEMAIN%"=="%GAME%" goto regfolder\r\n'
    'rem a .nup stores regulation_nt.bin plainly (Duskbloods.exe reads it out, sha256-checked); .nsp / .xci are encrypted\r\n'
    'if /i not "%GEXT%"==".nup" ( echo Your %GEXT% file keeps the game regulation encrypted. Start once with the extracted game folder or a .nup - it is kept afterwards. & pause & exit /b 1 )\r\n'
    'if not exist "%~dp0Duskbloods.exe" ( echo Duskbloods.exe is missing - it is needed to read the regulation out of your .nup. & pause & exit /b 1 )\r\n'
    'start "" /wait "%~dp0Duskbloods.exe" --extract-regulation "%GAME%" "%BCAT%\\regulation_nt_1_0.bin"\r\n'
    'if not exist "%BCAT%\\regulation_nt_1_0.bin" ( echo Could not read regulation_nt.bin from "%GAME%" - is it the Network Test .nup? & pause & exit /b 1 )\r\n'
    'goto regdone\r\n'
    ':regfolder\r\n'
    'if not exist "%GAME%\\base\\romfs\\regulation_nt.bin" ( echo "%GAME%\\base\\romfs\\regulation_nt.bin" is missing - is the game folder complete? & pause & exit /b 1 )\r\n'
    'copy /y "%GAME%\\base\\romfs\\regulation_nt.bin" "%BCAT%\\regulation_nt_1_0.bin" >nul\r\n'
    ':regdone\r\n')
rep('set "DUSK_GAME=%GAME%\\base\\exefs\\main"\r\n',
    'set "DUSK_GAME=%GAMEMAIN%"\r\n'
    'if not defined DUSK_GAME set "DUSK_GAME=%GAME%\\base\\exefs\\main"\r\n')
channel = s
out.mkdir(parents=True, exist_ok=True)
(out / 'PLAY-BETA.cmd').write_bytes(channel.encode('ascii'))

t = channel
a1 = 'if exist "%~dp0PLAY-BETA.cmd.new" ( move /y "%~dp0PLAY-BETA.cmd.new" "%~f0" >nul && "%~f0" %* )\r\n'
assert t.count(a1) == 1
t = t.replace(a1, 'rem TEST FILE (launcher 0.3.1): no self-update swap here - a new PLAY-BETA.cmd waits as PLAY-BETA.cmd.new for the real one\r\n')
a2 = 'if not defined DUSK_STARTER_DONE if errorlevel 10 if exist "%~dp0PLAY-BETA.cmd.new" ( set "DUSK_STARTER_DONE=1" & move /y "%~dp0PLAY-BETA.cmd.new" "%~f0" >nul && "%~f0" %* )\r\n'
assert t.count(a2) == 1
t = t.replace(a2, '')
assert 'move /y "%~dp0PLAY-BETA.cmd.new" "%~f0"' not in t
n = t.count('"%~dp0Duskbloods.exe"')
assert n == 4, n
t = t.replace('"%~dp0Duskbloods.exe"', '"%~dp0Duskbloods-0.3.1-test.exe"')
t = t.replace('echo Duskbloods.exe is missing', 'echo Duskbloods-0.3.1-test.exe is missing')
(out / 'PLAY-BETA - game file test (TEST 0.3.1).cmd').write_bytes(t.encode('ascii'))
print('written:', out / 'PLAY-BETA.cmd', '|', out / 'PLAY-BETA - game file test (TEST 0.3.1).cmd')
