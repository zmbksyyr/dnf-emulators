using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SetUdpEndpointHandler(IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 2;

	public Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[]? keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length < 13)
		{
			return Task.CompletedTask;
		}
		byte[] plain = Array.Empty<byte>();
		if (frame.Length > 13)
		{
			try
			{
				plain = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			}
			catch (ArgumentException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "PARTY-UDP", "C2 decrypt skipped: " + ex.Message, c.ConnectionId);
				return Task.CompletedTask;
			}
		}
		if (plain.Length >= 15)
		{
			c.PeerNatType = plain[0];
			IPAddress pubIp = new IPAddress(plain.AsSpan(1, 4));
			IPAddress locIp = new IPAddress(plain.AsSpan(5, 4));
			if (!pubIp.Equals(IPAddress.Any))
			{
				c.PeerPublicAddress = pubIp;
			}
			if (!locIp.Equals(IPAddress.Any))
			{
				c.PeerLocalAddress = locIp;
			}
			// Raw 2-byte port from client obj+0x18c; preserve byte order into N11.
			ushort rawPort = BinaryPrimitives.ReadUInt16BigEndian(plain.AsSpan(9, 2));
			if (rawPort != 0)
			{
				c.PeerUdpPort = rawPort;
			}
			uint mtu = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(11, 4));
			if (mtu >= 512)
			{
				c.PeerUdpMtu = mtu;
			}
		}
		string hex = Convert.ToHexString(plain);
		if (!string.Equals(c.LastUdpEndpointHex, hex, StringComparison.Ordinal))
		{
			c.LastUdpEndpointHex = hex;
			IPAddress? ipv4 = c.PeerAddress?.IsIPv4MappedToIPv6 == true ? c.PeerAddress.MapToIPv4() : c.PeerAddress;
			string peer = ipv4?.AddressFamily == AddressFamily.InterNetwork ? ipv4.ToString() : "none";
			string lowMtuNote = c.PeerUdpMtu is uint m && m < Cn115PartyCreateHandler.MinPartyUdpMtu
				? $" lowMtu(floor={Cn115PartyCreateHandler.MinPartyUdpMtu})"
				: string.Empty;
			log.Write(ProtocolLogLevel.Info, "PARTY-UDP", $"C2 len={plain.Length} peer={peer} nat={c.PeerNatType} pub={c.PeerPublicAddress} loc={c.PeerLocalAddress} port={c.PeerUdpPort} mtu={c.PeerUdpMtu}{lowMtuNote} hex={hex}", c.ConnectionId);
		}
		byte[] reply = new byte[16];
		reply[0] = 1;
		return c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, reply, encrypt: true)), "CN115 S2 SET_UDP_IP_PORT ack", ct);
	}
}
