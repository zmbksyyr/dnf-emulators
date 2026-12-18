using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace FreshRoot;

// Correlate only the two local ends of a verified launch. No host/IP-only login.
internal static class LocalLaunch
{
    internal sealed record ProcessInfo(int Id, int Parent, string Name, DateTimeOffset Started);

    internal static ProcessInfo Peer(Socket socket)
    {
        if (!OperatingSystem.IsWindows() || socket?.RemoteEndPoint is not IPEndPoint remote ||
            socket.LocalEndPoint is not IPEndPoint local ||
            !remote.Address.MapToIPv4().Equals(IPAddress.Loopback) ||
            !local.Address.MapToIPv4().Equals(IPAddress.Loopback) ||
            !IPAddress.IsLoopback(remote.Address) || !IPAddress.IsLoopback(local.Address)) return null;
        try
        {
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator"));
            dynamic net = locator.ConnectServer(".", @"root\StandardCimv2");
            string match = $"LocalPort={remote.Port} AND RemotePort={local.Port} AND State=5 " +
                "AND LocalAddress='127.0.0.1' AND RemoteAddress='127.0.0.1'";
            int id = 0;
            foreach (dynamic row in net.ExecQuery("SELECT OwningProcess FROM MSFT_NetTCPConnection WHERE " + match))
            {
                if (id != 0) return null;
                id = Convert.ToInt32(row.Properties_.Item("OwningProcess").Value);
            }
            if (id <= 0) return null;
            dynamic os = locator.ConnectServer(".", @"root\cimv2");
            foreach (dynamic proc in os.ExecQuery("SELECT Name,ParentProcessId,CreationDate FROM Win32_Process WHERE ProcessId=" + id))
            {
                string date = proc.Properties_.Item("CreationDate").Value;
                var start = DateTime.ParseExact(date[..21], "yyyyMMddHHmmss.ffffff", CultureInfo.InvariantCulture);
                var offset = TimeSpan.FromMinutes(int.Parse(date[21..], CultureInfo.InvariantCulture));
                return new ProcessInfo(id, Convert.ToInt32(proc.Properties_.Item("ParentProcessId").Value),
                    (string)proc.Properties_.Item("Name").Value, new DateTimeOffset(start, offset));
            }
        }
        catch (Exception) { /* A missing OS identity cannot authorize a connection. */ }
        return null;
    }
}
