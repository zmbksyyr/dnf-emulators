using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115PartyInvitations(Cn115PartyDirectory parties, Cn115PartyCreateHandler publish, ICharacterStore characters, Cn115Inventory inventory, SqliteInventoryStore storage, Cn115PartyWireOptions options, IProtocolLog log)
{
	private sealed record Endpoint(GameConnectionState Connection, long Account, long Character, byte Server, byte Channel);

	private sealed record Pending(Endpoint Inviter, Endpoint Invitee, ushort Party, DateTimeOffset Expires);

	private sealed record Receipt(Endpoint Actor, Endpoint Inviter, ushort Party, byte[] Identity, bool Joined);

	private readonly Dictionary<long, Endpoint> online = new Dictionary<long, Endpoint>();

	private readonly Dictionary<long, Pending> pending = new Dictionary<long, Pending>();

	private readonly Dictionary<(long Connection, ushort Sequence), Receipt> receipts = new Dictionary<(long, ushort), Receipt>();

	private readonly HashSet<(GameConnectionState Inviter, GameConnectionState Invitee)> usedPairs = new HashSet<(GameConnectionState, GameConnectionState)>();

	private ushort implicitSequence;

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public Func<long, long, bool>? IsOtherGroup { get; set; }

	public Func<GameConnectionState, ushort, ReadOnlyMemory<byte>, CancellationToken, Task>? OtherMode { get; set; }

	// A pair may invite each other again once one of them has left (finished server: left 586.75, invited again 587.96).
	public void Forget(GameConnectionState connection)
	{
		usedPairs.RemoveWhere(((GameConnectionState Inviter, GameConnectionState Invitee) pair) => pair.Inviter == connection || pair.Invitee == connection);
	}

	public void Observe(GameConnectionState connection)
	{
		if (Eligible(connection))
		{
			long? accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = connection.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					if ((object)characters.Find(valueOrDefault, valueOrDefault2) != null)
					{
						if (!online.TryGetValue(connection.ConnectionId, out Endpoint value) || !Current(value))
						{
							online[connection.ConnectionId] = new Endpoint(connection, valueOrDefault, valueOrDefault2, connection.Cn115ServerNo, connection.Cn115ChannelNo);
						}
						goto IL_00aa;
					}
				}
			}
		}
		online.Remove(connection.ConnectionId);
		goto IL_00aa;
		IL_00aa:
		Endpoint[] array = online.Values.Where((Endpoint e) => !Current(e)).ToArray();
		foreach (Endpoint endpoint in array)
		{
			online.Remove(endpoint.Connection.ConnectionId);
		}
		Pending[] array2 = this.pending.Values.ToArray();
		foreach (Pending pending in array2)
		{
			if (Current(pending.Inviter) && Current(pending.Invitee))
			{
				Cn115PartyDirectory.Snapshot snapshot = parties.Find(pending.Inviter.Connection);
				if ((object)snapshot != null && snapshot.RunId == null && !snapshot.Closing && snapshot.Id == pending.Party && snapshot.Leader == pending.Inviter.Character && (object)parties.Find(pending.Invitee.Connection) == null)
				{
					continue;
				}
			}
			Retire(pending);
		}
		(long, ushort)[] array3 = (from p in receipts
			where !Current(p.Value.Actor) || !Current(p.Value.Inviter)
			select p.Key).ToArray();
		foreach ((long, ushort) key in array3)
		{
			receipts.Remove(key);
		}
		usedPairs.RemoveWhere(((GameConnectionState Inviter, GameConnectionState Invitee) pair) => pair.Inviter.Disconnected.IsCancellationRequested || pair.Invitee.Disconnected.IsCancellationRequested);
	}

	public async Task HandleAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Observe(c);
		bool flag = !online.TryGetValue(c.ConnectionId, out Endpoint value) || frame.Length <= 13;
		if (!flag)
		{
			ushort num = opcode;
			bool flag2 = (uint)(num - 10) <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			return;
		}
		byte[] array;
		try
		{
			array = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
		}
		catch (ArgumentException)
		{
			return;
		}
		if (opcode == 10 && array.Length >= 3 && array[2] == 15 && await ProbeAsync(value, array, ct))
		{
			return;
		}
		if (array.Length < 3 || array[2] != 0)
		{
			if (OtherMode != null)
			{
				await OtherMode(c, opcode, frame, ct);
			}
			return;
		}
		try
		{
			if (opcode != 10)
			{
				await Answer(value, PartyInvitationCn115.ParseAnswer(array), BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
			}
			else
			{
				await Invite(value, PartyInvitationCn115.ParseInvite(array), ct);
			}
		}
		catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "PARTY", $"C{opcode} rejected: {ex2.Message}", c.ConnectionId);
			await Send(c, 1, opcode, PartyInvitationCn115.Failure(options.FailureCode), ct);
		}
	}

	// C10 mode 15 asks whether the target can be invited; the client sends mode 0 after N7 answers it.
	// Only answered for another online player, so a lone client still falls through as in 1.0.3.
	private async Task<bool> ProbeAsync(Endpoint actor, byte[] body, CancellationToken ct)
	{
		ushort target = BinaryPrimitives.ReadUInt16LittleEndian(body);
		if (!online.Values.Any((Endpoint e) => e.Character == target && e.Character != actor.Character && e.Server == actor.Server && e.Channel == actor.Channel && Current(e)))
		{
			return false;
		}
		ushort party = parties.Find(actor.Connection)?.Id ?? ushort.MaxValue;
		byte[] array = new byte[11];
		BinaryPrimitives.WriteUInt16LittleEndian(array, target);
		array[2] = body[2];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(7), party);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), checked((ushort)actor.Character));
		await Send(actor.Connection, 0, 7, array, ct);
		return true;
	}

	// Inviting with no party forms one, as the finished server does.
	private Cn115PartyDirectory.Snapshot? EnsureParty(Endpoint actor, PartyInvitationCn115.Request request)
	{
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(actor.Connection);
		if ((object)snapshot != null || !online.Values.Any((Endpoint e) => e.Character == request.Target && Current(e)))
		{
			return snapshot;
		}
		PartyCn115.CreateRequest options2 = new PartyCn115.CreateRequest(0, 0, Array.Empty<byte>(), 4, 0u, 0, 0, 0, 0, 0, new byte[8], 0u, 0u, 0, 0, 0u);
		return parties.CreateOrUpdate(actor.Connection, options2, unchecked(--implicitSequence), new byte[1] { 1 });
	}

	private async Task Invite(Endpoint actor, PartyInvitationCn115.Request request, CancellationToken ct)
	{
		// The target comes first: a refused invitation must not leave the inviter in a party of one.
		Endpoint[] array = online.Values.Where((Endpoint e) => e.Character == request.Target && e.Server == actor.Server && e.Channel == actor.Channel && Current(e)).ToArray();
		if (array.Length != 1 || array[0].Account == actor.Account || (object)parties.Find(array[0].Connection) != null || (IsOtherGroup?.Invoke(array[0].Account, array[0].Character) ?? false))
		{
			throw new InvalidDataException("Invitation target is unavailable");
		}
		Cn115PartyDirectory.Snapshot snapshot = EnsureParty(actor, request);
		if ((object)snapshot == null || snapshot.RunId != null || snapshot.Closing || snapshot.Leader != actor.Character || snapshot.Members.Length >= snapshot.Options.Capacity)
		{
			throw new InvalidDataException("A recruiting leader and free seat are required");
		}
		Endpoint target = array[0];
		pending.TryGetValue(target.Connection.ConnectionId, out Pending value);
		if ((object)value != null && value.Expires <= Clock.GetUtcNow() && value.Inviter != actor)
		{
			Retire(value);
			value = null;
		}
		bool flag = (object)value != null && value.Inviter == actor && value.Invitee == target && value.Party == snapshot.Id;
		if (pending.ContainsKey(actor.Connection.ConnectionId) || ((object)value != null && !flag) || (usedPairs.Contains((actor.Connection, target.Connection)) && !flag))
		{
			throw new InvalidDataException("Another or retired invitation owns this relationship");
		}
		int invitationSeconds = options.InvitationSeconds;
		if ((invitationSeconds < 1 || invitationSeconds > 300) ? true : false)
		{
			throw new InvalidDataException("Invalid invitation lifetime policy");
		}
		CharacterRecord character = characters.Find(actor.Account, actor.Character) ?? throw new InvalidDataException("Missing inviter");
		byte[] array2 = Convert.FromHexString(options.InvitationProfileHex);
		if (array2.Length != 21)
		{
			throw new InvalidDataException("Invalid invitation profile");
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(17), inventory.Fame(character));
		InventoryItemRecord inventoryItemRecord = storage.List(actor.Account, actor.Character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, 1) && i.Item == 1);
		uint displayValue = (((object)inventoryItemRecord != null) ? BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6)) : 0u);
		byte[] body = PartyInvitationCn115.Notice(checked((ushort)actor.Character), displayValue, array2, request.NativeValue, request.NativeFlag, request.SceneExtension ?? options.InvitationScene);
		Pending value2 = new Pending(actor, target, snapshot.Id, Clock.GetUtcNow().AddSeconds(options.InvitationSeconds));
		parties.Invite(actor.Connection, target.Account, target.Character);
		usedPairs.Add((actor.Connection, target.Connection));
		pending[target.Connection.ConnectionId] = value2;
		try
		{
			await target.Connection.Sink.SendAsync(inventory.BuildAppearance(target.Connection, character), "CN115 invitation actor identity", ct);
			await Send(target.Connection, 0, 7, body, ct);
		}
		catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			log.Write(ProtocolLogLevel.Warn, "PARTY", "Invitation retained after recipient send failure: " + ex.Message, target.Connection.ConnectionId);
			await Send(actor.Connection, 1, 10, PartyInvitationCn115.Failure(options.FailureCode), ct);
			return;
		}
		await Send(actor.Connection, 1, 10, new byte[1] { 1 }, ct);
	}

	private async Task Answer(Endpoint actor, PartyInvitationCn115.Reply reply, ushort sequence, byte[] identity, CancellationToken ct)
	{
		(long, ushort) key = (actor.Connection.ConnectionId, sequence);
		if (receipts.TryGetValue(key, out Receipt receipt))
		{
			if (receipt.Actor != actor || !((ReadOnlySpan<byte>)receipt.Identity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)identity))
			{
				throw new InvalidDataException("Invitation answer key reused");
			}
			if (receipt.Joined)
			{
				Cn115PartyDirectory.Snapshot snapshot = parties.Find(actor.Connection);
				if ((object)snapshot == null || snapshot.Id != receipt.Party || !snapshot.Members.Any((Cn115PartyDirectory.Member m) => m.Character == receipt.Inviter.Character))
				{
					throw new InvalidDataException("Invitation answer belongs to a departed roster");
				}
				await publish.PublishAsync(snapshot, ct);
			}
			await Send(actor.Connection, 1, 11, PartyInvitationCn115.Acknowledge(reply.Target), ct);
			return;
		}
		if (!pending.TryGetValue(actor.Connection.ConnectionId, out Pending invite) || invite.Invitee != actor || invite.Inviter.Character != reply.Target || !Current(invite.Inviter))
		{
			throw new InvalidDataException("No current owned invitation");
		}
		if (Clock.GetUtcNow() >= invite.Expires)
		{
			Retire(invite);
			throw new InvalidDataException("Invitation expired");
		}
		if (reply.Decision > 1)
		{
			throw new InvalidDataException("Unmapped invitation decision");
		}
		if (reply.Decision == 0 && (IsOtherGroup?.Invoke(actor.Account, actor.Character) ?? false))
		{
			throw new InvalidDataException("Another group owns this applicant");
		}
		Cn115PartyDirectory.Snapshot snapshot2 = null;
		if (reply.Decision == 0)
		{
			snapshot2 = parties.Accept(actor.Connection, invite.Party);
		}
		Retire(invite);
		receipts.Add(key, new Receipt(actor, invite.Inviter, invite.Party, identity.ToArray(), (object)snapshot2 != null));
		if ((object)snapshot2 != null)
		{
			await publish.PublishAsync(snapshot2, ct);
		}
		else
		{
			try
			{
				await Send(invite.Inviter.Connection, 0, 8, PartyInvitationCn115.Decline(checked((ushort)actor.Character), reply.Decision), ct);
			}
			catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
			{
				log.Write(ProtocolLogLevel.Warn, "PARTY", "Decline notification failed: " + ex.Message, invite.Inviter.Connection.ConnectionId);
			}
		}
		await Send(actor.Connection, 1, 11, PartyInvitationCn115.Acknowledge(reply.Target), ct);
	}

	private void Retire(Pending invitation)
	{
		pending.Remove(invitation.Invitee.Connection.ConnectionId);
		parties.RevokeInvite(invitation.Party, invitation.Invitee.Account, invitation.Invitee.Character);
	}

	private static bool Current(Endpoint endpoint)
	{
		if (Eligible(endpoint.Connection) && endpoint.Connection.Session.AccountId == endpoint.Account && endpoint.Connection.Session.SelectedCharacterId == endpoint.Character && endpoint.Connection.Cn115ServerNo == endpoint.Server)
		{
			return endpoint.Connection.Cn115ChannelNo == endpoint.Channel;
		}
		return false;
	}

	private static bool Eligible(GameConnectionState c)
	{
		if (!c.Disconnected.IsCancellationRequested)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && c.Session.State == SessionState.CharacterSelected && c.QuestAdventure == null && !c.QuestDungeonMenu)
			{
				if (c.SceneEntrySent)
				{
					return c.TutorialReturnSent;
				}
				return true;
			}
		}
		return false;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num = ((opcode == 10) ? 4 : 8);
		byte[] array = new byte[(body.Length + num - 1) / num * num];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 party invitation {(char)((category == 0) ? 78 : 83)}{opcode}", ct);
	}
}
