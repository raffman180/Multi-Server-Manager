namespace Esm.App.Services;

/// <summary>
/// Command line: --autostart (started by Windows), --minimized.
/// For checks: --config-dir &lt;dir&gt;, --run-key &lt;key&gt;, --shots &lt;dir&gt; (render every page to PNG and exit), --shots-live (also start and stop the server),
/// --shots-profile-live (start and stop the Dragonwilds test profile: wait for save, takeover, stuck stop),
/// --shots-host (remote access check on the server side: wait for a remote PC, capture, exit when it leaves).
/// </summary>
public sealed record AppOptions(bool LaunchedByWindows, string ConfigDir, string RunKey, bool Minimized, string? ShotsDir = null, bool ShotsLive = false, bool ShotsHost = false, bool ShotsProfileLive = false, bool ShotsModsLive = false)
{
    public static AppOptions Parse(string[] args)
    {
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        string? Value(string name)
        {
            var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        var auto = args.Any(a => string.Equals(a, Esm.Core.WindowsAutostart.Argument, StringComparison.OrdinalIgnoreCase));
        return new AppOptions(
            LaunchedByWindows: auto,
            ConfigDir: Value("--config-dir") is { } d ? Path.GetFullPath(d) : exeDir,
            RunKey: Value("--run-key") ?? Esm.Core.WindowsAutostart.DefaultRunKey,
            Minimized: auto || args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)),
            ShotsDir: Value("--shots") is { } sd ? Path.GetFullPath(sd) : null,
            ShotsLive: args.Any(a => string.Equals(a, "--shots-live", StringComparison.OrdinalIgnoreCase)),
            ShotsHost: args.Any(a => string.Equals(a, "--shots-host", StringComparison.OrdinalIgnoreCase)),
            ShotsProfileLive: args.Any(a => string.Equals(a, "--shots-profile-live", StringComparison.OrdinalIgnoreCase)),
            ShotsModsLive: args.Any(a => string.Equals(a, "--shots-mods-live", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Instance name: one manager per config folder.</summary>
    public string InstanceId => "EnshroudedServerManagerRM_" +
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ConfigDir.ToLowerInvariant())))[..16];
}
