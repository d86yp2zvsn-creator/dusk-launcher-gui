// EnvParity.cs - structured environment configuration parser (key=value and JSON) with an explicit allowlist of
// approved environment variables. Replaces permissive PLAY-BETA.cmd / local.cmd batch-script execution (never spawns
// cmd.exe) and explicitly blocks EDEN_NX2_PLUGIN from package-provided or user config files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DuskLauncher
{
    public static class EnvParity
    {
        public sealed class Result { public Dictionary<string, string> Env; public string Server; public int Dropped; public string Source; }

        // Explicitly blocked even if a prefix check would otherwise match
        public static readonly HashSet<string> BlockedEnvVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "EDEN_NX2_PLUGIN", "PATH", "PATHEXT", "COMSPEC", "SYSTEMROOT", "WINDIR", "CLIENT", "PROMPT", "TEMP", "TMP",
            "LD_PRELOAD", "LD_LIBRARY_PATH", "DYLD_INSERT_LIBRARIES"
        };

        // Explicit allowlist of approved emulator / game / diagnostic / voice environment variables
        public static readonly HashSet<string> AllowedEnvVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DUSK_GAME", "DUSK_ZT_IP", "DUSK_INSTANCES", "DUSK_GDB_PATCH", "DUSK_GDB_PATCH_6544",
            "DUSK_LEAVE_BREAKS", "DUSK_GDB_WATCH", "DUSK_GDB_MAX_HITS",
            "EDEN_NX2_DUSK_HOST", "EDEN_NX2_DUSK_SHARE", "EDEN_NX2_DUSK_TOKEN", "EDEN_NX2_DUSK_SERVER_ID",
            "EDEN_NX2_DUSK_SELF_KEY", "EDEN_NX2_DUSK_PEER_RELAY", "EDEN_NX2_DUSK_CONSOLE",
            "EDEN_NX2_DUSK_PLAYERS", "EDEN_NX2_DUSK_PEER_NOSELF",
            "EDEN_NX2_DUSK_CHR_WATCH", "EDEN_NX2_DUSK_ECHO_LOG", "EDEN_NX2_DUSK_PC_PROBE",
            "EDEN_NX2_DUSK_FORGE_WATCH", "EDEN_NX2_LOG_SOCKETS", "EDEN_NX2_DUSK_LOG_BYTES",
            "EDEN_NX2_DUSK_LOG_RX", "EDEN_NX2_DUSK_POS_LOG", "EDEN_NX2_DUSK_SMOOTH",
            "EDEN_NX2_DUSK_VOICE", "EDEN_NX2_DUSK_VOICE_IN", "EDEN_NX2_DUSK_VOICE_OUT",
            "EDEN_NX2_DUSK_VOICE_MIC_VOLUME", "EDEN_NX2_DUSK_VOICE_VOLUME", "EDEN_NX2_DUSK_VOICE_PTT",
            "EDEN_NX2_DUSK_VOICE_MODE", "EDEN_NX2_DUSK_VOICE_SYSPROC", "EDEN_NX2_DUSK_VOICE_PAN",
            "EDEN_NX2_DUSK_VOICE_MICTEST", "EDEN_NX2_DUSK_CHAT_WIN", "EDEN_NX2_DUSK_RANKED"
        };

        public static bool IsApprovedEnvVar(string k)
        {
            if (string.IsNullOrEmpty(k)) return false;
            if (BlockedEnvVars.Contains(k)) return false;
            return AllowedEnvVars.Contains(k);
        }

        public static bool IsGameVar(string k)
        {
            return IsApprovedEnvVar(k);
        }

        // Parse KEY=VALUE config file (e.g. beta\launch_env.txt, user\beta\local.env, <client>\client_env.txt)
        public static Dictionary<string, string> ParseKeyValueFile(string path, out int dropped)
        {
            dropped = 0;
            if (string.IsNullOrEmpty(path) || !File.Exists(path) || Files.IsReparsePoint(path)) return null;
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                var t = raw.Trim();
                if (t.Length == 0 || t.StartsWith("#") || t.StartsWith(";")) continue;
                int eq = t.IndexOf('=');
                if (eq <= 0) { dropped++; continue; }
                var k = t.Substring(0, eq).Trim();
                var v = t.Substring(eq + 1).Trim();
                if (!IsApprovedEnvVar(k)) { dropped++; continue; }
                d[k] = v.Length == 0 ? null : v;
            }
            return d;
        }

        // Parse structured JSON config file ({ "env": { ... }, "server": "..." } or flat { "KEY": "VAL" })
        public static Dictionary<string, string> ParseJsonFile(string path, out string server, out int dropped)
        {
            server = null; dropped = 0;
            if (string.IsNullOrEmpty(path) || !File.Exists(path) || Files.IsReparsePoint(path)) return null;
            var root = J.TryRead(File.ReadAllText(path, Encoding.UTF8));
            if (root == null) return null;
            var srv = J.Str(root, "server");
            if (!string.IsNullOrEmpty(srv) && Launch.IsValidServerEndpoint(srv)) server = srv;
            var envObj = J.Dict(root, "env") ?? root;
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in envObj)
            {
                if (kv.Key.Equals("server", StringComparison.OrdinalIgnoreCase) || kv.Key.Equals("env", StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsApprovedEnvVar(kv.Key)) { dropped++; continue; }
                var v = kv.Value == null ? null : Convert.ToString(kv.Value, System.Globalization.CultureInfo.InvariantCulture);
                d[kv.Key] = string.IsNullOrEmpty(v) ? null : v;
            }
            return d;
        }

        // Parse player overrides from user\beta\local.json, user\beta\local.env, or plain set "KEY=VALUE" lines in user\beta\local.cmd.
        // Never invokes cmd.exe.
        public static Dictionary<string, string> ParsePlayerOverrides(Pkg pkg, string serverInput, out string serverOverride, out int dropped)
        {
            serverOverride = null; dropped = 0;
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var jsonPath = pkg.P("user", "beta", "local.json");
            if (File.Exists(jsonPath) && Files.ValidatePathNoReparse(pkg.User, jsonPath))
            {
                int dr; string srv;
                var parsed = ParseJsonFile(jsonPath, out srv, out dr);
                dropped += dr;
                if (srv != null) serverOverride = srv;
                if (parsed != null) foreach (var kv in parsed) d[kv.Key] = kv.Value;
            }
            var envPath = pkg.P("user", "beta", "local.env");
            if (File.Exists(envPath) && Files.ValidatePathNoReparse(pkg.User, envPath))
            {
                int dr;
                var parsed = ParseKeyValueFile(envPath, out dr);
                dropped += dr;
                if (parsed != null) foreach (var kv in parsed) d[kv.Key] = kv.Value;
            }
            var cmdPath = pkg.P("user", "beta", "local.cmd");
            if (File.Exists(cmdPath) && Files.ValidatePathNoReparse(pkg.User, cmdPath))
            {
                foreach (var raw in File.ReadAllLines(cmdPath, Encoding.UTF8))
                {
                    var t = raw.Trim();
                    if (t.Length == 0 || t.StartsWith("::") || Regex.IsMatch(t, "^@?rem(\\s|$)", RegexOptions.IgnoreCase)
                        || t.Equals("@echo off", StringComparison.OrdinalIgnoreCase)) continue;
                    var m = Regex.Match(t, "^set\\s+\"?([A-Za-z0-9_]+)=([^\"]*)\"?$", RegexOptions.IgnoreCase);
                    if (!m.Success) { dropped++; continue; }
                    var k = m.Groups[1].Value;
                    var v = m.Groups[2].Value;
                    if (!string.IsNullOrEmpty(serverInput)) v = v.Replace("%SERVER%", serverInput);
                    if (k.Equals("SERVER", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Launch.IsValidServerEndpoint(v)) serverOverride = v;
                        else dropped++;
                        continue;
                    }
                    if (!IsApprovedEnvVar(k)) { dropped++; continue; }
                    d[k] = v.Length == 0 ? null : v;
                }
            }
            return d;
        }

        // Load structured package + optional client + player config (never executes PLAY-BETA.cmd or cmd.exe).
        public static Result Run(Pkg pkg, Dictionary<string, string> inputs)
        {
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string serverOverride = null;
            int dropped = 0;
            string source = "structured config";

            var jsonCfg = pkg.P("beta", "launch_env.json");
            var txtCfg = pkg.P("beta", "launch_env.txt");
            if (File.Exists(jsonCfg) && Files.ValidatePathNoReparse(pkg.Folder, jsonCfg))
            {
                int dr; string srv;
                var parsed = ParseJsonFile(jsonCfg, out srv, out dr);
                dropped += dr;
                if (srv != null) serverOverride = srv;
                if (parsed != null) foreach (var kv in parsed) env[kv.Key] = kv.Value;
                source = "beta\\launch_env.json";
            }
            else if (File.Exists(txtCfg) && Files.ValidatePathNoReparse(pkg.Folder, txtCfg))
            {
                int dr;
                var parsed = ParseKeyValueFile(txtCfg, out dr);
                dropped += dr;
                if (parsed != null) foreach (var kv in parsed) env[kv.Key] = kv.Value;
                source = "beta\\launch_env.txt";
            }

            string client = null;
            if (inputs != null) inputs.TryGetValue("CLIENT", out client);
            if (!string.IsNullOrEmpty(client) && Regex.IsMatch(client, "^v[0-9]{1,4}$"))
            {
                var cJson = pkg.P(client, "client_env.json");
                var cTxt = pkg.P(client, "client_env.txt");
                if (File.Exists(cJson) && Files.ValidatePathNoReparse(pkg.Folder, cJson))
                {
                    int dr; string srv;
                    var parsed = ParseJsonFile(cJson, out srv, out dr);
                    dropped += dr;
                    if (parsed != null) foreach (var kv in parsed) env[kv.Key] = kv.Value;
                }
                else if (File.Exists(cTxt) && Files.ValidatePathNoReparse(pkg.Folder, cTxt))
                {
                    int dr;
                    var parsed = ParseKeyValueFile(cTxt, out dr);
                    dropped += dr;
                    if (parsed != null) foreach (var kv in parsed) env[kv.Key] = kv.Value;
                }
            }

            string serverIn = null;
            if (inputs != null) inputs.TryGetValue("SERVER", out serverIn);
            int localDropped; string localSrv;
            var local = ParsePlayerOverrides(pkg, serverIn, out localSrv, out localDropped);
            dropped += localDropped;
            if (localSrv != null) serverOverride = localSrv;
            foreach (var kv in local) env[kv.Key] = kv.Value;

            return new Result { Env = env, Server = serverOverride, Dropped = dropped, Source = source };
        }
    }
}
