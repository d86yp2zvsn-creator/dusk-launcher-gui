r"""Make the PLAY-BETA.cmd variants that start the game through Duskbloods.exe --start-game (launcher 0.3.0) instead of the
PyInstaller launcher (Defender: Bearfoos.B!ml), from the package's current PLAY-BETA.cmd:

  python -I make_playbeta_030.py <current PLAY-BETA.cmd> <out folder>

  <out>\PLAY-BETA.cmd                         the future channel version (self-update swap lines kept)
  <out>\PLAY-BETA - start via Duskbloods.exe (TEST 0.3.0).cmd
                                              the owner's side-by-side test file: the swap lines are REMOVED (in a file
                                              with another name they would move a downloaded PLAY-BETA.cmd.new over the
                                              test file itself); the update path stays as it is (PLAY-BETA.cmd.new waits
                                              for the real PLAY-BETA.cmd).
Changes in both: the "starter?" and "package incomplete" checks look for eglantine-netpatch.exe; the game is started with
  start "" /wait "%~dp0Duskbloods.exe" --start-game --join %SERVER% --root "%~dp0." [--client %CLIENT%]
and only when Duskbloods.exe is missing with the old exe as before (the fallback while it still exists).
"""
import sys
from pathlib import Path

src, out = Path(sys.argv[1]), Path(sys.argv[2])
raw = src.read_bytes()
assert b'\r\n' in raw and not b'\n' in raw.replace(b'\r\n', b''), 'expected CRLF'
s = raw.decode('ascii')


def rep(a, b, n=1):
    global s
    assert s.count(a) == n, (a[:70], s.count(a))
    s = s.replace(a, b)


rep('if not exist "%~dp0%EXE%" if exist "%~dp0beta\\beta_signin.ps1" (',
    'rem 0.3.0: a starter is recognised by the missing emulator (the PyInstaller launcher is no longer needed)\r\n'
    'if not exist "%~dp0eglantine-netpatch.exe" if exist "%~dp0beta\\beta_signin.ps1" (')
rep('if not exist "%~dp0%EXE%" ( echo "%EXE%" is missing - the package is incomplete. & pause & exit /b 1 )',
    'if not exist "%~dp0eglantine-netpatch.exe" ( echo "eglantine-netpatch.exe" is missing - the package is incomplete. & pause & exit /b 1 )')
rep('if defined CLIENT goto startclient\r\nstart "" /wait "%EXE%" --two-instances --join %SERVER%\r\ngoto afterplay\r\n',
    'rem ---- the game start (launcher 0.3.0, 2026-11-27): Duskbloods.exe starts the emulator itself (the same steps as the\r\n'
    'rem      PyInstaller launcher, which Windows Defender flags); the old exe only while Duskbloods.exe is missing ----\r\n'
    'if not exist "%~dp0Duskbloods.exe" goto oldstart\r\n'
    'set "CLIENTARG="\r\n'
    'if defined CLIENT set "CLIENTARG=--client %CLIENT%"\r\n'
    'start "" /wait "%~dp0Duskbloods.exe" --start-game --join %SERVER% --root "%~dp0." %CLIENTARG%\r\n'
    'if defined CLIENT powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0beta\\client_prepare.ps1" -Folder "%~dp0." -Mode cleanup -Client %CLIENT%\r\n'
    'goto afterplay\r\n'
    ':oldstart\r\n'
    'if defined CLIENT goto startclient\r\n'
    'start "" /wait "%EXE%" --two-instances --join %SERVER%\r\n'
    'goto afterplay\r\n')
channel = s
out.mkdir(parents=True, exist_ok=True)
(out / 'PLAY-BETA.cmd').write_bytes(channel.encode('ascii'))

# the side-by-side test file: no self-update swaps (they would overwrite this file with the channel's PLAY-BETA.cmd)
t = channel
a1 = 'if exist "%~dp0PLAY-BETA.cmd.new" ( move /y "%~dp0PLAY-BETA.cmd.new" "%~f0" >nul && "%~f0" %* )\r\n'
assert t.count(a1) == 1
t = t.replace(a1, 'rem TEST FILE (launcher 0.3.0): no self-update swap here - a new PLAY-BETA.cmd waits as PLAY-BETA.cmd.new for the real one\r\n')
a2 = 'if not defined DUSK_STARTER_DONE if errorlevel 10 if exist "%~dp0PLAY-BETA.cmd.new" ( set "DUSK_STARTER_DONE=1" & move /y "%~dp0PLAY-BETA.cmd.new" "%~f0" >nul && "%~f0" %* )\r\n'
assert t.count(a2) == 1
t = t.replace(a2, '')
assert 'move /y "%~dp0PLAY-BETA.cmd.new" "%~f0"' not in t
# the owner's test copy of the launcher has its own name: the testers channel lists Duskbloods.exe (an older version)
# and the update would put that back over a test build
assert t.count('"%~dp0Duskbloods.exe"') == 2
t = t.replace('"%~dp0Duskbloods.exe"', '"%~dp0Duskbloods-0.3.0-test.exe"')
(out / 'PLAY-BETA - start via Duskbloods.exe (TEST 0.3.0).cmd').write_bytes(t.encode('ascii'))
print('written:', out / 'PLAY-BETA.cmd', '|', out / 'PLAY-BETA - start via Duskbloods.exe (TEST 0.3.0).cmd')
