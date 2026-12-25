using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

// C2116 reports the UDP link to a party member: byte 5 is the seat, byte 7 the path that answered as a mask
// (1 first path, 2 second path, 4 only says a path is being tried and names the sender's own seat).
// Once every member has reported all the others, each gets N2373 with its own view: byte 0 is the mask of seats on
// the server relay, then two bytes per seat, the path mask and a confirmed flag, zero for its own seat. The client
// marks a seat with either one zero as failed. Added after 1.0.3; a client with no party gets no reply.
// Only the second path counts. The first one is N11's address at port 5063: on a shared machine the client holding 5063
// reaches itself, reports the path as working and then sends all its game data to itself (sniff-multi-20261102-234705 at
// 00:18:58). The client keeps the path of the first N2373, and the second path is the relay or the peer's own address.
public sealed class Cn115PartyLinkHandler(Cn115PartyDirectory parties, IProtocolLog log) : IGameMessageHandler
{
	private const byte PathMask = 2;

	private const int Seats = 8;

	private readonly ConcurrentDictionary<(ushort Party, long Character), byte[]> links = new();

	public byte Category => 1;

	public ushort OpCode => 2116;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] keys = c.Cn115KeyMaterial;
		if (c.Session.State != SessionState.CharacterSelected || keys == null || keys.Length != 334 || frame.Length <= 13)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party == null || party.Members.Length < 2)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
		if (array.Length < 8 || array[5] >= Seats || (array[7] & PathMask) == 0)
		{
			return;
		}
		Cn115PartyDirectory.Member reporter = party.Members.SingleOrDefault((Cn115PartyDirectory.Member m) => m.Connection == c);
		if ((object)reporter == null || reporter.Seat == array[5])
		{
			return;
		}
		byte[] known = Links(party, reporter);
		lock (known)
		{
			known[array[5]] |= (byte)(array[7] & PathMask);
		}
		log.Write(ProtocolLogLevel.Info, "PARTY", $"Link reported party={party.Id} seat {reporter.Seat} to seat {array[5]} paths={array[7]}", c.ConnectionId);
		Cn115PartyDirectory.Member[] members = party.Members.Where((Cn115PartyDirectory.Member m) => m.Connection != null && !m.Connection.Disconnected.IsCancellationRequested).ToArray();
		if (!members.All((Cn115PartyDirectory.Member m) => Reported(Links(party, m), m, members)))
		{
			return;
		}
		foreach (Cn115PartyDirectory.Member member in members)
		{
			byte[] body = new byte[24];
			byte[] seats = Links(party, member);
			lock (seats)
			{
				for (int i = 0; i < Seats; i++)
				{
					body[1 + 2 * i] = seats[i];
					body[2 + 2 * i] = (byte)((seats[i] != 0) ? 1 : 0);
				}
			}
			await member.Connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2373, Cn115PacketCipher.Transform(member.Connection.Cn115KeyMaterial, 2373, body, encrypt: true)), "CN115 party link N2373", ct);
		}
		log.Write(ProtocolLogLevel.Info, "PARTY", $"Link confirmed party={party.Id} members={members.Length}", c.ConnectionId);
	}

	// A changed roster starts over: old masks would confirm links the new roster has not tried yet.
	public void Forget(ushort party)
	{
		foreach ((ushort Party, long Character) key in links.Keys.Where(((ushort Party, long Character) k) => k.Party == party).ToArray())
		{
			links.TryRemove(key, out _);
		}
	}

	private byte[] Links(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member)
	{
		return links.GetOrAdd((party.Id, member.Character), (_) => new byte[Seats]);
	}

	private static bool Reported(byte[] seats, Cn115PartyDirectory.Member member, Cn115PartyDirectory.Member[] members)
	{
		lock (seats)
		{
			return members.All((Cn115PartyDirectory.Member m) => m.Seat == member.Seat || seats[m.Seat] != 0);
		}
	}
}
