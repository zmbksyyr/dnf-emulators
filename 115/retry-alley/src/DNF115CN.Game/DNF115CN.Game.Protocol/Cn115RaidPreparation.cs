using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation(Cn115RaidDirectory raids, PvfModernRaidCatalog catalog, ModernRaidRunStore runs, Cn115RaidAdmission admission, Cn115RaidProjection projection, IProtocolLog log) : IAsyncDisposable
{
	private sealed class Consent(Cn115RaidDirectory.Snapshot roster, RaidStartVote vote)
	{
		public Cn115RaidDirectory.Snapshot Roster = roster;

		public RaidStartVote Vote = vote;

		public HashSet<long> Opened = new HashSet<long>();

		public Dictionary<long, byte[]> Published = new Dictionary<long, byte[]>();

		public bool Committed;
	}

	private sealed class Delivery
	{
		public Cn115RaidMapOrderDelivery MapOrders = new Cn115RaidMapOrderDelivery();

		public bool Countdown;

		public byte[] Roster = Array.Empty<byte>();

		public byte[] State = Array.Empty<byte>();

		public byte[] Result = Array.Empty<byte>();

		public bool MovieSkip;

		public bool RewardInventory;

		public bool CardsTown;

		public bool Cards;

		public bool FailureWaiting;

		public int MistCardCursor;

		public bool AuctionPreview;

		public bool AuctionMembers;

		public bool AuctionComplete;

		public int AuctionBase;

		public int AuctionStarted = -1;

		public long AuctionRevision = -1L;

		public long AuctionWalletRevision = -1L;

		public RaidAuction.Stage? AuctionState;

		public int? Potions;

		public string? DungeonPotionEntry;

		public Dictionary<string, int>? Symbols;

		public Dictionary<(int, int), int> Timers = new Dictionary<(int, int), int>();

		public IReadOnlyDictionary<int, BakalWorldCn115.Monster>? Monsters;

		public byte[] Parties = Array.Empty<byte>();

		public byte[] BuffStock = Array.Empty<byte>();

		public byte[] MistMembers = Array.Empty<byte>();

		public byte[] MistChoices = Array.Empty<byte>();

		public DateTimeOffset? MistDeadline;

		public MistBoardDelivery? MistBoard;

		public long? MistBeastPulseSerial;

		public long MistBeastPulseStarted;

		public long? BuffCastSerial;

		public Dictionary<int, bool> Availability = new Dictionary<int, bool>();

		public NabelDelivery? Nabel;

		public byte[]? InaeLocations;

		public byte[]? InaeObjects;

		public DateTimeOffset? InaeDeadline;

		public byte[]? InaeCoins;

		public byte[]? InaeBoard;

		public Dictionary<int, byte[]> InaeParticipants = new Dictionary<int, byte[]>();
	}

	private sealed record Receipt(byte[] Identity, uint Raid);

	private sealed record LeaveDelivery(GameConnectionState Connection, long Account, long Character, byte[] Body, uint Raid)
	{
		public bool Delivered;
	}

	private sealed class InaeMapConsent(string run, InaeCn115.MapVote request, PvfInaeCatalog.MapVote rule, DateTimeOffset deadline)
	{
		public string Run = run;

		public string Key = "inae-map-vote:" + Guid.NewGuid().ToString("N");

		public InaeCn115.MapVote Request = request;

		public PvfInaeCatalog.MapVote Rule = rule;

		public DateTimeOffset Deadline = deadline;

		public Dictionary<byte, bool?> Choices = new Dictionary<byte, bool?>();

		public Dictionary<byte, RaidBattle.Participant> Members = new Dictionary<byte, RaidBattle.Participant>();

		public Dictionary<byte, long> Serials = new Dictionary<byte, long>();

		public HashSet<byte> Opened = new HashSet<byte>();

		public Dictionary<byte, byte[]> Published = new Dictionary<byte, byte[]>();

		public HashSet<byte> Finished = new HashSet<byte>();

		public bool? Moved;
	}

	private sealed class MistBoardDelivery
	{
		public int Phase = -1;

		public int Current = -1;

		public Dictionary<int, byte> Dungeons = new Dictionary<int, byte>();
	}

	private sealed class MistCrossingDelivery(RaidBattle scene, byte continuationMask)
	{
		public RaidBattle Scene { get; } = scene;

		public byte ContinuationMask { get; } = continuationMask;

		public Dictionary<long, (long Connection, bool Left, bool Acknowledged, bool Finished)> Members { get; } = new Dictionary<long, (long, bool, bool, bool)>();
	}

	private enum NabelEntry
	{
		Requested,
		Pushed,
		Crossed
	}

	private sealed class NabelDelivery
	{
		public byte[] Locations = Array.Empty<byte>();

		public Dictionary<int, byte[]> Objects = new Dictionary<int, byte[]>();

		public byte[] Buffs = Array.Empty<byte>();

		public byte[] Parties = Array.Empty<byte>();
	}

	private Cn115QuestAdventure? adventure;

	private Func<PvfBakalNavigation.Destination, QuestAdventureProfile>? bakalScene;

	private readonly Dictionary<(string Run, byte Party, int Dungeon), RaidBattle> rooms = new Dictionary<(string, byte, int), RaidBattle>();

	private readonly Dictionary<(long Connection, ushort Opcode, ushort Sequence), (byte[] Body, RaidBattle Scene)> battleRequests = new Dictionary<(long, ushort, ushort), (byte[], RaidBattle)>();

	private readonly Dictionary<(long Connection, ushort Sequence), byte[]> campRequests = new Dictionary<(long, ushort), byte[]>();

	private readonly Dictionary<(string Run, long Character), (uint Raid, int Area)> campDeliveries = new Dictionary<(string, long), (uint, int)>();

	private readonly Dictionary<uint, Consent> votes = new Dictionary<uint, Consent>();

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private readonly Dictionary<(string, long), Delivery> delivery = new Dictionary<(string, long), Delivery>();

	private readonly Dictionary<(long Connection, long Character, ushort Sequence), Receipt> receipts = new Dictionary<(long, long, ushort), Receipt>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private readonly string process = Guid.NewGuid().ToString("N");

	private Task? loop;

	private long tick;

	public const int InaeRaid = 13;

	private Func<int, QuestAdventureProfile>? inaeScene;

	private Func<int, int, int, int, PvfInaeAdventure.Spawn>? inaeSpawn;

	private readonly HashSet<(string Run, long Character)> inaeTownEntries = new HashSet<(string, long)>();

	private readonly Dictionary<(long Connection, long Character, ushort Sequence), LeaveDelivery> modernLeaves = new Dictionary<(long, long, ushort), LeaveDelivery>();

	private readonly List<InaeMapConsent> inaeMapVotes = new List<InaeMapConsent>();

	private readonly Dictionary<(long Connection, ushort Opcode, ushort Sequence), (string Run, byte[] Body)> inaeVoteReceipts = new Dictionary<(long, ushort, ushort), (string, byte[])>();

	private const ushort StackableDungeonLimit = 1584;

	private Func<PvfModernRaidCatalog.Entry, int, QuestAdventureProfile>? mistScene;

	private readonly Dictionary<long, int> mistMenus = new Dictionary<long, int>();

	private Func<PvfModernRaidCatalog.Entry, int, int, BakalBattleCn115.Monster>? mistSpawn;

	private Func<PvfModernRaidCatalog.Entry, int, int, BakalBattleCn115.Crossing, IReadOnlyDictionary<string, int>, PvfMistRaidTravel.Destination>? mistCross;

	private readonly Dictionary<(string Run, byte Party), MistCrossingDelivery> mistCrossings = new Dictionary<(string, byte), MistCrossingDelivery>();

	private readonly Dictionary<(string Run, long Connection, ushort Sequence), (byte[] Body, RaidBattle Scene)> mistCrossRequests = new Dictionary<(string, long, ushort), (byte[], RaidBattle)>();

	private readonly Dictionary<(string Run, long Character), long?> mistRetreatAcknowledgements = new Dictionary<(string, long), long?>();

	public const int NabelRaid = 12;

	private Func<int, byte, QuestAdventureProfile>? nabelScene;

	private readonly Dictionary<(Guid Run, string Object, byte Party), long> nabelDamageLog = new Dictionary<(Guid, string, byte), long>();

	private readonly HashSet<(string Run, byte Party)> nabelParties = new HashSet<(string, byte)>();

	private readonly HashSet<(string Run, byte Party)> nabelPushFailures = new HashSet<(string, byte)>();

	private readonly Dictionary<(long Connection, ushort Sequence), (byte[] Body, uint Raid)> nabelLeaves = new Dictionary<(long, ushort), (byte[], uint)>();

	private readonly Dictionary<(string Run, long Character), RaidBattle.Participant> roomReturns = new Dictionary<(string, long), RaidBattle.Participant>();

	private readonly HashSet<(string Run, long Character)> roomReturnAcknowledgements = new HashSet<(string, long)>();

	private readonly HashSet<(string Run, long Character)> roomReturnExits = new HashSet<(string, long)>();

	public Cn115RaidAuction? Auction { get; private set; }

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; init; }

	public Cn115LegacyRaidPreparation? Legacy { get; init; }

	public TimeSpan VoteLifetime { get; init; } = TimeSpan.FromSeconds(21L);

	public Cn115PartyWireOptions InaePartyWire { get; init; } = new Cn115PartyWireOptions();

	public PvfDungeonPotionCatalog? PotionRules { get; init; }

	public Cn115PartyWireOptions MistPartyWire { get; init; } = new Cn115PartyWireOptions();

	public TimeSpan NabelHomeGrace { get; init; } = TimeSpan.FromSeconds(3L);

	public Cn115PartyWireOptions NabelPartyWire { get; init; } = new Cn115PartyWireOptions();

	public Cn115RaidAwards? Awards { get; set; }
	public Cn115P0AActivityServices? P0AActivities { get; private set; }

	public void AttachP0AActivities(Cn115P0AActivityServices activities)
	{
		P0AActivities = activities ?? throw new ArgumentNullException(nameof(activities));
		runs.P0AActivities = activities;
	}

	public Cn115PassActivities? PassActivities { get; set; }

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (Legacy?.Owns(c) ?? false)
		{
			return await Legacy.GmMoveRoomAsync(c, target, ct);
		}
		if (adventure != null)
		{
			QuestAdventureState state = c.QuestAdventure;
			if (state != null)
			{
				RaidBattle raid = state.Raid;
				if (raid != null && GmRoomTarget.PartyReady(c, raid.Members.Select((RaidBattle.Participant p) => (Connection: p.Connection, State: p.State, Account: p.Account, Character: p.Character))))
				{
					Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
					if ((object)snapshot == null)
					{
						return false;
					}
					ModernRaidRun run = OwnedRun(c, raid.RunId);
					int generation = state.RoomGeneration;
					await MoveBakal(c, snapshot, run, state, null, null, ct, target);
					return state.Room == target.Room && state.RoomGeneration != generation;
				}
			}
		}
		return false;
	}

	public void AttachAuction(PvfRaidRewardsCatalog table, PvfRaidAuctionRules prices, SqliteInventoryStore inventory, Cn115ContentRewards rewards)
	{
		Auction = new Cn115RaidAuction(catalog, table, prices, runs, inventory, Awards ?? throw new InvalidOperationException("Attach cards before auction"), rewards);
	}

	public async Task HandleBidAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Legacy?.Owns(c) ?? false)
		{
			await Legacy.HandleBidAsync(c, frame, ct);
			return;
		}
		byte[] cn115KeyMaterial = default(byte[]);
		int num;
		if (Auction != null && frame.Length == 29)
		{
			cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && c.QuestAdventure == null)
			{
				num = (c.Disconnected.IsCancellationRequested ? 1 : 0);
				goto IL_0109;
			}
		}
		num = 1;
		goto IL_0109;
		IL_0109:
		bool flag = (byte)num != 0;
		string id = default(string);
		bool flag2;
		byte bidRaid = 0;
		if (!flag)
		{
			Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
			if ((object)snapshot != null)
			{
				id = snapshot.RunId;
				if (id != null)
				{
					RaidCommandCn115.CreateRequest options = snapshot.Options;
					if ((object)options != null)
					{
						byte raid = options.Raid;
						if (raid == 8 || raid == 13 || (raid == 11 && snapshot.Members.Length == 1))
						{
							bidRaid = raid;
							flag2 = true;
							goto IL_0164;
						}
					}
				}
			}
			flag2 = false;
			goto IL_0164;
		}
		goto IL_016b;
		IL_016b:
		if (flag || !delivery.TryGetValue((id, c.ConnectionId), out Delivery sent) || !sent.Cards || !sent.AuctionPreview)
		{
			return;
		}
		try
		{
			OwnedRun(c, id, bidRaid);
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 1902, frame.Span.Slice(13), encrypt: false);
			RaidAuctionCn115.Request request = RaidAuctionCn115.ParseBid(array);
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			string requestKey = $"bid:{process}:{c.ConnectionId}:{owner.Character}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if (!Auction.Bid(owner, c.ConnectionId, id, requestKey, array[..5], request.Quick, request.Amount, Clock.GetUtcNow()))
			{
				await TrySend(c, 1, 1902, projection.AuctionFailure(), ct);
			}
			sent.AuctionRevision = -1L;
			await PublishResult(runs.Find(owner, id, Clock.GetUtcNow()), ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is DbException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "C1902 rejected: " + ex.Message, c.ConnectionId);
			await TrySend(c, 1, 1902, projection.AuctionFailure(), ct);
		}
		return;
		IL_0164:
		flag = !flag2;
		goto IL_016b;
	}

	private ModernRaidRun AdvanceAuction(ModernRaidRun run)
	{
		if (Auction == null || !run.HasAuction || run.State != ModernRaidRun.RunState.Result || (run.Auction == null && !run.MovieElapsed(Clock.GetUtcNow()) && run.Members.Any((ModernRaidRun.Member m) => !m.Expired && !run.MovieFinished.Contains(m.Character))))
		{
			return run;
		}
		ModernRaidRun.Member member = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		string text = run.Id.ToString("N");
		if (run.Auction == null && !Auction.Open(actor, text, Clock.GetUtcNow(), Random.Shared))
		{
			return run;
		}
		Auction.Advance(actor, text, Clock.GetUtcNow());
		return runs.Find(actor, text, Clock.GetUtcNow());
	}

	private async Task PublishAuction(ModernRaidRun run, CancellationToken ct)
	{
		if (Auction == null)
		{
			return;
		}
		RaidAuction auction = run.Auction;
		if (auction == null || run.State != ModernRaidRun.RunState.Result)
		{
			return;
		}
		string id = run.Id.ToString("N");
		sbyte phase = checked((sbyte)run.PhaseIndex);
		Cn115RaidDirectory.Snapshot snapshot = raids.SynchronizeRun(run);
		foreach (Cn115RaidDirectory.Member item in snapshot.Members.Where(Current))
		{
			GameConnectionState c = item.Connection;
			if (!run.Owns(item.Account, item.Character, c.ConnectionId) || !delivery.TryGetValue((id, c.ConnectionId), out Delivery sent) || !sent.Cards || sent.AuctionComplete || !(await PublishAuctionModel(run, c, sent, ct)) || auction.State == RaidAuction.Stage.Preview)
			{
				continue;
			}
			bool flag;
			if (auction.State == RaidAuction.Stage.Ready)
			{
				flag = sent.AuctionState != auction.State;
				if (flag)
				{
					flag = await TrySend(c, 0, 574, RaidCommandCn115.EncodeState(8, phase), ct);
				}
				if (flag)
				{
					sent.AuctionState = auction.State;
				}
				continue;
			}
			RaidAuction.Stage state = auction.State;
			flag = (uint)(state - 9) <= 1u;
			if (flag && auction.Index >= sent.AuctionBase)
			{
				if (sent.AuctionStarted != auction.Index)
				{
					if (sent.AuctionStarted + 1 != auction.Index)
					{
						sent.AuctionPreview = false;
						continue;
					}
					if (!(await TrySend(c, 0, 574, RaidCommandCn115.EncodeState(9, phase), ct)))
					{
						continue;
					}
					if (!(await TrySend(c, 0, 2059, projection.AuctionStart(auction.Current, Auction.Minimum), ct)))
					{
						sent.AuctionPreview = false;
						continue;
					}
					sent.AuctionStarted = auction.Index;
					sent.AuctionState = RaidAuction.Stage.Bidding;
				}
				if (sent.AuctionRevision != auction.Revision)
				{
					if (sent.AuctionWalletRevision != auction.Revision)
					{
						try
						{
							await projection.RewardInventory(c, ct);
							sent.AuctionWalletRevision = auction.Revision;
						}
						catch (IOException ex)
						{
							log.Write(ProtocolLogLevel.Warn, "RAID", "Auction balance delivery retained: " + ex.Message, c.ConnectionId);
							continue;
						}
					}
					if (!(await TrySend(c, 1, 1902, projection.AuctionUpdate(run, sent.AuctionBase, Clock.GetUtcNow()), ct)))
					{
						continue;
					}
					sent.AuctionRevision = auction.Revision;
				}
			}
			state = auction.State;
			flag = (uint)(state - 10) <= 1u;
			if (flag && sent.AuctionState != auction.State)
			{
				flag = !run.IsInae || auction.Lots.Count != 0;
				if (flag)
				{
					flag = !(await TrySend(c, 0, 574, RaidCommandCn115.EncodeState((byte)auction.State, phase), ct));
				}
				if (flag)
				{
					continue;
				}
				sent.AuctionState = auction.State;
			}
			if (auction.State == RaidAuction.Stage.Complete)
			{
				sent.AuctionComplete = true;
			}
			sent = null;
		}
		if (auction.State != RaidAuction.Stage.Complete || !run.Members.All((ModernRaidRun.Member m) => m.Expired || (m.Connection > 0 && delivery.TryGetValue((id, m.Connection), out Delivery value) && value.AuctionComplete)))
		{
			return;
		}
		ModernRaidRun.Member member = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		if ((object)runs.Execute(actor, id, "auction-delivered", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(ModernRaidRun next)
		{
			foreach (long participant in next.Participants)
			{
				next.Acknowledge(participant);
			}
			next.FinishResultDelivery();
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		run = runs.Find(actor, id, Clock.GetUtcNow());
		if (!run.Closed)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot recruitment = raids.ReturnToRecruitment(run);
		active.Remove(id);
		(string, long)[] array = delivery.Keys.Where<(string, long)>(((string, long) k) => k.Item1 == id).ToArray();
		foreach ((string, long) key in array)
		{
			delivery.Remove(key);
		}
		if ((object)recruitment == null)
		{
			return;
		}
		foreach (Cn115RaidDirectory.Member item2 in recruitment.Members.Where(Current))
		{
			await TrySend(item2.Connection, 0, 578, RaidRosterCn115.EncodeFull(projection.Record(recruitment)), ct);
		}
	}

	private async Task<bool> PublishAuctionModel(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		RaidAuction auction = run.Auction;
		if (auction == null)
		{
			return false;
		}
		if (!sent.AuctionMembers)
		{
			if (!(await TrySend(c, 0, 2061, projection.AuctionMembers(run), ct)))
			{
				return false;
			}
			sent.AuctionMembers = true;
		}
		if (!sent.AuctionPreview)
		{
			int first = auction.Index + ((auction.State == RaidAuction.Stage.Settled) ? 1 : 0);
			if (!(await TrySend(c, 0, 2060, run.RaidId == 11 ? projection.MistAuctionPreview(auction, first) : projection.AuctionPreview(auction, first), ct)))
			{
				return false;
			}
			sent.AuctionPreview = true;
			sent.AuctionBase = first;
			sent.AuctionStarted = first - 1;
			sent.AuctionState = null;
			sent.AuctionRevision = -1L;
		}
		return true;
	}

	public void AttachAdventure(Cn115QuestAdventure engine, Func<PvfBakalNavigation.Destination, QuestAdventureProfile> scene)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Raid adventure already attached");
		}
		adventure = engine;
		bakalScene = scene;
		engine.Raids = this;
	}

	private ModernRaidRun OwnedRun(GameConnectionState c, string id, byte? bidRaid = null)
	{
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		ModernRaidRun modernRaidRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (modernRaidRun == null || !modernRaidRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId) || modernRaidRun.Closed)
		{
			throw new InvalidDataException("No owned active raid run");
		}
		// Only the auction route supplies the directory raid ID. Gameplay routes stay Bakal/Inae-only.
		if (bidRaid.HasValue && bidRaid.Value != modernRaidRun.RaidId)
		{
			throw new InvalidDataException("Auction directory differs from owned raid");
		}
		if (modernRaidRun.RaidId != 8 && !modernRaidRun.IsInae &&
			!(bidRaid == 11 && Cn115RaidAuction.CanRunSoloMistAuction(modernRaidRun)))
		{
			throw new InvalidDataException("No owned active Bakal run");
		}
		return modernRaidRun;
	}

	private Cn115RaidDirectory.Member[] OwnedParty(Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, long actor)
	{
		ModernRaidRun.Member member = run.ActiveMembers.SingleOrDefault((ModernRaidRun.Member m) => m.Character == actor);
		if ((object)member == null || member.Party == 0)
		{
			throw new InvalidDataException("No assigned raid party");
		}
		ModernRaidRun.Member[] array = (from m in run.ActiveMembers
			where m.Party == member.Party
			orderby m.Seat
			select m).ToArray();
		if (array[0].Character != actor)
		{
			throw new InvalidDataException("Only the owned party leader can move the party");
		}
		Cn115RaidDirectory.Member[] array2 = array.Select((ModernRaidRun.Member m) => raid.Members.Single((Cn115RaidDirectory.Member r) => r.Account == m.Account && r.Character == m.Character)with
		{
			Party = m.Party
		}).ToArray();
		if (array2.Any((Cn115RaidDirectory.Member m) => !Current(m) || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			throw new InvalidDataException("Raid movement requires the complete connected party");
		}
		return array2;
	}

	private static bool RoomCleared(QuestAdventureState state)
	{
		if (state.CurrentRoom.Map.Records.All((byte[] r) => state.CurrentRoom.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))) || state.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))
		{
			return state.Raid.Actors.All((RaidBattle.Actor a) => a.Room != state.Room || a.Defeated);
		}
		return false;
	}

	private static byte[] Placement(QuestAdventureRoom room, int x, int y, int width, int height)
	{
		byte[] array = room.Map.Prefix.AsSpan(13, 18).ToArray();
		checked
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), (ushort)x);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(8), (ushort)y);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(12), (ushort)width);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(14), (ushort)height);
			return array;
		}
	}

	public async Task HandleBakalAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		await HandleBattleRequestAsync(c, opcode, frame, ct);
	}

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		bool flag = Legacy != null;
		if (flag)
		{
			flag = await Legacy.HandleBattleRequestAsync(c, opcode, frame, ct);
		}
		if (flag)
		{
			return true;
		}
		if (await HandleJudgmentBattleAsync(c, opcode, frame, ct)) return true;
		if (await HandleMistBattleAsync(c, opcode, frame, ct))
		{
			return true;
		}
		Cn115RaidDirectory.Snapshot raid = raids.Find(c);
		if ((object)raid != null)
		{
			string runId = raid.RunId;
			if (runId != null)
			{
				RaidCommandCn115.CreateRequest options = raid.Options;
				if ((object)options != null && options.Raid == 13)
				{
					byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
					{
						return await HandleInaeAsync(c, raid, runId, opcode, frame, cn115KeyMaterial, ct);
					}
				}
			}
		}
		if ((object)raid != null)
		{
			string runId2 = raid.RunId;
			if (runId2 != null)
			{
				RaidCommandCn115.CreateRequest options = raid.Options;
				if ((object)options != null && options.Raid == 12)
				{
					byte[] cn115KeyMaterial2 = c.Cn115KeyMaterial;
					if (cn115KeyMaterial2 != null && cn115KeyMaterial2.Length == 334)
					{
						return await HandleNabelAsync(c, raid, runId2, opcode, frame, cn115KeyMaterial2, ct);
					}
				}
			}
		}
		string id = raid?.RunId;
		if (id != null && raid.Options.Raid == 8)
		{
			byte[] keys = c.Cn115KeyMaterial;
			if (keys != null && keys.Length == 334)
			{
				switch (opcode)
				{
				case 654:
				case 2062:
				case 2070:
				case 2074:
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				bool flag2 = flag;
				if (!flag2 && c.QuestAdventure?.Raid == null)
				{
					ushort num = opcode;
					return ((uint)(num - 15) <= 1u || num == 46 || (uint)(num - 69) <= 3u) ? true : false;
				}
				flag = !flag2;
				if (flag)
				{
					bool flag3;
					switch (opcode)
					{
					case 37:
					case 39:
					case 42:
					case 45:
					case 72:
						flag3 = true;
						break;
					default:
						flag3 = false;
						break;
					}
					flag = !flag3;
				}
				if (flag)
				{
					return true;
				}
				try
				{
					if (adventure == null || bakalScene == null || OperationGate == null || frame.Length < 13)
					{
						throw new InvalidDataException("Raid room adapter unavailable");
					}
					ModernRaidRun modernRaidRun = OwnedRun(c, id);
					if (modernRaidRun.State == ModernRaidRun.RunState.Fighting && Clock.GetUtcNow() > modernRaidRun.RuntimePhase.Now)
					{
						await Advance(id, new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), ct);
						modernRaidRun = OwnedRun(c, id);
					}
					if (roomReturns.ContainsKey((id, c.Session.SelectedCharacterId.Value)))
					{
						await RetryRooms(ct);
						return true;
					}
					if (modernRaidRun.State != ModernRaidRun.RunState.Fighting)
					{
						return true;
					}
					if (opcode == 42 && frame.Length == 13)
					{
						await RetreatRoom(c, raid, modernRaidRun, ct);
						return true;
					}
					byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
					if (opcode == 2074)
					{
						await MoveBakalCamp(c, raid, modernRaidRun, frame, array, ct);
						return true;
					}
					byte movingParty = modernRaidRun.ActiveMembers.Single((ModernRaidRun.Member m) => m.Character == c.Session.SelectedCharacterId).Party;
					if (modernRaidRun.ActiveMembers.Any((ModernRaidRun.Member m) => m.Party == movingParty && campDeliveries.ContainsKey((id, m.Character))))
					{
						await RetryBakalCamps(ct);
						return true;
					}
					switch (opcode)
					{
					case 72:
					{
						QuestAdventureState loaded = c.QuestAdventure;
						if (loaded != null && loaded.Loaded)
						{
							RaidBattle raid2 = loaded.Raid;
							if (raid2 != null && raid2.RunId == id && raid2.Members.Any((RaidBattle.Participant p) => p.Connection == c && p.State == loaded && p.EntrySent && p.RoomSent) && array.Length == 16 && array[0] == 1 && array[1] == 2 && array[2] == 1)
							{
								await RetreatRoom(c, raid, modernRaidRun, ct, navigation: true);
							}
						}
						return true;
					}
					case 2062:
						await CrossBakal(c, raid, modernRaidRun, frame, array, ct);
						return true;
					case 2070:
					{
						if (battleRequests.TryGetValue((c.ConnectionId, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))), out (byte[], RaidBattle) value))
						{
							if (!((ReadOnlySpan<byte>)value.Item1.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
							{
								throw new InvalidDataException("Raid room movement replay changed");
							}
							await TrySend(c, 1, opcode, new byte[1] { 1 }, ct);
							await RetryRooms(ct);
							return true;
						}
						break;
					}
					}
					QuestAdventureState state = c.QuestAdventure;
					RaidBattle battle = state?.Raid;
					if (battle == null || battle.RunId != id || !battle.Members.Any((RaidBattle.Participant m) => m.Connection == c && m.State == state && m.Character == c.Session.SelectedCharacterId))
					{
						return true;
					}
					RaidBattle.Participant participant = battle.Members.Single((RaidBattle.Participant m) => m.Connection == c);
					if (opcode == 37 && array.Length == 16)
					{
						await adventure.LoadRaidAsync(participant, ct);
						await NotifyPotionsAsync(c, ct);
						foreach (RaidBattle.Participant item in battle.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && (object)p.State.Life != null))
						{
							DungeonCharacterLife life = item.State.Life;
							await TrySend(c, 0, 32, CharacterLifeCn115.State(checked((ushort)item.Character), !life.Dead, life.X, life.Y), ct);
						}
						return true;
					}
					if (!state.Loaded)
					{
						goto IL_10a3;
					}
					DungeonCharacterLife life2 = state.Life;
					if ((object)life2 != null && life2.Dead && opcode != 2070)
					{
						goto IL_10a3;
					}
					if (opcode != 39)
					{
						goto IL_1170;
					}
					int num2 = array.Length;
					if (num2 < 88 || num2 > 512 || array.Length % 8 != 0)
					{
						goto IL_1170;
					}
					await RaidMonsterDied(c, modernRaidRun, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
					goto end_IL_05a1;
					IL_10a3:
					return true;
					IL_1170:
					if (opcode == 45 && array.Length == 128)
					{
						await MoveBakal(c, raid, modernRaidRun, state, array, null, ct);
					}
					else
					{
						switch (opcode)
						{
						case 2070:
							await MoveBakal(c, raid, modernRaidRun, state, null, BakalBattleCn115.ParseMovement(array), ct, null, (BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array));
							break;
						case 654:
						{
							BakalBattleCn115.SymbolChange change = BakalBattleCn115.ParseSymbolChange(array);
							ModernRaidRun.WorldBattle world = modernRaidRun.WorldBattles.SingleOrDefault((ModernRaidRun.WorldBattle b) => b.Party == battle.Party);
							if ((object)world == null || change.Operation != 0)
							{
								return true;
							}
							SpecialDungeonOwner owner = new SpecialDungeonOwner(participant.Account, participant.Character);
							string key = $"damage:{world.Location}:{world.Generation}:{change.Id}:{change.Value}";
							if ((object)runs.Execute(owner, id, key, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
							{
								if (!next.ReportWorldDamage(owner.Character, world.Location, world.Generation, change.Id, change.Value, Clock.GetUtcNow()))
								{
									throw new InvalidDataException("Damage report differs from the owned battle");
								}
								return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) != null)
							{
								await RetryBakalDeaths(OwnedRun(c, id), ct);
								await Publish(OwnedRun(c, id), ct);
							}
							break;
						}
						}
					}
					end_IL_05a1:;
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "RAID", $"C{opcode} battle rejected: {ex.Message}", c.ConnectionId);
					if (opcode == 2074)
					{
						await TrySend(c, 1, opcode, new byte[1], ct);
					}
				}
				return true;
			}
		}
		return false;
	}

	private async Task CrossBakal(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		BakalBattleCn115.Crossing request = BakalBattleCn115.ParseCrossing(body);
		(long, ushort, ushort) key = (c.ConnectionId, 2062, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
		if (battleRequests.TryGetValue(key, out var previous))
		{
			if (!((ReadOnlySpan<byte>)previous.Body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				throw new InvalidDataException("Raid crossing replay changed");
			}
			await TrySend(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct);
			foreach (RaidBattle.Participant item in previous.Scene.Members.Where((RaidBattle.Participant participant) => participant.Connection.QuestAdventure == participant.State && !participant.EntrySent))
			{
				await adventure.EnterRaidAsync(item, ct);
			}
			return;
		}
		long actor = c.Session.SelectedCharacterId.Value;
		Cn115RaidDirectory.Member[] group = OwnedParty(raid, run, actor);
		PvfModernRaidCatalog.Entry entry = catalog[8];
		PvfBakalTravel pvfBakalTravel = new PvfBakalTravel(entry);
		QuestAdventureState questAdventure = c.QuestAdventure;
		PvfBakalNavigation.Destination destination;
		checked
		{
			if (questAdventure != null)
			{
				RaidBattle source = questAdventure.Raid;
				if (source != null)
				{
					if (source.RunId != run.Id.ToString("N") || !RoomCleared(questAdventure) || group.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != source || !m.Connection.QuestAdventure.Loaded || (m.Connection.QuestAdventure.Life?.Dead ?? false)))
					{
						throw new InvalidDataException("Raid crossing requires the cleared owned party room");
					}
					destination = pvfBakalTravel.Cross((int)questAdventure.Profile.Id, (int)questAdventure.CurrentRoom.Map.MapId, request);
					goto IL_043a;
				}
			}
			if (c.QuestAdventure == null)
			{
				uint? questTownId = c.QuestTownId;
				if (questTownId.HasValue)
				{
					uint town = questTownId.GetValueOrDefault();
					if (!group.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure != null || m.Connection.QuestTownId != town || m.Connection.QuestTownArea != c.QuestTownArea || m.Connection.PendingReturnTownCharacterId.HasValue))
					{
						destination = pvfBakalTravel.Camp((int)town, (int)c.QuestTownArea, request);
						goto IL_043a;
					}
				}
			}
			throw new InvalidDataException("Party is not in its owned camp");
		}
		IL_043a:
		if (!run.CanEnterBakalDungeon(actor, destination.Dungeon, Clock.GetUtcNow()))
		{
			throw new InvalidDataException("Raid party is recovering or the retry group is still locked");
		}
		int x = destination.X;
		int y = destination.Y;
		QuestAdventureProfile source2 = bakalScene(destination);
		PvfBakalEncounters.Encounter valueOrDefault = entry.BakalEncounters.Encounters.GetValueOrDefault(destination.Dungeon);
		bool flag = (object)valueOrDefault != null && run.RuntimePhase.WorldMonsters.TryGetValue(valueOrDefault.Location, out string _);
		if ((object)valueOrDefault != null)
		{
			pvfBakalTravel.Encounter(destination, flag ? run.RuntimePhase.WorldMonsters[valueOrDefault.Location] : null);
			x = (flag ? valueOrDefault.BattleX : valueOrDefault.NormalX);
			y = (flag ? valueOrDefault.BattleY : valueOrDefault.NormalY);
		}
		PvfBakalEncounters.PalaceSettings palace = entry.BakalEncounters.Palace;
		bool num = destination.Dungeon == palace.Dungeon;
		bool flag2 = num && run.RuntimePhase.Symbol("is bakal first enter") != 0;
		if (num)
		{
			if (run.RuntimePhase.Symbol("bakal phase") != 0)
			{
				int dragonX = palace.DragonX;
				int dragonY = palace.DragonY;
				y = dragonY;
				x = dragonX;
			}
			else
			{
				int dragonY = palace.HumanX;
				int dragonX = palace.HumanY;
				y = dragonX;
				x = dragonY;
			}
		}
		(string, byte Party, int Dungeon) roomKey = (run.Id.ToString("N"), Party: group[0].Party, Dungeon: destination.Dungeon);
		checked
		{
			if (!rooms.TryGetValue(roomKey, out RaidBattle battle))
			{
				battle = adventure.PrepareRaid(group, source2, roomKey.Item1, roomKey.Party, (int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1);
				battle.ReturnSerial = run.Parties.Single((ModernRaidRun.PartyState partyState) => partyState.Party == battle.Party).ReturnSerial;
			}
			else if (battle.Members.Any((RaidBattle.Participant participant) => !group.Any((Cn115RaidDirectory.Member m) => m.Account == participant.Account && m.Character == participant.Character && m.Connection == participant.Connection)))
			{
				throw new InvalidDataException("Raid cached room requires reconnect reconciliation");
			}
			int target = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
			if (target < 0)
			{
				throw new InvalidDataException("Bakal selected arena is absent");
			}
			QuestAdventureRoom questAdventureRoom = battle.Profile.Rooms[target];
			int num2 = (flag2 ? Array.FindIndex(questAdventureRoom.Layers, (QuestAdventureRoom r) => r.Map.MapId == palace.IntroMap) : (-1));
			if (flag2 && num2 < 0)
			{
				throw new InvalidDataException("Missing authored Bakal intro room");
			}
			if (num2 >= 0)
			{
				questAdventureRoom = questAdventureRoom.Layers[num2];
			}
			int x2 = destination.SpawnX;
			int y2 = destination.SpawnY;
			int width = destination.Width;
			int height = destination.Height;
			if ((object)valueOrDefault != null)
			{
				if (flag)
				{
					int[] bakalStartArea = questAdventureRoom.BakalStartArea;
					if (bakalStartArea == null || bakalStartArea.Length != 4)
					{
						throw new InvalidDataException("Missing Bakal arena start area");
					}
					int num3 = bakalStartArea[0];
					int num4 = bakalStartArea[1];
					int num5 = bakalStartArea[2];
					int num6 = bakalStartArea[3];
					height = num6;
					width = num5;
					y2 = num4;
					x2 = num3;
				}
				else
				{
					int returnX = valueOrDefault.ReturnX;
					int returnY = valueOrDefault.ReturnY;
					int returnWidthX = valueOrDefault.ReturnWidthX;
					height = valueOrDefault.ReturnWidthY;
					width = returnWidthX;
					y2 = returnY;
					x2 = returnX;
				}
			}
			if (num)
			{
				int[] bakalStartArea = questAdventureRoom.BakalStartArea;
				if (bakalStartArea == null || bakalStartArea.Length != 4)
				{
					throw new InvalidDataException("Missing Bakal palace start area");
				}
				int num7 = bakalStartArea[0];
				int num8 = bakalStartArea[1];
				int num9 = bakalStartArea[2];
				int num10 = bakalStartArea[3];
				height = num10;
				width = num9;
				y2 = num8;
				x2 = num7;
			}
			byte[] placement = Placement(questAdventureRoom, x2, y2, width, height);
			RaidBattle.Actor actor2 = PrepareWorldActor(run, battle, target);
			SpecialDungeonOwner actor3 = new SpecialDungeonOwner(c.Session.AccountId.Value, actor);
			string key2 = $"cross:{process}:{c.ConnectionId}:{key.Item3}";
			if ((object)runs.Execute(actor3, roomKey.Item1, key2, body, Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (c.QuestAdventure == null && !next.PlacePartyAtTown(actor, (int)c.QuestTownId.Value, (int)c.QuestTownArea, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Raid departure camp changed");
				}
				EnterLocation(next, actor, battle, target);
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Raid crossing checkpoint conflict");
			}
			if ((object)actor2 != null)
			{
				battle.Actors.Add(actor2);
			}
			rooms[roomKey] = battle;
			Cn115QuestAdventure.BindRaid(battle, target, placement);
			foreach (RaidBattle.Participant member in battle.Members)
			{
				member.State.Layer = num2;
			}
			battleRequests.Add(key, (body, battle));
			await TrySend(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct);
			await Publish(OwnedRun(c, roomKey.Item1), ct);
			foreach (RaidBattle.Participant p in battle.Members)
			{
				try
				{
					await adventure.EnterRaidAsync(p, ct);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "RAID", "Committed crossing retained: " + ex.Message, p.Connection.ConnectionId);
				}
			}
		}
	}

	private void EnterLocation(ModernRaidRun run, long actor, RaidBattle battle, int target)
	{
		checked
		{
			if (battle.Profile.Id == catalog[8].BakalEncounters.Palace.FinaleDungeon)
			{
				if (run.BakalFinaleParty != battle.Party || !run.ActiveDungeons.Contains((int)battle.Profile.Id))
				{
					throw new InvalidDataException("Bakal finale no longer owned");
				}
				return;
			}
			StartMapCn115.Body map = battle.Profile.Rooms[target].Map;
			DateTimeOffset utcNow = Clock.GetUtcNow();
			if (!run.PlacePartyAtMap(actor, (int)battle.Profile.Id, (int)map.MapId, utcNow))
			{
				throw new InvalidDataException("Raid party location conflicts with an active battle");
			}
			int location = catalog[8].BakalNavigation.MapSlots[((int)battle.Profile.Id, (int)map.MapId)];
			if (run.RuntimePhase.WorldMonsters.ContainsKey(location) && !run.WorldBattles.Any((ModernRaidRun.WorldBattle b) => b.Location == location && b.Party == battle.Party) && !run.EnterWorldBattle(actor, location, utcNow))
			{
				throw new InvalidDataException("Raid world generation is occupied or closed");
			}
			if (run.RuntimePhase.DungeonStates.TryGetValue((int)battle.Profile.Id, out string value) && !(value != "open"))
			{
				return;
			}
			throw new InvalidDataException("Raid dungeon is not open");
		}
	}

	private RaidBattle.Actor? PrepareWorldActor(ModernRaidRun run, RaidBattle battle, int target)
	{
		PvfModernRaidCatalog.Entry entry = catalog[8];
		StartMapCn115.Body map = battle.Profile.Rooms[target].Map;
		if (battle.Profile.Id == entry.BakalEncounters.Palace.FinaleDungeon)
		{
			return null;
		}
		checked
		{
			int location = entry.BakalNavigation.MapSlots[((int)battle.Profile.Id, (int)map.MapId)];
			if (!run.RuntimePhase.WorldMonsters.TryGetValue(location, out string value))
			{
				return null;
			}
			long generation = run.RuntimePhase.Capture().WorldGenerations[location];
			PvfBakalMonsterCatalog.Monster monster = entry.BakalMonsters.Monsters[value];
			int code = monster.Index;
			int? secondIndex = monster.SecondIndex;
			if (secondIndex.HasValue)
			{
				int valueOrDefault = secondIndex.GetValueOrDefault();
				PvfBakalEncounters.PalaceSettings palace = entry.BakalEncounters.Palace;
				bool flag = run.RuntimePhase.Symbol("bakal phase") != 0;
				if (map.MapId != (flag ? palace.DragonMap : palace.HumanMap))
				{
					return null;
				}
				if (flag)
				{
					code = valueOrDefault;
				}
			}
			if (battle.Actors.Any((RaidBattle.Actor a) => a.Location == location && a.Generation == generation && a.Wire.Code == code))
			{
				return null;
			}
			PvfBakalEncounters.Encounter valueOrDefault2 = entry.BakalEncounters.Encounters.GetValueOrDefault((int)battle.Profile.Id);
			if ((object)valueOrDefault2 != null && map.MapId != valueOrDefault2.BattleMap)
			{
				return null;
			}
			if (monster.SpecificMap > 0 && monster.SpecificMap != map.MapId)
			{
				throw new InvalidDataException("Bakal monster belongs to another map");
			}
			int num = battle.Members.Max((RaidBattle.Participant p) => Math.Max(p.Connection.NextOrdinaryMonster, (int)p.Character + 1));
			if (num > 65535)
			{
				throw new InvalidDataException("Raid actor budget exhausted");
			}
			foreach (RaidBattle.Participant member in battle.Members)
			{
				member.Connection.NextOrdinaryMonster = unchecked(num + 1);
			}
			return new RaidBattle.Actor(location, generation, value, target, new BakalBattleCn115.Monster((sbyte)map.Prefix[0], (sbyte)map.Prefix[1], num, (uint)code, battle.Profile.BasisLevel, 3, monster.X, monster.Y));
		}
	}

	private async Task MoveBakal(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, QuestAdventureState state, byte[]? ordinary, BakalBattleCn115.Movement? scripted, CancellationToken ct, GmRoomTarget? gm = null, (ushort Sequence, byte[] Body)? request = null)
	{
		RaidBattle battle = state.Raid;
		Cn115RaidDirectory.Member[] source = OwnedParty(raid, run, c.Session.SelectedCharacterId.Value);
		PvfBakalEncounters.PalaceSettings palace = catalog[8].BakalEncounters.Palace;
		bool bodyShift = (object)scripted != null && state.Profile.Id == palace.Dungeon;
		if (source.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != battle || !m.Connection.QuestAdventure.Loaded || (!bodyShift && (m.Connection.QuestAdventure.Life?.Dead ?? false))))
		{
			return;
		}
		QuestAdventureRoom currentRoom = state.CurrentRoom;
		int x = ((int?)gm?.X) ?? scripted?.X ?? ordinary[0];
		int y = ((int?)gm?.Y) ?? scripted?.Y ?? ordinary[1];
		int target = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
		if (target < 0 || target == state.Room)
		{
			return;
		}
		byte[] placement;
		if ((object)scripted != null)
		{
			checked
			{
				if (bodyShift)
				{
					int num = x;
					int num2 = y;
					ushort spawnX = scripted.SpawnX;
					ushort spawnY = scripted.SpawnY;
					ushort width = scripted.Width;
					ushort height = scripted.Height;
					int dragonX = palace.DragonX;
					int dragonY = palace.DragonY;
					int spawnX2 = palace.SpawnX;
					int spawnY2 = palace.SpawnY;
					int width2 = palace.Width;
					int height2 = palace.Height;
					if (num != dragonX || num2 != dragonY || spawnX != spawnX2 || spawnY != spawnY2 || width != width2 || height != height2 || !SameArena(battle, state.Room, Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.MapId == palace.HumanMap)))
					{
						return;
					}
				}
				else
				{
					PvfBakalEncounters.Encounter encounter = catalog[8].BakalEncounters.Encounters.GetValueOrDefault((int)state.Profile.Id);
					if ((object)encounter == null || !battle.Actors.Any((RaidBattle.Actor a) => a.Location == encounter.Location && a.Defeated))
					{
						return;
					}
					new PvfBakalTravel(catalog[8]).NormalReturn((int)state.Profile.Id, encounter.BattleMap, scripted);
					if (!SameArena(battle, state.Room, Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.MapId == encounter.BattleMap)))
					{
						return;
					}
				}
				placement = scripted.Placement;
			}
		}
		else
		{
			if ((object)gm == null && ordinary[10] != 0)
			{
				return;
			}
			StartMapCn115.Body map = currentRoom.Map;
			int height2 = x - map.Prefix[0];
			int width2 = y - map.Prefix[1];
			(int, int) tuple;
			switch (height2)
			{
			case -1:
				if (width2 != 0)
				{
					goto default;
				}
				tuple = (4, 1);
				break;
			case 1:
				if (width2 != 0)
				{
					goto default;
				}
				tuple = (1, 4);
				break;
			case 0:
				if (width2 != -1)
				{
					if (width2 != 1)
					{
						goto default;
					}
					tuple = (8, 2);
					break;
				}
				tuple = (2, 8);
				break;
			default:
				tuple = (0, 0);
				break;
			}
			(int, int) tuple2 = tuple;
			int item = tuple2.Item1;
			int item2 = tuple2.Item2;
			bool num3 = item != 0 && (currentRoom.Doors & item) != 0 && (battle.Profile.Rooms[target].Doors & item2) != 0;
			PvfBakalLayout bakalLayout = battle.Profile.BakalLayout;
			bool flag = bakalLayout.Arenas.Any((int[] a) => a.Chunk(2).Any((int[] p) => p[0] == map.Prefix[0] && p[1] == map.Prefix[1]) && a.Chunk(2).Any((int[] p) => p[0] == x && p[1] == y));
			bool flag2 = flag && bakalLayout.MechanicRoutes.Any((int[] r) => ((r[0] == -1 && r[1] == -1) || (r[0] == map.Prefix[0] && r[1] == map.Prefix[1])) && r[2] == x && r[3] == y);
			if ((!num3 && !flag2) || ((object)gm == null && !RoomCleared(state) && !flag))
			{
				return;
			}
			placement = gm?.Placement.ToArray() ?? MoveMapCn115.Placement(ordinary);
		}
		if (bodyShift)
		{
			ModernRaidRun.WorldBattle worldBattle = run.WorldBattles.SingleOrDefault((ModernRaidRun.WorldBattle b) => b.Party == battle.Party && b.Location == palace.Location);
			if ((object)worldBattle == null || !run.BeginBakalDragonForm(battle.Leader, worldBattle.Generation, Clock.GetUtcNow()))
			{
				return;
			}
		}
		RaidBattle.Actor pending = PrepareWorldActor(run, battle, target);
		string text = gm?.Receipt ?? $"room:{process}:{c.ConnectionId}:{battle.SceneId}:{state.RoomGeneration}:{target}";
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, battle.Leader), battle.RunId, text, gm?.Identity ?? Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
		{
			if (bodyShift && !next.BeginBakalDragonForm(battle.Leader, pending?.Generation ?? 0, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Bakal body transition changed");
			}
			EnterLocation(next, battle.Leader, battle, target);
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		foreach (RaidBattle.Participant member in battle.Members)
		{
			if (member.State.CurrentRoom.Map.MapId == palace.IntroMap)
			{
				member.State.Layer = -1;
			}
		}
		if (bodyShift)
		{
			foreach (RaidBattle.Actor item3 in battle.Actors.Where((RaidBattle.Actor a) => a.Location == palace.Location))
			{
				item3.Defeated = true;
			}
		}
		if ((object)pending != null)
		{
			battle.Actors.Add(pending);
		}
		if (request.HasValue)
		{
			(ushort, byte[]) valueOrDefault = request.GetValueOrDefault();
			battleRequests.Add((c.ConnectionId, 2070, valueOrDefault.Item1), (valueOrDefault.Item2, battle));
			await TrySend(c, 1, 2070, new byte[1] { 1 }, ct);
		}
		await adventure.MoveRaidAsync(battle, target, placement, ct);
		await Publish(OwnedRun(c, battle.RunId), ct);
	}

	private static bool SameArena(RaidBattle battle, int a, int b)
	{
		if (a >= 0 && b >= 0)
		{
			return battle.Profile.BakalLayout.Arenas.Any((int[] arena) => new int[2] { a, b }.All((int i) => arena.Chunk(2).Any((int[] p) => p[0] == battle.Profile.Rooms[i].Map.Prefix[0] && p[1] == battle.Profile.Rooms[i].Map.Prefix[1])));
		}
		return false;
	}

	private async Task RaidMonsterDied(GameConnectionState c, ModernRaidRun run, QuestAdventureState state, ushort actor, CancellationToken ct)
	{
		RaidBattle battle = state.Raid;
		RaidBattle.Actor dynamic = battle.Actors.SingleOrDefault((RaidBattle.Actor a) => a.Wire.Actor == actor && (a.Room == state.Room || SameArena(battle, a.Room, state.Room)));
		byte[] array = state.CurrentRoom.Map.Records.SingleOrDefault((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if ((object)dynamic == null && array == null)
		{
			return;
		}
		if ((object)dynamic != null && !dynamic.Defeated)
		{
			int? secondIndex = catalog[8].BakalMonsters.Monsters[dynamic.Monster].SecondIndex;
			if (secondIndex.HasValue)
			{
				int valueOrDefault = secondIndex.GetValueOrDefault();
				if (dynamic.Wire.Code != valueOrDefault)
				{
					return;
				}
			}
			if (run.WorldBattles.Any((ModernRaidRun.WorldBattle b) => b.Location == dynamic.Location && b.Generation == dynamic.Generation && b.Party == battle.Party) && run.RuntimePhase.Symbols.TryGetValue(dynamic.Monster + " hp", out var value) && value > 0)
			{
				dynamic.DeathReported = true;
				return;
			}
			string text = $"world-death:{dynamic.Location}:{dynamic.Generation}";
			if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!next.ClearWorldBattle(c.Session.SelectedCharacterId.Value, dynamic.Location, dynamic.Generation, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Raid boss is not defeated in its owned world generation");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			dynamic.Defeated = true;
			dynamic.DeathReported = false;
		}
		bool finale = state.Profile.Id == catalog[8].BakalEncounters.Palace.FinaleDungeon && state.Profile.HuntMonster != 0 && array != null && BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(8)) == state.Profile.HuntMonster && state.CurrentRoom.Map.Records.All(delegate(byte[] r)
		{
			ushort num = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6));
			return num == actor || state.Dead.Contains(num) || state.CurrentRoom.NonBlockingEntities.Contains(num);
		});
		if (finale)
		{
			string text2 = $"finale-clear:{battle.Party}";
			if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!next.ClearDungeon(c.Session.SelectedCharacterId.Value, checked((int)state.Profile.Id), Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Bakal finale no longer active");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		bool first = state.Dead.Add(actor);
		if (finale)
		{
			foreach (RaidBattle.Participant member in battle.Members)
			{
				member.State.Clear = true;
			}
		}
		foreach (RaidBattle.Participant p in battle.Members.Where((RaidBattle.Participant participant) => participant.State.Room == state.Room && participant.State.Layer == state.Layer && participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && (first || participant.Connection == c)))
		{
			try
			{
				await adventure.LegionDeathAsync(p.Connection, actor, ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Committed death retained: " + ex.Message, p.Connection.ConnectionId);
			}
		}
		if (((object)dynamic != null) | finale)
		{
			ModernRaidRun run2 = OwnedRun(c, battle.RunId);
			await ReconcileFinale(run2, ct);
			run2 = OwnedRun(c, battle.RunId);
			await ReconcileWorldRooms(run2, ct);
			await RetryRooms(ct);
			await Publish(OwnedRun(c, battle.RunId), ct);
		}
	}

	private async Task RetryBakalDeaths(ModernRaidRun run, CancellationToken ct)
	{
		RaidBattle[] array = rooms.Values.Where((RaidBattle b) => b.RunId == run.Id.ToString("N")).Distinct().ToArray();
		foreach (RaidBattle battle in array)
		{
			RaidBattle.Participant leader = battle.Members.SingleOrDefault((RaidBattle.Participant p) => p.Character == battle.Leader && p.Connection.QuestAdventure == p.State && p.State.Loaded && !(p.State.Life?.Dead ?? false));
			if (leader != null)
			{
				RaidBattle.Actor[] array2 = battle.Actors.Where((RaidBattle.Actor a) => a.DeathReported && !a.Defeated && (a.Room == leader.State.Room || SameArena(battle, a.Room, leader.State.Room))).ToArray();
				foreach (RaidBattle.Actor actor in array2)
				{
					await RaidMonsterDied(leader.Connection, OwnedRun(leader.Connection, battle.RunId), leader.State, checked((ushort)actor.Wire.Actor), ct);
				}
			}
		}
	}

	public async Task HandleBakalBuffAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		if ((object)snapshot == null)
		{
			return;
		}
		string id = snapshot.RunId;
		if (id == null)
		{
			return;
		}
		RaidCommandCn115.CreateRequest options = snapshot.Options;
		if ((object)options == null || options.Raid != 8)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length < 13)
		{
			return;
		}
		try
		{
			if (OperationGate == null)
			{
				throw new InvalidDataException("Bakal skill requires the dispatch gate");
			}
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 2072, frame.Span.Slice(13), encrypt: false);
			int type = BakalBuffCn115.ParseUse(array);
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			string key = $"skill:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			OwnedRun(c, id);
			SpecialDungeonCommitResult specialDungeonCommitResult = runs.Receipt(owner, id, key, array);
			if ((object)specialDungeonCommitResult == null)
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure != null && questAdventure.Raid != null && questAdventure.Loaded && !questAdventure.DeferredLayerMove)
				{
					DungeonCharacterLife life = questAdventure.Life;
					if ((object)life == null || !life.Dead)
					{
						OwnedScene(c, questAdventure);
						specialDungeonCommitResult = runs.Execute(owner, id, key, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
						{
							if (!next.Owns(owner.Account, owner.Character, c.ConnectionId) || !next.UseBakalSkill(owner.Character, type, Clock.GetUtcNow()))
							{
								throw new InvalidDataException("Bakal skill stock, cooldown or party changed");
							}
							return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						});
						goto IL_02d8;
					}
				}
				throw new InvalidDataException("Bakal skill requires an owned loaded room");
			}
			goto IL_02d8;
			IL_02d8:
			if ((object)specialDungeonCommitResult == null)
			{
				throw new InvalidDataException("Bakal skill checkpoint conflict");
			}
			await TrySend(c, 1, 2072, specialDungeonCommitResult.Response, ct);
			ModernRaidRun run = OwnedRun(c, id);
			await ReconcileWorldRooms(run, ct);
			await RetryRooms(ct);
			await Publish(run, ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "C2072 rejected: " + ex.Message, c.ConnectionId);
			await TrySend(c, 1, 2072, new byte[1], ct);
		}
	}

	private async Task MoveBakalCamp(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		(long, ushort) key = (c.ConnectionId, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
		if (campRequests.TryGetValue(key, out byte[] value))
		{
			if (!((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				throw new InvalidDataException("Bakal camp replay changed");
			}
			await RetryBakalCamps(ct);
			await TrySend(c, 1, 2074, new byte[1] { 1 }, ct);
			return;
		}
		int area = BakalCampCn115.ParseMove(body);
		Cn115RaidDirectory.Member[] array = OwnedParty(raid, run, c.Session.SelectedCharacterId.Value);
		if (array.Any(delegate(Cn115RaidDirectory.Member m)
		{
			GameConnectionState connection = m.Connection;
			if (connection != null && connection.QuestAdventure == null && !connection.QuestDungeonMenu && !connection.PendingReturnTownCharacterId.HasValue)
			{
				uint? questTownId = connection.QuestTownId;
				if (questTownId.HasValue && questTownId == 152)
				{
					uint questTownArea = connection.QuestTownArea;
					if (questTownArea >= 2 && questTownArea <= 4)
					{
						return campDeliveries.ContainsKey((run.Id.ToString("N"), m.Character));
					}
				}
			}
			return true;
		}))
		{
			throw new InvalidDataException("Bakal camp movement requires the complete party in town");
		}
		string id = run.Id.ToString("N");
		string key2 = $"camp:{process}:{key.Item1}:{key.Item2}";
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), id, key2, body, Clock.GetUtcNow(), delegate(ModernRaidRun next)
		{
			if (!next.PlacePartyAtTown(c.Session.SelectedCharacterId.Value, 152, area, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Bakal camp movement no longer available");
			}
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Bakal camp checkpoint conflict");
		}
		campRequests.Add(key, body);
		Cn115RaidDirectory.Member[] array2 = array;
		foreach (Cn115RaidDirectory.Member member in array2)
		{
			campDeliveries[(id, member.Character)] = (raid.Key, area);
		}
		await RetryBakalCamps(ct);
		await TrySend(c, 1, 2074, new byte[1] { 1 }, ct);
		await Publish(OwnedRun(c, id), ct);
	}

	private async Task RetryBakalCamps(CancellationToken ct)
	{
		if (adventure == null)
		{
			return;
		}
		KeyValuePair<(string Run, long Character), (uint Raid, int Area)>[] array = campDeliveries.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<(string Run, long Character), (uint Raid, int Area)> pending = array[i];
			Cn115RaidDirectory.Snapshot snapshot = raids.Find(pending.Value.Raid);
			if (snapshot?.RunId != pending.Key.Run)
			{
				campDeliveries.Remove(pending.Key);
				continue;
			}
			Cn115RaidDirectory.Member member = snapshot?.Members.SingleOrDefault((Cn115RaidDirectory.Member m) => m.Character == pending.Key.Character);
			GameConnectionState c = member?.Connection;
			if (c != null && Current(member) && c.QuestAdventure == null)
			{
				try
				{
					(int item, int item2) = pending.Value.Area switch
					{
						2 => (90, 215), 
						3 => (704, 436), 
						4 => (540, 121), 
						_ => throw new InvalidDataException("Invalid pending camp"), 
					};
					c.QuestTownId = 152u;
					c.QuestTownArea = (uint)pending.Value.Area;
					c.QuestTownX = (ushort)item;
					c.QuestTownY = (ushort)item2;
					await adventure.MoveRaidCampAsync(c, member.Account, member.Character, ct);
					campDeliveries.Remove(pending.Key);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "RAID", "Committed camp move retained: " + ex.Message, c.ConnectionId);
				}
			}
		}
	}

	private static bool Current(Cn115RaidDirectory.Member member)
	{
		GameConnectionState connection = member.Connection;
		if (connection != null && !connection.Disconnected.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected && connection.Session.AccountId == member.Account && connection.Session.SelectedCharacterId == member.Character)
		{
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null)
			{
				return cn115KeyMaterial.Length == 334;
			}
			return false;
		}
		return false;
	}

	public void Recover()
	{
		Legacy?.Recover();
		foreach (int key in catalog.Entries.Keys)
		{
			ModernRaidRun[] array = runs.RecoverOpen(key, Clock.GetUtcNow());
			foreach (ModernRaidRun modernRaidRun in array)
			{
				if ((object)modernRaidRun.Recruitment != null)
				{
					PvfModernRaidCatalog.Entry entry = catalog[key];
					raids.RestoreRun(modernRaidRun, new Cn115RaidDirectory.Limits(entry.RaidMemberMax, Math.Max(entry.RaidPartyMax, entry.HardRaidPartyMax.GetValueOrDefault()), entry.PartyMemberMax));
					ModernRaidRun.Member member = modernRaidRun.Members.First();
					active[modernRaidRun.Id.ToString("N")] = new SpecialDungeonOwner(member.Account, member.Character);
				}
			}
		}
		Schedule();
	}

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Legacy?.Owns(c) ?? false)
		{
			await Legacy.HandleAsync(c, 2089, frame, ct);
		}
		else
		{
			if (c.Disconnected.IsCancellationRequested || c.Session.State != SessionState.CharacterSelected)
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
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length != 29)
			{
				return;
			}
			try
			{
				if (OperationGate == null)
				{
					throw new InvalidDataException("Raid preparation requires the dispatch gate");
				}
				byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 2089, frame.Span.Slice(13), encrypt: false);
				RaidCommandCn115.StartRequest startRequest = RaidCommandCn115.ParseStart(array);
				if (startRequest.Action != 1 || startRequest.NativeFlag > 1)
				{
					throw new InvalidDataException("Unmapped raid start action");
				}
				Cn115RaidDirectory.Snapshot snapshot = raids.Find(c) ?? throw new InvalidDataException("Start request has no owned raid");
				(long, long, ushort) key = (c.ConnectionId, character, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
				if (receipts.TryGetValue(key, out Receipt value))
				{
					if (value.Raid != snapshot.Key || !((ReadOnlySpan<byte>)value.Identity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
					{
						throw new InvalidDataException("Raid start replay differs");
					}
					await TrySend(c, 1, 2089, RaidVoteCn115.StartResponse(), ct);
					await ReconcileAsync(c, ct);
					return;
				}
				if (snapshot.RunId != null)
				{
					throw new InvalidDataException("An admitted run cannot start another vote");
				}
				if (!votes.TryGetValue(snapshot.Key, out Consent value2) || value2.Vote.State != RaidStartVote.VoteState.Pending)
				{
					if (character != snapshot.Leader)
					{
						goto IL_0426;
					}
					if (value2 != null)
					{
						Consent consent = value2;
						if (!VoteDelivered(consent))
						{
							goto IL_0426;
						}
					}
					RaidStartVote vote = new RaidStartVote(snapshot.Revision, snapshot.Leader, Cn115RaidAdmission.Electorate(snapshot), startRequest.NativeMode, Clock.GetUtcNow(), VoteLifetime);
					admission.Validate(snapshot, vote, Clock.GetUtcNow());
					votes[snapshot.Key] = new Consent(snapshot, vote);
				}
				else
				{
					value2.Vote.Reconcile(snapshot.Revision, snapshot.Leader, Cn115RaidAdmission.Electorate(snapshot), Clock.GetUtcNow());
					RaidStartVote.Member member = value2.Vote.Members.SingleOrDefault((RaidStartVote.Member m) => m.Account == account && m.Character == character && m.Connection == c.ConnectionId);
					if ((object)member == null || !value2.Vote.Cast(member, startRequest.NativeFlag != 0, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Raid ballot is expired, changed or unowned");
					}
				}
				receipts.Add(key, new Receipt(array, snapshot.Key));
				await ProcessVotes(ct);
				await TrySend(c, 1, 2089, RaidVoteCn115.StartResponse(), ct);
				Schedule();
				return;
				IL_0426:
				throw new InvalidDataException("Only the leader can begin an available vote");
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "C2089 rejected: " + ex.Message, c.ConnectionId);
			}
		}
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		await RetryModernDepartures(ct);
		if (Legacy != null)
		{
			await Legacy.ReconcileAsync(c, ct);
		}
		DateTimeOffset now = Clock.GetUtcNow();
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long account = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long character = accountId.GetValueOrDefault();
					if (c.QuestTownId.HasValue)
					{
						Cn115RaidDirectory.Snapshot snapshot = raids.FindOwned(account, character);
						if ((object)snapshot != null)
						{
							string id = snapshot.RunId;
							if (id != null && active.ContainsKey(id))
							{
								SpecialDungeonOwner owner = new SpecialDungeonOwner(account, character);
								ModernRaidRun? modernRaidRun = runs.Find(owner, id, now);
								ModernRaidRun.Member member = modernRaidRun?.Members.SingleOrDefault((ModernRaidRun.Member m) => m.Account == account && m.Character == character);
								if (modernRaidRun != null && (object)member != null && !member.Expired && (member.Connection == c.ConnectionId || member.DisconnectedAt.HasValue) && snapshot.Server == c.Cn115ServerNo && snapshot.Channel == c.Cn115ChannelNo)
								{
									if (member.DisconnectedAt.HasValue)
									{
										string text = $"reconnect:{process}:{c.ConnectionId}:{character}";
										runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(ModernRaidRun value)
										{
											if (!value.Reconnect(account, character, c.ConnectionId, now))
											{
												throw new InvalidDataException("Raid reconnect expired");
											}
											return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
										});
									}
									if (raids.Find(c)?.RunId != id)
									{
										raids.AttachRun(c, id);
									}
									await ReconcileRoom(c, ct);
									await Publish(runs.Find(owner, id, now), ct);
								}
							}
						}
					}
				}
			}
		}
		await ProcessVotes(ct);
		KeyValuePair<string, SpecialDungeonOwner>[] array = active.ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<string, SpecialDungeonOwner> keyValuePair = array[num];
			ModernRaidRun.RecruitmentState recruitmentState = runs.Find(keyValuePair.Value, keyValuePair.Key, now)?.Recruitment;
			if ((object)recruitmentState != null)
			{
				Cn115RaidDirectory.Snapshot snapshot2 = raids.Find(recruitmentState.Key);
				if ((object)snapshot2 != null && snapshot2.Members.Any((Cn115RaidDirectory.Member m) => m.Connection == c && !Current(m)))
				{
					await Advance(keyValuePair.Key, keyValuePair.Value, ct);
				}
			}
		}
		if (c.Disconnected.IsCancellationRequested)
		{
			(long, long, ushort)[] array2 = receipts.Keys.Where(((long Connection, long Character, ushort Sequence) k) => k.Connection == c.ConnectionId).ToArray();
			foreach ((long, long, ushort) key in array2)
			{
				receipts.Remove(key);
			}
		}
		Schedule();
	}

	private async Task ProcessVotes(CancellationToken ct)
	{
		Consent[] array = votes.Values.ToArray();
		foreach (Consent consent in array)
		{
			RaidStartVote vote = consent.Vote;
			if (!consent.Committed)
			{
				Cn115RaidDirectory.Snapshot snapshot = raids.Find(consent.Roster.Key);
				if ((object)snapshot != null)
				{
					vote.Reconcile(snapshot.Revision, snapshot.Leader, Cn115RaidAdmission.Electorate(snapshot), Clock.GetUtcNow());
				}
				else
				{
					vote.Cancel();
				}
				if (vote.State == RaidStartVote.VoteState.Approved)
				{
					try
					{
						GameConnectionState connection = consent.Roster.Members.Single((Cn115RaidDirectory.Member m) => m.Character == vote.Leader).Connection;
						ModernRaidRun modernRaidRun = admission.Commit(connection, vote, Clock.GetUtcNow());
						consent.Committed = true;
						active[modernRaidRun.Id.ToString("N")] = new SpecialDungeonOwner(connection.Session.AccountId.Value, vote.Leader);
					}
					catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
					{
						vote.Cancel();
						log.Write(ProtocolLogLevel.Warn, "RAID", "Unpaid start cancelled: " + ex.Message);
					}
				}
			}
			byte[] body = VoteBody(consent);
			foreach (Cn115RaidDirectory.Member item in consent.Roster.Members.Where(Current))
			{
				GameConnectionState c = item.Connection;
				if (!consent.Opened.Contains(c.ConnectionId))
				{
					if (!(await TrySend(c, 0, 2343, body, ct)))
					{
						continue;
					}
					consent.Opened.Add(c.ConnectionId);
				}
				if ((!consent.Published.TryGetValue(c.ConnectionId, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body)) && await TrySend(c, 0, 2344, body, ct))
				{
					consent.Published[c.ConnectionId] = body;
				}
			}
			if (!consent.Committed)
			{
				continue;
			}
			Cn115RaidDirectory.Snapshot snapshot2 = raids.Find(consent.Roster.Key);
			if ((object)snapshot2 != null)
			{
				string runId = snapshot2.RunId;
				if (runId != null && active.TryGetValue(runId, out SpecialDungeonOwner value2))
				{
					await Publish(runs.Find(value2, runId, Clock.GetUtcNow()), ct);
				}
			}
		}
	}

	private static byte[] VoteBody(Consent consent)
	{
		return RaidVoteCn115.EncodeStart(consent.Vote.Members.Select((RaidStartVote.Member m) => new RaidVoteCn115.Member((ushort)m.Character, consent.Vote.Ballots.TryGetValue(m.Character, out var value) ? (value ? RaidVoteCn115.Ballot.Agree : RaidVoteCn115.Ballot.Reject) : RaidVoteCn115.Ballot.Waiting)).ToArray(), consent.Vote.State != RaidStartVote.VoteState.Pending, consent.Vote.Mode, 0);
	}

	private static bool VoteDelivered(Consent consent)
	{
		byte[] body = VoteBody(consent);
		if (consent.Vote.State != RaidStartVote.VoteState.Pending)
		{
			return consent.Roster.Members.Where(Current).All((Cn115RaidDirectory.Member m) => consent.Published.TryGetValue(m.Connection.ConnectionId, out byte[] value) && ((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body));
		}
		return false;
	}

	public async Task AdvanceAsync(CancellationToken ct)
	{
		await ProcessVotes(ct);
		KeyValuePair<string, SpecialDungeonOwner>[] array = active.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<string, SpecialDungeonOwner> pair = array[i];
			try
			{
				await Advance(pair.Key, pair.Value, ct);
			}
            catch (Exception ex) when (LostRaidTransport(ex,ct) || ex is IOException or InvalidDataException or ArgumentException or OverflowException or InvalidOperationException)
            {
                // Failure on one disconnected client must not abandon every other active run.
                // The next tick reloads the last committed revision; no operation is accepted here.
                log.Write(ProtocolLogLevel.Warn,"RAID",$"Run {pair.Key} retained for retry ({ex.GetType().Name}): {ex.Message}");
            }
			catch (DbException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Run " + pair.Key + " retained for database retry: " + ex.Message);
			}
		}
		await RetryRooms(ct);
		await RetryModernDepartures(ct);
	}

	private void AdvanceExpiredSoloMist(ModernRaidRun run, SpecialDungeonOwner owner, string id, DateTimeOffset now)
	{
		// No live view can drive an expired run. Keep the ordinary clock, rules check and economic settlement.
		bool movie = run.MovieFinished.Contains(run.Leader);
		if (movie && (Auction == null || (run.Auction is { State: not RaidAuction.Stage.Complete } pending && now < pending.Due))) return;
		// A recovered projection is not evidence that the award or auction transaction was committed.
		if (runs.Receipt(owner, id, "cards-draw", "cards-draw"u8.ToArray()) == null ||
			runs.Receipt(owner, id, "cards-commit", "cards-commit"u8.ToArray()) == null ||
			(runs.Receipt(owner, id, $"movie-finished:{run.Leader}", new byte[] { 1 }) != null) != movie ||
			(runs.Receipt(owner, id, "auction-draw", "auction-draw"u8.ToArray()) != null) != (run.Auction != null))
			throw new InvalidDataException("Expired Mist award or auction receipt mismatch");
		if (movie)
		{
			run = AdvanceAuction(run);
			if (run.Auction?.State != RaidAuction.Stage.Complete) return;
		}
		else if (run.Auction != null) return;

		string key = movie ? "mist-expired-auction" : "mist-expired-before-movie";
		if (runs.Execute(owner, id, key, Encoding.UTF8.GetBytes(key), Clock.GetUtcNow(), next =>
		{
			if (next.MovieFinished.Contains(next.Leader) != movie || !next.CloseExpiredSoloMistResult())
				throw new InvalidDataException("Expired solo Mist result changed");
			return new ModernRaidRunStore.Transition(new byte[] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null || runs.Find(owner, id, Clock.GetUtcNow())?.Closed != true) return;
		raids.ReleaseRun(id);
		active.Remove(id);
		foreach (var pendingView in delivery.Keys.Where(k => k.Item1 == id).ToArray()) delivery.Remove(pendingView);
	}

	private async Task Advance(string id, SpecialDungeonOwner owner, CancellationToken ct)
	{
		long started = Clock.GetTimestamp();
		DateTimeOffset now = Clock.GetUtcNow();
		ModernRaidRun previous = runs.Find(owner, id, now);
		ModernRaidRun.RecruitmentState recruitmentState = previous?.Recruitment;
		if ((object)recruitmentState == null || previous.Closed)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot raid = raids.Find(recruitmentState.Key);
		if ((object)raid == null)
		{
			return;
		}
		if (previous.ExpiredSoloMistResult)
		{
			AdvanceExpiredSoloMist(previous, owner, id, now);
			return;
		}
		string text = $"tick:{process}:{++tick}";
		if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, checked(delegate(ModernRaidRun modernRaidRun)
		{
			foreach (ModernRaidRun.Member member in modernRaidRun.Members.Where((ModernRaidRun.Member m) => m.Connection > 0))
			{
				if (!raid.Members.Any((Cn115RaidDirectory.Member m) => m.Account == member.Account && m.Character == member.Character && m.Connection?.ConnectionId == member.Connection && Current(m)))
				{
					modernRaidRun.Disconnect(member.Character, member.Connection, now);
				}
			}
			modernRaidRun.Advance(now);
			if ((modernRaidRun.RaidId == 8 || modernRaidRun.IsNabel || modernRaidRun.IsInae) && modernRaidRun.MovieElapsed(now))
			{
				foreach (ModernRaidRun.Member activeMember in modernRaidRun.ActiveMembers)
				{
					modernRaidRun.FinishMovie(activeMember.Character);
				}
			}
			if (modernRaidRun.RaidId == 8)
			{
				foreach (IGrouping<byte, ModernRaidRun.Member> item in from m in modernRaidRun.ActiveMembers
					where m.Party > 0
					group m by m.Party)
				{
					Cn115RaidDirectory.Member[] array = (from m in item
						orderby m.Seat
						select raid.Members.SingleOrDefault((Cn115RaidDirectory.Member r) => r.Character == m.Character)).ToArray();
					if (!array.Any((Cn115RaidDirectory.Member m) => (object)m == null || !Current(m) || m.Connection.QuestAdventure != null || m.Connection.PendingReturnTownCharacterId.HasValue || campDeliveries.ContainsKey((id, m.Character))))
					{
						GameConnectionState leader = array[0].Connection;
						uint? questTownId = leader.QuestTownId;
						if (questTownId.HasValue)
						{
							uint town = questTownId.GetValueOrDefault();
							if (array.All((Cn115RaidDirectory.Member m) => m.Connection.QuestTownId == town && m.Connection.QuestTownArea == leader.QuestTownArea))
							{
								modernRaidRun.PlacePartyAtTown(item.OrderBy((ModernRaidRun.Member m) => m.Seat).First().Character, (int)town, (int)leader.QuestTownArea, now);
							}
						}
					}
				}
			}
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		})) == null)
		{
			return;
		}
		ModernRaidRun run = runs.Find(owner, id, now);
		if ((run.RaidId is 11 or 15 || run.IsNabel || run.IsInae) && run.State == ModernRaidRun.RunState.Failed && run.Members.All((ModernRaidRun.Member m) => m.Expired))
		{
			string key = run.RaidId == 15 ? "michaela-expired-failure" : ((run.RaidId == 11) ? "mist-expired-failure" : (run.IsInae ? "inae-expired-failure" : "nabel-expired-failure"));
			if ((object)runs.Execute(owner, id, key, new byte[1] { 1 }, now, delegate(ModernRaidRun next)
			{
				if (!next.Members.All((ModernRaidRun.Member m) => m.Expired) || !next.CloseFailed())
				{
					throw new InvalidDataException("Expired raid result changed");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null)
			{
				raids.ReleaseRun(id);
				active.Remove(id);
			}
			return;
		}
		await ReconcileFinale(run, ct);
		run = runs.Find(owner, id, now);
		await ReconcileWorldRooms(run, ct);
		await ReconcileNabelRooms(runs.Find(owner, id, now), ct);
		await ReconcileInaeRooms(runs.Find(owner, id, now), ct);
		await Publish(runs.Find(owner, id, now), ct);
		bool flag = previous.RaidId == 11;
		if (flag)
		{
			ModernRaidRun.RunState state = previous.State;
			bool flag2 = (uint)state <= 1u;
			flag = flag2;
		}
		if (flag && run.State == ModernRaidRun.RunState.Fighting && !previous.Capture().PhaseStartedAt.HasValue)
		{
			double totalMilliseconds = (now - previous.Capture().ReadyAt).TotalMilliseconds;
			double totalMilliseconds2 = Clock.GetElapsedTime(started).TotalMilliseconds;
			if (totalMilliseconds >= 250.0 || totalMilliseconds2 >= 250.0)
			{
				log.Write(ProtocolLogLevel.Info, "RAID-START-LATENCY", FormattableString.Invariant($"Mist countdown late={totalMilliseconds:F1}ms advance/publish={totalMilliseconds2:F1}ms"));
			}
		}
	}

	private async Task Publish(ModernRaidRun run, CancellationToken ct)
	{
		ModernRaidRun.RunState state = run.State;
		if ((uint)state > 2u)
		{
			foreach (Cn115RaidDirectory.Member item in raids.SynchronizeRun(run).Members.Where(Current))
			{
				GameConnectionState c = item.Connection;
				if (run.Owns(item.Account, item.Character, c.ConnectionId))
				{
					(string, long) key = (run.Id.ToString("N"), c.ConnectionId);
					if (!this.delivery.TryGetValue(key, out Delivery value))
					{
						this.delivery.Add(key, value = new Delivery());
					}
					await value.MapOrders.Publish(run.RaidId, run.MapOrders, (byte[] body2) => TrySend(c, 0, 1778, body2, ct));
				}
			}
			await PublishResult(run, ct);
			return;
		}
		Cn115RaidDirectory.Snapshot raid = raids.SynchronizeRun(run);
		PvfModernRaidCatalog.Entry rule = catalog[run.RaidId];
		string id = run.Id.ToString("N");
		bool fighting = run.State == ModernRaidRun.RunState.Fighting || (run.State == ModernRaidRun.RunState.Waiting && run.Capture().PhaseStartedAt.HasValue);
		byte state2 = (byte)((!fighting) ? 1 : 2);
		sbyte phase = (sbyte)(fighting ? checked((sbyte)run.PhaseIndex) : (-1));
		byte[] nativeState = RaidCommandCn115.EncodeState(state2, phase);
		foreach (Cn115RaidDirectory.Member item2 in raid.Members.Where(Current))
		{
			GameConnectionState c2 = item2.Connection;
			(string, long) key2 = (id, c2.ConnectionId);
			if (!this.delivery.TryGetValue(key2, out Delivery sent))
			{
				this.delivery.Add(key2, sent = new Delivery());
			}
			Delivery delivery = sent;
			delivery.BuffCastSerial.GetValueOrDefault();
			if (!delivery.BuffCastSerial.HasValue)
			{
				long value2 = run.BakalBuffs?.CastSerial ?? 0;
				delivery.BuffCastSerial = value2;
			}
			byte[] roster = RaidRosterCn115.EncodeFull(projection.Record(raid, state2, phase));
			if (!((ReadOnlySpan<byte>)sent.Roster.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)roster))
			{
				if (!(await TrySend(c2, 0, 578, roster, ct)))
				{
					continue;
				}
				sent.Roster = roster;
			}
			bool flag = run.RaidId == 11;
			if (flag)
			{
				flag = !(await PublishMistBoard(run, c2, sent, ct));
			}
			if (flag)
			{
				continue;
			}
			if ((run.RaidId == 11) & fighting)
			{
				DateTimeOffset? deadline = run.Deadline;
				if (deadline.HasValue)
				{
					DateTimeOffset due = deadline.GetValueOrDefault();
					if (sent.MistDeadline != due)
					{
						if (!(await TrySend(c2, 0, 584, projection.LegacyClock(0, due, Clock.GetUtcNow()), ct)))
						{
							continue;
						}
						sent.MistDeadline = due;
					}
				}
			}
			if (!((ReadOnlySpan<byte>)sent.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)nativeState))
			{
				if (!(await TrySend(c2, 0, 574, nativeState, ct)))
				{
					continue;
				}
				sent.State = nativeState;
			}
			await PublishPotions(run, c2, force: false, ct);
			if (!(await sent.MapOrders.Publish(run.RaidId, run.MapOrders, (byte[] body2) => TrySend(c2, 0, 1778, body2, ct))))
			{
				continue;
			}
			if (run.IsInae)
			{
				await PublishInae(run, c2, sent, ct);
			}
			if (run.State == ModernRaidRun.RunState.Countdown && !sent.Countdown)
			{
				if (!(await TrySend(c2, 0, 581, Array.Empty<byte>(), ct)))
				{
					continue;
				}
				sent.Countdown = true;
			}
			if (run.RaidId == 11)
			{
				await PublishMist(run, c2, sent, ct);
			}
			if (!fighting)
			{
				continue;
			}
			Dictionary<string, int> symbols = run.RuntimePhase.Symbols.Where<KeyValuePair<string, int>>((KeyValuePair<string, int> p) => rule.Symbols.Ids.ContainsKey(p.Key)).ToDictionary();
			if (WaitForMistMuActorDelivery(run, c2))
			{
				symbols.Remove("mu dungeon battle state");
			}
			bool reset = sent.Symbols == null || sent.Symbols.Keys.Any((string k) => !symbols.ContainsKey(k));
			flag = reset;
			if (flag)
			{
				flag = !(await TrySend(c2, 0, 570, RaidWorldCn115.EncodeSymbols(Array.Empty<RaidWorldCn115.Symbol>(), reset: true), ct));
			}
			if (flag)
			{
				continue;
			}
			RaidWorldCn115.Symbol[] source = (from p in symbols
				where reset || !sent.Symbols.TryGetValue(p.Key, out var value5) || value5 != p.Value
				select new RaidWorldCn115.Symbol(rule.Symbols.Ids[p.Key], p.Value) into p
				orderby p.Id
				select p).ToArray();
			bool complete = true;
			foreach (RaidWorldCn115.Symbol[] item3 in source.Chunk(255))
			{
				if (!(await TrySend(c2, 0, 570, RaidWorldCn115.EncodeSymbols(item3), ct)))
				{
					complete = false;
					break;
				}
			}
			if (!complete)
			{
				sent.Symbols = null;
				continue;
			}
			sent.Symbols = symbols;
			if (run.RaidId == 11)
			{
				if (!(await PublishMistBeasts(run, c2, sent, ct)))
				{
					continue;
				}
				await PublishMistActors(run, c2, ct);
			}
			if (run.RaidId == 8)
			{
				foreach (KeyValuePair<int, string> dungeon in run.RuntimePhase.DungeonStates)
				{
					bool open = dungeon.Value == "open";
					if (!sent.Availability.TryGetValue(dungeon.Key, out var value3) || value3 != open)
					{
						if (!(await TrySend(c2, 0, 573, BakalBattleCn115.EncodeAvailability(dungeon.Key, checked((byte)run.PhaseIndex), open), ct)))
						{
							break;
						}
						sent.Availability[dungeon.Key] = open;
					}
				}
				bool portraitsComplete = true;
				byte[][] array = Cn115BakalWorldProjection.Changes(run, sent.Monsters);
				foreach (byte[] body in array)
				{
					if (!(await TrySend(c2, 0, 2286, body, ct)))
					{
						portraitsComplete = false;
						break;
					}
				}
				sent.Monsters = (portraitsComplete ? Cn115BakalWorldProjection.Monsters(run) : null);
				if (!portraitsComplete)
				{
					continue;
				}
				byte[] stock = Cn115BakalBuffProjection.Stock(run);
				long serial = run.BakalBuffs?.CastSerial ?? 0;
				bool flag2 = serial > sent.BuffCastSerial;
				if (flag2 || !((ReadOnlySpan<byte>)sent.BuffStock.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)stock))
				{
					if (!(await TrySend(c2, 0, 2288, flag2 ? Cn115BakalBuffProjection.Stock(run, cast: true) : stock, ct)))
					{
						continue;
					}
					sent.BuffStock = stock;
					sent.BuffCastSerial = serial;
				}
				byte[] parties = Cn115BakalWorldProjection.Parties(run);
				if (!((ReadOnlySpan<byte>)sent.Parties.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)parties))
				{
					if (!(await TrySend(c2, 0, 2285, parties, ct)))
					{
						continue;
					}
					sent.Parties = parties;
				}
			}
			if (run.IsNabel)
			{
				bool flag3;
				try
				{
					flag3 = await PublishNabel(run, c2, sent, ct);
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "NABEL", "Board publication skipped: " + ex.Message, c2.ConnectionId);
					flag3 = true;
				}
				if (!flag3)
				{
					continue;
				}
			}
			RaidWorldCn115.TimerValue[] array2 = Cn115RaidWorldProjection.Timers(run.RuntimePhase, sent.Timers.Keys.ToArray());
			foreach (RaidWorldCn115.TimerValue timer in array2)
			{
				if (WaitForMistMuLoadingAck(run, c2, timer))
				{
					continue;
				}
				(int Kind, int Key) timerKey = (Kind: timer.Kind, Key: timer.Key);
				if (!sent.Timers.TryGetValue(timerKey, out var value4) || value4 != timer.Deadline)
				{
					if (!(await TrySend(c2, 0, 583, RaidWorldCn115.EncodeTimer(timer), ct)))
					{
						break;
					}
					if (timer.Remaining == 0)
					{
						sent.Timers.Remove(timerKey);
					}
					else
					{
						sent.Timers[timerKey] = timer.Deadline;
					}
				}
			}
		}
	}

	private static bool LostRaidTransport(Exception ex, CancellationToken ct) => !ct.IsCancellationRequested &&
        ex is System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException;

	private async Task<bool> TrySend(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
        if (c.Disconnected.IsCancellationRequested) return false;
		try
		{
			await Cn115RaidRecruitment.Send(c, category, opcode, body, ct);
			return true;
		}
		catch (Exception ex) when (ex is IOException || LostRaidTransport(ex,ct))
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", $"Committed N/S{opcode} retained for retry: {ex.Message}", c.ConnectionId);
			return false;
		}
	}

	private void Schedule()
	{
		if (OperationGate != null && !stopping.IsCancellationRequested && (active.Count != 0 || votes.Count != 0) && loop == null)
		{
			loop = Tick();
		}
	}

	private async Task Tick()
	{
		using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromSeconds(1L), Clock);
		_ = 2;
		try
		{
			while (await timer.WaitForNextTickAsync(stopping.Token))
			{
				long queued = Clock.GetTimestamp();
				await OperationGate.WaitAsync(stopping.Token);
				double gate = Clock.GetElapsedTime(queued).TotalMilliseconds;
				try
				{
					await AdvanceAsync(stopping.Token);
				}
				catch (Exception ex) when (LostRaidTransport(ex,stopping.Token) || ex is InvalidDataException or IOException or ArgumentException or OverflowException or DbException or InvalidOperationException)
				{
					log.Write(ProtocolLogLevel.Warn, "RAID", "Raid scheduler retained state: " + ex.GetType().Name + ": " + ex.Message);
				}
				finally
				{
					OperationGate.Release();
				}
				if (gate >= 250.0)
				{
					log.Write(ProtocolLogLevel.Info, "RAID-SCHEDULER", FormattableString.Invariant($"Operation gate wait={gate:F1}ms"));
				}
			}
		}
		catch (OperationCanceledException) when (stopping.IsCancellationRequested)
		{
		}
	}

	public async ValueTask DisposeAsync()
	{
		await stopping.CancelAsync();
		if (loop != null)
		{
			await loop;
		}
		stopping.Dispose();
		if (Legacy != null)
		{
			await Legacy.DisposeAsync();
		}
	}

	private async Task ReconcileFinale(ModernRaidRun run, CancellationToken ct)
	{
		if (run.RaidId != 8 || adventure == null || bakalScene == null || run.State != ModernRaidRun.RunState.Fighting)
		{
			return;
		}
		PvfBakalEncounters.PalaceSettings palace = catalog[8].BakalEncounters.Palace;
		if (run.RuntimePhase.DungeonStates.GetValueOrDefault(palace.Dungeon) != "clear")
		{
			return;
		}
		byte? party = run.BakalFinaleParty ?? run.Parties.SingleOrDefault((ModernRaidRun.PartyState partyState) => partyState.Location == palace.Location)?.Party;
		if (!party.HasValue)
		{
			return;
		}
		ModernRaidRun.RecruitmentState recruitment = run.Recruitment;
		if ((object)recruitment == null)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot raid = raids.Find(recruitment.Key);
		if ((object)raid == null)
		{
			return;
		}
		string text = run.Id.ToString("N");
		(string, byte, int) key = (text, party.Value, palace.FinaleDungeon);
		if (rooms.ContainsKey(key))
		{
			return;
		}
		Cn115RaidDirectory.Member[] array = (from m in run.ActiveMembers
			where m.Party == party
			orderby m.Seat
			select raid.Members.Single((Cn115RaidDirectory.Member r) => r.Account == m.Account && r.Character == m.Character)).ToArray();
		if (array.Length == 0 || array.Any((Cn115RaidDirectory.Member m) => !Current(m) || !run.Owns(m.Account, m.Character, m.Connection.ConnectionId)))
		{
			return;
		}
		QuestAdventureProfile source = bakalScene(new PvfBakalNavigation.Destination(palace.FinaleDungeon, 0, palace.FinaleX, palace.FinaleY, 0, 0, 0, 0));
		RaidBattle battle = adventure.PrepareRaid(array, source, text, party.Value, checked((int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1));
		battle.ReturnSerial = run.Parties.Single((ModernRaidRun.PartyState partyState) => partyState.Party == party).ReturnSerial;
		int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == palace.FinaleX && r.Map.Prefix[1] == palace.FinaleY);
		if (num >= 0)
		{
			int[] bakalStartArea = battle.Profile.Rooms[num].BakalStartArea;
			if (bakalStartArea != null && bakalStartArea.Length == 4)
			{
				int x = bakalStartArea[0];
				int y = bakalStartArea[1];
				int width = bakalStartArea[2];
				int height = bakalStartArea[3];
				Cn115RaidDirectory.Member leader = array[0];
				SpecialDungeonOwner actor = new SpecialDungeonOwner(leader.Account, leader.Character);
				string text2 = $"finale:{party}:{process}";
				if ((object)runs.Execute(actor, text, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), delegate(ModernRaidRun next)
				{
					if (!next.BeginBakalFinale(leader.Character, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Bakal finale no longer owned");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return;
				}
				foreach (RaidBattle.Participant member in battle.Members)
				{
					member.State.Life = member.Connection.QuestAdventure?.Life;
				}
				rooms.Add(key, battle);
				Cn115QuestAdventure.BindRaid(battle, num, Placement(battle.Profile.Rooms[num], x, y, width, height));
				await Publish(runs.Find(actor, text, Clock.GetUtcNow()), ct);
				foreach (RaidBattle.Participant p in battle.Members)
				{
					try
					{
						await adventure.EnterRaidAsync(p, ct);
					}
					catch (IOException ex)
					{
						log.Write(ProtocolLogLevel.Warn, "RAID", "Committed finale retained: " + ex.Message, p.Connection.ConnectionId);
					}
				}
				return;
			}
		}
		throw new InvalidDataException("Missing authored Bakal finale start area");
	}

	public async Task<bool> HandleInaePartyAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		if ((object)snapshot != null)
		{
			RaidCommandCn115.CreateRequest options = snapshot.Options;
			if ((object)options != null && options.Raid == 13)
			{
				string runId = snapshot.RunId;
				if (runId != null)
				{
					byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length > 13)
					{
						try
						{
							ModernRaidRun modernRaidRun = OwnedRun(c, runId);
							bool flag = c.QuestAdventure != null;
							if (!flag)
							{
								ModernRaidRun.RunState state = modernRaidRun.State;
								bool flag2 = (uint)state <= 2u;
								flag = !flag2;
							}
							if (flag)
							{
								throw new InvalidDataException("Inae combat party requires its paid town roster");
							}
							ReadOnlySpan<byte> span = frame.Span;
							PartyCn115.CreateRequest request = PartyCn115.ParseCreate(Cn115PacketCipher.Transform(cn115KeyMaterial, 12, span.Slice(13), encrypt: false))with
							{
								Capacity = checked((byte)catalog[modernRaidRun.RaidId].RaidMemberMax)
							};
							if (await SendInaeParty(snapshot, modernRaidRun, request, ct))
							{
								await TrySend(c, 1, 12, new byte[1] { 1 }, ct);
							}
						}
						catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is InvalidOperationException) ? 1 : 0) != 0)
						{
							log.Write(ProtocolLogLevel.Warn, "INAE", "C12 rejected: " + ex.Message, c.ConnectionId);
							await TrySend(c, 1, 12, LegionCommandCn115.Failure(InaePartyWire.FailureCode), ct);
						}
						return true;
					}
				}
			}
		}
		return false;
	}

	private async Task<bool> SendInaeParty(Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, PartyCn115.CreateRequest request, CancellationToken ct)
	{
		Cn115RaidDirectory.Member[] array = (from m in raid.Members.Where(Current)
			where run.Owns(m.Account, m.Character, m.Connection.ConnectionId)
			select m).ToArray();
		byte seat = array.Single((Cn115RaidDirectory.Member m) => m.Character == run.Leader).Seat;
		byte[] body = PartyCn115.EncodeRoster((ushort)raid.Key, raid.Server, raid.Channel, request, array.Select((Cn115RaidDirectory.Member m) => new PartyCn115.Member(m.Seat, checked((ushort)m.Character), Convert.FromHexString(InaePartyWire.MemberHex))).ToArray(), seat, Convert.FromHexString(InaePartyWire.InfoHex), Convert.FromHexString(InaePartyWire.TailHex), default(ReadOnlySpan<byte>), 0, default(ReadOnlySpan<byte>));
		bool delivered = true;
		Cn115RaidDirectory.Member[] array2 = array;
		foreach (Cn115RaidDirectory.Member member in array2)
		{
			if (!(await TrySend(member.Connection, 0, 9, body, ct)))
			{
				delivered = false;
			}
		}
		return delivered;
	}

	public IEnumerable<(int Group, long Character)> ActiveInaeBindings(long account, DateTimeOffset now)
	{
		List<(int, long)> list = new List<(int, long)>();
		KeyValuePair<string, SpecialDungeonOwner>[] array = active.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<string, SpecialDungeonOwner> keyValuePair = array[i];
			var (text2, actor) = keyValuePair;
			ModernRaidRun modernRaidRun = runs.Find(actor, text2, now);
			if (modernRaidRun == null || !modernRaidRun.IsInae || modernRaidRun.Closed || modernRaidRun.State == ModernRaidRun.RunState.Failed)
			{
				continue;
			}
			PvfSingleDungeonCatalog.Group quota = modernRaidRun.InaeRules.AccountQuota;
			if ((object)quota != null && !(runs.AdmissionPeriod(actor, text2) != PvfSingleDungeonCatalog.Period(quota, now, admission.GameUtcOffset, admission.ResetClock)))
			{
				list.AddRange(from m in modernRaidRun.Members
					where m.Account == account
					select (Id: quota.Id, Character: m.Character));
			}
		}
		return list;
	}

	public void AttachInae(Func<int, QuestAdventureProfile> scene, Func<int, int, int, int, PvfInaeAdventure.Spawn> spawn)
	{
		if (inaeScene != null)
		{
			throw new InvalidOperationException("Inae scenes already attached");
		}
		inaeScene = scene;
		inaeSpawn = spawn;
	}

	private async Task<bool> HandleInaeAsync(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, string id, ushort opcode, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		bool scene = c.QuestAdventure?.Raid?.RunId == id;
		bool flag = !scene;
		if (flag)
		{
			bool flag2;
			switch (opcode)
			{
			case 15:
			case 16:
			case 2062:
			case 2069:
			case 2346:
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		if (adventure == null || inaeScene == null || inaeSpawn == null || frame.Length < 13)
		{
			return true;
		}
		try
		{
			ModernRaidRun run = OwnedRun(c, id);
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			if (run.State == ModernRaidRun.RunState.Fighting && Clock.GetUtcNow() > run.RuntimePhase.Now)
			{
				await Advance(id, owner, ct);
				run = OwnedRun(c, id);
			}
			byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
			switch (opcode)
			{
			case 2069:
			{
				if (array.Length < 13 || array.Length % 8 != 0 || !run.HasEnteredInae)
				{
					throw new InvalidDataException("Invalid Inae report extent");
				}
				int dungeon = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(5));
				int map = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(9));
				if (!run.Phase.Locations.Any((PvfModernRaidCatalog.Location l) => l.DungeonIndex == dungeon) || !inaeScene(dungeon).Rooms.Any((QuestAdventureRoom r) => r.Map.MapId == map))
				{
					throw new InvalidDataException("Inae report does not reference an authored battlefield");
				}
				await TrySend(c, 1, opcode, new byte[1] { 1 }, ct);
				return true;
			}
			case 46:
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure == null)
				{
					break;
				}
				RaidBattle raid2 = questAdventure.Raid;
				if (raid2 == null)
				{
					break;
				}
				string runId = raid2.RunId;
				if (runId == id)
				{
					if (run.RuntimePhase.DungeonStates.GetValueOrDefault((int)questAdventure.Profile.Id) != "open" || run.IsFinalResult)
					{
						await TrySend(c, 0, 35, DungeonRewardsCn115.NoCardCompletion(0u, 0u), ct);
					}
					return true;
				}
				break;
			}
			}
			if (run.State != ModernRaidRun.RunState.Fighting)
			{
				return true;
			}
			switch (opcode)
			{
			case 2059:
			{
				if (!scene || array.Length != 8)
				{
					break;
				}
				string key = $"inae-phase-revive:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)runs.Execute(owner, id, key, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
				{
					if (!next.ReviveInaePhase(owner.Character, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("No owned Inae phase revival");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) != null)
				{
					run = OwnedRun(c, id);
					if (run.DeadMembers.Contains(owner.Character))
					{
						throw new InvalidDataException("Inae revival replay belongs to an earlier death");
					}
					QuestAdventureState questAdventure2 = c.QuestAdventure;
					DungeonCharacterLife life = questAdventure2.Life;
					if ((object)life != null)
					{
						questAdventure2.Life = life with
						{
							Dead = false
						};
						await NotifyLifeAsync(c, questAdventure2, questAdventure2.Life, ct);
					}
					await TrySend(c, 1, opcode, InaeCn115.PhaseRevived(checked((ushort)owner.Character), 0), ct);
				}
				break;
			}
			case 2272:
			case 2273:
				if (scene)
				{
					await HandleInaeMapVote(c, run, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
					await Publish(OwnedRun(c, id), ct);
				}
				break;
			case 15:
			case 16:
				if (array.Length >= 4)
				{
					await EnterInaeDungeon(c, raid, run, BinaryPrimitives.ReadInt32LittleEndian(array), ct);
				}
				break;
			case 2062:
			{
				BakalBattleCn115.Crossing crossing = BakalBattleCn115.ParseCrossing(array);
				if (c.QuestAdventure?.Profile.Id == crossing.Dungeon)
				{
					await MoveInae(c, run, crossing.X, crossing.Y, Array.Empty<byte>(), opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
				}
				else
				{
					await EnterInaeDungeon(c, raid, run, crossing.Dungeon, ct, acknowledgeCross: true);
				}
				break;
			}
			case 37:
				if (scene)
				{
					RaidBattle.Participant p = c.QuestAdventure.Raid.Members.Single((RaidBattle.Participant participant2) => participant2.Connection == c);
					await adventure.LoadRaidAsync(p, ct);
					await NotifyPotionsAsync(c, ct);
					if (delivery.TryGetValue((id, c.ConnectionId), out Delivery value2))
					{
						value2.InaeLocations = null;
						value2.InaeObjects = null;
						value2.InaeDeadline = null;
					}
					await Publish(run, ct);
				}
				break;
			case 45:
				if (scene && array.Length == 128)
				{
					await MoveInae(c, run, array[0], array[1], MoveMapCn115.Placement(array), opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
				}
				break;
			case 2070:
				if (scene)
				{
					BakalBattleCn115.Movement movement = BakalBattleCn115.ParseMovement(array);
					await MoveInae(c, run, movement.X, movement.Y, movement.Placement, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
				}
				break;
			case 2346:
			{
				if (!scene)
				{
					break;
				}
				InaeCn115.Movement move = InaeCn115.ParseMovement(array);
				QuestAdventureState questAdventure3 = c.QuestAdventure;
				if (questAdventure3.Loaded)
				{
					PvfModernRaidCatalog.Location target = run.InaeLocationAt((int)questAdventure3.Profile.Id, move.X, move.Y);
					if ((object)target != null)
					{
						string key3 = $"inae-intrusion:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
						if ((object)runs.Execute(owner, id, key3, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
						{
							if (!next.ReserveInaeMove(owner.Character, target.Index, move.NativeFlag, Clock.GetUtcNow()))
							{
								throw new InvalidDataException("Inae intrusion is not available");
							}
							return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) != null)
						{
							await TrySend(c, 1, 2346, InaeCn115.MovementResult(move), ct);
							await Publish(OwnedRun(c, id), ct);
						}
						break;
					}
				}
				throw new InvalidDataException("Invalid Inae intrusion destination");
			}
			case 2307:
				if (scene)
				{
					InaeCn115.Rigidity report = InaeCn115.ParseRigidity(array);
					string key2 = $"inae-rigidity:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
					if ((object)runs.Execute(owner, id, key2, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
					{
						if (!next.RigidityInae(owner.Character, report.Object, report.Percent, report.NativeState, Clock.GetUtcNow()))
						{
							throw new InvalidDataException("Unowned or stale Inae rigidity");
						}
						return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) != null)
					{
						await TrySend(c, 1, opcode, new byte[1] { 1 }, ct);
						await Publish(OwnedRun(c, id), ct);
					}
				}
				break;
			case 2305:
				if (scene)
				{
					RaidObjectDamageCn115.Damage report2 = RaidObjectDamageCn115.ParseDamage(array);
					string key5 = $"inae-damage:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
					if ((object)runs.Execute(owner, id, key5, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
					{
						if (!next.DamageInae(owner.Character, report2.Object, report2.Monster, report2.Total, Clock.GetUtcNow()))
						{
							throw new InvalidDataException("Unowned or stale Inae damage");
						}
						return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) != null)
					{
						await TrySend(c, 1, opcode, new byte[1] { 1 }, ct);
						await Publish(OwnedRun(c, id), ct);
					}
				}
				break;
			case 654:
				if (scene)
				{
					BakalBattleCn115.SymbolChange change = BakalBattleCn115.ParseSymbolChange(array);
					string key4 = $"inae-symbol:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
					if ((object)runs.Execute(owner, id, key4, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
					{
						if (!next.ApplyInaeSymbol(owner.Character, change.Id, change.Value, change.Operation, Clock.GetUtcNow()))
						{
							throw new InvalidDataException("Inae symbol is not an authored callback of the owned room");
						}
						return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) != null)
					{
						await Publish(OwnedRun(c, id), ct);
					}
				}
				break;
			case 39:
				if (scene)
				{
					int num = array.Length;
					if (num >= 88 && num <= 512)
					{
						await InaeMonsterDied(c, run, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
					}
				}
				break;
			case 42:
				if (scene && array.Length == 0)
				{
					RaidBattle.Participant value = c.QuestAdventure.Raid.Members.Single((RaidBattle.Participant participant2) => participant2.Connection == c);
					string text = $"inae-retreat:{process}:{c.ConnectionId}:{++tick}";
					if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
					{
						if (!next.RetreatInae(owner.Character, Clock.GetUtcNow()))
						{
							throw new InvalidDataException("Inae retreat changed");
						}
						return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) != null)
					{
						roomReturns[(id, owner.Character)] = value;
						roomReturnAcknowledgements.Add((id, owner.Character));
						await RetryRooms(ct);
						await Publish(OwnedRun(c, id), ct);
					}
				}
				break;
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "INAE", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
			if (opcode == 2346)
			{
				await TrySend(c, 1, opcode, InaeCn115.MovementRejected(), ct);
			}
			else
			{
				ushort num2 = opcode;
				if ((num2 == 2059 || (uint)(num2 - 2272) <= 1u) ? true : false)
				{
					await TrySend(c, 1, opcode, LegionCommandCn115.Failure(InaePartyWire.FailureCode), ct);
				}
				else if (opcode == 2062)
				{
					await TrySend(c, 1, opcode, LegionCommandCn115.Failure(InaePartyWire.FailureCode), ct);
				}
				else
				{
					num2 = opcode;
					if ((num2 == 45 || num2 == 2070) ? true : false)
					{
						RaidBattle.Participant participant = c.QuestAdventure?.Raid?.Members.SingleOrDefault((RaidBattle.Participant participant2) => participant2.Connection == c);
						if (participant != null)
						{
							participant.State.Loaded = false;
							await adventure.SendRaidRoomAsync(participant, retry: true, ct);
						}
					}
				}
			}
		}
		return true;
	}

	private async Task EnterInaeDungeon(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, int dungeon, CancellationToken ct, bool acknowledgeCross = false)
	{
		string id = run.Id.ToString("N");
		long character = c.Session.SelectedCharacterId.Value;
		if (run.RuntimePhase.DungeonStates.GetValueOrDefault(dungeon) != "open")
		{
			throw new InvalidDataException("Inae floor is not open");
		}
		(string, byte, int) key = (id, 1, dungeon);
		if (!rooms.TryGetValue(key, out RaidBattle value))
		{
			Cn115RaidDirectory.Member[] members = (from m in run.ActiveMembers
				where raid.Members.Any((Cn115RaidDirectory.Member r) => r.Character == m.Character && r.Connection != null)
				orderby m.Seat
				select raid.Members.Single((Cn115RaidDirectory.Member r) => r.Character == m.Character)with
				{
					Party = 1
				}).ToArray();
			value = adventure.PrepareRaid(members, inaeScene(dungeon), id, 1, checked((int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1), preserveSeats: true);
			value.IndependentRooms = true;
			rooms.Add(key, value);
		}
		RaidBattle.Participant participant = value.Members.SingleOrDefault((RaidBattle.Participant p) => p.Character == character && p.Account == c.Session.AccountId);
		if (participant == null)
		{
			ModernRaidRun.Member member = run.ActiveMembers.Single((ModernRaidRun.Member m) => m.Character == character && m.Account == c.Session.AccountId && m.Connection == c.ConnectionId);
			QuestAdventureState state = new QuestAdventureState(value.Profile)
			{
				RunId = value.Members[0].State.RunId,
				Raid = value,
				PartySeat = member.Seat
			};
			participant = new RaidBattle.Participant(member.Account, member.Character, member.Seat, c, state);
			value.Roster.Add(participant);
			c.NextOrdinaryMonster = value.Members.Max((RaidBattle.Participant p) => p.Connection.NextOrdinaryMonster);
		}
		if (participant.Connection != c)
		{
			participant = Cn115QuestAdventure.RebindRaid(value, c, bind: false);
		}
		if (c.QuestAdventure == participant.State)
		{
			if (acknowledgeCross)
			{
				await TrySend(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct);
			}
			return;
		}
		bool flag = run.InaeVisits.Count == 0 || value.Members.Any((RaidBattle.Participant p) => p.Connection.QuestAdventure?.Raid?.RunId == id && p.Connection.QuestAdventure.Profile.Id != dungeon && run.RuntimePhase.DungeonStates.GetValueOrDefault((int)p.Connection.QuestAdventure.Profile.Id) == "close");
		RaidBattle.Participant[] entering = (flag ? value.Members.Where((RaidBattle.Participant p) => p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character && run.Owns(p.Account, p.Character, p.Connection.ConnectionId) && !p.Connection.Disconnected.IsCancellationRequested && p.Connection.QuestAdventure != p.State).ToArray() : new RaidBattle.Participant[1] { participant });
		int num = 0;
		if (run.InaeVisits.TryGetValue(character, out ModernRaidRun.InaeVisit value2))
		{
			PvfModernRaidCatalog.Location previous = run.InaeLocation(value2.Location);
			if ((object)previous != null && previous.DungeonIndex == dungeon)
			{
				num = Array.FindIndex(value.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == previous.Coordinates[0] && r.Map.Prefix[1] == previous.Coordinates[1]);
			}
		}
		if (num < 0)
		{
			throw new InvalidDataException("Inae saved location is missing");
		}
		QuestAdventureRoom room = value.Profile.Rooms[num];
		PvfModernRaidCatalog.Location location = run.InaeLocationAt(dungeon, room.Map.Prefix[0], room.Map.Prefix[1]) ?? throw new InvalidDataException("Inae entry room has no location");
		SpecialDungeonOwner actor = new SpecialDungeonOwner(c.Session.AccountId.Value, character);
		string text = $"inae-enter:{process}:{c.ConnectionId}:{++tick}";
		if ((object)runs.Execute(actor, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
		{
			RaidBattle.Participant[] array3 = entering;
			foreach (RaidBattle.Participant participant3 in array3)
			{
				if (!next.EnterInae(participant3.Character, location.Index, checked((int)room.Map.MapId), Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Inae entry no longer available");
				}
			}
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		Dictionary<long, bool> fromTown = entering.ToDictionary((RaidBattle.Participant p) => p.Character, (RaidBattle.Participant p) => p.Connection.QuestAdventure == null);
		RaidBattle.Participant[] array = entering;
		foreach (RaidBattle.Participant participant2 in array)
		{
			GameConnectionState connection = participant2.Connection;
			QuestAdventureState questAdventure = connection.QuestAdventure;
			participant2.State.Life = ((questAdventure != null && run.RuntimePhase.DungeonStates.GetValueOrDefault((int)questAdventure.Profile.Id) != "close") ? questAdventure.Life : null);
			SetInaeRoom(participant2, num, Array.Empty<byte>());
			connection.QuestAdventure = participant2.State;
			connection.QuestDungeonMenu = false;
			connection.PendingQuestContinuation = null;
			connection.PreviousQuestSettlement = null;
			if (fromTown[participant2.Character])
			{
				inaeTownEntries.Add((id, participant2.Character));
			}
		}
		run = OwnedRun(c, id);
		PrepareInaeActors(run, value);
		if (acknowledgeCross)
		{
			await TrySend(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct);
		}
		RaidBattle.Participant[] array2 = entering;
		foreach (RaidBattle.Participant member2 in array2)
		{
			try
			{
				await adventure.EnterInaeRaidAsync(member2, !fromTown[member2.Character], ct);
				inaeTownEntries.Remove((id, member2.Character));
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "INAE", "Committed entry retained: " + ex.Message, member2.Connection.ConnectionId);
			}
		}
		await Publish(run, ct);
	}

	private async Task MoveInae(GameConnectionState c, ModernRaidRun run, int x, int y, byte[] placement, ushort opcode, ushort sequence, byte[] identity, CancellationToken ct)
	{
		QuestAdventureState state = c.QuestAdventure;
		RaidBattle battle = state.Raid;
		RaidBattle.Participant participant = battle.Members.Single((RaidBattle.Participant p) => p.Connection == c && p.State == state);
		SpecialDungeonOwner owner = new SpecialDungeonOwner(participant.Account, participant.Character);
		string key = $"inae-move:{process}:{c.ConnectionId}:{opcode}:{sequence}";
		if ((object)runs.Receipt(owner, battle.RunId, key, identity) != null)
		{
			if (opcode == 2062)
			{
				await TrySend(c, 1, opcode, BakalBattleCn115.CrossingAccepted(), ct);
			}
			state.Loaded = false;
			await adventure.SendRaidRoomAsync(participant, retry: true, ct);
			return;
		}
		if (!state.Loaded)
		{
			throw new InvalidDataException("Inae room has not loaded");
		}
		int target = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
		if (target < 0)
		{
			throw new InvalidDataException("Inae target is outside its maze");
		}
		if (target == state.Room)
		{
			if (opcode == 2062)
			{
				await TrySend(c, 1, opcode, BakalBattleCn115.CrossingAccepted(), ct);
			}
			state.Loaded = false;
			await adventure.SendRaidRoomAsync(participant, retry: true, ct);
			return;
		}
		bool reserved = run.InaePendingMoves.TryGetValue(participant.Character, out ModernRaidRun.InaePendingMove value) && run.InaeLocationAt((int)battle.Profile.Id, x, y)?.Index == value.TargetLocation;
		if ((object)value != null && !reserved)
		{
			throw new InvalidDataException("Another Inae intrusion is pending");
		}
		if (!reserved)
		{
			QuestAdventureRoom currentRoom = state.CurrentRoom;
			int num = x - currentRoom.Map.Prefix[0];
			int num2 = y - currentRoom.Map.Prefix[1];
			(int, int) tuple;
			switch (num)
			{
			case -1:
				if (num2 != 0)
				{
					goto default;
				}
				tuple = (4, 1);
				break;
			case 1:
				if (num2 != 0)
				{
					goto default;
				}
				tuple = (1, 4);
				break;
			case 0:
				if (num2 != -1)
				{
					if (num2 != 1)
					{
						goto default;
					}
					tuple = (8, 2);
					break;
				}
				tuple = (2, 8);
				break;
			default:
				tuple = (0, 0);
				break;
			}
			(int, int) tuple2 = tuple;
			int item = tuple2.Item1;
			int item2 = tuple2.Item2;
			bool num3 = item != 0 && (currentRoom.Doors & item) != 0 && (battle.Profile.Rooms[target].Doors & item2) != 0;
			bool flag = currentRoom.WarpTargets.Any(delegate(int[] w)
			{
				if (w != null && w.Length == 2)
				{
					int num4 = w[0];
					int num5 = w[1];
					if (num4 == x)
					{
						return num5 == y;
					}
				}
				return false;
			});
			if (!num3 && !flag)
			{
				throw new InvalidDataException("No authored Inae door or warp");
			}
		}
		PvfModernRaidCatalog.Location location = run.InaeLocationAt((int)battle.Profile.Id, x, y);
		if ((object)location == null && !reserved && run.InaeVisits.TryGetValue(participant.Character, out ModernRaidRun.InaeVisit value2))
		{
			location = run.InaeLocation(value2.Location);
		}
		if ((object)location == null || location.DungeonIndex != battle.Profile.Id)
		{
			throw new InvalidDataException("No owned Inae location");
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(owner, battle.RunId, key, identity, Clock.GetUtcNow(), delegate(ModernRaidRun next)
		{
			bool flag2 = (reserved ? next.CompleteInaeMove(owner.Character, location.Index, (int)battle.Profile.Rooms[target].Map.MapId, Clock.GetUtcNow()) : next.EnterInae(owner.Character, location.Index, (int)battle.Profile.Rooms[target].Map.MapId, Clock.GetUtcNow()));
			return new ModernRaidRunStore.Transition(new byte[1] { flag2 ? ((byte)1) : ((byte)0) }, Array.Empty<SpecialDungeonEconomy>());
		});
		if ((object)specialDungeonCommitResult != null)
		{
			byte[] response = specialDungeonCommitResult.Response;
			if (response == null || response.Length != 1 || response[0] != 1)
			{
				throw new InvalidDataException("Inae destination is no longer available");
			}
			SetInaeRoom(participant, target, placement);
			run = OwnedRun(c, battle.RunId);
			PrepareInaeActors(run, battle);
			if (opcode == 2062)
			{
				await TrySend(c, 1, opcode, BakalBattleCn115.CrossingAccepted(), ct);
			}
			await adventure.SendRaidRoomAsync(participant, retry: true, ct);
			await Publish(run, ct);
		}
	}

	private static void SetInaeRoom(RaidBattle.Participant participant, int target, byte[] placement)
	{
		QuestAdventureState state = participant.State;
		state.Room = target;
		state.Layer = -1;
		state.Loaded = false;
		QuestAdventureRoom currentRoom = state.CurrentRoom;
		int[] bakalStartArea = currentRoom.BakalStartArea;
		state.RaidPlacement = ((placement.Length == 18) ? placement.ToArray() : ((bakalStartArea.Length == 4) ? Placement(currentRoom, bakalStartArea[0], bakalStartArea[1], bakalStartArea[2], bakalStartArea[3]) : Array.Empty<byte>()));
		participant.RoomSent = false;
		participant.Spawned.Clear();
	}

	private void PrepareInaeActors(ModernRaidRun run, RaidBattle battle)
	{
		foreach (RaidBattle.Actor actor in battle.Actors)
		{
			ModernRaidPhase.InaeObject value3;
			if (actor.Monster.StartsWith("inae-wave:", StringComparison.Ordinal))
			{
				int value = int.Parse(actor.Monster.Substring("inae-wave:".Length), CultureInfo.InvariantCulture);
				actor.Defeated = !run.RuntimePhase.InaeEncounters.TryGetValue(actor.Location, out ModernRaidPhase.InaeEncounter value2) || value2.Generation != actor.Generation || value2.Dead.Contains(value);
			}
			else if (!run.RuntimePhase.InaeObjects.TryGetValue(actor.Monster, out value3) || value3.Generation != actor.Generation || value3.Dead || !value3.Placed)
			{
				actor.Defeated = true;
			}
		}
		foreach (ModernRaidPhase.InaeObject o in run.RuntimePhase.InaeObjects.Values.Where((ModernRaidPhase.InaeObject inaeObject) => inaeObject.Placed && !inaeObject.Dead))
		{
			PvfModernRaidCatalog.Location location = run.InaeLocation(o.Location);
			if (location.DungeonIndex != battle.Profile.Id)
			{
				continue;
			}
			int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == location.Coordinates[0] && r.Map.Prefix[1] == location.Coordinates[1]);
			if (num < 0)
			{
				throw new InvalidDataException("Inae object has no authored room");
			}
			int[] monsters = run.InaeRules.Objects[o.Id].Monsters;
			foreach (int monster in monsters)
			{
				if (battle.Actors.Any((RaidBattle.Actor a) => a.Monster == o.Id && a.Generation == o.Generation && a.Wire.Code == monster))
				{
					continue;
				}
				int num3 = battle.Members.Max((RaidBattle.Participant p) => Math.Max(p.Connection.NextOrdinaryMonster, checked((int)p.Character + 1)));
				if (num3 > 65535)
				{
					throw new InvalidDataException("Inae actor budget exhausted");
				}
				foreach (RaidBattle.Participant member in battle.Members)
				{
					member.Connection.NextOrdinaryMonster = num3 + 1;
				}
				StartMapCn115.Body map = battle.Profile.Rooms[num].Map;
				PvfInaeAdventure.Spawn spawn = inaeSpawn((int)map.MapId, monster, battle.Profile.BasisLevel, 0);
				battle.Actors.Add(new RaidBattle.Actor(o.Location, o.Generation, o.Id, num, new BakalBattleCn115.Monster((sbyte)map.Prefix[0], (sbyte)map.Prefix[1], num3, spawn.Monster, spawn.Level, spawn.Rank, spawn.X, spawn.Y)
				{
					NativeTail = projection.InaeSpawnNativeTail
				}));
			}
		}
		foreach (ModernRaidPhase.InaeEncounter wave in run.RuntimePhase.InaeEncounters.Values)
		{
			PvfModernRaidCatalog.Location location2 = run.InaeLocation(wave.Location);
			if (location2.DungeonIndex != battle.Profile.Id)
			{
				continue;
			}
			int num4 = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == location2.Coordinates[0] && r.Map.Prefix[1] == location2.Coordinates[1]);
			if (num4 < 0)
			{
				throw new InvalidDataException("Inae encounter has no authored room");
			}
			for (int num5 = 0; num5 < wave.Monsters.Length; num5++)
			{
				string name = "inae-wave:" + num5;
				if (wave.Dead.Contains(num5) || battle.Actors.Any((RaidBattle.Actor a) => a.Location == wave.Location && a.Generation == wave.Generation && a.Monster == name))
				{
					continue;
				}
				int num6 = battle.Members.Max((RaidBattle.Participant p) => Math.Max(p.Connection.NextOrdinaryMonster, checked((int)p.Character + 1)));
				if (num6 > 65535)
				{
					throw new InvalidDataException("Inae actor budget exhausted");
				}
				foreach (RaidBattle.Participant member2 in battle.Members)
				{
					member2.Connection.NextOrdinaryMonster = num6 + 1;
				}
				StartMapCn115.Body map2 = battle.Profile.Rooms[num4].Map;
				PvfInaeAdventure.Spawn spawn2 = inaeSpawn((int)map2.MapId, wave.Monsters[num5], battle.Profile.BasisLevel, num5);
				battle.Actors.Add(new RaidBattle.Actor(wave.Location, wave.Generation, name, num4, new BakalBattleCn115.Monster((sbyte)map2.Prefix[0], (sbyte)map2.Prefix[1], num6, spawn2.Monster, spawn2.Level, spawn2.Rank, spawn2.X, spawn2.Y)
				{
					NativeTail = projection.InaeSpawnNativeTail
				}));
			}
		}
	}

	private async Task InaeMonsterDied(GameConnectionState c, ModernRaidRun run, ushort actor, CancellationToken ct)
	{
		QuestAdventureState state = c.QuestAdventure;
		RaidBattle battle = state.Raid;
		if (!state.Loaded)
		{
			return;
		}
		RaidBattle.Actor enemy = battle.Actors.SingleOrDefault((RaidBattle.Actor a) => a.Room == state.Room && a.Wire.Actor == actor);
		if ((object)enemy != null && !enemy.Defeated)
		{
			string text = $"inae-kill:{enemy.Monster}:{enemy.Generation}";
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!(enemy.Monster.StartsWith("inae-wave:", StringComparison.Ordinal) ? next.KillInaeWave(owner.Character, enemy.Location, enemy.Generation, int.Parse(enemy.Monster.Substring("inae-wave:".Length), CultureInfo.InvariantCulture), Clock.GetUtcNow()) : next.KillInae(owner.Character, enemy.Monster, enemy.Generation, Clock.GetUtcNow())))
				{
					throw new InvalidDataException("Inae enemy no longer belongs to this room generation");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			enemy.Defeated = true;
		}
		else if ((object)enemy == null && !state.CurrentRoom.Map.Records.Any((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor))
		{
			return;
		}
		state.Dead.Add(actor);
		foreach (RaidBattle.Participant item in battle.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && p.Connection.QuestAdventure == p.State && p.State.Loaded))
		{
			await adventure.LegionDeathAsync(item.Connection, actor, ct);
		}
		run = OwnedRun(c, battle.RunId);
		await ReconcileInaeRooms(run, ct);
		await Publish(run, ct);
	}

	private async Task ReconcileInaeRooms(ModernRaidRun run, CancellationToken ct)
	{
		if (!run.IsInae || adventure == null)
		{
			return;
		}
		string id = run.Id.ToString("N");
		await ProcessInaeMapVotes(run, ct);
		ModernRaidRun.RecruitmentState recruitment = run.Recruitment;
		if ((object)recruitment != null)
		{
			Cn115RaidDirectory.Snapshot raid = raids.Find(recruitment.Key);
			if ((object)raid != null)
			{
				GameConnectionState leader = raid.Members.FirstOrDefault((Cn115RaidDirectory.Member m) => m.Character == run.Leader && Current(m))?.Connection;
				if (leader != null)
				{
					run = OwnedRun(leader, id);
					if (run.State == ModernRaidRun.RunState.Fighting && (!run.HasEnteredInae || (run.RuntimePhase.Symbol("upper floor clear movie end") != 0 && run.InaeVisits.Values.Any((ModernRaidRun.InaeVisit v) => run.RuntimePhase.DungeonStates.GetValueOrDefault(run.InaeLocation(v.Location).DungeonIndex) == "close"))))
					{
						await Publish(run, ct);
						bool flag = !run.HasEnteredInae;
						if (flag)
						{
							flag = !(await SendInaeParty(raid, run, new PartyCn115.CreateRequest(0, 0, "Party : 1"u8.ToArray(), checked((byte)catalog[run.RaidId].RaidMemberMax), 0u, 0, 0, 0, 0, 0, new byte[8] { 7, 7, 7, 7, 7, 7, 7, 7 }, 0u, 0u, 0, 0, 0u), ct));
						}
						if (flag)
						{
							return;
						}
						int dungeon = run.Phase.Locations.Select((PvfModernRaidCatalog.Location l) => l.DungeonIndex).Distinct().Single((int d) => run.RuntimePhase.DungeonStates.GetValueOrDefault(d) == "open");
						await EnterInaeDungeon(leader, raid, run, dungeon, ct);
						run = OwnedRun(leader, id);
					}
				}
			}
		}
		KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle>[] array = rooms.Where<KeyValuePair<(string, byte, int), RaidBattle>>((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> p) => p.Key.Run == id).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> pair = array[num];
			RaidBattle battle = pair.Value;
			ModernRaidRun.RunState state = run.State;
			if ((uint)(state - 1) > 1u)
			{
				foreach (RaidBattle.Participant item in battle.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State))
				{
					if (run.IsFinalResult && run.State != ModernRaidRun.RunState.Failed && !run.MovieFinished.Contains(item.Character))
					{
						if (delivery.TryGetValue((id, item.Connection.ConnectionId), out Delivery value))
						{
							await PublishInae(run, item.Connection, value, ct);
						}
					}
					else
					{
						roomReturns[(id, item.Character)] = item;
						inaeTownEntries.Remove((id, item.Character));
					}
				}
				if (!battle.Members.Any((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && !roomReturns.ContainsKey((id, p.Character))))
				{
					rooms.Remove(pair.Key);
				}
				continue;
			}
			PrepareInaeActors(run, battle);
			foreach (RaidBattle.Participant participant in battle.Members.Where((RaidBattle.Participant p) => p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character && p.Connection.QuestAdventure == p.State && !p.Connection.Disconnected.IsCancellationRequested))
			{
				if (!run.InaeVisits.TryGetValue(participant.Character, out ModernRaidRun.InaeVisit visit))
				{
					continue;
				}
				PvfModernRaidCatalog.Location location = run.InaeLocation(visit.Location);
				if ((object)location != null && location.DungeonIndex == battle.Profile.Id && visit.Map != participant.State.CurrentRoom.Map.MapId)
				{
					int target = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == location.Coordinates[0] && r.Map.Prefix[1] == location.Coordinates[1]);
					if (target < 0)
					{
						throw new InvalidDataException("Inae forced destination is absent from the maze");
					}
					SpecialDungeonOwner actor = new SpecialDungeonOwner(participant.Account, participant.Character);
					string text = $"inae-placement:{participant.Character}:{visit.Serial}";
					if ((object)runs.Execute(actor, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
					{
						if (!next.ConfirmInaePlacement(participant.Character, visit.Serial, (int)battle.Profile.Rooms[target].Map.MapId))
						{
							throw new InvalidDataException("Inae forced placement changed");
						}
						return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) != null)
					{
						SetInaeRoom(participant, target, Array.Empty<byte>());
						await adventure.SendRaidRoomAsync(participant, retry: true, ct);
					}
				}
			}
			foreach (RaidBattle.Participant item2 in battle.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && p.State.Loaded && !p.Connection.Disconnected.IsCancellationRequested))
			{
				await adventure.SpawnRaidActorsAsync(item2, ct);
			}
		}
		await RetryRooms(ct);
	}

	private async Task PublishInae(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		if (run.State == ModernRaidRun.RunState.Countdown)
		{
			return;
		}
		await PublishInaeProgress(run, c, sent, ct);
		DateTimeOffset? deadline = run.Deadline;
		if (deadline.HasValue)
		{
			DateTimeOffset deadline2 = deadline.GetValueOrDefault();
			if (sent.InaeDeadline != deadline2 && await TrySend(c, 0, 584, projection.LegacyClock(checked((byte)run.PhaseIndex), deadline2, Clock.GetUtcNow()), ct))
			{
				sent.InaeDeadline = deadline2;
			}
		}
		ModernRaidRun.PartyState partyState = run.Parties.Single();
		byte[] coins = InaeCn115.EncodePhaseCoins(partyState.CoinsUsed, partyState.CoinsGranted);
		if ((sent.InaeCoins == null || !((ReadOnlySpan<byte>)sent.InaeCoins.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)coins)) && await TrySend(c, 0, 766, coins, ct))
		{
			sent.InaeCoins = coins;
		}
		int floor = ((c.QuestAdventure?.Raid?.RunId == run.Id.ToString("N")) ? ((int)c.QuestAdventure.Profile.Id) : run.Phase.Locations.Select((PvfModernRaidCatalog.Location l) => l.DungeonIndex).First((int d) => run.RuntimePhase.DungeonStates.GetValueOrDefault(d) == "open" || run.IsFinalResult));
		byte[] locations = InaeCn115.EncodeLocations(run.Phase.Locations.Where((PvfModernRaidCatalog.Location l) => l.DungeonIndex == floor).Select(delegate(PvfModernRaidCatalog.Location l)
		{
			ModernRaidPhase.InaeObject[] source = run.RuntimePhase.InaeObjects.Values.Where((ModernRaidPhase.InaeObject o) => o.Location == l.Index).ToArray();
			ModernRaidPhase.InaeObject inaeObject = source.FirstOrDefault((ModernRaidPhase.InaeObject o) => o.Placed);
			int num = (((object)inaeObject != null) ? run.InaeRules.Objects[inaeObject.Id].Type : 0);
			int reservedObject = (from o in source
				where !o.Placed
				select run.InaeRules.Objects[o.Id].Type).FirstOrDefault();
			if (num == 0 && run.RuntimePhase.InaeEncounters.TryGetValue(l.Index, out ModernRaidPhase.InaeEncounter value) && value.Dead.Length < value.Monsters.Length)
			{
				num = run.InaeRules.Objects[l.CreatableObject].Type;
			}
			int num2 = run.InaeVisits.Values.Count((ModernRaidRun.InaeVisit v) => v.Location == l.Index && run.ActiveMembers.Any((ModernRaidRun.Member m) => m.Character == v.Character && !m.DisconnectedAt.HasValue));
			string valueOrDefault = run.RuntimePhase.LocationStates.GetValueOrDefault(l.Index);
			int num3 = ((valueOrDefault == "blocked") ? 2 : ((!(valueOrDefault == "cleared")) ? (((object)inaeObject != null && inaeObject.Dead) ? 3 : ((l.Type == "RESTRICT LOCATION") ? 1 : 0)) : 3));
			int state = num3;
			PvfInaeCatalog.Group obj = (((object)inaeObject == null) ? null : run.InaeRules.GroupFor(inaeObject.Id));
			bool flag = (object)obj != null && obj.PenaltyGroups.Contains(run.RuntimePhase.Symbol("penalty group")) && (obj.OccupyPenalty || num2 == 0);
			return new InaeCn115.Location(l.Index, num, reservedObject, state, flag ? ((byte)1) : ((byte)0), num2);
		}).ToArray());
		if ((sent.InaeLocations == null || !((ReadOnlySpan<byte>)sent.InaeLocations.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)locations)) && await TrySend(c, 0, 2753, locations, ct))
		{
			sent.InaeLocations = locations;
		}
		byte[] objects = InaeCn115.EncodeObjects(run.RuntimePhase.InaeObjects.Values.Select(delegate(ModernRaidPhase.InaeObject o)
		{
			long[] array = new long[10];
			array[0] = run.InaeRules.Objects[o.Id].StaticHp;
			array[2] = array[0] - o.Hp;
			return new InaeCn115.Object(run.InaeRules.Objects[o.Id].Type, array, -1, o.Location, projection.InaeObjectNativeFlag, !o.Placed)
			{
				RigidityPercent = o.RigidityPercent,
				RigidityNativeState = o.RigidityNativeState
			};
		}).ToArray());
		if ((sent.InaeObjects == null || !((ReadOnlySpan<byte>)sent.InaeObjects.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)objects)) && await TrySend(c, 0, 2754, objects, ct))
		{
			sent.InaeObjects = objects;
		}
	}

	public Task<bool> HandleInaeLeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return HandleLeaveAsync(c, frame, ct);
	}

	public async Task ReleasePreviousChannelAsync(GameConnectionState c, ushort sequence, byte[] identity, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot snapshot = raids.FindPreviousChannelMembership(c);
		if ((object)snapshot == null)
		{
			return;
		}
		string runId = snapshot.RunId;
		if (runId != null && catalog.Entries.ContainsKey(snapshot.Options.Raid) && c.QuestTownId.HasValue && c.QuestAdventure == null && !c.PendingReturnTownCharacterId.HasValue)
		{
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			if ((object)runs.Execute(owner, runId, $"channel-create:{process}:{c.ConnectionId}:{sequence}", identity, Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!next.WithdrawMember(owner.Character, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Earned raid result cannot be discarded by channel creation");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Previous raid departure conflicted");
			}
			ModernRaidRun modernRaidRun = runs.Find(owner, runId, Clock.GetUtcNow());
			if (modernRaidRun.Closed)
			{
				raids.ReleaseRun(runId);
				active.Remove(runId);
			}
			else
			{
				raids.SynchronizeRun(modernRaidRun);
				await Publish(modernRaidRun, ct);
			}
			log.Write(ProtocolLogLevel.Info, "RAID", "Previous channel membership withdrawn before C656", c.ConnectionId);
		}
	}

	public async Task<bool> HandleLeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (accountId.HasValue)
		{
			long account = accountId.GetValueOrDefault();
			accountId = c.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long actor = accountId.GetValueOrDefault();
				byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length == 21)
				{
					(long, long, ushort) key = (c.ConnectionId, actor, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
					bool flag = modernLeaves.TryGetValue(key, out LeaveDelivery value);
					Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
					if (!flag && (snapshot?.RunId == null || !catalog.Entries.ContainsKey(snapshot.Options.Raid)))
					{
						return false;
					}
					try
					{
						byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 657, frame.Span.Slice(13), encrypt: false);
						if (RaidCommandCn115.ParseLeave(array) != actor || c.PendingReturnTownCharacterId.HasValue)
						{
							goto IL_01d8;
						}
						QuestAdventureState questAdventure = c.QuestAdventure;
						if (questAdventure != null && (questAdventure.Raid?.RunId != snapshot?.RunId || adventure == null))
						{
							goto IL_01d8;
						}
						if (flag)
						{
							if (!((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value.Body))
							{
								throw new InvalidDataException("Raid departure replay differs");
							}
							if ((object)snapshot != null && snapshot.Key != value.Raid)
							{
								return true;
							}
							value.Delivered = false;
						}
						else
						{
							string runId = snapshot.RunId;
							if (snapshot.Options.Raid != 11)
							{
								OwnedRun(c, runId);
							}
							else
							{
								OwnedMistRun(c, runId);
							}
							if ((object)runs.Execute(new SpecialDungeonOwner(account, actor), runId, $"raid-leave:{process}:{c.ConnectionId}:{key.Item3}", array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
							{
								if (!next.WithdrawMember(actor, Clock.GetUtcNow()))
								{
									throw new InvalidDataException("Earned raid result cannot be discarded by departure");
								}
								return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) == null)
							{
								return true;
							}
							ModernRaidRun modernRaidRun = runs.Find(new SpecialDungeonOwner(account, actor), runId, Clock.GetUtcNow());
							if (modernRaidRun.Closed)
							{
								raids.ReleaseRun(runId);
								active.Remove(runId);
							}
							else
							{
								raids.SynchronizeRun(modernRaidRun);
							}
							RaidBattle battle = c.QuestAdventure?.Raid;
							if (battle != null)
							{
								RaidBattle.Participant participant = battle.Members.Single((RaidBattle.Participant m) => m.Account == account && m.Character == actor);
								roomReturns[(runId, actor)] = participant;
								battle.Roster.Remove(participant);
								if (battle.Members.Count == 0)
								{
									(string, byte, int)[] array2 = (from p in rooms
										where p.Value == battle
										select p.Key).ToArray();
									foreach ((string, byte, int) key2 in array2)
									{
										rooms.Remove(key2);
									}
								}
							}
							value = new LeaveDelivery(c, account, actor, array, snapshot.Key);
							modernLeaves.Add(key, value);
							if (!modernRaidRun.Closed)
							{
								await Publish(modernRaidRun, ct);
							}
						}
						await RetryModernDepartures(ct);
						goto end_IL_0147;
						IL_01d8:
						throw new InvalidDataException("Raid departure requires the owned member or room");
						end_IL_0147:;
					}
					catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
					{
						log.Write(ProtocolLogLevel.Warn, "RAID", "C657 rejected: " + ex.Message, c.ConnectionId);
					}
					return true;
				}
			}
		}
		return false;
	}

	private async Task RetryModernDepartures(CancellationToken ct)
	{
		await RetryRooms(ct);
		KeyValuePair<(long Connection, long Character, ushort Sequence), LeaveDelivery>[] array = modernLeaves.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<(long, long, ushort), LeaveDelivery> keyValuePair = array[i];
			LeaveDelivery receipt = keyValuePair.Value;
			GameConnectionState c = receipt.Connection;
			if (c.Disconnected.IsCancellationRequested || c.Session.AccountId != receipt.Account || c.Session.SelectedCharacterId != receipt.Character)
			{
				modernLeaves.Remove(keyValuePair.Key);
			}
			else
			{
				if (receipt.Delivered)
				{
					continue;
				}
				Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
				if (((object)snapshot == null || snapshot.Key == receipt.Raid) && c.QuestAdventure == null && await TrySend(c, 0, 9, PartyCn115.EncodeDisband((ushort)receipt.Raid, c.Cn115ServerNo, c.Cn115ChannelNo), ct))
				{
					bool flag = await TrySend(c, 0, 578, RaidCommandCn115.Remove(receipt.Raid), ct);
					if (flag)
					{
						flag = await TrySend(c, 1, 657, RaidCommandCn115.LeaveResponse(0), ct);
					}
					if (flag)
					{
						receipt.Delivered = true;
					}
				}
			}
		}
	}

	private async Task PublishInaeProgress(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		int[] dungeons = run.Phase.Locations.Select((PvfModernRaidCatalog.Location l) => l.DungeonIndex).Distinct().ToArray();
		checked
		{
			byte[] board = LegacyRaidWorldCn115.EncodeBoard((byte)run.PhaseIndex, dungeons.Select((int d) => new LegacyRaidWorldCn115.DungeonState(d, (!(run.RuntimePhase.DungeonStates.GetValueOrDefault(d) == "open")) ? ((byte)1) : ((byte)0))).ToArray(), 0);
			if ((sent.InaeBoard == null || !((ReadOnlySpan<byte>)sent.InaeBoard.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)board)) && await TrySend(c, 0, 572, board, ct))
			{
				sent.InaeBoard = board;
			}
			int[] array = dungeons;
			foreach (int dungeon in array)
			{
				ushort[] members = (from v in run.InaeVisits.Values.Where(delegate(ModernRaidRun.InaeVisit v)
					{
						PvfModernRaidCatalog.Location? location = run.InaeLocation(v.Location);
						return (object)location != null && location.DungeonIndex == dungeon && run.ActiveMembers.Any((ModernRaidRun.Member m) => m.Character == v.Character);
					})
					select (ushort)v.Character).Order().ToArray();
				bool clear = members.Length != 0 && (run.IsFinalResult || run.RuntimePhase.DungeonStates.GetValueOrDefault(dungeon) == "close");
				byte operation = unchecked((byte)((!clear) ? 1 : 4));
				byte[] array2 = LegacyRaidWorldCn115.EncodeParticipants(new global::_003C_003Ez__ReadOnlySingleElementList<LegacyRaidWorldCn115.Party>(new LegacyRaidWorldCn115.Party(dungeon, operation, members)));
				if (sent.InaeParticipants.TryGetValue(dungeon, out byte[] value) && ((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array2))
				{
					continue;
				}
				if (members.Length == 0)
				{
					if (value == null)
					{
						continue;
					}
					array2 = LegacyRaidWorldCn115.EncodeParticipants(new global::_003C_003Ez__ReadOnlySingleElementList<LegacyRaidWorldCn115.Party>(new LegacyRaidWorldCn115.Party(dungeon, 0, run.Members.Select((ModernRaidRun.Member m) => (ushort)m.Character).ToArray())));
				}
				if (await TrySend(c, 0, 571, array2, ct))
				{
					sent.InaeParticipants[dungeon] = LegacyRaidWorldCn115.EncodeParticipants(new global::_003C_003Ez__ReadOnlySingleElementList<LegacyRaidWorldCn115.Party>(new LegacyRaidWorldCn115.Party(dungeon, operation, members)));
					if (clear)
					{
						await TrySend(c, 0, 573, LegacyRaidWorldCn115.EncodeDungeon((byte)run.PhaseIndex, new LegacyRaidWorldCn115.DungeonState(dungeon, 3)), ct);
					}
				}
			}
		}
	}

	private static bool OwnsInaeVoter(RaidBattle.Participant p)
	{
		if (!p.Connection.Disconnected.IsCancellationRequested && p.Connection.Session.AccountId == p.Account)
		{
			return p.Connection.Session.SelectedCharacterId == p.Character;
		}
		return false;
	}

	private async Task HandleInaeMapVote(GameConnectionState c, ModernRaidRun run, ushort opcode, ushort sequence, byte[] body, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		(long, ushort, ushort) key = (c.ConnectionId, opcode, sequence);
		if (inaeVoteReceipts.TryGetValue(key, out (string, byte[]) value))
		{
			if (value.Item1 != id || !((ReadOnlySpan<byte>)value.Item2.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				throw new InvalidDataException("Inae ballot replay changed");
			}
			await ProcessInaeMapVotes(run, ct);
			await TrySend(c, 1, opcode, new byte[1] { 1 }, ct);
			return;
		}
		QuestAdventureState state = c.QuestAdventure;
		if (!state.Loaded || state.Raid?.RunId != id)
		{
			throw new InvalidDataException("Inae vote requires the loaded owned room");
		}
		RaidBattle.Participant actor = state.Raid.Members.Single((RaidBattle.Participant p) => p.Connection == c);
		if (opcode == 2272)
		{
			InaeCn115.MapVote request = InaeCn115.ParseMapVote(body);
			if (request.Kind != 4 || request.Seat != actor.Seat || !run.InaeRules.MapVotes.TryGetValue(request.Id, out PvfInaeCatalog.MapVote value2) || value2.Dungeon != state.Profile.Id || value2.Source[0] != state.CurrentRoom.Map.Prefix[0] || value2.Source[1] != state.CurrentRoom.Map.Prefix[1] || value2.Target[0] != request.X || value2.Target[1] != request.Y || !state.Profile.Rooms.Any((QuestAdventureRoom r) => r.Map.MapId == request.Map && r.Map.Prefix[0] == request.X && r.Map.Prefix[1] == request.Y))
			{
				throw new InvalidDataException("Inae vote does not match its authored source and target");
			}
			InaeMapConsent inaeMapConsent = new InaeMapConsent(id, request, value2, Clock.GetUtcNow().AddSeconds(value2.Seconds));
			foreach (RaidBattle.Participant peer in state.Raid.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && p.State.Loaded && p.State.Room == state.Room && OwnsInaeVoter(p) && run.Owns(p.Account, p.Character, p.Connection.ConnectionId) && request.Body[45 + p.Seat] != 0))
			{
				if (inaeMapVotes.Any(delegate(InaeMapConsent v)
				{
					if (v.Run == id)
					{
						bool? moved = v.Moved;
						if (!moved.HasValue)
						{
							return v.Members.Values.Any((RaidBattle.Participant m) => m.Character == peer.Character);
						}
					}
					return false;
				}))
				{
					throw new InvalidDataException("Inae member already has an active map vote");
				}
				inaeMapConsent.Members.Add(peer.Seat, peer);
				inaeMapConsent.Choices.Add(peer.Seat, (peer == actor) ? new bool?(true) : ((bool?)null));
				inaeMapConsent.Serials.Add(peer.Seat, run.InaeVisits[peer.Character].Serial);
			}
			if (!inaeMapConsent.Members.ContainsKey(actor.Seat))
			{
				throw new InvalidDataException("Inae starter is absent from its own vote");
			}
			inaeMapVotes.Add(inaeMapConsent);
		}
		else
		{
			bool flag = InaeCn115.ParseMapBallot(body);
			InaeMapConsent? obj = inaeMapVotes.SingleOrDefault(delegate(InaeMapConsent v)
			{
				if (v.Run == id)
				{
					bool? moved = v.Moved;
					if (!moved.HasValue && v.Members.TryGetValue(actor.Seat, out RaidBattle.Participant value3))
					{
						return value3 == actor;
					}
				}
				return false;
			}) ?? throw new InvalidDataException("No owned Inae map vote");
			bool? flag2 = obj.Choices[actor.Seat];
			if (flag2.HasValue)
			{
				bool valueOrDefault = flag2 == true;
				if (valueOrDefault != flag)
				{
					throw new InvalidDataException("Inae ballot cannot change");
				}
			}
			obj.Choices[actor.Seat] = flag;
		}
		inaeVoteReceipts.Add(key, (id, body.ToArray()));
		await ProcessInaeMapVotes(run, ct);
		await TrySend(c, 1, opcode, new byte[1] { 1 }, ct);
	}

	private async Task ProcessInaeMapVotes(ModernRaidRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		InaeMapConsent[] array = inaeMapVotes.Where((InaeMapConsent v) => v.Run == id).ToArray();
		foreach (InaeMapConsent vote in array)
		{
			bool? moved = vote.Moved;
			byte key;
			RaidBattle.Participant value;
			if (!moved.HasValue)
			{
				foreach (KeyValuePair<byte, RaidBattle.Participant> member in vote.Members)
				{
					member.Deconstruct(out key, out value);
					byte key2 = key;
					RaidBattle.Participant participant = value;
					if (!OwnsInaeVoter(participant) || participant.Connection.QuestAdventure != participant.State || !run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId) || !run.InaeVisits.TryGetValue(participant.Character, out ModernRaidRun.InaeVisit value2) || value2.Serial != vote.Serials[key2])
					{
						vote.Choices[key2] = false;
					}
					else if (!vote.Choices[key2].HasValue && Clock.GetUtcNow() >= vote.Deadline)
					{
						vote.Choices[key2] = vote.Rule.DefaultAgree;
					}
				}
			}
			byte[] choices = InaeCn115.EncodeMapVoteState(vote.Choices);
			foreach (KeyValuePair<byte, RaidBattle.Participant> item in vote.Members.Where<KeyValuePair<byte, RaidBattle.Participant>>((KeyValuePair<byte, RaidBattle.Participant> p) => OwnsInaeVoter(p.Value)))
			{
				item.Deconstruct(out key, out value);
				byte seat = key;
				RaidBattle.Participant peer = value;
				if (!vote.Opened.Contains(seat))
				{
					if (!(await TrySend(peer.Connection, 0, 2618, InaeCn115.EncodeMapVoteStart(vote.Request, vote.Choices.Keys.ToArray()), ct)))
					{
						continue;
					}
					vote.Opened.Add(seat);
				}
				if ((!vote.Published.TryGetValue(seat, out byte[] value3) || !((ReadOnlySpan<byte>)value3.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)choices)) && await TrySend(peer.Connection, 0, 2619, choices, ct))
				{
					vote.Published[seat] = choices;
				}
			}
			moved = vote.Moved;
			if (!moved.HasValue && (run.State != ModernRaidRun.RunState.Fighting || vote.Choices.Values.All((bool? v) => v.HasValue)))
			{
				RaidBattle.Participant[] movers = (from p in vote.Members
					where vote.Choices[p.Key] == true
					select p.Value).ToArray();
				PvfModernRaidCatalog.Location location = run.InaeLocationAt(vote.Rule.Dungeon, vote.Request.X, vote.Request.Y);
				vote.Moved = false;
				if (run.State == ModernRaidRun.RunState.Fighting && movers.Length != 0 && (object)location != null)
				{
					SpecialDungeonOwner actor = new SpecialDungeonOwner(movers[0].Account, movers[0].Character);
					try
					{
						vote.Moved = (object)runs.Execute(actor, id, vote.Key, Encoding.UTF8.GetBytes(vote.Key), Clock.GetUtcNow(), delegate(ModernRaidRun next)
						{
							RaidBattle.Participant[] array3 = movers;
							foreach (RaidBattle.Participant participant2 in array3)
							{
								if (!next.EnterInae(participant2.Character, location.Index, vote.Request.Map, Clock.GetUtcNow()))
								{
									throw new InvalidDataException("Inae voted destination is no longer available");
								}
							}
							return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) != null;
					}
					catch (InvalidDataException)
					{
						vote.Moved = false;
					}
					catch (DbException)
					{
						vote.Moved = null;
						throw;
					}
					if (vote.Moved == true)
					{
						RaidBattle.Participant[] array2 = movers;
						foreach (RaidBattle.Participant obj in array2)
						{
							int target = Array.FindIndex(obj.State.Profile.Rooms, (QuestAdventureRoom r) => r.Map.MapId == vote.Request.Map && r.Map.Prefix[0] == vote.Request.X && r.Map.Prefix[1] == vote.Request.Y);
							SetInaeRoom(obj, target, Array.Empty<byte>());
						}
					}
				}
			}
			moved = vote.Moved;
			if (!moved.HasValue)
			{
				continue;
			}
			bool moved2 = moved == true;
			foreach (KeyValuePair<byte, RaidBattle.Participant> member2 in vote.Members)
			{
				member2.Deconstruct(out key, out value);
				byte seat = key;
				RaidBattle.Participant peer = value;
				if (!OwnsInaeVoter(peer))
				{
					vote.Finished.Add(seat);
					continue;
				}
				bool flag = vote.Finished.Contains(seat);
				if (!flag)
				{
					flag = !(await TrySend(peer.Connection, 0, 2620, InaeCn115.EncodeMapVoteResult(vote.Request, moved2), ct));
				}
				if (!flag)
				{
					if (moved2 && vote.Choices[seat] == true && peer.Connection.QuestAdventure == peer.State)
					{
						await adventure.SendRaidRoomAsync(peer, retry: true, ct);
					}
					vote.Finished.Add(seat);
				}
			}
			if (vote.Finished.Count == vote.Members.Count)
			{
				inaeMapVotes.Remove(vote);
			}
		}
	}

	public SpecialDungeonCheckpoint? PreparePotion(GameConnectionState c, uint item, PvfConsumableRules.Rule? itemRules = null, bool clientStatPotion = false)
	{
		QuestAdventureState state = c.QuestAdventure;
		if (state == null || state.Raid == null)
		{
			return null;
		}
		Cn115LegacyRaidPreparation? legacy = Legacy;
		if (legacy != null && legacy.Owns(c))
		{
			return Legacy.PreparePotion(c, item, itemRules, PotionRules, clientStatPotion);
		}
		ModernRaidRun modernRaidRun = OwnedScene(c, state);
		checked
		{
			if (state.Loaded && !state.Clear && !state.Settled && !state.DeferredLayerMove)
			{
				DungeonCharacterLife life = state.Life;
				if ((object)life == null || !life.Dead)
				{
					PvfDungeonPotionCatalog pvfDungeonPotionCatalog = PotionRules ?? throw new InvalidDataException("Raid potion catalog is unavailable");
					if (!pvfDungeonPotionCatalog.Items.Contains(item))
					{
						return null;
					}
					SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
					if (modernRaidRun.IsNabel && !catalog[modernRaidRun.RaidId].PotionLimit.HasValue && !pvfDungeonPotionCatalog.Raids.ContainsKey(modernRaidRun.RaidId))
					{
						int limit = pvfDungeonPotionCatalog.Dungeons.GetValueOrDefault((int)state.Profile.Id);
						string encounter = DungeonEncounter(state);
						return runs.PrepareBattleUse(owner, state.Raid.RunId, Clock.GetUtcNow(), (ModernRaidRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.UseDungeonPotion(owner.Character, (int)state.Profile.Id, (int)state.CurrentRoom.Map.MapId, encounter, limit, Clock.GetUtcNow()));
					}
					if (!pvfDungeonPotionCatalog.Raids.TryGetValue(modernRaidRun.RaidId, out var value) || catalog[modernRaidRun.RaidId].PotionLimit != value)
					{
						throw new InvalidDataException("Raid potion rules differ from the saved run");
					}
					return runs.PrepareBattleUse(owner, state.Raid.RunId, Clock.GetUtcNow(), (ModernRaidRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.UseBakalPotion(owner.Character, (int)state.Profile.Id, (int)state.CurrentRoom.Map.MapId, Clock.GetUtcNow()));
				}
			}
			throw new InvalidDataException("Raid is not ready for item use");
		}
	}

	public async Task NotifyPotionsAsync(GameConnectionState c, CancellationToken ct)
	{
		if (Legacy?.Owns(c) ?? false)
		{
			await Legacy.NotifyPotionAsync(c, ct);
		}
		else
		{
			if (PotionRules == null)
			{
				return;
			}
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && questAdventure.Raid != null && questAdventure.Loaded)
			{
				ModernRaidRun modernRaidRun = runs.Find(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), questAdventure.Raid.RunId, Clock.GetUtcNow());
				if (modernRaidRun != null)
				{
					await PublishPotions(modernRaidRun, c, force: true, ct);
				}
			}
		}
	}

	private async Task PublishPotions(ModernRaidRun run, GameConnectionState c, bool force, CancellationToken ct)
	{
		if (PotionRules == null || run.State != ModernRaidRun.RunState.Fighting)
		{
			return;
		}
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure == null || questAdventure.Raid == null || !questAdventure.Loaded || questAdventure.Raid.RunId != run.Id.ToString("N") || !run.Owns(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, c.ConnectionId))
		{
			return;
		}
		(string, long) key = (questAdventure.Raid.RunId, c.ConnectionId);
		if (!delivery.TryGetValue(key, out Delivery sent))
		{
			Dictionary<(string, long), Delivery> dictionary = delivery;
			Delivery value;
			sent = (value = new Delivery());
			dictionary.Add(key, value);
		}
		if (!catalog[run.RaidId].PotionLimit.HasValue)
		{
			if (run.IsNabel)
			{
				await PublishDungeonPotions(run, c, questAdventure, sent, ct);
			}
			return;
		}
		if (force)
		{
			sent.Potions = null;
		}
		int remaining = run.RemainingPotions(c.Session.SelectedCharacterId.Value);
		if (sent.Potions != remaining && await TrySend(c, 0, 2291, RaidPotionCn115.EncodeRemaining(remaining), ct))
		{
			sent.Potions = remaining;
		}
	}

	private async Task PublishDungeonPotions(ModernRaidRun run, GameConnectionState c, QuestAdventureState state, Delivery sent, CancellationToken ct)
	{
		int valueOrDefault = PotionRules.Dungeons.GetValueOrDefault(checked((int)state.Profile.Id));
		string encounter = DungeonEncounter(state);
		if (valueOrDefault > 0 && !(sent.DungeonPotionEntry == encounter))
		{
			byte[] array = new byte[4];
			BinaryPrimitives.WriteInt32LittleEndian(array, run.DungeonPotionsRemaining(c.Session.SelectedCharacterId.Value, encounter, valueOrDefault));
			if (await TrySend(c, 0, 1584, array, ct))
			{
				sent.DungeonPotionEntry = encounter;
			}
		}
	}

	private string DungeonEncounter(QuestAdventureState state)
	{
		return process + ":" + state.RunId;
	}

	private ModernRaidRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		RaidBattle raidBattle = state.Raid ?? throw new InvalidDataException("Missing raid scene");
		ModernRaidRun obj = ((raids.Find(c)?.Options.Raid == 12) ? OwnedNabelRun(c, raidBattle.RunId) : OwnedRun(c, raidBattle.RunId));
		if (obj.State != ModernRaidRun.RunState.Fighting || c.QuestAdventure != state || !raidBattle.Members.Any((RaidBattle.Participant m) => m.Connection == c && m.State == state && m.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Raid life belongs to another scene");
		}
		return obj;
	}

	private ModernRaidRun OwnedLifeScene(GameConnectionState c, QuestAdventureState state)
	{
		if (raids.Find(c)?.Options.Raid != 11) return OwnedScene(c, state);
		RaidBattle scene = state.Raid ?? throw new InvalidDataException("Missing Mist life scene");
		ModernRaidRun run = OwnedMistRun(c, scene.RunId);
		if (!OwnsMistLifeScene(run, c, state))
			throw new InvalidDataException("Mist life belongs to another scene");
		return run;
	}

	private static bool OwnsMistLifeScene(ModernRaidRun run, GameConnectionState c, QuestAdventureState state)
	{
		long owner = c.Session.SelectedCharacterId.Value;
		RaidBattle battle = state.Raid;
		int dungeon = checked((int)state.Profile.Id);
		if (run.State != ModernRaidRun.RunState.Fighting || c.QuestAdventure != state || !state.Loaded || state.Clear || state.Settled ||
			!run.Owns(c.Session.AccountId.Value, owner, c.ConnectionId) || !run.OwnsMistDungeon(owner, dungeon) ||
			!battle.Members.Any(p => p.Character == owner && p.Connection == c && p.State == state && p.RoomSent && p.EntrySent && p.MistReady) ||
			!run.Parties.Any(p => p.Party == battle.Party && p.ReturnSerial == battle.ReturnSerial)) return false;
		var map = state.CurrentRoom.Map;
		if (run.MistStaticBattles.Any(b => b.Dungeon == dungeon)) return run.OwnsMistStaticRoom(owner, dungeon, state.Room, map);
		return run.MistRooms.Where(p => p.Character == owner).All(p => p.Dungeon == dungeon && map.Prefix.Length >= 2 && p.X == map.Prefix[0] && p.Y == map.Prefix[1]);
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		Cn115LegacyRaidPreparation? legacy = Legacy;
		if (legacy != null && legacy.Owns(c))
		{
			Legacy.RecordDeath(c, state, death);
			return;
		}
		OwnedLifeScene(c, state);
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (death.Character != owner.Character)
		{
			throw new InvalidDataException("Raid death belongs to another member");
		}
		string key = $"death:{state.RunId}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.Raid.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), delegate(ModernRaidRun next)
		{
			if ((next.RaidId == 11 && !OwnsMistLifeScene(next, c, state)) || !checked(next.RecordPartyDeath(owner.Character, (int)state.Profile.Id, (int)state.CurrentRoom.Map.MapId, Clock.GetUtcNow())))
			{
				throw new InvalidDataException("Raid death checkpoint changed");
			}
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Raid death checkpoint conflict");
		}
	}

	public bool UsesPreyBattleCoins(GameConnectionState c, QuestAdventureState state)
	{
		Cn115LegacyRaidPreparation? legacy = Legacy;
		if (legacy != null && legacy.Owns(c))
		{
			return Legacy.UsesPreyBattleCoins(c, state);
		}
		return false;
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		Cn115LegacyRaidPreparation? legacy = Legacy;
		if (legacy != null && legacy.Owns(c))
		{
			return Legacy.PrepareRevive(c, state, death);
		}
		OwnedLifeScene(c, state);
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (death.Character != owner.Character)
		{
			throw new InvalidDataException("Raid revive belongs to another member");
		}
		return runs.PrepareBattleUse(owner, state.Raid.RunId, Clock.GetUtcNow(), (ModernRaidRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && (next.RaidId != 11 || OwnsMistLifeScene(next, c, state)) && checked(next.RevivePartyMember(owner.Character, (int)state.Profile.Id, (int)state.CurrentRoom.Map.MapId, Clock.GetUtcNow())));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		if (Legacy?.Owns(c) ?? false)
		{
			await Legacy.NotifyLifeAsync(c, state, life, ct);
			return;
		}
		ModernRaidRun run = OwnedLifeScene(c, state);
		foreach (RaidBattle.Participant item in state.Raid.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			await TrySend(item.Connection, 0, 32, CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y), ct);
		}
		await Publish(run, ct);
	}

	private ModernRaidRun OwnedMapRun(GameConnectionState c, string id)
	{
		ModernRaidRun modernRaidRun = runs.Find(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), id, Clock.GetUtcNow());
		if (modernRaidRun == null || !RaidMapOrderCn115.Supports(modernRaidRun.RaidId) || modernRaidRun.Closed || !modernRaidRun.Owns(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, c.ConnectionId))
		{
			throw new InvalidDataException("No owned raid map");
		}
		return modernRaidRun;
	}

	public async Task HandleMapOrderAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		string text = raids.Find(c)?.RunId;
		if (text == null)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length != 29)
		{
			return;
		}
		try
		{
			ModernRaidRun run = OwnedMapRun(c, text);
			if (!RaidMapOrderCn115.Supports(run.RaidId))
			{
				return;
			}
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 1635, frame.Span.Slice(13), encrypt: false);
			RaidMapOrderCn115.Order order = RaidMapOrderCn115.Parse(array);
			long character = c.Session.SelectedCharacterId.Value;
			string key = $"map-order:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			SpecialDungeonCommitResult saved = runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, character), text, key, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!next.SetMapOrder(character, order))
				{
					throw new InvalidDataException("Raid map order is not owned or valid");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			});
			if ((object)saved == null)
			{
				return;
			}
			await Publish(OwnedMapRun(c, text), ct);
			if (RaidMapOrders.Transient(run.RaidId, order))
			{
				foreach (Cn115RaidDirectory.Member item in raids.Find(c).Members.Where(Current))
				{
					if (run.Owns(item.Account, item.Character, item.Connection.ConnectionId))
					{
						await TrySend(item.Connection, 0, 1778, RaidMapOrderCn115.Encode(run.RaidId, order), ct);
					}
				}
			}
			await TrySend(c, 1, 1635, saved.Response, ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is DbException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Map order rejected: " + ex.Message, c.ConnectionId);
		}
	}

	public void AttachMistAdventure(Func<PvfModernRaidCatalog.Entry, int, QuestAdventureProfile> scene, Func<PvfModernRaidCatalog.Entry, int, int, BakalBattleCn115.Monster> spawn, Func<PvfModernRaidCatalog.Entry, int, int, BakalBattleCn115.Crossing, IReadOnlyDictionary<string, int>, PvfMistRaidTravel.Destination>? cross = null)
	{
		mistScene = scene;
		mistSpawn = spawn;
		mistCross = cross;
	}

	private ModernRaidRun OwnedMistRun(GameConnectionState c, string id)
	{
		ModernRaidRun modernRaidRun = runs.Find(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), id, Clock.GetUtcNow());
		if (modernRaidRun == null || modernRaidRun.RaidId != 11 || modernRaidRun.Closed || !modernRaidRun.Owns(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, c.ConnectionId))
		{
			throw new InvalidDataException("No owned active Mist run");
		}
		return modernRaidRun;
	}

	private async Task<bool> HandleMistBattleAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot raid = raids.Find(c);
		checked
		{
			if ((object)raid != null)
			{
				string id = raid.RunId;
				if (id != null)
				{
					RaidCommandCn115.CreateRequest options = raid.Options;
					if ((object)options != null && options.Raid == 11)
					{
						byte[] keys = c.Cn115KeyMaterial;
						if (keys != null && keys.Length == 334)
						{
							bool flag;
							switch (opcode)
							{
							case 15:
							case 16:
							case 37:
							case 39:
							case 42:
							case 45:
							case 46:
							case 69:
							case 70:
							case 71:
							case 72:
							case 132:
							case 654:
							case 2062:
							case 2070:
							case 2188:
							case 2192:
							case 2193:
							case 2194:
								flag = true;
								break;
							default:
								flag = false;
								break;
							}
							if (!flag)
							{
								return false;
							}
							try
							{
								if (adventure == null || mistScene == null || mistSpawn == null || OperationGate == null || frame.Length < 13)
								{
									throw new InvalidDataException("Mist raid adapter unavailable");
								}
								OwnedMistRun(c, id);
								await Advance(id, new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), ct);
								ModernRaidRun run = OwnedMistRun(c, id);
								if (run.State != ModernRaidRun.RunState.Fighting)
								{
									return true;
								}
								byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
								long actor = c.Session.SelectedCharacterId.Value;
								if (roomReturns.ContainsKey((id, actor)))
								{
									await RetryRooms(ct);
									return true;
								}
								// Death permits load/ready and leaving the room, but not damage, kills or movement.
								if ((run.DeadMembers.Contains(actor) || c.QuestAdventure?.Life?.Dead == true) && opcode is not (37 or 2188 or 42 or 72))
									return true;
								if (opcode == 2062)
								{
									await CrossMist(c, raid, run, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
									return true;
								}
								if (PendingMistCrossing(c))
								{
									await RetryRooms(ct);
									return true;
								}
								if (opcode == 654 && c.QuestAdventure == null)
								{
									BakalBattleCn115.SymbolChange change = BakalBattleCn115.ParseSymbolChange(array);
									string key = $"mist-control:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
									if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, key, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
									{
										if (!next.ReportMistControl(actor, change, Clock.GetUtcNow()))
										{
											throw new InvalidDataException("Mist control is outside current leader selection");
										}
										return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
									}) != null)
									{
										await TrySend(c, 1, 654, MistRaidCn115.SymbolAccepted(change), ct);
										await Publish(OwnedMistRun(c, id), ct);
									}
									return true;
								}
								if (opcode == 132 && array.Length == 0)
								{
									mistMenus.Remove(c.ConnectionId);
									await adventure.CancelLegacyRaidMenuAsync(c, ct);
									return true;
								}
								if (opcode == 15 && array.Length == 8 && ((ReadOnlySpan<byte>)array.AsSpan(4)).IndexOfAnyExcept((byte)0) < 0)
								{
									int num = BinaryPrimitives.ReadInt32LittleEndian(array);
									if (c.QuestAdventure != null || run.RuntimePhase.DungeonStates.GetValueOrDefault(num) != "open")
									{
										return true;
									}
									if (!run.CanEnterMistDungeon(actor, num, Clock.GetUtcNow()))
									{
										return true;
									}
									Cn115RaidDirectory.Member[] array2 = OwnedParty(raid, run, actor);
									QuestAdventureProfile questAdventureProfile = mistScene(catalog[11], num);
									if (questAdventureProfile.Rooms.Any((QuestAdventureRoom r) => r.Map.Records.Length != 0))
									{
										PvfMistRaidAdventure.LopesStatics(catalog[11], questAdventureProfile);
									}
									else
									{
										mistSpawn(catalog[11], num, (int)actor + 1);
									}
									Cn115RaidDirectory.Member[] array3 = array2;
									foreach (Cn115RaidDirectory.Member member in array3)
									{
										adventure.ValidateLegacyRaidMember(member.Connection, questAdventureProfile);
									}
									array3 = array2;
									foreach (Cn115RaidDirectory.Member member2 in array3)
									{
										member2.Connection.QuestDungeonMenu = true;
										mistMenus[member2.Connection.ConnectionId] = num;
									}
									return true;
								}
								if (opcode == 16)
								{
									Cn115DungeonEntry? cn115DungeonEntry = Cn115DungeonEntry.Parse(array);
									if (cn115DungeonEntry.HasValue)
									{
										Cn115DungeonEntry valueOrDefault = cn115DungeonEntry.GetValueOrDefault();
										if (valueOrDefault.Quest == 0)
										{
											int dungeon = (int)valueOrDefault.Dungeon;
											(long, ushort, ushort) key2 = (c.ConnectionId, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
											if (battleRequests.TryGetValue(key2, out (byte[], RaidBattle) value))
											{
												if (!((ReadOnlySpan<byte>)value.Item1.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
												{
													throw new InvalidDataException("Mist entry replay changed");
												}
												foreach (RaidBattle.Participant item in value.Item2.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && !p.EntrySent))
												{
													await adventure.EnterMistRaidAsync(item, ct);
												}
												return true;
											}
											if (!run.CanEnterMistDungeon(actor, dungeon, Clock.GetUtcNow()))
											{
												throw new InvalidDataException("Mist party is recovering or retry is locked");
											}
											if (c.QuestAdventure != null || !c.QuestDungeonMenu || !mistMenus.TryGetValue(c.ConnectionId, out var value2) || value2 != dungeon)
											{
												throw new InvalidDataException("Mist entry has no matching owned C15 selection");
											}
											Cn115RaidDirectory.Member[] group = OwnedParty(raid, run, actor);
											QuestAdventureProfile questAdventureProfile2 = mistScene(catalog[11], dungeon);
											if (!questAdventureProfile2.EntryDifficulties.Contains(valueOrDefault.Difficulty))
											{
												throw new InvalidDataException("Mist difficulty differs from current DGN");
											}
											questAdventureProfile2 = questAdventureProfile2.SelectDifficulty(valueOrDefault.Difficulty);
											adventure.ValidateLegacyRaidMember(c, questAdventureProfile2);
											bool flag2 = questAdventureProfile2.Rooms.Any((QuestAdventureRoom r) => r.Map.Records.Length != 0);
											if (flag2)
											{
												questAdventureProfile2 = PvfMistRaidAdventure.LopesWireProfile(catalog[11], questAdventureProfile2);
											}
											else if (dungeon == 100003667)
											{
												questAdventureProfile2 = PvfMistRaidAdventure.InitialMuWireProfile(catalog[11], questAdventureProfile2);
											}
											else if (PvfMistRaidAdventure.IsInitialTerminus(dungeon, PvfMistRaidAdventure.InitialActorType(catalog[11].Symbols, dungeon, run.Phase.Dungeons.Single((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon).Type)))
											{
												questAdventureProfile2 = PvfMistRaidAdventure.InitialTerminusWireProfile(catalog[11], questAdventureProfile2);
											}
											RaidBattle battle = adventure.PrepareRaid(group, questAdventureProfile2, id, group[0].Party, Math.Max(run.MistLastActor + 1, (int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1));
											battle.ReturnSerial = run.Parties.Single((ModernRaidRun.PartyState partyState) => partyState.Party == battle.Party).ReturnSerial;
											int num3 = Math.Max(run.MistLastActor + 1, group.Max((Cn115RaidDirectory.Member m) => Math.Max(m.Connection.NextOrdinaryMonster, (int)m.Character + 1)));
											BakalBattleCn115.Monster wire = (flag2 ? null : mistSpawn(catalog[11], dungeon, num3));
											battle.IndependentRooms = run.Phase.Dungeons.Single((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon).Type is "fors" or "sun moon";
											string key3 = $"mist-entry:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
											if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, key3, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
											{
												long[] array4 = group.Select((Cn115RaidDirectory.Member m) => m.Character).ToArray();
												if (!(((object)wire == null) ? next.EnterMistStaticBattle(actor, battle.Profile, Clock.GetUtcNow(), array4) : next.EnterMistBattle(actor, dungeon, wire, Clock.GetUtcNow(), array4)))
												{
													throw new InvalidDataException("Mist COS rejected entry");
												}
												return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
											}) == null)
											{
												throw new InvalidDataException("Mist entry checkpoint conflict");
											}
											if (!flag2)
											{
												Cn115RaidDirectory.Member[] array3 = group;
												for (int num2 = 0; num2 < array3.Length; num2 = unchecked(num2 + 1))
												{
													array3[num2].Connection.NextOrdinaryMonster = num3 + 1;
												}
											}
											rooms[(id, battle.Party, dungeon)] = battle;
											battleRequests.Add(key2, (array.ToArray(), battle));
											Cn115QuestAdventure.BindRaid(battle, 0, Array.Empty<byte>());
											foreach (RaidBattle.Participant member4 in battle.Members)
											{
												await adventure.EnterMistRaidAsync(member4, ct);
											}
											mistMenus.Remove(c.ConnectionId);
											await Publish(OwnedMistRun(c, id), ct);
											return true;
										}
									}
								}
								if (opcode == 2192)
								{
									MistRaidCn115.Choice choice = MistRaidCn115.ParseChoice(array);
									string key4 = $"mist-choice:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
									if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, key4, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
									{
										if (!next.SelectMistBuff(actor, choice, Clock.GetUtcNow()))
										{
											throw new InvalidDataException("Mist choice is outside current offered buffs");
										}
										return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
									}) != null)
									{
										await Publish(OwnedMistRun(c, id), ct);
									}
									return true;
								}
								QuestAdventureState state = c.QuestAdventure;
								if (state == null)
								{
									goto IL_151a;
								}
								RaidBattle scene = state.Raid;
								if (scene == null || scene.RunId != id || !scene.Members.Any((RaidBattle.Participant p) => p.Connection == c && p.State == state && p.Character == actor))
								{
									goto IL_151a;
								}
								RaidBattle.Participant member3 = scene.Members.Single((RaidBattle.Participant p) => p.Connection == c);
								if (opcode == 37 && array.Length == 16)
								{
									await adventure.LoadRaidAsync(member3, ct, !run.MistStaticBattles.Any((ModernRaidRun.MistStaticBattle b) => b.Dungeon == state.Profile.Id), spawnActors: false);
									if (state.Life is { Dead: true } dead && dead.Character == actor && run.DeadMembers.Contains(actor) && run.OwnsMistDungeon(actor, (int)state.Profile.Id))
										await TrySend(c, 0, 32, CharacterLifeCn115.State(checked((ushort)actor), false, dead.X, dead.Y), ct);
									return true;
								}
								ushort num4 = opcode;
								if ((num4 == 45 || num4 == 2070) ? true : false)
								{
									await MoveMistRoom(c, run, member3, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
									return true;
								}
								switch (opcode)
								{
								case 72:
									if (array.Length == 16 && array[0] == 1 && array[1] == 2 && array[2] == 1 && state.Loaded && member3.EntrySent && member3.RoomSent)
									{
										await RetreatMistRoom(c, raid, run, member3, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
									}
									return true;
								case 42:
									if (array.Length == 0)
									{
										await RetreatMistRoom(c, raid, run, member3, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
										return true;
									}
									break;
								}
								if (opcode == 2188 && array.Length == 0)
								{
									if (!state.Loaded)
									{
										throw new InvalidDataException("Mist ready precedes owned room load");
									}
									if (run.IsMistRelayDungeon((int)state.Profile.Id))
									{
										if (!run.OwnsMistDungeon(actor, (int)state.Profile.Id))
										{
											throw new InvalidDataException("Mist relay is not this paid party's scene");
										}
										if (await TrySend(c, 1, 2188, Convert.FromHexString(state.Profile.LoadingAckHex), ct))
										{
											member3.MistReady = true;
										}
										return true;
									}
									if (await ReadyMistStatics(c, run, member3, ct))
									{
										return true;
									}
									ModernRaidRun.MistActor target = run.MistActors.SingleOrDefault((ModernRaidRun.MistActor a) => a.Dungeon == state.Profile.Id) ?? throw new InvalidDataException("Mist ready has no frozen owned actor");
									if (!scene.Actors.Any((RaidBattle.Actor a) => a.Generation == target.Generation && a.Wire.Actor == target.Wire.Actor))
									{
										scene.Actors.Add(new RaidBattle.Actor(target.Dungeon, target.Generation, target.Type, PvfMistSunMoon.ActorRoom(target.Type), target.Wire)
										{
											Defeated = target.Defeated
										});
									}
									await adventure.SpawnRaidActorsAsync(member3, ct);
									bool initialMu = target.Type == "mu" && target.Dungeon == 100003667;
									if (initialMu || PvfMistRaidAdventure.IsInitialTerminus(target.Dungeon, target.Type))
									{
										if (run.RuntimePhase.Symbol("floor") != 3 || (run.RuntimePhase.Symbol("mu dungeon phase") != 1 && !run.CanResumeSoloMu(target.Dungeon)) || target.Defeated)
										{
											throw new InvalidDataException("Mist ready is outside the initial form stage");
										}
										if (!member3.Spawned.Contains((state.RoomGeneration, target.Wire.Actor)))
										{
											throw new InvalidDataException("Mist ready precedes its admitted actor delivery");
										}
										string text = $"mist-{(initialMu ? "mu" : "terminus")}-ready:{target.Dungeon}:{target.Generation}";
										if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
										{
											if (!(initialMu ? next.ReadyMistMu(actor, target.Dungeon, target.Wire.Actor, target.Generation, Clock.GetUtcNow()) : next.ReadyMistTerminus(actor, target.Dungeon, target.Wire.Actor, target.Generation, Clock.GetUtcNow())))
											{
												throw new InvalidDataException("Mist ready differs from the owned initial form");
											}
											return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
										}) == null)
										{
											throw new InvalidDataException("Mist ready checkpoint conflict");
										}
										await Publish(OwnedMistRun(c, id), ct);
										if (!delivery.TryGetValue((id, c.ConnectionId), out Delivery value3) || value3.Symbols == null || value3.Symbols.GetValueOrDefault(target.Type + " dungeon battle state") != 1)
										{
											return true;
										}
									}
									switch (target.Type)
									{
									case "mu":
									case "terminus":
									case "terminus2":
										flag = true;
										break;
									default:
										flag = false;
										break;
									}
									if (flag)
									{
										if (await TrySend(c, 1, 2188, Convert.FromHexString(state.Profile.LoadingAckHex), ct))
										{
											member3.MistReady = true;
											if (initialMu)
											{
												await Publish(OwnedMistRun(c, id), ct);
											}
										}
									}
									else if (await TrySend(c, 1, 2188, Convert.FromHexString(state.Profile.LoadingAckHex), ct))
									{
										member3.MistReady = true;
									}
									return true;
								}
								if (opcode == 39 && state.Loaded)
								{
									int num2 = array.Length;
									if (num2 >= 88 && num2 <= 512 && unchecked(array.Length % 8) == 0)
									{
										int instance = BinaryPrimitives.ReadUInt16LittleEndian(array);
										ModernRaidRun.MistStaticBattle statics = run.MistStaticBattles.SingleOrDefault((ModernRaidRun.MistStaticBattle b) => b.Dungeon == state.Profile.Id);
										if ((object)statics != null)
										{
											if (!member3.MistReady || !member3.RoomSent || !statics.Actors.Any((ModernRaidRun.MistStaticActor a) => a.Room == state.Room && a.Instance == instance) || !run.OwnsMistStaticRoom(actor, statics.Dungeon, state.Room, state.CurrentRoom.Map))
											{
												return true;
											}
											string text2 = $"mist-static-death:{statics.Dungeon}:{statics.Generation}";
											if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), delegate(ModernRaidRun next)
											{
												if (!next.DefeatMistStatic(actor, statics.Dungeon, instance, statics.Generation, Clock.GetUtcNow()))
												{
													throw new InvalidDataException("Mist static death differs from owned COS HP0");
												}
												return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
											}) != null)
											{
												await Publish(OwnedMistRun(c, id), ct);
											}
											return true;
										}
										ModernRaidRun.MistActor target2 = run.MistActors.SingleOrDefault((ModernRaidRun.MistActor a) => a.Dungeon == state.Profile.Id && a.Wire.Actor == instance);
										if ((object)target2 == null || !member3.Spawned.Contains((state.RoomGeneration, instance)))
										{
											return true;
										}
										string text3 = $"mist-death:{target2.Dungeon}:{target2.Generation}";
										if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, text3, Encoding.UTF8.GetBytes(text3), Clock.GetUtcNow(), delegate(ModernRaidRun next)
										{
											if (!next.DefeatMistActor(actor, target2.Dungeon, instance, target2.Generation, Clock.GetUtcNow()))
											{
												throw new InvalidDataException("Mist death differs from owned defeated COS actor");
											}
											return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
										}) != null)
										{
											scene.Actors.Single((RaidBattle.Actor a) => a.Wire.Actor == instance).Defeated = true;
											await Publish(OwnedMistRun(c, id), ct);
										}
										return true;
									}
								}
								if (opcode == 654 && state.Loaded)
								{
									ModernRaidRun.MistActor mistActor = run.MistActors.SingleOrDefault((ModernRaidRun.MistActor a) => a.Dungeon == state.Profile.Id);
									switch (mistActor?.Type)
									{
									case "mu":
									case "terminus":
									case "terminus2":
										flag = true;
										break;
									default:
										flag = false;
										break;
									}
									if (flag && !member3.MistReady)
									{
										throw new InvalidDataException("Mist report precedes its owned loading acknowledgement");
									}
									if ((!member3.MistReady || !member3.RoomSent || !run.MistStaticBattles.Any((ModernRaidRun.MistStaticBattle b) => b.Dungeon == state.Profile.Id) || !run.OwnsMistStaticRoom(actor, (int)state.Profile.Id, state.Room, state.CurrentRoom.Map)) && ((object)mistActor == null || !member3.Spawned.Contains((state.RoomGeneration, mistActor.Wire.Actor))))
									{
										throw new InvalidDataException("Mist damage precedes delivery of its owned actor");
									}
									BakalBattleCn115.SymbolChange change2 = BakalBattleCn115.ParseSymbolChange(array);
									string key5 = $"mist-damage:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
									if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, key5, array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
									{
										if (!next.ReportMistDamage(actor, (int)state.Profile.Id, change2, Clock.GetUtcNow()) && !next.ReportMistNeutralize(actor, (int)state.Profile.Id, change2, Clock.GetUtcNow()))
										{
											throw new InvalidDataException("Mist report differs from owned COS battle");
										}
										return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
									}) != null)
									{
										await TrySend(c, 1, 654, MistRaidCn115.SymbolAccepted(change2), ct);
										await Publish(OwnedMistRun(c, id), ct);
									}
									return true;
								}
								log.Write(ProtocolLogLevel.Warn, "MIST-RAID", $"C{opcode} has no verified Mist transition", c.ConnectionId);
								goto end_IL_01d4;
								IL_151a:
								return true;
								end_IL_01d4:;
							}
							catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
							{
								log.Write(ProtocolLogLevel.Warn, "MIST-RAID", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
							}
							return true;
						}
					}
				}
			}
			return false;
		}
	}

	private void ReconcileMistRooms(ModernRaidRun run)
	{
		string id = run.Id.ToString("N");
		KeyValuePair<(string, byte, int), RaidBattle>[] array = rooms.Where<KeyValuePair<(string, byte, int), RaidBattle>>((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> p) => p.Key.Run == id).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> pair = array[num];
			if (run.State == ModernRaidRun.RunState.Fighting && pair.Value.Members.Any((RaidBattle.Participant p) => run.OwnsMistDungeon(p.Character, pair.Key.Dungeon)))
			{
				continue;
			}
			foreach (RaidBattle.Participant item in pair.Value.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State))
			{
				roomReturns[(id, item.Character)] = item;
			}
			rooms.Remove(pair.Key);
		}
	}

	private async Task PublishMist(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		Dictionary<long, ModernRaidRun.MistChoice> choices = run.MistChoices.Where((ModernRaidRun.MistChoice m) => m.Floor == run.RuntimePhase.Symbol("buff select floor")).ToDictionary((ModernRaidRun.MistChoice m) => m.Character);
		byte[] body = MistRaidCn115.EncodeChoices(((IEnumerable<ModernRaidRun.Member>)run.ActiveMembers).ToDictionary((Func<ModernRaidRun.Member, int>)((ModernRaidRun.Member m) => m.Seat), (Func<ModernRaidRun.Member, MistRaidCn115.Selection>)((ModernRaidRun.Member m) => new MistRaidCn115.Selection(checked((int)m.Character), choices.TryGetValue(m.Character, out var value) ? value.First : ushort.MaxValue, choices.TryGetValue(m.Character, out value) ? value.Second : ushort.MaxValue))));
		bool flag = !((ReadOnlySpan<byte>)sent.MistChoices.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body);
		if (flag)
		{
			flag = await TrySend(c, 0, 2518, body, ct);
		}
		if (flag)
		{
			sent.MistChoices = body;
		}
	}

	private async Task<bool> PublishMistBeasts(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		Delivery delivery = sent;
		delivery.MistBeastPulseSerial.GetValueOrDefault();
		if (!delivery.MistBeastPulseSerial.HasValue)
		{
			long mistBeastPulseSerial = run.MistBeastPulseSerial;
			delivery.MistBeastPulseSerial = mistBeastPulseSerial;
		}
		foreach (ModernRaidRun.MistBeastPulse pulse in run.MistBeastPulses.Where((ModernRaidRun.MistBeastPulse p) => p.Serial > sent.MistBeastPulseSerial))
		{
			if (sent.MistBeastPulseStarted != pulse.Serial)
			{
				if (!(await TrySend(c, 0, 570, RaidWorldCn115.EncodeSymbols(new global::_003C_003Ez__ReadOnlySingleElementList<RaidWorldCn115.Symbol>(new RaidWorldCn115.Symbol(pulse.Symbol, 1))), ct)))
				{
					return false;
				}
				sent.MistBeastPulseStarted = pulse.Serial;
			}
			if (!(await TrySend(c, 0, 570, RaidWorldCn115.EncodeSymbols(new global::_003C_003Ez__ReadOnlySingleElementList<RaidWorldCn115.Symbol>(new RaidWorldCn115.Symbol(pulse.Symbol, 0))), ct)))
			{
				return false;
			}
			sent.MistBeastPulseSerial = pulse.Serial;
			sent.MistBeastPulseStarted = 0L;
		}
		byte[] body = MistRaidCn115.EncodeMembers(((IEnumerable<ModernRaidRun.Member>)run.ActiveMembers).ToDictionary((Func<ModernRaidRun.Member, int>)((ModernRaidRun.Member m) => m.Seat), (Func<ModernRaidRun.Member, MistRaidCn115.Member>)((ModernRaidRun.Member m) => new MistRaidCn115.Member(checked((int)m.Character), run.MistElement(m.Character)))));
		if (!((ReadOnlySpan<byte>)sent.MistMembers.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
		{
			if (!(await TrySend(c, 0, 2516, body, ct)))
			{
				return false;
			}
			sent.MistMembers = body;
		}
		return true;
	}

	private async Task<bool> PublishMistBoard(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		bool flag = run.RaidId != 11;
		if (!flag)
		{
			ModernRaidRun.RunState state = run.State;
			bool flag2 = (uint)(state - 1) <= 1u;
			flag = !flag2;
		}
		if (flag || (run.State == ModernRaidRun.RunState.Waiting && !run.Capture().PhaseStartedAt.HasValue))
		{
			return true;
		}
		checked
		{
			try
			{
				LegacyRaidWorldCn115.DungeonState[] dungeons = run.RuntimePhase.DungeonStates.OrderBy<KeyValuePair<int, string>, int>((KeyValuePair<int, string> p) => p.Key).Select(delegate(KeyValuePair<int, string> p)
				{
					int key = p.Key;
					string value = p.Value;
					// [SERVER_POLICY] Mist shares the board codec. Keep its open/hide values and report a cleared room separately.
					byte state2 = value switch
					{
						"open" => 0,
						"clear" => 1,
						"hide" => 2,
						_ => throw new InvalidDataException("Unverified Mist board state: " + value),
					};
					return new LegacyRaidWorldCn115.DungeonState(key, state2);
				}).ToArray();
				if (!dungeons.Select((LegacyRaidWorldCn115.DungeonState d) => d.Dungeon).ToHashSet().SetEquals(run.Phase.Dungeons.Select((PvfModernRaidCatalog.Dungeon d) => d.Index)))
				{
					throw new InvalidDataException("Mist board does not cover its current authored dungeons");
				}
				int current = 0;
				QuestAdventureState room = c.QuestAdventure;
				if (room != null)
				{
					RaidBattle raid = room.Raid;
					if (raid != null && raid.RunId == run.Id.ToString("N") && raid.Members.Any((RaidBattle.Participant m) => m.Connection == c && m.State == room && m.Character == c.Session.SelectedCharacterId && run.Owns(m.Account, m.Character, c.ConnectionId)))
					{
						current = (int)room.Profile.Id;
					}
				}
				if (current != 0 && !dungeons.Any((LegacyRaidWorldCn115.DungeonState d) => d.Dungeon == current))
				{
					throw new InvalidDataException("Mist current room is outside its authored board");
				}
				byte phase = (byte)run.PhaseIndex;
				byte[] snapshot = LegacyRaidWorldCn115.EncodeBoard(phase, dungeons, current);
				MistBoardDelivery board = sent.MistBoard ?? (sent.MistBoard = new MistBoardDelivery());
				if (board.Phase != phase || !board.Dungeons.Keys.ToHashSet().SetEquals(dungeons.Select((LegacyRaidWorldCn115.DungeonState d) => d.Dungeon)))
				{
					if (!(await TrySend(c, 0, 572, snapshot, ct)))
					{
						return false;
					}
					board.Phase = phase;
					board.Current = current;
					board.Dungeons = dungeons.ToDictionary((LegacyRaidWorldCn115.DungeonState d) => d.Dungeon, (LegacyRaidWorldCn115.DungeonState d) => d.State);
					return true;
				}
				LegacyRaidWorldCn115.DungeonState[] array = dungeons;
				foreach (LegacyRaidWorldCn115.DungeonState dungeon in array)
				{
					byte b = board.Dungeons[dungeon.Dungeon];
					if (b != dungeon.State)
					{
						if (!(await TrySend(c, 0, 573, LegacyRaidWorldCn115.EncodeDungeon(b, dungeon), ct)))
						{
							return false;
						}
						board.Dungeons[dungeon.Dungeon] = dungeon.State;
					}
				}
				if (board.Current != current)
				{
					if (!(await TrySend(c, 0, 572, snapshot, ct)))
					{
						return false;
					}
					board.Current = current;
				}
				return true;
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "MIST", "Board publication retained: " + ex.Message, c.ConnectionId);
				return false;
			}
		}
	}

	private bool PendingMistCrossing(GameConnectionState c)
	{
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure != null)
		{
			RaidBattle raid = questAdventure.Raid;
			if (raid != null && mistCrossings.TryGetValue((raid.RunId, raid.Party), out MistCrossingDelivery value) && value.Scene == raid)
			{
				if (value.Members.TryGetValue(c.Session.SelectedCharacterId.Value, out (long, bool, bool, bool) value2) && value2.Item1 == c.ConnectionId)
				{
					return !value2.Item4;
				}
				return true;
			}
		}
		return false;
	}

	private async Task CrossMist(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, ushort sequence, byte[] body, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		long actor = c.Session.SelectedCharacterId.Value;
		(string, long, ushort) key = (id, c.ConnectionId, sequence);
		if (mistCrossRequests.TryGetValue(key, out (byte[], RaidBattle) value))
		{
			if (!((ReadOnlySpan<byte>)value.Item1.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				throw new InvalidDataException("Mist crossing replay changed");
			}
			foreach (RaidBattle.Participant p in value.Item2.Members.Where((RaidBattle.Participant participant2) => participant2.Connection.QuestAdventure == participant2.State))
			{
				try
				{
					await DeliverMistCrossing(p, ct);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "RAID", "Committed Mist crossing retained: " + ex.Message, p.Connection.ConnectionId);
				}
			}
			return;
		}
		checked
		{
			if (adventure != null && mistCross != null && mistScene != null && mistSpawn != null)
			{
				QuestAdventureState state = c.QuestAdventure;
				if (state != null && state.Loaded)
				{
					RaidBattle source = state.Raid;
					if (source != null && !(source.RunId != id) && run.RuntimePhase.Symbol("floor") == 1)
					{
						Cn115RaidDirectory.Member[] group = OwnedParty(raid, run, actor);
						if (group.Any(delegate(Cn115RaidDirectory.Member m)
						{
							QuestAdventureState s = m.Connection.QuestAdventure;
							return s == null || !s.Loaded || s.Raid != source || !source.Members.Any((RaidBattle.Participant participant2) => participant2.Connection == m.Connection && participant2.State == s && participant2.Character == m.Character && participant2.EntrySent && participant2.RoomSent && participant2.MistReady);
						}) || PendingMistCrossing(c))
						{
							throw new InvalidDataException("Mist crossing precedes the frozen party's ready room");
						}
						BakalBattleCn115.Crossing crossing = BakalBattleCn115.ParseCrossing(body);
						PvfMistRaidTravel.Destination target = mistCross(catalog[11], (int)state.Profile.Id, (int)state.CurrentRoom.Map.MapId, crossing, run.RuntimePhase.Symbols);
						if (crossing.Dungeon == state.Profile.Id || run.RuntimePhase.DungeonStates.GetValueOrDefault(target.Dungeon) != "open")
						{
							throw new InvalidDataException("Mist crossing target is not currently open");
						}
						QuestAdventureProfile questAdventureProfile = mistScene(catalog[11], target.Dungeon).SelectDifficulty((byte)target.Difficulty);
						int num = Array.FindIndex(questAdventureProfile.Rooms, (QuestAdventureRoom r) => r.Map.MapId == target.TargetMap);
						if (num < 0 || questAdventureProfile.Rooms.Count((QuestAdventureRoom r) => r.Map.MapId == target.TargetMap) != 1 || questAdventureProfile.Rooms.Any((QuestAdventureRoom r) => r.Map.Records.Length != 0 || r.Layers.Length != 0))
						{
							throw new InvalidDataException("Mist crossing has no unique current empty MAP template");
						}
						Cn115RaidDirectory.Member[] array = group;
						foreach (Cn115RaidDirectory.Member member in array)
						{
							adventure.ValidateLegacyRaidMember(member.Connection, questAdventureProfile);
						}
						int num3 = Math.Max(run.MistLastActor + 1, group.Max((Cn115RaidDirectory.Member m) => Math.Max(m.Connection.NextOrdinaryMonster, (int)m.Character + 1)));
						RaidBattle battle = adventure.PrepareRaid(group, questAdventureProfile, id, group[0].Party, Math.Max(num3, (int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1));
						battle.IndependentRooms = run.Phase.Dungeons.Single((PvfModernRaidCatalog.Dungeon d) => d.Index == target.Dungeon).Type is "fors" or "sun moon";
						battle.ReturnSerial = run.Parties.Single((ModernRaidRun.PartyState partyState) => partyState.Party == battle.Party).ReturnSerial;
						BakalBattleCn115.Monster wire = (run.IsMistRelayDungeon(target.Dungeon) ? null : mistSpawn(catalog[11], target.Dungeon, num3));
						foreach (RaidBattle.Participant p2 in battle.Members)
						{
							RaidBattle.Participant participant = source.Members.Single((RaidBattle.Participant old) => old.Character == p2.Character && old.Account == p2.Account);
							p2.State.Life = participant.State.Life;
							p2.State.LifeRequests.UnionWith(participant.State.LifeRequests);
						}
						string key2 = $"mist-cross:{source.SceneId}:{process}:{c.ConnectionId}:{sequence}";
						if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, key2, body, Clock.GetUtcNow(), delegate(ModernRaidRun next)
						{
							if (!next.CrossMistDungeon(actor, (int)state.Profile.Id, target.Dungeon, wire, Clock.GetUtcNow(), group.Select((Cn115RaidDirectory.Member m) => m.Character).ToArray()))
							{
								throw new InvalidDataException("Mist crossing differs from its frozen paid party");
							}
							return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) == null)
						{
							throw new InvalidDataException("Mist crossing checkpoint conflict");
						}
						if ((object)wire != null)
						{
							array = group;
							for (int num2 = 0; num2 < array.Length; num2 = unchecked(num2 + 1))
							{
								array[num2].Connection.NextOrdinaryMonster = num3 + 1;
							}
						}
						(string, byte, int)[] array2 = (from keyValuePair in rooms
							where keyValuePair.Key.Run == id && keyValuePair.Key.Party == battle.Party
							select keyValuePair.Key).ToArray();
						foreach ((string, byte, int) key3 in array2)
						{
							rooms.Remove(key3);
						}
						rooms[(id, battle.Party, target.Dungeon)] = battle;
						Cn115QuestAdventure.BindRaid(battle, num, Array.Empty<byte>());
						mistCrossings[(id, battle.Party)] = new MistCrossingDelivery(battle, target.ContinuationMask);
						mistCrossRequests.Add(key, (body.ToArray(), battle));
						foreach (RaidBattle.Participant p in battle.Members)
						{
							try
							{
								await DeliverMistCrossing(p, ct);
							}
							catch (IOException ex2)
							{
								log.Write(ProtocolLogLevel.Warn, "RAID", "Committed Mist crossing retained: " + ex2.Message, p.Connection.ConnectionId);
							}
						}
						await Publish(OwnedMistRun(c, id), ct);
						return;
					}
				}
			}
			throw new InvalidDataException("Mist crossing has no owned loaded first-floor source");
		}
	}

	private async Task<bool> DeliverMistCrossing(RaidBattle.Participant p, CancellationToken ct)
	{
		RaidBattle raid = p.State.Raid;
		if (adventure == null || !mistCrossings.TryGetValue((raid.RunId, raid.Party), out MistCrossingDelivery delivery) || delivery.Scene != raid || p.Connection.QuestAdventure != p.State)
		{
			return false;
		}
		(long Connection, bool Left, bool Acknowledged, bool Finished) stage = delivery.Members.GetValueOrDefault(p.Character);
		if (stage.Connection != p.Connection.ConnectionId)
		{
			stage = (Connection: p.Connection.ConnectionId, Left: false, Acknowledged: false, Finished: false);
		}
		if (stage.Finished && p.EntrySent)
		{
			return false;
		}
		if (!stage.Left)
		{
			await adventure.LeaveMistCrossingSceneAsync(p, ct);
			stage.Left = true;
			delivery.Members[p.Character] = stage;
		}
		if (!p.EntrySent)
		{
			await adventure.EnterMistCrossingAsync(p, delivery.ContinuationMask, ct);
		}
		if (!stage.Acknowledged)
		{
			if (!(await TrySend(p.Connection, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct)))
			{
				return true;
			}
			stage.Acknowledged = true;
			delivery.Members[p.Character] = stage;
		}
		await adventure.FinishMistCrossingAsync(p, ct);
		stage.Finished = true;
		delivery.Members[p.Character] = stage;
		return true;
	}

	private async Task PublishMistActors(ModernRaidRun run, GameConnectionState c, CancellationToken ct)
	{
		if (await PublishMistStaticDeath(run, c, ct) || adventure == null)
		{
			return;
		}
		QuestAdventureState state = c.QuestAdventure;
		if (state == null || !state.Loaded)
		{
			return;
		}
		RaidBattle raid = state.Raid;
		if (raid == null || raid.RunId != run.Id.ToString("N") || raid.Actors.Count == 0)
		{
			return;
		}
		RaidBattle.Participant participant = raid.Members.SingleOrDefault((RaidBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId);
		if (participant == null || !participant.MistReady)
		{
			return;
		}
		ModernRaidRun.MistActor target = run.MistActors.SingleOrDefault((ModernRaidRun.MistActor a) => a.Dungeon == state.Profile.Id);
		if ((object)target == null)
		{
			return;
		}
		if (!raid.Actors.Any((RaidBattle.Actor a) => a.Generation == target.Generation && a.Wire.Actor == target.Wire.Actor))
		{
			raid.Actors.RemoveAll((RaidBattle.Actor a) => a.Location == target.Dungeon);
			raid.Actors.Add(new RaidBattle.Actor(target.Dungeon, target.Generation, target.Type, PvfMistSunMoon.ActorRoom(target.Type), target.Wire)
			{
				Defeated = target.Defeated
			});
		}
		raid.Actors.Single((RaidBattle.Actor a) => a.Wire.Actor == target.Wire.Actor).Defeated = target.Defeated;
		if (!target.Defeated)
		{
			await adventure.SpawnRaidActorsAsync(participant, ct);
			return;
		}
		ushort actor = checked((ushort)target.Wire.Actor);
		if (participant.Spawned.Contains((state.RoomGeneration, actor)) && !state.Dead.Contains(actor))
		{
			await adventure.SendMistDeathAsync(c, actor, target.Type, ct);
			state.Dead.Add(actor);
		}
	}

	private static bool WaitForMistMuActorDelivery(ModernRaidRun run, GameConnectionState connection)
	{
		if (run.RaidId == 11 && run.RuntimePhase.Symbol("mu dungeon battle state") == 1)
		{
			QuestAdventureState state = connection.QuestAdventure;
			if (state != null)
			{
				RaidBattle raid = state.Raid;
				if (raid != null && state.Profile.Id == 100003667)
				{
					ModernRaidRun.MistActor mistActor = run.MistActors.SingleOrDefault((ModernRaidRun.MistActor a) => a.Dungeon == state.Profile.Id);
					if ((object)mistActor != null && mistActor.Type == "mu")
					{
						RaidBattle.Participant participant = raid.Members.SingleOrDefault((RaidBattle.Participant m) => m.Connection == connection);
						if (participant != null)
						{
							return !participant.Spawned.Contains((state.RoomGeneration, mistActor.Wire.Actor));
						}
						return false;
					}
				}
			}
		}
		return false;
	}

	private static bool WaitForMistMuLoadingAck(ModernRaidRun run, GameConnectionState connection, RaidWorldCn115.TimerValue timer)
	{
		bool flag = run.RaidId != 11 || run.RuntimePhase.Symbol("mu dungeon battle state") != 1;
		if (!flag)
		{
			int kind = timer.Kind;
			bool flag2 = (uint)(kind - 42) <= 1u;
			flag = !flag2;
		}
		if (!flag && timer.Key == 0)
		{
			QuestAdventureState state = connection.QuestAdventure;
			if (state != null)
			{
				RaidBattle raid = state.Raid;
				if (raid != null && state.Profile.Id == 100003667)
				{
					ModernRaidRun.MistActor target = run.MistActors.SingleOrDefault((ModernRaidRun.MistActor a) => a.Dungeon == state.Profile.Id);
					if ((object)target != null && target.Type == "mu")
					{
						RaidBattle.Participant participant = raid.Members.SingleOrDefault((RaidBattle.Participant m) => m.Connection == connection);
						if (participant != null && !participant.MistReady)
						{
							return raid.Actors.Any((RaidBattle.Actor a) => a.Generation == target.Generation && a.Wire.Actor == target.Wire.Actor);
						}
						return false;
					}
				}
			}
		}
		return false;
	}

	public async Task<bool> HandleMistPartyAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot raid = raids.Find(c);
		if ((object)raid != null)
		{
			RaidCommandCn115.CreateRequest options = raid.Options;
			if ((object)options != null && options.Raid == 11)
			{
				string runId = raid.RunId;
				if (runId != null)
				{
					byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length > 13)
					{
						try
						{
							ModernRaidRun modernRaidRun = OwnedMistRun(c, runId);
							bool flag = c.QuestAdventure != null || c.PendingReturnTownCharacterId.HasValue;
							if (!flag)
							{
								ModernRaidRun.RunState state = modernRaidRun.State;
								bool flag2 = (uint)state <= 2u;
								flag = !flag2;
							}
							if (flag)
							{
								throw new InvalidDataException("Mist combat party requires its paid town roster");
							}
							ReadOnlySpan<byte> span = frame.Span;
							PartyCn115.CreateRequest options2 = PartyCn115.ParseCreate(Cn115PacketCipher.Transform(cn115KeyMaterial, 12, span.Slice(13), encrypt: false))with
							{
								Capacity = checked((byte)catalog[11].PartyMemberMax)
							};
							Cn115RaidDirectory.Member[] group = OwnedParty(raid, modernRaidRun, c.Session.SelectedCharacterId.Value);
							if (!c.QuestTownId.HasValue || group.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure != null || m.Connection.PendingReturnTownCharacterId.HasValue || m.Connection.QuestTownId != c.QuestTownId || m.Connection.QuestTownArea != c.QuestTownArea || m.Connection.Cn115ServerNo != raid.Server || m.Connection.Cn115ChannelNo != raid.Channel))
							{
								throw new InvalidDataException("Mist combat party is not in its owned camp");
							}
							byte[] body = PartyCn115.EncodeRoster((ushort)raid.Key, raid.Server, raid.Channel, options2, group.Select((Cn115RaidDirectory.Member m, int seat) => checked(new PartyCn115.Member((byte)seat, (ushort)m.Character, Convert.FromHexString(MistPartyWire.MemberHex)))).ToArray(), 0, Convert.FromHexString(MistPartyWire.InfoHex), Convert.FromHexString(MistPartyWire.TailHex), default(ReadOnlySpan<byte>), 0, default(ReadOnlySpan<byte>));
							Dictionary<long, byte[][]> identities = group.ToDictionary((Cn115RaidDirectory.Member m) => m.Character, (Cn115RaidDirectory.Member member2) => (from m in @group
								where m.Character != member2.Character
								select projection.CombatPartyIdentity(member2.Connection, m)).ToArray());
							bool delivered = true;
							Cn115RaidDirectory.Member[] array = group;
							foreach (Cn115RaidDirectory.Member member in array)
							{
								GameConnectionState recipient = member.Connection;
								try
								{
									byte[][] array2 = identities[member.Character];
									foreach (byte[] array3 in array2)
									{
										await recipient.Sink.SendAsync(array3, "CN115 Mist combat party member identity", ct);
									}
								}
								catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
								{
									log.Write(ProtocolLogLevel.Warn, "MIST", "Combat party identity retained for C12 retry: " + ex.Message, recipient.ConnectionId);
									delivered = false;
									continue;
								}
								if (!(await TrySend(recipient, 0, 9, body, ct)))
								{
									delivered = false;
								}
							}
							if (delivered)
							{
								await TrySend(c, 1, 12, new byte[1] { 1 }, ct);
							}
						}
						catch (Exception ex2) when (((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? 1 : 0) != 0)
						{
							log.Write(ProtocolLogLevel.Warn, "MIST", "C12 rejected: " + ex2.Message, c.ConnectionId);
							await TrySend(c, 1, 12, LegionCommandCn115.Failure(MistPartyWire.FailureCode), ct);
						}
						return true;
					}
				}
			}
		}
		return false;
	}

	private async Task PublishMistResult(ModernRaidRun run, CancellationToken ct)
	{
		if (run.RaidId != 11 || !run.IsFinalResult || run.State == ModernRaidRun.RunState.Failed)
		{
			return;
		}
		await RetryRooms(ct);
		string id = run.Id.ToString("N");
		if (run.State == ModernRaidRun.RunState.Succeeded && Awards != null)
		{
			ModernRaidRun.Member member = run.Members.First();
			SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
			if (Awards.Complete(actor, id, Clock.GetUtcNow(), Random.Shared))
			{
				run = runs.Find(actor, id, Clock.GetUtcNow());
			}
		}
		if (run.State == ModernRaidRun.RunState.Result && Auction != null && run.Auction == null
			&& (run.Members.Count != 1 || run.MovieFinished.Contains(run.Leader)))
		{
			ModernRaidRun.Member member2 = run.Members.First();
			SpecialDungeonOwner actor2 = new SpecialDungeonOwner(member2.Account, member2.Character);
			if (Auction.Open(actor2, id, Clock.GetUtcNow(), Random.Shared))
			{
				run = runs.Find(actor2, id, Clock.GetUtcNow());
			}
		}
		Cn115RaidDirectory.Snapshot raid = raids.SynchronizeRun(run);
		ModernRaidRun.Checkpoint checkpoint = run.Capture();
		sbyte phase;
		byte[] report;
		byte[] state;
		checked
		{
			phase = (sbyte)run.PhaseIndex;
			uint elapsed = (uint)Math.Clamp((run.RuntimePhase.Now - (checkpoint.PhaseStartedAt ?? run.RuntimePhase.Now)).TotalSeconds, 0.0, 4294967295.0);
			report = projection.MistResult(phase, elapsed);
			state = RaidCommandCn115.EncodeState(3, phase);
		}
		foreach (Cn115RaidDirectory.Member member3 in raid.Members.Where(Current))
		{
			GameConnectionState c = member3.Connection;
			if (c.QuestAdventure != null || roomReturns.ContainsKey((id, member3.Character)) || !run.Owns(member3.Account, member3.Character, c.ConnectionId))
			{
				continue;
			}
			(string, long) key = (id, c.ConnectionId);
			if (!delivery.TryGetValue(key, out Delivery sent))
			{
				Dictionary<(string, long), Delivery> dictionary = delivery;
				Delivery value;
				sent = (value = new Delivery());
				dictionary.Add(key, value);
			}
			byte[] roster = RaidRosterCn115.EncodeFull(projection.Record(raid, (byte)3, phase));
			if (!((ReadOnlySpan<byte>)sent.Roster.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)roster))
			{
				if (!(await TrySend(c, 0, 578, roster, ct)))
				{
					continue;
				}
				sent.Roster = roster;
			}
			bool flag;
			if (run.MovieFinished.Contains(member3.Character))
			{
				if (run.State == ModernRaidRun.RunState.Result && Awards != null && !sent.Cards)
				{
					try
					{
						if (Auction == null)
						{
							goto IL_06b1;
						}
						RaidAuction auction = run.Auction;
						if (auction != null)
						{
							if (sent.AuctionMembers)
							{
								goto IL_0606;
							}
							if (await TrySend(c, 0, 2061, projection.AuctionMembers(run), ct))
							{
								sent.AuctionMembers = true;
								goto IL_0606;
							}
						}
						goto end_IL_0539;
						IL_07d8:
						byte[][] cards = projection.MistCards(Awards.Read(run), member3.Character);
						while (sent.MistCardCursor < cards.Length && await TrySend(c, 0, 587, cards[sent.MistCardCursor], ct))
						{
							sent.MistCardCursor++;
						}
						flag = sent.MistCardCursor == cards.Length;
						if (flag)
						{
							flag = await TrySend(c, 0, 574, RaidCommandCn115.EncodeState(6, phase), ct);
						}
						if (flag)
						{
							sent.Cards = true;
						}
						goto IL_09a1;
						IL_0606:
						if (sent.AuctionPreview)
						{
							goto IL_06b1;
						}
						int firstLot = auction.Index + (auction.State == RaidAuction.Stage.Settled ? 1 : 0);
						if (!(await TrySend(c, 0, 2060, projection.MistAuctionPreview(auction, firstLot), ct)))
						{
							continue;
						}
						sent.AuctionPreview = true;
						sent.AuctionBase = firstLot;
						sent.AuctionStarted = firstLot - 1;
						goto IL_06b1;
						IL_06b1:
						if (!sent.RewardInventory)
						{
							await projection.RewardInventory(c, ct);
							sent.RewardInventory = true;
						}
						if (sent.CardsTown)
						{
							goto IL_07d8;
						}
						if (!(await TrySend(c, 0, 574, RaidCommandCn115.EncodeState(4, phase), ct)))
						{
							continue;
						}
						sent.CardsTown = true;
						goto IL_07d8;
						end_IL_0539:;
					}
					catch (IOException ex)
					{
						log.Write(ProtocolLogLevel.Warn, "MIST-RAID", "Committed cards retained: " + ex.Message, c.ConnectionId);
						goto IL_09a1;
					}
					continue;
				}
				goto IL_09a1;
			}
			if (!((ReadOnlySpan<byte>)sent.Result.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)report))
			{
				if (!(await TrySend(c, 0, 588, report, ct)))
				{
					continue;
				}
				sent.Result = report;
			}
			flag = !((ReadOnlySpan<byte>)sent.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)state);
			if (flag)
			{
				flag = await TrySend(c, 0, 574, state, ct);
			}
			if (flag)
			{
				sent.State = state;
			}
			sent = null;
			continue;
			IL_09a1:
			int num;
			if (sent.Cards && Auction != null && run.Auction != null)
			{
				RaidAuction.Stage? auctionState = sent.AuctionState;
				num = ((!auctionState.HasValue) ? 1 : 0);
			}
			else
			{
				num = 0;
			}
			flag = (byte)num != 0;
			if (flag)
			{
				flag = await TrySend(c, 0, 574, RaidCommandCn115.EncodeState(7, phase), ct);
			}
			if (flag)
			{
				sent.AuctionState = RaidAuction.Stage.Preview;
			}
		}
		if (Cn115RaidAuction.CanRunSoloMistAuction(run))
		{
			var leader = run.Members.Single();
			if (delivery.TryGetValue((id, leader.Connection), out var view) && view.Cards &&
				view.AuctionState.HasValue)
			{
				var advanced = AdvanceAuction(run);
				if (advanced.Auction?.State != RaidAuction.Stage.Preview)
					await PublishAuction(advanced, ct);
			}
		}
	}

	private async Task HandleMistMovie(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 21)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || c.QuestAdventure != null || c.Disconnected.IsCancellationRequested)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		if ((object)snapshot == null)
		{
			return;
		}
		string runId = snapshot.RunId;
		if (runId == null)
		{
			return;
		}
		RaidCommandCn115.CreateRequest options = snapshot.Options;
		if ((object)options == null || options.Raid != 11 || !delivery.TryGetValue((runId, c.ConnectionId), out Delivery sent) || sent.Result.Length == 0)
		{
			return;
		}
		try
		{
			ModernRaidRun modernRaidRun = OwnedMistRun(c, runId);
			if (!modernRaidRun.IsFinalResult || modernRaidRun.State == ModernRaidRun.RunState.Failed || !((ReadOnlySpan<byte>)sent.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)RaidCommandCn115.EncodeState(3, checked((sbyte)modernRaidRun.PhaseIndex))))
			{
				return;
			}
			byte b = RaidResultCn115.ParseMovie(Cn115PacketCipher.Transform(cn115KeyMaterial, 651, frame.Span.Slice(13), encrypt: false));
			if (modernRaidRun.MovieFinished.Contains(c.Session.SelectedCharacterId.Value))
			{
				await PublishMistResult(modernRaidRun, ct);
			}
			else if (b == 0)
			{
				bool flag = !sent.MovieSkip;
				if (flag)
				{
					flag = await TrySend(c, 0, 586, Array.Empty<byte>(), ct);
				}
				if (flag)
				{
					sent.MovieSkip = true;
				}
			}
			else
			{
				SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
				if ((object)runs.Execute(owner, runId, $"movie-finished:{owner.Character}", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(ModernRaidRun next)
				{
					if (!next.FinishMovie(owner.Character))
					{
						throw new InvalidDataException("Unowned Mist movie callback");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) != null)
				{
					await PublishMistResult(OwnedMistRun(c, runId), ct);
				}
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "MIST-RAID", "C651 rejected: " + ex.Message, c.ConnectionId);
		}
	}

	private async Task RetreatMistRoom(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, RaidBattle.Participant member, ushort opcode, ushort sequence, byte[] body, CancellationToken ct)
	{
		QuestAdventureState state = member.State;
		RaidBattle scene = state.Raid;
		string id = scene.RunId;
		if (OwnedParty(raid, run, member.Character).Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != scene))
		{
			throw new InvalidDataException("Mist retreat requires the complete owned battle party");
		}
		string key = $"mist-retreat:{state.RunId}:{process}:{c.ConnectionId}:{opcode}:{sequence}";
		byte[] identity = ((opcode != 42 || body.Length != 0) ? body : new byte[2]
		{
			(byte)opcode,
			(byte)(opcode >> 8)
		});
		checked
		{
			if ((object)runs.Execute(new SpecialDungeonOwner(member.Account, member.Character), id, key, identity, Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!next.RetreatMistDungeon(member.Character, (int)state.Profile.Id, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Mist retreat is outside owned battle");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			foreach (RaidBattle.Participant item in scene.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State))
			{
				(string, long) tuple = (id, item.Character);
				roomReturns[tuple] = item;
				if (opcode == 72)
				{
					mistRetreatAcknowledgements[tuple] = null;
				}
				else
				{
					roomReturnAcknowledgements.Add(tuple);
				}
			}
			rooms.Remove((id, scene.Party, (int)state.Profile.Id));
			await RetryRooms(ct);
			await Publish(OwnedMistRun(c, id), ct);
		}
	}

	private async Task AcknowledgeMistRetreat(RaidBattle.Participant p, CancellationToken ct)
	{
		(string RunId, long Character) key = (RunId: p.State.Raid.RunId, Character: p.Character);
		if (mistRetreatAcknowledgements.TryGetValue(key, out var value) && value != p.Connection.ConnectionId)
		{
			await adventure.AcknowledgeLegionResult(p.Connection, 1, 2, ct);
			mistRetreatAcknowledgements[key] = p.Connection.ConnectionId;
		}
	}

	private async Task MoveMistRoom(GameConnectionState c, ModernRaidRun run, RaidBattle.Participant member, ushort opcode, ushort sequence, byte[] body, CancellationToken ct)
	{
		QuestAdventureState state = member.State;
		RaidBattle raid = state.Raid;
		string id = raid.RunId;
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		string key = $"mist-room:{process}:{c.ConnectionId}:{opcode}:{sequence}";
		if ((object)runs.Receipt(actor, id, key, body) != null)
		{
			await RetryRooms(ct);
		}
		else
		{
			if (!state.Loaded || !member.MistReady || !raid.IndependentRooms || !member.RoomSent || state.PartySeat != member.Seat)
			{
				return;
			}
			int x;
			int y;
			byte[] placement;
			if (opcode == 2070)
			{
				BakalBattleCn115.Movement movement = BakalBattleCn115.ParseMovement(body);
				x = movement.X;
				y = movement.Y;
				placement = movement.Placement;
			}
			else
			{
				if (body.Length != 128 || body[10] != 0)
				{
					return;
				}
				DungeonCharacterLife life = state.Life;
				if ((object)life != null && life.Dead)
				{
					return;
				}
				x = body[0];
				y = body[1];
				placement = MoveMapCn115.Placement(body);
			}
			int target = Array.FindIndex(state.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
			if (target >= 0 && target != state.Room && (object)runs.Execute(actor, id, key, body, Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!next.MoveMistRoom(member.Character, state.Profile, state.Room, target, placement, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Mist movement differs from its owned current PVF warp");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null)
			{
				state.Room = target;
				state.Layer = -1;
				state.EntryDirection = null;
				state.RaidPlacement = placement.ToArray();
				state.Loaded = false;
				member.RoomSent = false;
				member.MistReady = false;
				await RetryRooms(ct);
				await Publish(OwnedMistRun(c, id), ct);
			}
		}
	}

	private async Task<bool> PublishMistStaticDeath(ModernRaidRun run, GameConnectionState c, CancellationToken ct)
	{
		if (adventure != null)
		{
			QuestAdventureState state = c.QuestAdventure;
			if (state != null && state.Loaded)
			{
				RaidBattle raid = state.Raid;
				if (raid != null && !(raid.RunId != run.Id.ToString("N")))
				{
					ModernRaidRun.MistStaticBattle battle = run.MistStaticBattles.SingleOrDefault((ModernRaidRun.MistStaticBattle b) => b.Dungeon == state.Profile.Id);
					if ((object)battle != null)
					{
						RaidBattle.Participant participant = raid.Members.SingleOrDefault((RaidBattle.Participant p) => p.Connection == c && p.State == state);
						if (participant == null || !participant.MistReady || !participant.RoomSent || !battle.Defeated)
						{
							return true;
						}
						foreach (ModernRaidRun.MistStaticActor target in battle.Actors.Where((ModernRaidRun.MistStaticActor a) => a.Room == state.Room && !state.Dead.Contains(a.Instance)))
						{
							await adventure.SendMistDeathAsync(c, target.Instance, battle.Type, ct);
							state.Dead.Add(target.Instance);
						}
						return true;
					}
				}
			}
		}
		return false;
	}

	private async Task<bool> ReadyMistStatics(GameConnectionState c, ModernRaidRun run, RaidBattle.Participant member, CancellationToken ct)
	{
		QuestAdventureState state = member.State;
		if (!run.MistStaticBattles.Any((ModernRaidRun.MistStaticBattle b) => b.Dungeon == state.Profile.Id))
		{
			return false;
		}
		if (!member.RoomSent || !run.OwnsMistStaticRoom(member.Character, checked((int)state.Profile.Id), state.Room, state.CurrentRoom.Map))
		{
			throw new InvalidDataException("Mist static ready differs from its frozen owned MAP");
		}
		if (await TrySend(c, 1, 2188, Convert.FromHexString(state.Profile.LoadingAckHex), ct))
		{
			member.MistReady = true;
		}
		return true;
	}

	public void AttachNabel(Func<int, byte, QuestAdventureProfile> scene)
	{
		if (nabelScene != null)
		{
			throw new InvalidOperationException("Artificial God scenes already attached");
		}
		nabelScene = scene;
	}

	private ModernRaidRun OwnedNabelRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		ModernRaidRun modernRaidRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (modernRaidRun == null || !modernRaidRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId) || !modernRaidRun.IsNabel || modernRaidRun.Closed)
		{
			throw new InvalidDataException("No owned active Artificial God run");
		}
		return modernRaidRun;
	}

	private async Task<bool> HandleNabelAsync(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, string id, ushort opcode, ReadOnlyMemory<byte> frame, byte[] keys, CancellationToken ct)
	{
		RaidBattle raidBattle = c.QuestAdventure?.Raid;
		bool scene = raidBattle != null && raidBattle.RunId == id;
		bool flag;
		switch (opcode)
		{
		case 654:
		case 2062:
		case 2070:
		case 2304:
		case 2305:
		case 2309:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		bool flag2 = flag;
		flag = !scene && !flag2;
		if (flag)
		{
			ushort num = opcode;
			bool flag3 = (((uint)(num - 15) <= 1u || num == 46 || (uint)(num - 69) <= 3u) ? true : false);
			flag = !flag3;
		}
		if (flag)
		{
			return false;
		}
		flag = scene && !flag2;
		if (flag)
		{
			bool flag3;
			switch (opcode)
			{
			case 16:
			case 37:
			case 39:
			case 42:
			case 45:
			case 72:
				flag3 = true;
				break;
			default:
				flag3 = false;
				break;
			}
			flag = !flag3;
		}
		if (flag)
		{
			return true;
		}
		byte[] body = ((frame.Length > 13) ? Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false) : Array.Empty<byte>());
		switch (opcode)
		{
		case 37:
		case 39:
		case 45:
		case 2305:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			log.Write(ProtocolLogLevel.Info, "NABEL", $"C{opcode} scene={scene} body={Convert.ToHexString(body)}", c.ConnectionId);
		}
		try
		{
			if (adventure == null || nabelScene == null || OperationGate == null || frame.Length < 13)
			{
				throw new InvalidDataException("Artificial God room adapter unavailable");
			}
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			ModernRaidRun modernRaidRun = OwnedNabelRun(c, id);
			if (modernRaidRun.State == ModernRaidRun.RunState.Fighting && Clock.GetUtcNow() > modernRaidRun.RuntimePhase.Now)
			{
				await Advance(id, owner, ct);
				modernRaidRun = OwnedNabelRun(c, id);
			}
			if (roomReturns.ContainsKey((id, owner.Character)))
			{
				await RetryRooms(ct);
				return true;
			}
			if (modernRaidRun.State != ModernRaidRun.RunState.Fighting)
			{
				return true;
			}
			switch (opcode)
			{
			case 15:
				if (!scene && body.Length >= 4)
				{
					await EnterNabelFromTown(c, raid, modernRaidRun, BinaryPrimitives.ReadInt32LittleEndian(body), ct);
				}
				break;
			case 16:
				if (!scene && body.Length >= 5)
				{
					await EnterNabelFromTown(c, raid, modernRaidRun, BinaryPrimitives.ReadInt32LittleEndian(body), ct);
				}
				break;
			case 2062:
				if (scene)
				{
					await CrossNabel(c, raid, modernRaidRun, frame, body, ct);
				}
				break;
			case 2305:
				if (scene)
				{
					await ReportNabelDamage(c, modernRaidRun, RaidObjectDamageCn115.ParseDamage(body), ct);
				}
				break;
			case 2309:
				NabelCn115.ParseUseBuff(body);
				await TrySend(c, 1, 2309, NabelCn115.UseBuffResult(success: false, 0), ct);
				break;
			case 37:
				if (scene && body.Length == 16)
				{
					await LoadNabel(c, modernRaidRun, ct);
				}
				break;
			case 39:
				if (scene)
				{
					int num2 = body.Length;
					if (num2 >= 88 && num2 <= 512 && body.Length % 8 == 0)
					{
						await NabelMonsterDied(c, modernRaidRun, BinaryPrimitives.ReadUInt16LittleEndian(body), ct);
					}
				}
				break;
			case 42:
				if (scene && body.Length == 0)
				{
					await RetreatNabel(c, raid, modernRaidRun, exit: false, ct);
				}
				break;
			case 72:
				if (scene && body.Length >= 3 && body[0] == 1 && body[1] == 2 && body[2] == 1 && ((ReadOnlySpan<byte>)body.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
				{
					await RetreatNabel(c, raid, modernRaidRun, exit: true, ct);
				}
				break;
			case 45:
				if (scene && body.Length == 128)
				{
					await MoveNabel(c, raid, modernRaidRun, body[0], body[1], MoveMapCn115.Placement(body), body[10] != 0, ct);
				}
				break;
			case 2070:
				if (scene)
				{
					BakalBattleCn115.Movement movement = BakalBattleCn115.ParseMovement(body);
					await MoveNabel(c, raid, modernRaidRun, movement.X, movement.Y, movement.Placement, nativeAuto: false, ct, scripted: true);
				}
				break;
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "NABEL", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
		}
		return true;
	}

	private static int NabelHomeDungeon(ModernRaidRun run)
	{
		return run.NabelLocation(90)?.DungeonIndex ?? 0;
	}

	private async Task EnterNabelFromTown(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, int dungeon, CancellationToken ct)
	{
		long value = c.Session.SelectedCharacterId.Value;
		Cn115RaidDirectory.Member[] array = OwnedParty(raid, run, value);
		uint? questTownId = c.QuestTownId;
		int num;
		int num2;
		if (questTownId.HasValue)
		{
			uint town = questTownId.GetValueOrDefault();
			if (!array.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure != null || m.Connection.QuestTownId != town || m.Connection.QuestTownArea != c.QuestTownArea || m.Connection.PendingReturnTownCharacterId.HasValue))
			{
				ModernRaidRun.PartyState partyState = run.NabelParty(value) ?? throw new InvalidDataException("No Artificial God party");
				ModernRaidPhase phase = run.RuntimePhase;
				int? location;
				if (dungeon == NabelHomeDungeon(run))
				{
					location = partyState.Location;
					if (location.HasValue)
					{
						int valueOrDefault = location.GetValueOrDefault();
						PvfModernRaidCatalog.Location? location2 = run.NabelLocation(valueOrDefault);
						if ((object)location2 != null && location2.DungeonIndex == dungeon)
						{
							num = valueOrDefault;
							goto IL_0129;
						}
					}
					num = 90;
					goto IL_0129;
				}
				int[] array2 = (from l in run.Phase.Locations
					where l.DungeonIndex == dungeon && ModernRaidPhase.IsNabelField(l.Index) && !phase.IsNabelLocked(l.Index)
					select l.Index).Order().ToArray();
				if (array2.Length == 0)
				{
					throw new InvalidDataException($"Dungeon {dungeon} is not an Artificial God entry");
				}
				location = partyState.NabelLastField;
				if (location.HasValue)
				{
					int valueOrDefault2 = location.GetValueOrDefault();
					if (array2.Contains(valueOrDefault2))
					{
						num2 = valueOrDefault2;
						goto IL_0208;
					}
				}
				num2 = array2.FirstOrDefault((int l) => !phase.NabelObjects.Values.Any((ModernRaidPhase.NabelObject o) => o.Placed && !o.Dead && o.Location == l), array2[0]);
				goto IL_0208;
			}
		}
		throw new InvalidDataException("Artificial God party is not in its town camp");
		IL_0208:
		int location3 = num2;
		goto IL_0280;
		IL_0280:
		await EnterNabelLocation(c, array, run, location3, null, NabelEntry.Requested, null, ct);
		return;
		IL_0129:
		location3 = num;
		goto IL_0280;
	}

	private async Task CrossNabel(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		BakalBattleCn115.Crossing crossing = BakalBattleCn115.ParseCrossing(body);
		(long, ushort, ushort) tuple = (c.ConnectionId, 2062, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
		if (battleRequests.TryGetValue(tuple, out var previous))
		{
			if (!((ReadOnlySpan<byte>)previous.Body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				throw new InvalidDataException("Nabel crossing replay changed");
			}
			await TrySend(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct);
			foreach (RaidBattle.Participant item in previous.Scene.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && !p.EntrySent))
			{
				await adventure.EnterRaidAsync(item, ct);
			}
			return;
		}
		long value = c.Session.SelectedCharacterId.Value;
		Cn115RaidDirectory.Member[] array = OwnedParty(raid, run, value);
		RaidBattle source = c.QuestAdventure.Raid;
		if (array.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != source || !m.Connection.QuestAdventure.Loaded))
		{
			throw new InvalidDataException("Nabel crossing requires the loaded owned party room");
		}
		int[] spawn = ((crossing.SpawnX == 0 && crossing.SpawnY == 0) ? null : new int[4] { crossing.SpawnX, crossing.SpawnY, crossing.Width, crossing.Height });
		int? num = run.NabelLocationAt(crossing.Dungeon, crossing.X, crossing.Y);
		if (num.HasValue)
		{
			int valueOrDefault = num.GetValueOrDefault();
			await EnterNabelLocation(c, array, run, valueOrDefault, spawn, NabelEntry.Crossed, (tuple, body), ct);
		}
		else
		{
			await EnterNabelObject(c, array, run, crossing, spawn, (Key: tuple, Body: body), ct);
		}
	}

	private async Task EnterNabelLocation(GameConnectionState c, Cn115RaidDirectory.Member[] group, ModernRaidRun run, int location, int[]? spawn, NabelEntry entry, ((long, ushort, ushort) Key, byte[] Body)? wire, CancellationToken ct)
	{
		PvfModernRaidCatalog.Location location2 = run.NabelLocation(location) ?? throw new InvalidDataException("Unknown Artificial God location");
		int[] coordinates = location2.Coordinates;
		if (coordinates != null && coordinates.Length == 2)
		{
			int x = coordinates[0];
			int y = coordinates[1];
			QuestAdventureProfile questAdventureProfile = nabelScene(location2.DungeonIndex, run.NabelModeValue);
			int num = Array.FindIndex(questAdventureProfile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
			if (num < 0)
			{
				throw new InvalidDataException($"Artificial God location {location} has no room");
			}
			long actor = c.Session.SelectedCharacterId.Value;
			string receipt = $"nabel-place:{process}:{c.ConnectionId}:{++tick}:{location}";
			await CommitNabelRoom(c, group, run, questAdventureProfile, num, spawn, entry, wire, receipt, delegate(ModernRaidRun next)
			{
				if (!next.PlaceNabelParty(actor, location, Clock.GetUtcNow()))
				{
					throw new InvalidDataException($"Artificial God location {location} is locked or not owned");
				}
			}, ct);
			return;
		}
		throw new InvalidDataException("Artificial God location has no authored cell");
	}

	private async Task EnterNabelObject(GameConnectionState c, Cn115RaidDirectory.Member[] group, ModernRaidRun run, BakalBattleCn115.Crossing request, int[]? spawn, ((long, ushort, ushort) Key, byte[] Body) wire, CancellationToken ct)
	{
		long actor = c.Session.SelectedCharacterId.Value;
		ModernRaidRun.PartyState party = run.NabelParty(actor) ?? throw new InvalidDataException("No Artificial God party");
		ModernRaidPhase.NabelObject o = (from nabelObject in run.RuntimePhase.NabelObjects.Values
			where nabelObject.Placed && !nabelObject.Dead && nabelObject.Location == party.Location && run.NabelDefinition(nabelObject.Id)?.BattleDungeon == request.Dungeon
			orderby nabelObject.Type
			select nabelObject).FirstOrDefault() ?? throw new InvalidDataException($"No Artificial God object battle {request.Dungeon} at location {party.Location}");
		PvfNabelCatalog.ObjectDefinition objectDefinition = run.NabelDefinition(o.Id);
		QuestAdventureProfile questAdventureProfile = nabelScene(request.Dungeon, run.NabelModeValue);
		uint monster = checked((uint)objectDefinition.MonsterFor(o.Level));
		int num = Array.FindIndex(questAdventureProfile.Rooms, (QuestAdventureRoom r) => r.Map.Records.Any((byte[] record) => BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)) == monster));
		if (num < 0)
		{
			num = Array.FindIndex(questAdventureProfile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == request.X && r.Map.Prefix[1] == request.Y);
		}
		if (num < 0)
		{
			throw new InvalidDataException("Artificial God object " + o.Id + " has no battle room");
		}
		string receipt = $"nabel-battle:{process}:{c.ConnectionId}:{++tick}:{o.Id}:{o.Generation}";
		log.Write(ProtocolLogLevel.Info, "NABEL", $"Battle {o.Id} level{o.Level} monster{monster} room{num} at {party.Location}", c.ConnectionId);
		await CommitNabelRoom(c, group, run, questAdventureProfile, num, spawn, NabelEntry.Crossed, wire, receipt, delegate(ModernRaidRun next)
		{
			if (!next.EnterNabelBattle(actor, o.Id, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Artificial God object " + o.Id + " is no longer engageable");
			}
		}, ct);
	}

	private async Task CommitNabelRoom(GameConnectionState c, Cn115RaidDirectory.Member[] group, ModernRaidRun run, QuestAdventureProfile profile, int target, int[]? spawn, NabelEntry entry, ((long, ushort, ushort) Key, byte[] Body)? wire, string receipt, Action<ModernRaidRun> mutate, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		long value = c.Session.SelectedCharacterId.Value;
		QuestAdventureRoom questAdventureRoom = profile.Rooms[target];
		object obj = spawn;
		if (obj == null)
		{
			int[] bakalStartArea = questAdventureRoom.BakalStartArea;
			obj = ((bakalStartArea != null && bakalStartArea.Length == 4) ? bakalStartArea : new int[4]);
		}
		int[] array = (int[])obj;
		byte[] placement = Placement(questAdventureRoom, array[0], array[1], array[2], array[3]);
		byte party = run.NabelParty(value).Party;
		checked
		{
			RaidBattle battle = adventure.PrepareRaid(group, profile, id, party, (int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1);
			foreach (RaidBattle.Participant member in battle.Members)
			{
				member.State.Life = member.Connection.QuestAdventure?.Life;
			}
			SpecialDungeonOwner actor = new SpecialDungeonOwner(c.Session.AccountId.Value, value);
			if ((object)runs.Execute(actor, id, receipt, wire?.Body ?? Encoding.UTF8.GetBytes(receipt), Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				mutate(next);
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Artificial God move checkpoint conflict");
			}
			battle.ReturnSerial = runs.Find(actor, id, Clock.GetUtcNow()).NabelParty(value).NabelMoveSerial;
			(string, byte, int)[] array2 = rooms.Keys.Where<(string, byte, int)>(((string Run, byte Party, int Dungeon) k) => k.Run == id && k.Party == party).ToArray();
			foreach ((string, byte, int) key in array2)
			{
				rooms.Remove(key);
			}
			rooms[(id, party, (int)profile.Id)] = battle;
			Cn115QuestAdventure.BindRaid(battle, target, placement);
			if (wire.HasValue)
			{
				((long, ushort, ushort), byte[]) valueOrDefault = wire.GetValueOrDefault();
				battleRequests.Add(valueOrDefault.Item1, (valueOrDefault.Item2, battle));
				await TrySend(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct);
			}
			await Publish(OwnedNabelRun(c, id), ct);
			foreach (RaidBattle.Participant p in battle.Members)
			{
				try
				{
					switch (entry)
					{
					case NabelEntry.Requested:
						await adventure.EnterLegacyRaidAsync(p, ct);
						break;
					case NabelEntry.Pushed:
						await adventure.EnterInaeRaidAsync(p, preserve: false, ct);
						break;
					default:
						await adventure.EnterRaidAsync(p, ct);
						break;
					}
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "NABEL", "Committed room retained: " + ex.Message, p.Connection.ConnectionId);
				}
			}
		}
	}

	private async Task LoadNabel(GameConnectionState c, ModernRaidRun run, CancellationToken ct)
	{
		QuestAdventureState state = c.QuestAdventure;
		RaidBattle battle = state.Raid;
		RaidBattle.Participant participant = battle.Members.SingleOrDefault((RaidBattle.Participant m) => m.Connection == c && m.State == state);
		if (participant == null)
		{
			return;
		}
		await adventure.LoadRaidAsync(participant, ct);
		await NotifyPotionsAsync(c, ct);
		foreach (RaidBattle.Participant item in battle.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && (object)p.State.Life != null))
		{
			DungeonCharacterLife life = item.State.Life;
			await TrySend(c, 0, 32, CharacterLifeCn115.State(checked((ushort)item.Character), !life.Dead, life.X, life.Y), ct);
		}
		if (delivery.TryGetValue((run.Id.ToString("N"), c.ConnectionId), out Delivery value))
		{
			value.Nabel = null;
		}
		await Publish(run, ct);
	}

	private async Task MoveNabel(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, int x, int y, byte[] placement, bool nativeAuto, CancellationToken ct, bool scripted = false)
	{
		QuestAdventureState questAdventure = c.QuestAdventure;
		RaidBattle battle = questAdventure.Raid;
		if (nativeAuto || OwnedParty(raid, run, c.Session.SelectedCharacterId.Value).Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != battle || !m.Connection.QuestAdventure.Loaded))
		{
			return;
		}
		int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
		if (num < 0 || num == questAdventure.Room)
		{
			return;
		}
		QuestAdventureRoom currentRoom = questAdventure.CurrentRoom;
		if (!scripted)
		{
			int num2 = x - currentRoom.Map.Prefix[0];
			int num3 = y - currentRoom.Map.Prefix[1];
			(int, int) tuple;
			switch (num2)
			{
			case -1:
				if (num3 != 0)
				{
					goto default;
				}
				tuple = (4, 1);
				break;
			case 1:
				if (num3 != 0)
				{
					goto default;
				}
				tuple = (1, 4);
				break;
			case 0:
				if (num3 != -1)
				{
					if (num3 != 1)
					{
						goto default;
					}
					tuple = (8, 2);
					break;
				}
				tuple = (2, 8);
				break;
			default:
				tuple = (0, 0);
				break;
			}
			(int, int) tuple2 = tuple;
			int item = tuple2.Item1;
			int item2 = tuple2.Item2;
			bool num4 = item != 0 && (currentRoom.Doors & item) != 0 && (battle.Profile.Rooms[num].Doors & item2) != 0;
			bool flag = currentRoom.WarpTargets.Any(delegate(int[] w)
			{
				if (w != null && w.Length == 2)
				{
					int num5 = w[0];
					int num6 = w[1];
					if (num5 == x)
					{
						return num6 == y;
					}
				}
				return false;
			});
			if (!num4 && !flag)
			{
				return;
			}
		}
		int? location = run.NabelLocationAt(checked((int)battle.Profile.Id), x, y);
		if (location.HasValue && run.NabelParty(battle.Leader)?.NabelBattle == null)
		{
			string text = $"nabel-room:{process}:{c.ConnectionId}:{questAdventure.RoomGeneration}:{num}";
			if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, battle.Leader), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!next.PlaceNabelParty(battle.Leader, location.Value, Clock.GetUtcNow()))
				{
					throw new InvalidDataException($"Artificial God location {location} is locked");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		await adventure.MoveRaidAsync(battle, num, placement, ct);
		await Publish(OwnedNabelRun(c, battle.RunId), ct);
	}

	private async Task NabelMonsterDied(GameConnectionState c, ModernRaidRun run, ushort actor, CancellationToken ct)
	{
		QuestAdventureState state = c.QuestAdventure;
		RaidBattle battle = state.Raid;
		byte[] array = state.CurrentRoom.Map.Records.SingleOrDefault((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor);
		if (array == null || !state.Loaded)
		{
			return;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(8));
		ModernRaidRun.PartyState partyState = run.NabelParty(c.Session.SelectedCharacterId.Value);
		string id = partyState?.NabelBattle;
		if (id != null)
		{
			PvfNabelCatalog.ObjectDefinition objectDefinition = run.NabelDefinition(id);
			if ((object)objectDefinition != null && run.RuntimePhase.NabelObjects.TryGetValue(id, out ModernRaidPhase.NabelObject value) && objectDefinition.MonsterFor(value.Level) == num)
			{
				string text = $"nabel-kill:{id}:{value.Generation}";
				SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
				if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
				{
					if (!next.KillNabelObject(owner.Character, id, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Artificial God object " + id + " is not held by this party");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return;
				}
				log.Write(ProtocolLogLevel.Info, "NABEL", $"Object {id} level{value.Level} killed by party {partyState.Party}", c.ConnectionId);
			}
		}
		bool first = state.Dead.Add(actor);
		foreach (RaidBattle.Participant p in battle.Members.Where((RaidBattle.Participant participant) => participant.State.Room == state.Room && participant.State.Layer == state.Layer && participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && (first || participant.Connection == c)))
		{
			try
			{
				await adventure.LegionDeathAsync(p.Connection, actor, ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "NABEL", "Committed death retained: " + ex.Message, p.Connection.ConnectionId);
			}
		}
		ModernRaidRun current = runs.Find(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, Clock.GetUtcNow());
		if (current != null)
		{
			await ReconcileNabelRooms(current, ct);
			await RetryRooms(ct);
			await Publish(current, ct);
		}
	}

	private async Task ReportNabelDamage(GameConnectionState c, ModernRaidRun run, RaidObjectDamageCn115.Damage report, CancellationToken ct)
	{
		ModernRaidRun.PartyState partyState = run.NabelParty(c.Session.SelectedCharacterId.Value);
		string id = partyState?.NabelBattle;
		if (id != null && PvfNabelCatalog.TypeOf(id) == report.Object)
		{
			long total = Math.Max(0L, -report.Total);
			(Guid, string, byte) key = (run.Id, id, partyState.Party);
			if (!nabelDamageLog.TryGetValue(key, out var value) || total / 1000 != value / 1000)
			{
				nabelDamageLog[key] = total;
				log.Write(ProtocolLogLevel.Info, "NABEL", $"C2305 {id} level{report.Level} monster{report.Monster} reported{report.Total} tail{report.NativeTail}", c.ConnectionId);
			}
			string text = $"nabel-damage:{id}:{partyState.Party}:{total}";
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			if ((object)runs.Execute(owner, run.Id.ToString("N"), text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				next.ReportNabelDamage(owner.Character, id, total, Clock.GetUtcNow());
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null)
			{
				await Publish(OwnedNabelRun(c, run.Id.ToString("N")), ct);
			}
		}
	}

	private async Task RetreatNabel(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, bool exit, CancellationToken ct)
	{
		RaidBattle battle = c.QuestAdventure.Raid;
		if (OwnedParty(raid, run, c.Session.SelectedCharacterId.Value).Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != battle) || !c.QuestTownId.HasValue)
		{
			return;
		}
		string text = $"nabel-retreat:{battle.Members[0].State.RunId}:{process}:{++tick}";
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
		{
			if (!next.ReturnNabelParty(battle.Leader, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Artificial God retreat changed");
			}
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		foreach (RaidBattle.Participant member in battle.Members)
		{
			roomReturns[(battle.RunId, member.Character)] = member;
			if (exit && member.Connection == c)
			{
				roomReturnExits.Add((battle.RunId, member.Character));
			}
			else
			{
				roomReturnAcknowledgements.Add((battle.RunId, member.Character));
			}
		}
		(string, byte, int)[] array = rooms.Keys.Where<(string, byte, int)>(((string Run, byte Party, int Dungeon) k) => k.Run == battle.RunId && k.Party == battle.Party).ToArray();
		foreach ((string, byte, int) key in array)
		{
			rooms.Remove(key);
		}
		await RetryRooms(ct);
		await Publish(OwnedNabelRun(c, battle.RunId), ct);
	}

	private async Task ReconcileNabelRooms(ModernRaidRun run, CancellationToken ct)
	{
		if (adventure == null || nabelScene == null || !run.IsNabel)
		{
			return;
		}
		string id = run.Id.ToString("N");
		KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle>[] array = (from keyValuePair2 in rooms
			where keyValuePair2.Key.Run == id
			orderby keyValuePair2.Key.Party
			select keyValuePair2).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(string, byte, int), RaidBattle> keyValuePair = array[num];
			RaidBattle battle = keyValuePair.Value;
			RaidBattle.Participant[] array2 = battle.Members.Where((RaidBattle.Participant participant2) => !run.ActiveMembers.Any((ModernRaidRun.Member m) => m.Account == participant2.Account && m.Character == participant2.Character)).ToArray();
			foreach (RaidBattle.Participant participant in array2)
			{
				if (participant.Connection.QuestAdventure == participant.State)
				{
					roomReturns[(id, participant.Character)] = participant;
				}
				battle.Roster.Remove(participant);
			}
			ModernRaidRun.PartyState partyState = run.Parties.SingleOrDefault((ModernRaidRun.PartyState partyState2) => partyState2.Party == battle.Party);
			if (run.State != ModernRaidRun.RunState.Fighting || !(partyState?.Location).HasValue)
			{
				foreach (RaidBattle.Participant item in battle.Members.Where((RaidBattle.Participant participant2) => participant2.Connection.QuestAdventure == participant2.State))
				{
					roomReturns[(id, item.Character)] = item;
				}
				rooms.Remove(keyValuePair.Key);
			}
			else if (battle.Members.Count == 0)
			{
				rooms.Remove(keyValuePair.Key);
			}
			else
			{
				if (partyState.NabelMoveSerial <= battle.ReturnSerial)
				{
					continue;
				}
				PvfModernRaidCatalog.Location location = run.NabelLocation(partyState.Location.Value);
				if ((object)location == null)
				{
					continue;
				}
				int[] coordinates = location.Coordinates;
				if (coordinates == null || coordinates.Length != 2)
				{
					continue;
				}
				int x = coordinates[0];
				int y = coordinates[1];
				if (battle.Members.Any((RaidBattle.Participant participant2) => participant2.Connection.QuestAdventure != participant2.State || participant2.Connection.Disconnected.IsCancellationRequested || !run.Owns(participant2.Account, participant2.Character, participant2.Connection.ConnectionId)))
				{
					continue;
				}
				QuestAdventureProfile questAdventureProfile = nabelScene(location.DungeonIndex, run.NabelModeValue);
				int num3 = Array.FindIndex(questAdventureProfile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
				if (num3 < 0)
				{
					continue;
				}
				QuestAdventureRoom questAdventureRoom = questAdventureProfile.Rooms[num3];
				int[] bakalStartArea = questAdventureRoom.BakalStartArea;
				int[] array3 = ((bakalStartArea != null && bakalStartArea.Length == 4) ? bakalStartArea : new int[4]);
				Cn115RaidDirectory.Member[] members = (from participant2 in battle.Members
					orderby participant2.Seat
					select new Cn115RaidDirectory.Member(participant2.Account, participant2.Character, participant2.Seat, battle.Party, participant2.Connection)).ToArray();
				RaidBattle raidBattle = adventure.PrepareRaid(members, questAdventureProfile, id, battle.Party, checked((int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1));
				foreach (RaidBattle.Participant member in raidBattle.Members)
				{
					member.State.Life = member.Connection.QuestAdventure?.Life;
				}
				raidBattle.ReturnSerial = partyState.NabelMoveSerial;
				rooms.Remove(keyValuePair.Key);
				rooms[(id, battle.Party, location.DungeonIndex)] = raidBattle;
				Cn115QuestAdventure.BindRaid(raidBattle, num3, Placement(questAdventureRoom, array3[0], array3[1], array3[2], array3[3]));
				log.Write(ProtocolLogLevel.Info, "NABEL", $"Party {battle.Party} moved by the board to location {partyState.Location}");
				foreach (RaidBattle.Participant p in raidBattle.Members)
				{
					try
					{
						await adventure.EnterRaidAsync(p, ct);
					}
					catch (IOException ex)
					{
						log.Write(ProtocolLogLevel.Warn, "NABEL", "Committed relocation retained: " + ex.Message, p.Connection.ConnectionId);
					}
				}
			}
		}
		await PushNabelHomes(run, ct);
	}

	private async Task PushNabelHomes(ModernRaidRun run, CancellationToken ct)
	{
		if (run.State != ModernRaidRun.RunState.Fighting)
		{
			return;
		}
		DateTimeOffset? nabelStartedAt = run.NabelStartedAt;
		if (!nabelStartedAt.HasValue)
		{
			return;
		}
		DateTimeOffset valueOrDefault = nabelStartedAt.GetValueOrDefault();
		if (Clock.GetUtcNow() < valueOrDefault + NabelHomeGrace)
		{
			return;
		}
		ModernRaidRun.RecruitmentState recruitment = run.Recruitment;
		if ((object)recruitment == null)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot raid = raids.Find(recruitment.Key);
		if ((object)raid == null)
		{
			return;
		}
		string id = run.Id.ToString("N");
		ModernRaidRun.PartyState[] array = run.Parties.Where((ModernRaidRun.PartyState p) => !p.NabelEntered && !p.Location.HasValue).ToArray();
		foreach (ModernRaidRun.PartyState party in array)
		{
			if (rooms.Keys.Any<(string, byte, int)>(((string Run, byte Party, int Dungeon) k) => k.Run == id && k.Party == party.Party))
			{
				continue;
			}
			ModernRaidRun.Member leader = (from m in run.ActiveMembers
				where m.Party == party.Party
				orderby m.Seat
				select m).FirstOrDefault();
			Cn115RaidDirectory.Member member = (((object)leader == null) ? null : raid.Members.SingleOrDefault((Cn115RaidDirectory.Member m) => m.Account == leader.Account && m.Character == leader.Character));
			GameConnectionState c = member?.Connection;
			if (c == null || !Current(member) || !run.Owns(member.Account, member.Character, c.ConnectionId) || c.QuestAdventure != null)
			{
				continue;
			}
			(string id, byte Party) key = (id: id, Party: party.Party);
			try
			{
				Cn115RaidDirectory.Member[] group = OwnedParty(raid, run, member.Character);
				uint? questTownId = c.QuestTownId;
				if (!questTownId.HasValue)
				{
					continue;
				}
				uint town = questTownId.GetValueOrDefault();
				if (!group.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure != null || m.Connection.QuestTownId != town || m.Connection.QuestTownArea != c.QuestTownArea || m.Connection.PendingReturnTownCharacterId.HasValue))
				{
					bool flag = !nabelParties.Contains(key);
					if (flag)
					{
						flag = !(await SendNabelParty(raid, run, group, ct));
					}
					if (!flag)
					{
						log.Write(ProtocolLogLevel.Info, "NABEL", $"Server home entry for party {party.Party}: no C15/C16 within {NabelHomeGrace.TotalSeconds}s of the start", c.ConnectionId);
						await EnterNabelLocation(c, group, run, 90, null, NabelEntry.Pushed, null, ct);
						run = OwnedNabelRun(c, id);
					}
				}
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
			{
				if (nabelPushFailures.Add(key))
				{
					log.Write(ProtocolLogLevel.Warn, "NABEL", $"Server home entry for party {party.Party} retained: {ex.Message}", c.ConnectionId);
				}
			}
		}
	}

	private async Task<bool> SendNabelParty(Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, Cn115RaidDirectory.Member[] group, CancellationToken ct)
	{
		byte party = group[0].Party;
		PartyCn115.CreateRequest options = new PartyCn115.CreateRequest(0, 0, Encoding.ASCII.GetBytes($"Party : {party}"), checked((byte)catalog[run.RaidId].PartyMemberMax), uint.MaxValue, 5, 0, 0, 0, 0, new byte[8] { 7, 7, 7, 7, 7, 7, 7, 7 }, 0u, 0u, 0, 0, 0u);
		byte[] body = PartyCn115.EncodeRoster((ushort)raid.Key, raid.Server, raid.Channel, options, group.Select((Cn115RaidDirectory.Member m, int seat) => checked(new PartyCn115.Member((byte)seat, (ushort)m.Character, Convert.FromHexString(NabelPartyWire.MemberHex)))).ToArray(), 0, Convert.FromHexString(NabelPartyWire.InfoHex), Convert.FromHexString(NabelPartyWire.TailHex), default(ReadOnlySpan<byte>), 0, default(ReadOnlySpan<byte>));
		foreach (Cn115RaidDirectory.Member member in group)
		{
			if (!(await TrySend(member.Connection, 0, 9, body, ct)))
			{
				return false;
			}
		}
		nabelParties.Add((run.Id.ToString("N"), party));
		return true;
	}

	private async Task<bool> PublishNabel(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		ModernRaidPhase phase = run.RuntimePhase;
		NabelDelivery board = sent.Nabel ?? (sent.Nabel = new NabelDelivery());
		checked
		{
			NabelCn115.Location[] rows = (from l in run.Phase.Locations
				where ModernRaidPhase.IsNabelField(l.Index)
				orderby l.Index
				select new NabelCn115.Location((ushort)l.Index, phase.IsNabelLocked(l.Index))).ToArray();
			byte[] locations = NabelCn115.EncodeLocations(rows);
			if (!((ReadOnlySpan<byte>)board.Locations.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)locations))
			{
				if (!(await TrySend(c, 0, 2685, locations, ct)))
				{
					return false;
				}
				board.Locations = locations;
			}
			Dictionary<int, NabelCn115.ObjectState> rows2 = phase.NabelObjects.Values.ToDictionary((ModernRaidPhase.NabelObject o) => o.Type, (ModernRaidPhase.NabelObject o) => NabelRow(run, o));
			int[] array = board.Objects.Keys.Where((int t) => !rows2.ContainsKey(t)).ToArray();
			foreach (int num2 in array)
			{
				rows2[num2] = new NabelCn115.ObjectState(num2, new long[10], -1, 0, Battle: false, 0);
			}
			NabelCn115.ObjectState[] changed = (from r in rows2.Values
				where !board.Objects.TryGetValue(r.Type, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)NabelCn115.EncodeObjects(new global::_003C_003Ez__ReadOnlySingleElementList<NabelCn115.ObjectState>(r)))
				orderby r.Type
				select r).ToArray();
			if (changed.Length != 0)
			{
				if (!(await TrySend(c, 0, 2686, NabelCn115.EncodeObjects(changed), ct)))
				{
					return false;
				}
				NabelCn115.ObjectState[] array2 = changed;
				foreach (NabelCn115.ObjectState objectState in array2)
				{
					board.Objects[objectState.Type] = NabelCn115.EncodeObjects(new global::_003C_003Ez__ReadOnlySingleElementList<NabelCn115.ObjectState>(objectState));
				}
			}
			byte[] buffs = NabelCn115.EncodeBuffs(PvfNabelCatalog.BuffOrder.Select((string b) => (byte)phase.NabelBuffStock.GetValueOrDefault(b)).ToArray());
			if (!((ReadOnlySpan<byte>)board.Buffs.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)buffs))
			{
				if (!(await TrySend(c, 0, 2687, buffs, ct)))
				{
					return false;
				}
				board.Buffs = buffs;
			}
			byte[] parties = NabelCn115.EncodeParties((from p in run.Parties.Where(delegate(ModernRaidRun.PartyState p)
				{
					byte party = p.Party;
					return party >= 1 && party <= 3;
				})
				select new NabelCn115.Party(p.Party, p.CoinsUsed, new long[6])).ToArray());
			if (!((ReadOnlySpan<byte>)board.Parties.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)parties))
			{
				if (!(await TrySend(c, 0, 2688, parties, ct)))
				{
					return false;
				}
				board.Parties = parties;
			}
			return true;
		}
	}

	private static NabelCn115.ObjectState NabelRow(ModernRaidRun run, ModernRaidPhase.NabelObject o)
	{
		long[] array = new long[10]
		{
			run.NabelDefinition(o.Id)?.StaticHp ?? 0,
			0L,
			0L,
			0L,
			0L,
			0L,
			0L,
			0L,
			0L,
			0L
		};
		for (int i = 0; i < 4; i++)
		{
			array[2 + i] = o.Damage[i];
		}
		int num;
		if (o.Placed && !o.Dead)
		{
			int? location = o.Location;
			if (location.HasValue)
			{
				int valueOrDefault = location.GetValueOrDefault();
				num = checked((ushort)valueOrDefault);
				goto IL_006d;
			}
		}
		num = 0;
		goto IL_006d;
		IL_006d:
		ushort location2 = (ushort)num;
		return new NabelCn115.ObjectState(o.Type, array, checked((sbyte)Math.Clamp(o.HpLock, -1, 127)), location2, o.Battle, o.Level);
	}

	public async Task<bool> HandleNabelPartyAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		if ((object)snapshot != null)
		{
			RaidCommandCn115.CreateRequest options = snapshot.Options;
			if ((object)options != null && options.Raid == 12)
			{
				string id = snapshot.RunId;
				if (id != null)
				{
					byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length > 13)
					{
						try
						{
							ModernRaidRun run = OwnedNabelRun(c, id);
							if (run.Difficulty != "single")
							{
								return false;
							}
							PartyCn115.CreateRequest options2 = PartyCn115.ParseCreate(Cn115PacketCipher.Transform(cn115KeyMaterial, 12, frame.Span.Slice(13), encrypt: false));
							long actor = c.Session.SelectedCharacterId.Value;
							bool flag = run.Leader != actor || run.Members.Count != 1 || c.QuestAdventure != null;
							if (!flag)
							{
								ModernRaidRun.RunState state = run.State;
								bool flag2 = (uint)state <= 2u;
								flag = !flag2;
							}
							if (flag)
							{
								throw new InvalidDataException("Single raid party no longer owns its town member");
							}
							byte[] body = PartyCn115.EncodeRoster((ushort)snapshot.Key, snapshot.Server, snapshot.Channel, options2, new global::_003C_003Ez__ReadOnlySingleElementList<PartyCn115.Member>(new PartyCn115.Member(0, checked((ushort)actor), Convert.FromHexString(NabelPartyWire.MemberHex))), 0, Convert.FromHexString(NabelPartyWire.InfoHex), Convert.FromHexString(NabelPartyWire.TailHex), default(ReadOnlySpan<byte>), 0, default(ReadOnlySpan<byte>));
							if (await TrySend(c, 0, 9, body, ct))
							{
								nabelParties.Add((id, run.NabelParty(actor)?.Party ?? 1));
								await TrySend(c, 1, 12, new byte[1] { 1 }, ct);
							}
						}
						catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
						{
							log.Write(ProtocolLogLevel.Warn, "NABEL", "C12 rejected: " + ex.Message, c.ConnectionId);
							await TrySend(c, 1, 12, LegionCommandCn115.Failure(NabelPartyWire.FailureCode), ct);
						}
						return true;
					}
				}
			}
		}
		return false;
	}

	public async Task<bool> HandleNabelLeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		long valueOrDefault;
		long valueOrDefault2;
		byte[] cn115KeyMaterial;
		(long, ushort) key;
		bool flag;
		(byte[] Body, uint Raid) receipt;
		Cn115RaidDirectory.Snapshot snapshot;
		if (accountId.HasValue)
		{
			valueOrDefault = accountId.GetValueOrDefault();
			accountId = c.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				valueOrDefault2 = accountId.GetValueOrDefault();
				cn115KeyMaterial = c.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length == 21)
				{
					key = (c.ConnectionId, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
					flag = nabelLeaves.TryGetValue(key, out receipt);
					snapshot = raids.Find(c);
					if (!flag)
					{
						if ((object)snapshot != null)
						{
							RaidCommandCn115.CreateRequest options = snapshot.Options;
							if ((object)options != null && options.Raid == 12 && snapshot.RunId != null)
							{
								goto IL_0114;
							}
						}
						return false;
					}
					goto IL_0114;
				}
			}
		}
		return false;
		IL_0114:
		try
		{
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 657, frame.Span.Slice(13), encrypt: false);
			if (RaidCommandCn115.ParseLeave(array) != valueOrDefault2 || c.QuestAdventure != null || c.PendingReturnTownCharacterId.HasValue || c.Disconnected.IsCancellationRequested)
			{
				return true;
			}
			if (flag)
			{
				if (!((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)receipt.Body))
				{
					throw new InvalidDataException("Single raid departure replay differs");
				}
				if ((object)snapshot != null && snapshot.Key != receipt.Raid)
				{
					return true;
				}
			}
			else
			{
				string runId = snapshot.RunId;
				ModernRaidRun modernRaidRun = OwnedNabelRun(c, runId);
				if (modernRaidRun.Difficulty != "single" || modernRaidRun.Members.Count != 1 || modernRaidRun.Leader != valueOrDefault2)
				{
					return true;
				}
				bool flag2;
				switch (modernRaidRun.State)
				{
				case ModernRaidRun.RunState.PhaseResult:
				case ModernRaidRun.RunState.Succeeded:
				case ModernRaidRun.RunState.Result:
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				if (flag2)
				{
					return true;
				}
				SpecialDungeonOwner actor = new SpecialDungeonOwner(valueOrDefault, valueOrDefault2);
				if ((object)runs.Execute(actor, runId, $"single-leave:{process}:{c.ConnectionId}:{key.Item2}", array, Clock.GetUtcNow(), delegate(ModernRaidRun next)
				{
					next.Fail();
					if (!next.CloseFailed())
					{
						throw new InvalidDataException("Single raid cannot abandon");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return true;
				}
				raids.ReleaseRun(runId);
				active.Remove(runId);
				receipt = (Body: array, Raid: snapshot.Key);
				nabelLeaves.Add(key, receipt);
			}
			if (!(await TrySend(c, 0, 9, PartyCn115.EncodeDisband((ushort)receipt.Raid, c.Cn115ServerNo, c.Cn115ChannelNo), ct)))
			{
				return true;
			}
			if (await TrySend(c, 0, 578, RaidCommandCn115.Remove(receipt.Raid), ct))
			{
				await TrySend(c, 1, 657, RaidCommandCn115.LeaveResponse(0), ct);
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "NABEL", "C657 rejected: " + ex.Message, c.ConnectionId);
		}
		return true;
	}

	public void AttachRewards(PvfRaidRewardsCatalog rewardCatalog, SqliteInventoryStore storage, Cn115ContentRewards rewards)
	{
		Awards = new Cn115RaidAwards(rewardCatalog, runs, storage, rewards)
		{
			ConfigurationDungeon = (ModernRaidRun run) => checked((uint)((run.RaidId == 8) ? catalog[8].BakalEncounters.Palace.FinaleDungeon : rewardCatalog.Definitions[run.RaidId].RepresentativeDungeon)),
			PassActivities = () => PassActivities
		};
	}

	public async Task HandleMovieAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Legacy?.Owns(c) ?? false)
		{
			await Legacy.HandleMovieAsync(c, frame, ct);
			return;
		}
		if (raids.Find(c)?.Options.Raid == 11)
		{
			await HandleMistMovie(c, frame, ct);
			return;
		}
		byte[] cn115KeyMaterial = default(byte[]);
		int num;
		if (frame.Length == 21)
		{
			cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (c.QuestAdventure == null || raids.Find(c)?.Options.Raid == 13))
			{
				num = (c.Disconnected.IsCancellationRequested ? 1 : 0);
				goto IL_0246;
			}
		}
		num = 1;
		goto IL_0246;
		IL_02a6:
		string id = default(string);
		bool flag;
		if (flag || !delivery.TryGetValue((id, c.ConnectionId), out Delivery sent) || sent.Result.Length == 0 || sent.Cards || sent.FailureWaiting)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot snapshot = default(Cn115RaidDirectory.Snapshot);
		try
		{
			ModernRaidRun run = ((snapshot.Options.Raid == 12) ? OwnedNabelRun(c, id) : OwnedRun(c, id));
			if (!run.IsFinalResult)
			{
				return;
			}
			if (RaidResultCn115.ParseMovie(Cn115PacketCipher.Transform(cn115KeyMaterial, 651, frame.Span.Slice(13), encrypt: false)) == 0)
			{
				flag = !sent.MovieSkip;
				if (flag)
				{
					flag = await TrySend(c, 0, 586, Array.Empty<byte>(), ct);
				}
				if (flag)
				{
					sent.MovieSkip = true;
				}
				return;
			}
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			if ((object)runs.Execute(owner, id, $"movie-finished:{owner.Character}", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!next.FinishMovie(owner.Character))
				{
					throw new InvalidDataException("Unowned raid movie callback");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null)
			{
				if (run.IsInae)
				{
					await ReconcileInaeRooms(OwnedRun(c, id), ct);
				}
				await PublishResult(run.IsNabel ? OwnedNabelRun(c, id) : OwnedRun(c, id), ct);
			}
			return;
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "C651 rejected: " + ex.Message, c.ConnectionId);
			return;
		}
		IL_0246:
		flag = (byte)num != 0;
		bool flag2;
		if (!flag)
		{
			snapshot = raids.Find(c);
			if ((object)snapshot != null)
			{
				id = snapshot.RunId;
				if (id != null)
				{
					RaidCommandCn115.CreateRequest options = snapshot.Options;
					if ((object)options != null)
					{
						byte raid = options.Raid;
						if (raid == 8 || (uint)(raid - 12) <= 1u)
						{
							flag2 = true;
							goto IL_029f;
						}
					}
				}
			}
			flag2 = false;
			goto IL_029f;
		}
		goto IL_02a6;
		IL_029f:
		flag = !flag2;
		goto IL_02a6;
	}

	private async Task PublishResult(ModernRaidRun run, CancellationToken ct)
	{
        if(run.IsJudgment && run.State is ModernRaidRun.RunState.Succeeded or ModernRaidRun.RunState.Result)
        {
            await PublishJudgmentResult(run,ct);
            return;
        }
		if (run.RaidId == 11)
		{
			await PublishMistResult(run, ct);
			return;
		}
		bool flag = run.RaidId != 8 && !run.IsNabel && !run.IsInae;
		if (!flag)
		{
			ModernRaidRun.RunState state = run.State;
			bool flag2 = ((state == ModernRaidRun.RunState.PhaseResult || (uint)(state - 5) <= 2u) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return;
		}
		await RetryRooms(ct);
		Cn115RaidDirectory.Snapshot raid = raids.SynchronizeRun(run);
		string id = run.Id.ToString("N");
		if (run.State == ModernRaidRun.RunState.Succeeded && Awards != null && (run.RaidId == 8 || run.IsInae || (run.IsNabel && run.Difficulty == "single")))
		{
			ModernRaidRun.Member member = run.Members.First();
			SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
			try
			{
				if (Awards.Complete(actor, id, Clock.GetUtcNow(), Random.Shared))
				{
					run = runs.Find(actor, id, Clock.GetUtcNow());
				}
			}
			catch (Cn115RaidAwards.InaeSettlementPendingException ex) when (run.IsInae && run.RaidId == 13)
			{
				// Retain this run without interrupting other raid publications or end-of-batch retries.
				try
				{
					log.Write(ProtocolLogLevel.Warn, "RAID", $"Run {id} retained for pending Inae settlement: {ex.Message}");
				}
				catch (Exception logError) when (logError is IOException or UnauthorizedAccessException)
				{
					// A broken diagnostic sink must not reopen the batch failure; the run remains retryable.
				}
				return;
			}
		}
		run = AdvanceAuction(run);
		ModernRaidRun.Checkpoint checkpoint = run.Capture();
		sbyte phase;
		byte[] report;
		byte[] state2;
		checked
		{
			uint elapsed = (uint)Math.Clamp((run.RuntimePhase.Now - (checkpoint.PhaseStartedAt ?? run.RuntimePhase.Now)).TotalSeconds, 0.0, 4294967295.0);
			phase = (sbyte)run.PhaseIndex;
			report = projection.Result(run.State != ModernRaidRun.RunState.Failed, phase, elapsed, run.IsInae);
			state2 = RaidCommandCn115.EncodeState(3, phase);
		}
		foreach (Cn115RaidDirectory.Member member2 in raid.Members.Where(Current))
		{
			GameConnectionState c = member2.Connection;
			QuestAdventureState questAdventure = c.QuestAdventure;
			if ((questAdventure != null && (!run.IsInae || questAdventure.Raid?.RunId != id)) || roomReturns.ContainsKey((id, member2.Character)) || !run.Owns(member2.Account, member2.Character, c.ConnectionId))
			{
				continue;
			}
			(string, long) key = (id, c.ConnectionId);
			if (!delivery.TryGetValue(key, out Delivery sent))
			{
				Dictionary<(string, long), Delivery> dictionary = delivery;
				Delivery value;
				sent = (value = new Delivery());
				dictionary.Add(key, value);
			}
			if (!(await sent.MapOrders.Publish(run.RaidId, run.MapOrders, (byte[] body2) => TrySend(c, 0, 1778, body2, ct))))
			{
				continue;
			}
			byte[] roster = RaidRosterCn115.EncodeFull(projection.Record(raid, (byte)3, phase));
			if (!((ReadOnlySpan<byte>)sent.Roster.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)roster))
			{
				if (!(await TrySend(c, 0, 578, roster, ct)))
				{
					continue;
				}
				sent.Roster = roster;
			}
			if (run.MovieFinished.Contains(member2.Character))
			{
				if (run.State == ModernRaidRun.RunState.Failed || (run.IsNabel && run.Difficulty != "single"))
				{
					flag = !sent.FailureWaiting;
					if (flag)
					{
						flag = await TrySend(c, 0, 574, RaidCommandCn115.EncodeState(0, -1), ct);
					}
					if (flag)
					{
						sent.FailureWaiting = true;
					}
				}
				else
				{
					if (run.State != ModernRaidRun.RunState.Result || Awards == null || sent.Cards)
					{
						continue;
					}
					flag = Auction != null && run.HasAuction;
					if (flag)
					{
						flag = !(await PublishAuctionModel(run, c, sent, ct));
					}
					if (flag)
					{
						continue;
					}
					try
					{
						if (!sent.RewardInventory)
						{
							await projection.RewardInventory(c, ct);
							sent.RewardInventory = true;
						}
						if (sent.CardsTown)
						{
							goto IL_0a5e;
						}
						if (!(await TrySend(c, 0, 574, RaidCommandCn115.EncodeState((byte)(run.IsInae ? 4 : 6), phase), ct)))
						{
							continue;
						}
						sent.CardsTown = true;
						goto IL_0a5e;
						IL_0a5e:
						bool complete = true;
						Cn115RaidAwards.Draw draw = Awards.Read(run);
						byte[][] array = (run.IsInae ? projection.InaeCards(draw) : projection.Cards(draw));
						foreach (byte[] body in array)
						{
							if (!(await TrySend(c, 0, 587, body, ct)))
							{
								complete = false;
								break;
							}
						}
						flag = complete;
						if (flag)
						{
							flag = await TrySend(c, 0, 574, RaidCommandCn115.EncodeState((byte)(run.IsInae ? 6 : 4), phase), ct);
						}
						if (flag)
						{
							sent.Cards = true;
						}
					}
					catch (IOException ex)
					{
						log.Write(ProtocolLogLevel.Warn, "RAID", "Committed cards retained: " + ex.Message, c.ConnectionId);
					}
				}
				continue;
			}
			if (!((ReadOnlySpan<byte>)sent.Result.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)report))
			{
				if (!(await TrySend(c, 0, 588, report, ct)))
				{
					continue;
				}
				sent.Result = report;
			}
			flag = !((ReadOnlySpan<byte>)sent.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)state2);
			if (flag)
			{
				flag = await TrySend(c, 0, 574, state2, ct);
			}
			if (flag)
			{
				sent.State = state2;
			}
			sent = null;
		}
		await PublishAuction(run, ct);
		if (run.IsInae && run.State == ModernRaidRun.RunState.Result && (object)catalog[run.RaidId].AuctionTiming == null && run.Members.All((ModernRaidRun.Member m) => m.Expired || (m.Connection > 0 && delivery.TryGetValue((id, m.Connection), out Delivery value2) && value2.Cards)))
		{
			ModernRaidRun.Member member3 = run.Members.First();
			SpecialDungeonOwner actor2 = new SpecialDungeonOwner(member3.Account, member3.Character);
			if ((object)runs.Execute(actor2, id, "inae-cards-delivered", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				foreach (long participant in next.Participants)
				{
					next.Acknowledge(participant);
				}
				next.FinishResultDelivery();
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			ModernRaidRun modernRaidRun = runs.Find(actor2, id, Clock.GetUtcNow());
			if (!modernRaidRun.Closed)
			{
				return;
			}
			Cn115RaidDirectory.Snapshot recruitment = raids.ReturnToRecruitment(modernRaidRun);
			active.Remove(id);
			if ((object)recruitment != null)
			{
				foreach (Cn115RaidDirectory.Member item in recruitment.Members.Where(Current))
				{
					await TrySend(item.Connection, 0, 578, RaidRosterCn115.EncodeFull(projection.Record(recruitment)), ct);
				}
			}
		}
		if (run.IsNabel && run.Difficulty == "single" && run.State == ModernRaidRun.RunState.Result && run.Members.All((ModernRaidRun.Member m) => m.Expired || (m.Connection > 0 && delivery.TryGetValue((id, m.Connection), out Delivery value2) && value2.Cards)))
		{
			SpecialDungeonOwner actor3 = new SpecialDungeonOwner(run.Members.First().Account, run.Members.First().Character);
			if ((object)runs.Execute(actor3, id, "single-cards-delivered", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				foreach (long participant2 in next.Participants)
				{
					next.Acknowledge(participant2);
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null)
			{
				ModernRaidRun modernRaidRun2 = runs.Find(actor3, id, Clock.GetUtcNow());
				if (modernRaidRun2.Closed)
				{
					raids.ReturnToRecruitment(modernRaidRun2);
					active.Remove(id);
				}
			}
			return;
		}
		flag = run.IsNabel;
		if (flag)
		{
			ModernRaidRun.RunState state = run.State;
			bool flag2 = ((state == ModernRaidRun.RunState.Succeeded || state == ModernRaidRun.RunState.Result) ? true : false);
			flag = flag2;
		}
		if (flag && run.Members.All((ModernRaidRun.Member m) => m.Expired || (m.Connection > 0 && delivery.TryGetValue((id, m.Connection), out Delivery value2) && value2.FailureWaiting)))
		{
			ModernRaidRun.Member member4 = run.Members.First();
			SpecialDungeonOwner actor4 = new SpecialDungeonOwner(member4.Account, member4.Character);
			if ((object)runs.Execute(actor4, id, "nabel-result-complete", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!next.CloseNabelWithoutCards())
				{
					throw new InvalidDataException("Artificial God result changed");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			Cn115RaidDirectory.Snapshot recruitment = raids.ReturnToRecruitment(runs.Find(actor4, id, Clock.GetUtcNow()));
			active.Remove(id);
			if ((object)recruitment == null)
			{
				return;
			}
			foreach (Cn115RaidDirectory.Member item2 in recruitment.Members.Where(Current))
			{
				await TrySend(item2.Connection, 0, 578, RaidRosterCn115.EncodeFull(projection.Record(recruitment)), ct);
			}
		}
		else
		{
			if (run.State != ModernRaidRun.RunState.Failed || !run.Members.All((ModernRaidRun.Member m) => m.Expired || (m.Connection > 0 && delivery.TryGetValue((id, m.Connection), out Delivery value2) && value2.FailureWaiting)))
			{
				return;
			}
			ModernRaidRun.Member member5 = run.Members.First();
			SpecialDungeonOwner actor5 = new SpecialDungeonOwner(member5.Account, member5.Character);
			if ((object)runs.Execute(actor5, id, "failure-movie-complete", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(ModernRaidRun next)
			{
				if (!next.CloseFailed())
				{
					throw new InvalidDataException("Raid failure changed");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			Cn115RaidDirectory.Snapshot recruitment = raids.ReturnToRecruitment(runs.Find(actor5, id, Clock.GetUtcNow()));
			active.Remove(id);
			if ((object)recruitment == null)
			{
				return;
			}
			foreach (Cn115RaidDirectory.Member item3 in recruitment.Members.Where(Current))
			{
				await TrySend(item3.Connection, 0, 578, RaidRosterCn115.EncodeFull(projection.Record(recruitment)), ct);
			}
		}
	}

	private async Task ReconcileWorldRooms(ModernRaidRun run, CancellationToken ct)
	{
		if (adventure == null)
		{
			return;
		}
		if (run.IsJudgment)
		{
			ReconcileJudgmentRooms(run);
			return;
		}
		if (run.RaidId == 11)
		{
			ReconcileMistRooms(run);
		}
		else
		{
			if (run.RaidId != 8)
			{
				return;
			}
			string id = run.Id.ToString("N");
			KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle>[] array = (from keyValuePair2 in rooms
				where keyValuePair2.Key.Run == id
				orderby keyValuePair2.Key.Party
				select keyValuePair2).ToArray();
			for (int num = 0; num < array.Length; num++)
			{
				KeyValuePair<(string, byte, int), RaidBattle> keyValuePair = array[num];
				RaidBattle battle = keyValuePair.Value;
				RaidBattle.Participant[] array2 = battle.Members.Where((RaidBattle.Participant participant2) => !run.ActiveMembers.Any((ModernRaidRun.Member m) => m.Account == participant2.Account && m.Character == participant2.Character)).ToArray();
				foreach (RaidBattle.Participant participant in array2)
				{
					if (participant.Connection.QuestAdventure == participant.State)
					{
						roomReturns[(id, participant.Character)] = participant;
					}
					battle.Roster.Remove(participant);
				}
				ModernRaidRun.RunState state = run.State;
				bool flag = ((state == ModernRaidRun.RunState.PhaseResult || (uint)(state - 5) <= 2u) ? true : false);
				if (flag || run.Parties.Single((ModernRaidRun.PartyState partyState) => partyState.Party == battle.Party).ReturnSerial > battle.ReturnSerial)
				{
					foreach (RaidBattle.Participant item in battle.Members.Where((RaidBattle.Participant participant2) => participant2.Connection.QuestAdventure == participant2.State))
					{
						roomReturns[(id, item.Character)] = item;
					}
					rooms.Remove(keyValuePair.Key);
				}
				else if (battle.Members.Count == 0)
				{
					rooms.Remove(keyValuePair.Key);
				}
				else
				{
					if (run.State != ModernRaidRun.RunState.Fighting || battle.Members.Any((RaidBattle.Participant participant2) => participant2.Connection.QuestAdventure != participant2.State || participant2.Connection.Disconnected.IsCancellationRequested || !participant2.State.Loaded || !run.Owns(participant2.Account, participant2.Character, participant2.Connection.ConnectionId)) || battle.Profile.Id == catalog[8].BakalEncounters.Palace.FinaleDungeon)
					{
						continue;
					}
					RaidBattle.Participant leader = battle.Members.Single((RaidBattle.Participant participant2) => participant2.Character == battle.Leader);
					int location = catalog[8].BakalNavigation.MapSlots[checked(((int)battle.Profile.Id, (int)leader.State.CurrentRoom.Map.MapId))];
					if (run.WorldBattles.Any((ModernRaidRun.WorldBattle b) => b.Location == location && b.Party != battle.Party))
					{
						continue;
					}
					RaidBattle.Actor actor = PrepareWorldActor(run, battle, leader.State.Room);
					if ((object)actor != null)
					{
						string text = $"arrive:{location}:{actor.Generation}:{battle.Party}";
						SpecialDungeonOwner actor2 = new SpecialDungeonOwner(leader.Account, leader.Character);
						if ((object)runs.Execute(actor2, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
						{
							if (!next.EnterWorldBattle(leader.Character, location, Clock.GetUtcNow()))
							{
								throw new InvalidDataException("Raid patrol is no longer available");
							}
							return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) == null)
						{
							continue;
						}
						battle.Actors.Add(actor);
						run = runs.Find(actor2, id, Clock.GetUtcNow());
					}
					foreach (RaidBattle.Participant p in battle.Members)
					{
						try
						{
							await adventure.SpawnRaidActorsAsync(p, ct);
						}
						catch (IOException ex)
						{
							log.Write(ProtocolLogLevel.Warn, "RAID", "Committed patrol retained: " + ex.Message, p.Connection.ConnectionId);
						}
					}
				}
			}
		}
	}

	private async Task RetreatRoom(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, CancellationToken ct, bool navigation = false)
	{
		RaidBattle battle = c.QuestAdventure?.Raid;
		if (battle == null || OwnedParty(raid, run, c.Session.SelectedCharacterId.Value).Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != battle))
		{
			return;
		}
		uint? questTownId = c.QuestTownId;
		if (!questTownId.HasValue)
		{
			return;
		}
		uint town = questTownId.GetValueOrDefault();
		string text = $"retreat:{battle.Members[0].State.RunId}:{process}:{++tick}";
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(ModernRaidRun next)
		{
			if (!checked(next.RetreatParty(battle.Leader, (int)town, (int)c.QuestTownArea, Clock.GetUtcNow())))
			{
				throw new InvalidDataException("Raid retreat changed");
			}
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		foreach (RaidBattle.Participant member in battle.Members)
		{
			roomReturns[(battle.RunId, member.Character)] = member;
			if (navigation)
			{
				roomReturnExits.Add((battle.RunId, member.Character));
			}
			else
			{
				roomReturnAcknowledgements.Add((battle.RunId, member.Character));
			}
		}
		(string, byte, int)[] array = rooms.Keys.Where<(string, byte, int)>(((string Run, byte Party, int Dungeon) k) => k.Run == battle.RunId && k.Party == battle.Party).ToArray();
		foreach ((string, byte, int) key in array)
		{
			rooms.Remove(key);
		}
		await RetryRooms(ct);
		await Publish(OwnedRun(c, battle.RunId), ct);
	}

	private async Task ReconcileRoom(GameConnectionState c, CancellationToken ct)
	{
		long account = default(long);
		long character = default(long);
		int num2;
		if (adventure != null && !c.Disconnected.IsCancellationRequested && c.QuestAdventure == null)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				account = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				int num;
				if (accountId.HasValue)
				{
					character = accountId.GetValueOrDefault();
					num = 1;
				}
				else
				{
					num = 0;
				}
				num2 = ((num == 0) ? 1 : 0);
				goto IL_00b7;
			}
		}
		num2 = 1;
		goto IL_00b7;
		IL_00b7:
		bool flag = (byte)num2 != 0;
		Cn115RaidDirectory.Snapshot snapshot = default(Cn115RaidDirectory.Snapshot);
		string id = default(string);
		bool flag2;
		if (!flag)
		{
			snapshot = raids.Find(c);
			if ((object)snapshot != null)
			{
				id = snapshot.RunId;
				if (id != null)
				{
					RaidCommandCn115.CreateRequest options = snapshot.Options;
					if ((object)options != null)
					{
						byte raid = options.Raid;
						if (raid == 8 || (uint)(raid - 11) <= 2u)
						{
							flag2 = true;
							goto IL_0110;
						}
					}
				}
			}
			flag2 = false;
			goto IL_0110;
		}
		goto IL_0117;
		IL_0117:
		if (flag)
		{
			return;
		}
		ModernRaidRun modernRaidRun = ((snapshot.Options.Raid == 11) ? OwnedMistRun(c, id) : ((snapshot.Options.Raid == 12) ? OwnedNabelRun(c, id) : OwnedRun(c, id)));
		if (roomReturns.TryGetValue((id, character), out RaidBattle.Participant value))
		{
			roomReturns[(id, character)] = Cn115QuestAdventure.RebindRaid(value.State.Raid, c);
			await RetryRooms(ct);
			return;
		}
		(RaidBattle, RaidBattle.Participant)[] array = (from p in rooms.Values.Where((RaidBattle b) => b.RunId == id).SelectMany((RaidBattle b) => from p in b.Members
				where p.Account == account && p.Character == character
				select (Battle: b, Old: p))
			where p.Old.Connection.QuestAdventure == p.Old.State
			select p).ToArray();
		if (array.Length == 0)
		{
			return;
		}
		if (array.Length != 1)
		{
			throw new InvalidDataException("Ambiguous raid room reconnect");
		}
		(RaidBattle Battle, RaidBattle.Participant Old) active = array[0];
		foreach (RaidBattle item in rooms.Values.Where((RaidBattle b) => b.RunId == id && b != active.Battle && b.Members.Any((RaidBattle.Participant p) => p.Character == character && p.Account == account)))
		{
			Cn115QuestAdventure.RebindRaid(item, c, bind: false);
		}
		RaidBattle.Participant next = Cn115QuestAdventure.RebindRaid(active.Battle, c);
		ModernRaidRun.RunState state = modernRaidRun.State;
		flag = ((state == ModernRaidRun.RunState.PhaseResult || (uint)(state - 5) <= 2u) ? true : false);
		if (flag || modernRaidRun.Parties.Single((ModernRaidRun.PartyState p) => p.Party == active.Battle.Party).ReturnSerial > active.Battle.ReturnSerial)
		{
			roomReturns[(id, character)] = next;
			await RetryRooms(ct);
		}
		else if (roomReturns.ContainsKey((id, character)))
		{
			roomReturns[(id, character)] = next;
		}
		else if (modernRaidRun.IsInae)
		{
			inaeTownEntries.Add((id, character));
			await RetryRooms(ct);
		}
		else if (modernRaidRun.RaidId == 11)
		{
			if (!(await DeliverMistCrossing(next, ct)))
			{
				await adventure.EnterMistRaidAsync(next, ct);
			}
		}
		else
		{
			await adventure.EnterRaidAsync(next, ct);
		}
		return;
		IL_0110:
		flag = !flag2;
		goto IL_0117;
	}

	private async Task RetryRooms(CancellationToken ct)
	{
		if (adventure == null)
		{
			return;
		}
		await RetryBakalCamps(ct);
		KeyValuePair<(string Run, long Character), RaidBattle.Participant>[] array = roomReturns.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<(string Run, long Character), RaidBattle.Participant> pair = array[i];
			RaidBattle.Participant p = pair.Value;
			if (p.Connection.Disconnected.IsCancellationRequested || p.Connection.Session.SelectedCharacterId != p.Character)
			{
				continue;
			}
			try
			{
				await AcknowledgeMistRetreat(p, ct);
				await adventure.NotifyRaidClearAsync(p, ct);
				bool exit = roomReturnExits.Contains(pair.Key);
				await adventure.ReturnRaidAsync(p, !exit && roomReturnAcknowledgements.Contains(pair.Key), ct);
				if (exit)
				{
					await adventure.AcknowledgeLegionResult(p.Connection, 1, 2, ct);
				}
				roomReturns.Remove(pair.Key);
				roomReturnAcknowledgements.Remove(pair.Key);
				roomReturnExits.Remove(pair.Key);
				mistRetreatAcknowledgements.Remove(pair.Key);
			}
			catch (Exception ex) when (ex is IOException || LostRaidTransport(ex,ct))
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Committed return retained: " + ex.Message, p.Connection.ConnectionId);
			}
		}
		foreach (RaidBattle.Participant p in from participant in rooms.Values.SelectMany((RaidBattle b) => b.Members)
			where participant.Connection.QuestAdventure == participant.State && !participant.Connection.Disconnected.IsCancellationRequested && !roomReturns.ContainsKey((participant.State.Raid.RunId, participant.Character))
			select participant)
		{
			try
			{
				if (await DeliverMistCrossing(p, ct))
				{
					continue;
				}
				if (!p.EntrySent && inaeTownEntries.Contains((p.State.Raid.RunId, p.Character)))
				{
					await adventure.EnterInaeRaidAsync(p, preserve: false, ct);
					inaeTownEntries.Remove((p.State.Raid.RunId, p.Character));
				}
				else if (!p.EntrySent)
				{
					if (raids.Find(p.Connection)?.Options.Raid != 11)
					{
						await adventure.EnterRaidAsync(p, ct);
					}
					else
					{
						await adventure.EnterMistRaidAsync(p, ct);
					}
				}
				else if (!p.RoomSent)
				{
					await adventure.SendRaidRoomAsync(p, retry: true, ct);
				}
			}
			catch (IOException ex2)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Raid room delivery retained: " + ex2.Message, p.Connection.ConnectionId);
			}
		}
	}
}
