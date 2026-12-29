using System;
using System.Buffers.Binary;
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

	public Cn115PartyDirectory Directory => parties;

	public Func<Cn115PartyDirectory.Snapshot, byte[]>? AsrahanPreCounters { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, byte[]>? LegionCounters { get; set; }

	public Func<long, long, bool>? IsOtherGroup { get; set; }

	public Action<GameConnectionState, PartyCn115.CreateRequest>? ValidateCreate { get; set; }

	public Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task<bool>>? RaidPartyCreate { get; set; }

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
			if (((object)LegionPartyCn115.Find(createRequest.Mode) != null || createRequest.Mode == 12 || createRequest.Mode == 21 || createRequest.Mode == AzureMainCn115.PartyMode) && createRequest.Capacity > 4)
			{
				throw new InvalidDataException("Legion parties have at most four members");
			}
			PartyCn115.EncodeRoster(1, c.Cn115ServerNo, c.Cn115ChannelNo, createRequest, new global::_003C_003Ez__ReadOnlySingleElementList<PartyCn115.Member>(new PartyCn115.Member(0, checked((ushort)character), member)), 0, info, tail, default(ReadOnlySpan<byte>), 0, default(ReadOnlySpan<byte>));
			parties.RemoveStaleRecruitments();
			party = parties.CreateOrUpdate(c, createRequest, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array2);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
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
		byte[] array = ((party.Options.Mode != 21) ? (((object)registration == null) ? Array.Empty<byte>() : (LegionCounters?.Invoke(party) ?? LegionPartyCn115.EncodeCounters(0, Array.Empty<LegionPartyCn115.Counter>()))) : (AsrahanPreCounters?.Invoke(party) ?? AsrahanPreCn115.PartyCounters(Array.Empty<byte>())));
		byte[] body = PartyCn115.EncodeRoster(party.Id, party.Server, party.Channel, party.Options, members, seat, info, tail, default(ReadOnlySpan<byte>), (byte)(party.Options.Mode == AzureMainCn115.PartyMode ? AzureMainCn115.PartyRoute : party.Options.Mode == 21 ? 38 : (registration?.Route ?? 0)), array);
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
				await recipient.Connection.Sink.SendAsync(inventory.BuildAppearance(recipient.Connection, character), "CN115 party member identity", ct);
			}
			await Send(recipient.Connection, 0, 9, body, ct);
		}
	}

	public async Task ReconcileAsync(CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot[] array = parties.RemoveStaleRecruitments();
		foreach (Cn115PartyDirectory.Snapshot party in array)
		{
			await PublishAsync(party, ct);
		}
	}

	private static Task Send(GameConnectionState c, byte category, ushort op, byte[] body, CancellationToken ct)
	{
		byte[] array = new byte[(body.Length + 15) / 16 * 16];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, array, encrypt: true)), $"CN115 party {(char)((category == 0) ? 78 : 83)}{op}", ct);
	}
}
