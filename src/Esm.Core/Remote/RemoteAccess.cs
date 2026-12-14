namespace Esm.Core.Remote;

/// <summary>What a remote PC may do.</summary>
public enum RemoteRole
{
    /// <summary>Everything the server PC can do (settings, groups, backups, JSON, start/stop).</summary>
    Full,

    /// <summary>Watch (status, log, players, CPU/RAM) and start, stop, restart. No settings, no passwords.</summary>
    Operator,
}

/// <summary>One access key: the main key of the server PC, or one per person.</summary>
public sealed record RemoteAccess(string Id, string Name, string Key, RemoteRole Role)
{
    /// <summary>Id of the main key (always full access).</summary>
    public const string OwnerId = "owner";

    static readonly HashSet<string> OperatorRequests =
        ["ping", "start", "stop", "restart", "players", "p.list", "p.log", "p.start", "p.stop", "p.restart", "p.skip"];

    /// <summary>Whether a request may be answered for this access.</summary>
    public bool May(string op) => Role == RemoteRole.Full || OperatorRequests.Contains(op);

    public static string RoleId(RemoteRole r) => r == RemoteRole.Operator ? "operator" : "full";

    public static RemoteRole ParseRole(string? s) => s == "operator" ? RemoteRole.Operator : RemoteRole.Full;

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];
}
