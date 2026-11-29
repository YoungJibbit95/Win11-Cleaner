using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Win11Cleaner.Windows.Optimization;

internal static class NativeProcessApi
{
    internal const uint QueryLimited = 0x1000;
    internal const uint SetInformation = 0x0200;
    internal const uint Synchronize = 0x00100000;
    internal const uint NormalPriority = 0x20;
    internal const uint BelowNormalPriority = 0x4000;
    internal const uint IdlePriority = 0x40;
    internal const uint ExecutionSpeed = 1;
    internal const uint KnownPowerFlags = 1 | 4;

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime
    {
        public uint Low;
        public uint High;
        public readonly DateTime Utc => DateTime.FromFileTimeUtc(checked((long)(((ulong)High << 32) | Low)));
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PowerState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetProcessTimes(SafeProcessHandle process, out FileTime created,
        out FileTime exited, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags,
        StringBuilder path, ref uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern uint GetPriorityClass(SafeProcessHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetPriorityClass(SafeProcessHandle process, uint priority);

    [DllImport("kernel32.dll", EntryPoint = "GetProcessInformation", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetPowerInformation(SafeProcessHandle process, int informationClass,
        ref PowerState state, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetProcessInformation", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetProtectionInformation(SafeProcessHandle process, int informationClass,
        out uint protection, uint size);

    [DllImport("kernel32.dll", EntryPoint = "SetProcessInformation", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetPowerInformation(SafeProcessHandle process, int informationClass,
        ref PowerState state, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsProcessCritical(SafeProcessHandle process, [MarshalAs(UnmanagedType.Bool)] out bool critical);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ProcessIdToSessionId(int pid, out int session);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out int information, uint length, out uint returnedLength);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint window, out int pid);

    internal static int ForegroundPid()
    {
        var window = GetForegroundWindow();
        if (window == 0) return 0;
        GetWindowThreadProcessId(window, out var pid);
        return pid;
    }
}
