using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace DNF115CN.Server.Diagnostics;

public static class LocalTcpOwner
{
	[DllImport("iphlpapi.dll", ExactSpelling = true)]
	private static extern uint GetExtendedTcpTable(nint table, ref uint bytes, int sorted, uint family, uint tableClass, uint reserved);

	public static uint? Find(IPEndPoint client, IPEndPoint server)
	{
		if (!OperatingSystem.IsWindows() || !Supported(client, server))
		{
			return null;
		}
		byte[]? table = CaptureTable();
		return table == null ? null : Match(table, client, server);
	}

	/// <summary>抓取一次系统 IPv4 TCP 连接表快照；调用方可用同一份快照匹配多条连接。</summary>
	public static byte[]? CaptureTable()
	{
		if (!OperatingSystem.IsWindows())
		{
			return null;
		}
		uint bytes = 0u;
		if (GetExtendedTcpTable(0, ref bytes, 0, 2u, 5u, 0u) != 122)
		{
			return null;
		}
		for (int i = 0; i < 3; i++)
		{
			if (bytes < 4)
			{
				break;
			}
			if (bytes > 16777216)
			{
				break;
			}
			int num = checked((int)bytes);
			nint num2 = Marshal.AllocHGlobal(num);
			try
			{
				switch (GetExtendedTcpTable(num2, ref bytes, 0, 2u, 5u, 0u))
				{
				case 122u:
					break;
				case 0u:
					if (bytes <= num)
					{
						byte[] array = new byte[bytes];
						Marshal.Copy(num2, array, 0, array.Length);
						return array;
					}
					goto default;
				default:
					return null;
				}
			}
			finally
			{
				Marshal.FreeHGlobal(num2);
			}
		}
		return null;
	}

	private static bool Supported(IPEndPoint client, IPEndPoint server)
	{
		if (client.AddressFamily == AddressFamily.InterNetwork && server.AddressFamily == AddressFamily.InterNetwork && IPAddress.IsLoopback(client.Address))
		{
			return IPAddress.IsLoopback(server.Address);
		}
		return false;
	}

	public static uint? Match(ReadOnlySpan<byte> bytes, IPEndPoint client, IPEndPoint server)
	{
		if (!Supported(client, server) || bytes.Length < 4)
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
		if (num > (bytes.Length - 4) / 24)
		{
			return null;
		}
		byte[] addressBytes = client.Address.GetAddressBytes();
		byte[] addressBytes2 = server.Address.GetAddressBytes();
		uint? result = null;
		for (int i = 0; i < num; i++)
		{
			ReadOnlySpan<byte> source = bytes.Slice(4 + i * 24, 24);
			if (BinaryPrimitives.ReadUInt32LittleEndian(source) == 5 && source.Slice(4, 4).SequenceEqual(addressBytes) && source.Slice(12, 4).SequenceEqual(addressBytes2) && BinaryPrimitives.ReadUInt16BigEndian(source.Slice(8)) == client.Port && BinaryPrimitives.ReadUInt16BigEndian(source.Slice(16)) == server.Port)
			{
				uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(20));
				if (num2 == 0 || result.HasValue)
				{
					return null;
				}
				result = num2;
			}
		}
		return result;
	}
}
