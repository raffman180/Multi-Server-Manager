using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Esm.Core;

public sealed class ProfileServer : IDisposable
{
    static readonly Lock PortLock = new();
    static readonly Dictionary<ProfileServer, IReadOnlyList<(int Port, ProtocolType Protocol)>> ActivePorts = [];

    readonly ConcurrentQueue<string> _messages = new();
    readonly ProcessSampler _sampler = new();
    Process? _process;
    string? _logPath;
    long _logPosition;
    string _logHead = "";
    int _echoPort;
    bool _piped;
    int _saveCount;
    long _lastSaveTicks;

    public enum StopOutcome { NotRunning, Stopped, StillRunning, NoShutdownChannel }

    public bool Running => _process is { HasExited: false };
    public bool HasSession => _process is not null;
    public DateTime? StartedAt { get; private set; }
    /// <summary>True when the manager took over a server that was already running.</summary>
    public bool Adopted { get; private set; }
    public int? Pid => _process is { HasExited: false } p ? p.Id : null;
    /// <summary>Last time the server reported a completed world save (Dragonwilds, Minecraft).</summary>
    public DateTime? LastSaveAt => Interlocked.Read(ref _lastSaveTicks) is var t and > 0 ? new DateTime(t) : null;
    public int SaveCount => Volatile.Read(ref _saveCount);

    /// <summary>Log lines that confirm a finished world save.</summary>
    public static bool IsSaveCompleted(string line) =>
        line.Contains("Save completed SUCCESSFULLY", StringComparison.Ordinal) ||   // Dragonwilds
        line.Contains("Saved the game", StringComparison.Ordinal);                  // Minecraft (save-all)

    public void Start(GameProfile profile)
    {
        if (Running) throw new InvalidOperationException("The server is already running.");
        Poll();
        if (!Directory.Exists(profile.Folder)) throw new DirectoryNotFoundException(profile.Folder);
        EnsureOffline(profile);
        var validation = Ports(profile);
        if (validation.Distinct().Count() != validation.Count())
            throw new InvalidOperationException("The server ports must be different.");
        lock (PortLock)
        {
            var occupied = ActivePorts.Values.SelectMany(ports => ports).ToHashSet();
            foreach (var port in validation)
                if (occupied.Contains(port)) throw new InvalidOperationException($"Port {port.Port}/{port.Protocol} is reserved by another profile.");
            ActivePorts[this] = validation;
        }
        try { StartProcess(profile, validation); }
        catch
        {
            ReleasePorts();
            throw;
        }
    }

    void ReleasePorts()
    {
        lock (PortLock) ActivePorts.Remove(this);
    }

    void StartProcess(GameProfile profile, IReadOnlyList<(int Port, ProtocolType Protocol)> validation)
    {
        var network = IPGlobalProperties.GetIPGlobalProperties();
        var tcp = network.GetActiveTcpListeners().Select(e => e.Port).ToHashSet();
        var udp = network.GetActiveUdpListeners().Select(e => e.Port).ToHashSet();
        foreach (var (port, protocol) in validation)
            if ((protocol == ProtocolType.Tcp ? tcp : udp).Contains(port))
                throw new InvalidOperationException($"Port {port}/{protocol} is already in use.");

        _logPath = profile.Definition.LogPath is { } log ? GameProfiles.LocalPath(profile.Folder, log) : null;
        ResetLogPosition();
        _echoPort = 0;
        Adopted = false;
        Interlocked.Exchange(ref _lastSaveTicks, 0);
        Interlocked.Exchange(ref _saveCount, 0);
        _piped = profile.Game == ProfileGame.MinecraftJava || profile.Game == ProfileGame.Custom && !string.IsNullOrWhiteSpace(profile.StopCommand);
        var arguments = LaunchArguments(profile);
        if (profile.Game == ProfileGame.MinecraftJava)
        {
            var eula = GameConfig.ReadDocument(Path.Combine(profile.Folder, "eula.txt"));
            if (!string.Equals(GameConfig.Read(eula, null, "eula"), "true", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Minecraft requires an accepted eula.txt.");
            var launchFile = GameProfiles.LocalPath(profile.Folder, profile.Jar);
            if (!File.Exists(launchFile)) throw new FileNotFoundException("Minecraft startup file is missing.", launchFile);
            _process = StartPiped(profile.Java, profile.Folder, arguments);
        }
        else
        {
            var path = GameProfiles.ExecutableFor(profile);
            if (path is null || !File.Exists(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("Select or install the Windows server executable.", path);
            if (_piped)
                _process = StartPiped(path, profile.Folder, arguments);
            else
                _process = Native.StartInHiddenConsole(path, profile.Folder, arguments);
        }
        if (profile.Game == ProfileGame.Soulmask)
            _echoPort = Number(profile, "EchoPort");
        StartedAt = DateTime.Now;
    }

    Process StartPiped(string executable, string directory, string arguments)
    {
        var info = new ProcessStartInfo(executable, arguments)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        var p = new Process { StartInfo = info };
        p.OutputDataReceived += (_, e) => { if (e.Data is { } line) Enqueue(line); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is { } line) Enqueue(line); };
        try
        {
            if (!p.Start()) throw new InvalidOperationException("The server process did not start.");
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return p;
        }
        catch
        {
            p.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Asks the server to shut down the way the game expects and waits for the real process to exit.
    /// Never reports "stopped" while the process is still alive.
    /// </summary>
    public async Task<StopOutcome> StopAsync(GameProfile profile, TimeSpan timeout)
    {
        if (_process is not { HasExited: false } process)
        {
            Poll();
            return StopOutcome.NotRunning;
        }
        if (!await RequestShutdownAsync(profile, process) && !process.HasExited) return StopOutcome.NoShutdownChannel;
        return await WaitForExitAsync(timeout) ? StopOutcome.Stopped : StopOutcome.StillRunning;
    }

    /// <summary>Waits for the tracked process to exit (after a stop request). False on timeout.</summary>
    public async Task<bool> WaitForExitAsync(TimeSpan timeout)
    {
        if (_process is not { } process) return true;
        try { await process.WaitForExitAsync().WaitAsync(timeout); }
        catch (TimeoutException) { return false; }
        Poll();
        return true;
    }

    async Task<bool> RequestShutdownAsync(GameProfile profile, Process process)
    {
        try
        {
            if (_echoPort != 0)
            {
                // Soulmask: save the world, then quit after five seconds (the same order the game's own tools use).
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, _echoPort, timeout.Token);
                var stream = client.GetStream();
                await stream.WriteAsync("saveworld 1\r\n"u8.ToArray(), timeout.Token);
                await Task.Delay(TimeSpan.FromSeconds(5), timeout.Token);
                await stream.WriteAsync("quit 5\r\n"u8.ToArray(), timeout.Token);
                return true;
            }
            if (_piped)
            {
                await process.StandardInput.WriteLineAsync(profile.Game == ProfileGame.MinecraftJava ? "stop" : profile.StopCommand);
                await process.StandardInput.FlushAsync();
                return true;
            }
            // Unreal servers (Dragonwilds, Conan) shut down cleanly on Ctrl+C in their own console.
            return await Task.Run(() => Native.SendCtrlC(process.Id));
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or InvalidOperationException)
        {
            if (process.HasExited) return true;
            return !_piped && await Task.Run(() => Native.SendCtrlC(process.Id));
        }
    }

    /// <summary>Ends the server process immediately. Changes since the last save are lost.</summary>
    public async Task<bool> KillAsync(TimeSpan timeout)
    {
        if (_process is not { HasExited: false } process) { Poll(); return true; }
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { }
        return await WaitForExitAsync(timeout);
    }

    /// <summary>Waits until the server reports its next completed save (Dragonwilds autosave, Minecraft save-all).</summary>
    public async Task<bool> WaitForSaveAsync(TimeSpan max, CancellationToken token = default)
    {
        var before = SaveCount;
        var end = DateTime.Now + max;
        while (DateTime.Now < end && Running)
        {
            ReadLog();
            if (SaveCount > before) return true;
            await Task.Delay(500, token);
        }
        return SaveCount > before;
    }

    /// <summary>Makes the server write its world to disk now, where the game offers a way. False when it has none.</summary>
    public async Task<bool> SaveWorldAsync(GameProfile profile)
    {
        if (!Running) return false;
        if (profile.Game == ProfileGame.MinecraftJava && _piped)
        {
            SendCommand("save-all flush");
            return await WaitForSaveAsync(TimeSpan.FromSeconds(60));
        }
        if (_echoPort == 0) return false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _echoPort, timeout.Token);
        await client.GetStream().WriteAsync("saveworld 1\r\n"u8.ToArray(), timeout.Token);
        await Task.Delay(TimeSpan.FromSeconds(5));
        return true;
    }

    /// <summary>Takes over a server process of this profile that is already running (e.g. after the manager restarted).</summary>
    public void Adopt(GameProfile profile, Process process)
    {
        if (Running) throw new InvalidOperationException("The server is already running.");
        Poll();
        _ = process.Handle;   // keep a handle so the exit code stays readable
        var ports = Ports(profile);
        lock (PortLock) ActivePorts[this] = ports;
        _process = process;
        _piped = false;
        Adopted = true;
        _logPath = profile.Definition.LogPath is { } log ? GameProfiles.LocalPath(profile.Folder, log) : null;
        ResetLogPosition();
        _echoPort = profile.Game == ProfileGame.Soulmask ? Number(profile, "EchoPort") : 0;
        Interlocked.Exchange(ref _lastSaveTicks, 0);
        Interlocked.Exchange(ref _saveCount, 0);
        try { StartedAt = process.StartTime; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { StartedAt = DateTime.Now; }
    }

    public void SendCommand(string command)
    {
        if (command.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new ArgumentException("Enter one console command at a time.");
        if (_process is not { HasExited: false } process || !_piped)
            throw new InvalidOperationException("The server console is unavailable.");
        process.StandardInput.WriteLine(command);
        process.StandardInput.Flush();
    }

    public ResourceSample? Sample() => _sampler.Sample(Running ? _process!.Id : null);

    /// <summary>
    /// The server's console belongs in the manager. A server the manager started keeps its console hidden; should a game
    /// show it anyway, it is hidden again. Returns true when a window was hidden.
    /// </summary>
    public bool KeepConsoleHidden()
    {
        if (_piped || Adopted || _process is not { HasExited: false } process) return false;
        try { return Native.HideConsoleWindows(process.Id) > 0; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>True when an adopted server shows its own console window (it was started outside the manager).</summary>
    public bool HasOwnWindow => Adopted && _process is { HasExited: false } p && Native.VisibleConsoleWindows(p.Id).Count > 0;

    public int? Poll()
    {
        ReadLog();
        if (_process is not { HasExited: true } process) return null;
        int code;
        try { code = process.ExitCode; }
        catch (InvalidOperationException) { code = -1; }
        if (_piped) process.WaitForExit();
        process.Dispose();
        _process = null;
        ReleasePorts();
        _logPath = null;
        StartedAt = null;
        Adopted = false;
        return code;
    }

    public IEnumerable<string> Drain()
    {
        while (_messages.TryDequeue(out var line)) yield return line;
    }

    void Enqueue(string line)
    {
        if (IsSaveCompleted(line))
        {
            Interlocked.Exchange(ref _lastSaveTicks, DateTime.Now.Ticks);
            Interlocked.Increment(ref _saveCount);
        }
        _messages.Enqueue(line);
        if (_messages.Count > 2500) _messages.TryDequeue(out _);
    }

    void ResetLogPosition()
    {
        if (_logPath is null) return;
        var info = new FileInfo(_logPath);
        _logPosition = info.Exists ? info.Length : 0;
        _logHead = "";
        try
        {
            if (info.Exists)
            {
                using var stream = File.Open(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                _logHead = Head(stream);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static string Head(Stream stream)
    {
        stream.Position = 0;
        var buffer = new byte[256];
        var read = stream.Read(buffer);
        var text = Encoding.UTF8.GetString(buffer, 0, read);
        var end = text.IndexOf('\n');
        return end < 0 ? "" : text[..end];   // only a complete first line counts
    }

    void ReadLog()
    {
        if (_logPath is null || !File.Exists(_logPath)) return;
        try
        {
            using var stream = File.Open(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // Unreal renames the old log and starts a new one. Windows may give the new file the old creation time,
            // so the first line ("Log file open, <time>") tells the files apart.
            var head = Head(stream);
            if (head != _logHead || _logPosition > stream.Length) _logPosition = 0;
            _logHead = head;
            stream.Position = _logPosition;
            var bytes = new byte[(int)Math.Min(64 * 1024, stream.Length - _logPosition)];
            var read = stream.Read(bytes);
            if (read == 0) return;
            var last = Array.LastIndexOf(bytes, (byte)'\n', read - 1, read);
            if (last < 0 && read < bytes.Length) return;
            if (last < 0 && read < 64 * 1024) return;
            var consumed = last < 0 ? read : last + 1;
            foreach (var line in Encoding.UTF8.GetString(bytes, 0, consumed).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                Enqueue(line.TrimEnd('\r'));
            _logPosition += consumed;
        }
        catch (IOException) { /* Unreal may be rotating the file. */ }
        catch (UnauthorizedAccessException) { /* Retry on the next tick. */ }
    }

    /// <summary>Server processes of this profile that run without this manager (same executable path).</summary>
    public static List<Process> FindRunning(GameProfile profile)
    {
        var found = new List<Process>();
        if (!Directory.Exists(profile.Folder) || profile.Game == ProfileGame.MinecraftJava) return found;
        var files = profile.Definition.Executables.Select(name => GameProfiles.LocalPath(profile.Folder, name)).ToList();
        if (GameProfiles.ExecutableFor(profile) is { } selected) files.Add(selected);
        foreach (var path in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
            {
                string? executable = null;
                try { if (!process.HasExited) executable = process.MainModule?.FileName; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                if (string.Equals(executable, path, StringComparison.OrdinalIgnoreCase)) found.Add(process);
                else process.Dispose();
            }
        }
        return found;
    }

    /// <summary>Every process whose executable lives inside the profile folder (servers, launchers, crash reporters).</summary>
    public static List<(int Pid, string Name)> ProcessesInFolder(string folder)
    {
        var result = new List<(int, string)>();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return result;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } file && file.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        result.Add((process.Id, process.ProcessName));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        }
        return result;
    }

    public static void EnsureOffline(GameProfile profile)
    {
        var running = FindRunning(profile);
        try
        {
            if (running.Count > 0)
                throw new InvalidOperationException($"This server is already running (PID {running[0].Id}).");
        }
        finally { foreach (var process in running) process.Dispose(); }
        if (profile.Game != ProfileGame.MinecraftJava || GameProfiles.WorldFolder(profile) is not { } world) return;
        var session = Path.Combine(world, "session.lock");
        if (!File.Exists(session)) return;
        try
        {
            using var file = new FileStream(session, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            file.Lock(0, 1);
            file.Unlock(0, 1);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException("The Minecraft world is in use. Stop the server in its original manager or console.", ex);
        }
    }

    public static IReadOnlyList<(int Port, ProtocolType Protocol)> Ports(GameProfile p) => p.Game switch
    {
        ProfileGame.MinecraftJava => [(Number(p, "server-port"), ProtocolType.Tcp)],
        ProfileGame.Dragonwilds => [(Number(p, "Port"), ProtocolType.Udp)],
        ProfileGame.ConanExiles => [(Number(p, "Port"), ProtocolType.Udp), (Number(p, "Port") + 1, ProtocolType.Udp),
            (Number(p, "GameServerQueryPort"), ProtocolType.Udp)],
        ProfileGame.Soulmask => [(Number(p, "Port"), ProtocolType.Udp), (Number(p, "QueryPort"), ProtocolType.Udp),
            (Number(p, "EchoPort"), ProtocolType.Tcp)],
        _ => [],
    };

    static int Number(GameProfile profile, string key)
    {
        var field = profile.Definition.Fields.Single(f => f.Key == key);
        var value = GameProfiles.Read(profile, key);
        if (!GameProfiles.Valid(field, value)) throw new ArgumentException($"{key}: {field.Min}–{field.Max}");
        return int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string LaunchArguments(GameProfile p)
    {
        string Read(string key) => GameProfiles.Read(p, key);
        string Port(string name, string key) => $"-{name}={Number(p, key)}";
        var args = new List<string>();
        var raw = new List<string>();   // already in the game's own command-line syntax
        switch (p.Game)
        {
            case ProfileGame.MinecraftJava:
                if (p.UseJavaArgsFile)
                {
                    if (File.Exists(Path.Combine(p.Folder, "user_jvm_args.txt"))) args.Add("@user_jvm_args.txt");
                    args.Add("@" + p.Jar);
                }
                else
                {
                    if (p.MemoryMb is < 512 or > 262144) throw new ArgumentException("RAM: 512–262144 MiB.");
                    args.Add($"-Xmx{p.MemoryMb}M");
                    args.AddRange(["-jar", p.Jar]);
                }
                args.Add("nogui");
                break;
            case ProfileGame.Dragonwilds:
                var ini = GameConfig.ReadDocument(GameProfiles.LocalPath(p.Folder, p.Definition.Files[0]));
                foreach (var key in new[] { "OwnerId", "ServerName", "DefaultWorldName" })
                    if (string.IsNullOrWhiteSpace(GameConfig.Read(ini, "/Script/Dominion.DedicatedServerSettings", key)))
                        throw new InvalidOperationException($"DedicatedServer.ini: {key} is required.");
                // No -NewConsole: that opens the game's own window, which ignores Ctrl+C and dies without shutting down
                // when it is closed. In the manager's hidden console Ctrl+C runs the full shutdown.
                args.AddRange(["-log", Port("Port", "Port")]);
                break;
            case ProfileGame.ConanExiles:
                args.AddRange(["-log", Port("Port", "Port"), Port("QueryPort", "GameServerQueryPort"), Port("MaxPlayers", "MaxPlayers")]);
                break;
            case ProfileGame.Soulmask:
                args.AddRange([Read("Map"), "-server", "-log", "-forcepassthrough", "-UTF8Output", "-initbackup",
                    "-" + Read("Mode"), Port("PORT", "Port"), Port("QueryPort", "QueryPort"), Port("EchoPort", "EchoPort"), Port("MaxPlayers", "MaxPlayers")]);
                // Unreal reads -Key=value only up to a space or comma; quoted values keep both.
                foreach (var key in new[] { "SteamServerName", "PSW", "adminpsw" })
                    if (Read(key) is { Length: > 0 } value) raw.Add(UnrealArg(key, value));
                // Only what someone set: the game keeps its own defaults otherwise.
                foreach (var key in new[] { "saving", "backup", "GongHuiMaxMember" })
                    if (p.Startup.ContainsKey(key)) args.Add($"-{key}={Number(p, key)}");
                // The server downloads these Workshop mods itself. The list must be quoted: -mod="1,2,3".
                if (SoulmaskMods.Read(p) is { Count: > 0 } mods) raw.Add($"-mod=\"{string.Join(",", mods)}\"");
                break;
        }
        var extra = p.Arguments.Trim();
        // -NewConsole opens the game's own window outside the manager; that window ignores Ctrl+C, so the server could not save on stop.
        if (p.Game == ProfileGame.Dragonwilds)
            extra = System.Text.RegularExpressions.Regex.Replace(extra, @"(?<!\S)-NewConsole(?!\S)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        return string.Join(" ", args.Select(GameProfiles.QuoteArg).Concat(raw).Append(extra).Where(a => a.Length != 0));
    }

    /// <summary>-Key=value, or -Key="value" when the value has spaces or commas. Values with quotes are refused.</summary>
    public static string UnrealArg(string key, string value)
    {
        if (value.IndexOfAny(['"', '\r', '\n', '\0']) >= 0) throw new ArgumentException($"{key}: \" is not allowed.");
        return value.Any(c => char.IsWhiteSpace(c) || c is ',' or ')' or '=') ? $"-{key}=\"{value}\"" : $"-{key}={value}";
    }

    public void Dispose()
    {
        ReleasePorts();
        _sampler.Dispose();
        _process?.Dispose();
    }
}

