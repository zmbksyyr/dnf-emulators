using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace FreshRoot;

// Launcher session receipt (S100 mechanism). NOT consulted by login: the real
// S4 client sends its Mid in the LOGIN packet itself, so admission is by packet
// Mid and no receipt files exist in the user's flow. Kept as a standalone
// utility for a future launcher flow that writes receipts; Resolve() is
// Windows + loopback only and returns null everywhere else.
public sealed record ReceiptIdentity(string AccountId, string LogSession, int Pid);

public sealed record ReceiptFile(int Schema, int Pid, string AccountId, string LogSession, long StartedUtcTicks, string ClientPath);

public static class Receipts
{
    public static ReceiptIdentity? Resolve(string root, TcpClient client)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (client.Client.LocalEndPoint is not IPEndPoint local
            || client.Client.RemoteEndPoint is not IPEndPoint remote) return null;
        if (local.AddressFamily != AddressFamily.InterNetwork
            || remote.AddressFamily != AddressFamily.InterNetwork) return null;
        if (!IPAddress.IsLoopback(remote.Address)) return null;
        var pid = OwnerPid(remote.Address, remote.Port, local.Address, local.Port);
        return pid > 0 ? ReadForPid(root, pid) : null;
    }

    public static ReceiptIdentity? ReadForPid(string root, int pid)
    {
        if (pid <= 0) return null;
        var path = Path.Combine(root, "state", $"client-session-{pid}.json");
        try
        {
            var rec = JsonSerializer.Deserialize<ReceiptFile>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (rec is null || rec.Schema != 1 || rec.Pid != pid) return null;
            if (string.IsNullOrWhiteSpace(rec.AccountId) || string.IsNullOrWhiteSpace(rec.LogSession)) return null;
            if (string.IsNullOrWhiteSpace(rec.ClientPath)) return null;
            using var process = Process.GetProcessById(pid);
            if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != rec.StartedUtcTicks) return null;
            var image = ProcessImagePath(pid);
            if (image.Length == 0
                || !string.Equals(Path.GetFullPath(image), Path.GetFullPath(rec.ClientPath), StringComparison.OrdinalIgnoreCase))
                return null;
            return new ReceiptIdentity(rec.AccountId, rec.LogSession, pid);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static string ProcessImagePath(int pid)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        uint size = 32768;
        var sb = new StringBuilder((int)size);
        if (!QueryFullProcessImageName(handle, 0, sb, ref size))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return sb.ToString();
    }

    // iphlpapi owner table. A loopback connection's row is owned by the process
    // that opened it (the client): Local = client endpoint, Remote = server.
    private static int OwnerPid(IPAddress clientAddress, int clientPort, IPAddress serverAddress, int serverPort)
    {
        var size = 0;
        if (GetExtendedTcpTable(IntPtr.Zero, ref size, true, AfInet, TcpTableOwnerPidAll, 0) != ErrorInsufficientBuffer
            || size < 4 || size > MaxTcpTableBytes) return 0;
        var table = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(table, ref size, true, AfInet, TcpTableOwnerPidAll, 0) != 0 || size < 4) return 0;
            var count = Marshal.ReadInt32(table);
            var rowSize = Marshal.SizeOf<TcpRowOwnerPid>();
            if (count < 0 || count > (size - 4) / rowSize) return 0;
            var clientValue = AddressValue(clientAddress);
            var serverValue = AddressValue(serverAddress);
            for (var i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<TcpRowOwnerPid>(IntPtr.Add(table, 4 + i * rowSize));
                if (row.State == TcpStateEstablished
                    && row.LocalAddress == clientValue && row.RemoteAddress == serverValue
                    && HostPort(row.LocalPort) == clientPort && HostPort(row.RemotePort) == serverPort)
                    return checked((int)row.OwningPid);
            }
            return 0;
        }
        finally
        {
            Marshal.FreeHGlobal(table);
        }
    }

    private static int HostPort(uint networkPort) =>
        System.Buffers.Binary.BinaryPrimitives.ReverseEndianness((ushort)networkPort);

    private static uint AddressValue(IPAddress address) =>
        BitConverter.ToUInt32(address.GetAddressBytes());

    // Fields are populated by Marshal.PtrToStructure, not by assignment.
#pragma warning disable CS0649
    private struct TcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddress;
        public uint LocalPort;
        public uint RemoteAddress;
        public uint RemotePort;
        public uint OwningPid;
    }
#pragma warning restore CS0649

    private const int AfInet = 2;
    private const int TcpTableOwnerPidAll = 5;
    private const uint ErrorInsufficientBuffer = 122;
    private const int TcpStateEstablished = 5;
    private const int MaxTcpTableBytes = 4194304;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int addressFamily, int tableClass, uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);
}
