# Duskbloods launcher

Source of `Duskbloods.exe`, the launcher for Duskbloods Online. **Players: download [Duskbloods-Online-Starter.zip](https://github.com/d86yp2zvsn-creator/lichii-dusk/releases/download/duskbloods-online-latest/Duskbloods-Online-Starter.zip), not this source.**

It signs you in as a guest, downloads the emulator and updates (each list of files is signed and checked), checks your setup and starts the game. It contains no game, keys or firmware. The emulator it downloads is based on [Lichii-Dusk](https://github.com/BuildCraft-Team/lichii-dusk).

## Developer notes

`Duskbloods.exe`: a Windows GUI that does what `PLAY-BETA.cmd` + `beta\beta_signin.ps1` + `beta\starter_update.ps1` +
`beta\log_poll.ps1` + `beta\set_name.ps1` do today, in one ~100 KB .NET Framework 4.8 WinForms exe (every Windows 10 / 11
has the runtime). The plan and the decision for the owner: `plans\gui_launcher_PLAN.md` in the workspace.

- Build: `build.cmd` (Roslyn csc of VS Build Tools 2022; no .NET SDK, no NuGet) -> `out\Duskbloods.exe`, `out\DuskSelftest.exe`.
- Offline checks: `out\DuskSelftest.exe` (57 checks: party code + leader choice, client set-up (junction), log upload opt-in, local.cmd via cmd.exe, manifest path rules, update / .new swap / removals, check-in files,
  pass file permissions, env = PLAY-BETA.cmd, local.cmd, test clients, save name port). TLS check against a local test
  server: `out\DuskSelftest.exe tls <ca.pem> <other-ca.pem> <port>`.
- Look at it without a server: `out\Duskbloods.exe --mock` (in-process stand-in server, throw-away mock package in %TEMP%;
  talks to nobody). `--mock --shots <dir>` saves the screens as PNG.
- Since 0.2.0 PLAY starts the game for real. `--simulate` (and always `--mock` / screenshots) only lists what would start (pass and addresses masked); `--really-launch`
  is still accepted (no effect).

Files: `src\Transport.cs` (HTTPS with SNI + pinned beta CA, no curl / PowerShell child processes), `Signin.cs`, `Updater.cs`
(+ launcher self-update), `Launch.cs` (checks, env, start, save name, Authenticode check), `LogPoller.cs`, `Voice.cs` + `Audio.cs`
(Voice & Audio page: devices, mic meter + test, volumes, push-to-talk; setup only - no lobby code), `MainForm.cs`, `Theme.cs`, `Mock.cs`, `SelfTest.cs`.

The exe holds no server address, key or pass: it reads the addresses the package already carries (beta\relays.txt,
user\beta\server.txt, the SERVER line of PLAY-BETA.cmd).
