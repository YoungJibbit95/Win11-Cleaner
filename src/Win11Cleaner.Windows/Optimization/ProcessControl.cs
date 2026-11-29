using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Win11Cleaner.Windows.Optimization;

internal readonly record struct ProcessSettings(uint Priority, uint ControlMask, uint StateMask);

internal sealed class ProcessControl : IDisposable
{
    private readonly SafeProcessHandle _handle;
    internal int Pid { get; }
    internal DateTime StartTimeUtc { get; }
    internal string ExecutablePath { get; }
    internal string UserSid { get; }
    internal int SessionId { get; }
    internal bool IsElevated { get; }
    internal bool IsProtected { get; }
    internal bool IsAlive => NativeProcessApi.WaitForSingleObject(_handle, 0) == 258;

    private ProcessControl(SafeProcessHandle handle, int pid, DateTime startTime, string path,
        string userSid, int session, bool elevated, bool isProtected)
    {
        _handle = handle; Pid = pid; StartTimeUtc = startTime; ExecutablePath = path;
        UserSid = userSid; SessionId = session; IsElevated = elevated; IsProtected = isProtected;
    }

    internal static ProcessControl? TryOpen(int pid, bool writable, out string reason)
    {
        reason = string.Empty;
        SafeProcessHandle? handle = null;
        try
        {
            handle = NativeProcessApi.OpenProcess(NativeProcessApi.QueryLimited | NativeProcessApi.Synchronize |
                (writable ? NativeProcessApi.SetInformation : 0), false, pid);
            if (handle.IsInvalid)
            {
                reason = "Prozess beendet oder Zugriff nicht möglich.";
                return null;
            }
            if (NativeProcessApi.WaitForSingleObject(handle, 0) != 258 ||
                !NativeProcessApi.GetProcessTimes(handle, out var created, out _, out _, out _) ||
                !NativeProcessApi.ProcessIdToSessionId(pid, out var session))
            {
                reason = "Der Prozess konnte nicht eindeutig identifiziert werden.";
                return null;
            }
            var buffer = new StringBuilder(32768);
            var length = (uint)buffer.Capacity;
            if (!NativeProcessApi.QueryFullProcessImageNameW(handle, 0, buffer, ref length))
            {
                reason = "Der Programmpfad ist nicht verfügbar.";
                return null;
            }
            if (!NativeProcessApi.OpenProcessToken(handle, 8, out var token))
            {
                reason = "Das Benutzerkonto des Prozesses konnte nicht geprüft werden.";
                return null;
            }
            using (token)
            using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            {
                if (identity.User is null || !NativeProcessApi.GetTokenInformation(token, 20, out var elevated, 4, out _) ||
                    !NativeProcessApi.IsProcessCritical(handle, out var critical) ||
                    !NativeProcessApi.GetProtectionInformation(handle, 7, out var protection, 4))
                {
                    reason = $"Prozessschutz und Benutzerrechte konnten nicht geprüft werden (Windows-Fehler {Marshal.GetLastWin32Error()}).";
                    return null;
                }
                var result = new ProcessControl(handle, pid, created.Utc, buffer.ToString(), identity.User.Value,
                    session, elevated != 0, critical || protection != 0xfffffffe);
                handle = null;
                return result;
            }
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException or OverflowException)
        {
            reason = "Prozessdaten sind nicht mehr verfügbar.";
            return null;
        }
        finally { handle?.Dispose(); }
    }

    internal ProcessSettings ReadSettings()
    {
        if (!IsAlive) throw new InvalidOperationException("Der Prozess wurde beendet.");
        var priority = NativeProcessApi.GetPriorityClass(_handle);
        var state = new NativeProcessApi.PowerState { Version = 1 };
        if (priority == 0 || !NativeProcessApi.GetPowerInformation(_handle, 4, ref state, 12) || state.Version != 1 ||
            (state.ControlMask & ~NativeProcessApi.KnownPowerFlags) != 0 ||
            (state.StateMask & ~NativeProcessApi.KnownPowerFlags) != 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Priorität und EcoQoS sind nicht verfügbar.");
        return new(priority, state.ControlMask, state.StateMask);
    }

    internal void SetPower(uint control, uint state)
    {
        var value = new NativeProcessApi.PowerState { Version = 1, ControlMask = control, StateMask = state };
        if (!NativeProcessApi.SetPowerInformation(_handle, 4, ref value, 12))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "EcoQoS konnte nicht gesetzt werden.");
    }

    internal void SetPriority(uint priority)
    {
        if (!NativeProcessApi.SetPriorityClass(_handle, priority))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CPU-Priorität konnte nicht gesetzt werden.");
    }

    public void Dispose() => _handle.Dispose();
}
