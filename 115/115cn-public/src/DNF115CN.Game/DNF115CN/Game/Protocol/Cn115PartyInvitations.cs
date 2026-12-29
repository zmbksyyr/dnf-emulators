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

public sealed partial class Cn115PartyInvitations(Cn115PartyDirectory parties, Cn115PartyCreateHandler publish, ICharacterStore characters, Cn115Inventory inventory, SqliteInventoryStore storage, Cn115PartyWireOptions options, IProtocolLog log)
{
	private sealed record Endpoint(GameConnectionState Connection, long Account, long Character, byte Server, byte Channel, LogicalSession.IdentityStamp Identity);

	private sealed record Pending(Endpoint Inviter, Endpoint Invitee, ushort Party, DateTimeOffset Expires, long Generation, bool Application);

	private sealed record Receipt(Endpoint Actor, Endpoint Inviter, ushort Party, byte[] Identity, long Generation,
        Cn115PartyDirectory.Member? ActorSeat, Cn115PartyDirectory.Member? InviterSeat,
        Cn110PartyDeclineReplayR88? Decline);

	private readonly Dictionary<long, Endpoint> online = new Dictionary<long, Endpoint>();

	private readonly Dictionary<long, Pending> pending = new Dictionary<long, Pending>();

	private readonly Dictionary<(long Connection, ushort Sequence), Receipt> receipts = new Dictionary<(long, ushort), Receipt>();

	private readonly Dictionary<(long, ushort), Pending> sentInvitations = new();

	private long invitationGeneration;

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public Func<GameConnectionState, GameConnectionState, bool>? IsVisiblePeer { get; set; }

	public Func<GameConnectionState, GameConnectionState, bool>? AllowPopupQueryPeer { get; set; }

	public Func<long, long, bool>? IsOtherGroup { get; set; }

	public Func<GameConnectionState, bool>? HasReleasablePreviousOtherGroup { get; set; }

	public Func<GameConnectionState, ushort, byte[], CancellationToken, Task>? ReleasePreviousOtherGroup { get; set; }

	public Func<GameConnectionState, ushort, ReadOnlyMemory<byte>, CancellationToken, Task>? OtherMode { get; set; }

	public Cn115AiCompanionService? AiCompanions { get; set; }

	public GameConnectionState? FindOnlinePeer(byte server, byte channel, ushort character, Func<byte, byte, byte, byte, bool>? sameScope = null)
	{
		Endpoint[] matches = online.Values.Where((Endpoint e) =>
			e.Character == character &&
			(sameScope != null ? sameScope(server, channel, e.Server, e.Channel) : (e.Server == server && e.Channel == channel)) &&
			Current(e)).ToArray();
		return matches.Length == 1 ? matches[0].Connection : null;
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
							online[connection.ConnectionId] = new Endpoint(connection, valueOrDefault, valueOrDefault2, connection.Cn115ServerNo, connection.Cn115ChannelNo, connection.Session.ReadIdentity());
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
			if (pending.Expires > Clock.GetUtcNow() && Current(pending.Inviter) && Current(pending.Invitee))
			{
				Cn115PartyDirectory.Snapshot? snapshot = parties.Find((pending.Application ? pending.Invitee : pending.Inviter).Connection);
				Cn115PartyDirectory.Snapshot? joinerSnapshot = parties.Find((pending.Application ? pending.Inviter : pending.Invitee).Connection);
				bool inviterAvailable = pending.Party == 0
					? (snapshot == null || IsRetirableCompanionTownParty(snapshot))
					: (snapshot != null && snapshot.RunId == null && !snapshot.Closing && snapshot.Id == pending.Party && snapshot.Leader == (pending.Application ? pending.Invitee : pending.Inviter).Character);
				bool joinerAvailable = joinerSnapshot == null || IsRetirableCompanionTownParty(joinerSnapshot);
				if (inviterAvailable && joinerAvailable)
				{
					continue;
				}
			}
			Retire(pending);
		}
		foreach (var sent in sentInvitations.Where(p => !Current(p.Value.Inviter) || p.Value.Expires.AddMinutes(5) <= Clock.GetUtcNow()).ToArray())
			sentInvitations.Remove(sent.Key);
		(long, ushort)[] array3 = (from p in receipts
			where !Current(p.Value.Actor) || !Current(p.Value.Inviter)
			select p.Key).ToArray();
		foreach ((long, ushort) key in array3)
		{
			receipts.Remove(key);
		}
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
		if (opcode == 10 && array.Length >= 3 && array[2] == PartyInvitationCn115.PopupQueryMode)
		{
			try
			{
				if (!PartyInvitationCn115.TryParsePopupQuery(array, out PartyInvitationCn115.PopupQuery query))
				{
					throw new InvalidDataException("Invalid town popup query");
				}
				await PopupQueryAsync(value, query, ct);
			}
			catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is OverflowException)
			{
				log.Write(ProtocolLogLevel.Warn, "PARTY", $"C10(0x0f) rejected: {ex.Message}", c.ConnectionId);
				await Send(c, 1, 10, PartyInvitationCn115.Failure(options.FailureCode), ct);
			}
			return;
		}
		if (array.Length < 3 || array[2] != 0)
		{
			if (opcode == 10 && array.Length >= 3 && array[2] == 10 && AiCompanions != null)
			{
				ushort raidTarget = BinaryPrimitives.ReadUInt16LittleEndian(array);
				if (raidTarget != value.Character && characters.Find(value.Account, raidTarget) is { } raidCompanion)
				{
					// Retire any stale companion-only Mode-0 town N9 party so Raid creation (C656) is never blocked.
					if (parties.Find(value.Connection) is { RunId: null, Closing: false, Options.Mode: 0 } staleParty &&
						Cn115PartyDirectory.IsCompanionOnlyParty(staleParty))
					{
						parties.Leave(value.Connection);
						value.Connection.CompanionTownPartySuspended = false;
						if (Current(value))
						{
							byte[] disband = new byte[16];
							PartyCn115.EncodeDisband(staleParty.Id, staleParty.Server, staleParty.Channel).CopyTo(disband, 0);
							await value.Connection.Sink.SendAsync(
								GamePacketCn115.Seal(0, PartyCn115.Roster, Cn115PacketCipher.Transform(value.Connection.Cn115KeyMaterial!, PartyCn115.Roster, disband, encrypt: true)),
								"CN115 retire companion town party on raid invite",
								ct);
							await publish.ReconcilePartyInfoListAsync(ct);
						}
					}

					int beforeCount = AiCompanions.GetActiveCompanions(value.Account, value.Character).Count;
					int[] slots = AiCompanions.ToggleCompanionSelection(value.Account, value.Character, raidCompanion.Id, out bool added, out int totalSelected);
					bool removed = !added && totalSelected < beforeCount;
					log.Write(ProtocolLogLevel.Info, "AI-PARTY",
						$"Raid channel L-key invite C10(mode=10) leader={value.Character} companion={raidCompanion.Id}({raidCompanion.Name}) added={added} removed={removed} total={totalSelected}/3",
						c.ConnectionId);
					if (Current(value))
					{
						await Send(value.Connection, 1, 10, new byte[1] { 1 }, ct);
						await Cn115EliteCompanionWire.SendSync522Async(
							value.Connection,
							EliteCompanionWireCn115.BuildSelection522(EliteCompanionWireCn115.Mode, slots),
							"AI-PARTY-RAID-INVITE",
							log,
							ct);
						if (publish.TownPresence != null)
						{
							await publish.TownPresence.ReconcileAsync(ct);
						}
						if (publish.NativeFriends != null)
						{
							await publish.NativeFriends.SyncAsync(value.Connection, ct, force: true);
						}
						string raidInviteMsg = added
							? $"[假人陪玩] {raidCompanion.Name} 已加入攻坚随行编队（{totalSelected}/3）"
							: (removed
								? $"[假人陪玩] {raidCompanion.Name} 已移出攻坚随行编队（当前 {totalSelected}/3）"
								: "[假人陪玩] 攻坚随行编队已满 3/3，请先移出一名再添加");
						await Cn115ChatHandler.SendLocalChatNoticeAsync(value.Connection, checked((ushort)value.Character), raidInviteMsg, ct);
					}
					return;
				}
			}
            if (array.Length >= 3)
                log.Write(ProtocolLogLevel.Info, "SOCIAL", $"C{opcode} mode={array[2]} target={BinaryPrimitives.ReadUInt16LittleEndian(array)}", c.ConnectionId);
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
				await Invite(value, PartyInvitationCn115.ParseInvite(array), BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
			}
		}
		catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "PARTY", $"C{opcode} rejected: {ex2.Message}", c.ConnectionId);
			await Send(c, 1, opcode, PartyInvitationCn115.Failure(options.FailureCode), ct);
		}
	}

	private async Task PopupQueryAsync(Endpoint actor, PartyInvitationCn115.PopupQuery query, CancellationToken ct)
	{
		if (query.Flag > 1)
		{
			throw new InvalidDataException("Unsupported popup query flag");
		}
		Endpoint[] targets = online.Values.Where((Endpoint e) => e.Character == query.Target && e.Server == actor.Server && e.Channel == actor.Channel && Current(e)).ToArray();
		if (targets.Length == 0 && AllowPopupQueryPeer != null)
		{
			targets = online.Values.Where((Endpoint e) => e.Character == query.Target && e.Channel == actor.Channel && Current(e) && AllowPopupQueryPeer(actor.Connection, e.Connection)).ToArray();
		}
		if (targets.Length == 0 && (characters.Find(actor.Account, query.Target) ??
			publish.TownPresence?.VisibleTownBot(actor.Connection, query.Target)?.Character) is CharacterRecord companion && companion.Id != actor.Character)
		{
			if (!Current(actor))
			{
				return;
			}
			Cn115PartyDirectory.Snapshot? currentParty = parties.Find(actor.Connection);
			bool inMyParty = currentParty != null && currentParty.Members.Any(m => m.Character == companion.Id);
			ushort popupStatus = inMyParty ? currentParty!.Id : ushort.MaxValue;
			log.Write(ProtocolLogLevel.Info, "AI-PARTY", $"Social popup actor={actor.Character} companion={companion.Id}({companion.Name}) flag={query.Flag} inParty={inMyParty}", actor.Connection.ConnectionId);
			byte[] compNotice = PartyInvitationCn115.PopupNotice(checked((ushort)companion.Id), query.Flag, checked((ushort)actor.Character), popupStatus);
			await Send(actor.Connection, 0, PartyInvitationCn115.Invitation, compNotice, ct);
			if (Current(actor))
			{
				await Send(actor.Connection, 1, PartyInvitationCn115.Invite, new byte[1] { 1 }, ct);
			}
			return;
		}
		if (targets.Length != 1 || targets[0].Account == actor.Account)
		{
			if (publish.TownPresence != null && targets.Length == 0)
            {
                log.Write(ProtocolLogLevel.Info, "SOCIAL", $"Popup unavailable actor={actor.Character} target={query.Target}", actor.Connection.ConnectionId);
                await Cn115RaidRecruitment.Send(actor.Connection, 0, 488, Cn110RaidWave3.Notice("对方已离开或正在选图，请返回同一城镇区域后再操作。"), ct);
                return;
            }
            throw new InvalidDataException("Popup query target is unavailable");
		}
		Endpoint target = targets[0];
		if (query.Flag == 0 && IsVisiblePeer?.Invoke(actor.Connection, target.Connection) == false && AllowPopupQueryPeer?.Invoke(actor.Connection, target.Connection) != true)
		{
			throw new InvalidDataException("Popup query target is outside the current area");
		}
		if (!Current(actor))
		{
			return;
		}
		log.Write(ProtocolLogLevel.Info, "SOCIAL", $"Popup actor={actor.Character} target={target.Character} flag={query.Flag}", actor.Connection.ConnectionId);
        Cn115PartyDirectory.Snapshot? targetPartySnapshot = parties.Find(target.Connection);
        ushort targetPartyStatus = (targetPartySnapshot == null || IsRetirableCompanionTownParty(targetPartySnapshot))
            ? ushort.MaxValue
            : targetPartySnapshot.Id;
        byte[] notice = PartyInvitationCn115.PopupNotice(checked((ushort)target.Character), query.Flag, checked((ushort)actor.Character), targetPartyStatus);
		await Send(actor.Connection, 0, PartyInvitationCn115.Invitation, notice, ct);
		if (Current(actor))
		{
			await Send(actor.Connection, 1, PartyInvitationCn115.Invite, new byte[1] { 1 }, ct);
		}
	}

	private async Task Invite(Endpoint actor, PartyInvitationCn115.Request request, ushort sequence, byte[] identity, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(actor.Connection);
		Endpoint[] array = online.Values.Where((Endpoint e) => e.Character == request.Target && e.Server == actor.Server && e.Channel == actor.Channel && Current(e)).ToArray();
		// Same-account AI companion toggle MUST run before the party-leader check so non-leader
		// party members and raid waiting-room members can always adjust their own AI roster via L-key.
		CharacterRecord? own = array.Length == 0 ? characters.Find(actor.Account, request.Target) : null;
		TownBotLoadout? bot = array.Length == 0 && own == null ? publish.TownPresence?.VisibleTownBot(actor.Connection, request.Target) : null;
		if ((own ?? bot?.Character) is CharacterRecord companion && companion.Id != actor.Character)
		{
			if (bot != null)
			{
				// A repeated invite is not a dismissal. Only C13/C14 release an invited visitor.
				if (snapshot?.Members.Any(m => m.TownBot == bot) == true)
				{
					await Send(actor.Connection, 1, 10, new byte[] { 1 }, ct);
					return;
				}
				if (AiCompanions == null || !Current(actor))
					throw new InvalidDataException("Town companion invite no longer current");
				bool solo = snapshot is { RunId: null, Closing: false, Options.Mode: 0, Members.Length: 1 }
					&& snapshot.Leader == actor.Character && snapshot.Members[0].Connection == actor.Connection;
				if ((snapshot != null && !solo && !IsRetirableCompanionTownParty(snapshot)) ||
					IsOtherGroup?.Invoke(actor.Account, actor.Character) == true ||
					AiCompanions.IsRaidChannel?.Invoke(actor.Connection) == true)
				{
					await Send(actor.Connection, 1, 10, PartyInvitationCn115.Failure(options.FailureCode), ct);
					await Cn115ChatHandler.SendLocalChatNoticeAsync(actor.Connection, checked((ushort)actor.Character),
						"[假人陪玩] 请在普通频道单人邀请城镇假人。", ct);
					return;
				}
				int selected = AiCompanions.GetConfig(actor.Account).Enabled
					? AiCompanions.GetActiveCompanions(actor.Account, actor.Character).Count : 0;
				if (selected + (snapshot?.Members.Count(m => m.TownBot != null) ?? 0) >= EliteCompanionWireCn115.MaxCompanions)
				{
					await Send(actor.Connection, 1, 10, new byte[] { 1 }, ct);
					await Cn115ChatHandler.SendLocalChatNoticeAsync(actor.Connection, checked((ushort)actor.Character),
						"[假人陪玩] 队友已满 3 人，请先移出一位。", ct);
					return;
				}
			}
			// 1. If the companion is already in our native companion-only town N9 party and the client still sent C10,
			// cleanly remove them via native party walkout/disband semantics.
			if (snapshot != null && IsRetirableCompanionTownParty(snapshot) && snapshot.Members.Any(m => m.Character == companion.Id)
				&& parties.RemoveCompanionByCharacterR121(actor.Connection, companion.Id, out var beforeKick, out var afterKick))
			{
				long[] keptIds = Cn115PartyDirectory.GetCompanionCharacterIds(afterKick);
				log.Write(ProtocolLogLevel.Info, "AI-PARTY",
					$"Town companion removed via C10 fallback leader={actor.Character} companion={companion.Id}({companion.Name}) remaining={keptIds.Length}/3",
					actor.Connection.ConnectionId);
				if (Current(actor))
				{
					await Send(actor.Connection, 1, 10, new byte[1] { 1 }, ct);
					if (afterKick != null)
					{
						await publish.PublishAsync(afterKick, ct);
					}
					else if (beforeKick != null)
					{
						actor.Connection.CompanionTownPartySuspended = false;
						byte[] disband = new byte[16];
						PartyCn115.EncodeDisband(beforeKick.Id, beforeKick.Server, beforeKick.Channel).CopyTo(disband, 0);
						await actor.Connection.Sink.SendAsync(
							GamePacketCn115.Seal(0, PartyCn115.Roster, Cn115PacketCipher.Transform(actor.Connection.Cn115KeyMaterial!, PartyCn115.Roster, disband, encrypt: true)),
							"CN115 remove last companion disband N9",
							ct);
						await publish.ReconcilePartyInfoListAsync(ct);
					}
					if (AiCompanions != null)
					{
						int[] slots = AiCompanions.SyncSelectionFromTownParty(actor.Account, actor.Character, keptIds);
						await Cn115EliteCompanionWire.SendSync522Async(
							actor.Connection,
							EliteCompanionWireCn115.BuildSelection522(EliteCompanionWireCn115.Mode, slots),
							"AI-PARTY-L-SYNC",
							log,
							ct);
					}
					if (publish.TownPresence != null)
					{
						await publish.TownPresence.ReconcileAsync(ct);
					}
					if (publish.NativeFriends != null)
					{
						await publish.NativeFriends.SyncAsync(actor.Connection, ct, force: true);
					}
					string msg = keptIds.Length == 0
						? $"[假人陪玩] 已将 {companion.Name} 请离队伍，队伍已解散"
						: $"[假人陪玩] 已将 {companion.Name} 请离队伍（当前 {keptIds.Length}/3）";
					await Cn115ChatHandler.SendLocalChatNoticeAsync(actor.Connection, checked((ushort)actor.Character), msg, ct);
				}
				return;
			}

			// 2. If the player is in an existing non-companion party, an active Raid/other group,
			// or a special/raid/legion/conquest channel, NEVER attach an offline AI seat into the N9 party
			// (doing so can cause stale N11/N2373 states or block dungeon gates).
			// Instead toggle persistent AI selection directly so AI teammates auto-fill when entering combat.
			bool inHumanPartyOrSpecialChannel = (snapshot != null && !IsRetirableCompanionTownParty(snapshot))
				|| IsOtherGroup?.Invoke(actor.Account, actor.Character) == true
				|| AiCompanions?.IsRaidChannel?.Invoke(actor.Connection) == true;
			if (bot == null && inHumanPartyOrSpecialChannel)
			{
				if (AiCompanions == null)
				{
					throw new InvalidDataException("Another group owns the inviter");
				}
				int beforeCount = AiCompanions.GetActiveCompanions(actor.Account, actor.Character).Count;
				int[] slots = AiCompanions.ToggleCompanionSelection(actor.Account, actor.Character, companion.Id, out bool added, out int totalSelected);
				bool removed = !added && totalSelected < beforeCount;
				if (Current(actor))
				{
					await Send(actor.Connection, 1, 10, new byte[1] { 1 }, ct);
					await Cn115EliteCompanionWire.SendSync522Async(
						actor.Connection,
						EliteCompanionWireCn115.BuildSelection522(EliteCompanionWireCn115.Mode, slots),
						"AI-PARTY-L-SYNC",
						log,
						ct);
					if (publish.TownPresence != null)
					{
						await publish.TownPresence.ReconcileAsync(ct);
					}
					if (publish.NativeFriends != null)
					{
						await publish.NativeFriends.SyncAsync(actor.Connection, ct, force: true);
					}
					string raidMsg = added
						? $"[假人陪玩] {companion.Name} 已加入随行编队（{totalSelected}/3，进图自动补位）"
						: (removed
							? $"[假人陪玩] {companion.Name} 已移出随行编队（当前 {totalSelected}/3）"
							: "[假人陪玩] 随行编队已满 3/3，请先移出一名再添加");
					await Cn115ChatHandler.SendLocalChatNoticeAsync(actor.Connection, checked((ushort)actor.Character), raidMsg, ct);
				}
				return;
			}

			// 3. Normal solo town flow: attach companion to native town N9 party (gives top-left party HUD,
			// native "请离队伍" C14 / "退出队伍" C13 menu actions, N2373 seat-ready notice with zero lag,
			// and live town character models standing beside the leader!).
			if (snapshot != null && snapshot.Members.Length >= snapshot.Options.Capacity)
			{
				if (Current(actor))
				{
					await Send(actor.Connection, 1, 10, new byte[1] { 1 }, ct);
					await Cn115ChatHandler.SendLocalChatNoticeAsync(
						actor.Connection,
						checked((ushort)actor.Character),
						"[假人陪玩] 队伍已满 3/3，请左键左上角队友头像或角色选「请离队伍」",
						ct);
				}
				return;
			}

			if (bot?.ScriptKey != null && publish.TownPresence?.ScriptInvite(actor.Connection, bot) != true)
			{
				await Send(actor.Connection, 1, 10, PartyInvitationCn115.Failure(options.FailureCode), ct);
				return;
			}
			Cn115PartyDirectory.Snapshot joined = parties.AttachCompanionR121(actor.Connection, actor.Account, companion.Id, Cn110DirectPartyInvitations.Recruitment(options.InfoHex), bot);
			actor.Connection.CompanionTownPartySuspended = false;
			long[] companionIds = Cn115PartyDirectory.GetCompanionCharacterIds(joined);
			log.Write(ProtocolLogLevel.Info, "AI-PARTY",
				$"Native town party invite leader={actor.Character} companion={companion.Id}({companion.Name}) total={companionIds.Length}/3",
				actor.Connection.ConnectionId);

			if (bot == null && AiCompanions != null && Current(actor))
			{
				int[] slots = AiCompanions.SyncSelectionFromTownParty(actor.Account, actor.Character, companionIds);
				await Cn115EliteCompanionWire.SendSync522Async(
					actor.Connection,
					EliteCompanionWireCn115.BuildSelection522(EliteCompanionWireCn115.Mode, slots),
					"AI-PARTY-L-SYNC",
					log,
					ct);
			}
			// Place the companion's town model beside the leader first so N2/N23 exists before N9 HUD projection.
			if (Current(actor) && publish.TownPresence != null)
			{
				await publish.TownPresence.ReconcileAsync(ct);
			}
			await publish.PublishAsync(joined, ct);
			if (Current(actor))
			{
				await Send(actor.Connection, 1, 10, new byte[1] { 1 }, ct);
				if (publish.NativeFriends != null)
				{
					await publish.NativeFriends.SyncAsync(actor.Connection, ct, force: true);
				}
				await Cn115ChatHandler.SendLocalChatNoticeAsync(
					actor.Connection,
					checked((ushort)companion.Id),
					$"[假人陪玩] {companion.Name} 已加入队伍（{companionIds.Length}/3），点头像或角色可「请离队伍」/「退出队伍」",
					ct);
			}
			return;
		}
		if (snapshot != null && (snapshot.RunId != null || snapshot.Closing || snapshot.Leader != actor.Character))
		{
			throw new InvalidDataException("A recruiting leader and free seat are required");
		}
		if (snapshot == null &&
			(IsOtherGroup?.Invoke(actor.Account, actor.Character) ?? false) &&
			ReleasePreviousOtherGroup != null &&
			Cn110CharacterBulk.InTown(actor.Connection) &&
			(HasReleasablePreviousOtherGroup?.Invoke(actor.Connection) ?? true))
		{
			await ReleasePreviousOtherGroup(actor.Connection, sequence, identity, ct);
			if (!Current(actor))
			{
				return;
			}
		}
		bool actorCompanionOnly = IsRetirableCompanionTownParty(snapshot);
		int actorCount = snapshot == null ? 0 : (actorCompanionOnly ? Cn115PartyDirectory.HumanMemberCount(snapshot) : snapshot.Members.Length);
		if (snapshot != null && actorCount >= snapshot.Options.Capacity)
		{
			throw new InvalidDataException("A recruiting leader and free seat are required");
		}
		bool targetOtherGroup = array.Length == 1 && (IsOtherGroup?.Invoke(array[0].Account, array[0].Character) ?? false);
		bool targetReleasablePrevious = targetOtherGroup && Cn110CharacterBulk.InTown(array[0].Connection) && (HasReleasablePreviousOtherGroup?.Invoke(array[0].Connection) ?? false);
		if (array.Length != 1 || array[0].Account == actor.Account || (targetOtherGroup && !targetReleasablePrevious))
		{
			throw new InvalidDataException("Invitation target is unavailable");
		}
		Endpoint target = array[0];
		var targetParty = parties.Find(target.Connection);
		if (IsRetirableCompanionTownParty(targetParty))
		{
			targetParty = null;
		}
		bool application = targetParty != null;
		if (application)
		{
			bool moonLakeApplication = targetParty.Options.Mode == 32 &&
				publish.SpecialAdmissionTown?.IsMoonLakeTarget(target.Connection, targetParty.Options.Selection) == true;
			if ((snapshot != null && !actorCompanionOnly) || targetParty.Leader != target.Character || targetParty.RunId != null || targetParty.Closing ||
				targetParty.Members.Length >= targetParty.Options.Capacity ||
				(!moonLakeApplication && !Cn115PartyDirectory.SupportsRecruitment(targetParty.Options.Mode)))
				throw new InvalidDataException("Target is not a recruiting party leader");
		}
		Cn115PartyDirectory.Snapshot? admissionParty = application ? targetParty : (actorCompanionOnly ? null : snapshot);
		Endpoint admissionJoiner = application ? actor : target;
		if (admissionParty != null && admissionParty.Options.Mode != 0 && admissionParty.Options.Selection != 0 && publish.SpecialAdmissionTown != null)
		{
			CharacterRecord joinerChar = characters.Find(admissionJoiner.Account, admissionJoiner.Character)
				?? throw new InvalidDataException("Missing party joiner");
			string? joinerRefusal = publish.SpecialAdmissionTown.AdmissionRefusal(
				admissionJoiner.Connection, joinerChar, admissionParty.Options.Capacity, admissionParty.Options.Selection);
			if (joinerRefusal != null)
			{
				await Cn115RaidRecruitment.Send(actor.Connection, 0, 488, Cn110RaidWave3.Notice(joinerRefusal), ct);
				throw new InvalidDataException(joinerRefusal);
			}
		}
		if (!application && IsVisiblePeer?.Invoke(actor.Connection, target.Connection) == false)
			throw new InvalidDataException("Invitation target is outside the current area");
		ushort partyId = targetParty?.Id ?? (actorCompanionOnly ? (ushort)0 : snapshot?.Id ?? 0);
		pending.TryGetValue(target.Connection.ConnectionId, out Pending value);
		if ((object)value != null && value.Expires <= Clock.GetUtcNow())
		{
			Retire(value);
			value = null;
		}
		bool flag = (object)value != null && value.Inviter == actor && value.Invitee == target && value.Party == partyId && value.Application == application;
		if (sentInvitations.TryGetValue((actor.Connection.ConnectionId, sequence), out var sent) &&
			(!flag || sent.Generation != value!.Generation))
			throw new InvalidDataException("Invitation request belongs to a previous relationship");
		if (pending.ContainsKey(actor.Connection.ConnectionId) || ((object)value != null && !flag))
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
		if (snapshot == null && (IsOtherGroup?.Invoke(actor.Account, actor.Character) ?? false))
			throw new InvalidDataException("Another group owns the inviter");
		Pending value2 = new Pending(actor, target, partyId, flag ? value!.Expires : Clock.GetUtcNow().AddSeconds(options.InvitationSeconds), flag ? value!.Generation : ++invitationGeneration, application);
		if (!application && snapshot != null && !actorCompanionOnly) parties.Invite(actor.Connection, target.Account, target.Character);
		pending[target.Connection.ConnectionId] = value2;
		sentInvitations[(actor.Connection.ConnectionId, sequence)] = value2;
		try
		{
			await target.Connection.Sink.SendAsync(inventory.BuildAppearance(target.Connection, character), "CN115 invitation actor identity", ct);
			if (!MayNotify(value2))
			{
				Retire(value2);
				if (Current(actor)) await Send(actor.Connection, 1, 10, PartyInvitationCn115.Failure(options.FailureCode), ct);
				return;
			}
			await Send(target.Connection, 0, 7, body, ct);
		}
		catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			log.Write(ProtocolLogLevel.Warn, "PARTY", "Invitation retained after recipient send failure: " + ex.Message, target.Connection.ConnectionId);
			if (Current(actor)) await Send(actor.Connection, 1, 10, PartyInvitationCn115.Failure(options.FailureCode), ct);
			return;
		}
		if (!MayNotify(value2))
		{
			Retire(value2);
			if (Current(actor)) await Send(actor.Connection, 1, 10, PartyInvitationCn115.Failure(options.FailureCode), ct);
			return;
		}
		await Send(actor.Connection, 1, 10, new byte[1] { 1 }, ct);
	}

	private async Task Answer(Endpoint actor, PartyInvitationCn115.Reply reply, ushort sequence, byte[] identity, CancellationToken ct)
	{
		(long, ushort) key = (actor.Connection.ConnectionId, sequence);
		if (receipts.TryGetValue(key, out Receipt receipt))
		{
			if (pending.TryGetValue(actor.Connection.ConnectionId, out Pending currentInvite) && currentInvite.Generation != receipt.Generation) throw new InvalidDataException("Answer belongs to an earlier invitation");
			if (receipt.Actor != actor || !((ReadOnlySpan<byte>)receipt.Identity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)identity))
			{
				throw new InvalidDataException("Invitation answer key reused");
			}
			if (receipt.ActorSeat != null)
			{
				var joined = JoinedRoster(receipt);
				await publish.PublishAsync(joined, ct);
				if (Current(actor)) JoinedRoster(receipt);
			}
			await PublishDeclineReplayAsync(receipt, ct);
			if (Current(actor)) await Send(actor.Connection, 1, 11, PartyInvitationCn115.Acknowledge(reply.Target), ct);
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
		if (reply.Decision == 0 &&
			(IsOtherGroup?.Invoke(actor.Account, actor.Character) ?? false) &&
			ReleasePreviousOtherGroup != null &&
			Cn110CharacterBulk.InTown(actor.Connection) &&
			(HasReleasablePreviousOtherGroup?.Invoke(actor.Connection) ?? true))
		{
			await ReleasePreviousOtherGroup(actor.Connection, sequence, identity, ct);
			if (!Current(actor) || !Current(invite.Inviter))
			{
				return;
			}
		}
		if (reply.Decision == 0 && (IsOtherGroup?.Invoke(actor.Account, actor.Character) ?? false))
		{
			throw new InvalidDataException("Another group owns this applicant");
		}
		Cn115PartyDirectory.Snapshot snapshot2 = null;
		if (reply.Decision == 0)
		{
			if ((!invite.Application && IsVisiblePeer?.Invoke(invite.Inviter.Connection, actor.Connection) == false) ||
				(invite.Party == 0 && IsOtherGroup?.Invoke(invite.Inviter.Account, invite.Inviter.Character) == true))
				throw new InvalidDataException("Direct inviter is no longer available");
			if (invite.Application && IsOtherGroup?.Invoke(invite.Inviter.Account, invite.Inviter.Character) == true)
				throw new InvalidDataException("Applicant is now in another group");
			if (invite.Party != 0 && publish.SpecialAdmissionTown != null)
			{
				Endpoint leaderEp = invite.Application ? actor : invite.Inviter;
				Endpoint joinerEp = invite.Application ? invite.Inviter : actor;
				Cn115PartyDirectory.Snapshot? targetGroup = parties.Find(leaderEp.Connection);
				if (targetGroup != null && targetGroup.Id == invite.Party && targetGroup.Options.Mode != 0 && targetGroup.Options.Selection != 0)
				{
					CharacterRecord joinerChar = characters.Find(joinerEp.Account, joinerEp.Character)
						?? throw new InvalidDataException("Missing party joiner");
					string? joinerRefusal = publish.SpecialAdmissionTown.AdmissionRefusal(
						joinerEp.Connection, joinerChar, targetGroup.Options.Capacity, targetGroup.Options.Selection);
					if (joinerRefusal != null)
					{
						Retire(invite);
						await Cn115RaidRecruitment.Send(actor.Connection, 0, 488, Cn110RaidWave3.Notice(joinerRefusal), ct);
						throw new InvalidDataException(joinerRefusal);
					}
				}
			}
			Endpoint joiner = invite.Application ? invite.Inviter : actor;
			await RetireCompanionTownPartyIfPresentAsync(joiner, ct);
			if (invite.Party == 0)
			{
				await RetireCompanionTownPartyIfPresentAsync(invite.Inviter, ct);
			}
			if (publish.TownPresence != null)
			{
				await publish.TownPresence.ReconcileAsync(ct);
			}
			snapshot2 = invite.Application ? parties.ApproveApplication(actor.Connection, invite.Inviter.Connection, invite.Party) : invite.Party == 0
				? parties.FormOrdinaryPair(invite.Inviter.Connection, actor.Connection, Cn110DirectPartyInvitations.Recruitment(options.InfoHex))
				: parties.Accept(actor.Connection, invite.Party);
			actor.Connection.CompanionTownPartySuspended = false;
			invite.Inviter.Connection.CompanionTownPartySuspended = false;
		}
		Retire(invite);
		var result = new Receipt(actor, invite.Inviter, snapshot2?.Id ?? invite.Party, identity.ToArray(), invite.Generation,
			snapshot2?.Members.Single(m => m.Connection == actor.Connection),
			snapshot2?.Members.Single(m => m.Connection == invite.Inviter.Connection),
			snapshot2 == null ? new Cn110PartyDeclineReplayR88(PartyInvitationCn115.Decline(checked((ushort)actor.Character), reply.Decision)) : null);
		receipts.Add(key, result);
		if ((object)snapshot2 != null)
		{
			await publish.PublishAsync(snapshot2, ct);
			if (Current(actor)) JoinedRoster(result);
			if (publish.NativeFriends != null)
			{
				if (Current(actor)) await publish.NativeFriends.SyncAsync(actor.Connection, ct, force: true);
				if (Current(invite.Inviter)) await publish.NativeFriends.SyncAsync(invite.Inviter.Connection, ct, force: true);
			}
		}
		else
		{
			await PublishDeclineReplayAsync(result, ct);
		}
		if (Current(actor)) await Send(actor.Connection, 1, 11, PartyInvitationCn115.Acknowledge(reply.Target), ct);
	}

	private Cn115PartyDirectory.Snapshot JoinedRoster(Receipt receipt)
	{
		var roster = parties.Find(receipt.Actor.Connection);
		if (roster == null || roster.Id != receipt.Party || !Current(receipt.Inviter) ||
			!roster.Members.Any(m => ReferenceEquals(m, receipt.ActorSeat)) ||
			!roster.Members.Any(m => ReferenceEquals(m, receipt.InviterSeat)))
			throw new InvalidDataException("Invitation answer belongs to a departed roster");
		return roster;
	}

	private static bool IsRetirableCompanionTownParty(Cn115PartyDirectory.Snapshot? party) =>
		party != null && party.RunId == null && !party.Closing && party.Options is { Mode: 0 } && Cn115PartyDirectory.IsCompanionOnlyParty(party);

	private async Task RetireCompanionTownPartyIfPresentAsync(Endpoint ep, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot? companionOnly = parties.Find(ep.Connection);
		if (companionOnly == null || !IsRetirableCompanionTownParty(companionOnly))
		{
			return;
		}
		parties.Leave(ep.Connection);
		ep.Connection.CompanionTownPartySuspended = false;
		if (Current(ep) && ep.Connection.Cn115KeyMaterial is { Length: 334 } keyMaterial)
		{
			byte[] disband = new byte[16];
			PartyCn115.EncodeDisband(companionOnly.Id, companionOnly.Server, companionOnly.Channel).CopyTo(disband, 0);
			await ep.Connection.Sink.SendAsync(GamePacketCn115.Seal(0, 9, Cn115PacketCipher.Transform(keyMaterial, 9, disband, encrypt: true)), "CN115 retire companion town party before human party join", ct);
			await publish.ReconcilePartyInfoListAsync(ct);
		}
		log.Write(ProtocolLogLevel.Info, "AI-PARTY", $"Retired companion-only town party party={companionOnly.Id} before human party join actor={ep.Character}", ep.Connection.ConnectionId);
	}

	private bool MayNotify(Pending invite)
	{
		if (!pending.TryGetValue(invite.Invitee.Connection.ConnectionId, out var active) ||
			active.Generation != invite.Generation || invite.Expires <= Clock.GetUtcNow() ||
			!Current(invite.Inviter) || !Current(invite.Invitee)) return false;
		var leader = invite.Application ? invite.Invitee : invite.Inviter;
		var joiner = invite.Application ? invite.Inviter : invite.Invitee;
		var group = parties.Find(leader.Connection);
		var joinerGroup = parties.Find(joiner.Connection);
		bool joinerFree = joinerGroup == null || IsRetirableCompanionTownParty(joinerGroup);
		int groupCount = group == null ? 0 : (IsRetirableCompanionTownParty(group) ? Cn115PartyDirectory.HumanMemberCount(group) : group.Members.Length);
		bool joinerBlockedByOtherGroup = IsOtherGroup?.Invoke(joiner.Account, joiner.Character) == true &&
			(!Cn110CharacterBulk.InTown(joiner.Connection) || HasReleasablePreviousOtherGroup?.Invoke(joiner.Connection) != true);
		return joinerFree && !joinerBlockedByOtherGroup &&
			(invite.Party == 0 ? (group == null || IsRetirableCompanionTownParty(group)) && IsOtherGroup?.Invoke(leader.Account, leader.Character) != true :
				group != null && group.Id == invite.Party && group.Leader == leader.Character &&
				group.RunId == null && !group.Closing && groupCount < group.Options.Capacity) &&
			(invite.Application || IsVisiblePeer?.Invoke(leader.Connection, joiner.Connection) != false);
	}

	private void Retire(Pending invitation)
	{
		if (!pending.TryGetValue(invitation.Invitee.Connection.ConnectionId, out var current) || current.Generation != invitation.Generation) return;
		pending.Remove(invitation.Invitee.Connection.ConnectionId);
		if (!invitation.Application) parties.RevokeInvite(invitation.Party, invitation.Invitee.Account, invitation.Invitee.Character);
	}

	private static bool Current(Endpoint endpoint)
	{
		if (endpoint.Connection.Session.Owns(endpoint.Identity) && Eligible(endpoint.Connection) && endpoint.Connection.Session.AccountId == endpoint.Account && endpoint.Connection.Session.SelectedCharacterId == endpoint.Character && endpoint.Connection.Cn115ServerNo == endpoint.Server)
		{
			return endpoint.Connection.Cn115ChannelNo == endpoint.Channel;
		}
		return false;
	}

	private static bool Eligible(GameConnectionState c)
	{
		if (!c.Disconnected.IsCancellationRequested && !c.StreamBroken)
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
