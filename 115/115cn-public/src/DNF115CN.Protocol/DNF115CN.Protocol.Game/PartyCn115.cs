using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace DNF115CN.Protocol.Game;

public static class PartyCn115
{
	public sealed record CreateRequest(byte Action, byte NativeReserved, byte[] Title, byte Capacity, uint Info, byte NativeByte5, ushort NativeWord6, byte NativeByte8, byte Mode, ushort ModeValue, byte[] SlotFilters, uint NativeField20, uint Selection, byte Variant, byte Extra, uint NativeTail);

	public sealed record Member(byte Seat, ushort Actor, byte[] NativeState);

	// Client N11 handler sub_145039b00 (@ 0x145039c36) writes record byte[25] directly into
	// UserInfo+0x544, which drives both HP and MP bar widths (0..100) in the town party HUD
	// (sub_142eba650) and causes 0x143fcd8fd to poll C166 whenever a party member is != 100.
	public const byte DefaultTownHpMpPercent = 100;

	public sealed record UdpEndpoint(ushort Actor, IPAddress PublicAddress, IPAddress LocalAddress, ushort Port, ulong SessionKey = 0, byte NatType = 0, uint Mtu = 1380, byte Flag = DefaultTownHpMpPercent);

	public const ushort Create = 12;

	public const ushort Roster = 9;

	public const ushort UserUdpIpPort = 11;

	public const ushort InfoList = 2407;

	public const int LocalMemberLength = 34;

	public const int EmptyRosterLength = 93;

	public const int UdpEndpointLength = 26;

	public static byte[] EncodeUserUdpEndpoints(IReadOnlyList<UdpEndpoint> endpoints)
	{
		if (endpoints == null || endpoints.Count == 0 || endpoints.Count > byte.MaxValue)
		{
			throw new ArgumentOutOfRangeException(nameof(endpoints), "Expected 1 to 255 UDP endpoints");
		}
		byte[] buffer = new byte[checked(1 + endpoints.Count * UdpEndpointLength)];
		buffer[0] = (byte)endpoints.Count;
		int offset = 1;
		foreach (UdpEndpoint endpoint in endpoints)
		{
			if (endpoint.Actor == 0 || endpoint.Actor == ushort.MaxValue || endpoint.Port == 0)
			{
				throw new ArgumentException("Invalid UDP endpoint actor or port", nameof(endpoints));
			}
			IPAddress publicIp = NormalizeIpv4(endpoint.PublicAddress, nameof(endpoints));
			IPAddress localIp = NormalizeIpv4(endpoint.LocalAddress, nameof(endpoints));
			BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset), endpoint.Actor);
			publicIp.GetAddressBytes().CopyTo(buffer.AsSpan(offset + 2, 4));
			localIp.GetAddressBytes().CopyTo(buffer.AsSpan(offset + 6, 4));
			// Client handler sub_145039b00 reads u16 LE then passes it through ws2_32!ntohs().
			BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset + 10), endpoint.Port);
			BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(offset + 12), endpoint.SessionKey);
			buffer[offset + 20] = endpoint.NatType;
			BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset + 21), endpoint.Mtu);
			buffer[offset + 25] = endpoint.Flag;
			offset += UdpEndpointLength;
		}
		return buffer;
	}

	private static IPAddress NormalizeIpv4(IPAddress address, string paramName)
	{
		if (address == null)
		{
			throw new ArgumentException("UDP endpoint requires an IPv4 address", paramName);
		}
		IPAddress ipv4 = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
		if (ipv4.AddressFamily != AddressFamily.InterNetwork || ipv4.Equals(IPAddress.Any))
		{
			throw new ArgumentException("UDP endpoint requires an explicit non-zero IPv4 address", paramName);
		}
		return ipv4;
	}

	public static byte[] EncodeMemberRates(IReadOnlyList<ushort> actors)
	{
		byte[] array = new byte[checked(1 + 6 * actors.Count)];
		array[0] = checked((byte)actors.Count);
		for (int i = 0; i < actors.Count; i++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1 + 6 * i), actors[i]);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3 + 6 * i), 100u);
		}
		return array;
	}

	public static byte[] EncodeDisband(ushort party, byte server, byte channel)
	{
		if ((party == 0 || party == ushort.MaxValue) ? true : false)
		{
			throw new ArgumentOutOfRangeException("party");
		}
		byte[] array = new byte[12];
		BinaryPrimitives.WriteUInt16LittleEndian(array, 1);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), 9999);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4), party);
		array[6] = server;
		array[7] = channel;
		array[9] = 3;
		return array;
	}

	public static CreateRequest ParseCreate(ReadOnlySpan<byte> plain)
	{
		if (plain.Length < 32 || plain.Length % 16 != 0)
		{
			throw new InvalidDataException("Invalid C12 extent");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(plain.Slice(2));
		if (num > plain.Length - 18)
		{
			throw new InvalidDataException("Invalid C12 title extent");
		}
		ReadOnlySpan<byte> readOnlySpan = plain.Slice((int)(6 + num));
		if (readOnlySpan.Length < 16)
		{
			throw new InvalidDataException("Invalid C12 fields extent");
		}
		int num2 = FilterCount(readOnlySpan[9], readOnlySpan.Slice(12, 4));
		int num3 = 12 + num2;
		int num4 = 32 + num2;
		if (plain.Length != (num4 + num + 15) / 16 * 16 || readOnlySpan.Length < num4 - 6)
		{
			throw new InvalidDataException("Invalid C12 title extent");
		}
		byte action = plain[0];
		byte nativeReserved = plain[1];
		byte[] title = plain.Slice(6, (int)num).ToArray();
		byte capacity = readOnlySpan[0];
		uint info = BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan.Slice(1));
		byte nativeByte = readOnlySpan[5];
		ushort nativeWord = BinaryPrimitives.ReadUInt16LittleEndian(readOnlySpan.Slice(6));
		byte nativeByte2 = readOnlySpan[8];
		byte mode = readOnlySpan[9];
		ushort modeValue = BinaryPrimitives.ReadUInt16LittleEndian(readOnlySpan.Slice(10));
		byte[] array = readOnlySpan.Slice(12, num2).ToArray();
		byte[] array2 = new byte[8 - num2];
		int num5 = 0;
		byte[] array3 = new byte[array.Length + array2.Length];
		ReadOnlySpan<byte> readOnlySpan2 = new ReadOnlySpan<byte>(array);
		readOnlySpan2.CopyTo(new Span<byte>(array3).Slice(num5, readOnlySpan2.Length));
		num5 += readOnlySpan2.Length;
		ReadOnlySpan<byte> readOnlySpan3 = new ReadOnlySpan<byte>(array2);
		readOnlySpan3.CopyTo(new Span<byte>(array3).Slice(num5, readOnlySpan3.Length));
		num5 += readOnlySpan3.Length;
		return new CreateRequest(action, nativeReserved, title, capacity, info, nativeByte, nativeWord, nativeByte2, mode, modeValue, array3, BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan.Slice(num3)), BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan.Slice(num3 + 4)), readOnlySpan[num3 + 8], readOnlySpan[num3 + 9], BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan.Slice(num3 + 10)));
	}

	public static byte[] EncodeCreate(CreateRequest request)
	{
		if (request.SlotFilters.Length != 8)
		{
			throw new ArgumentException("Eight native slot filters required");
		}
		int num = FilterCount(request.Mode, request.SlotFilters.AsSpan(0, 4));
		int num2 = 12 + num;
		byte[] array;
		checked
		{
			array = new byte[unchecked(checked(32 + num + request.Title.Length + 15) / 16) * 16];
			array[0] = request.Action;
			array[1] = request.NativeReserved;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(2), request.Title.Length);
			request.Title.CopyTo(array, 6);
		}
		Span<byte> span = array.AsSpan(6 + request.Title.Length);
		span[0] = request.Capacity;
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(1), request.Info);
		span[5] = request.NativeByte5;
		BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(6), request.NativeWord6);
		span[8] = request.NativeByte8;
		span[9] = request.Mode;
		BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(10), request.ModeValue);
		request.SlotFilters.AsSpan(0, num).CopyTo(span.Slice(12));
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(num2), request.NativeField20);
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(num2 + 4), request.Selection);
		span[num2 + 8] = request.Variant;
		span[num2 + 9] = request.Extra;
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(num2 + 10), request.NativeTail);
		return array;
	}

	private static int FilterCount(byte mode, ReadOnlySpan<byte> prefix)
	{
		bool flag = ((mode == 14 || (uint)(mode - 18) <= 1u) ? true : false);
		if (!flag || !prefix.SequenceEqual(new byte[4] { 7, 7, 7, 7 }))
		{
			return 8;
		}
		return 4;
	}

	public static byte[] EncodeRoster(ushort party, byte server, byte channel, CreateRequest options, IReadOnlyList<Member> members, byte leaderSeat, ReadOnlySpan<byte> nativeInfo, ReadOnlySpan<byte> nativeTail, ReadOnlySpan<byte> nativeText, byte route, ReadOnlySpan<byte> extension)
	{
		bool flag = ((party == 0 || party == ushort.MaxValue) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			byte capacity = options.Capacity;
			bool flag3 = ((capacity < 1 || capacity > 8) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || members.Count == 0 || members.Count > options.Capacity || members.Any((Member m) =>
		{
			bool flag5 = m.Seat >= options.Capacity;
			if (!flag5)
			{
				ushort actor = m.Actor;
				bool flag6 = ((actor == 0 || actor == ushort.MaxValue) ? true : false);
				flag5 = flag6;
			}
			return flag5 || m.NativeState.Length != 31;
		}) || members.Select((Member m) => m.Seat).Distinct().Count() != members.Count || members.Select((Member m) => m.Actor).Distinct().Count() != members.Count || !members.Any((Member m) => m.Seat == leaderSeat))
		{
			throw new ArgumentException("Invalid same-channel party roster");
		}
		if (nativeInfo.Length != 54 || nativeTail.Length != 21 || options.SlotFilters.Length != 8 || nativeTail[0] != 0 || nativeTail[15] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(nativeTail.Slice(17)) != 0)
		{
			throw new ArgumentException("Only empty NPC/extra member arrays are supported by this roster encoder");
		}
		bool flag4 = nativeInfo[1] == 0;
		if (flag4 && options.Title.Length >= 64)
		{
			throw new ArgumentException("Invalid native party title");
		}
		byte[] array = new byte[checked(93 + 34 * members.Count + nativeText.Length + extension.Length)];
		BinaryPrimitives.WriteUInt16LittleEndian(array, 1);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), 9999);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4), party);
		array[6] = server;
		array[7] = channel;
		Span<byte> destination = array.AsSpan(12);
		nativeInfo.Slice(0, 50).CopyTo(destination);
		destination[3] = options.Capacity;
		BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4), options.Info);
		destination[8] = options.NativeByte5;
		BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(9), options.NativeWord6);
		destination[11] = options.NativeByte8;
		destination[12] = options.Mode;
		BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(13), options.ModeValue);
		options.SlotFilters.CopyTo(destination.Slice(29));
		BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(45), options.Selection);
		destination[49] = options.Variant;
		BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(50), nativeText.Length);
		nativeText.CopyTo(destination.Slice(54));
		nativeInfo.Slice(50).CopyTo(destination.Slice(54 + nativeText.Length));
		int num = 70 + nativeText.Length;
		array[num++] = checked((byte)members.Count);
		foreach (Member item in members.OrderBy((Member m) => m.Seat))
		{
			array[num] = item.Seat;
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 1), item.Actor);
			item.NativeState.CopyTo(array, num + 3);
			num += 34;
		}
		nativeTail.CopyTo(array.AsSpan(num));
		array[num + 2] = leaderSeat;
		array[num + 7] = options.Mode;
		num += nativeTail.Length;
		array[num++] = route;
		extension.CopyTo(array.AsSpan(num));
		if (!flag4)
		{
			return array;
		}
		byte[] array2 = new byte[checked(array.Length + 4 + options.Title.Length)];
		array.AsSpan(0, 14).CopyTo(array2);
		BinaryPrimitives.WriteInt32LittleEndian(array2.AsSpan(14), options.Title.Length);
		options.Title.CopyTo(array2, 18);
		array.AsSpan(14).CopyTo(array2.AsSpan(18 + options.Title.Length));
		return array2;
	}
}
