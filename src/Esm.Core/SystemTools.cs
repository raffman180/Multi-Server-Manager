using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Win32;

namespace Esm.Core;

/// <summary>SteamCMD download and app_update.</summary>
public static class SteamCmd
{
    public static async Task<string> DownloadAsync(string folder, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var zipPath = Path.Combine(folder, $"steamcmd-{Guid.NewGuid():N}.zip");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        try
        {
            using var resp = await http.GetAsync(GameData.SteamCmdDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            await using (var fs = File.Create(zipPath))
                await resp.Content.CopyToAsync(fs, ct);
            ZipFile.ExtractToDirectory(zipPath, folder, overwriteFiles: true);
            return Path.Combine(folder, "steamcmd.exe");
        }
        finally { if (File.Exists(zipPath)) File.Delete(zipPath); }
    }

    /// <summary>Installs or updates Enshrouded with the manager's existing console behavior.</summary>
    public static Task<int> AppUpdateAsync(string steamCmdExe, string targetDir, bool showWindow, CancellationToken ct = default)
        => AppUpdateAsync(steamCmdExe, targetDir, GameData.AppId, showWindow, ct);

    /// <summary>One SteamCMD at a time: parallel runs share its own files and fail.</summary>
    internal static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<int> AppUpdateAsync(string steamCmdExe, string targetDir, string appId, bool showWindow,
        CancellationToken ct = default, string? branch = null, IProgress<string>? output = null)
    {
        await Gate.WaitAsync(ct);
        try { return await RunUpdateAsync(steamCmdExe, targetDir, appId, showWindow, ct, branch, output, validate: true); }
        finally { Gate.Release(); }
    }

    /// <summary>Incremental update. Check again after waiting for other installations or Workshop downloads.</summary>
    public static async Task<string> UpdateInstalledAsync(string steamCmdExe, string targetDir, string appId,
        string? branch, Action ensureOffline, IProgress<string> output)
    {
        await Gate.WaitAsync();
        try
        {
            ensureOffline();
            var result = new UpdateOutput(appId, output);
            var code = await RunUpdateAsync(steamCmdExe, targetDir, appId, false, default, branch, result, validate: false);
            return result.CompletionMessage(code);
        }
        finally { Gate.Release(); }
    }

    // Read the result synchronously on the stream readers, even if the UI hasn't processed its progress queue yet.
    internal sealed class UpdateOutput(string appId, IProgress<string> output) : IProgress<string>
    {
        string? _error;
        bool _success, _unchanged;

        public void Report(string line)
        {
            output.Report(line);
            if (line.StartsWith("ERROR!", StringComparison.OrdinalIgnoreCase)) _error = line;
            if (!line.Contains($"Success! App '{appId}'", StringComparison.OrdinalIgnoreCase)) return;
            _success = true;
            if (line.Contains("already up to date", StringComparison.OrdinalIgnoreCase)) _unchanged = true;
        }

        public string CompletionMessage(int code)
        {
            if (_error is not null) throw new InvalidOperationException(_error);
            if (code != 0) throw new InvalidOperationException($"SteamCMD: {code}");
            if (!_success) throw new InvalidOperationException(Text.T(
                "SteamCMD hat das Update nicht bestätigt. Prüfe das Protokoll.",
                "SteamCMD did not confirm the update. Check the log."));
            return _unchanged
                ? Text.T("Der Server ist bereits aktuell.", "The server is already up to date.")
                : Text.T("Server aktualisiert. Du kannst ihn jetzt starten.", "Server updated. You can start it now.");
        }
    }

    static async Task<int> RunUpdateAsync(string steamCmdExe, string targetDir, string appId, bool showWindow,
        CancellationToken ct, string? branch, IProgress<string>? output, bool validate)
    {
        var path = Path.GetFullPath(steamCmdExe);
        var psi = new ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = false,
            CreateNoWindow = !showWindow,
            RedirectStandardOutput = output is not null,
            RedirectStandardError = output is not null,
        };
        foreach (var a in new[] { "+force_install_dir", targetDir, "+login", "anonymous", "+app_update", appId })
            psi.ArgumentList.Add(a);
        if (!string.IsNullOrEmpty(branch))
        {
            psi.ArgumentList.Add("-beta");
            psi.ArgumentList.Add(branch);
        }
        if (validate) psi.ArgumentList.Add("validate");
        psi.ArgumentList.Add("+quit");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("SteamCMD did not start.");
        if (output is null)
        {
            await p.WaitForExitAsync(ct);
            return p.ExitCode;
        }

        var stdout = ReadOutputAsync(p.StandardOutput, output, ct);
        var stderr = ReadOutputAsync(p.StandardError, output, ct);
        await Task.WhenAll(p.WaitForExitAsync(ct), stdout, stderr);
        return p.ExitCode == 0 && (await stdout || await stderr) ? 1 : p.ExitCode;
    }

    static async Task<bool> ReadOutputAsync(StreamReader stream, IProgress<string> output, CancellationToken ct)
    {
        var error = false;
        while (await stream.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            var clean = line.Trim();
            if (clean.Length == 0) continue;
            output.Report(clean);
            error |= clean.StartsWith("ERROR!", StringComparison.OrdinalIgnoreCase);
        }
        return error;
    }
}

/// <summary>Per-user "Run" entry (HKCU, no admin rights). Only runs after a user signs in.</summary>
public sealed class WindowsAutostart(string runKey = WindowsAutostart.DefaultRunKey, string valueName = WindowsAutostart.DefaultValueName)
{
    public const string DefaultRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultValueName = "Enshrouded Server Manager [RM]";
    public const string Argument = "--autostart";

    public static string CommandFor(string exePath) => $"\"{exePath}\" {Argument}";

    public string? Current()
    {
        using var k = Registry.CurrentUser.OpenSubKey(runKey);
        return k?.GetValue(valueName) as string;
    }

    public bool IsEnabled => Current() is not null;

    public void Set(bool enabled, string exePath)
    {
        using var k = Registry.CurrentUser.CreateSubKey(runKey, writable: true);
        if (enabled) k.SetValue(valueName, CommandFor(exePath), RegistryValueKind.String);
        else if (k.GetValue(valueName) is not null) k.DeleteValue(valueName);
    }

    /// <summary>The exe the entry starts, or null.</summary>
    public string? TargetExe()
    {
        var cur = Current()?.Trim();
        if (string.IsNullOrEmpty(cur)) return null;
        if (cur.StartsWith('"'))
        {
            var end = cur.IndexOf('"', 1);
            return end > 1 ? cur[1..end] : null;
        }
        var space = cur.IndexOf(' ');
        return space > 0 ? cur[..space] : cur;
    }

    public bool PointsTo(string exePath) =>
        TargetExe() is { } t && string.Equals(Path.GetFullPath(t), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Points the entry at this exe only when the exe it names no longer exists (the manager was moved).
    /// An entry that starts another existing program (e.g. the older Python manager) is left alone.
    /// </summary>
    public bool RepairIfMoved(string exePath)
    {
        var target = TargetExe();
        if (target is null || PointsTo(exePath) || File.Exists(target)) return false;
        Set(true, exePath);
        return true;
    }
}

public static class Firewall
{
    public static string RuleName(int port) => $"Enshrouded Server UDP {port}";

    /// <summary>Creates (or replaces) the inbound UDP rule. Shows the UAC prompt. False if cancelled.</summary>
    public static bool AddRule(int port, string? programPath)
    {
        var rule = RuleName(port);
        var program = string.IsNullOrEmpty(programPath) ? "" : $" program=\"{programPath}\"";
        var args = $"/c netsh advfirewall firewall delete rule name=\"{rule}\" >nul & " +
                   $"netsh advfirewall firewall add rule name=\"{rule}\" dir=in action=allow protocol=UDP localport={port}{program}";
        return Native.RunElevated("cmd.exe", args);
    }

    /// <summary>True when a rule with our name exists (reading needs no admin rights).</summary>
    public static bool RuleExists(int port) => NamedRuleExists(RuleName(port));

    public static string RemoteRuleName(int port) => $"Enshrouded Server Manager Fernzugriff {port}";

    /// <summary>
    /// Inbound TCP (control) and UDP (search) for the manager itself, only from the local subnet. Shows the UAC prompt.
    /// </summary>
    public static bool AddRemoteRule(int port, string managerExe)
    {
        var rule = RemoteRuleName(port);
        var common = $"dir=in action=allow localport={port} remoteip=localsubnet program=\"{managerExe}\" profile=any";
        var args = $"/c netsh advfirewall firewall delete rule name=\"{rule}\" >nul & " +
                   $"netsh advfirewall firewall add rule name=\"{rule}\" protocol=TCP {common} & " +
                   $"netsh advfirewall firewall add rule name=\"{rule}\" protocol=UDP {common}";
        return Native.RunElevated("cmd.exe", args);
    }

    public static bool RemoteRuleExists(int port) => NamedRuleExists(RemoteRuleName(port));

    public static string InternetRuleName(int port) => $"Enshrouded Server Manager Internet {port}";

    /// <summary>
    /// Inbound TCP for the manager itself from any address (remote access over the internet). Shows the UAC prompt.
    /// The manager still checks every connection (access key, lockout); the router needs a TCP port forward too.
    /// </summary>
    public static bool AddInternetRule(int port, string managerExe)
    {
        var rule = InternetRuleName(port);
        var args = $"/c netsh advfirewall firewall delete rule name=\"{rule}\" >nul & " +
                   $"netsh advfirewall firewall add rule name=\"{rule}\" protocol=TCP dir=in action=allow localport={port} program=\"{managerExe}\" profile=any";
        return Native.RunElevated("cmd.exe", args);
    }

    public static bool InternetRuleExists(int port) => NamedRuleExists(InternetRuleName(port));

    static bool NamedRuleExists(string name)
    {
        try
        {
            var psi = new ProcessStartInfo("netsh", $"advfirewall firewall show rule name=\"{name}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            };
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }
}

public static class PublicIp
{
    public static async Task<string> FetchAsync(CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        return (await http.GetStringAsync("https://api.ipify.org", ct)).Trim();
    }
}

/// <summary>Finds SteamCMD and the server install on the usual drives and folders.</summary>
public static class PathDetector
{
    public static string? FindSteamCmd()
    {
        foreach (var d in Drives())
            foreach (var sub in new[] { "steamcmd", "SteamCMD" })
            {
                var p = Path.Combine(d, sub, "steamcmd.exe");
                if (File.Exists(p)) return p;
            }
        return null;
    }

    public static string? FindServerInstall()
    {
        var candidates = new List<string>();
        foreach (var d in Drives())
        {
            candidates.AddRange(new[] { "EnshroudedServer", "enshroudedserver", "Enshrouded Server", "Enshrouded" }.Select(n => Path.Combine(d, n)));
            candidates.AddRange(new[] { "steamcmd", "SteamCMD", "SteamLibrary" }.Select(n => Path.Combine(d, n, "steamapps", "common", "EnshroudedServer")));
        }
        candidates.Add(@"C:\Program Files (x86)\Steam\steamapps\common\EnshroudedServer");
        foreach (var c in candidates)
            if (File.Exists(Path.Combine(c, GameData.ServerExeName)))
                return RealPath(c);
        return null;
    }

    static IEnumerable<string> Drives() =>
        "CDEFG".Select(c => $"{c}:\\").Where(Directory.Exists);

    /// <summary>The folder with its real casing on disk.</summary>
    static string RealPath(string path)
    {
        var di = new DirectoryInfo(path);
        if (di.Parent is null) return di.FullName.ToUpperInvariant();
        var parent = RealPath(di.Parent.FullName);
        var match = new DirectoryInfo(parent).EnumerateDirectories()
            .FirstOrDefault(x => string.Equals(x.Name, di.Name, StringComparison.OrdinalIgnoreCase));
        return Path.Combine(parent, match?.Name ?? di.Name);
    }
}
