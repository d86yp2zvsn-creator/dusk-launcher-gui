r"""Parity test: Duskbloods.exe --start-game (GameStart.cs) vs the ORIGINAL PyInstaller launcher path
(play_two_zerotier.py, join mode). Nothing is started: the original's subprocess.Popen is replaced by a recorder, the
launcher's side is DuskSelftest.exe startplan (GameStart.Prepare). Both run on identical copies of a mock package with
the same environment (as PLAY-BETA.cmd sets it), then everything is compared: argv, cwd, the whole environment, the
qt-config.ini result, the run folder contents.

  python -I tests\start_parity.py <play_two_zerotier.py> <DuskSelftest.exe>
"""
import json, os, runpy, shutil, subprocess, sys, tempfile, types
from pathlib import Path

ORIG, SELFTEST = Path(sys.argv[1]), Path(sys.argv[2])
JOIN = '192.0.2.77'
QT = ('[UI]\nnand_directory=C:/old/nand\nnand_directory\\default=true\nsave_directory=C:/old/save\nsave_directory\\default=true\n'
      'load_directory=x\nsdmc_directory=y\nairplane_mode=true\nairplane_mode\\default=false\nuse_gdbstub=true\n'
      'check_for_updates=true\ncheck_for_updates\\default=true\npauseWhenInBackground=true\nmuteWhenInBackground=true\n'
      'unrelated=keep me\n[Renderer]\nbackend=1\n')


def make_pkg(root: Path, client=None):
    for d in ('user/duskbloods_test/nand', 'user/duskbloods_test/save', 'user/duskbloods_test/pki', 'user/keys', 'user/config',
              'user/log', 'game/THE DUSKBLOODS NETWORK TEST VER/base/exefs'):
        (root / d).mkdir(parents=True, exist_ok=True)
    (root / 'user/duskbloods_test/pki/ca.der').write_bytes(b'ca')
    (root / 'user/keys/prod.keys').write_text('k')
    (root / 'user/config/qt-config.ini').write_bytes(QT.replace('\n', '\r\n').encode())
    (root / 'user/log/eden_log.txt').write_text('emulator log')
    (root / 'game/THE DUSKBLOODS NETWORK TEST VER/base/exefs/main').write_bytes(b'main')
    (root / 'eglantine-netpatch.exe').write_bytes(b'not a program')
    if client:   # a test client folder: its own exe; user\ as a full copy (the real one is a junction to the package's)
        c = root / client
        c.mkdir()
        (c / 'eglantine-netpatch.exe').write_bytes(b'client exe')
        shutil.copytree(root / 'user', c / 'user')
    return root


def run_original(nd: Path, env: dict):
    rec = {}

    class FakeProc:
        pid = 4242
        def poll(self): return 0

    def fake_popen(args, cwd=None, env=None, stdout=None, stderr=None, creationflags=0, **kw):
        rec.update(argv=[str(a) for a in args], cwd=str(cwd), env=dict(env), stdout=getattr(stdout, 'name', None))
        return FakeProc()

    def fake_run(args, *a, **kw):
        return types.SimpleNamespace(stdout='', returncode=0)

    saved = (subprocess.Popen, subprocess.run, dict(os.environ), sys.argv[:], os.getcwd())
    try:
        os.environ.clear(); os.environ.update(env)
        subprocess.Popen, subprocess.run = fake_popen, fake_run
        sys.argv = [str(ORIG), '--root', str(nd), '--join', JOIN]
        runpy.run_path(str(ORIG), run_name='__main__')
    finally:
        subprocess.Popen, subprocess.run = saved[0], saved[1]
        os.environ.clear(); os.environ.update(saved[2]); sys.argv = saved[3]; os.chdir(saved[4])
    return rec


def run_launcher(root: Path, client, env: dict, out: Path):
    args = [str(SELFTEST), 'startplan', str(root), JOIN] + ([client] if client else []) + [str(out)]
    r = subprocess.run(args, env=env, capture_output=True, text=True)
    return json.loads(out.read_text(encoding='utf-8'))


def runs(nd: Path):
    d = nd / 'user/duskbloods_test/runs'
    return sorted(d.iterdir())[-1] if d.exists() else None


def norm_env(e: dict, run: Path):
    return {k.upper(): (v.replace(str(run), '<RUN>') if run else v) for k, v in e.items()}


def compare(label, client=None):
    t = Path(tempfile.mkdtemp(prefix='dusk_parity_'))
    a, b = make_pkg(t / 'orig', client), make_pkg(t / 'gui', client)
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(('EDEN_', 'DUSK_'))}
    env.update(DUSK_GAME=str(a / 'game/THE DUSKBLOODS NETWORK TEST VER/base/exefs/main'), DUSK_ZT_IP='192.0.2.10',
               EDEN_NX2_DUSK_SHARE='net://192.0.2.1:27030/lab', EDEN_NX2_DUSK_TOKEN='p', EDEN_NX2_UDP_TRACE='outer-must-lose',
               EDEN_NATIVE_X='dropped', SDL_AUDIODRIVER='dummy', DUSK_INSTANCES='', EDEN_NX2_DUSK_HOST='')
    nd_a = a / client if client else a
    orig = run_original(nd_a, env)
    env_b = dict(env, DUSK_GAME=str(b / 'game/THE DUSKBLOODS NETWORK TEST VER/base/exefs/main'))
    gui = run_launcher(b, client, env_b, t / 'plan.json')
    nd_b = b / client if client else b
    fails = []
    if gui.get('error'):
        fails.append('launcher error: ' + gui['error'])
    else:
        ra, rb = runs(nd_a), runs(nd_b)
        ea = norm_env(orig['env'], ra); eb = norm_env(gui['env'], rb)
        ea = {k: v.replace(str(a), '<PKG>') for k, v in ea.items()}; eb = {k: v.replace(str(b), '<PKG>') for k, v in eb.items()}
        for k in sorted(set(ea) | set(eb)):
            if ea.get(k) != eb.get(k):
                fails.append('env %s: original=%r launcher=%r' % (k, ea.get(k), eb.get(k)))
        argv_a = [x.replace(str(a), '<PKG>') for x in orig['argv']]; argv_b = [x.replace(str(b), '<PKG>') for x in gui['argv']]
        if argv_a != argv_b: fails.append('argv: %r vs %r' % (argv_a, argv_b))
        if orig['cwd'].replace(str(a), '<PKG>') != gui['cwd'].replace(str(b), '<PKG>'): fails.append('cwd: %r vs %r' % (orig['cwd'], gui['cwd']))
        qa = (nd_a / 'user/config/qt-config.ini').read_bytes().replace(str(a).replace('\\', '/').encode(), b'<PKG>')
        qb = (nd_b / 'user/config/qt-config.ini').read_bytes().replace(str(b).replace('\\', '/').encode(), b'<PKG>')
        if qa != qb: fails.append('qt-config.ini differs:\n--- original\n%s\n--- launcher\n%s' % (qa.decode(), qb.decode()))
        la = sorted(p.relative_to(ra).as_posix() for p in ra.rglob('*')); lb = sorted(p.relative_to(rb).as_posix() for p in rb.rglob('*'))
        # before the start: P1/console.log (opened at the start) and P1/emulator.log (copied after the game closed) are made
        # by the start itself - the original here already ran to its end (fake process), the launcher only prepared
        la = [x for x in la if x not in ('P1/console.log', 'P1/emulator.log')]
        if la != lb: fails.append('run folder before the start: %r vs %r' % (la, lb))
        for k in ('nand_directory', 'airplane_mode'):
            if k + '=' not in qb.decode(): fails.append('qt-config misses ' + k)
        print('   checked: %d env keys, argv %s, cwd, qt-config.ini (%d bytes), run folder %s' % (len(ea), argv_b[1:], len(qb), lb))
    shutil.rmtree(t, ignore_errors=True)
    print(('PASS ' if not fails else 'FAIL ') + label)
    for f in fails: print('     ' + f)
    return not fails


ok = compare('package (normal client)') & compare('test client v430', 'v430')
print('parity: ' + ('ALL PASS' if ok else 'DIFFERENCES'))
sys.exit(0 if ok else 1)
