#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;
using Scope = DNF115CN.Game.Protocol.Cn115RaidLinks.Scope;
using Peer = DNF115CN.Game.Protocol.Cn115RaidLinks.Peer;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
	private sealed record CombatSeat(long Account, long Character, byte Seat, byte DirectoryParty);
	private sealed record CombatRoster(Guid Lobby, string? Run, CombatSeat[] Slots);
	private readonly Dictionary<Scope, CombatRoster> combatRosters = new();
	private Cn115RaidLinks? combatLinks;

	public IGameMessageHandler AttachCombatLinks(Cn115RaidLinks links, IGameMessageHandler ordinary)
	{
		if (combatLinks != null || ordinary.Category != 1 || ordinary.OpCode != 2116)
			throw new InvalidOperationException("Invalid raid relay setup");
		combatLinks = links;
		return new CombatLinkHandler(this, ordinary);
	}

	private sealed class CombatLinkHandler(Cn115RaidPreparation owner, IGameMessageHandler ordinary) : IGameMessageHandler
	{
		public byte Category => 1;
		public ushort OpCode => 2116;

		public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
		{
			if (!await owner.ReportCombatLinkAsync(c, frame, ct))
				await ordinary.HandleAsync(c, frame, ct);
		}
	}

	// The directory owns connections. An AI slot or an unbound member may
	// occupy a position in N9 but cannot participate in UDP path confirmation.
	private static Dictionary<Peer, Cn115RaidDirectory.Member> ActivePeers(
		Cn115RaidDirectory.Snapshot raid, CombatRoster roster)
	{
		var result = new Dictionary<Peer, Cn115RaidDirectory.Member>();
		foreach (var slot in roster.Slots)
		{
			var member = raid.Members.FirstOrDefault(m => m.Account == slot.Account && m.Character == slot.Character);
			if (member == null || member.Party != slot.DirectoryParty || !Current(member)) continue;
			result.Add(new Peer(slot.Seat, checked((ushort)slot.Character), member.Connection!), member);
		}
		return result;
	}

	private async Task<bool> SendRaidPartyNetworkPreludeAsync(
		IReadOnlyList<Cn115RaidDirectory.Member> squad,
		Cn115RaidDirectory.Member recipient,
		uint raidKey,
		string tag,
		CancellationToken ct,
		bool sendAppearances = true,
		byte? party = null,
		IReadOnlyDictionary<long, byte>? wireSeats = null)
	{
		if (recipient.Connection == null || !Current(recipient)) return false;
		if (combatLinks == null) return true;
		var raid = raids.Find(raidKey);
		if (raid == null || squad.Count is < 1 or > 8) return false;
		var scope = new Scope(raidKey, party ?? (recipient.Party == 0 ? (byte)1 : recipient.Party));
		// Most N9 encoders use the index of the ordered squad. Inae preserves
		// raid seats and Nabel may have gaps where a player is disconnected.
		var slots = new List<CombatSeat>();
		for (int i = 0; i < squad.Count; i++)
		{
			var m = squad[i];
			var bound = raid.Members.FirstOrDefault(x => x.Account == m.Account && x.Character == m.Character);
			if (bound == null || m.Character is <= 0 or >= ushort.MaxValue) continue;
			if (m.Connection != null && m.Connection != bound.Connection) return false;
			slots.Add(new(m.Account, m.Character, wireSeats?[m.Character] ?? (byte)i, bound.Party));
		}
		var roster = new CombatRoster(raid.LobbyR171, raid.RunId, slots.ToArray());
		var peers = ActivePeers(raid, roster);
		if (!peers.Values.Any(m => m.Connection == recipient.Connection)) return false;
		if (combatRosters.TryGetValue(scope, out var old) && (old.Lobby != roster.Lobby || old.Run != roster.Run))
			combatLinks.Remove(scope);
		combatLinks.Bind(scope, peers.Keys.ToArray());
		combatRosters[scope] = roster;
		return await PublishCombatLinksAsync(scope, peers, recipient.Connection!, tag, sendAppearances, ct);
	}

	private async Task<bool> PublishCombatLinksAsync(Scope scope, Dictionary<Peer, Cn115RaidDirectory.Member> peers,
		GameConnectionState recipient, string tag, bool sendAppearances, CancellationToken ct)
	{
		if (peers.Count < 2) return true;
		var own = peers.Single(x => x.Value.Connection == recipient);
		if (!Current(own.Value)) return false;
		try
		{
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, recipient.Disconnected);
			timeout.CancelAfter(TimeSpan.FromSeconds(3));
			byte[]? endpoints = combatLinks!.Endpoints(scope, own.Key);
			if (endpoints == null)
			{
				// A failed mesh must be retried with its N9 delivery, not as a
				// successful reconnect by the one-second scheduler.
				combatLinks.Remove(scope);
				combatRosters.Remove(scope);
				return false;
			}
			foreach (var peer in peers.Values)
			{
				if (peer.Connection == recipient) continue;
				if (!Current(peer) || !Current(own.Value)) return false;
				if (sendAppearances)
					await recipient.SendTownPeerAsync(projection.CombatPartyIdentity(recipient, peer),
						"CN115 combat squad identity", timeout.Token);
				if (projection.CombatPartyStats(recipient, peer) is { } stats)
					await recipient.SendTownPeerAsync(stats, "CN115 combat squad stats", timeout.Token);
			}
			if (!peers.Values.All(Current)) return false;
			await Cn115PartyCreateHandler.Send(recipient, 0, PartyCn115.UserUdpIpPort, endpoints, timeout.Token);
			combatLinks.Published(scope, own.Key);
			return true;
		}
		catch (Exception ex) when (ex is IOException or InvalidDataException or SocketException or ObjectDisposedException
			or ArgumentException or OverflowException or System.Data.Common.DbException ||
			(ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", $"{tag} squad network deferred: {ex.GetType().Name}", recipient.ConnectionId);
			return false;
		}
	}

	private async Task<bool> ReportCombatLinkAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		var raid = raids.Find(c);
		if (raid == null || combatLinks == null) return false;
		if (frame.Length != 29 || c.Cn115KeyMaterial is not { Length: 334 } keys) return false;
		foreach (var (scope, roster) in combatRosters)
		{
			if (scope.Raid != raid.Key || roster.Lobby != raid.LobbyR171 || roster.Run != raid.RunId) continue;
			var peers = ActivePeers(raid, roster);
			var sender = peers.FirstOrDefault(x => x.Value.Connection == c);
			if (sender.Value == null) continue;
			byte[] report;
			try { report = Cn115PacketCipher.Transform(keys, 2116, frame.Span.Slice(13), false); }
			catch (ArgumentException) { return true; }
			if (peers.Count < 2) return true;
			var ready = combatLinks.Report(scope, sender.Key, report);
			if (ready == null) return true;
			bool delivered = false;
			try
			{
				if (ready.Count != peers.Count || !ready.Keys.All(peers.ContainsKey)) return true;
				foreach (var (peer, body) in ready)
				{
					if (!peers.Values.All(Current)) return true;
					using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, peer.Connection.Disconnected);
					timeout.CancelAfter(TimeSpan.FromSeconds(3));
					if (!await TrySend(peer.Connection, 0, 2373, body, timeout.Token)) return true;
				}
				delivered = true;
			}
			catch (Exception ex) when (ex is SocketException or ObjectDisposedException ||
				(ex is OperationCanceledException && !ct.IsCancellationRequested))
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Combat link confirmation deferred", c.ConnectionId);
			}
			finally
			{
				if (!delivered) combatLinks.RetryConfirmation(scope);
			}
			return true;
		}
		return false;
	}

	private async Task RefreshCombatLinksAsync(CancellationToken ct)
	{
		if (combatLinks == null) return;
		foreach (var (scope, roster) in combatRosters.ToArray())
		{
			var raid = raids.Find(scope.Raid);
			if (raid == null || raid.LobbyR171 != roster.Lobby || raid.RunId != roster.Run)
			{
				combatLinks.Remove(scope);
				combatRosters.Remove(scope);
				continue;
			}
			var peers = ActivePeers(raid, roster);
			combatLinks.Bind(scope, peers.Keys.ToArray());
			// N9 may already have been acknowledged by the other members. A new
			// TCP selection rotates the entire mesh, including the old members' N11.
			foreach (var peer in peers.Keys)
				if (combatLinks.NeedsEndpoints(scope, peer))
					await PublishCombatLinksAsync(scope, peers, peer.Connection, "Reconnect", true, ct);
		}
	}

	internal static byte ResolveRaidSquadLeaderSeat(IReadOnlyList<Cn115RaidDirectory.Member> squad, long raidLeaderCharacter)
	{
		for (int i = 0; i < squad.Count; i++)
		{
			if (squad[i].Character == raidLeaderCharacter)
			{
				return checked((byte)i);
			}
		}
		return 0;
	}

	internal static long ResolveRaidSquadLeader(Cn115RaidDirectory.Snapshot group, byte party)
	{
		return ResolveDiregiePartyLeader(group, null, party);
	}

	internal static long ResolveDiregiePartyLeader(Cn115RaidDirectory.Snapshot? raid, ModernRaidRun? run, byte party)
	{
		byte normalized = party == 0 ? (byte)1 : party;
		long raidLeader = run?.Leader ?? raid?.Leader ?? 0;
		if (run != null)
		{
			ModernRaidRun.Member[] members = run.ActiveMembers
				.Where(m => (m.Party == 0 ? (byte)1 : m.Party) == normalized)
				.OrderBy(m => m.Seat)
				.ToArray();
			if (members.Length > 0)
			{
				if (members.Any(m => m.Character == raidLeader))
				{
					return raidLeader;
				}
				return members[0].Character;
			}
		}
		if (raid != null)
		{
			Cn115RaidDirectory.Member[] members = raid.Members
				.Where(m => (m.Party == 0 ? (byte)1 : m.Party) == normalized)
				.OrderBy(m => m.Seat)
				.ToArray();
			if (members.Length > 0)
			{
				if (members.Any(m => m.Character == raidLeader))
				{
					return raidLeader;
				}
				return members[0].Character;
			}
		}
		return raidLeader;
	}
}
