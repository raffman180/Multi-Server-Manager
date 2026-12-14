namespace Esm.Core;

/// <summary>
/// What the window needs from "the server": the local <see cref="ServerController"/>, or, on another PC in the
/// home network, a proxy that forwards everything to the manager that runs the server.
/// </summary>
public interface IServerControl : IDisposable
{
    ServerState State { get; }
    DateTime? StartedAt { get; }
    bool IsRunning { get; }
    bool IsBusy { get; }
    DateTime? LastBackup { get; }

    /// <summary>Set while the app shuts down: no crash restarts any more.</summary>
    bool Closing { get; set; }

    event Action<ServerState>? StateChanged;
    event Action<LogEntry>? Log;
    event Action<string>? ServerOutput;
    event Action? PlayersChanged;
    event Action<string>? BackupCreated;

    Task<bool> StartAsync(bool unattended, IStartPrompts? prompts = null);
    Task StopAsync();
    Task RestartAsync();
    Task<string?> BackupNowAsync(string reason);
    Task<bool> RestoreAsync(string zipPath);
    Task<List<OnlinePlayer>> QueryPlayersAsync();
}

/// <summary>A player on the server; an empty name is a slot the server reports without a name.</summary>
public sealed record OnlinePlayer(string Name, DateTime Since);
