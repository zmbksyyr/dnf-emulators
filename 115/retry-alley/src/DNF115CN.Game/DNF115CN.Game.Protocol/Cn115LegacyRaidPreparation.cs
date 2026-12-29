using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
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
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115LegacyRaidPreparation(Cn115RaidDirectory raids, IReadOnlyDictionary<int, PvfRaidCatalog> catalogs, LegacyRaidRunStore runs, Cn115LegacyRaidAdmission admission, Cn115RaidProjection projection, IProtocolLog log) : IAsyncDisposable
{
	private sealed class Room(RaidBattle battle, PvfLegacyRaidScene scene, int phase)
	{
		public RaidBattle Battle = battle;

		public PvfLegacyRaidScene Scene = scene;

		public int Phase = phase;

		public DateTimeOffset? ReturnAt;

		public bool AcknowledgeRetreat;

		public bool NavigationRetreat;

		public bool Direct;

		public GameConnectionState? CrossingAck;

		public DateTimeOffset? SirocoGroggyReady;

		public bool SirocoGroggyReported;

		public Room? OzmaReturnCandidate;

		public HashSet<(long Character, int Generation, long Connection)> OzmaDeaths = new HashSet<(long, int, long)>();

		public HashSet<(long Connection, int Room, int Layer, int Generation, ushort Actor)> OzmaBossDeaths = new HashSet<(long, int, int, int, ushort)>();

		public HashSet<(int Room, int Layer, int Generation, ushort Actor, long Groggy)> FiendDeaths = new HashSet<(int, int, int, ushort, long)>();
	}

	private sealed class Pending(Cn115RaidDirectory.Snapshot roster, RaidStartVote? vote, RaidRun candidate)
	{
		public Cn115RaidDirectory.Snapshot Roster = roster;

		public RaidStartVote? Vote = vote;

		public RaidRun Candidate = candidate;

		public bool Ready;

		public bool Cancelled;

		public bool Committed;

		public Dictionary<long, byte[]> Votes = new Dictionary<long, byte[]>();

		public HashSet<long> Opened = new HashSet<long>();

		public HashSet<long> Countdown = new HashSet<long>();

		public HashSet<long> PreparingState = new HashSet<long>();

		public Dictionary<long, long> ShipReady = new Dictionary<long, long>();
	}

	private sealed class Delivery
	{
		public Cn115RaidMapOrderDelivery MapOrders = new Cn115RaidMapOrderDelivery();

		public FiendBoardDelivery? FiendBoard;

		public byte[] Roster = Array.Empty<byte>();

		public byte[] State = Array.Empty<byte>();

		public byte[] Board = Array.Empty<byte>();

		public byte[] Sanity = Array.Empty<byte>();

		public Dictionary<byte, DateTimeOffset?> Clocks = new Dictionary<byte, DateTimeOffset?>();

		public Dictionary<(int Phase, int Dungeon), byte> Dungeons = new Dictionary<(int, int), byte>();

		public LegacyRaidWorldCn115.Party[] Participants = Array.Empty<LegacyRaidWorldCn115.Party>();

		public bool Inventory;

		public byte[][]? Symbols;

		public Dictionary<(int Kind, int Key), int> Timers = new Dictionary<(int, int), int>();

		public Dictionary<int, int> PreyOrders = new Dictionary<int, int>();

		public Dictionary<int, int> PreySymbols = new Dictionary<int, int>();

		public bool PreySymbolsInitialized;

		public int SirocoSymbolPhase = -1;

		public int OzmaBoardPhase = -1;

		public int OzmaSymbolPhase = -1;

		public Dictionary<int, int> OzmaSymbols = new Dictionary<int, int>();

		public Dictionary<string, long> OzmaSets = new Dictionary<string, long>();

		public long OzmaBoardRevision;

		public Dictionary<int, int> SirocoSymbols = new Dictionary<int, int>();

		public Dictionary<string, long> SirocoSets = new Dictionary<string, long>();

		public Queue<byte[]> PreyNotices = new Queue<byte[]>();
	}

	private sealed record Receipt(uint Raid, byte[] Body);

	private sealed record LeaveDelivery(GameConnectionState Connection, SpecialDungeonOwner Owner, string Run, uint Key, byte[] Identity, RaidTownPosition Position)
	{
		public bool Delivered;

		public ushort Opcode = 657;

		public byte Direction;
	}

	private sealed class FiendBoardDelivery
	{
		public FiendWarCn115.User[] Users = Array.Empty<FiendWarCn115.User>();

		public FiendWarCn115.Monster[] Monsters = Array.Empty<FiendWarCn115.Monster>();

		public FiendWarCn115.Enemy[] Enemies = Array.Empty<FiendWarCn115.Enemy>();

		public FiendWarCn115.Timer[] Timers = Array.Empty<FiendWarCn115.Timer>();

		public (int Id, int Value)[] Symbols = Array.Empty<(int, int)>();

		public RaidPhase.Effect[] Warnings = Array.Empty<RaidPhase.Effect>();

		public RaidPhase.MerchantVisit? Merchant;

		public bool Initialized;
	}

	private sealed class Latency(IProtocolLog log, string operation, long? connection = null) : IDisposable
	{
		private readonly long started = Stopwatch.GetTimestamp();

		private readonly List<(string Name, long Milliseconds)> checkpoints = new List<(string, long)>();

		public void Mark(string name)
		{
			checkpoints.Add((name, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds));
		}

		public void Dispose()
		{
			long num = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
			if (num >= 250)
			{
				log.Write(ProtocolLogLevel.Info, "DEATH-LATENCY", $"{operation} checkpoints(ms) {string.Join(' ', checkpoints.Select<(string, long), string>(((string Name, long Milliseconds) p) => $"{p.Name}={p.Milliseconds}"))} total={num}", connection);
			}
		}
	}

	private sealed class ResultDelivery
	{
		public bool Report;

		public bool Movie;

		public bool Skip;

		public bool Inventory;

		public bool Cards;

		public bool Waiting;

		public byte[] FiendState = Array.Empty<byte>();

		public int NextCard;

		public DateTimeOffset? CardOpenedAt;

		public bool AuctionPreview;

		public bool AuctionMembers;

		public bool AuctionComplete;

		public int AuctionBase;

		public int AuctionStarted = -1;

		public long AuctionRevision = -1L;

		public long AuctionWalletRevision = -1L;

		public RaidAuction.Stage? AuctionState;
	}

	private sealed record RosterMemberVersion(long Character, long Connection, uint? Town, uint Area, long Projection);

	private sealed record RosterProjection(long Revision, RosterMemberVersion[] Members, byte[] Body, DateTimeOffset Expires);

	private sealed record TownDelivery(GameConnectionState Connection, long Account, long Character, Cn115TownAreaRequest Request, string? PreyRun = null, bool Initialize = false);

	private Cn115QuestAdventure? adventure;

	private Func<PvfRaidCatalog, int, int, int, PvfLegacyRaidScene>? scene;

	private Func<int, int>? mazeCount;

	private Func<int, int, int>? choices;

	private PvfPreyTravel? preyTravel;

	private Func<PvfRaidCatalog, RaidTownPosition>? exitPosition;

	private readonly Dictionary<(string Run, byte Party), Room> rooms = new Dictionary<(string, byte), Room>();

	private readonly Dictionary<(long Connection, ushort Opcode, ushort Sequence), (byte[] Body, RaidBattle Battle)> entries = new Dictionary<(long, ushort, ushort), (byte[], RaidBattle)>();

	private readonly Dictionary<uint, Pending> pending = new Dictionary<uint, Pending>();

	private readonly Dictionary<string, SpecialDungeonOwner> active = new Dictionary<string, SpecialDungeonOwner>();

	private readonly Dictionary<(string Run, long Connection), Delivery> deliveries = new Dictionary<(string, long), Delivery>();

	private readonly Dictionary<(long Connection, long Character, ushort Opcode, ushort Sequence), Receipt> receipts = new Dictionary<(long, long, ushort, ushort), Receipt>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private readonly string process = Guid.NewGuid().ToString("N");

	private long tick;

	private Task? loop;

	private readonly Dictionary<(long Connection, long Character, ushort Opcode, ushort Sequence), LeaveDelivery> departures = new Dictionary<(long, long, ushort, ushort), LeaveDelivery>();

	private readonly Dictionary<uint, DateTimeOffset> fiendSignalTimes = new Dictionary<uint, DateTimeOffset>();

	private readonly HashSet<(string Encounter, long Character, long Connection)> potionViews = new HashSet<(string, long, long)>();

	private ICharacterStore? groundCharacters;

	private Cn115Inventory? groundInventory;

	private Func<uint, Cn115SpecialGroundRewards?>? specialGround;

	private readonly Dictionary<string, RaidRun.GroundDrop[]> pendingGround = new Dictionary<string, RaidRun.GroundDrop[]>();

	private readonly Dictionary<(string Run, long Connection, int Phase, DateTimeOffset? Started), ResultDelivery> results = new Dictionary<(string, long, int, DateTimeOffset?), ResultDelivery>();

	private readonly Dictionary<string, RosterProjection> fiendRosters = new Dictionary<string, RosterProjection>();

	private readonly Dictionary<long, TownDelivery> townDeliveries = new Dictionary<long, TownDelivery>();

	public Cn115LegacyRaidAuction? Auction { get; private set; }

	public Func<int, int> Random { get; init; } = System.Random.Shared.Next;

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; init; }

	public TimeSpan VoteLifetime { get; init; } = TimeSpan.FromSeconds(21L);

	public PvfDungeonPotionCatalog? PotionRules { get; init; }

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; init; }

	public TimeSpan PreyCardPresentation { get; init; } = TimeSpan.FromSeconds(4L);

	public Cn115LegacyRaidAwards? Awards { get; private set; }

	public async Task<bool> GmMoveRoomAsync(GameConnectionState c, GmRoomTarget target, CancellationToken ct)
	{
		if (adventure != null)
		{
			QuestAdventureState state = c.QuestAdventure;
			if (state != null)
			{
				RaidBattle raid = state.Raid;
				if (raid != null && rooms.TryGetValue((raid.RunId, raid.Party), out Room value) && value.Battle == raid)
				{
					IEnumerable<RaidBattle.Participant> enumerable;
					if (!value.Scene.IndividualMovement)
					{
						IEnumerable<RaidBattle.Participant> members = raid.Members;
						enumerable = members;
					}
					else
					{
						enumerable = raid.Members.Where((RaidBattle.Participant p) => p.Connection == c);
					}
					IEnumerable<RaidBattle.Participant> source = enumerable;
					if (!GmRoomTarget.PartyReady(c, source.Select((RaidBattle.Participant p) => (Connection: p.Connection, State: p.State, Account: p.Account, Character: p.Character))))
					{
						return false;
					}
					RaidRun run = OwnedRun(c, raid.RunId);
					int generation = state.RoomGeneration;
					await Move(c, run, value, state, null, ct, target);
					return state.Room == target.Room && state.RoomGeneration != generation;
				}
			}
		}
		return false;
	}

	public void AttachAuction(PvfRaidAuctionRules prices, SqliteInventoryStore inventory, Cn115ContentRewards rewards)
	{
		Auction = new Cn115LegacyRaidAuction(prices, runs, inventory, Awards ?? throw new InvalidOperationException("Attach legacy cards before auction"), rewards);
	}

	public async Task HandleBidAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Auction == null || frame.Length != 29)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || c.QuestAdventure != null || c.Disconnected.IsCancellationRequested || !Owns(c))
		{
			return;
		}
		string id = raids.Find(c)?.RunId;
		if (id == null)
		{
			return;
		}
		try
		{
			RaidRun raidRun = OwnedRun(c, id);
			ResultDelivery sent = ResultFor(raidRun, c);
			if (!sent.Cards || !sent.AuctionPreview || raidRun.Auction == null)
			{
				return;
			}
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 1902, frame.Span.Slice(13), encrypt: false);
			RaidAuctionCn115.Request request = RaidAuctionCn115.ParseBid(array);
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			string key = $"bid:{process}:{c.ConnectionId}:{owner.Character}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if (!Auction.Bid(owner, c.ConnectionId, id, key, array[..5], request.Quick, request.Amount, Clock.GetUtcNow()))
			{
				await TrySend(c, 1, 1902, projection.AuctionFailure(), ct);
			}
			sent.AuctionRevision = -1L;
			await Publish(runs.Find(owner, id, Clock.GetUtcNow()), ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is DbException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "C1902 rejected: " + ex.Message, c.ConnectionId);
			await TrySend(c, 1, 1902, projection.AuctionFailure(), ct);
		}
	}

	private RaidRun AdvanceAuction(RaidRun run)
	{
		if (Auction == null || run.State != RaidRun.Status.Succeeded || !run.Pvf.HasAuction(run.Rules.Mode, run.Chaos))
		{
			return run;
		}
		RaidRun.Member member = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		string id = run.Id.ToString("N");
		if (run.Auction == null && !Auction.Open(actor, id, Clock.GetUtcNow(), System.Random.Shared))
		{
			return run;
		}
		Auction.Advance(actor, id, Clock.GetUtcNow());
		return runs.Find(actor, id, Clock.GetUtcNow());
	}

	private async Task PublishAuction(RaidRun run, CancellationToken ct)
	{
		if (Auction == null)
		{
			return;
		}
		RaidAuction auction = run.Auction;
		if (auction == null || run.State != RaidRun.Status.Succeeded)
		{
			return;
		}
		string id = run.Id.ToString("N");
		sbyte phase = checked((sbyte)run.PhaseIndex);
		Cn115RaidDirectory.Snapshot snapshot = raids.SynchronizeRun(run);
		foreach (Cn115RaidDirectory.Member item in snapshot.Members.Where(Current))
		{
			GameConnectionState c = item.Connection;
			RaidRun.Member member = run.Find(item.Character);
			if ((object)member == null || member.Expired || member.DisconnectedAt.HasValue || member.Connection != c.ConnectionId)
			{
				continue;
			}
			ResultDelivery sent = ResultFor(run, c);
			if (!sent.Cards || !sent.Waiting || sent.AuctionComplete || !(await PublishAuctionModel(run, c, sent, ct)))
			{
				continue;
			}
			bool flag;
			if (auction.State == RaidAuction.Stage.Preview)
			{
				flag = sent.AuctionState != auction.State;
				if (flag)
				{
					flag = await TrySend(c, 0, 574, RaidCommandCn115.EncodeState(7, phase), ct);
				}
				if (flag)
				{
					sent.AuctionState = auction.State;
				}
				continue;
			}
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
							log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Auction balance delivery retained: " + ex.Message, c.ConnectionId);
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
				if (!(await TrySend(c, 0, 574, RaidCommandCn115.EncodeState((byte)auction.State, phase), ct)))
				{
					continue;
				}
				sent.AuctionState = auction.State;
			}
			if (auction.State == RaidAuction.Stage.Complete)
			{
				sent.AuctionComplete = true;
			}
		}
		if (auction.State != RaidAuction.Stage.Complete || !run.Members.All((RaidRun.Member m) => m.Expired || run.Released.Contains(m.Character) || (m.Connection > 0 && results.TryGetValue((id, m.Connection, run.PhaseIndex, run.ResultStartedAt), out ResultDelivery value) && value.AuctionComplete)))
		{
			return;
		}
		RaidRun.Member member2 = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member2.Account, member2.Character);
		if ((object)runs.Execute(actor, id, "auction-delivered", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(RaidRun next)
		{
			if (!next.Close())
			{
				throw new InvalidDataException("Legacy auction is unfinished");
			}
			return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		run = runs.Find(actor, id, Clock.GetUtcNow());
		if (run.State != RaidRun.Status.Closed)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot recruitment = raids.ReturnToRecruitment(run);
		active.Remove(id);
		(string, long)[] array = deliveries.Keys.Where<(string, long)>(((string Run, long Connection) k) => k.Run == id).ToArray();
		foreach ((string, long) key in array)
		{
			deliveries.Remove(key);
		}
		(string, long, int, DateTimeOffset?)[] array2 = results.Keys.Where<(string, long, int, DateTimeOffset?)>(((string Run, long Connection, int Phase, DateTimeOffset? Started) k) => k.Run == id).ToArray();
		foreach ((string, long, int, DateTimeOffset?) key2 in array2)
		{
			results.Remove(key2);
		}
		if ((object)recruitment == null)
		{
			return;
		}
		foreach (Cn115RaidDirectory.Member member3 in recruitment.Members.Where(Current))
		{
			await TrySend(member3.Connection, 0, 578, RaidRosterCn115.EncodeFull(projection.Record(recruitment)), ct);
			await TrySend(member3.Connection, 0, 574, RaidCommandCn115.EncodeState(0, -1), ct);
		}
	}

	private async Task<bool> PublishAuctionModel(RaidRun run, GameConnectionState c, ResultDelivery sent, CancellationToken ct)
	{
		RaidAuction auction = run.Auction;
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
			if (!(await TrySend(c, 0, 2060, projection.AuctionPreview(auction, first), ct)))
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

	public void AttachAdventure(Cn115QuestAdventure engine, Func<PvfRaidCatalog, int, int, int, PvfLegacyRaidScene> build, Func<int, int> mazes, Func<int, int, int> layouts, PvfPreyTravel? travel = null, Func<PvfRaidCatalog, RaidTownPosition>? exit = null)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Legacy raid scenes already attached");
		}
		adventure = engine;
		scene = build;
		mazeCount = mazes;
		choices = layouts;
		preyTravel = travel;
		exitPosition = exit;
		admission.WaitingRoomAllowed = engine.CanEnterLegacyWaitingRoom;
	}

	private RaidRun OwnedRun(GameConnectionState c, string id)
	{
		RaidRun raidRun = runs.Find(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), id, Clock.GetUtcNow());
		RaidRun.Member member = raidRun?.Find(c.Session.SelectedCharacterId.Value);
		if ((object)member == null || member.Expired || member.DisconnectedAt.HasValue || member.Account != c.Session.AccountId || member.Connection != c.ConnectionId || raidRun.State == RaidRun.Status.Closed || raidRun.Released.Contains(member.Character))
		{
			throw new InvalidDataException("Legacy raid is not owned by this connection");
		}
		return raidRun;
	}

	private Cn115RaidDirectory.Member[] Party(GameConnectionState c, RaidRun run, bool leader = true)
	{
		RaidRun.Member m = run.Find(c.Session.SelectedCharacterId.Value);
		if (m.Party == 0 || (leader && run.PartyLeader(m.Party) != m.Character))
		{
			throw new InvalidDataException("Legacy party leader is required");
		}
		Cn115RaidDirectory.Snapshot raid = raids.Find(c);
		Cn115RaidDirectory.Member[] array = (from p in run.Members
			where !p.Expired && p.Party == m.Party
			select raid.Members.Single((Cn115RaidDirectory.Member r) => r.Account == p.Account && r.Character == p.Character) into p
			orderby (p.Character != run.PartyLeader(m.Party)) ? 1 : 0, p.Seat
			select p).ToArray();
		if (array.Any(delegate(Cn115RaidDirectory.Member p)
		{
			if (Current(p))
			{
				RaidRun.Member member = run.Find(p.Character);
				if ((object)member != null && !member.DisconnectedAt.HasValue)
				{
					return member.Connection != p.Connection.ConnectionId;
				}
			}
			return true;
		}))
		{
			throw new InvalidDataException("Legacy battle requires its connected party");
		}
		return array;
	}

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (opcode == 1562)
		{
			return await HandleFiendSignal(c, frame, ct);
		}
		bool flag = opcode == 72;
		if (flag)
		{
			flag = await HandleLoadedBattleRetreat(c, frame, ct);
		}
		if (flag)
		{
			return true;
		}
		flag = opcode == 72;
		if (flag)
		{
			flag = await HandleFiendBattleReturn(c, frame, ct);
		}
		if (flag)
		{
			return true;
		}
		flag = opcode == 72;
		if (flag)
		{
			flag = await HandleLinkedBattleReturn(c, frame, ct);
		}
		if (flag)
		{
			return true;
		}
		flag = opcode == 72;
		if (flag)
		{
			flag = await HandleLeaveAsync(c, frame, ct, opcode);
		}
		if (flag)
		{
			return true;
		}
		flag = opcode == 36;
		if (flag)
		{
			flag = await HandleTownRequest(c, frame, ct);
		}
		if (flag)
		{
			return true;
		}
		if (Owns(c))
		{
			string id = raids.Find(c)?.RunId;
			if (id != null)
			{
				byte[] keys = c.Cn115KeyMaterial;
				if (keys != null && keys.Length == 334)
				{
					switch (opcode)
					{
					case 15:
					case 16:
					case 37:
					case 39:
					case 42:
					case 43:
					case 45:
					case 46:
					case 69:
					case 70:
					case 71:
					case 72:
					case 132:
					case 654:
					case 1546:
					case 1899:
					case 1901:
					case 2062:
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
					using Latency latency = ((opcode == 39) ? new Latency(log, "C39 battle run=" + id, c.ConnectionId) : null);
					_ = 20;
					try
					{
						if (adventure == null || scene == null || OperationGate == null || frame.Length < 13)
						{
							throw new InvalidDataException("Legacy room adapter unavailable");
						}
						await Advance(id, new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), ct);
						latency?.Mark("advance");
						RaidRun run = OwnedRun(c, id);
						latency?.Mark("owned");
						byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
						QuestAdventureState state;
						Room room;
						checked
						{
							switch (opcode)
							{
							case 2062:
							{
								if (!run.Pvf.IsOzma)
								{
									return true;
								}
								BakalBattleCn115.Crossing crossing = BakalBattleCn115.ParseCrossing(array);
								if (crossing.NativePrefix == 254)
								{
									await ReturnOzmaPreviousDungeon(c, run, crossing, frame, array, ct);
									return true;
								}
								await EnterBattle(c, run, crossing.Dungeon, (byte)crossing.Difficulty, frame, array, ct, null, crossing);
								return true;
							}
							case 132:
								if (array.Length == 0)
								{
									Cn115RaidDirectory.Member[] array2 = Party(c, run);
									foreach (Cn115RaidDirectory.Member member in array2)
									{
										await adventure.CancelLegacyRaidMenuAsync(member.Connection, ct);
									}
									return true;
								}
								break;
							}
							if (opcode == 15 && Cn115DungeonEntry.IsMenuRequest(array, null) && run.State == RaidRun.Status.Fighting)
							{
								if (run.Pvf.IsPrey || run.Pvf.IsFiendWar)
								{
									return true;
								}
								Cn115RaidDirectory.Member[] array3 = Party(c, run);
								if (array3.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure != null))
								{
									return true;
								}
								int num2 = run.Phase.States.Keys.FirstOrDefault((int d) => run.CanEnter(c.Session.SelectedCharacterId.Value, d, Clock.GetUtcNow()));
								if (num2 == 0)
								{
									return true;
								}
								QuestAdventureProfile profile = scene(run.Pvf, num2, 0, 0).Profile;
								Cn115RaidDirectory.Member[] array4 = array3;
								foreach (Cn115RaidDirectory.Member member2 in array4)
								{
									adventure.ValidateLegacyRaidMember(member2.Connection, profile);
								}
								Cn115RaidDirectory.Member[] array2 = array3;
								foreach (Cn115RaidDirectory.Member member3 in array2)
								{
									await adventure.OpenLegacyRaidAsync(member3.Connection, profile, ct);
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
										if (run.Pvf.IsPrey || run.Pvf.IsFiendWar)
										{
											return true;
										}
										await EnterBattle(c, run, (int)valueOrDefault.Dungeon, valueOrDefault.Difficulty, frame, array, ct);
										return true;
									}
								}
							}
							state = c.QuestAdventure;
							if (state == null)
							{
								goto IL_0dd0;
							}
							RaidBattle battle = state.Raid;
							if (battle == null || battle.RunId != id || !rooms.TryGetValue((id, battle.Party), out room) || room.Battle != battle || !battle.Members.Any((RaidBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
							{
								goto IL_0dd0;
							}
							RaidBattle.Participant participant = battle.Members.Single((RaidBattle.Participant p) => p.Connection == c);
							if (opcode == 37 && array.Length == 16)
							{
								await adventure.LoadRaidAsync(participant, ct, sendDeaths: false);
								await PublishOzmaSanity(run, c, ct, force: true);
								if (run.Pvf.Kind == PvfRaidKind.Siroco && run.IsSolo)
								{
									DateTimeOffset? sirocoGroggyReady = room.SirocoGroggyReady;
									if (!sirocoGroggyReady.HasValue && state.CurrentRoom.Map.MapId == state.Profile.ClearMap)
									{
										int num4 = run.Pvf.SirocoSoloGroggyDelayMilliseconds((int)state.Profile.Id, (int)state.Profile.ClearMap);
										if (num4 > 0)
										{
											room.SirocoGroggyReady = Clock.GetUtcNow().AddMilliseconds(num4);
										}
									}
								}
								await PublishDungeonPotions(run, c, ct);
								foreach (ushort item in state.CurrentRoom.Map.Records.Select(Actor).Where(state.Dead.Contains))
								{
									await SendGroundDeath(run, participant, item, ct);
								}
								foreach (RaidBattle.Participant item2 in battle.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && p.State.Layer == state.Layer && (object)p.State.Life != null))
								{
									DungeonCharacterLife life = item2.State.Life;
									await TrySend(c, 0, 32, CharacterLifeCn115.State((ushort)item2.Character, !life.Dead, life.X, life.Y), ct);
								}
								await DeployElite(c,run,room,state,ct);
								await RetryRooms(ct, id);
								return true;
							}
							if (opcode == 42 && array.Length == 0)
							{
								await Retreat(c, run, room, ct);
								return true;
							}
							flag = opcode == 43 && state.Loaded && !(state.Life?.Dead ?? false);
						}
						if (flag)
						{
							RaidRun.Status state2 = run.State;
							bool flag2 = (uint)(state2 - 2) <= 1u;
							flag = flag2;
						}
						if (flag)
						{
							await PickGround(c, run, state, array, ct);
							return true;
						}
						int num3;
						if (state.Loaded && opcode == 39)
						{
							num3 = array.Length;
							if (num3 >= 88 && num3 <= 512 && array.Length % 8 == 0 && state.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(array)))
							{
								await MonsterDied(c, run, room, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
								return true;
							}
						}
						if (!state.Loaded)
						{
							goto IL_1660;
						}
						DungeonCharacterLife life2 = state.Life;
						if (((object)life2 != null && life2.Dead) || state.Clear || run.State != RaidRun.Status.Fighting)
						{
							goto IL_1660;
						}
						if (opcode != 39)
						{
							goto IL_173c;
						}
						num3 = array.Length;
						if (num3 < 88 || num3 > 512 || array.Length % 8 != 0)
						{
							goto IL_173c;
						}
						await MonsterDied(c, run, room, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
						goto end_IL_05d3;
						IL_173c:
						if (opcode == 45 && array.Length == 128)
						{
							await Move(c, run, room, state, array, ct);
						}
						else
						{
							switch (opcode)
							{
							case 654:
								await Symbol(c, run, room, state, array, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
								goto end_IL_05d3;
							case 1546:
								await ReportFiendBoss(c, run, room, state, array, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
								goto end_IL_05d3;
							case 1901:
								if (run.Sanity == null)
								{
									break;
								}
								await MoveOzmaInner(c, run, room, state, array, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
								goto end_IL_05d3;
							}
							if (opcode == 1899 && run.Sanity != null)
							{
								byte value = OzmaRaidCn115.ParseSpend(array);
								long character = c.Session.SelectedCharacterId.Value;
								string key = $"sanity:{state.RunId}:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
								if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, character), id, key, array, Clock.GetUtcNow(), delegate(RaidRun next)
								{
									OzmaSanity? sanity = next.Sanity;
									if (sanity == null || !sanity.Spend(character, value))
									{
										throw new InvalidDataException("Sanity report cannot increase the owned gauge");
									}
									return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
								}) != null)
								{
									await Publish(OwnedRun(c, id), ct);
								}
							}
						}
						goto end_IL_05d3;
						IL_0dd0:
						return true;
						IL_1660:
						return true;
						end_IL_05d3:;
					}
					catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is DbException) ? 1 : 0) != 0)
					{
						log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", $"C{opcode} battle rejected: {ex.Message}", c.ConnectionId);
					}
					return true;
				}
			}
		}
		return false;
	}

	private async Task EnterBattle(GameConnectionState c, RaidRun run, int dungeon, byte difficulty, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct, string? encounter = null, BakalBattleCn115.Crossing? crossing = null)
	{
		(long, ushort, ushort) key = (c.ConnectionId, (ushort)(((object)crossing == null) ? 16 : 2062), (ushort)((encounter == null) ? BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)) : 0));
		if (encounter == null && entries.TryGetValue(key, out var previous))
		{
			if (!((ReadOnlySpan<byte>)previous.Body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body) || previous.Battle.RunId != run.Id.ToString("N"))
			{
				throw new InvalidDataException("Legacy entry replay differs");
			}
			bool flag = (object)crossing != null;
			if (flag)
			{
				flag = !(await TrySend(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct));
			}
			if (!flag)
			{
				if ((object)crossing != null && rooms.TryGetValue((previous.Battle.RunId, previous.Battle.Party), out Room value) && value.Battle == previous.Battle && value.CrossingAck == c)
				{
					value.CrossingAck = null;
				}
				await RetryRooms(ct);
			}
			return;
		}
		Cn115RaidDirectory.Member[] array = Party(c, run);
		string id = run.Id.ToString("N");
		(string, byte) key2 = (id, array[0].Party);
		bool transfer = run.Battles.TryGetValue(array[0].Party, out var value2) && run.IsOzmaBattleTransfer(value2, dungeon);
		if (!run.CanEnter(c.Session.SelectedCharacterId.Value, dungeon, Clock.GetUtcNow()) || array.Any(delegate(Cn115RaidDirectory.Member m)
		{
			if (!m.Connection.PendingReturnTownCharacterId.HasValue)
			{
				if (!transfer)
				{
					return m.Connection.QuestAdventure != null;
				}
				QuestAdventureState questAdventure2 = m.Connection.QuestAdventure;
				if (questAdventure2 != null && questAdventure2.Loaded)
				{
					DungeonCharacterLife life = questAdventure2.Life;
					if ((object)life == null || !life.Dead)
					{
						return questAdventure2.Raid?.RunId != id;
					}
				}
				return true;
			}
			return true;
		}) || (!transfer && array.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestTownId != c.QuestTownId || m.Connection.QuestTownArea != c.QuestTownArea)))
		{
			throw new InvalidDataException("Legacy entry conflicts with party or world state");
		}
		int num = (run.Pvf.IsFiendWar ? run.Phase.FiendWarMaze(dungeon, run.Route) : Random(mazeCount(dungeon)));
		PvfLegacyRaidScene pvfLegacyRaidScene = scene(run.Pvf, dungeon, num, Random(choices(dungeon, num)));
		if ((object)crossing != null)
		{
			if (transfer)
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure != null)
				{
					RaidBattle source = questAdventure.Raid;
					if (source != null && !array.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != source) && run.Pvf.OzmaDirectMoveMatches(checked((int)questAdventure.CurrentRoom.Map.MapId), crossing, pvfLegacyRaidScene.Profile.Difficulty))
					{
						difficulty = pvfLegacyRaidScene.Profile.Difficulty;
						goto IL_051e;
					}
				}
			}
			throw new InvalidDataException("Ozma crossing differs from the owned map gate");
		}
		goto IL_051e;
		IL_051e:
		if (difficulty != pvfLegacyRaidScene.Profile.Difficulty)
		{
			throw new InvalidDataException("Legacy dungeon difficulty differs from PVF");
		}
		Cn115RaidDirectory.Member[] array2 = array;
		foreach (Cn115RaidDirectory.Member member in array2)
		{
			adventure.ValidateLegacyRaidMember(member.Connection, pvfLegacyRaidScene.Profile);
		}
		checked
		{
			RaidBattle battle = adventure.PrepareRaid(array, pvfLegacyRaidScene.Profile, id, array[0].Party, (int)run.Members.Max((RaidRun.Member m) => m.Character) + 1);
			if ((object)crossing != null)
			{
				foreach (RaidBattle.Participant member2 in battle.Members)
				{
					member2.State.Life = member2.Connection.QuestAdventure.Life;
				}
			}
			battle.IndependentRooms = run.OzmaIndependentRooms(dungeon);
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			if ((object)runs.Execute(owner, id, encounter ?? $"entry:{process}:{c.ConnectionId}:{key.Item2}:{key.Item3}", body, Clock.GetUtcNow(), delegate(RaidRun next)
			{
				if (!next.Enter(owner.Character, dungeon, Clock.GetUtcNow()) || !next.Phase.EnterMap(dungeon, battle.Party, (int)battle.Profile.Rooms[0].Map.MapId))
				{
					throw new InvalidDataException("Legacy world entry changed");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Legacy entry checkpoint conflicted");
			}
			rooms[key2] = new Room(battle, pvfLegacyRaidScene, run.PhaseIndex)
			{
				Direct = ((object)crossing != null),
				CrossingAck = (((object)crossing == null) ? null : c)
			};
			Cn115QuestAdventure.BindRaid(battle, 0, Array.Empty<byte>());
			if (encounter == null)
			{
				entries.Add(key, (body, battle));
			}
			await Publish(OwnedRun(c, id), ct);
			await RetryRooms(ct);
		}
	}

	private async Task<bool> HandleLoadedBattleRetreat(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Owns(c))
		{
			string text = raids.Find(c)?.RunId;
			if (text != null)
			{
				byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
				{
					QuestAdventureState questAdventure = c.QuestAdventure;
					if (questAdventure != null && questAdventure.Loaded)
					{
						RaidBattle raid = questAdventure.Raid;
						if (raid != null && !(raid.RunId != text) && rooms.TryGetValue((text, raid.Party), out Room value) && value.Battle == raid)
						{
							DateTimeOffset? returnAt = value.ReturnAt;
							if (!returnAt.HasValue && frame.Length == 29)
							{
								RaidRun raidRun = OwnedRun(c, text);
								PvfRaidKind kind = raidRun.Pvf.Kind;
								bool flag = (uint)kind <= 1u;
								if (!flag || raidRun.State != RaidRun.Status.Fighting || raidRun.Battles.GetValueOrDefault(raid.Party) != (int)questAdventure.Profile.Id)
								{
									return false;
								}
								byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 72, frame.Span.Slice(13), encrypt: false);
								byte b = array[0];
								flag = (uint)(b - 1) <= 1u;
								if (!flag || array[1] != 2 || array[2] != 1)
								{
									return true;
								}
								try
								{
									Party(c, raidRun);
									if (array[0] != 2)
									{
										await Retreat(c, raidRun, value, ct, navigation: true);
									}
									else
									{
										await adventure.AcknowledgeLegionResult(c, 2, 2, ct);
									}
								}
								catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is IOException || ex is DbException) ? 1 : 0) != 0)
								{
									log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "C72 retreat retained: " + ex.Message, c.ConnectionId);
								}
								return true;
							}
						}
					}
				}
			}
		}
		return false;
	}

	private async Task Retreat(GameConnectionState c, RaidRun run, Room room, CancellationToken ct, bool navigation = false)
	{
		Party(c, run);
		RaidBattle battle = room.Battle;
		DateTimeOffset? returnAt = room.ReturnAt;
		if (!returnAt.HasValue)
		{
			string text = "retreat:" + battle.Members[0].State.RunId;
			if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(RaidRun next)
			{
				if (!next.Retreat(battle.Party, Clock.GetUtcNow(), penalty: true))
				{
					throw new InvalidDataException("Legacy retreat is no longer active");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
		}
		room.ReturnAt = Clock.GetUtcNow();
		room.AcknowledgeRetreat = !navigation;
		room.NavigationRetreat = navigation;
		await Publish(OwnedRun(c, battle.RunId), ct);
		await RetryRooms(ct);
	}

	private async Task RetryRooms(CancellationToken ct, string? runId = null)
	{
		KeyValuePair<(string Run, byte Party), Room>[] array = rooms.Where<KeyValuePair<(string, byte), Room>>((KeyValuePair<(string Run, byte Party), Room> keyValuePair) => runId == null || keyValuePair.Key.Run == runId).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(string Run, byte Party), Room> pair = array[num];
			Room room = pair.Value;
			RaidBattle b = room.Battle;
			GameConnectionState crossingAck = room.CrossingAck;
			if (crossingAck != null)
			{
				if (!(await TrySend(crossingAck, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct)))
				{
					continue;
				}
				room.CrossingAck = null;
			}
			DateTimeOffset? returnAt;
			foreach (RaidBattle.Participant p in b.Members.Where((RaidBattle.Participant participant) => !participant.Connection.Disconnected.IsCancellationRequested && participant.Connection.QuestAdventure == participant.State))
			{
				try
				{
					await adventure.NotifyRaidClearAsync(p, ct);
					returnAt = room.ReturnAt;
					if (!returnAt.HasValue)
					{
						goto IL_052f;
					}
					DateTimeOffset valueOrDefault = returnAt.GetValueOrDefault();
					if (!(Clock.GetUtcNow() >= valueOrDefault))
					{
						goto IL_052f;
					}
					RaidRun run = runs.Find(new SpecialDungeonOwner(p.Account, p.Character), b.RunId, Clock.GetUtcNow());
					if (run == null)
					{
						goto IL_0371;
					}
					if (!(await SeedPreyReturnWorld(run, p.Connection, ct)))
					{
						continue;
					}
					RestoreLegacyTown(run, p.Connection, p.Character);
					goto IL_0371;
					IL_05b0:
					byte? b2;
					byte? difficultyOverride = (byte?)b2;
					if (!room.Direct)
					{
						await adventure.EnterLegacyRaidAsync(p, ct, difficultyOverride);
					}
					else
					{
						await adventure.EnterRaidAsync(p, ct, difficultyOverride);
					}
					goto end_IL_01de;
					IL_052f:
					if (!p.EntrySent)
					{
						RaidRun raidRun = runs.Find(new SpecialDungeonOwner(p.Account, p.Character), b.RunId, Clock.GetUtcNow());
						if (raidRun != null)
						{
							PvfRaidCatalog pvf = raidRun.Pvf;
							if (pvf != null && pvf.IsOzma)
							{
								b2 = checked((byte)raidRun.Chaos);
								goto IL_05b0;
							}
						}
						b2 = null;
						goto IL_05b0;
					}
					if (!p.RoomSent)
					{
						await adventure.SendRaidRoomAsync(p, retry: true, ct);
					}
					goto end_IL_01de;
					IL_0371:
					if (room.NavigationRetreat)
					{
						await adventure.AcknowledgeLegionResult(p.Connection, 1, 2, ct);
					}
					await adventure.ReturnLegacyRaidAsync(p, room.AcknowledgeRetreat, ct);
					RaidRun raidRun2 = runs.Find(new SpecialDungeonOwner(p.Account, p.Character), b.RunId, Clock.GetUtcNow());
					if (raidRun2 != null)
					{
						await PublishOzmaSanity(raidRun2, p.Connection, ct, force: true);
					}
					end_IL_01de:;
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Committed room retained: " + ex.Message, p.Connection.ConnectionId);
				}
			}
			returnAt = room.ReturnAt;
			if (!returnAt.HasValue)
			{
				continue;
			}
			DateTimeOffset valueOrDefault2 = returnAt.GetValueOrDefault();
			if (Clock.GetUtcNow() >= valueOrDefault2 && b.Members.All((RaidBattle.Participant participant) => participant.Connection.QuestAdventure != participant.State || participant.Connection.Disconnected.IsCancellationRequested))
			{
				Room room2 = PrepareOzmaAreaReturn(room);
				if (room2 != null)
				{
					rooms[pair.Key] = room2;
					Cn115QuestAdventure.BindRaid(room2.Battle, 0, Array.Empty<byte>());
				}
				else
				{
					rooms.Remove(pair.Key);
				}
			}
		}
		await PublishOzmaDeaths(ct);
	}

	private static ushort Actor(byte[] row)
	{
		return BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6));
	}

	private static uint Monster(byte[] row)
	{
		return BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8));
	}

	private static bool Cleared(QuestAdventureState state, ushort? pending = null)
	{
		return state.CurrentRoom.Map.Records.All((byte[] row) => Actor(row) == pending || state.Dead.Contains(Actor(row)) || state.CurrentRoom.NonBlockingEntities.Contains(Actor(row)));
	}

	private static bool Defeated(QuestAdventureState state, ushort? pending = null)
	{
		if (state.CurrentRoom.Map.MapId != state.Profile.ClearMap)
		{
			return false;
		}
		byte[][] array = state.CurrentRoom.Map.Records.Where((byte[] row) => (!state.CurrentRoom.NonBlockingEntities.Contains(Actor(row)) || state.CurrentRoom.ClearSignalEntities.Contains(Actor(row))) && ((state.Profile.HuntMonster == 0) ? (row[13] == 3) : (Monster(row) == state.Profile.HuntMonster))).ToArray();
		if (array.Length != 0)
		{
			return array.All((byte[] row) => Actor(row) == pending || state.Dead.Contains(Actor(row)));
		}
		return false;
	}

	    public Cn115EliteDeployment EliteDeployment { private get; set; }

	    private async Task DeployElite(GameConnectionState c, RaidRun run, Room room, QuestAdventureState state, CancellationToken ct)
	    {
	        if (EliteDeployment is not {} deployment || run.Rules.Mode!=RaidRules.Mode.Squad || run.State!=RaidRun.Status.Fighting ||
	            run.Members.Count!=1 || run.Leader!=c.Session.SelectedCharacterId || c.Session.AccountId is not long account ||
	            room.Battle.Members.Count!=1 || c.QuestAdventure!=state || state.Raid!=room.Battle || !state.Loaded ||
	            !run.Battles.TryGetValue(room.Battle.Party,out int dungeon) || dungeon!=state.Profile.Id || !deployment.Supports(dungeon)) return;
	        var owner=new SpecialDungeonOwner(account,run.Leader);string id=room.Battle.RunId;
	        SpecialDungeonCommitResult Commit(string key,byte[] request,byte[] response)=>
	            runs.Execute(owner,id,key,request,Clock.GetUtcNow(),next=>{
	                if (next.State!=RaidRun.Status.Fighting || next.Rules.Mode!=RaidRules.Mode.Squad || next.Leader!=owner.Character ||
	                    next.Members.Count!=1 || next.Members.Single().Connection!=c.ConnectionId || next.Battles.GetValueOrDefault(room.Battle.Party)!=dungeon)
	                    throw new InvalidDataException("Elite raid changed before activation");
	                return new LegacyRaidRunStore.Transition(response,Array.Empty<SpecialDungeonEconomy>());
	            });
	        foreach(var (action,actor) in deployment.Plan(owner,id,state,Clock.GetUtcNow(),Commit))
	        {
	            if (c.QuestAdventure!=state || c.Disconnected.IsCancellationRequested || !state.Loaded || state.Room!=action.Room || state.Layer!=action.Layer)break;
	            var current=OwnedRun(c,id);
	            if(current.State!=RaidRun.Status.Fighting || current.Battles.GetValueOrDefault(room.Battle.Party)!=dungeon)break;
	            await MonsterDied(c,current,room,state,actor,ct,action);
	            if(state.Dead.Contains(actor))log.Write(ProtocolLogLevel.Info,"ELITE",$"Squad {action.Companion} supported {action.Leader} in {dungeon} room={action.Room} slot={action.EnemySlot}",c.ConnectionId);
	        }
	    }
	private async Task MonsterDied(GameConnectionState c, RaidRun run, Room room, QuestAdventureState state, ushort actor, CancellationToken ct, Cn115EliteDeployment.Order support = null)
	{
		checked
		{
			using Latency latency = new Latency(log, $"Death actor={actor} run={room.Battle.RunId} room={state.Room}/{state.Layer}", c.ConnectionId);
			byte[] record = state.CurrentRoom.Map.Records.SingleOrDefault((byte[] row) => Actor(row) == actor);
			if (record == null)
			{
				return;
			}
			bool bossDeath = record[13] == 3 && (!state.CurrentRoom.NonBlockingEntities.Contains(actor) || state.CurrentRoom.ClearSignalEntities.Contains(actor));
			if ((run.Pvf.IsFiendWar & bossDeath) && !run.Phase.FiendWarBossCompletionReady((int)state.Profile.Id))
			{
				if (run.Phase.FiendWarBossInDamagePhase((int)state.Profile.Id))
				{
					long? fiendWarGroggyStarted = run.Phase.FiendWarGroggyStarted;
					if (fiendWarGroggyStarted.HasValue)
					{
						long valueOrDefault = fiendWarGroggyStarted.GetValueOrDefault();
						room.FiendDeaths.Add((state.Room, state.Layer, state.RoomGeneration, actor, valueOrDefault));
					}
				}
			}
			else if ((run.Pvf.IsOzma & bossDeath) && (state.CurrentRoom.Map.MapId == state.Profile.ClearMap || run.Pvf.OzmaBossMap((int)state.CurrentRoom.Map.MapId)) && !run.Phase.BossCompletionReady((int)state.Profile.Id))
			{
				if (run.Phase.Rules.SharedBossDamage.ContainsKey((int)state.Profile.Id) && run.Phase.Symbol("ozma 2phase") == 1 && run.Phase.Symbol("ozma deathless buff") == 0)
				{
					room.OzmaBossDeaths.Add((c.ConnectionId, state.Room, state.Layer, state.RoomGeneration, actor));
				}
			}
			else
			{
				if (((run.Pvf.Kind == PvfRaidKind.Siroco) & bossDeath) && state.CurrentRoom.Map.MapId == state.Profile.ClearMap && !run.Phase.BossCompletionReady((int)state.Profile.Id))
				{
					return;
				}
				RaidBattle battle = room.Battle;
				if (!state.Dead.Contains(actor))
				{
					string text = $"kill:{GroundEncounter(state)}:{state.Room}:{state.Layer}:{actor}:{run.OzmaInner.GetValueOrDefault(c.Session.SelectedCharacterId.Value)?.Deadline.ToUnixTimeMilliseconds()}";
					bool cleared = Defeated(state, actor);
					bool completedPrey = false;
					Cn115PassActivities? passActivities = adventure?.PassActivities;
					long activityNowUnix = passActivities?.Clock.GetUtcNow().ToUnixTimeSeconds() ?? 0;
					SpecialDungeonActivityGrant[] activityProgress = adventure?.LegacyRaidKillActivityPlan(battle, run, state, c, record, bossDeath, text)
						?? Array.Empty<SpecialDungeonActivityGrant>();
					RaidRun.GroundDrop[] drops = RollGroundDeath(run, battle, state, record, text);
					HashSet<long> participants = (from participant in battle.Members
						where participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && !participant.Connection.Disconnected.IsCancellationRequested
						select participant.Character).ToHashSet();
					if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(RaidRun next)
					{
						if (next.State != RaidRun.Status.Fighting || next.Battles.GetValueOrDefault(battle.Party) != state.Profile.Id)
						{
							throw new InvalidDataException("Legacy death belongs to an inactive battle");
						}
						next.AddGroundDrops(battle.Party, (int)state.Profile.Id, GroundEncounter(state), state.Room, state.Layer, actor, drops);
						if (next.Pvf.IsOzma & bossDeath)
						{
							next.Phase.BossKilled((int)Monster(record));
						}
						if (cleared && !next.Pvf.OzmaArea((int)state.Profile.Id))
						{
							completedPrey = next.Complete(battle.Party, (int)state.Profile.Id, participants, Clock.GetUtcNow()) && next.Pvf.IsPrey;
						}
						next.SynchronizePhase(Clock.GetUtcNow());
						return new LegacyRaidRunStore.Transition(Cn115EliteDeployment.Result(support), Array.Empty<SpecialDungeonEconomy>())
						{
							ActivityProgress = activityProgress,
							ActivityNowUnix = activityNowUnix
						};
					}) == null)
					{
						return;
					}
					if (completedPrey)
					{
						QueuePreyNotice(run, battle, 4);
					}
					state.Dead.Add(actor);
					pendingGround.Remove(text);
				}
				latency.Mark("commit");
				RaidRun current = OwnedRun(c, battle.RunId);
				latency.Mark("read");
				foreach (RaidBattle.Participant p in battle.Members.Where((RaidBattle.Participant participant) => participant.State.Room == state.Room && participant.State.Layer == state.Layer && participant.State.Loaded && participant.Connection.QuestAdventure == participant.State))
				{
					try
					{
						await SendGroundDeath(current, p, actor, ct);
					}
					catch (IOException ex)
					{
						log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Death acknowledgement retained: " + ex.Message, p.Connection.ConnectionId);
					}
				}
				latency.Mark("ack");
				ReconcileRooms(current);
				await Publish(current, ct);
				await RetryRooms(ct);
			}
		}
	}

	private async Task Move(GameConnectionState c, RaidRun run, Room room, QuestAdventureState state, byte[]? body, CancellationToken ct, GmRoomTarget? gm = null)
	{
		DateTimeOffset? returnAt = room.ReturnAt;
		if (returnAt.HasValue || state.Clear || run.Battles.GetValueOrDefault(room.Battle.Party) != state.Profile.Id || run.OzmaInner.ContainsKey(c.Session.SelectedCharacterId.Value))
		{
			return;
		}
		if (!room.Scene.IndividualMovement)
		{
			Party(c, run);
		}
		RaidBattle.Participant[] array = (room.Scene.IndividualMovement ? room.Battle.Members.Where((RaidBattle.Participant p) => p.Connection == c).ToArray() : room.Battle.Members.ToArray());
		if (array.Any(delegate(RaidBattle.Participant p)
		{
			if (p.Connection.QuestAdventure == p.State && p.State.Loaded)
			{
				DungeonCharacterLife life = p.State.Life;
				if (((object)life == null || !life.Dead) && p.State.Room == state.Room)
				{
					return p.State.Layer != state.Layer;
				}
			}
			return true;
		}))
		{
			return;
		}
		QuestAdventureRoom source = state.CurrentRoom;
		QuestAdventureRoom questAdventureRoom = state.Profile.Rooms[state.Room];
		byte? entryDirection = null;
		int x = gm?.X ?? body[0];
		int y = gm?.Y ?? body[1];
		int num;
		int num2;
		if ((object)gm == null && body[10] != 0)
		{
			if (body[10] != 1 || body[0] != questAdventureRoom.Map.Prefix[0] || body[1] != questAdventureRoom.Map.Prefix[1])
			{
				return;
			}
			num = state.Room;
			num2 = state.Layer + 1;
			if (num2 >= questAdventureRoom.Layers.Length || (!Cleared(state) && !source.AllowsLiveTransition) || !source.TransitionDeaths.All((uint code) => source.Map.Records.Where((byte[] r) => Monster(r) == code).All((byte[] r) => state.Dead.Contains(Actor(r)))))
			{
				return;
			}
		}
		else
		{
			num = Array.FindIndex(state.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
			if (num < 0 || num == state.Room)
			{
				return;
			}
			bool flag = (object)gm == null && checked(run.Pvf.OzmaAutoDashExit((int)state.Profile.Id, (int)source.Map.MapId, x, y));
			if (run.Pvf.IsOzma && (run.IsSolo || room.Scene.IndividualMovement))
			{
				if (Enumerable.Range(0, 4).SelectMany((int slot) => new int[2][]
				{
					run.Pvf.OzmaInnerGrid(run.IsSolo, special: false, (byte)slot),
					run.Pvf.OzmaInnerGrid(run.IsSolo, special: true, (byte)slot)
				}).Any((int[] g) => g[0] == x && g[1] == y))
				{
					return;
				}
				int num3 = ((run.IsSolo && run.Phase.Symbol("ozma 2phase") == 0) ? checked(run.Pvf.OzmaSoloExitHp((int)state.Profile.Id, (int)source.Map.MapId)) : 0);
				if (!flag && ((num3 > 0) ? (run.Phase.Symbol("ozma pattern hp") > num3) : (!Cleared(state))))
				{
					return;
				}
			}
			else if ((object)gm == null && !Cleared(state) && !room.Scene.MoveWithEnemies)
			{
				return;
			}
			int num4 = x - questAdventureRoom.Map.Prefix[0];
			int num5 = y - questAdventureRoom.Map.Prefix[1];
			(int, int, int) tuple;
			switch (num4)
			{
			case -1:
				if (num5 != 0)
				{
					goto default;
				}
				tuple = (4, 1, 0);
				break;
			case 1:
				if (num5 != 0)
				{
					goto default;
				}
				tuple = (1, 4, 1);
				break;
			case 0:
				if (num5 != -1)
				{
					if (num5 != 1)
					{
						goto default;
					}
					tuple = (8, 2, 3);
					break;
				}
				tuple = (2, 8, 2);
				break;
			default:
				tuple = (0, 0, 0);
				break;
			}
			(int, int, int) tuple2 = tuple;
			int item = tuple2.Item1;
			int item2 = tuple2.Item2;
			int item3 = tuple2.Item3;
			bool flag2 = flag || questAdventureRoom.WarpTargets.Any((int[] p) => p[0] == x && p[1] == y);
			if (!flag2 && (item == 0 || (questAdventureRoom.Doors & item) == 0 || (state.Profile.Rooms[num].Doors & item2) == 0))
			{
				return;
			}
			if (!flag2)
			{
				entryDirection = (byte)item3;
			}
			num2 = state.LayerCursors.GetValueOrDefault(num, -1);
		}
		QuestAdventureRoom destination = ((num2 < 0) ? state.Profile.Rooms[num] : state.Profile.Rooms[num].Layers[num2]);
		string key = gm?.Receipt ?? $"map:{process}:{c.ConnectionId}:{state.RunId}:{state.RoomGeneration}:{num}:{num2}";
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), room.Battle.RunId, key, gm?.Identity ?? body, Clock.GetUtcNow(), delegate(RaidRun next)
		{
			if (next.Battles.GetValueOrDefault(room.Battle.Party) != state.Profile.Id || !checked(next.Phase.EnterMap((int)state.Profile.Id, room.Battle.Party, (int)destination.Map.MapId)))
			{
				throw new InvalidDataException("Legacy map belongs to another battle");
			}
			return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null)
		{
			byte[] source2 = gm?.Placement.ToArray() ?? MoveMapCn115.Placement(body);
			RaidBattle.Participant[] array2 = array;
			foreach (RaidBattle.Participant obj in array2)
			{
				obj.State.Room = num;
				obj.State.Layer = num2;
				obj.State.EntryDirection = entryDirection;
				obj.State.Loaded = false;
				obj.State.RaidPlacement = source2.ToArray();
				obj.RoomSent = false;
			}
			await RetryRooms(ct);
			await Publish(OwnedRun(c, room.Battle.RunId), ct);
		}
	}

	private async Task Symbol(GameConnectionState c, RaidRun run, Room room, QuestAdventureState state, byte[] body, ushort sequence, CancellationToken ct)
	{
		BakalBattleCn115.SymbolChange change = BakalBattleCn115.ParseSymbolChange(body);
		long actor = c.Session.SelectedCharacterId.Value;
		if (change.Operation != 0 || run.Battles.GetValueOrDefault(room.Battle.Party) != state.Profile.Id)
		{
			return;
		}
		bool boss = state.CurrentRoom.Map.Records.Any((byte[] r) => r[13] == 3 && !state.CurrentRoom.NonBlockingEntities.Contains(Actor(r)) && !state.Dead.Contains(Actor(r)));
		if (!run.Pvf.IsOzma && (run.PartyLeader(room.Battle.Party) != actor || state.CurrentRoom.Map.MapId != state.Profile.ClearMap || !boss))
		{
			return;
		}
		string symbol = run.Pvf.Symbols.FirstOrDefault<KeyValuePair<string, int>>((KeyValuePair<string, int> p) => p.Value == change.Id).Key;
		if (symbol == null)
		{
			return;
		}
		int num;
		if (run.Pvf.Kind == PvfRaidKind.Siroco && run.IsSolo && symbol == "siroco groggy" && change.Value == 1 && !room.SirocoGroggyReported)
		{
			DateTimeOffset? sirocoGroggyReady = room.SirocoGroggyReady;
			if (sirocoGroggyReady.HasValue)
			{
				DateTimeOffset valueOrDefault = sirocoGroggyReady.GetValueOrDefault();
				if (Clock.GetUtcNow() >= valueOrDefault)
				{
					num = ((run.Phase.Symbol(symbol) == 0) ? 1 : 0);
					goto IL_0228;
				}
			}
		}
		num = 0;
		goto IL_0228;
		IL_0228:
		bool soloGroggy = (byte)num != 0;
		string key = $"symbol:{process}:{state.RunId}:{c.ConnectionId}:{sequence}";
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), room.Battle.RunId, key, body, Clock.GetUtcNow(), checked(delegate(RaidRun next)
		{
			int dungeon = (int)state.Profile.Id;
			bool num2;
			if (!next.Pvf.IsOzma)
			{
				if (!next.Pvf.IsPrey)
				{
					if (!soloGroggy)
					{
						if (!(symbol == next.Phase.BossDefeatSymbol(dungeon)) || change.Value != 1)
						{
							if (!(symbol == next.Pvf.DamageSymbol(dungeon)) || change.Value < next.Phase.Symbol(symbol) || change.Value > 10000 || next.Pvf.IsOzma)
							{
								goto IL_0174;
							}
							num2 = next.Phase.ApplyBattleSymbol(symbol, change.Value);
						}
						else
						{
							num2 = next.Phase.ApplyBattleSymbol(symbol, 1);
						}
					}
					else
					{
						num2 = next.Phase.ApplyBattleSymbol(symbol, 1);
					}
				}
				else
				{
					num2 = next.Phase.ReportPreyBoss(dungeon, room.Battle.Party, symbol, change.Value);
				}
			}
			else
			{
				num2 = next.ReportOzmaSymbol(actor, dungeon, (int)state.CurrentRoom.Map.MapId, symbol, change.Value, boss);
			}
			if (num2)
			{
				next.SynchronizePhase(Clock.GetUtcNow());
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}
			goto IL_0174;
			IL_0174:
			throw new InvalidDataException("Legacy symbol is not an owned boss report");
		})) != null)
		{
			if (soloGroggy)
			{
				room.SirocoGroggyReported = true;
			}
			await Advance(room.Battle.RunId, new SpecialDungeonOwner(c.Session.AccountId.Value, actor), ct);
		}
	}

	private void ReconcileRooms(RaidRun run)
	{
		foreach (Room item in from p in rooms
			where p.Key.Run == run.Id.ToString("N")
			select p.Value)
		{
			DateTimeOffset? returnAt = item.ReturnAt;
			if (returnAt.HasValue)
			{
				continue;
			}
			RaidBattle battle = item.Battle;
			int dungeon = checked((int)battle.Profile.Id);
			if (run.State == RaidRun.Status.Fighting && item.Phase == run.PhaseIndex && run.Battles.GetValueOrDefault(battle.Party) == dungeon)
			{
				continue;
			}
			bool flag = (item.Phase == run.PhaseIndex && run.Phase?.States.GetValueOrDefault(dungeon) == "clear") || (run.ClearedDungeons.Contains(dungeon) && battle.Members.Any((RaidBattle.Participant p) => Defeated(p.State)));
			foreach (RaidBattle.Participant member in battle.Members)
			{
				member.State.Clear = flag;
				RestoreLegacyTown(run, member.Connection, member.Character);
			}
			item.ReturnAt = Clock.GetUtcNow().AddSeconds(flag ? run.Rules.Phases[item.Phase].Dungeons.Single((RaidRules.Dungeon d) => d.Id == dungeon).ReturnSeconds : 0);
		}
	}

	private void CompleteResolvedRooms(RaidRun run, DateTimeOffset now, List<RaidBattle> completed)
	{
		if (run.State != RaidRun.Status.Fighting)
		{
			return;
		}
		foreach (Room item in from p in rooms
			where p.Key.Run == run.Id.ToString("N")
			select p.Value)
		{
			RaidBattle battle = item.Battle;
			int num = checked((int)battle.Profile.Id);
			if (item.Phase == run.PhaseIndex && run.Battles.GetValueOrDefault(battle.Party) == num && !run.Pvf.OzmaArea(num) && battle.Members.Any((RaidBattle.Participant p) => Defeated(p.State)))
			{
				HashSet<long> participants = (from p in battle.Members
					where p.State.Loaded && p.Connection.QuestAdventure == p.State && !p.Connection.Disconnected.IsCancellationRequested
					select p.Character).ToHashSet();
				if (run.Complete(battle.Party, num, participants, now) && run.Pvf.IsPrey)
				{
					completed.Add(battle);
				}
			}
		}
	}

	public bool Owns(GameConnectionState c)
	{
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		if ((object)snapshot != null)
		{
			return catalogs.ContainsKey(snapshot.Options.Raid);
		}
		return false;
	}

	private static bool Current(Cn115RaidDirectory.Member m)
	{
		GameConnectionState connection = m.Connection;
		if (connection != null && !connection.Disconnected.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected && connection.Session.AccountId == m.Account && connection.Session.SelectedCharacterId == m.Character)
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

	public async Task HandleAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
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
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length < 13 || !Owns(c))
		{
			return;
		}
		try
		{
			if (OperationGate == null)
			{
				throw new InvalidDataException("Legacy raid requires the dispatch gate");
			}
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			RaidCommandCn115.StartRequest startRequest = null;
			switch (opcode)
			{
			case 658:
				RaidCommandCn115.ParseLegacyStart(array);
				break;
			case 2089:
				startRequest = RaidCommandCn115.ParseStart(array);
				if (startRequest.Action != 1 || startRequest.NativeFlag > 1)
				{
					throw new InvalidDataException("Unmapped legacy vote action");
				}
				break;
			default:
				return;
			}
			Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
			(long, long, ushort, ushort) key = (c.ConnectionId, character, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
			if (receipts.TryGetValue(key, out Receipt value))
			{
				if (value.Raid != snapshot.Key || !((ReadOnlySpan<byte>)value.Body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
				{
					throw new InvalidDataException("Legacy start replay differs");
				}
				await TrySend(c, 1, opcode, new byte[1] { 1 }, ct);
				await ReconcileAsync(c, ct);
				return;
			}
			string id = snapshot.RunId;
			if (id != null)
			{
				if (opcode != 658)
				{
					throw new InvalidDataException("An admitted legacy raid cannot restart a vote");
				}
				SpecialDungeonOwner owner = new SpecialDungeonOwner(account, character);
				string key2 = $"continue:{process}:{c.ConnectionId}:{key.Item4}";
				LegacyRaidRunStore legacyRaidRunStore = runs;
				byte[] bytes = BitConverter.GetBytes(opcode);
				byte[] array2 = array;
				int num = 0;
				byte[] array3 = new byte[bytes.Length + array2.Length];
				ReadOnlySpan<byte> readOnlySpan = new ReadOnlySpan<byte>(bytes);
				readOnlySpan.CopyTo(new Span<byte>(array3).Slice(num, readOnlySpan.Length));
				num += readOnlySpan.Length;
				ReadOnlySpan<byte> readOnlySpan2 = new ReadOnlySpan<byte>(array2);
				readOnlySpan2.CopyTo(new Span<byte>(array3).Slice(num, readOnlySpan2.Length));
				_ = num + readOnlySpan2.Length;
				if ((object)legacyRaidRunStore.Execute(owner, id, key2, array3, Clock.GetUtcNow(), delegate(RaidRun run)
				{
					RaidRun.Member member2 = run.Find(character);
					if ((object)member2 == null || member2.Expired || member2.DisconnectedAt.HasValue || member2.Connection != c.ConnectionId || !run.Continue(character, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Legacy phase cannot continue");
					}
					return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					throw new InvalidDataException("Legacy continuation conflicted");
				}
				receipts.Add(key, new Receipt(snapshot.Key, array));
				await TrySend(c, 1, opcode, new byte[1] { 1 }, ct);
				await Publish(runs.Find(owner, id, Clock.GetUtcNow()), ct);
				return;
			}
			bool isFiendWar = catalogs[snapshot.Options.Raid].IsFiendWar;
			if (isFiendWar != (opcode == 658))
			{
				throw new InvalidDataException("Legacy start command differs from current native sender");
			}
			if (!pending.TryGetValue(snapshot.Key, out Pending value2) || value2.Cancelled)
			{
				if (snapshot.Leader != character)
				{
					throw new InvalidDataException("Legacy leader must request start");
				}
				RaidStartVote raidStartVote = (isFiendWar ? null : new RaidStartVote(snapshot.Revision, snapshot.Leader, Cn115RaidAdmission.Electorate(snapshot), startRequest.NativeMode, Clock.GetUtcNow(), VoteLifetime));
				RaidRun raidRun = admission.Prepare(snapshot, raidStartVote?.Id ?? Guid.NewGuid(), raidStartVote?.Mode ?? 0, Clock.GetUtcNow());
				raidRun.CancelPreparation();
				pending[snapshot.Key] = new Pending(snapshot, raidStartVote, raidRun);
			}
			else
			{
				if (value2.Ready | isFiendWar)
				{
					throw new InvalidDataException("Legacy countdown is already pending");
				}
				value2.Vote.Reconcile(snapshot.Revision, snapshot.Leader, Cn115RaidAdmission.Electorate(snapshot), Clock.GetUtcNow());
				RaidStartVote.Member member = value2.Vote.Members.SingleOrDefault((RaidStartVote.Member m) => m.Account == account && m.Character == character && m.Connection == c.ConnectionId);
				if ((object)member == null || !value2.Vote.Cast(member, startRequest.NativeFlag != 0, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Legacy ballot is stale or unowned");
				}
			}
			receipts.Add(key, new Receipt(snapshot.Key, array));
			await ProcessPending(ct);
			await TrySend(c, 1, opcode, new byte[1] { 1 }, ct);
			Schedule();
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
		}
	}

	private async Task ProcessPending(CancellationToken ct)
	{
		Pending[] array = pending.Values.ToArray();
		foreach (Pending start in array)
		{
			if (start.Committed)
			{
				continue;
			}
			DateTimeOffset now = Clock.GetUtcNow();
			Cn115RaidDirectory.Snapshot current = raids.Find(start.Roster.Key);
			if ((object)current == null || current.Revision != start.Roster.Revision || current.Leader != start.Roster.Leader || current.Members.Any((Cn115RaidDirectory.Member m2) => !Current(m2)) || !Cn115RaidAdmission.Electorate(current).ToHashSet().SetEquals(Cn115RaidAdmission.Electorate(start.Roster)))
			{
				start.Cancelled = true;
			}
			start.Vote?.Reconcile(current?.Revision ?? (-1), current?.Leader ?? 0, ((object)current == null) ? ((IReadOnlyList<RaidStartVote.Member>)Array.Empty<RaidStartVote.Member>()) : ((IReadOnlyList<RaidStartVote.Member>)Cn115RaidAdmission.Electorate(current)), now);
			RaidStartVote vote = start.Vote;
			if (vote != null)
			{
				RaidStartVote.VoteState state = vote.State;
				if (state != RaidStartVote.VoteState.Pending && state != RaidStartVote.VoteState.Approved)
				{
					start.Cancelled = true;
				}
			}
			if (start.Cancelled)
			{
				start.Vote?.Cancel();
				start.Candidate.CancelPreparation();
			}
			RaidStartVote vote2 = start.Vote;
			if (vote2 != null)
			{
				byte[] body = RaidVoteCn115.EncodeStart(vote2.Members.Select((RaidStartVote.Member member) => new RaidVoteCn115.Member(checked((ushort)member.Character), vote2.Ballots.TryGetValue(member.Character, out var value2) ? (value2 ? RaidVoteCn115.Ballot.Agree : RaidVoteCn115.Ballot.Reject) : RaidVoteCn115.Ballot.Waiting)).ToArray(), vote2.State != RaidStartVote.VoteState.Pending, vote2.Mode, 0);
				foreach (Cn115RaidDirectory.Member item in start.Roster.Members.Where(Current))
				{
					GameConnectionState c = item.Connection;
					if (!start.Opened.Contains(c.ConnectionId))
					{
						if (!(await TrySend(c, 0, 2343, body, ct)))
						{
							continue;
						}
						start.Opened.Add(c.ConnectionId);
					}
					if ((!start.Votes.TryGetValue(c.ConnectionId, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body)) && await TrySend(c, 0, 2344, body, ct))
					{
						start.Votes[c.ConnectionId] = body;
					}
				}
			}
			if (start.Cancelled)
			{
				raids.SetLegacyPreparing(start.Roster.Key, start.Roster.Revision, preparing: false);
				foreach (Cn115RaidDirectory.Member m in start.Roster.Members.Where(Current))
				{
					if (start.PreparingState.Remove(m.Connection.ConnectionId) && !(await TrySend(m.Connection, 0, 574, RaidCommandCn115.EncodeState(0, -1), ct)))
					{
						start.PreparingState.Add(m.Connection.ConnectionId);
					}
				}
				continue;
			}
			if (!start.Ready && (start.Vote == null || start.Vote.State == RaidStartVote.VoteState.Approved))
			{
				if (!start.Candidate.Prepare(start.Roster.Leader, now))
				{
					start.Cancelled = true;
					continue;
				}
				start.Ready = true;
				raids.SetLegacyPreparing(start.Roster.Key, start.Roster.Revision, preparing: true);
			}
			if (!start.Ready)
			{
				continue;
			}
			if (preyTravel != null && start.Candidate.Pvf.IsPrey && (object)current != null && current.Members.All((Cn115RaidDirectory.Member member) => Current(member) && start.ShipReady.GetValueOrDefault(member.Character) == member.Connection.ConnectionId && member.Connection.QuestTownId == preyTravel.Town && member.Connection.QuestTownArea == preyTravel.Waiting))
			{
				start.Candidate.CompletePreyPreparation(now);
			}
			foreach (Cn115RaidDirectory.Member item2 in start.Roster.Members.Where(Current))
			{
				GameConnectionState c = item2.Connection;
				if (!start.Countdown.Contains(c.ConnectionId) && await TrySend(c, 0, (ushort)(start.Candidate.Pvf.IsFiendWar ? 1511 : 574), start.Candidate.Pvf.IsFiendWar ? FiendWarCn115.EncodeState(1, 0, success: false) : RaidCommandCn115.EncodeState(1, -1), ct))
				{
					start.PreparingState.Add(c.ConnectionId);
					if (await TrySend(c, 0, 581, Array.Empty<byte>(), ct))
					{
						start.Countdown.Add(c.ConnectionId);
					}
				}
			}
			if (now < start.Candidate.Deadline)
			{
				continue;
			}
			RaidRun raidRun = null;
			try
			{
				GameConnectionState connection = start.Roster.Members.Single((Cn115RaidDirectory.Member member) => member.Character == start.Roster.Leader).Connection;
				RaidRun raidRun2 = admission.Commit(connection, start.Roster, start.Candidate, now);
				start.Committed = true;
				active[raidRun2.Id.ToString("N")] = new SpecialDungeonOwner(connection.Session.AccountId.Value, start.Roster.Leader);
				pending.Remove(start.Roster.Key);
				raidRun = raidRun2;
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
			{
				start.Cancelled = true;
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Unpaid admission cancelled: " + ex.Message);
			}
			if (raidRun != null)
			{
				await Publish(raidRun, ct);
			}
		}
	}

	private async Task<bool> TrySend(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		try
		{
			await Cn115RaidRecruitment.Send(c, category, opcode, body, ct);
			return true;
		}
		catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", $"N/S{opcode} retained for retry: {ex.Message}", c.ConnectionId);
			return false;
		}
	}

	private void Schedule()
	{
		if (OperationGate != null && !stopping.IsCancellationRequested && (pending.Count != 0 || active.Count != 0) && loop == null)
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
				await OperationGate.WaitAsync(stopping.Token);
				try
				{
					await AdvanceAsync(stopping.Token);
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is IOException || ex is OverflowException || ex is DbException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Scheduler retained state: " + ex.Message);
				}
				finally
				{
					OperationGate.Release();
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
	}

	public async Task ReleasePreviousChannelAsync(GameConnectionState c, ushort sequence, byte[] identity, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot snapshot = raids.FindPreviousChannelMembership(c);
		if ((object)snapshot == null)
		{
			return;
		}
		string runId = snapshot.RunId;
		if (runId == null || !catalogs.ContainsKey(snapshot.Options.Raid) || adventure == null)
		{
			return;
		}
		uint? questTownId = c.QuestTownId;
		if (!questTownId.HasValue)
		{
			return;
		}
		uint valueOrDefault = questTownId.GetValueOrDefault();
		if (c.QuestAdventure == null && !c.PendingReturnTownCharacterId.HasValue)
		{
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			RaidTownPosition position = checked(new RaidTownPosition((int)valueOrDefault, (int)c.QuestTownArea, c.QuestTownX, c.QuestTownY));
			if ((object)runs.Execute(owner, runId, $"channel-create:{process}:{c.ConnectionId}:{sequence}", identity, Clock.GetUtcNow(), delegate(RaidRun next)
			{
				if (!next.WithdrawMember(owner.Character, position, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Previous raid has an earned or unavailable result");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Previous raid departure conflicted");
			}
			RaidRun raidRun = SaveDepartures(runs.Find(owner, runId, Clock.GetUtcNow()));
			RaidRun.Departure? valueOrDefault2 = raidRun.Departures.GetValueOrDefault(owner.Character);
			if ((object)valueOrDefault2 == null || !valueOrDefault2.Saved)
			{
				throw new InvalidDataException("Previous raid departure location is pending");
			}
			ReconcileRooms(raidRun);
			raids.SynchronizeRun(raidRun);
			await Publish(raidRun, ct);
			log.Write(ProtocolLogLevel.Info, "LEGACY-RAID", "Previous channel membership withdrawn before C656", c.ConnectionId);
		}
	}

	public async Task<bool> HandleLeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct, ushort opcode = 657)
	{
		long? accountId = c.Session.AccountId;
		if (accountId.HasValue)
		{
			long valueOrDefault = accountId.GetValueOrDefault();
			accountId = c.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long character = accountId.GetValueOrDefault();
				byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length == opcode switch
				{
					36 => 45, 
					72 => 29, 
					_ => 21, 
				})
				{
					(long, long, ushort, ushort) key = (c.ConnectionId, character, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
					bool flag = departures.TryGetValue(key, out LeaveDelivery pending);
					if (!flag && (!Owns(c) || raids.Find(c)?.RunId == null))
					{
						return false;
					}
					try
					{
						byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
						bool flag2 = opcode == 657 && RaidCommandCn115.ParseLeave(array) != character;
						if (!flag2)
						{
							bool flag3 = opcode == 72;
							if (flag3)
							{
								byte b = array[0];
								bool flag4 = (uint)(b - 1) <= 1u;
								flag3 = !flag4 || array[1] != 2 || array[2] != 1;
							}
							flag2 = flag3;
						}
						if (flag2 || (opcode != 657 && c.QuestAdventure != null) || c.PendingReturnTownCharacterId.HasValue || c.Disconnected.IsCancellationRequested || adventure == null || exitPosition == null)
						{
							return true;
						}
						if (flag)
						{
							if (!((ReadOnlySpan<byte>)pending.Identity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
							{
								throw new InvalidDataException("Legacy departure replay differs");
							}
							Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
							if ((object)snapshot != null && snapshot.RunId != pending.Run)
							{
								return true;
							}
							pending.Delivered = false;
						}
						else
						{
							string runId = raids.Find(c).RunId;
							RaidRun raidRun = OwnedRun(c, runId);
							ResultDelivery resultDelivery = ResultFor(raidRun, c);
							flag2 = opcode != 657;
							if (flag2)
							{
								ushort num = opcode;
								bool flag3 = ((num == 36 || num == 72) ? true : false);
								bool flag4 = flag3;
								if (flag4)
								{
									PvfRaidKind kind = raidRun.Pvf.Kind;
									bool flag5 = (((uint)kind <= 1u || kind == PvfRaidKind.FiendWar) ? true : false);
									flag4 = flag5;
								}
								flag2 = !flag4;
							}
							if (flag2 && (!raidRun.Pvf.IsPrey || opcode != 36))
							{
								return false;
							}
							flag2 = opcode == 36;
							if (flag2)
							{
								PvfRaidKind kind = raidRun.Pvf.Kind;
								bool flag4 = (uint)kind <= 1u;
								flag2 = flag4;
							}
							if (flag2 && !resultDelivery.Waiting)
							{
								return true;
							}
							flag2 = opcode == 657;
							if (flag2)
							{
								RaidRun.Status state = raidRun.State;
								bool flag4 = (((uint)(state - 1) <= 1u || state == RaidRun.Status.Intermission) ? true : false);
								flag2 = flag4;
							}
							bool withdrawal = flag2;
							if (!withdrawal && raidRun.Pvf.IsPrey && raidRun.State != RaidRun.Status.Failed && !resultDelivery.Waiting)
							{
								return true;
							}
							if (!withdrawal && (c.QuestAdventure != null || ((raidRun.State == RaidRun.Status.Failed) ? (!resultDelivery.Waiting) : (!resultDelivery.Cards || raidRun.PhaseIndex != raidRun.Rules.Phases.Length - 1))))
							{
								return true;
							}
							SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(valueOrDefault, character);
							RaidTownPosition position = exitPosition(raidRun.Pvf);
							byte direction = 0;
							if (opcode == 36)
							{
								flag2 = !Cn115TownMovementRequests.TryParseSetUserArea(array, out var request) || request.TownId != position.TownId;
								if (!flag2)
								{
									uint areaId = request.AreaId;
									bool flag4 = areaId <= 1;
									flag2 = !flag4;
								}
								if (flag2 || !adventure.CanMoveLegacyTown(c, request))
								{
									return true;
								}
								position = checked(new RaidTownPosition((int)request.TownId, (int)request.AreaId, request.X, request.Y));
								direction = request.Direction;
							}
							if (opcode == 72 && array[0] == 2)
							{
								await adventure.AcknowledgeLegionResult(c, 2, 2, ct);
								return true;
							}
							string key2 = $"leave:{process}:{c.ConnectionId}:{opcode}:{key.Item4}";
							if ((object)runs.Execute(specialDungeonOwner, runId, key2, array, Clock.GetUtcNow(), delegate(RaidRun next)
							{
								if (!(withdrawal ? next.WithdrawMember(character, position, Clock.GetUtcNow()) : next.DetachCompletedMember(character, position)))
								{
									throw new InvalidDataException("Legacy result cannot leave");
								}
								return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
							}) == null)
							{
								return true;
							}
							pending = new LeaveDelivery(c, specialDungeonOwner, runId, raidRun.Key, array, position)
							{
								Opcode = opcode,
								Direction = direction
							};
							departures.Add(key, pending);
							raidRun = SaveDepartures(runs.Find(specialDungeonOwner, runId, Clock.GetUtcNow()));
							townDeliveries.Remove(c.ConnectionId);
							ReconcileRooms(raidRun);
							raids.SynchronizeRun(raidRun);
						}
						await RetryDepartures(ct);
						if (active.TryGetValue(pending.Run, out SpecialDungeonOwner value))
						{
							await Publish(runs.Find(value, pending.Run, Clock.GetUtcNow()), ct);
						}
					}
					catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
					{
						log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "C657 rejected: " + ex.Message, c.ConnectionId);
					}
					return true;
				}
			}
		}
		return false;
	}

	private RaidRun SaveDepartures(RaidRun run)
	{
		if (adventure == null || run.Departures.Values.All((RaidRun.Departure d) => d.Saved))
		{
			return run;
		}
		string id = run.Id.ToString("N");
		foreach (KeyValuePair<long, RaidRun.Departure> item in run.Departures.Where<KeyValuePair<long, RaidRun.Departure>>((KeyValuePair<long, RaidRun.Departure> p) => !p.Value.Saved))
		{
			RaidRun.Member member = run.Find(item.Key);
			SpecialDungeonOwner owner = new SpecialDungeonOwner(member.Account, member.Character);
			adventure.SaveLegacyDeparture(owner.Account, owner.Character, item.Value.Position);
			if ((object)runs.Execute(owner, id, $"leave-position:{owner.Character}", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(RaidRun next)
			{
				if (!next.SaveDeparture(owner.Character))
				{
					throw new InvalidDataException("Legacy departure changed");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Legacy departure location conflicted");
			}
		}
		RaidRun.Member member2 = run.Members.First();
		return runs.Find(new SpecialDungeonOwner(member2.Account, member2.Character), id, Clock.GetUtcNow());
	}

	private async Task RetryDepartures(CancellationToken ct)
	{
		if (adventure == null)
		{
			return;
		}
		KeyValuePair<(long Connection, long Character, ushort Opcode, ushort Sequence), LeaveDelivery>[] array = departures.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<(long, long, ushort, ushort), LeaveDelivery> keyValuePair = array[i];
			LeaveDelivery pending = keyValuePair.Value;
			GameConnectionState c = pending.Connection;
			if (c.Disconnected.IsCancellationRequested || c.Session.AccountId != pending.Owner.Account || c.Session.SelectedCharacterId != pending.Owner.Character)
			{
				departures.Remove(keyValuePair.Key);
			}
			else
			{
				if (pending.Delivered)
				{
					continue;
				}
				Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
				if ((object)snapshot != null && snapshot.RunId != pending.Run)
				{
					continue;
				}
				if (c.QuestAdventure != null)
				{
					await RetryRooms(ct, pending.Run);
				}
				if (c.QuestAdventure != null)
				{
					continue;
				}
				RaidRun? raidRun = runs.Find(pending.Owner, pending.Run, Clock.GetUtcNow());
				if (raidRun == null || raidRun.Departures.GetValueOrDefault(pending.Owner.Character)?.Saved != true)
				{
					continue;
				}
				bool flag = !(await TrySend(c, 0, 9, PartyCn115.EncodeDisband((ushort)pending.Key, c.Cn115ServerNo, c.Cn115ChannelNo), ct));
				if (!flag)
				{
					flag = !(await TrySend(c, 0, 578, RaidCommandCn115.Remove(pending.Key), ct));
				}
				if (flag)
				{
					continue;
				}
				try
				{
					RaidTownPosition p = pending.Position;
					await Cn115TownQuestRefresh.RestoreUserStateAsync(c, pending.Owner.Character, ct);
					await adventure.MoveLegacyTownAsync(c, checked(new Cn115TownAreaRequest((uint)p.TownId, (uint)p.AreaId, (ushort)p.X, (ushort)p.Y, pending.Direction, Array.Empty<byte>())), ct);
					if (pending.Opcode == 72)
					{
						await adventure.AcknowledgeLegionResult(c, 1, 2, ct);
						pending.Delivered = true;
						continue;
					}
					flag = pending.Opcode == 36;
					if (!flag)
					{
						flag = await TrySend(c, 1, 657, RaidCommandCn115.LeaveResponse(0), ct);
					}
					if (flag)
					{
						pending.Delivered = true;
					}
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Result departure retained: " + ex.Message, c.ConnectionId);
				}
			}
		}
	}

	private Task CloseDeparted(RaidRun run, CancellationToken ct)
	{
		bool flag = run.State == RaidRun.Status.Failed && run.Members.All(delegate(RaidRun.Member m)
		{
			RaidRun.Departure valueOrDefault = run.Departures.GetValueOrDefault(m.Character);
			return (object)valueOrDefault != null && valueOrDefault.Withdrawn && valueOrDefault.Saved;
		});
		if ((!flag && run.State != RaidRun.Status.Succeeded) || (!flag && run.Pvf.HasAuction(run.Rules.Mode, run.Chaos)) || !run.Members.All((RaidRun.Member m) => m.Expired || (run.Departures.GetValueOrDefault(m.Character)?.Saved ?? false)))
		{
			return Task.CompletedTask;
		}
		RaidRun.Member member = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		string id = run.Id.ToString("N");
		if ((object)runs.Execute(actor, id, "result-departed", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(RaidRun next)
		{
			if (!next.Close())
			{
				throw new InvalidDataException("Legacy result still owns members");
			}
			return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null)
		{
			raids.ReturnToRecruitment(runs.Find(actor, id, Clock.GetUtcNow()));
			active.Remove(id);
			(string, long, int, DateTimeOffset?)[] array = results.Keys.Where<(string, long, int, DateTimeOffset?)>(((string Run, long Connection, int Phase, DateTimeOffset? Started) k) => k.Run == id).ToArray();
			foreach ((string, long, int, DateTimeOffset?) key in array)
			{
				results.Remove(key);
			}
			(string, long)[] array2 = deliveries.Keys.Where<(string, long)>(((string Run, long Connection) k) => k.Run == id).ToArray();
			foreach ((string, long) key2 in array2)
			{
				deliveries.Remove(key2);
			}
		}
		return Task.CompletedTask;
	}

	private async Task ReturnFiendResultToBase(RaidRun run, GameConnectionState c, long character, CancellationToken ct)
	{
		if (!run.Pvf.IsFiendWar || !run.HasResult || c.QuestAdventure != null || !c.QuestTownId.HasValue)
		{
			return;
		}
		FiendWarRules.Variant variant = run.Pvf.FiendWarVariant(run.IsSolo);
		if (c.QuestTownId == variant.Town && c.QuestTownArea == variant.WaitingArea)
		{
			await RetryTowns(ct);
			return;
		}
		(uint?, uint, ushort, ushort) valueTuple = (c.QuestTownId, c.QuestTownArea, c.QuestTownX, c.QuestTownY);
		RestoreFiendWarTown(run, c, character);
		uint? item = valueTuple.Item1;
		uint item2 = valueTuple.Item2;
		ushort item3 = valueTuple.Item3;
		ushort item4 = valueTuple.Item4;
		uint? questTownId = c.QuestTownId;
		uint questTownArea = c.QuestTownArea;
		ushort questTownX = c.QuestTownX;
		ushort questTownY = c.QuestTownY;
		if (item != questTownId || item2 != questTownArea || item3 != questTownX || item4 != questTownY)
		{
			townDeliveries[c.ConnectionId] = new TownDelivery(c, c.Session.AccountId.Value, character, new Cn115TownAreaRequest(c.QuestTownId.Value, c.QuestTownArea, c.QuestTownX, c.QuestTownY, 0, Array.Empty<byte>()));
		}
		await RetryTowns(ct);
	}

	private async Task<RaidRun> CompleteFiendDeaths(RaidRun run, CancellationToken ct)
	{
		if (!run.Pvf.IsFiendWar || run.IsSolo)
		{
			return run;
		}
		string id = run.Id.ToString("N");
		RaidRun.Member member = run.Members.First();
		Room[] array = (from p in rooms
			where p.Key.Run == id
			select p.Value).ToArray();
		foreach (Room room in array)
		{
			(int Room, int Layer, int Generation, ushort Actor, long Groggy)[] array2 = room.FiendDeaths.ToArray();
			for (int num2 = 0; num2 < array2.Length; num2++)
			{
				(int Room, int Layer, int Generation, ushort Actor, long Groggy) death = array2[num2];
				RaidRun raidRun = run;
				int num3 = checked((int)room.Battle.Profile.Id);
				if (raidRun.State != RaidRun.Status.Fighting || raidRun.Phase.FiendWarGroggyStarted != death.Groggy || !raidRun.Phase.FiendWarBossInDamagePhase(num3) || raidRun.Battles.GetValueOrDefault(room.Battle.Party) != num3)
				{
					room.FiendDeaths.Remove(death);
				}
				else
				{
					if (!raidRun.Phase.FiendWarBossCompletionReady(num3))
					{
						continue;
					}
					RaidBattle.Participant reporter = room.Battle.Members.FirstOrDefault((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && p.State.Loaded && !p.Connection.Disconnected.IsCancellationRequested && p.State.Room == death.Room && p.State.Layer == death.Layer && p.State.RoomGeneration == death.Generation);
					if (reporter != null)
					{
						await MonsterDied(reporter.Connection, raidRun, room, reporter.State, death.Actor, ct);
						run = runs.Find(new SpecialDungeonOwner(member.Account, member.Character), id, Clock.GetUtcNow());
						if (reporter.State.Dead.Contains(death.Actor))
						{
							room.FiendDeaths.Remove(death);
						}
					}
				}
			}
		}
		return run;
	}

	private async Task<bool> HandleFiendBattleReturn(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Owns(c))
		{
			string id = raids.Find(c)?.RunId;
			if (id != null)
			{
				byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && !c.Disconnected.IsCancellationRequested && adventure != null)
				{
					try
					{
						RaidRun run = OwnedRun(c, id);
						if (!run.Pvf.IsFiendWar || run.State != RaidRun.Status.Fighting)
						{
							return false;
						}
						if (frame.Length != 29)
						{
							return true;
						}
						byte[] body = Cn115PacketCipher.Transform(cn115KeyMaterial, 72, frame.Span.Slice(13), encrypt: false);
						byte b = body[0];
						bool flag = (uint)(b - 1) <= 1u;
						if (!flag || body[1] != 2 || body[2] != 1)
						{
							return true;
						}
						SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
						await Advance(id, owner, ct);
						run = OwnedRun(c, id);
						if (run.State != RaidRun.Status.Fighting)
						{
							return false;
						}
						if (run.Battles.ContainsKey(run.Find(owner.Character).Party))
						{
							return true;
						}
						await adventure.AcknowledgeLegionResult(c, body[0], body[1], ct);
						if (body[0] == 2)
						{
							return true;
						}
						await RetryRooms(ct);
						await RetryTowns(ct);
						if (c.QuestAdventure == null)
						{
							RestoreFiendWarTown(run, c, owner.Character);
							await Cn115TownQuestRefresh.RestoreUserStateAsync(c, owner.Character, ct);
							await adventure.MoveLegacyTownAsync(c, new Cn115TownAreaRequest(c.QuestTownId.Value, c.QuestTownArea, c.QuestTownX, c.QuestTownY, 0, Array.Empty<byte>()), ct);
						}
						return true;
					}
					catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is IOException || ex is DbException) ? 1 : 0) != 0)
					{
						log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Fiend C72 return retained: " + ex.Message, c.ConnectionId);
						return true;
					}
				}
			}
		}
		return false;
	}

	private async Task<bool> HandleFiendSignal(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		if ((object)snapshot == null || !catalogs.TryGetValue(snapshot.Options.Raid, out PvfRaidCatalog value) || !value.IsFiendWar)
		{
			return false;
		}
		if (frame.Length == 21)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && c.Session.SelectedCharacterId == snapshot.Leader && snapshot.Members.Any((Cn115RaidDirectory.Member m) => m.Connection == c && Current(m)))
			{
				byte[] body = Cn115PacketCipher.Transform(cn115KeyMaterial, 1562, frame.Span.Slice(13), encrypt: false);
				if (body[0] > 2)
				{
					return true;
				}
				(long, long, ushort, ushort) key = (c.ConnectionId, snapshot.Leader, 1562, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
				if (receipts.TryGetValue(key, out Receipt value2))
				{
					if (value2.Raid == snapshot.Key && ((ReadOnlySpan<byte>)value2.Body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
					{
						await TrySend(c, 1, 1562, new byte[1] { 1 }, ct);
					}
					return true;
				}
				DateTimeOffset utcNow = Clock.GetUtcNow();
				if (fiendSignalTimes.TryGetValue(snapshot.Key, out var value3) && utcNow < value3.AddSeconds(3.0))
				{
					return true;
				}
				fiendSignalTimes[snapshot.Key] = utcNow;
				receipts.Add(key, new Receipt(snapshot.Key, body));
				foreach (Cn115RaidDirectory.Member item in snapshot.Members.Where(Current))
				{
					await TrySend(item.Connection, 0, 1542, new byte[1] { body[0] }, ct);
				}
				await TrySend(c, 1, 1562, new byte[1] { 1 }, ct);
				return true;
			}
		}
		return true;
	}

	public bool AllowsShop(GameConnectionState c, uint npc, PvfNpcShopCatalog? shops = null)
	{
		if (shops != null && shops.IsPreyMerchant(npc))
		{
			return AllowsPreyShop(c);
		}
		PvfRaidCatalog pvfRaidCatalog = catalogs.Values.SingleOrDefault((PvfRaidCatalog r) => r.IsFiendWar);
		if (pvfRaidCatalog == null || npc != pvfRaidCatalog.FiendWarMerchantNpc)
		{
			return true;
		}
		if (!c.Disconnected.IsCancellationRequested)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					string text = raids.Find(c)?.RunId;
					if (text != null && c.QuestAdventure == null && !c.QuestDungeonMenu)
					{
						RaidRun raidRun = runs.Find(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), text, Clock.GetUtcNow());
						if (raidRun != null && raidRun.Paid && !raidRun.IsSolo && raidRun.State == RaidRun.Status.Fighting && raidRun.Pvf.IsFiendWar)
						{
							RaidRun.Member member = raidRun.Find(valueOrDefault2);
							if ((object)member != null && !member.Expired && !member.DisconnectedAt.HasValue && member.Connection == c.ConnectionId && c.QuestTownId == pvfRaidCatalog.FiendWarVariant(guide: false).Town && c.QuestTownArea == raidRun.FiendWarAreaFor(member.Party) && !raidRun.Battles.ContainsKey(member.Party))
							{
								return raidRun.Phase.FiendWarMerchantAvailable(checked((int)c.QuestTownArea), Clock.GetUtcNow());
							}
						}
						return false;
					}
				}
			}
		}
		return false;
	}

	private async Task PublishFiendWar(RaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		RaidPhase phase = run.Phase;
		if (phase == null)
		{
			return;
		}
		FiendBoardDelivery old = sent.FiendBoard ?? (sent.FiendBoard = new FiendBoardDelivery());
		DateTimeOffset now = Clock.GetUtcNow();
		bool visible = run.IsSolo || phase.Symbol("radar state") != 0;
		checked
		{
			FiendWarCn115.User[] users = (from m in run.Members
				where !m.Expired && !run.Released.Contains(m.Character)
				select new FiendWarCn115.User(1u, (byte)run.FiendWarAreaFor(m.Party), (uint)m.Character, (m.RetryAfter > now) ? ((uint)m.RetryAfter.ToUnixTimeSeconds()) : 0u)).ToArray();
			FiendWarCn115.Monster[] monsters = (from a in phase.FiendWarAreas.Values
				where a.Monster > 0
				select new FiendWarCn115.Monster((byte)a.Id, (uint)a.Id, unchecked((byte)(visible ? checked((byte)a.Monster) : 0)), 1u)).ToArray();
			FiendWarCn115.Enemy[] enemies = (from a in phase.FiendWarAreas.Values
				where a.Enemy > 0
				select new FiendWarCn115.Enemy((byte)a.Id, (uint)a.Id, unchecked((byte)(visible ? checked((byte)a.Enemy) : 0)), 1u, projection.FiendEnemyNativeValue)).Concat(from a in phase.FiendWarAreas.Values
				where phase.FiendWarObjective(a.Id) > 0
				select new FiendWarCn115.Enemy((byte)a.Id, (uint)(128 + a.Id), unchecked((byte)(visible ? checked((byte)phase.FiendWarObjective(a.Id)) : 0)), 1u, projection.FiendEnemyNativeValue)).ToArray();
			if (!old.Users.SequenceEqual(users))
			{
				FiendWarCn115.User[] rows = (from u in old.Users.Except(users)
					select u with
					{
						Operation = 2u
					}).Concat(users.Except(old.Users)).ToArray();
				if (!(await TrySend(c, 0, 1513, FiendWarCn115.EncodeUsers(rows), ct)))
				{
					return;
				}
				old.Users = users;
			}
			if (!old.Initialized || !old.Monsters.SequenceEqual(monsters))
			{
				FiendWarCn115.Monster[] rows2 = (from m in old.Monsters.Except(monsters)
					select m with
					{
						Operation = 2u
					}).Concat(monsters.Except(old.Monsters)).ToArray();
				if (!(await TrySend(c, 0, 1514, FiendWarCn115.EncodeMonsters(rows2), ct)))
				{
					return;
				}
				old.Monsters = monsters;
			}
			if (!old.Initialized || !old.Enemies.SequenceEqual(enemies))
			{
				FiendWarCn115.Enemy[] rows3 = (from e in old.Enemies.Except(enemies)
					select e with
					{
						Operation = 2u
					}).Concat(enemies.Except(old.Enemies)).ToArray();
				if (!(await TrySend(c, 0, 1515, FiendWarCn115.EncodeEnemies(rows3), ct)))
				{
					return;
				}
				old.Enemies = enemies;
			}
			List<FiendWarCn115.Timer> timers = new List<FiendWarCn115.Timer>();
			if (run.State == RaidRun.Status.Fighting)
			{
				foreach (RaidPhase.TimerView item in phase.Timers.Where((RaidPhase.TimerView t) => t.DueMilliseconds > now.ToUnixTimeMilliseconds()))
				{
					byte? b = item.Kind switch
					{
						1000 => 0, 
						1001 => (byte)10, 
						1002 => (byte)1, 
						1003 => (byte)4, 
						1004 => (byte)5, 
						1005 => (byte)6, 
						1006 => (byte)2, 
						1007 => (byte)3, 
						1008 => (byte)7, 
						1009 => (byte)8, 
						1010 => (byte)9, 
						_ => null, 
					};
					if (b.HasValue)
					{
						byte valueOrDefault = b.GetValueOrDefault();
						timers.Add(new FiendWarCn115.Timer((byte)item.Key, valueOrDefault, (uint)unchecked(item.DueMilliseconds / 1000), (uint)Math.Ceiling((double)(item.DueMilliseconds - now.ToUnixTimeMilliseconds()) / 1000.0)));
					}
				}
				foreach (var (party, dateTimeOffset2) in run.BattleDeadlines.Where((KeyValuePair<byte, DateTimeOffset> p) => p.Value > now))
				{
					timers.Add(new FiendWarCn115.Timer((byte)run.FiendWarAreaFor(party), 12, (uint)dateTimeOffset2.ToUnixTimeSeconds(), (uint)Math.Ceiling((dateTimeOffset2 - now).TotalSeconds)));
				}
			}
			FiendWarCn115.Timer[] array = (from t in old.Timers
				where !timers.Any((FiendWarCn115.Timer n) => n.Area == t.Area && n.Kind == t.Kind)
				select t with
				{
					End = 0u,
					Remaining = 0u
				}).Concat(timers.Where((FiendWarCn115.Timer t) => !old.Timers.Any((FiendWarCn115.Timer p) => p.Area == t.Area && p.Kind == t.Kind && p.End == t.End))).ToArray();
			bool flag = array.Length != 0;
			if (flag)
			{
				flag = !(await TrySend(c, 0, 1516, FiendWarCn115.EncodeTimers(array), ct));
			}
			if (flag)
			{
				return;
			}
			old.Timers = timers.ToArray();
			RaidPhase.Effect[] warnings = ((run.State == RaidRun.Status.Fighting) ? phase.FiendWarWarnings : Array.Empty<RaidPhase.Effect>());
			(byte, byte)[] array2 = (from w in warnings.Except(old.Warnings)
				select ((byte)w.Dungeon, FiendWarningNativeValue: projection.FiendWarningNativeValue)).ToArray();
			flag = array2.Length != 0;
			if (flag)
			{
				flag = !(await TrySend(c, 0, 1512, FiendWarCn115.EncodeWarnings(array2), ct));
			}
			if (flag)
			{
				return;
			}
			old.Warnings = warnings;
			(int Id, int Value)[] symbols = (from s in phase.Symbols
				where run.Pvf.Symbols.ContainsKey(s.Key)
				select (Id: run.Pvf.Symbols[s.Key], Value: s.Value) into s
				orderby s.Id
				select s).ToArray();
			foreach ((int, int)[] item2 in symbols.Except(old.Symbols).Chunk(255))
			{
				if (!(await TrySend(c, 0, 1518, FiendWarCn115.EncodeSymbols(item2), ct)))
				{
					return;
				}
			}
			old.Symbols = symbols;
			RaidPhase.MerchantVisit merchant = ((run.State == RaidRun.Status.Fighting) ? phase.FiendWarMerchant : null);
			if (!old.Initialized || old.Merchant != merchant)
			{
				if (!(await TrySend(c, 0, 1517, FiendWarCn115.EncodeMerchant((byte)(merchant?.Area ?? 0), (uint)Math.Max(0.0, Math.Ceiling((double)((merchant?.UntilMilliseconds ?? now.ToUnixTimeMilliseconds()) - now.ToUnixTimeMilliseconds()) / 1000.0))), ct)))
				{
					return;
				}
				old.Merchant = merchant;
			}
			old.Initialized = true;
		}
	}

	private async Task ReportFiendBoss(GameConnectionState c, RaidRun run, Room room, QuestAdventureState state, byte[] body, ushort sequence, CancellationToken ct)
	{
		if (!run.Pvf.IsFiendWar || run.IsSolo || state.CurrentRoom.Map.MapId != state.Profile.ClearMap || run.PartyLeader(room.Battle.Party) != c.Session.SelectedCharacterId)
		{
			return;
		}
		FiendWarCn115.BossReport report = FiendWarCn115.ParseBoss(body);
		int dungeon = checked((int)state.Profile.Id);
		PvfRaidCatalog.FiendWarBossController controller = run.Pvf.FiendWarBossControllers.SingleOrDefault((PvfRaidCatalog.FiendWarBossController b) => state.CurrentRoom.Map.Records.Any((byte[] r) => Monster(r) == b.Monster));
		if ((object)controller != null)
		{
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			string key = $"fiend-boss:{process}:{state.RunId}:{state.RoomGeneration}:{c.ConnectionId}:{sequence}";
			if ((object)runs.Execute(owner, room.Battle.RunId, key, body, Clock.GetUtcNow(), delegate(RaidRun next)
			{
				if (!next.Phase.ReportFiendWarBoss(dungeon, room.Battle.Party, report.Kind, report.Value, controller.GroggyMilliseconds))
				{
					throw new InvalidDataException("Fiend War report does not match the owned boss state");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null)
			{
				await TrySend(c, 1, 1546, new byte[1] { 1 }, ct);
				await Advance(room.Battle.RunId, owner, ct);
			}
		}
	}

	public SpecialDungeonCheckpoint? PreparePotion(GameConnectionState c, uint item, PvfConsumableRules.Rule? rule, PvfDungeonPotionCatalog? limits = null, bool clientStatPotion = false)
	{
		QuestAdventureState state = c.QuestAdventure ?? throw new InvalidDataException("Legacy potion has no room");
		RaidRun run = OwnedScene(c, state);
		long actor = c.Session.SelectedCharacterId.Value;
		checked
		{
			if (!state.Settled && !state.DeferredLayerMove)
			{
				DungeonCharacterLife life = state.Life;
				if (((object)life == null || !life.Dead) && !run.OzmaInner.ContainsKey(actor) && (object)rule != null && rule.Item == item && !(rule.Type != "[waste]"))
				{
					if (rule.Dungeons.Length != 0 && !rule.Dungeons.Contains((int)state.Profile.Id))
					{
						throw new InvalidDataException("Legacy recovery item does not support this dungeon");
					}
					if ((object)rule.Sanity == null)
					{
						if (limits == null)
						{
							limits = PotionRules;
						}
						if (limits != null && ((object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || clientStatPotion))
						{
							PvfConsumableRules.Recovery hp = rule.Hp;
							if ((object)hp == null || hp.Target == "myself")
							{
								hp = rule.Mp;
								if ((object)hp == null || hp.Target == "myself")
								{
									PvfConsumableRules.StatusRecovery cure = rule.Cure;
									if ((object)cure == null || cure.Target == "myself")
									{
										if (limits.Items.Contains(item) && limits.Raids.GetValueOrDefault(run.RaidType) > 0)
										{
											throw new InvalidDataException("Legacy recovery acquired an unsupported raid quota");
										}
										int maximum = (limits.Items.Contains(item) ? limits.Dungeons.GetValueOrDefault((int)state.Profile.Id) : 0);
										return runs.PrepareBattleUse(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), state.Raid.RunId, Clock.GetUtcNow(), (RaidRun next) => next.UseDungeonPotion(actor, c.ConnectionId, (int)state.Profile.Id, GroundEncounter(state), maximum));
									}
								}
							}
						}
						throw new InvalidDataException("Legacy recovery rules are unavailable");
					}
					if (run.Pvf.IsOzma)
					{
						PvfConsumableRules.Recovery sanity = rule.Sanity;
						if ((object)sanity != null && !sanity.Percent && sanity.Target == "myself" && sanity.Amount > 0 && rule.CooldownMilliseconds > 0 && rule.Dungeons.Length != 0 && !rule.Dungeons.Any((int d) => !run.Pvf.Supports(d)) && rule.Dungeons.Contains((int)state.Profile.Id))
						{
							return runs.PrepareBattleUse(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), state.Raid.RunId, Clock.GetUtcNow(), (RaidRun next) => next.Find(actor)?.Connection == c.ConnectionId && next.Sanity.UsePotion(actor, sanity.Amount, rule.CooldownMilliseconds, Clock.GetUtcNow()));
						}
					}
					throw new InvalidDataException("Unverified legacy potion effect or limit");
				}
			}
			throw new InvalidDataException("Legacy room is not ready for recovery");
		}
	}

	public async Task NotifyPotionAsync(GameConnectionState c, CancellationToken ct)
	{
		RaidBattle raidBattle = c.QuestAdventure?.Raid;
		if (raidBattle != null)
		{
			await Publish(OwnedRun(c, raidBattle.RunId), ct);
		}
	}

	private async Task PublishDungeonPotions(RaidRun run, GameConnectionState c, CancellationToken ct)
	{
		if (PotionRules == null || run.State != RaidRun.Status.Fighting)
		{
			return;
		}
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure == null)
		{
			return;
		}
		RaidBattle raid = questAdventure.Raid;
		if (raid == null || !questAdventure.Loaded || run.Battles.GetValueOrDefault(raid.Party) != questAdventure.Profile.Id)
		{
			return;
		}
		long? selectedCharacterId = c.Session.SelectedCharacterId;
		if (!selectedCharacterId.HasValue)
		{
			return;
		}
		long valueOrDefault = selectedCharacterId.GetValueOrDefault();
		int valueOrDefault2 = PotionRules.Dungeons.GetValueOrDefault(checked((int)questAdventure.Profile.Id));
		(string, long actor, long ConnectionId) key = (GroundEncounter(questAdventure), actor: valueOrDefault, ConnectionId: c.ConnectionId);
		if (valueOrDefault2 > 0 && !potionViews.Contains(key))
		{
			byte[] array = new byte[4];
			BinaryPrimitives.WriteInt32LittleEndian(array, run.DungeonPotionsRemaining(valueOrDefault, key.Item1, valueOrDefault2));
			if (await TrySend(c, 0, 1584, array, ct))
			{
				potionViews.Add(key);
			}
		}
	}

	private RaidRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		RaidBattle raidBattle = state.Raid ?? throw new InvalidDataException("Missing legacy room");
		RaidRun raidRun = OwnedRun(c, raidBattle.RunId);
		if (raidRun.State != RaidRun.Status.Fighting || c.QuestAdventure != state || !state.Loaded || state.Clear || raidRun.Battles.GetValueOrDefault(raidBattle.Party) != state.Profile.Id || !raidBattle.Members.Any((RaidBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Legacy life belongs to an inactive room");
		}
		return raidRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		OwnedScene(c, state);
		if (death.Character != c.Session.SelectedCharacterId)
		{
			throw new InvalidDataException("Legacy death owner differs");
		}
		string key = $"death:{state.RunId}:{death.Character}:{death.Generation}";
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, death.Character), state.Raid.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), delegate(RaidRun next)
		{
			next.Deaths.Add(death.Character);
			return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Legacy death checkpoint conflicted");
		}
	}

	public bool UsesPreyBattleCoins(GameConnectionState c, QuestAdventureState state)
	{
		return OwnedScene(c, state).Pvf.IsPrey;
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		OwnedScene(c, state);
		if (death.Character != c.Session.SelectedCharacterId)
		{
			throw new InvalidDataException("Legacy revive owner differs");
		}
		return runs.PrepareBattleUse(new SpecialDungeonOwner(c.Session.AccountId.Value, death.Character), state.Raid.RunId, Clock.GetUtcNow(), delegate(RaidRun next)
		{
			if (!next.CanRevive(death.Character, checked((int)state.Profile.Id), Clock.GetUtcNow()))
			{
				return false;
			}
			next.CommitRevive(death.Character);
			return true;
		});
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		OwnedScene(c, state);
		foreach (RaidBattle.Participant item in state.Raid.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && p.State.Layer == state.Layer && p.State.Loaded && p.Connection.QuestAdventure == p.State))
		{
			await TrySend(item.Connection, 0, 32, CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y), ct);
		}
	}

	public void Recover()
	{
		foreach (int key in catalogs.Keys)
		{
			RaidRun[] array = runs.RecoverOpen(key, Clock.GetUtcNow());
			foreach (RaidRun raidRun in array)
			{
				if ((object)raidRun.Recruitment != null)
				{
					raids.RestoreRun(raidRun);
					RaidRun.Member member = raidRun.Members.First();
					active[raidRun.Id.ToString("N")] = new SpecialDungeonOwner(member.Account, member.Character);
				}
			}
		}
		Schedule();
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		await RetryDepartures(ct);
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
							if (id != null && active.ContainsKey(id) && snapshot.Server == c.Cn115ServerNo && snapshot.Channel == c.Cn115ChannelNo)
							{
								SpecialDungeonOwner owner = new SpecialDungeonOwner(account, character);
								RaidRun raidRun = runs.Find(owner, id, now);
								RaidRun.Member member = raidRun?.Find(character);
								if ((object)member != null && !member.Expired && (member.Connection == c.ConnectionId || member.DisconnectedAt.HasValue))
								{
									if (member.DisconnectedAt.HasValue)
									{
										string text = $"reconnect:{process}:{c.ConnectionId}:{character}";
										if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(RaidRun next)
										{
											if (!next.Reconnect(account, character, c.ConnectionId, now))
											{
												throw new InvalidDataException("Legacy reconnect expired");
											}
											return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
										}) == null)
										{
											return;
										}
										raidRun = runs.Find(owner, id, now);
									}
									if (raids.Find(c)?.RunId != id)
									{
										raids.AttachRun(c, id);
									}
									if (rooms.TryGetValue((id, member.Party), out Room value) && value.Battle.Members.Any((RaidBattle.Participant p) => p.Character == character && p.Connection != c))
									{
										Cn115QuestAdventure.RebindRaid(value.Battle, c);
									}
									else if (c.QuestAdventure == null && raidRun.Pvf.IsFiendWar && (member.DisconnectedAt.HasValue || c.QuestTownId != raidRun.Pvf.FiendWarVariant(raidRun.IsSolo).Town || c.QuestTownArea != raidRun.FiendWarReturnPlacement(character, checked(new RaidTownPosition((int)c.QuestTownId.Value, (int)c.QuestTownArea, c.QuestTownX, c.QuestTownY))).AreaId))
									{
										(uint?, uint, ushort, ushort) valueTuple = (c.QuestTownId, c.QuestTownArea, c.QuestTownX, c.QuestTownY);
										RestoreFiendWarTown(raidRun, c, character);
										uint? item = valueTuple.Item1;
										uint item2 = valueTuple.Item2;
										ushort item3 = valueTuple.Item3;
										ushort item4 = valueTuple.Item4;
										uint? questTownId = c.QuestTownId;
										uint questTownArea = c.QuestTownArea;
										ushort questTownX = c.QuestTownX;
										ushort questTownY = c.QuestTownY;
										if (item != questTownId || item2 != questTownArea || item3 != questTownX || item4 != questTownY)
										{
											townDeliveries[c.ConnectionId] = new TownDelivery(c, account, character, new Cn115TownAreaRequest(c.QuestTownId.Value, c.QuestTownArea, c.QuestTownX, c.QuestTownY, 0, Array.Empty<byte>()));
										}
									}
									await Publish(raidRun, ct);
									if (member.DisconnectedAt.HasValue && c.QuestAdventure == null)
									{
										QueuePreyReturn(runs.Find(owner, id, now), c, force: true);
									}
									await RetryTowns(ct);
									await RetryRooms(ct);
								}
							}
						}
					}
				}
			}
		}
		await ProcessPending(ct);
		KeyValuePair<string, SpecialDungeonOwner>[] array = active.ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<string, SpecialDungeonOwner> keyValuePair = array[num];
			Cn115RaidDirectory.Snapshot snapshot2 = raids.FindRun(keyValuePair.Key);
			if (snapshot2?.RunId == keyValuePair.Key && snapshot2.Members.Any((Cn115RaidDirectory.Member m) => m.Connection == c && !Current(m)))
			{
				await Advance(keyValuePair.Key, keyValuePair.Value, ct);
			}
		}
		if (c.Disconnected.IsCancellationRequested)
		{
			(long, long, ushort, ushort)[] array2 = receipts.Keys.Where(((long Connection, long Character, ushort Opcode, ushort Sequence) k) => k.Connection == c.ConnectionId).ToArray();
			foreach ((long, long, ushort, ushort) key in array2)
			{
				receipts.Remove(key);
			}
		}
		Schedule();
	}

	public async Task AdvanceAsync(CancellationToken ct)
	{
		await RetryDepartures(ct);
		await ProcessPending(ct);
		await RetryTowns(ct);
		KeyValuePair<string, SpecialDungeonOwner>[] array = active.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<string, SpecialDungeonOwner> pair = array[i];
			try
			{
				await Advance(pair.Key, pair.Value, ct);
			}
			catch (DbException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Run " + pair.Key + " retained for database retry: " + ex.Message);
			}
		}
	}

	private async Task Advance(string id, SpecialDungeonOwner owner, CancellationToken ct)
	{
		using Latency latency = new Latency(log, "Legacy advance run=" + id);
		DateTimeOffset now = Clock.GetUtcNow();
		RaidRun raidRun = runs.Find(owner, id, now);
		latency.Mark("read");
		RaidRun.RecruitmentState recruitmentState = raidRun?.Recruitment;
		if ((object)recruitmentState == null || raidRun.State == RaidRun.Status.Closed)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot raid = raids.Find(recruitmentState.Key);
		if ((object)raid == null)
		{
			return;
		}
		string text = $"tick:{process}:{++tick}";
		List<Room> arrivals = new List<Room>();
		List<RaidBattle> completed = new List<RaidBattle>();
		List<(RaidBattle.Participant Actor, RaidRun.OzmaInnerVisit? Visit, DungeonCharacterLife? Death)> innerMoves = new List<(RaidBattle.Participant, RaidRun.OzmaInnerVisit, DungeonCharacterLife)>();
		if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(RaidRun run)
		{
			foreach (RaidRun.Member member in run.Members.Where((RaidRun.Member m) => m.Connection > 0 && !m.DisconnectedAt.HasValue && !run.Released.Contains(m.Character)))
			{
				if (!raid.Members.Any((Cn115RaidDirectory.Member m) => m.Account == member.Account && m.Character == member.Character && m.Connection?.ConnectionId == member.Connection && Current(m)))
				{
					run.Disconnect(member.Character, member.Connection, now);
				}
			}
			run.ExpireDisconnected(now);
			run.Advance(now, run.RewardFor(run.PhaseIndex)?.Committed ?? false);
			AdvanceOzmaInner(run, now, innerMoves);
			arrivals = PreparePreyArrivals(run, now);
			CompleteResolvedRooms(run, now, completed);
			return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		latency.Mark("commit");
		RaidRun current = runs.Find(owner, id, now);
		foreach (RaidBattle item in completed)
		{
			QueuePreyNotice(current, item, 4);
		}
		latency.Mark("reread");
		foreach (var (participant, ozmaInnerVisit, dungeonCharacterLife) in innerMoves)
		{
			if ((object)ozmaInnerVisit != null)
			{
				SetOzmaRoom(participant, ozmaInnerVisit.ReturnRoom, ozmaInnerVisit.ReturnLayer);
			}
			if ((object)dungeonCharacterLife != null)
			{
				participant.State.Life = dungeonCharacterLife;
			}
		}
		foreach (Room item2 in arrivals)
		{
			rooms.Add((id, item2.Battle.Party), item2);
			Cn115QuestAdventure.BindRaid(item2.Battle, 0, Array.Empty<byte>());
			QueuePreyNotice(current, item2.Battle, 1);
		}
		current = await CompleteOzmaBossDeaths(await CompleteFiendDeaths(current, ct), ct);
		latency.Mark("pendingDeaths");
		ReconcileRooms(current);
		await Publish(current, ct);
		await RetryRooms(ct);
		await EnterWorldEncounters(current, ct);
		latency.Mark("publish");
		await RetryTowns(ct);
	}

	private async Task Publish(RaidRun run, CancellationToken ct)
	{
		await RetryRooms(ct);
		if (run.Pvf.IsOzma)
		{
			run = runs.Find(new SpecialDungeonOwner(run.Members.First().Account, run.Members.First().Character), run.Id.ToString("N"), Clock.GetUtcNow()) ?? run;
		}
		run = CommitAwards(run);
		run = SaveDepartures(run);
		run = AdvanceAuction(run);
		Cn115RaidDirectory.Snapshot raid = raids.SynchronizeRun(run);
		string id = run.Id.ToString("N");
		byte[] nativeState = RaidCommandCn115.EncodeState(raid.NativeState, raid.NativePhase);
		RaidPhase phase = run.Phase;
		byte[][] symbols = ((phase != null) ? Cn115RaidWorldProjection.Symbols(run.Pvf, phase).Bodies : null);
		checked
		{
			foreach (Cn115RaidDirectory.Member item in raid.Members.Where(Current))
			{
				GameConnectionState c = item.Connection;
				RaidRun.Member owned = run.Find(item.Character);
				if ((object)owned == null || owned.Expired || owned.DisconnectedAt.HasValue || owned.Connection != c.ConnectionId)
				{
					continue;
				}
				await ReturnFiendResultToBase(run, c, item.Character, ct);
				await PublishDungeonPotions(run, c, ct);
				if (!deliveries.TryGetValue((id, c.ConnectionId), out Delivery sent))
				{
					deliveries.Add((id, c.ConnectionId), sent = new Delivery());
				}
				byte[] roster = (run.Pvf.IsFiendWar ? FiendRoster(run, raid) : RaidRosterCn115.EncodeFull(projection.Record(raid)));
				if (!((ReadOnlySpan<byte>)sent.Roster.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)roster))
				{
					if (!(await TrySend(c, 0, 578, roster, ct)))
					{
						continue;
					}
					sent.Roster = roster;
				}
				if (!(await PublishPreyWorld(run, c, sent, ct)) || !(await PublishSirocoWorld(run, c, sent, ct)) || !(await PublishOzmaSymbols(run, c, sent, ct)))
				{
					continue;
				}
				byte[] result;
				while (sent.PreyNotices.TryPeek(out result) && await TrySend(c, 0, 571, result, ct))
				{
					sent.PreyNotices.Dequeue();
				}
				if (sent.PreyNotices.Count != 0)
				{
					continue;
				}
				bool result2 = await PublishResult(run, c, sent, ct);
				if (!(await sent.MapOrders.Publish(run.RaidType, run.MapOrders, (byte[] body2) => TrySend(c, 0, 1778, body2, ct))))
				{
					continue;
				}
				if (!result2 && !((ReadOnlySpan<byte>)sent.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)nativeState))
				{
					if (!(await TrySend(c, 0, unchecked((ushort)(run.Pvf.IsFiendWar ? 1511 : 574)), run.Pvf.IsFiendWar ? FiendWarCn115.EncodeState(raid.NativeState, (byte)Math.Max(0, unchecked((int)raid.NativePhase)), success: false) : nativeState, ct)))
					{
						continue;
					}
					sent.State = nativeState;
				}
				byte[] array = new byte[2] { 0, 1 };
				foreach (byte clock in array)
				{
					DateTimeOffset? due = (((clock == 0 && run.State == RaidRun.Status.Fighting) || (clock == 1 && run.State == RaidRun.Status.Intermission)) ? new DateTimeOffset?(run.Deadline) : ((DateTimeOffset?)null));
					if ((!sent.Clocks.TryGetValue(clock, out var value) || !(value == due)) && await TrySend(c, 0, 584, projection.LegacyClock(clock, due, Clock.GetUtcNow()), ct))
					{
						sent.Clocks[clock] = due;
					}
				}
				if (!sent.Inventory)
				{
					try
					{
						await projection.RewardInventory(c, ct);
						sent.Inventory = true;
					}
					catch (IOException ex)
					{
						log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Admission bag retained: " + ex.Message, c.ConnectionId);
						continue;
					}
				}
				if (run.Pvf.IsFiendWar)
				{
					await PublishFiendWar(run, c, sent, ct);
					continue;
				}
				if (run.Pvf.Kind != PvfRaidKind.Siroco && !run.Pvf.IsPrey && !run.Pvf.IsOzma && symbols != null && (sent.Symbols == null || symbols.Length != sent.Symbols.Length || symbols.Where((byte[] array5, int i) => !((ReadOnlySpan<byte>)array5.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)sent.Symbols[i])).Any()))
				{
					bool complete = true;
					byte[][] array2 = symbols;
					foreach (byte[] body in array2)
					{
						if (!(await TrySend(c, 0, 570, body, ct)))
						{
							complete = false;
							break;
						}
					}
					sent.Symbols = (complete ? symbols : null);
					if (!complete)
					{
						continue;
					}
				}
				if (run.Phase == null)
				{
					continue;
				}
				await PublishPreyOrders(run, c, sent, ct);
				if (!(await PublishOzmaSanity(run, c, ct)))
				{
					continue;
				}
				LegacyRaidWorldCn115.Party[] participants = (from p in run.Battles
					orderby p.Key
					select new LegacyRaidWorldCn115.Party(p.Value, 2, (from m in run.Members
						where !m.Expired && m.Party == p.Key
						orderby m.Character
						select (ushort)m.Character).ToArray())).ToArray();
				if (!((ReadOnlySpan<byte>)LegacyRaidWorldCn115.EncodeParticipants(participants).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)LegacyRaidWorldCn115.EncodeParticipants(sent.Participants)))
				{
					IEnumerable<LegacyRaidWorldCn115.Party> collection = from p in sent.Participants.Concat(participants)
						group p by p.Dungeon into g
						select new LegacyRaidWorldCn115.Party(g.Key, 0, g.SelectMany((LegacyRaidWorldCn115.Party p) => p.Characters).Distinct().Order()
							.ToArray());
					Cn115LegacyRaidPreparation cn115LegacyRaidPreparation = this;
					GameConnectionState c2 = c;
					List<LegacyRaidWorldCn115.Party> list = new List<LegacyRaidWorldCn115.Party>();
					list.AddRange(collection);
					list.AddRange(participants);
					if (!(await cn115LegacyRaidPreparation.TrySend(c2, 0, 571, LegacyRaidWorldCn115.EncodeParticipants(new global::_003C_003Ez__ReadOnlyList<LegacyRaidWorldCn115.Party>(list)), ct)))
					{
						continue;
					}
					sent.Participants = participants;
				}
				LegacyRaidWorldCn115.DungeonState[] dungeons = run.Phase.States.OrderBy<KeyValuePair<int, string>, int>((KeyValuePair<int, string> p) => p.Key).Select(delegate(KeyValuePair<int, string> p)
				{
					int key2 = p.Key;
					byte state;
					if (run.Pvf.IsOzma)
					{
						state = OzmaRaidCn115.DungeonState(p.Value);
					}
					else
					{
						byte b = (byte)((!run.Pvf.IsPrey) ? (p.Value switch
						{
							"open" => 0, 
							"clear" => 1, 
							"close" => 2, 
							"hide" => 3, 
							_ => throw new InvalidDataException("Unmapped raid board state"), 
						}) : PreyCn115.DungeonState(p.Value));
						state = b;
					}
					return new LegacyRaidWorldCn115.DungeonState(key2, state);
				}).ToArray();
				byte[] board = LegacyRaidWorldCn115.EncodeBoard((byte)run.PhaseIndex, dungeons, run.Battles.GetValueOrDefault(owned.Party));
				if (run.Pvf.IsOzma)
				{
					bool complete = true;
					if (sent.OzmaBoardPhase == run.PhaseIndex)
					{
						foreach (RaidPhase.OzmaStateChange change in run.Phase.OzmaStateChanges.Where((RaidPhase.OzmaStateChange p) => p.Revision > sent.OzmaBoardRevision))
						{
							if (!(await TrySend(c, 0, 573, LegacyRaidWorldCn115.EncodeDungeon(OzmaRaidCn115.DungeonState(change.Previous), new LegacyRaidWorldCn115.DungeonState(change.Dungeon, OzmaRaidCn115.DungeonState(change.State))), ct)))
							{
								complete = false;
								break;
							}
							sent.OzmaBoardRevision = change.Revision;
						}
					}
					if (!complete)
					{
						continue;
					}
				}
				if (!((ReadOnlySpan<byte>)sent.Board.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)board))
				{
					if (!(await TrySend(c, 0, 572, board, ct)))
					{
						continue;
					}
					sent.Board = board;
				}
				if (run.Pvf.IsOzma)
				{
					sent.OzmaBoardPhase = run.PhaseIndex;
					sent.OzmaBoardRevision = run.Phase.Revision;
				}
				else
				{
					LegacyRaidWorldCn115.DungeonState[] array3 = dungeons;
					foreach (LegacyRaidWorldCn115.DungeonState dungeon in array3)
					{
						(int PhaseIndex, int Dungeon) key = (PhaseIndex: run.PhaseIndex, Dungeon: dungeon.Dungeon);
						if (!sent.Dungeons.TryGetValue(key, out var value2) || value2 != dungeon.State)
						{
							if (!(await TrySend(c, 0, 573, LegacyRaidWorldCn115.EncodeDungeon((byte)run.PhaseIndex, dungeon), ct)))
							{
								break;
							}
							sent.Dungeons[key] = dungeon.State;
						}
					}
				}
				RaidWorldCn115.TimerValue[] array4 = Cn115RaidWorldProjection.Timers(run.Phase, sent.Timers.Keys.ToArray());
				foreach (RaidWorldCn115.TimerValue timer in array4)
				{
					(int PhaseIndex, int Dungeon) key = (PhaseIndex: timer.Kind, Dungeon: timer.Key);
					if (!sent.Timers.TryGetValue(key, out var value3) || value3 != timer.Deadline)
					{
						if (!(await TrySend(c, 0, 583, RaidWorldCn115.EncodeTimer(timer), ct)))
						{
							break;
						}
						if (timer.Remaining == 0)
						{
							sent.Timers.Remove(key);
						}
						else
						{
							sent.Timers[key] = timer.Deadline;
						}
					}
				}
				QueuePreyReturn(run, c);
			}
			await CloseFailed(run, ct);
			await PublishAuction(run, ct);
			await CloseDeparted(run, ct);
		}
	}

	public void AttachGroundRewards(ICharacterStore characters, Cn115Inventory inventory, Func<uint, Cn115SpecialGroundRewards?>? dedicated = null)
	{
		groundCharacters = characters;
		groundInventory = inventory;
		specialGround = dedicated;
	}

	private string GroundEncounter(QuestAdventureState state)
	{
		return process + ":" + state.RunId;
	}

	private RaidRun.GroundDrop[] RollGroundDeath(RaidRun run, RaidBattle battle, QuestAdventureState state, byte[] record, string key)
	{
		return Array.Empty<RaidRun.GroundDrop>();
	}

	private Task SendGroundDeath(RaidRun run, RaidBattle.Participant p, ushort actor, CancellationToken ct)
	{
		QuestAdventureState state = p.State;
		DungeonDropCn115.Drop[] drops = (from d in run.GroundDrops
			where d.Character == p.Character && d.Encounter == GroundEncounter(state) && d.Room == state.Room && d.Layer == state.Layer && d.Monster == actor && !d.PickedSlot.HasValue
			select checked(new DungeonDropCn115.Drop(d.Key, d.Core, 0u, (ushort)p.Character, (ushort)p.Character))).ToArray();
		bool boss = state.CurrentRoom.Map.Records.Any((byte[] r) => Actor(r) == actor && r[13] == 3);
		return adventure.SendTotalWarLootDeath(p.Connection, actor, drops, boss, ct);
	}

	private async Task PickGround(GameConnectionState c, RaidRun run, QuestAdventureState state, byte[] body, CancellationToken ct)
	{
		if (groundCharacters == null || groundInventory == null)
		{
			throw new InvalidDataException("Legacy ground inventory is not attached");
		}
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		uint? key = DungeonDropCn115.PickupKey(body);
		string encounter = GroundEncounter(state);
		RaidRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((RaidRun.GroundDrop d) => d.Key == key && d.Character == owner.Character && d.Encounter == encounter && d.Room == state.Room && d.Layer == state.Layer);
		if ((object)groundDrop == null)
		{
			await TrySend(c, 1, 43, DungeonDropCn115.PickupFailure(21), ct);
			return;
		}
		CharacterRecord character = groundCharacters.Find(owner.Account, owner.Character) ?? throw new InvalidDataException("Missing legacy loot character");
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(2));
		uint gold = ((num == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(6)) : 0u);
		Cn115Inventory.GroundPickup groundPickup = ((!groundDrop.PickedSlot.HasValue && num != 0) ? groundInventory.PlanGroundPickup(character, groundDrop.Core) : null);
		if (num != 0 && !groundDrop.PickedSlot.HasValue && (object)groundPickup == null)
		{
			await TrySend(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		short slot = groundDrop.PickedSlot ?? groundPickup?.Slot ?? 0;
		byte[] response = adventure.TotalWarPickupBody(groundDrop.Key, checked((ushort)owner.Character), gold, slot);
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.PickGround(owner, state.Raid.RunId, c.ConnectionId, encounter, state.Room, state.Layer, groundDrop.Key, slot, groundPickup, response, Clock.GetUtcNow());
		if ((object)specialDungeonCommitResult == null)
		{
			await TrySend(c, 1, 43, DungeonDropCn115.PickupFailure(4), ct);
			return;
		}
		await adventure.SendTotalWarPickup(c, specialDungeonCommitResult.Response, ct);
		await groundInventory.SendBagsAsync(c, character, ct);
	}

	public async Task HandleMapOrderAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!Owns(c))
		{
			return;
		}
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
			RaidRun raidRun = OwnedRun(c, text);
			if (raidRun.Pvf.IsPrey)
			{
				await HandlePreyOrderAsync(c, frame, ct);
			}
			else
			{
				if (!RaidMapOrderCn115.Supports(raidRun.RaidType))
				{
					return;
				}
				byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 1635, frame.Span.Slice(13), encrypt: false);
				RaidMapOrderCn115.Order order = RaidMapOrderCn115.Parse(array);
				long character = c.Session.SelectedCharacterId.Value;
				string key = $"map-order:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				SpecialDungeonCommitResult saved = runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, character), text, key, array, Clock.GetUtcNow(), delegate(RaidRun next)
				{
					if (!next.SetMapOrder(character, order))
					{
						throw new InvalidDataException("Raid map order is not owned or valid");
					}
					return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				});
				if ((object)saved != null)
				{
					await Publish(OwnedRun(c, text), ct);
					await TrySend(c, 1, 1635, saved.Response, ct);
				}
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is DbException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Map order rejected: " + ex.Message, c.ConnectionId);
		}
	}

	private async Task<bool> PublishOzmaSymbols(RaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		if (run.Pvf.IsOzma)
		{
			RaidPhase phase = run.Phase;
			if (phase != null)
			{
				bool initial = sent.OzmaSymbolPhase != run.PhaseIndex;
				if (initial)
				{
					if (!(await TrySend(c, 0, 570, RaidWorldCn115.EncodeSymbols(Array.Empty<RaidWorldCn115.Symbol>(), reset: true), ct)))
					{
						return false;
					}
					sent.OzmaSymbolPhase = run.PhaseIndex;
					sent.OzmaSymbols.Clear();
					sent.OzmaSets.Clear();
				}
				List<KeyValuePair<string, int>> list = new List<KeyValuePair<string, int>>();
				foreach (KeyValuePair<string, int> item in from p in phase.Symbols
					where run.Pvf.Symbols.ContainsKey(p.Key)
					orderby run.Pvf.Symbols[p.Key]
					select p)
				{
					int key = run.Pvf.Symbols[item.Key];
					long valueOrDefault = phase.AuthoredSets.GetValueOrDefault(item.Key);
					int value;
					if (initial && item.Key == "kick out character" && item.Value != 0)
					{
						sent.OzmaSymbols[key] = item.Value;
						sent.OzmaSets[item.Key] = valueOrDefault;
					}
					else if (!sent.OzmaSymbols.TryGetValue(key, out value) || value != item.Value || sent.OzmaSets.GetValueOrDefault(item.Key) != valueOrDefault)
					{
						list.Add(item);
					}
				}
				foreach (KeyValuePair<string, int>[] chunk in list.Chunk(255))
				{
					if (!(await TrySend(c, 0, 570, RaidWorldCn115.EncodeSymbols(chunk.Select((KeyValuePair<string, int> p) => new RaidWorldCn115.Symbol(run.Pvf.Symbols[p.Key], p.Value)).ToArray()), ct)))
					{
						return false;
					}
					KeyValuePair<string, int>[] array = chunk;
					for (int num = 0; num < array.Length; num++)
					{
						KeyValuePair<string, int> keyValuePair = array[num];
						sent.OzmaSymbols[run.Pvf.Symbols[keyValuePair.Key]] = keyValuePair.Value;
						sent.OzmaSets[keyValuePair.Key] = phase.AuthoredSets.GetValueOrDefault(keyValuePair.Key);
					}
				}
				return true;
			}
		}
		return true;
	}

	private async Task<bool> PublishOzmaSanity(RaidRun run, GameConnectionState c, CancellationToken ct, bool force = false)
	{
		OzmaSanity sanity = run.Sanity;
		if (sanity == null)
		{
			return true;
		}
		if (!c.Disconnected.IsCancellationRequested)
		{
			long? selectedCharacterId = c.Session.SelectedCharacterId;
			if (selectedCharacterId.HasValue)
			{
				long valueOrDefault = selectedCharacterId.GetValueOrDefault();
				RaidRun.Member member = run.Find(valueOrDefault);
				if ((object)member != null && !member.Expired && !member.DisconnectedAt.HasValue && member.Connection == c.ConnectionId && !run.Released.Contains(valueOrDefault))
				{
					(string, long) key = (run.Id.ToString("N"), c.ConnectionId);
					if (!deliveries.TryGetValue(key, out Delivery sent))
					{
						Dictionary<(string Run, long Connection), Delivery> dictionary = deliveries;
						Delivery value;
						sent = (value = new Delivery());
						dictionary.Add(key, value);
					}
					byte[] body = OzmaRaidCn115.EncodeSanity((from m in run.Members
						where !m.Expired && !run.Released.Contains(m.Character)
						select new OzmaRaidCn115.SanityRow(checked((int)m.Character), sanity[m.Character].Value, sanity[m.Character].Maximum, sanity[m.Character].Exhausted)).ToArray());
					if (force)
					{
						sent.Sanity = Array.Empty<byte>();
					}
					if (((ReadOnlySpan<byte>)sent.Sanity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
					{
						return true;
					}
					if (!(await TrySend(c, 0, 2058, body, ct)))
					{
						return false;
					}
					sent.Sanity = body;
					return true;
				}
			}
		}
		return false;
	}

	private async Task<RaidRun> CompleteOzmaBossDeaths(RaidRun run, CancellationToken ct)
	{
		if (!run.Pvf.IsOzma)
		{
			return run;
		}
		string id = run.Id.ToString("N");
		RaidRun.Member owner = run.Members.First();
		Room[] array = (from p in rooms
			where p.Key.Run == id
			select p.Value).ToArray();
		foreach (Room room in array)
		{
			(long Connection, int Room, int Layer, int Generation, ushort Actor)[] array2 = room.OzmaBossDeaths.ToArray();
			for (int num2 = 0; num2 < array2.Length; num2++)
			{
				(long Connection, int Room, int Layer, int Generation, ushort Actor) death = array2[num2];
				int num3 = checked((int)room.Battle.Profile.Id);
				RaidBattle.Participant reporter = room.Battle.Members.FirstOrDefault(delegate(RaidBattle.Participant p)
				{
					if (p.Connection.ConnectionId == death.Connection && p.Connection.QuestAdventure == p.State && p.State.Loaded)
					{
						DungeonCharacterLife life = p.State.Life;
						if (((object)life == null || !life.Dead) && !p.Connection.Disconnected.IsCancellationRequested && p.State.Room == death.Room && p.State.Layer == death.Layer)
						{
							return p.State.RoomGeneration == death.Generation;
						}
					}
					return false;
				});
				if (reporter == null || run.State != RaidRun.Status.Fighting || room.Phase != run.PhaseIndex || run.Battles.GetValueOrDefault(room.Battle.Party) != num3 || run.Phase.Symbol("ozma 2phase") != 1 || run.Phase.Symbol("ozma deathless buff") != 0)
				{
					room.OzmaBossDeaths.Remove(death);
				}
				else if (run.Phase.BossCompletionReady(num3))
				{
					await MonsterDied(reporter.Connection, run, room, reporter.State, death.Actor, ct);
					run = runs.Find(new SpecialDungeonOwner(owner.Account, owner.Character), id, Clock.GetUtcNow());
					if (reporter.State.Dead.Contains(death.Actor))
					{
						room.OzmaBossDeaths.Remove(death);
					}
				}
			}
		}
		return run;
	}

	private async Task ReturnOzmaPreviousDungeon(GameConnectionState c, RaidRun run, BakalBattleCn115.Crossing crossing, ReadOnlyMemory<byte> frame, byte[] body, CancellationToken ct)
	{
		(long, ushort, ushort) key = (c.ConnectionId, 2062, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
		if (entries.TryGetValue(key, out var previous))
		{
			if (!((ReadOnlySpan<byte>)previous.Body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body) || previous.Battle.RunId != run.Id.ToString("N"))
			{
				throw new InvalidDataException("Ozma previous-area replay differs");
			}
			if (await TrySend(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct))
			{
				if (rooms.TryGetValue((previous.Battle.RunId, previous.Battle.Party), out Room value) && value.Battle == previous.Battle && value.CrossingAck == c)
				{
					value.CrossingAck = null;
				}
				await RetryRooms(ct);
			}
			return;
		}
		Cn115RaidDirectory.Member[] array = Party(c, run);
		string id = run.Id.ToString("N");
		(string, byte) key2 = (id, array[0].Party);
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure != null)
		{
			RaidBattle battle = questAdventure.Raid;
			if (battle != null && questAdventure.Loaded && questAdventure.Clear && rooms.TryGetValue(key2, out Room value2) && value2.Battle == battle && value2.Phase == run.PhaseIndex && !value2.NavigationRetreat && !value2.AcknowledgeRetreat && !array.Any(delegate(Cn115RaidDirectory.Member m)
			{
				if (!m.Connection.PendingReturnTownCharacterId.HasValue)
				{
					QuestAdventureState questAdventure2 = m.Connection.QuestAdventure;
					if (questAdventure2 != null && questAdventure2.Loaded && questAdventure2.Clear && questAdventure2.Raid == battle)
					{
						return questAdventure2.Life?.Dead ?? false;
					}
				}
				return true;
			}) && crossing.Dungeon == run.Pvf.OzmaAreaFor(checked((int)questAdventure.Profile.Id)) && crossing.Difficulty == scene(run.Pvf, crossing.Dungeon, 0, 0).Profile.Difficulty)
			{
				Room room = PrepareOzmaAreaReturn(value2, direct: true);
				if (room != null)
				{
					room.CrossingAck = c;
					rooms[key2] = room;
					entries.Add(key, (body.ToArray(), room.Battle));
					Cn115QuestAdventure.BindRaid(room.Battle, 0, Array.Empty<byte>());
					await RetryRooms(ct);
					await Publish(OwnedRun(c, id), ct);
				}
				return;
			}
		}
		throw new InvalidDataException("Ozma previous-area request is not an owned completed room");
	}

	private Room? PrepareOzmaAreaReturn(Room completed, bool direct = false)
	{
		RaidBattle previous = completed.Battle;
		RaidBattle.Participant participant = previous.Members.First();
		RaidRun run = runs.Find(new SpecialDungeonOwner(participant.Account, participant.Character), previous.RunId, Clock.GetUtcNow());
		if (run == null || !run.Pvf.IsOzma || run.State != RaidRun.Status.Fighting || run.PhaseIndex != completed.Phase || completed.AcknowledgeRetreat || completed.NavigationRetreat || !previous.Members.All((RaidBattle.Participant participant2) => participant2.State.Clear) || run.Battles.ContainsKey(previous.Party))
		{
			return null;
		}
		checked
		{
			int area = run.Pvf.OzmaAreaFor((int)previous.Profile.Id);
			RaidBattle.Participant leader = previous.Members.SingleOrDefault((RaidBattle.Participant participant2) => participant2.Character == run.PartyLeader(previous.Party));
			if (area == 0 || leader == null || previous.Members.Any((RaidBattle.Participant participant2) => (participant2.Connection.QuestAdventure != null && (!direct || participant2.Connection.QuestAdventure != participant2.State || !participant2.State.Loaded || !participant2.State.Clear)) || participant2.Connection.Disconnected.IsCancellationRequested || run.Find(participant2.Character)?.Connection != participant2.Connection.ConnectionId) || !run.CanEnter(leader.Character, area, Clock.GetUtcNow()))
			{
				return null;
			}
			Room nextRoom = completed.OzmaReturnCandidate;
			if (nextRoom == null)
			{
				Cn115RaidDirectory.Member[] array = Party(leader.Connection, run);
				int num = Random(mazeCount(area));
				PvfLegacyRaidScene pvfLegacyRaidScene = scene(run.Pvf, area, num, Random(choices(area, num)));
				Cn115RaidDirectory.Member[] array2 = array;
				foreach (Cn115RaidDirectory.Member member in array2)
				{
					adventure.ValidateLegacyRaidMember(member.Connection, pvfLegacyRaidScene.Profile);
				}
				RaidBattle raidBattle = adventure.PrepareRaid(array, pvfLegacyRaidScene.Profile, previous.RunId, previous.Party, (int)run.Members.Max((RaidRun.Member m) => m.Character) + 1);
				if (direct)
				{
					foreach (RaidBattle.Participant p in raidBattle.Members)
					{
						p.State.Life = previous.Members.Single((RaidBattle.Participant m) => m.Character == p.Character).State.Life;
					}
				}
				raidBattle.IndependentRooms = run.OzmaIndependentRooms(area);
				completed.OzmaReturnCandidate = (nextRoom = new Room(raidBattle, pvfLegacyRaidScene, run.PhaseIndex));
			}
			nextRoom.Direct = direct;
			string text = "ozma-area-return:" + participant.State.RunId;
			if ((object)runs.Execute(new SpecialDungeonOwner(leader.Account, leader.Character), previous.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(RaidRun next)
			{
				if (!next.Enter(leader.Character, area, Clock.GetUtcNow()) || !next.Phase.EnterMap(area, previous.Party, (int)nextRoom.Battle.Profile.Rooms[0].Map.MapId))
				{
					throw new InvalidDataException("Ozma return area changed before commit");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Ozma return area checkpoint conflicted");
			}
			return nextRoom;
		}
	}

	private async Task MoveOzmaInner(GameConnectionState c, RaidRun run, Room room, QuestAdventureState state, byte[] body, ushort sequence, CancellationToken ct)
	{
		OzmaRaidCn115.Movement request = OzmaRaidCn115.ParseMovement(body);
		RaidBattle.Participant participant = room.Battle.Members.Single((RaidBattle.Participant p) => p.Connection == c);
		checked
		{
			if (!run.OzmaIndependentRooms((int)state.Profile.Id) || request.Character != participant.Character || request.Slot != participant.Seat || !participant.RoomSent)
			{
				return;
			}
			SpecialDungeonOwner owner = new SpecialDungeonOwner(participant.Account, participant.Character);
			string id = room.Battle.RunId;
			string key = $"inner:{process}:{state.RunId}:{c.ConnectionId}:{sequence}";
			if ((object)runs.Receipt(owner, id, key, body) != null)
			{
				await RetryRooms(ct);
				return;
			}
			int target = Array.FindIndex(state.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == request.X && r.Map.Prefix[1] == request.Y);
			if (target < 0 || target == state.Room)
			{
				return;
			}
			bool returning = run.OzmaInner.TryGetValue(owner.Character, out RaidRun.OzmaInnerVisit value);
			int layer = (returning ? value.ReturnLayer : (-1));
			if ((!returning || (state.Room == value.InnerRoom && target == value.ReturnRoom)) && (object)runs.Execute(owner, id, key, body, Clock.GetUtcNow(), delegate(RaidRun next)
			{
				if (!(returning ? next.ExitOzmaInner(owner.Character, request.X, request.Y, request.SpawnX, request.SpawnY, Cleared(state), Clock.GetUtcNow()) : next.EnterOzmaInner(owner.Character, (int)state.Profile.Id, (int)state.CurrentRoom.Map.MapId, participant.Seat, state.Room, state.Layer, state.CurrentRoom.Map.Prefix[0], state.CurrentRoom.Map.Prefix[1], target, request.X, request.Y, request.SpawnX, request.SpawnY, Clock.GetUtcNow())))
				{
					throw new InvalidDataException("Unowned Ozma inner-world transition");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null)
			{
				if (!returning)
				{
					room.Battle.Deaths.Remove((target, -1));
				}
				SetOzmaRoom(participant, target, layer, request.SpawnX, request.SpawnY);
				await RetryRooms(ct);
				await Publish(OwnedRun(c, id), ct);
			}
		}
	}

	private static void SetOzmaRoom(RaidBattle.Participant p, int room, int layer, int x = 0, int y = 0)
	{
		QuestAdventureState state = p.State;
		state.Room = room;
		state.Layer = layer;
		state.EntryDirection = null;
		state.RaidPlacement = Array.Empty<byte>();
		checked
		{
			if (x != 0 || y != 0)
			{
				state.RaidPlacement = state.CurrentRoom.Map.Prefix.AsSpan(13, 18).ToArray();
				BinaryPrimitives.WriteInt16LittleEndian(state.RaidPlacement.AsSpan(6), (short)x);
				BinaryPrimitives.WriteInt16LittleEndian(state.RaidPlacement.AsSpan(8), (short)y);
			}
			state.Loaded = false;
			p.RoomSent = false;
		}
	}

	private void AdvanceOzmaInner(RaidRun run, DateTimeOffset now, List<(RaidBattle.Participant Actor, RaidRun.OzmaInnerVisit? Visit, DungeonCharacterLife? Death)> pendingMoves)
	{
		if (!run.Pvf.IsOzma || run.State != RaidRun.Status.Fighting)
		{
			return;
		}
		foreach (Room item2 in from p in rooms
			where p.Key.Run == run.Id.ToString("N")
			select p.Value)
		{
			RaidBattle battle = item2.Battle;
			if (run.Battles.GetValueOrDefault(battle.Party) != battle.Profile.Id)
			{
				continue;
			}
			if (!run.IsSolo && battle.Members.Any((RaidBattle.Participant p) => run.OzmaInner.ContainsKey(p.Character)) && battle.Members.All(delegate(RaidBattle.Participant p)
			{
				DungeonCharacterLife life = p.State.Life;
				if ((object)life == null || !life.Dead)
				{
					RaidRun.OzmaInnerVisit valueOrDefault = run.OzmaInner.GetValueOrDefault(p.Character);
					if ((object)valueOrDefault != null)
					{
						return !valueOrDefault.Special;
					}
					return false;
				}
				return true;
			}))
			{
				run.Retreat(battle.Party, now, penalty: true, forced: true);
				continue;
			}
			foreach (RaidBattle.Participant item3 in battle.Members.Where(delegate(RaidBattle.Participant p)
			{
				if (p.State.Loaded)
				{
					DungeonCharacterLife life = p.State.Life;
					if ((object)life == null || !life.Dead)
					{
						return p.Connection.QuestAdventure == p.State;
					}
				}
				return false;
			}))
			{
				run.OzmaInner.TryGetValue(item3.Character, out RaidRun.OzmaInnerVisit value);
				int num;
				if ((object)value == null)
				{
					if (!run.IsSolo)
					{
						OzmaSanity.Actor actor = run.Sanity[item3.Character];
						num = (((object)actor != null && actor.Exhausted && actor.Value == 0) ? 1 : 0);
					}
					else
					{
						num = 0;
					}
				}
				else
				{
					num = (run.OzmaInnerExpired(value, now) ? 1 : 0);
				}
				bool flag = (byte)num != 0;
				if (flag || ((object)value != null && run.OzmaSpecialEnded(value, now)))
				{
					if ((object)value != null)
					{
						run.RemoveOzmaInner(item3.Character);
					}
					DungeonCharacterLife item = (flag ? new DungeonCharacterLife(item3.Character, (item3.State.Life?.Generation ?? 0) + 1, Dead: true, item3.State.Life?.X ?? 0, item3.State.Life?.Y ?? 0) : null);
					if (flag)
					{
						run.Deaths.Add(item3.Character);
					}
					pendingMoves.Add((item3, value, item));
				}
			}
		}
	}

	private async Task PublishOzmaDeaths(CancellationToken ct)
	{
		foreach (Room room in rooms.Values.Where((Room r) => r.Battle.IndependentRooms))
		{
			foreach (RaidBattle.Participant actor in room.Battle.Members.Where((RaidBattle.Participant p) => p.State.Life?.Dead ?? false))
			{
				foreach (RaidBattle.Participant item in room.Battle.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && !p.Connection.Disconnected.IsCancellationRequested))
				{
					DungeonCharacterLife life = actor.State.Life;
					(long Character, int Generation, long ConnectionId) key = (Character: actor.Character, Generation: life.Generation, ConnectionId: item.Connection.ConnectionId);
					bool flag = !room.OzmaDeaths.Contains(key);
					if (flag)
					{
						flag = await TrySend(item.Connection, 0, 32, CharacterLifeCn115.State(checked((ushort)actor.Character), alive: false, life.X, life.Y), ct);
					}
					if (flag)
					{
						room.OzmaDeaths.Add(key);
					}
				}
			}
		}
	}

	private bool AllowsPreyShop(GameConnectionState c)
	{
		if (preyTravel != null && !c.Disconnected.IsCancellationRequested)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					string text = raids.Find(c)?.RunId;
					if (text != null && c.QuestAdventure == null && !c.QuestDungeonMenu)
					{
						RaidRun raidRun = runs.Find(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), text, Clock.GetUtcNow());
						if (raidRun != null && raidRun.Paid && raidRun.State == RaidRun.Status.Fighting && raidRun.Pvf.IsPrey)
						{
							RaidRun.Member member = raidRun.Find(valueOrDefault2);
							if ((object)member != null && !member.Expired && !member.DisconnectedAt.HasValue && member.Connection == c.ConnectionId && c.QuestTownId == preyTravel.Town && c.QuestTownArea == 3 && !raidRun.Battles.ContainsKey(member.Party))
							{
								return raidRun.Phase?.PreyMerchantAvailable(Clock.GetUtcNow()) ?? false;
							}
						}
						return false;
					}
				}
			}
		}
		return false;
	}

	private async Task<bool> SeedPreyReturnWorld(RaidRun run, GameConnectionState c, CancellationToken ct)
	{
		if (!run.Pvf.IsPrey || run.Phase == null)
		{
			return true;
		}
		(string, long) key = (run.Id.ToString("N"), c.ConnectionId);
		if (!deliveries.TryGetValue(key, out Delivery value))
		{
			deliveries.Add(key, value = new Delivery());
		}
		return await PublishPreyWorld(run, c, value, ct);
	}

	private async Task<bool> PublishPreyWorld(RaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		if (!run.Pvf.IsPrey || run.Phase == null)
		{
			return true;
		}
		byte[][] snapshot = Cn115RaidWorldProjection.Symbols(run.Pvf, run.Phase).Bodies;
		Dictionary<int, int> current = new Dictionary<int, int>();
		foreach (byte[] item in snapshot.Skip(1))
		{
			for (int i = 0; i < item[0]; i++)
			{
				current.Add(BinaryPrimitives.ReadInt32LittleEndian(item.AsSpan(1 + 8 * i)), BinaryPrimitives.ReadInt32LittleEndian(item.AsSpan(5 + 8 * i)));
			}
		}
		foreach (RaidWorldCn115.TimerValue timer in from t in Cn115RaidWorldProjection.Timers(run.Phase, Array.Empty<(int, int)>())
			where t.Kind == 1 && t.Key == 150
			select t)
		{
			if (!sent.Timers.TryGetValue((1, 150), out var value) || value != timer.Deadline)
			{
				if (!(await TrySend(c, 0, 583, RaidWorldCn115.EncodeTimer(timer), ct)))
				{
					return false;
				}
				sent.Timers[(1, 150)] = timer.Deadline;
			}
		}
		if (!sent.PreySymbolsInitialized)
		{
			if (!(await TrySend(c, 0, 570, snapshot[0], ct)))
			{
				return false;
			}
			sent.PreySymbolsInitialized = true;
		}
		IEnumerable<RaidWorldCn115.Symbol> source = (from p in current
			where !sent.PreySymbols.TryGetValue(p.Key, out var value2) || value2 != p.Value
			select new RaidWorldCn115.Symbol(p.Key, p.Value)).Concat(from k in sent.PreySymbols.Keys
			where !current.ContainsKey(k)
			select new RaidWorldCn115.Symbol(k, 0));
		foreach (RaidWorldCn115.Symbol[] item2 in source.OrderBy((RaidWorldCn115.Symbol p) => p.Id).Chunk(255))
		{
			if (!(await TrySend(c, 0, 570, RaidWorldCn115.EncodeSymbols(item2), ct)))
			{
				return false;
			}
		}
		sent.PreySymbols = current;
		sent.Symbols = snapshot;
		return true;
	}

	private void QueuePreyNotice(RaidRun run, RaidBattle battle, byte operation)
	{
		if (!run.Pvf.IsPrey)
		{
			return;
		}
		byte[] item = LegacyRaidWorldCn115.EncodeParticipants(new global::_003C_003Ez__ReadOnlySingleElementList<LegacyRaidWorldCn115.Party>(checked(new LegacyRaidWorldCn115.Party((int)battle.Profile.Id, operation, battle.Members.Select((RaidBattle.Participant p) => (ushort)p.Character).ToArray()))));
		foreach (Cn115RaidDirectory.Member item2 in raids.Find(run.Key).Members.Where(Current))
		{
			(string, long) key = (run.Id.ToString("N"), item2.Connection.ConnectionId);
			if (!deliveries.TryGetValue(key, out Delivery value))
			{
				deliveries.Add(key, value = new Delivery());
			}
			value.PreyNotices.Enqueue(item);
		}
	}

	public async Task HandlePreyOrderAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!Owns(c))
		{
			return;
		}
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
			if (!OwnedRun(c, text).Pvf.IsPrey)
			{
				return;
			}
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 1635, frame.Span.Slice(13), encrypt: false);
			PreyCn115.Mark mark = PreyCn115.ParseMark(array);
			long character = c.Session.SelectedCharacterId.Value;
			string key = $"prey-order:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			SpecialDungeonCommitResult saved = runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, character), text, key, array, Clock.GetUtcNow(), delegate(RaidRun next)
			{
				if (!next.SetPreyOrder(character, mark.Operation, mark.Party, mark.Area))
				{
					throw new InvalidDataException("Prey mark is not allowed by the current raid");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			});
			if ((object)saved != null)
			{
				await Publish(OwnedRun(c, text), ct);
				await TrySend(c, 1, 1635, saved.Response, ct);
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is DbException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Prey mark rejected: " + ex.Message, c.ConnectionId);
		}
	}

	private async Task PublishPreyOrders(RaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		if (!run.Pvf.IsPrey)
		{
			return;
		}
		for (int party = 0; party < run.Rules.MaximumParties; party++)
		{
			int area = ((run.State == RaidRun.Status.Fighting) ? run.PreyOrders.GetValueOrDefault(party) : 0);
			if (!sent.PreyOrders.TryGetValue(party, out var value) || value != area)
			{
				if (!(await TrySend(c, 0, 1583, PreyCn115.EncodeMark(new PreyCn115.Mark((area != 0) ? 1 : 2, party, area)), ct)))
				{
					break;
				}
				sent.PreyOrders[party] = area;
			}
		}
	}

	private async Task<bool> HandlePreyTown(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (preyTravel == null || adventure == null)
		{
			return raid.RunId != null;
		}
		if (raid.RunId == null && (!pending.TryGetValue(raid.Key, out Pending value) || !value.Ready || value.Cancelled))
		{
			return false;
		}
		try
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length != 45)
			{
				return true;
			}
			byte[] body = Cn115PacketCipher.Transform(cn115KeyMaterial, 36, frame.Span.Slice(13), encrypt: false);
			if (!Cn115TownMovementRequests.TryParseSetUserArea(body, out var move) || !adventure.CanMoveLegacyTown(c, move) || move.TownId != preyTravel.Town || c.QuestTownId != preyTravel.Town)
			{
				return true;
			}
			string id = raid.RunId;
			if (id == null)
			{
				if (move.AreaId == 3 && c.QuestTownArea == preyTravel.Waiting)
				{
					pending[raid.Key].ShipReady[c.Session.SelectedCharacterId.Value] = c.ConnectionId;
					await ProcessPending(ct);
				}
				return true;
			}
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			await Advance(id, owner, ct);
			RaidRun raidRun = OwnedRun(c, id);
			bool flag = raidRun.HasResult;
			if (flag)
			{
				uint areaId = move.AreaId;
				bool flag2 = areaId <= 1;
				flag = flag2;
			}
			if (flag)
			{
				return await HandleLeaveAsync(c, frame, ct, 36);
			}
			if (checked(raidRun.State != RaidRun.Status.Fighting || c.QuestAdventure != null || !preyTravel.IsDeck((int)c.QuestTownArea) || !preyTravel.IsDeck((int)move.AreaId) || !preyTravel.CanMove((int)c.QuestTownArea, (int)move.AreaId)))
			{
				return true;
			}
			string key = $"prey-town:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(owner, id, key, body, Clock.GetUtcNow(), (RaidRun _) => new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>()));
			if ((object)specialDungeonCommitResult == null)
			{
				return true;
			}
			if (!specialDungeonCommitResult.Replayed)
			{
				townDeliveries[c.ConnectionId] = new TownDelivery(c, owner.Account, owner.Character, move, id);
			}
			await RetryTowns(ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Prey C36 rejected: " + ex.Message, c.ConnectionId);
		}
		return true;
	}

	private bool PreyViewReady(RaidRun run, GameConnectionState c)
	{
		if (deliveries.TryGetValue((run.Id.ToString("N"), c.ConnectionId), out Delivery value))
		{
			if (((ReadOnlySpan<byte>)value.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)RaidCommandCn115.EncodeState(raids.Find(run.Key).NativeState, raids.Find(run.Key).NativePhase)))
			{
				goto IL_00b1;
			}
			if (run.HasResult && value.State.Length == 2 && value.State[1] == run.PhaseIndex)
			{
				byte b = value.State[0];
				if (b >= 2 && b <= 6)
				{
					goto IL_00b1;
				}
			}
		}
		return false;
		IL_00b1:
		return value.Symbols != null;
	}

	private void QueuePreyReturn(RaidRun run, GameConnectionState c, bool force = false)
	{
		if (preyTravel == null || !run.Pvf.IsPrey || !run.Paid || c.QuestAdventure != null)
		{
			return;
		}
		RaidRun.Member member = run.Find(c.Session.SelectedCharacterId.Value);
		if ((object)member == null || member.Expired || member.DisconnectedAt.HasValue || member.Party <= 0 || member.Connection != c.ConnectionId)
		{
			return;
		}
		RaidTownPosition raidTownPosition = preyTravel.Return(run);
		bool flag = c.QuestTownId == raidTownPosition.TownId && preyTravel.IsDeck(checked((int)c.QuestTownArea));
		if (!force)
		{
			bool num;
			if (raidTownPosition.AreaId != 3)
			{
				if (c.QuestTownId != raidTownPosition.TownId)
				{
					goto IL_014f;
				}
				num = c.QuestTownArea == raidTownPosition.AreaId;
			}
			else
			{
				num = flag;
			}
			if (num)
			{
				return;
			}
		}
		goto IL_014f;
		IL_014f:
		townDeliveries[c.ConnectionId] = new TownDelivery(c, member.Account, member.Character, checked(new Cn115TownAreaRequest((uint)raidTownPosition.TownId, (uint)raidTownPosition.AreaId, (ushort)raidTownPosition.X, (ushort)raidTownPosition.Y, 0, Array.Empty<byte>())), run.Id.ToString("N"), Initialize: true);
	}

	private List<Room> PreparePreyArrivals(RaidRun run, DateTimeOffset now)
	{
		List<Room> list = new List<Room>();
		checked
		{
			if (run.Pvf.IsPrey)
			{
				RaidPhase phase = run.Phase;
				if (phase != null && preyTravel != null && adventure != null)
				{
					RaidPhase.Effect[] array = phase.TakeEffects("prey arrival");
					RaidPhase.Effect[] array2 = array;
					foreach (RaidPhase.Effect effect in array2)
					{
						if (run.State != RaidRun.Status.Fighting || effect.Dungeon == 0 || phase.PreyAreaDungeon(effect.Value) != effect.Dungeon)
						{
							continue;
						}
						bool flag = false;
						bool num = effect == array.Last() && effect.AtMilliseconds > 0 && phase.Symbol("slenikon from area") == effect.Value && now.ToUnixTimeSeconds() < phase.Symbol("slenikon arrival time");
						int deck = PvfPreyTravel.BoardingDeck(phase, effect.Dungeon);
						if (num)
						{
							foreach (byte party in (from m in run.Members
								where !m.Expired && m.Party > 0
								select m.Party).Distinct().Order())
							{
								if (run.Battles.ContainsKey(party) || rooms.ContainsKey((run.Id.ToString("N"), party)))
								{
									continue;
								}
								Cn115RaidDirectory.Snapshot roster = raids.Find(run.Key);
								Cn115RaidDirectory.Member[] array3 = (from m in run.Members
									where !m.Expired && m.Party == party
									select roster.Members.Single((Cn115RaidDirectory.Member r) => r.Character == m.Character)).ToArray();
								if (array3.Any(delegate(Cn115RaidDirectory.Member m)
								{
									if (Current(m))
									{
										RaidRun.Member member2 = run.Find(m.Character);
										if ((object)member2 != null && !member2.DisconnectedAt.HasValue && member2.Connection == m.Connection.ConnectionId && !townDeliveries.ContainsKey(m.Connection.ConnectionId) && m.Connection.QuestAdventure == null && !m.Connection.QuestDungeonMenu && !m.Connection.PendingReturnTownCharacterId.HasValue && m.Connection.QuestTownId == preyTravel.Town)
										{
											return m.Connection.QuestTownArea != deck;
										}
									}
									return true;
								}))
								{
									continue;
								}
								long actor = run.PartyLeader(party);
								if (run.CanEnter(actor, effect.Dungeon, now))
								{
									int num2 = Random(mazeCount(effect.Dungeon));
									PvfLegacyRaidScene pvfLegacyRaidScene = scene(run.Pvf, effect.Dungeon, num2, Random(choices(effect.Dungeon, num2)));
									Cn115RaidDirectory.Member[] array4 = array3;
									foreach (Cn115RaidDirectory.Member member in array4)
									{
										adventure.ValidateLegacyRaidMember(member.Connection, pvfLegacyRaidScene.Profile);
									}
									RaidBattle raidBattle = adventure.PrepareRaid(array3, pvfLegacyRaidScene.Profile, run.Id.ToString("N"), party, (int)run.Members.Max((RaidRun.Member m) => m.Character) + 1);
									if (!run.Enter(actor, effect.Dungeon, now) || !phase.EnterMap(effect.Dungeon, party, (int)raidBattle.Profile.Rooms[0].Map.MapId))
									{
										throw new InvalidDataException("Prey arrival could not acquire its island");
									}
									list.Add(new Room(raidBattle, pvfLegacyRaidScene, run.PhaseIndex));
									flag = true;
									break;
								}
							}
						}
						if (!flag)
						{
							phase.PreyDefenceMissed(effect.Value);
						}
					}
					if (array.Length != 0)
					{
						run.Advance(now, run.RewardFor(run.PhaseIndex)?.Committed ?? false);
					}
					return list;
				}
			}
			return list;
		}
	}

	private void RestoreLegacyTown(RaidRun run, GameConnectionState c, long character)
	{
		if (!run.Pvf.IsPrey || preyTravel == null)
		{
			RestoreFiendWarTown(run, c, character);
			return;
		}
		RaidTownPosition raidTownPosition = preyTravel.Return(run);
		checked
		{
			c.QuestTownId = (uint)raidTownPosition.TownId;
			c.QuestTownArea = (uint)raidTownPosition.AreaId;
			c.QuestTownX = (ushort)raidTownPosition.X;
			c.QuestTownY = (ushort)raidTownPosition.Y;
		}
	}

	public void AttachRewards(SqliteInventoryStore inventory, Cn115ContentRewards rewards)
	{
		Awards = new Cn115LegacyRaidAwards(runs, inventory, rewards);
	}

	private ResultDelivery ResultFor(RaidRun run, GameConnectionState c)
	{
		(string, long, int, DateTimeOffset?) key = (run.Id.ToString("N"), c.ConnectionId, run.PhaseIndex, run.ResultStartedAt);
		if (!results.TryGetValue(key, out ResultDelivery value))
		{
			results.Add(key, value = new ResultDelivery());
		}
		return value;
	}

	public async Task HandleMovieAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!Owns(c) || frame.Length != 21)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || c.QuestAdventure != null || c.Disconnected.IsCancellationRequested)
		{
			return;
		}
		string text = raids.Find(c)?.RunId;
		if (text == null)
		{
			return;
		}
		try
		{
			RaidRun raidRun = OwnedRun(c, text);
			if (!raidRun.HasResult)
			{
				return;
			}
			ResultDelivery sent = ResultFor(raidRun, c);
			if (!sent.Report || !sent.Movie || sent.Waiting || raidRun.MovieFinished.Contains(c.Session.SelectedCharacterId.Value))
			{
				return;
			}
			if (RaidResultCn115.ParseMovie(Cn115PacketCipher.Transform(cn115KeyMaterial, 651, frame.Span.Slice(13), encrypt: false)) == 0)
			{
				bool flag = !sent.Skip;
				if (flag)
				{
					flag = await TrySend(c, 0, 586, Array.Empty<byte>(), ct);
				}
				if (flag)
				{
					sent.Skip = true;
				}
				return;
			}
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			string key = $"movie:{raidRun.PhaseIndex}:{raidRun.ResultStartedAt.Value.ToUnixTimeMilliseconds()}:{owner.Character}";
			if ((object)runs.Execute(owner, text, key, new byte[1] { 1 }, Clock.GetUtcNow(), delegate(RaidRun next)
			{
				if (!next.FinishMovie(owner.Character))
				{
					throw new InvalidDataException("Legacy movie owner changed");
				}
				next.Advance(Clock.GetUtcNow(), next.RewardFor(next.PhaseIndex)?.Committed ?? false);
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null)
			{
				await Publish(OwnedRun(c, text), ct);
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "C651 rejected: " + ex.Message, c.ConnectionId);
		}
	}

	private RaidRun CommitAwards(RaidRun run)
	{
		if (run.State == RaidRun.Status.PhaseResult && Awards != null)
		{
			RaidRun.PhaseReward? phaseReward = run.RewardFor(run.PhaseIndex);
			if ((object)phaseReward == null || !phaseReward.Committed)
			{
				RaidRun.Member member = run.Members.First();
				SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
				string id = run.Id.ToString("N");
				Awards.Complete(actor, id, Clock.GetUtcNow(), System.Random.Shared);
				return runs.Find(actor, id, Clock.GetUtcNow());
			}
		}
		return run;
	}

	private async Task<bool> PublishResult(RaidRun run, GameConnectionState c, Delivery delivery, CancellationToken ct)
	{
		if (!run.HasResult)
		{
			return false;
		}
		ResultDelivery sent = ResultFor(run, c);
		sbyte phase;
		checked
		{
			phase = (sbyte)run.PhaseIndex;
			if (c.QuestAdventure != null || c.PendingReturnTownCharacterId.HasValue || townDeliveries.ContainsKey(c.ConnectionId))
			{
				return true;
			}
			if (!run.MovieFinished.Contains(c.Session.SelectedCharacterId.Value))
			{
				uint elapsed = (uint)Math.Clamp((run.ResultStartedAt.Value - run.PhaseStartedAt).TotalSeconds, 0.0, 4294967295.0);
				if (!sent.Report)
				{
					if (!(await TrySend(c, 0, 588, projection.Result(run.State != RaidRun.Status.Failed, phase, elapsed), ct)))
					{
						return true;
					}
					sent.Report = true;
				}
				if (await State(3))
				{
					sent.Movie = true;
				}
				return true;
			}
			if (run.State == RaidRun.Status.Failed)
			{
				if (await State(6))
				{
					sent.Waiting = true;
				}
				return true;
			}
			RaidRun.PhaseReward? phaseReward = run.RewardFor(run.PhaseIndex);
			if ((object)phaseReward == null || !phaseReward.Committed || Awards == null)
			{
				return true;
			}
			if (run.Pvf.IsPrey && run.PhaseIndex == 0)
			{
				sent.Cards = true;
				if (run.State == RaidRun.Status.Intermission)
				{
					await State(5);
				}
				return true;
			}
		}
		bool flag3;
		if (!sent.Cards)
		{
			try
			{
				if (Auction != null && run.Pvf.HasAuction(run.Rules.Mode, run.Chaos) && run.PhaseIndex == run.Rules.Phases.Length - 1)
				{
					bool flag = run.State != RaidRun.Status.Succeeded || run.Auction == null;
					if (!flag)
					{
						flag = !(await PublishAuctionModel(run, c, sent, ct));
					}
					if (flag)
					{
						return true;
					}
				}
				if (run.Pvf.IsFiendWar)
				{
					DateTimeOffset? cardOpenedAt = sent.CardOpenedAt;
					if (!cardOpenedAt.HasValue)
					{
						if (!(await State(4)))
						{
							return true;
						}
						sent.CardOpenedAt = Clock.GetUtcNow();
						return true;
					}
					if (Clock.GetUtcNow() < sent.CardOpenedAt.Value.AddSeconds(3.0))
					{
						return true;
					}
				}
				if (!sent.Inventory)
				{
					await projection.RewardInventory(c, ct);
					sent.Inventory = true;
				}
				byte[][] cards = projection.Cards(Awards.Read(run, run.PhaseIndex), run.Pvf.IsFiendWar ? c.Session.SelectedCharacterId : ((long?)null));
				while (sent.NextCard < cards.Length)
				{
					if (!(await TrySend(c, 0, 587, cards[sent.NextCard], ct)))
					{
						return true;
					}
					sent.NextCard++;
				}
				if (await State(4))
				{
					sent.Cards = true;
					if (run.Pvf.IsPrey)
					{
						sent.CardOpenedAt = Clock.GetUtcNow();
					}
					bool flag = run.State == RaidRun.Status.Succeeded;
					if (flag)
					{
						PvfRaidKind kind = run.Pvf.Kind;
						bool flag2 = (uint)kind <= 1u;
						flag = flag2;
					}
					flag3 = flag;
					if (flag3)
					{
						flag3 = await State(6);
					}
					if (flag3)
					{
						sent.Waiting = true;
					}
				}
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Committed cards retained: " + ex.Message, c.ConnectionId);
			}
			return true;
		}
		if (run.State == RaidRun.Status.Intermission)
		{
			await State(5);
		}
		flag3 = run.State == RaidRun.Status.Succeeded;
		if (flag3)
		{
			PvfRaidKind kind = run.Pvf.Kind;
			bool flag = (uint)kind <= 1u;
			flag3 = flag;
		}
		if (flag3 && await State(6))
		{
			sent.Waiting = true;
		}
		if (run.Pvf.IsPrey && run.State == RaidRun.Status.Succeeded)
		{
			DateTimeOffset? cardOpenedAt = sent.CardOpenedAt;
			if (cardOpenedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = cardOpenedAt.GetValueOrDefault();
				if (Clock.GetUtcNow() >= valueOrDefault + PreyCardPresentation && preyTravel != null && c.QuestTownId == preyTravel.Town && c.QuestTownArea == preyTravel.Waiting && await State(6))
				{
					sent.Waiting = true;
				}
			}
		}
		return true;
		async Task<bool> State(byte state)
		{
			byte[] body = RaidCommandCn115.EncodeState(state, phase);
			if (!((ReadOnlySpan<byte>)delivery.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				if (!(await TrySend(c, 0, 574, body, ct)))
				{
					return false;
				}
				delivery.State = body;
			}
			if (run.Pvf.IsFiendWar && state != 4)
			{
				byte[] fiend = FiendWarCn115.EncodeState(state, checked((byte)phase), run.State != RaidRun.Status.Failed);
				if (!((ReadOnlySpan<byte>)sent.FiendState.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)fiend))
				{
					if (!(await TrySend(c, 0, 1511, fiend, ct)))
					{
						return false;
					}
					sent.FiendState = fiend;
				}
			}
			return true;
		}
	}

	private async Task CloseFailed(RaidRun run, CancellationToken ct)
	{
		if (run.State != RaidRun.Status.Failed || !run.Members.All((RaidRun.Member m) => m.Expired || run.Released.Contains(m.Character) || (m.Connection > 0 && results.TryGetValue((run.Id.ToString("N"), m.Connection, run.PhaseIndex, run.ResultStartedAt), out ResultDelivery value) && value.Waiting)))
		{
			return;
		}
		RaidRun.Member member = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		string text = run.Id.ToString("N");
		if ((object)runs.Execute(actor, text, "failed-result-closed", new byte[1] { 1 }, Clock.GetUtcNow(), delegate(RaidRun next)
		{
			if (!next.Close())
			{
				throw new InvalidDataException("Legacy failure changed");
			}
			return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot recruitment = raids.ReturnToRecruitment(runs.Find(actor, text, Clock.GetUtcNow()));
		active.Remove(text);
		if ((object)recruitment == null)
		{
			return;
		}
		foreach (Cn115RaidDirectory.Member member2 in recruitment.Members.Where(Current))
		{
			await TrySend(member2.Connection, 0, 578, RaidRosterCn115.EncodeFull(projection.Record(recruitment)), ct);
			await TrySend(member2.Connection, 0, 574, RaidCommandCn115.EncodeState(0, -1), ct);
		}
	}

	private byte[] FiendRoster(RaidRun run, Cn115RaidDirectory.Snapshot raid)
	{
		string key = run.Id.ToString("N");
		RosterMemberVersion[] array = raid.Members.Select((Cn115RaidDirectory.Member m) => new RosterMemberVersion(m.Character, m.Connection?.ConnectionId ?? 0, m.Connection?.QuestTownId, m.Connection?.QuestTownArea ?? 0, m.Connection?.CharacterProjectionRevision ?? 0)).ToArray();
		if (fiendRosters.TryGetValue(key, out RosterProjection value) && value.Revision == raid.Revision && value.Expires > Clock.GetUtcNow() && value.Members.SequenceEqual(array))
		{
			return value.Body;
		}
		byte[] array2 = RaidRosterCn115.EncodeFull(projection.Record(raid));
		string[] array3 = (from p in fiendRosters
			where p.Value.Expires <= Clock.GetUtcNow()
			select p.Key).ToArray();
		foreach (string key2 in array3)
		{
			fiendRosters.Remove(key2);
		}
		fiendRosters[key] = new RosterProjection(raid.Revision, array, array2, Clock.GetUtcNow().AddSeconds(1.0));
		return array2;
	}

	private async Task<bool> HandleLinkedBattleReturn(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Owns(c))
		{
			string id = raids.Find(c)?.RunId;
			if (id != null)
			{
				byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && adventure != null)
				{
					try
					{
						RaidRun run = OwnedRun(c, id);
						PvfRaidKind kind = run.Pvf.Kind;
						bool flag = (uint)kind <= 1u;
						bool flag2 = !flag;
						RaidRun.Status state;
						if (!flag2)
						{
							state = run.State;
							bool flag3 = (((uint)(state - 2) <= 2u || state == RaidRun.Status.Succeeded) ? true : false);
							flag2 = !flag3;
						}
						if (flag2)
						{
							return false;
						}
						if (frame.Length != 29)
						{
							return true;
						}
						byte[] body = Cn115PacketCipher.Transform(cn115KeyMaterial, 72, frame.Span.Slice(13), encrypt: false);
						byte b = body[0];
						flag2 = (uint)(b - 1) <= 1u;
						if (!flag2 || body[1] != 2 || body[2] != 1)
						{
							return true;
						}
						SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
						await Advance(id, owner, ct);
						run = OwnedRun(c, id);
						state = run.State;
						if (((uint)(state - 2) > 2u && state != RaidRun.Status.Succeeded) || 1 == 0)
						{
							return false;
						}
						if (run.Battles.ContainsKey(run.Find(owner.Character).Party))
						{
							return true;
						}
						if (run.State != RaidRun.Status.Fighting)
						{
							if (run.HasResult)
							{
								QuestAdventureState state2 = c.QuestAdventure;
								if (state2 != null && state2.Loaded && state2.Clear)
								{
									RaidBattle raid = state2.Raid;
									if (raid != null && rooms.TryGetValue((id, raid.Party), out Room value) && value.Battle == raid && value.Phase == run.PhaseIndex && raid.Members.Any((RaidBattle.Participant p) => p.Connection == c && p.State == state2))
									{
										goto IL_0447;
									}
								}
							}
							return false;
						}
						goto IL_0447;
						IL_0447:
						await adventure.AcknowledgeLegionResult(c, body[0], body[1], ct);
						if (body[0] == 2)
						{
							return true;
						}
						if (rooms.TryGetValue((id, run.Find(owner.Character).Party), out Room value2))
						{
							value2.ReturnAt = Clock.GetUtcNow();
							if (run.Pvf.IsOzma)
							{
								value2.NavigationRetreat = true;
							}
						}
						await RetryRooms(ct);
						if (run.HasResult)
						{
							await Publish(OwnedRun(c, id), ct);
						}
						return true;
					}
					catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is IOException || ex is DbException) ? 1 : 0) != 0)
					{
						log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Linked C72 return retained: " + ex.Message, c.ConnectionId);
						return true;
					}
				}
			}
		}
		return false;
	}

	private async Task<bool> PublishSirocoWorld(RaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		if (run.Pvf.Kind == PvfRaidKind.Siroco)
		{
			RaidPhase phase = run.Phase;
			if (phase != null)
			{
				if (sent.SirocoSymbolPhase != run.PhaseIndex)
				{
					if (!(await TrySend(c, 0, 570, RaidWorldCn115.EncodeSymbols(Array.Empty<RaidWorldCn115.Symbol>(), reset: true), ct)))
					{
						return false;
					}
					sent.SirocoSymbolPhase = run.PhaseIndex;
					sent.SirocoSymbols.Clear();
					sent.SirocoSets.Clear();
				}
				Dictionary<string, int> view = phase.Symbols.ToDictionary<KeyValuePair<string, int>, string, int>((KeyValuePair<string, int> p) => p.Key, (KeyValuePair<string, int> p) => p.Value);
				if (run.SirocoSinglePlayer)
				{
					QuestAdventureState state = c.QuestAdventure;
					if (state != null)
					{
						RaidBattle raid = state.Raid;
						if (raid != null && state.Loaded && raid.RunId == run.Id.ToString("N") && run.Battles.GetValueOrDefault(raid.Party) == (int)state.Profile.Id && rooms.TryGetValue((raid.RunId, raid.Party), out Room value) && value.Phase == run.PhaseIndex && state.CurrentRoom.Map.MapId == state.Profile.ClearMap && phase.Rules.Dungeons.Any((RaidRules.Dungeon d) => d.Id == state.Profile.Id && d.Type == "gate of rule"))
						{
							string defeat = phase.BossDefeatSymbol((int)state.Profile.Id);
							if (defeat != null && phase.Symbol(defeat) == 1)
							{
								foreach (string item in from s in phase.Rules.Rules.Where((RaidRules.Rule r) => r.Trigger.Any((PvfSection s) => s.Name == defeat) && r.Trigger.Any((PvfSection s) => s.Name == "on change symbol")).SelectMany((RaidRules.Rule r) => r.Trigger)
									where s.Name.EndsWith(" kill boss monster", StringComparison.Ordinal) && s.Integers.SequenceEqual(new int[1] { 1 })
									select s.Name)
								{
									view[item] = 1;
								}
							}
						}
					}
				}
				foreach (KeyValuePair<string, int> item2 in run.Pvf.Symbols.Where<KeyValuePair<string, int>>((KeyValuePair<string, int> p) => sent.SirocoSymbols.ContainsKey(p.Value) && !view.ContainsKey(p.Key)))
				{
					view[item2.Key] = 0;
				}
				KeyValuePair<string, int>[] source = (from p in view
					where run.Pvf.Symbols.ContainsKey(p.Key)
					where !sent.SirocoSymbols.TryGetValue(run.Pvf.Symbols[p.Key], out var value2) || value2 != p.Value || phase.AuthoredSets.GetValueOrDefault(p.Key) != sent.SirocoSets.GetValueOrDefault(p.Key)
					orderby run.Pvf.Symbols[p.Key]
					select p).ToArray();
				foreach (KeyValuePair<string, int>[] chunk in source.Chunk(255))
				{
					if (!(await TrySend(c, 0, 570, RaidWorldCn115.EncodeSymbols(chunk.Select((KeyValuePair<string, int> p) => new RaidWorldCn115.Symbol(run.Pvf.Symbols[p.Key], p.Value)).ToArray()), ct)))
					{
						return false;
					}
					KeyValuePair<string, int>[] array = chunk;
					for (int num = 0; num < array.Length; num++)
					{
						KeyValuePair<string, int> keyValuePair = array[num];
						sent.SirocoSymbols[run.Pvf.Symbols[keyValuePair.Key]] = keyValuePair.Value;
						sent.SirocoSets[keyValuePair.Key] = phase.AuthoredSets.GetValueOrDefault(keyValuePair.Key);
					}
				}
				return true;
			}
		}
		return true;
	}

	private async Task<bool> HandleTownRequest(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Owns(c))
		{
			Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
			if ((object)snapshot != null)
			{
				if (catalogs[snapshot.Options.Raid].IsPrey)
				{
					return await HandlePreyTown(c, snapshot, frame, ct);
				}
				PvfRaidKind kind = catalogs[snapshot.Options.Raid].Kind;
				if ((uint)kind <= 1u)
				{
					string runId = snapshot.RunId;
					if (runId != null && OwnedRun(c, runId).HasResult)
					{
						RaidRun run = OwnedRun(c, runId);
						if (adventure != null)
						{
							byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
							if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length == 45 && ResultFor(run, c).Waiting && Cn115TownMovementRequests.TryParseSetUserArea(Cn115PacketCipher.Transform(cn115KeyMaterial, 36, frame.Span.Slice(13), encrypt: false), out var request) && request.TownId == c.QuestTownId && request.AreaId == c.QuestTownArea && request.AreaId == 2 && adventure.CanMoveLegacyTown(c, request))
							{
								townDeliveries[c.ConnectionId] = new TownDelivery(c, c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, request);
								await RetryTowns(ct);
								return true;
							}
						}
						return await HandleLeaveAsync(c, frame, ct, 36);
					}
				}
				if (!catalogs[snapshot.Options.Raid].IsFiendWar)
				{
					return false;
				}
				string id = snapshot.RunId;
				if (id == null)
				{
					return false;
				}
				Stopwatch elapsed = Stopwatch.StartNew();
				long validated = 0L;
				long advanced = 0L;
				long committedAt = 0L;
				long arrived = 0L;
				try
				{
					if (adventure == null || OperationGate == null)
					{
						goto IL_04c9;
					}
					byte[] cn115KeyMaterial2 = c.Cn115KeyMaterial;
					if (cn115KeyMaterial2 == null || cn115KeyMaterial2.Length != 334 || frame.Length != 45)
					{
						goto IL_04c9;
					}
					byte[] body = Cn115PacketCipher.Transform(cn115KeyMaterial2, 36, frame.Span.Slice(13), encrypt: false);
					if (!Cn115TownMovementRequests.TryParseSetUserArea(body, out var request2) || !adventure.CanMoveLegacyTown(c, request2))
					{
						return true;
					}
					validated = elapsed.ElapsedMilliseconds;
					SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
					await Advance(id, owner, ct);
					RaidRun raidRun = OwnedRun(c, id);
					advanced = elapsed.ElapsedMilliseconds;
					bool flag = raidRun.HasResult;
					uint areaId;
					bool flag2;
					if (flag)
					{
						areaId = request2.AreaId;
						flag2 = areaId <= 1;
						flag = flag2;
					}
					if (flag)
					{
						return await HandleLeaveAsync(c, frame, ct, 36);
					}
					FiendWarRules.Variant rules = raidRun.Pvf.FiendWarVariant(raidRun.IsSolo);
					RaidRun.Member member = raidRun.Find(owner.Character);
					areaId = request2.AreaId;
					flag = areaId <= 1;
					flag2 = flag;
					if (!flag2)
					{
						uint questTownArea = c.QuestTownArea;
						bool flag3 = questTownArea <= 1;
						flag2 = flag3;
					}
					bool supplyVisit = flag2;
					if (raidRun.State != RaidRun.Status.Fighting || c.QuestAdventure != null || c.QuestDungeonMenu || request2.TownId != rules.Town || c.QuestTownId != rules.Town || request2.AreaId > int.MaxValue || (!supplyVisit && c.QuestTownArea != raidRun.FiendWarAreaFor(member.Party)))
					{
						return true;
					}
					string key = $"town:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
					SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(owner, id, key, body, Clock.GetUtcNow(), checked(delegate(RaidRun next)
					{
						int num = (int)request2.AreaId;
						if (supplyVisit)
						{
							if (!next.VisitFiendWarTown(owner.Character, (int)c.QuestTownArea, new RaidTownPosition(rules.Town, num, request2.X, request2.Y), Clock.GetUtcNow()))
							{
								throw new InvalidDataException("Fiend War supply visit requires the owned base gate");
							}
							return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}
						if (num != next.FiendWarAreaFor(member.Party) && !next.MoveFiendWar(owner.Character, num, Clock.GetUtcNow()))
						{
							throw new InvalidDataException("Fiend War movement is blocked by the current world");
						}
						next.RememberFiendWarPosition(owner.Character, new RaidTownPosition((int)request2.TownId, num, request2.X, request2.Y));
						return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}));
					if ((object)specialDungeonCommitResult == null)
					{
						return true;
					}
					committedAt = elapsed.ElapsedMilliseconds;
					if (specialDungeonCommitResult.Replayed)
					{
						await RetryTowns(ct);
						return true;
					}
					townDeliveries[c.ConnectionId] = new TownDelivery(c, owner.Account, owner.Character, request2);
					await RetryTowns(ct);
					arrived = elapsed.ElapsedMilliseconds;
					await Publish(OwnedRun(c, id), ct);
					await EnterWorldEncounters(OwnedRun(c, id), ct);
					goto end_IL_0489;
					IL_04c9:
					return true;
					end_IL_0489:;
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "C36 rejected: " + ex.Message, c.ConnectionId);
				}
				finally
				{
					if (elapsed.ElapsedMilliseconds >= 250)
					{
						log.Write(ProtocolLogLevel.Info, "LEGACY-RAID", $"Slow C36 checkpoints(ms) validate={validated} advance={advanced} commit={committedAt} arrival={arrived} total={elapsed.ElapsedMilliseconds}", c.ConnectionId);
					}
				}
				return true;
			}
		}
		return false;
	}

	private async Task RetryTowns(CancellationToken ct)
	{
		KeyValuePair<long, TownDelivery>[] array = townDeliveries.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<long, TownDelivery> pair = array[i];
			TownDelivery item = pair.Value;
			GameConnectionState c = item.Connection;
			if (c.Disconnected.IsCancellationRequested || c.Session.AccountId != item.Account || c.Session.SelectedCharacterId != item.Character)
			{
				townDeliveries.Remove(pair.Key);
				continue;
			}
			try
			{
				string preyRun = item.PreyRun;
				if (preyRun == null)
				{
					goto IL_0266;
				}
				RaidRun raidRun = runs.Find(new SpecialDungeonOwner(item.Account, item.Character), preyRun, Clock.GetUtcNow());
				if (raidRun == null || !PreyViewReady(raidRun, c))
				{
					continue;
				}
				if (item.Initialize)
				{
					await Cn115TownQuestRefresh.RestoreUserStateAsync(c, item.Character, ct);
				}
				goto IL_0266;
				IL_0266:
				await adventure.MoveLegacyTownAsync(c, item.Request, ct);
				townDeliveries.Remove(pair.Key);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Owned town movement retained: " + ex.Message, c.ConnectionId);
			}
		}
	}

	private async Task EnterWorldEncounters(RaidRun run, CancellationToken ct)
	{
		if (adventure == null || !run.Pvf.IsFiendWar || run.State != RaidRun.Status.Fighting)
		{
			return;
		}
		string id = run.Id.ToString("N");
		FiendWarRules.Variant rules = run.Pvf.FiendWarVariant(run.IsSolo);
		byte[] array = (from m in run.Members
			where !m.Expired && m.Party > 0
			select m.Party).Distinct().ToArray();
		foreach (byte party in array)
		{
			if (run.Battles.ContainsKey(party) || rooms.ContainsKey((id, party)))
			{
				continue;
			}
			int area = run.FiendWarAreaFor(party);
			if (!run.Phase.FiendWarHasEncounter(area))
			{
				continue;
			}
			Cn115RaidDirectory.Snapshot raid = raids.Find(run.Key);
			Cn115RaidDirectory.Member[] source = (from m in run.Members
				where !m.Expired && m.Party == party
				select raid.Members.Single((Cn115RaidDirectory.Member r) => r.Character == m.Character)).ToArray();
			if (source.Any((Cn115RaidDirectory.Member m) => !Current(m) || townDeliveries.ContainsKey(m.Connection.ConnectionId) || m.Connection.QuestAdventure != null || m.Connection.QuestDungeonMenu || m.Connection.QuestTownId != rules.Town || m.Connection.QuestTownArea != area))
			{
				continue;
			}
			GameConnectionState leader = source.SingleOrDefault((Cn115RaidDirectory.Member m) => m.Character == run.PartyLeader(party))?.Connection;
			if (leader != null)
			{
				int dungeon = rules.Areas.Single((FiendWarRules.Area a) => a.Id == area).Dungeon;
				if (run.CanEnter(leader.Session.SelectedCharacterId.Value, dungeon, Clock.GetUtcNow()))
				{
					byte difficulty = scene(run.Pvf, dungeon, run.Phase.FiendWarMaze(dungeon, run.Route), 0).Profile.Difficulty;
					string text = $"encounter:{process}:{run.PhaseIndex}:{run.Phase.Revision}:{party}:{dungeon}";
					await EnterBattle(leader, run, dungeon, difficulty, ReadOnlyMemory<byte>.Empty, Encoding.UTF8.GetBytes(text), ct, text);
					run = OwnedRun(leader, id);
				}
			}
		}
	}

	private static void RestoreFiendWarTown(RaidRun run, GameConnectionState c, long character)
	{
		checked
		{
			if (run.Pvf.IsFiendWar)
			{
				uint? questTownId = c.QuestTownId;
				if (questTownId.HasValue)
				{
					uint valueOrDefault = questTownId.GetValueOrDefault();
					RaidTownPosition raidTownPosition = run.FiendWarReturnPlacement(character, new RaidTownPosition((int)valueOrDefault, (int)c.QuestTownArea, c.QuestTownX, c.QuestTownY));
					c.QuestTownId = (uint)raidTownPosition.TownId;
					c.QuestTownArea = (uint)raidTownPosition.AreaId;
					c.QuestTownX = (ushort)raidTownPosition.X;
					c.QuestTownY = (ushort)raidTownPosition.Y;
				}
			}
		}
	}
}
