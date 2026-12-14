using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Esm.Core;

/// <summary>Win32 calls the manager needs: start the server in its own hidden console, send it Ctrl+C.</summary>
internal static partial class Native
{
    const uint CREATE_NEW_CONSOLE = 0x00000010;
    const uint CREATE_SUSPENDED = 0x00000004;
    const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    const uint STARTF_USESHOWWINDOW = 0x00000001;
    const ushort SW_HIDE = 0;
    const uint CTRL_C_EVENT = 0;

    [StructLayout(LayoutKind.Sequential)]
    struct STARTUPINFOW
    {
        public uint cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public ushort wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public uint dwProcessId, dwThreadId;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcess(
        string? lpApplicationName, char[] lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment,
        string? lpCurrentDirectory, ref STARTUPINFOW lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(IntPtr hThread);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleCtrlHandler(IntPtr handlerRoutine, [MarshalAs(UnmanagedType.Bool)] bool add);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassName(IntPtr hwnd, [Out] char[] className, int maxCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hwnd, int command);

    /// <summary>
    /// Visible console windows that belong to a process: a Windows console (Windows reports the client process as its owner)
    /// or the Unreal server's own console window that -NewConsole opens.
    /// </summary>
    public static List<IntPtr> VisibleConsoleWindows(int pid)
    {
        var found = new List<IntPtr>();
        var name = new char[64];
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner == (uint)pid && IsWindowVisible(hwnd))
            {
                var length = GetClassName(hwnd, name, name.Length);
                if (new string(name, 0, Math.Max(0, length)) is "ConsoleWindowClass" or "FConsoleWindow") found.Add(hwnd);
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Hides the console windows of a server the manager started itself. Returns how many it hid.</summary>
    public static int HideConsoleWindows(int pid)
    {
        var windows = VisibleConsoleWindows(pid);
        foreach (var hwnd in windows) ShowWindow(hwnd, SW_HIDE);
        return windows.Count;
    }

    [LibraryImport("shell32.dll", EntryPoint = "ShellExecuteW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr ShellExecute(IntPtr hwnd, string lpOperation, string lpFile, string? lpParameters, string? lpDirectory, int nShowCmd);

    static readonly Lock ConsoleLock = new();

    /// <summary>
    /// Starts an exe in its own new console that is hidden (needed so Ctrl+C can reach only the server).
    /// The process is created suspended so the returned Process object is attached before it can exit.
    /// </summary>
    public static Process StartInHiddenConsole(string exePath, string workingDir, string arguments = "")
    {
        var si = new STARTUPINFOW
        {
            cb = (uint)Marshal.SizeOf<STARTUPINFOW>(),
            dwFlags = STARTF_USESHOWWINDOW,
            wShowWindow = SW_HIDE,
        };
        var cmd = ($"\"{exePath}\"" + (arguments.Length > 0 ? " " + arguments : "") + "\0").ToCharArray();
        PROCESS_INFORMATION pi;
        lock (ConsoleLock)
        {
            // A child inherits "ignore Ctrl+C" from its parent. Clear it, or the clean stop cannot reach the server
            // (e.g. when this process was itself started in a new process group, or during SendCtrlC).
            SetConsoleCtrlHandler(IntPtr.Zero, false);
            if (!CreateProcess(exePath, cmd, IntPtr.Zero, IntPtr.Zero, false,
                    CREATE_NEW_CONSOLE | CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT, IntPtr.Zero, workingDir, ref si, out pi))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        try
        {
            var p = Process.GetProcessById((int)pi.dwProcessId);
            _ = p.Handle;              // .NET opens its own handle now, while we still hold ours
            ResumeThread(pi.hThread);
            return p;
        }
        finally
        {
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
        }
    }

    /// <summary>
    /// Sends Ctrl+C to a process that owns its own console: attach to that console, ignore the event
    /// ourselves, raise it for everything on that console, detach again.
    /// </summary>
    public static bool SendCtrlC(int pid)
    {
        lock (ConsoleLock)
        {
            FreeConsole();
            if (!AttachConsole((uint)pid)) return false;
            try
            {
                SetConsoleCtrlHandler(IntPtr.Zero, true);
                var ok = GenerateConsoleCtrlEvent(CTRL_C_EVENT, 0);
                Thread.Sleep(1000);   // let the event reach the server before we detach and re-enable Ctrl+C
                return ok;
            }
            finally
            {
                FreeConsole();
                SetConsoleCtrlHandler(IntPtr.Zero, false);
            }
        }
    }

    /// <summary>Runs a program elevated (UAC prompt). Returns false if cancelled.</summary>
    public static bool RunElevated(string file, string arguments)
    {
        var r = ShellExecute(IntPtr.Zero, "runas", file, arguments, null, 0);
        return r.ToInt64() > 32;
    }
}
