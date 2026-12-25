using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115PartyCreateHandler(Cn115PartyDirectory parties, ICharacterStore characters, Cn115Inventory inventory, Cn115PartyWireOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly byte[] info = Convert.FromHexString(options.InfoHex);

	private readonly byte[] member = Convert.FromHexString(options.MemberHex);

	private readonly byte[] tail = Convert.FromHexString(options.TailHex);

	public byte Category => 1;

	public ushort OpCode => 12;

	public Func<Cn115PartyDirectory.Snapshot, byte[]>? AsrahanPreCounters { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, byte[]>? LegionCounters { get; set; }

	public Func<long, long, bool>? IsOtherGroup { get; set; }

	public Action<GameConnectionState, PartyCn115.CreateRequest>? ValidateCreate { get; set; }

	public Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task<bool>>? RaidPartyCreate { get; set; }

	public Cn115PeerRelay? PeerRelay { get; set; }

	public Cn115PartyLinkHandler? PeerLinks { get; set; }

	public Action<GameConnectionState>? Departed { get; set; }

	public byte[]? PeerAddress { get; set; }

	public uint MemberFatigue { get; set; }

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long character = accountId.GetValueOrDefault();
		if ((object)characters.Find(account, character) == null)
		{
			return;
		}
		byte[] keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length <= 13)
		{
			return;
		}
		bool flag = RaidPartyCreate != null;
		if (flag)
		{
			flag = await RaidPartyCreate(c, frame, ct);
		}
		if (flag)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot party = null;
		byte[] array = null;
		try
		{
			if (IsOtherGroup?.Invoke(account, character) ?? false)
			{
				throw new InvalidDataException("Another group owns this character");
			}
			if (c.QuestAdventure != null || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent))
			{
				throw new InvalidDataException("Party recruitment requires town");
			}
			byte[] array2 = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			PartyCn115.CreateRequest createRequest = PartyCn115.ParseCreate(array2);
			ValidateCreate?.Invoke(c, createRequest);
			if (((object)LegionPartyCn115.Find(createRequest.Mode) != null || createRequest.Mode == 12 || createRequest.Mode == 21) && createRequest.Capacity > 4)
			{
				throw new InvalidDataException("Legion parties have at most four members");
			}
			PartyCn115.EncodeRoster(1, c.Cn115ServerNo, c.Cn115ChannelNo, createRequest, new _003C_003Ez__ReadOnlySingleElementList<PartyCn115.Member>(new PartyCn115.Member(0, checked((ushort)character), member)), 0, info, tail, default, 0, default);
			parties.RemoveStaleRecruitments();
			party = parties.CreateOrUpdate(c, createRequest, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array2);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "PARTY", "C12 rejected: " + ex.Message, c.ConnectionId);
			array = LegionCommandCn115.Failure(options.FailureCode);
		}
		if (array != null)
		{
			await Send(c, 1, OpCode, array, ct);
			return;
		}
		await PublishAsync(party, ct);
		await Send(c, 1, OpCode, new byte[1] { 1 }, ct);
	}

	public async Task PublishAsync(Cn115PartyDirectory.Snapshot party, CancellationToken ct)
	{
		if (party.Closing)
		{
			return;
		}
		PartyCn115.Member[] members = party.Members.Select((Cn115PartyDirectory.Member m) => new PartyCn115.Member(m.Seat, checked((ushort)m.Character), member)).ToArray();
		byte seat = party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == party.Leader).Seat;
		LegionPartyCn115.Registration registration = LegionPartyCn115.Find(party.Options.Mode);
		byte[] array;
		if (party.Options.Mode != 21)
		{
			array = (((object)registration == null) ? Array.Empty<byte>() : (LegionCounters?.Invoke(party) ?? LegionPartyCn115.EncodeCounters(0, Array.Empty<LegionPartyCn115.Counter>())));
		}
		else
		{
			array = AsrahanPreCounters?.Invoke(party) ?? AsrahanPreCn115.PartyCounters(Array.Empty<byte>());
		}
		byte[] body = PartyCn115.EncodeRoster(party.Id, party.Server, party.Channel, party.Options, members, seat, info, tail, default, (byte)((party.Options.Mode == 21) ? 38 : (registration?.Route ?? 0)), array);
		if (party.Members.Length > 1 && array.Length == 0)
		{
			body = WithMemberRows(body, party.Members.Length);
		}
		Cn115PartyDirectory.Member[] members2 = party.Members;
		foreach (Cn115PartyDirectory.Member recipient in members2)
		{
			if (recipient.Connection == null || recipient.Connection.Disconnected.IsCancellationRequested || recipient.Connection.Session.AccountId != recipient.Account || recipient.Connection.Session.SelectedCharacterId != recipient.Character)
			{
				continue;
			}
			foreach (Cn115PartyDirectory.Member item in party.Members.Where((Cn115PartyDirectory.Member m) => m.Character != recipient.Character))
			{
				CharacterRecord character = characters.Find(item.Account, item.Character) ?? throw new InvalidDataException("Party member disappeared");
				GameConnectionState connection = recipient.Connection;
				uint? explorerLevelSent = connection.ExplorerLevelSent;
				byte[] stats = inventory.BuildStats(connection, character);
				connection.ExplorerLevelSent = explorerLevelSent;
				// Mode 0 then mode 1 for every roster, as the finished server does (sniff-finished-20261102-181002). With mode 0
				// alone, a party re-formed after C13 lost the member's top bar and character in the dungeon (2026-11-03).
				await connection.Sink.SendAsync(inventory.BuildAppearance(connection, character), "CN115 party member identity", ct);
				await connection.Sink.SendAsync(stats, "CN115 party member stats", ct);
			}
			byte[] peers = (party.Members.Length > 1) ? PeerConnections(party, recipient) : null;
			if (peers != null)
			{
				await Send(recipient.Connection, 0, 11, peers, ct);
			}
			await Send(recipient.Connection, 0, 9, body, ct);
			if (peers != null)
			{
				await Send(recipient.Connection, 0, 153, PartyCn115.EncodeMemberRates(party.Members.Select((Cn115PartyDirectory.Member m) => checked((ushort)m.Character)).ToArray()), ct);
			}
		}
	}

	// The finished server's roster for two ends with a member count in the last five bytes of the 1.0.3 layout,
	// then a zero byte and one 32-bit value per member, 156 in the capture: the daily fatigue limit.
	private byte[] WithMemberRows(byte[] roster, int count)
	{
		byte[] array = new byte[checked(roster.Length + 1 + 4 * count)];
		roster.CopyTo(array, 0);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(roster.Length - 5), (uint)count);
		for (int i = 0; i < count; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(roster.Length + 1 + 4 * i), MemberFatigue);
		}
		return array;
	}

	// N11 tells a client where to reach the other members over UDP. Every member is reached through the relay.
	private byte[]? PeerConnections(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member recipient)
	{
		if (PeerRelay == null || PeerAddress == null)
		{
			return null;
		}
		PeerRelay.Retain(party.Id, party.Members.Select((Cn115PartyDirectory.Member m) => m.Character).ToHashSet());
		List<PartyCn115.PeerConnection> list = new List<PartyCn115.PeerConnection>();
		foreach (Cn115PartyDirectory.Member item in party.Members.Where((Cn115PartyDirectory.Member m) => m.Character != recipient.Character))
		{
			(int, byte[])? tuple = PeerRelay.Endpoint(party.Id, recipient.Character, item.Character);
			if (!tuple.HasValue)
			{
				return null;
			}
			list.Add(new PartyCn115.PeerConnection(checked((ushort)item.Character), PeerAddress, checked((ushort)tuple.Value.Item1), tuple.Value.Item2));
		}
		return PartyCn115.EncodePeerConnections(list);
	}

	// Leaving an ordinary roster, added after 1.0.3. Read from the finished server's C13/C14 handler (dump 0x89c960): any
	// roster that has members and no paid run may be left, a lone member included. It answers C13, gives the leaver the
	// disband form of N9 (sniff-finished conn-00153-10413 at 586.77) and publishes what remains, N153 included for one
	// member (sniff-multi conn-00186-11139 at 136.61).
	public async Task<bool> LeaveAsync(GameConnectionState c, bool acknowledge, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party == null || party.Members.Length == 0 || party.Options.Mode != 0 || party.Closing || party.RunId != null)
		{
			return false;
		}
		Cn115PartyDirectory.Snapshot remaining = parties.Leave(c);
		PeerRelay?.Retain(party.Id, (remaining?.Members ?? Array.Empty<Cn115PartyDirectory.Member>()).Select((Cn115PartyDirectory.Member m) => m.Character).ToHashSet());
		PeerLinks?.Forget(party.Id);
		Departed?.Invoke(c);
		if (acknowledge)
		{
			await SendExact(c, 1, 13, new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 }, ct);
		}
		await Send(c, 0, 9, PartyCn115.EncodeDisband(party.Id, party.Server, party.Channel), ct);
		if ((object)remaining != null)
		{
			await PublishAsync(remaining, ct);
		}
		GameConnectionState alone = (remaining?.Members.Length == 1) ? remaining.Members[0].Connection : null;
		if (alone != null && !alone.Disconnected.IsCancellationRequested)
		{
			byte[] rates = new byte[8];
			PartyCn115.EncodeMemberRates(new ushort[1] { checked((ushort)remaining.Members[0].Character) }).CopyTo(rates, 0);
			await SendExact(alone, 0, 153, rates, ct);
		}
		log.Write(ProtocolLogLevel.Info, "PARTY", $"Left party={party.Id} remaining={remaining?.Members.Length ?? 0}", c.ConnectionId);
		return true;
	}

	public async Task ReconcileAsync(CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot[] array = parties.RemoveStaleRecruitments();
		foreach (Cn115PartyDirectory.Snapshot party in array)
		{
			await PublishAsync(party, ct);
		}
	}

	private static Task SendExact(GameConnectionState c, byte category, ushort op, byte[] body, CancellationToken ct)
	{
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, body, encrypt: true)), $"CN115 party {(char)((category == 0) ? 78 : 83)}{op}", ct);
	}

	private static Task Send(GameConnectionState c, byte category, ushort op, byte[] body, CancellationToken ct)
	{
		byte[] array = new byte[(body.Length + 15) / 16 * 16];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, array, encrypt: true)), $"CN115 party {(char)((category == 0) ? 78 : 83)}{op}", ct);
	}
}
