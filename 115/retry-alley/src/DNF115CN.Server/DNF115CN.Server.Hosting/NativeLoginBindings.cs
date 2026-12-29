using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using DNF115CN.Game.Accounts;
using DNF115CN.Persistence.Model;
using DNF115CN.Server.Diagnostics;

namespace DNF115CN.Server.Hosting;

// Local-only bridge: identity is derived from the kernel TCP owner, never from IP or a request PID alone.
public sealed class NativeLoginBindings
{
    private sealed record Binding(uint Pid, long Started, string Token, string Account);
    private readonly Dictionary<uint, Binding> bindings = new();
    private readonly object gate = new();
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo { public nint Reserved1, Peb, Reserved2A, Reserved2B, UniquePid, ParentPid; }
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(nint process, int infoClass, out BasicInfo info, int size, out int returned);

    private static IPEndPoint V4(IPEndPoint ep) => ep.Address.IsIPv4MappedToIPv6 ? new(ep.Address.MapToIPv4(), ep.Port) : ep;

    private static bool Identity(uint pid, out long started, out uint parent)
    {
        started = 0; parent = 0;
        if (!OperatingSystem.IsWindows() || pid == 0 || pid > int.MaxValue) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            if (process.HasExited || NtQueryInformationProcess(process.Handle, 0, out var info, Marshal.SizeOf<BasicInfo>(), out var size) != 0 || size < Marshal.SizeOf<BasicInfo>()) return false;
            if ((ulong)info.UniquePid != pid || (ulong)info.ParentPid > uint.MaxValue) return false;
            started = process.StartTime.ToUniversalTime().Ticks;
            parent = (uint)info.ParentPid;
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or OverflowException) { return false; }
    }

    public bool TryBind(AccountService accounts, string account, string token, uint child, IPEndPoint httpClient, IPEndPoint httpServer)
    {
        void Diag(string msg) => Console.Error.WriteLine($"[TryBind] {msg}");
        Diag($"enter account={account} token={token?[..8]} child={child} httpClient={httpClient} httpServer={httpServer}");
        var session = accounts.FindNativeSession(token, account);
        if (session == null) { Diag("FAIL step1: FindNativeSession null"); return false; }
        var owner = LocalTcpOwner.Find(V4(httpClient), V4(httpServer));
        if (!owner.HasValue) { Diag($"FAIL step2: owner not found for {V4(httpClient)} <- {V4(httpServer)}"); return false; }
        if (owner.Value == child) { Diag($"FAIL step3: owner==child=={child}"); return false; }
        if (!Identity(owner.Value, out var parentStart, out _)) { Diag($"FAIL step4: Identity(owner={owner.Value}) failed"); return false; }
        if (!Identity(child, out var childStart, out var parent)) { Diag($"FAIL step5: Identity(child={child}) failed"); return false; }
        if (parent != owner.Value) { Diag($"FAIL step6: child parent={parent} != owner={owner.Value}"); return false; }
        if (childStart < parentStart) { Diag($"FAIL step7: childStart={childStart} < parentStart={parentStart}"); return false; }
        // Requery both identities after the parent relationship check to reject observed PID reuse.
        if (!Identity(owner.Value, out var parentAgain, out _) || parentAgain != parentStart)
        { Diag($"FAIL step8: owner identity changed"); return false; }
        if (!Identity(child, out var childAgain, out var parentAgainPid) || childAgain != childStart || parentAgainPid != owner.Value)
        { Diag($"FAIL step9: child identity changed childAgain={childAgain} parentAgainPid={parentAgainPid}"); return false; }
        lock (gate)
        {
            foreach (var dead in bindings.Values.Where(b => !Identity(b.Pid, out var birth, out _) || birth != b.Started).Select(b => b.Pid).ToArray()) bindings.Remove(dead);
            if (bindings.TryGetValue(child, out var old)) return old.Started == childStart && old.Token == session.Token && old.Account == session.AccountName;
            if (bindings.Count >= 1024 || accounts.FindNativeSession(session.Token, session.AccountName) == null) return false;
            bindings.Add(child, new(child, childStart, session.Token, session.AccountName));
            accounts.AttachProcess(session.Token, child);
            return true;
        }
    }

    public LoginSessionRecord? Resolve(AccountService accounts, IPEndPoint client, IPEndPoint server)
    {
        var owner = LocalTcpOwner.Find(V4(client), V4(server));
        if (!owner.HasValue) return null;
        lock (gate)
        {
            if (!bindings.TryGetValue(owner.Value, out var binding)) return null;
            if (!Identity(owner.Value, out var started, out _) || started != binding.Started)
            { bindings.Remove(owner.Value); return null; }
            return accounts.FindNativeSession(binding.Token, binding.Account);
        }
    }
}
