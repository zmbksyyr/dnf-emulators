using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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

public sealed partial class Cn115LegacyRaidPreparation(Cn115RaidDirectory raids, IReadOnlyDictionary<int, PvfRaidCatalog> catalogs, LegacyRaidRunStore runs, Cn115LegacyRaidAdmission admission, Cn115RaidProjection projection, IProtocolLog log) : IAsyncDisposable
{

	private sealed class Room(RaidBattle battle, PvfLegacyRaidScene scene, int phase)
	{
		public RaidBattle Battle = battle;

		public PvfLegacyRaidScene Scene = scene;

		public int Phase = phase;

		public DateTimeOffset? ReturnAt;

		public bool AcknowledgeRetreat;

		public bool NavigationRetreat;

		public HashSet<(long Character, long Connection, int Generation)> NavigationAcks = new HashSet<(long, long, int)>();

		public bool Direct;

		public GameConnectionState? CrossingAck;

		public DateTimeOffset? SirocoGroggyReady;

		public bool SirocoGroggyReported;

		public Room? OzmaReturnCandidate;

		public HashSet<(long Character, int Generation, long Connection)> OzmaDeaths = new HashSet<(long, int, long)>();

		public HashSet<(long Connection, int Room, int Layer, int Generation, ushort Actor)> OzmaBossDeaths = new HashSet<(long, int, int, int, ushort)>();

		public HashSet<(long Connection, int Room, int Layer, int Generation, ushort Actor)> SirocoBossDeaths = new HashSet<(long, int, int, int, ushort)>();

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

		public Cn110LegacyRaidLifeDeliveryR94 Life = new Cn110LegacyRaidLifeDeliveryR94();

		public HashSet<(string Encounter, int Room, int Layer, int Generation, ushort Actor)> GroundDeaths = new HashSet<(string, int, int, int, ushort)>();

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

		public Cn110LegacyRaidSymbolDeliveryR102 SymbolDelivery = new Cn110LegacyRaidSymbolDeliveryR102();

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

		public byte NetworkStage;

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
				log.Write(ProtocolLogLevel.Info, "DEATH-LATENCY", $"{operation} checkpoints(ms) {string.Join(' ', checkpoints.Select(((string Name, long Milliseconds) p) => $"{p.Name}={p.Milliseconds}"))} total={num}", connection);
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

		public bool ProgressR182;

		public byte[] FiendState = Array.Empty<byte>();

		public int NextCard;

		public DateTimeOffset? CardOpenedAt;

		public bool AuctionPreview;

		public bool AuctionMembers;

		public bool AuctionComplete;

		public int AuctionBase;

		public int AuctionStarted = -1;

		public Cn110LegacyRaidAuctionStartDeliveryR106 AuctionStart = new Cn110LegacyRaidAuctionStartDeliveryR106();

		public long AuctionRevision = -1L;

		public long AuctionWalletRevision = -1L;

		public RaidAuction.Stage? AuctionState;
	}

	private sealed record RosterMemberVersion(long Character, long Connection, uint? Town, uint Area, long Projection);

	private sealed record RosterProjection(long Revision, RosterMemberVersion[] Members, byte[] Body, DateTimeOffset Expires);

	private sealed record TownDelivery(GameConnectionState Connection, long Account, long Character, Cn115TownAreaRequest Request, string? PreyRun = null, bool Initialize = false)
	{
		public Cn110LegacyRaidTownRestoreDeliveryR108 Restore = new Cn110LegacyRaidTownRestoreDeliveryR108();
	}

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

	private readonly Dictionary<long, Cn110LegacyRaidRecruitmentDepartureDeliveryR93> recruitmentDepartures = new Dictionary<long, Cn110LegacyRaidRecruitmentDepartureDeliveryR93>();

	public Cn115LegacyRaidAuction? Auction { get; private set; }

	public Func<int, int> Random { get; set; } = System.Random.Shared.Next;

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public TimeSpan VoteLifetime { get; set; } = TimeSpan.FromSeconds(21L);

	public PvfDungeonPotionCatalog? PotionRules { get; set; }

	public Func<QuestAdventureProfile, byte[], byte[][]>? RollGround { get; set; }

	public TimeSpan PreyCardPresentation { get; set; } = TimeSpan.FromSeconds(4L);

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
					IEnumerable<RaidBattle.Participant> enumerable = (value.Scene.IndividualMovement ? raid.Members.Where((RaidBattle.Participant p) => p.Connection == c) : raid.Members);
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
			string text = $"bid:{process}:{c.ConnectionId}:{owner.Character}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if (!Auction.Bid(owner, c.ConnectionId, id, text, array[..5], request.Quick, request.Amount, Clock.GetUtcNow()))
			{
				byte[] auctionFailureBodyR1100 = projection.AuctionFailure();
				await PublishLegacyWireR1100Async(raidRun, c, "r1100:auction-failure:" + text, 1902, auctionFailureBodyR1100, () => TrySend(c, 1, 1902, auctionFailureBodyR1100, ct));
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
		return runs.Find(actor, id, Clock.GetUtcNow()) ?? run;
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
			bool flag = !sent.Cards || !sent.Waiting || sent.AuctionComplete;
			if (!flag)
			{
				flag = !(await PublishAuctionModel(run, c, sent, ct));
			}
			if (flag)
			{
				continue;
			}
			if (auction.State == RaidAuction.Stage.Preview)
			{
				bool flag2 = sent.AuctionState != auction.State;
				if (flag2)
				{
					byte[] auctionPreviewStateBodyR1100 = RaidCommandCn115.EncodeState(7, phase);
					flag2 = await PublishLegacyWireR1100Async(run, c, "r1100:auction-preview", 574, auctionPreviewStateBodyR1100, () => TrySend(c, 0, 574, auctionPreviewStateBodyR1100, ct));
				}
				if (flag2)
				{
					sent.AuctionState = auction.State;
				}
				continue;
			}
			if (auction.State == RaidAuction.Stage.Ready)
			{
				bool flag2 = sent.AuctionState != auction.State;
				if (flag2)
				{
					byte[] auctionReadyBodyR1100 = RaidCommandCn115.EncodeState(8, phase);
					flag2 = await PublishLegacyWireR1100Async(run, c, "r1100:auction-ready", 574, auctionReadyBodyR1100, () => TrySend(c, 0, 574, auctionReadyBodyR1100, ct));
				}
				if (flag2)
				{
					sent.AuctionState = auction.State;
				}
				continue;
			}
			if ((uint)(auction.State - 9) <= 1u && auction.Index >= sent.AuctionBase)
			{
				if (sent.AuctionStarted != auction.Index)
				{
					if (sent.AuctionStarted + 1 != auction.Index)
					{
						sent.AuctionPreview = false;
						continue;
					}
					Cn110RaidAuctionWirePublishR530 cn110RaidAuctionWirePublishR = await PublishLegacyAuctionWireR530Async(run, c, "start", new (ushort, byte[])[2]
					{
						(574, RaidCommandCn115.EncodeState(9, phase)),
						(2059, projection.AuctionStart(auction.Current, Auction.Minimum))
					}, (ushort opcode, byte[] body) => PublishLegacyWireR1160Async(run, c, $"r1160:auction-start:{auction.Index}:{opcode}", opcode, body, () => TrySend(c, 0, opcode, body, ct)));
					if (!cn110RaidAuctionWirePublishR.Complete)
					{
						if (cn110RaidAuctionWirePublishR.Cursor >= 1)
						{
							sent.AuctionPreview = false;
						}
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
						catch (OperationCanceledException ex2) when (Cn110LegacyRaidDeliveryR69.IsDisconnectedRecipient(ex2, c, ct))
						{
							log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Auction balance delivery retained: " + ex2.Message, c.ConnectionId);
							continue;
						}
					}
					byte[] auctionUpdateBodyR1100 = projection.AuctionUpdate(run, sent.AuctionBase, Clock.GetUtcNow());
					if (!(await PublishLegacyWireR1100Async(run, c, $"r1100:auction-update:{auction.Revision}", 1902, auctionUpdateBodyR1100, () => TrySend(c, 1, 1902, auctionUpdateBodyR1100, ct))))
					{
						continue;
					}
					sent.AuctionRevision = auction.Revision;
					if (auction.State == RaidAuction.Stage.Bidding && !ConfirmAuctionProjectionR174(run, c))
					{
						continue;
					}
				}
			}
			if ((uint)(auction.State - 10) <= 1u && sent.AuctionState != auction.State)
			{
				byte[] auctionStateBodyR1100 = RaidCommandCn115.EncodeState((byte)auction.State, phase);
				if (!(await PublishLegacyWireR1100Async(run, c, $"r1100:auction-state:{(byte)auction.State}", 574, auctionStateBodyR1100, () => TrySend(c, 0, 574, auctionStateBodyR1100, ct))))
				{
					continue;
				}
				sent.AuctionState = auction.State;
				if (auction.State >= RaidAuction.Stage.Bidding && !ConfirmAuctionProjectionR174(run, c))
				{
					continue;
				}
			}
			if (auction.State == RaidAuction.Stage.Complete && ConfirmLegacyResultR168(run, c, auction: true))
			{
				sent.AuctionComplete = true;
			}
		}
		if (auction.State != RaidAuction.Stage.Complete || !run.Members.All((RaidRun.Member m) => m.Expired || (run.Released.Contains(m.Character) && run.DepartureDeliveredR370(m.Character)) || (m.Connection > 0 && run.ResultDeliveredR370(m.Character, auction: true) && results.TryGetValue((id, m.Connection, run.PhaseIndex, run.ResultStartedAt), out ResultDelivery value) && value.AuctionComplete)))
		{
			return;
		}
		RaidRun.Member member2 = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member2.Account, member2.Character);
		if ((object)runs.Execute(actor, id, "auction-delivered", new byte[1] { 1 }, Clock.GetUtcNow(), (RaidRun next) =>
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
		if (run.State == RaidRun.Status.Closed)
		{
			Cn115RaidDirectory.Snapshot snapshot2 = raids.ReturnToRecruitment(run);
			active.Remove(id);
			(string, long)[] array = deliveries.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
			foreach ((string, long) key in array)
			{
				deliveries.Remove(key);
			}
			(string, long, int, DateTimeOffset?)[] array2 = results.Keys.Where(((string Run, long Connection, int Phase, DateTimeOffset? Started) k) => k.Run == id).ToArray();
			foreach ((string, long, int, DateTimeOffset?) key2 in array2)
			{
				results.Remove(key2);
			}
			if ((object)snapshot2 != null)
			{
				await DeliverRecruitmentDepartureR93(snapshot2, ct);
			}
		}
	}

	private async Task DeliverRecruitmentDepartureR93(Cn115RaidDirectory.Snapshot recruitment, CancellationToken ct)
	{
		byte[] roster = RaidRosterCn115.EncodeFull(projection.Record(recruitment));
		byte[] waiting = RaidCommandCn115.EncodeState(0, -1);
		foreach (Cn115RaidDirectory.Member member in recruitment.Members.Where(Current))
		{
			long connection = member.Connection.ConnectionId;
			Cn110LegacyRaidRecruitmentDepartureDeliveryR93 cn110LegacyRaidRecruitmentDepartureDeliveryR = new Cn110LegacyRaidRecruitmentDepartureDeliveryR93(member.Connection, roster, waiting);
			recruitmentDepartures[connection] = cn110LegacyRaidRecruitmentDepartureDeliveryR;
			if (await cn110LegacyRaidRecruitmentDepartureDeliveryR.PublishAsync((byte[] body) => TrySend(member.Connection, 0, 578, body, ct), (byte[] body) => TrySend(member.Connection, 0, 574, body, ct)))
			{
				recruitmentDepartures.Remove(connection);
			}
		}
		Schedule();
	}

	private async Task RetryRecruitmentDeparturesR93(CancellationToken ct)
	{
		KeyValuePair<long, Cn110LegacyRaidRecruitmentDepartureDeliveryR93>[] array = recruitmentDepartures.ToArray();
		KeyValuePair<long, Cn110LegacyRaidRecruitmentDepartureDeliveryR93>[] array2 = array;
		for (int i = 0; i < array2.Length; i++)
		{
			KeyValuePair<long, Cn110LegacyRaidRecruitmentDepartureDeliveryR93> entry = array2[i];
			Cn110LegacyRaidRecruitmentDepartureDeliveryR93 value = entry.Value;
			GameConnectionState c = value.Connection;
			if (c.Disconnected.IsCancellationRequested)
			{
				recruitmentDepartures.Remove(entry.Key);
			}
			else if (await value.PublishAsync((byte[] body) => TrySend(c, 0, 578, body, ct), (byte[] body) => TrySend(c, 0, 574, body, ct)))
			{
				recruitmentDepartures.Remove(entry.Key);
			}
		}
	}

	private async Task<bool> PublishAuctionModel(RaidRun run, GameConnectionState c, ResultDelivery sent, CancellationToken ct)
	{
		RaidAuction auction = run.Auction;
		if (sent.AuctionMembers && sent.AuctionPreview)
		{
			return true;
		}
		int first = auction.Index + ((auction.State == RaidAuction.Stage.Settled) ? 1 : 0);
		Cn110RaidAuctionWirePublishR530 cn110RaidAuctionWirePublishR = await PublishLegacyAuctionWireR530Async(run, c, "model", new (ushort, byte[])[2]
		{
			(2061, projection.AuctionMembers(run)),
			(2060, projection.AuctionPreview(auction, first))
		}, (ushort opcode, byte[] body) => PublishLegacyWireR1160Async(run, c, $"r1160:auction-model:{first}:{opcode}", opcode, body, () => TrySend(c, 0, opcode, body, ct)));
		if (cn110RaidAuctionWirePublishR.Cursor >= 1)
		{
			sent.AuctionMembers = true;
		}
		if (cn110RaidAuctionWirePublishR.Cursor >= 2)
		{
			sent.AuctionPreview = true;
			sent.AuctionBase = first;
			sent.AuctionStarted = first - 1;
			sent.AuctionState = null;
			sent.AuctionRevision = -1L;
		}
		if (!cn110RaidAuctionWirePublishR.Complete)
		{
			return false;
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
		runs.AdmissionEngine = engine;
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
		if ((object)raid == null)
		{
			throw new InvalidDataException("Legacy battle requires an active raid roster");
		}
		Cn115RaidDirectory.Member[] array = (from p in run.Members
			where !p.Expired && p.Party == m.Party
			select raid.Members.SingleOrDefault((Cn115RaidDirectory.Member r) => r.Account == p.Account && r.Character == p.Character) into p
			where (object)p != null
			orderby (p.Character != run.PartyLeader(m.Party)) ? 1 : 0, p.Seat
			select p).ToArray();
		if (array.Length != Enumerable.Count(run.Members, (RaidRun.Member p) => !p.Expired && p.Party == m.Party) || array.Any((Cn115RaidDirectory.Member p) =>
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
									Cn115RaidDirectory.Member[] array3 = array2;
									foreach (Cn115RaidDirectory.Member member in array3)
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
								Cn115RaidDirectory.Member[] array4 = Party(c, run);
								if (array4.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure != null))
								{
									return true;
								}
								int num2 = run.Phase.States.Keys.FirstOrDefault((int d) => run.CanEnter(c.Session.SelectedCharacterId.Value, d, Clock.GetUtcNow()));
								if (num2 == 0)
								{
									return true;
								}
								QuestAdventureProfile profile = scene(run.Pvf, num2, 0, 0).Profile;
								Cn115RaidDirectory.Member[] array5 = array4;
								foreach (Cn115RaidDirectory.Member member2 in array5)
								{
									adventure.ValidateLegacyRaidMember(member2.Connection, profile);
								}
								Cn115RaidDirectory.Member[] array6 = array4;
								Cn115RaidDirectory.Member[] array3 = array6;
								foreach (Cn115RaidDirectory.Member member3 in array3)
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
								goto IL_1d82;
							}
							RaidBattle battle = state.Raid;
							if (battle == null || battle.RunId != id || !rooms.TryGetValue((id, battle.Party), out room) || room.Battle != battle || !battle.Members.Any((RaidBattle.Participant p) => p.Connection == c && p.State == state && p.Character == c.Session.SelectedCharacterId))
							{
								goto IL_1d82;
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
								if (!(await PublishDungeonPotions(run, c, ct)))
								{
									return true;
								}
								foreach (ushort item in state.CurrentRoom.Map.Records.Select(Actor).Where(state.Dead.Contains))
								{
									await SendGroundDeath(run, participant, item, ct);
								}
								(string, long) key = (id, c.ConnectionId);
								if (!deliveries.TryGetValue(key, out Delivery value))
								{
									deliveries.Add(key, value = new Delivery());
								}
								foreach (RaidBattle.Participant item2 in battle.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && p.State.Layer == state.Layer && (object)p.State.Life != null))
								{
									DungeonCharacterLife life = item2.State.Life;
									value.Life.Enqueue(CharacterLifeCn115.State((ushort)item2.Character, !life.Dead, life.X, life.Y));
								}
								await value.Life.PublishPendingAsync((byte[] body) => PublishLegacyWireR760Async(run, c, "r760:load-life", 32, body, () => TrySend(c, 0, 32, body, ct)));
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
							flag = (uint)(run.State - 2) <= 1u;
						}
						if (flag)
						{
							await PickGround(c, run, state, array, ct);
							return true;
						}
						int num5;
						if (state.Loaded && opcode == 39)
						{
							num5 = array.Length;
							if (num5 >= 88 && num5 <= 512 && array.Length % 8 == 0 && state.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(array)))
							{
								await MonsterDied(c, run, room, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
								return true;
							}
						}
						if (!state.Loaded)
						{
							goto IL_1d89;
						}
						DungeonCharacterLife life2 = state.Life;
						if (((object)life2 != null && life2.Dead) || state.Clear || run.State != RaidRun.Status.Fighting)
						{
							goto IL_1d89;
						}
						if (opcode != 39)
						{
							goto IL_184e;
						}
						num5 = array.Length;
						if (num5 < 88 || num5 > 512 || array.Length % 8 != 0)
						{
							goto IL_184e;
						}
						await MonsterDied(c, run, room, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
						goto end_IL_0608;
						IL_1d89:
						return true;
						IL_184e:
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
								goto end_IL_0608;
							case 1546:
								await ReportFiendBoss(c, run, room, state, array, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
								goto end_IL_0608;
							case 1901:
								if (run.Sanity == null)
								{
									break;
								}
								await MoveOzmaInner(c, run, room, state, array, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
								goto end_IL_0608;
							}
							if (opcode == 1899 && run.Sanity != null)
							{
								byte value2 = OzmaRaidCn115.ParseSpend(array);
								long character = c.Session.SelectedCharacterId.Value;
								string key2 = $"sanity:{state.RunId}:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
								if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, character), id, key2, array, Clock.GetUtcNow(), (RaidRun next) =>
								{
									OzmaSanity sanity = next.Sanity;
									if (sanity == null || !sanity.Spend(character, value2))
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
						goto end_IL_0608;
						IL_1d82:
						return true;
						end_IL_0608:;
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
		(long, ushort, ushort) key = (c.ConnectionId, (ushort)(((object)crossing == null) ? 16u : 2062u), (ushort)((encounter == null) ? BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)) : 0));
		if (encounter == null && entries.TryGetValue(key, out var previous))
		{
			if (!((ReadOnlySpan<byte>)previous.Body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body) || previous.Battle.RunId != run.Id.ToString("N"))
			{
				throw new InvalidDataException("Legacy entry replay differs");
			}
			bool flag = (object)crossing != null;
			if (flag)
			{
				byte[] entryReplayBodyR1140 = BakalBattleCn115.CrossingAccepted();
				flag = !(await PublishLegacyWireR1140Async(run, c, $"r1140:entry-replay:{key.Item3}", 2062, entryReplayBodyR1140, () => TrySend(c, 1, 2062, entryReplayBodyR1140, ct)));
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
		if (!run.CanEnter(c.Session.SelectedCharacterId.Value, dungeon, Clock.GetUtcNow()) || array.Any((Cn115RaidDirectory.Member m) =>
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
						goto IL_0594;
					}
				}
			}
			throw new InvalidDataException("Ozma crossing differs from the owned map gate");
		}
		goto IL_0594;
		IL_0594:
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
			if ((object)runs.Execute(owner, id, encounter ?? $"entry:{process}:{c.ConnectionId}:{key.Item2}:{key.Item3}", body, Clock.GetUtcNow(), (RaidRun next) =>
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
								if ((uint)raidRun.Pvf.Kind > 1u || raidRun.State != RaidRun.Status.Fighting || raidRun.Battles.GetValueOrDefault(raid.Party) != (int)questAdventure.Profile.Id)
								{
									return false;
								}
								byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 72, frame.Span.Slice(13), encrypt: false);
								if ((uint)(array[0] - 1) > 1u || array[1] != 2 || array[2] > 1)
								{
									return true;
								}
								try
								{
									Party(c, raidRun);
									if (array[0] == 2)
									{
										await adventure.AcknowledgeLegionResult(c, 2, 2, ct);
									}
									else
									{
										await Retreat(c, raidRun, value, ct, navigation: true);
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
			if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (RaidRun next) =>
			{
				if (!next.Retreat(battle.Party, Clock.GetUtcNow(), penalty: true))
				{
					throw new InvalidDataException("Legacy retreat is no longer active");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Retreat skipped due to revision conflict for run " + battle.RunId, c.ConnectionId);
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
		KeyValuePair<(string Run, byte Party), Room>[] array = rooms.Where((KeyValuePair<(string Run, byte Party), Room> keyValuePair) => runId == null || keyValuePair.Key.Run == runId).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(string Run, byte Party), Room> pair = array[num];
			Room room = pair.Value;
			RaidBattle b = room.Battle;
			GameConnectionState crossingAck = room.CrossingAck;
			if (crossingAck != null)
			{
				RaidBattle.Participant participant = b.Members.Single((RaidBattle.Participant participant2) => participant2.Connection == crossingAck);
				RaidRun raidRun = runs.Find(new SpecialDungeonOwner(participant.Account, participant.Character), b.RunId, Clock.GetUtcNow());
				byte[] crossingBodyR1140 = BakalBattleCn115.CrossingAccepted();
				bool flag = raidRun == null;
				if (!flag)
				{
					flag = !(await PublishLegacyWireR1140Async(raidRun, crossingAck, $"r1140:room-crossing:{b.Party}", 2062, crossingBodyR1140, () => TrySend(crossingAck, 1, 2062, crossingBodyR1140, ct)));
				}
				if (flag)
				{
					continue;
				}
				room.CrossingAck = null;
			}
			DateTimeOffset? returnAt;
			foreach (RaidBattle.Participant p in b.Members.Where((RaidBattle.Participant participant2) => !participant2.Connection.Disconnected.IsCancellationRequested && participant2.Connection.QuestAdventure == participant2.State))
			{
				try
				{
					await adventure.NotifyRaidClearAsync(p, ct);
					returnAt = room.ReturnAt;
					if (!returnAt.HasValue)
					{
						goto IL_0618;
					}
					DateTimeOffset valueOrDefault = returnAt.GetValueOrDefault();
					if (!(Clock.GetUtcNow() >= valueOrDefault))
					{
						goto IL_0618;
					}
					RaidRun run = runs.Find(new SpecialDungeonOwner(p.Account, p.Character), b.RunId, Clock.GetUtcNow());
					if (run == null)
					{
						goto IL_074f;
					}
					if (!(await SeedPreyReturnWorld(run, p.Connection, ct)))
					{
						continue;
					}
					RestoreLegacyTown(run, p.Connection, p.Character);
					goto IL_074f;
					IL_04f0:
					byte? b2;
					byte? difficultyOverride = b2;
					if (room.Direct)
					{
						await adventure.EnterRaidAsync(p, ct, difficultyOverride);
					}
					else
					{
						await adventure.EnterLegacyRaidAsync(p, ct, difficultyOverride);
					}
					continue;
					IL_0618:
					if (!p.EntrySent)
					{
						RaidRun raidRun2 = runs.Find(new SpecialDungeonOwner(p.Account, p.Character), b.RunId, Clock.GetUtcNow());
						if (raidRun2 != null)
						{
							PvfRaidCatalog pvf = raidRun2.Pvf;
							if (pvf != null && pvf.IsOzma)
							{
								b2 = checked((byte)raidRun2.Chaos);
								goto IL_04f0;
							}
						}
						b2 = null;
						goto IL_04f0;
					}
					if (!p.RoomSent)
					{
						await adventure.SendRaidRoomAsync(p, retry: true, ct);
					}
					continue;
					IL_074f:
					if (room.NavigationRetreat)
					{
						await Cn110LegacyRaidNavigationAckDeliveryR105.PublishAsync((p.Character, p.Connection.ConnectionId, p.State.RoomGeneration), room.NavigationAcks, () => adventure.AcknowledgeLegionResult(p.Connection, 1, 2, ct));
					}
					await adventure.ReturnLegacyRaidAsync(p, room.AcknowledgeRetreat, ct);
					RaidRun raidRun3 = runs.Find(new SpecialDungeonOwner(p.Account, p.Character), b.RunId, Clock.GetUtcNow());
					if (raidRun3 != null)
					{
						await PublishOzmaSanity(raidRun3, p.Connection, ct, force: true);
					}
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Committed room retained: " + ex.Message, p.Connection.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110LegacyRaidDeliveryR69.IsDisconnectedRecipient(ex2, p.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Committed room retained: " + ex2.Message, p.Connection.ConnectionId);
				}
			}
			returnAt = room.ReturnAt;
			if (!returnAt.HasValue)
			{
				continue;
			}
			DateTimeOffset valueOrDefault2 = returnAt.GetValueOrDefault();
			if (Clock.GetUtcNow() >= valueOrDefault2 && b.Members.All((RaidBattle.Participant participant2) => participant2.Connection.QuestAdventure != participant2.State || participant2.Connection.Disconnected.IsCancellationRequested))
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
		byte[][] array = state.CurrentRoom.Map.Records.Where((byte[] row) => (!state.CurrentRoom.NonBlockingEntities.Contains(Actor(row)) || state.CurrentRoom.ClearSignalEntities.Contains(Actor(row))) && ((state.Profile.HuntMonster != 0) ? (Monster(row) == state.Profile.HuntMonster) : (row[13] == 3))).ToArray();
		if (array.Length != 0)
		{
			return array.All((byte[] row) => Actor(row) == pending || state.Dead.Contains(Actor(row)));
		}
		return false;
	}

	private async Task MonsterDied(GameConnectionState c, RaidRun run, Room room, QuestAdventureState state, ushort actor, CancellationToken ct)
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
				return;
			}
			if ((run.Pvf.IsOzma & bossDeath) && (state.CurrentRoom.Map.MapId == state.Profile.ClearMap || run.Pvf.OzmaBossMap((int)state.CurrentRoom.Map.MapId)) && !run.Phase.BossCompletionReady((int)state.Profile.Id))
			{
				if (run.Phase.Rules.SharedBossDamage.ContainsKey((int)state.Profile.Id))
				{
					room.OzmaBossDeaths.Add((c.ConnectionId, state.Room, state.Layer, state.RoomGeneration, actor));
				}
				return;
			}
			if (((run.Pvf.Kind == PvfRaidKind.Siroco) & bossDeath) && state.CurrentRoom.Map.MapId == state.Profile.ClearMap && !run.Phase.BossCompletionReady((int)state.Profile.Id))
			{
				if (run.Phase.Rules.SharedBossDamage.ContainsKey((int)state.Profile.Id) || run.Phase.BossDefeatSymbol((int)state.Profile.Id) != null)
				{
					room.SirocoBossDeaths.Add((c.ConnectionId, state.Room, state.Layer, state.RoomGeneration, actor));
				}
				return;
			}
			RaidBattle battle = room.Battle;
			if (!state.Dead.Contains(actor))
			{
				string text = $"kill:{GroundEncounter(state)}:{state.Room}:{state.Layer}:{actor}:{run.OzmaInner.GetValueOrDefault(c.Session.SelectedCharacterId.Value)?.Deadline.ToUnixTimeMilliseconds()}";
				bool cleared = Defeated(state, actor);
				bool completedPrey = false;
				RaidRun.GroundDrop[] drops = RollGroundDeath(run, battle, state, record, text);
				HashSet<long> participants = (from participant in battle.Members
					where participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && !participant.Connection.Disconnected.IsCancellationRequested
					select participant.Character).ToHashSet();
				if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (RaidRun next) =>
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
					return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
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
				catch (OperationCanceledException ex2) when (Cn110LegacyRaidDeliveryR69.IsDisconnectedRecipient(ex2, p.Connection, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Death acknowledgement retained: " + ex2.Message, p.Connection.ConnectionId);
				}
			}
			latency.Mark("ack");
			ReconcileRooms(current);
			await Publish(current, ct);
			await RetryRooms(ct);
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
		DungeonCharacterLife life = state.Life;
		if ((object)life != null && life.Dead)
		{
			return;
		}
		RaidBattle.Participant[] array = (room.Scene.IndividualMovement ? room.Battle.Members.Where((RaidBattle.Participant p) => p.Connection == c).ToArray() : room.Battle.Members.ToArray());
		if (array.Any((RaidBattle.Participant p) => p.Connection.QuestAdventure != p.State || !p.State.Loaded || p.State.Room != state.Room || p.State.Layer != state.Layer))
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
				if (num5 == 0)
				{
					tuple = (4, 1, 0);
					break;
				}
				goto default;
			case 1:
				if (num5 == 0)
				{
					tuple = (1, 4, 1);
					break;
				}
				goto default;
			case 0:
				if (num5 != -1)
				{
					if (num5 == 1)
					{
						tuple = (8, 2, 3);
						break;
					}
					goto default;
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
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), room.Battle.RunId, key, gm?.Identity ?? body, Clock.GetUtcNow(), (RaidRun next) =>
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
		string symbol = run.Pvf.Symbols.FirstOrDefault((KeyValuePair<string, int> p) => p.Value == change.Id).Key;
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
					goto IL_022b;
				}
			}
		}
		num = 0;
		goto IL_022b;
		IL_022b:
		bool soloGroggy = (byte)num != 0;
		string key = $"symbol:{process}:{state.RunId}:{c.ConnectionId}:{sequence}";
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), room.Battle.RunId, key, body, Clock.GetUtcNow(), checked((RaidRun next) =>
		{
			int dungeon = (int)state.Profile.Id;
			bool flag;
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
								goto IL_01b2;
							}
							flag = next.Phase.ApplyBattleSymbol(symbol, change.Value);
						}
						else
						{
							flag = next.Phase.ApplyBattleSymbol(symbol, 1);
						}
					}
					else
					{
						flag = next.Phase.ApplyBattleSymbol(symbol, 1);
					}
				}
				else
				{
					flag = next.Phase.ReportPreyBoss(dungeon, room.Battle.Party, symbol, change.Value);
				}
			}
			else
			{
				flag = next.ReportOzmaSymbol(actor, dungeon, (int)state.CurrentRoom.Map.MapId, symbol, change.Value, boss);
			}
			if (flag)
			{
				next.SynchronizePhase(Clock.GetUtcNow());
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}
			goto IL_01b2;
			IL_01b2:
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
		foreach (Room item in rooms.Where((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Key.Item1 == run.Id.ToString("N");
		}).Select((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Value;
		}))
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
		foreach (Room item in rooms.Where((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Key.Item1 == run.Id.ToString("N");
		}).Select((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Value;
		}))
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
		if (m.Current)
		{
			byte[] cn115KeyMaterial = m.Connection.Cn115KeyMaterial;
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
			default:
				return;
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
			}
			Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
			(long, long, ushort, ushort) key = (c.ConnectionId, character, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
			if (receipts.TryGetValue(key, out Receipt value))
			{
				if (value.Raid != snapshot.Key || !((ReadOnlySpan<byte>)value.Body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
				{
					throw new InvalidDataException("Legacy start replay differs");
				}
				byte[] replayAckBodyR1640 = new byte[1] { 1 };
				await PublishLegacyCommittedWireR1640Async(snapshot.Key, c, $"r1640:start-replay:{opcode}", opcode, replayAckBodyR1640, () => TrySend(c, 1, opcode, replayAckBodyR1640, ct));
				await ReconcileAsync(c, ct);
				return;
			}
			string runId = snapshot.RunId;
			if (runId != null)
			{
				if (opcode != 658)
				{
					throw new InvalidDataException("An admitted legacy raid cannot restart a vote");
				}
				SpecialDungeonOwner actor = new SpecialDungeonOwner(account, character);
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
				_ = readOnlySpan2.Length;
				if ((object)legacyRaidRunStore.Execute(actor, runId, key2, array3, Clock.GetUtcNow(), (RaidRun run) =>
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
				RaidRun continuedRunR1100 = runs.Find(actor, runId, Clock.GetUtcNow());
				byte[] continuationBodyR1100 = new byte[1] { 1 };
				await PublishLegacyWireR1100Async(continuedRunR1100, c, $"r1100:continuation:{key.Item4}", opcode, continuationBodyR1100, () => TrySend(c, 1, opcode, continuationBodyR1100, ct));
				await Publish(continuedRunR1100, ct);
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
		Pending[] array2 = array;
		foreach (Pending start in array2)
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
			start.Vote?.Reconcile(current?.Revision ?? (-1), current?.Leader ?? 0, ((object)current == null) ? Array.Empty<RaidStartVote.Member>() : Cn115RaidAdmission.Electorate(current), now);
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
				byte[] body = RaidVoteCn115.EncodeStart(vote2.Members.Select((RaidStartVote.Member member3) => new RaidVoteCn115.Member(checked((ushort)member3.Character), vote2.Ballots.TryGetValue(member3.Character, out var value2) ? (value2 ? RaidVoteCn115.Ballot.Agree : RaidVoteCn115.Ballot.Reject) : RaidVoteCn115.Ballot.Waiting)).ToArray(), vote2.State != RaidStartVote.VoteState.Pending, vote2.Mode, 0);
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
					bool flag = !start.Votes.TryGetValue(c.ConnectionId, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body);
					if (flag)
					{
						flag = await TrySend(c, 0, 2344, body, ct);
					}
					if (flag)
					{
						start.Votes[c.ConnectionId] = body;
					}
				}
			}
			if (start.Cancelled)
			{
				raids.SetLegacyPreparing(start.Roster.Key, start.Roster.Revision, preparing: false);
				HashSet<long> connectedIds = (from member3 in start.Roster.Members.Where(Current)
					select member3.Connection.ConnectionId).ToHashSet();
				start.PreparingState.RemoveWhere((long cid) => !connectedIds.Contains(cid));
				ushort cancelOp = (ushort)(start.Candidate.Pvf.IsFiendWar ? 1511u : 574u);
				byte[] body = (start.Candidate.Pvf.IsFiendWar ? FiendWarCn115.EncodeState(0, 0, success: false) : RaidCommandCn115.EncodeState(0, -1));
				foreach (Cn115RaidDirectory.Member m in start.Roster.Members.Where(Current))
				{
					bool flag = start.PreparingState.Remove(m.Connection.ConnectionId);
					if (flag)
					{
						flag = !(await TrySend(m.Connection, 0, cancelOp, body, ct));
					}
					if (flag)
					{
						start.PreparingState.Add(m.Connection.ConnectionId);
					}
				}
				if (start.PreparingState.Count == 0 && pending.GetValueOrDefault(start.Roster.Key) == start)
				{
					pending.Remove(start.Roster.Key);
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
			if (preyTravel != null && start.Candidate.Pvf.IsPrey && (object)current != null && current.Members.All((Cn115RaidDirectory.Member member3) => Current(member3) && start.ShipReady.GetValueOrDefault(member3.Character) == member3.Connection.ConnectionId && member3.Connection.QuestTownId == preyTravel.Town && member3.Connection.QuestTownArea == preyTravel.Waiting))
			{
				start.Candidate.CompletePreyPreparation(now);
			}
			foreach (Cn115RaidDirectory.Member item2 in start.Roster.Members.Where(Current))
			{
				GameConnectionState c = item2.Connection;
				bool flag = !start.Countdown.Contains(c.ConnectionId);
				if (flag)
				{
					flag = await TrySend(c, 0, (ushort)(start.Candidate.Pvf.IsFiendWar ? 1511u : 574u), start.Candidate.Pvf.IsFiendWar ? FiendWarCn115.EncodeState(1, 0, success: false) : RaidCommandCn115.EncodeState(1, -1), ct);
				}
				if (flag)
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
				Cn115RaidDirectory.Member member = start.Roster.Members.SingleOrDefault((Cn115RaidDirectory.Member member3) => member3.Character == start.Roster.Leader);
				GameConnectionState gameConnectionState = member?.Connection;
				if ((object)member != null && Current(member) && gameConnectionState != null)
				{
					long? accountId = gameConnectionState.Session.AccountId;
					if (accountId.HasValue)
					{
						long valueOrDefault = accountId.GetValueOrDefault();
						RaidRun raidRun2 = admission.Commit(gameConnectionState, start.Roster, start.Candidate, now);
						start.Committed = true;
						active[raidRun2.Id.ToString("N")] = new SpecialDungeonOwner(valueOrDefault, start.Roster.Leader);
						pending.Remove(start.Roster.Key);
						raidRun = raidRun2;
						goto IL_0e9c;
					}
				}
				start.Cancelled = true;
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
			{
				start.Cancelled = true;
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Unpaid admission cancelled: " + ex.Message);
				if (ex.Message == "Another special run owns this character")
				{
					Cn115RaidDirectory.Member member2 = start.Roster.Members.FirstOrDefault((Cn115RaidDirectory.Member member3) => member3.Character == start.Roster.Leader && Current(member3));
					if ((object)member2 != null)
					{
						await TrySend(member2.Connection, 0, 488, Cn110RaidWave3.Notice("攻坚战未开启：有队员仍在其他副本中。请先结束原副本，团本进度可用 #raid status 查看。"), ct);
					}
				}
				goto IL_0e9c;
			}
			continue;
			IL_0e9c:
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
		if (OperationGate != null && !stopping.IsCancellationRequested && (pending.Count != 0 || active.Count != 0 || recruitmentDepartures.Count != 0) && loop == null)
		{
			loop = Tick();
		}
	}

	private async Task Tick()
	{
		using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromSeconds(1L), Clock);
		try
		{
			while (await timer.WaitForNextTickAsync(stopping.Token))
			{
				try
				{
					SemaphoreSlim? gate = OperationGate;
					if (gate == null)
					{
						continue;
					}
					await gate.WaitAsync(stopping.Token);
					try
					{
						await AdvanceAsync(stopping.Token);
					}
					finally
					{
						gate.Release();
					}
				}
				catch (OperationCanceledException) when (stopping.IsCancellationRequested)
				{
					break;
				}
				catch (Exception ex)
				{
					log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Scheduler retained state: " + ex.Message);
				}
			}
		}
		catch (OperationCanceledException) when (stopping.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Scheduler loop stopped unexpectedly: " + ex.Message);
		}
		finally
		{
			loop = null;
		}
	}

	public async ValueTask DisposeAsync()
	{
		await stopping.CancelAsync();
		Task? running = loop;
		if (running != null)
		{
			await running;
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
			if ((object)runs.Execute(owner, runId, $"channel-create:{process}:{c.ConnectionId}:{sequence}", identity, Clock.GetUtcNow(), (RaidRun next) =>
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
			RaidRun.Departure valueOrDefault2 = raidRun.Departures.GetValueOrDefault(owner.Character);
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
				bool flag = cn115KeyMaterial != null && cn115KeyMaterial.Length == 334;
				if (flag)
				{
					int length = frame.Length;
					flag = length == opcode switch
					{
						36 => 45, 
						72 => 29, 
						_ => 21, 
					};
				}
				if (flag)
				{
					(long, long, ushort, ushort) key = (c.ConnectionId, character, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
					bool flag2 = departures.TryGetValue(key, out LeaveDelivery pending);
					if (!flag2 && (!Owns(c) || raids.Find(c)?.RunId == null))
					{
						return false;
					}
					try
					{
						byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
						bool flag3 = opcode == 657 && RaidCommandCn115.ParseLeave(array) != character;
						if (!flag3)
						{
							bool flag4 = opcode == 72;
							if (flag4)
							{
								flag4 = (uint)(array[0] - 1) > 1u || array[1] != 2 || array[2] > 1;
							}
							flag3 = flag4;
						}
						if (flag3 || (opcode != 657 && c.QuestAdventure != null) || c.PendingReturnTownCharacterId.HasValue || c.Disconnected.IsCancellationRequested || adventure == null || exitPosition == null)
						{
							return true;
						}
						if (flag2)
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
							flag3 = opcode != 657;
							if (flag3)
							{
								ushort num = opcode;
								bool flag5 = ((num == 36 || num == 72) ? true : false);
								if (flag5)
								{
									PvfRaidKind kind = raidRun.Pvf.Kind;
									flag5 = (((uint)kind <= 1u || kind == PvfRaidKind.FiendWar) ? true : false);
								}
								flag3 = !flag5;
							}
							if (flag3 && (!raidRun.Pvf.IsPrey || opcode != 36))
							{
								return false;
							}
							flag3 = opcode == 36;
							if (flag3)
							{
								flag3 = (uint)raidRun.Pvf.Kind <= 1u;
							}
							if (flag3 && !resultDelivery.Waiting)
							{
								return true;
							}
							flag3 = opcode == 657;
							if (flag3)
							{
								RaidRun.Status state = raidRun.State;
								flag3 = (((uint)(state - 1) <= 1u || state == RaidRun.Status.Intermission) ? true : false);
							}
							bool withdrawal = flag3;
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
								flag3 = !Cn115TownMovementRequests.TryParseSetUserArea(array, out var request) || request.TownId != position.TownId;
								if (!flag3)
								{
									flag3 = request.AreaId > 1;
								}
								if (flag3 || !adventure.CanMoveLegacyTown(c, request))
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
							if ((object)runs.Execute(specialDungeonOwner, runId, key2, array, Clock.GetUtcNow(), (RaidRun next) =>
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
		foreach (KeyValuePair<long, RaidRun.Departure> item in run.Departures.Where((KeyValuePair<long, RaidRun.Departure> p) => !p.Value.Saved))
		{
			RaidRun.Member member = run.Find(item.Key);
			SpecialDungeonOwner owner = new SpecialDungeonOwner(member.Account, member.Character);
			adventure.SaveLegacyDeparture(owner.Account, owner.Character, item.Value.Position);
			if ((object)runs.Execute(owner, id, $"leave-position:{owner.Character}", new byte[1] { 1 }, Clock.GetUtcNow(), (RaidRun next) =>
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
				RaidRun raidRun = runs.Find(pending.Owner, pending.Run, Clock.GetUtcNow());
				if (raidRun == null)
				{
					continue;
				}
				RaidRun.Departure? valueOrDefault = raidRun.Departures.GetValueOrDefault(pending.Owner.Character);
				if ((object)valueOrDefault == null || !valueOrDefault.Saved)
				{
					continue;
				}
				byte[] departureDisbandBodyR720 = PartyCn115.EncodeDisband((ushort)pending.Key, c.Cn115ServerNo, c.Cn115ChannelNo);
				byte[] departureRemoveBodyR720 = RaidCommandCn115.Remove(pending.Key);
				Cn110LegacyRaidDepartureNetworkR107.Result result = await Cn110LegacyRaidDepartureNetworkR107.PublishAsync(pending.NetworkStage, () => PublishLegacyWireR720Async(raidRun, c, "r720:departure-disband", 9, departureDisbandBodyR720, () => TrySend(c, 0, 9, departureDisbandBodyR720, ct)), () => PublishLegacyWireR720Async(raidRun, c, "r720:departure-remove", 578, departureRemoveBodyR720, () => TrySend(c, 0, 578, departureRemoveBodyR720, ct)));
				pending.NetworkStage = result.Stage;
				if (!result.Complete)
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
						pending.Delivered = ConfirmLegacyDepartureR168(raidRun, pending.Owner, c.ConnectionId);
						continue;
					}
					bool flag = pending.Opcode == 36;
					if (!flag)
					{
						byte[] departureResponseBodyR720 = RaidCommandCn115.LeaveResponse(0);
						flag = await PublishLegacyWireR720Async(raidRun, c, "r720:departure-response", 657, departureResponseBodyR720, () => TrySend(c, 1, 657, departureResponseBodyR720, ct));
					}
					if (flag && ConfirmLegacyDepartureR168(raidRun, pending.Owner, c.ConnectionId))
					{
						pending.Delivered = true;
					}
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Result departure retained: " + ex.Message, c.ConnectionId);
				}
				catch (OperationCanceledException ex2) when (Cn110LegacyRaidDeliveryR69.IsDisconnectedRecipient(ex2, c, ct))
				{
					log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Result departure retained: " + ex2.Message, c.ConnectionId);
				}
			}
		}
	}

	private Task CloseDeparted(RaidRun run, CancellationToken ct)
	{
		bool flag = run.State == RaidRun.Status.Failed && run.Members.All((RaidRun.Member m) =>
		{
			RaidRun.Departure valueOrDefault = run.Departures.GetValueOrDefault(m.Character);
			return (object)valueOrDefault != null && valueOrDefault.Withdrawn && valueOrDefault.Saved;
		});
		if ((!flag && run.State != RaidRun.Status.Succeeded) || (!flag && run.Pvf.HasAuction(run.Rules.Mode, run.Chaos)) || !run.Members.All((RaidRun.Member m) =>
		{
			if (!m.Expired)
			{
				RaidRun.Departure? valueOrDefault = run.Departures.GetValueOrDefault(m.Character);
				if ((object)valueOrDefault != null && valueOrDefault.Saved && run.ResultDeliveredR370(m.Character, auction: false))
				{
					return run.DepartureDeliveredR370(m.Character);
				}
				return false;
			}
			return true;
		}))
		{
			return Task.CompletedTask;
		}
		RaidRun.Member member = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		string id = run.Id.ToString("N");
		if ((object)runs.Execute(actor, id, "result-departed", new byte[1] { 1 }, Clock.GetUtcNow(), (RaidRun next) =>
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
			CompleteLegacyRecoveryR168(id);
			(string, long, int, DateTimeOffset?)[] array = results.Keys.Where(((string Run, long Connection, int Phase, DateTimeOffset? Started) k) => k.Run == id).ToArray();
			foreach ((string, long, int, DateTimeOffset?) key in array)
			{
				results.Remove(key);
			}
			(string, long)[] array2 = deliveries.Keys.Where(((string Run, long Connection) k) => k.Run == id).ToArray();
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
		Room[] array = rooms.Where((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Key.Item1 == id;
		}).Select((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Value;
		}).ToArray();
		Room[] array2 = array;
		foreach (Room room in array2)
		{
			(int Room, int Layer, int Generation, ushort Actor, long Groggy)[] array3 = room.FiendDeaths.ToArray();
			for (int num2 = 0; num2 < array3.Length; num2++)
			{
				(int Room, int Layer, int Generation, ushort Actor, long Groggy) death = array3[num2];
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
						if ((uint)(body[0] - 1) > 1u || body[1] != 2 || body[2] > 1)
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
							if (c.QuestTownId.HasValue)
							{
								await adventure.MoveLegacyTownAsync(c, new Cn115TownAreaRequest(c.QuestTownId.Value, c.QuestTownArea, c.QuestTownX, c.QuestTownY, 0, Array.Empty<byte>()), ct);
							}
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
						byte[] replaySignalAckBodyR1640 = new byte[1] { 1 };
						await PublishLegacyCommittedWireR1640Async(snapshot.Key, c, "r1640:fiend-signal-replay", 1562, replaySignalAckBodyR1640, () => TrySend(c, 1, 1562, replaySignalAckBodyR1640, ct));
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
					byte[] signalBodyR1640 = new byte[1] { body[0] };
					await PublishLegacyCommittedWireR1640Async(snapshot.Key, item.Connection, $"r1640:fiend-signal:{snapshot.Leader}:{body[0]}", 1542, signalBodyR1640, () => TrySend(item.Connection, 0, 1542, signalBodyR1640, ct));
				}
				byte[] signalAckBodyR1640 = new byte[1] { 1 };
				await PublishLegacyCommittedWireR1640Async(snapshot.Key, c, "r1640:fiend-signal-ack", 1562, signalAckBodyR1640, () => TrySend(c, 1, 1562, signalAckBodyR1640, ct));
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

	private async Task<bool> PublishFiendWar(RaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		RaidPhase phase = run.Phase;
		if (phase == null)
		{
			return false;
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
				byte[] usersBodyR700 = FiendWarCn115.EncodeUsers(rows);
				if (!(await PublishLegacyWireR700Async(run, c, "fiend-users", 1513, usersBodyR700, () => TrySend(c, 0, 1513, usersBodyR700, ct))))
				{
					return false;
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
				byte[] monstersBodyR700 = FiendWarCn115.EncodeMonsters(rows2);
				if (!(await PublishLegacyWireR700Async(run, c, "fiend-monsters", 1514, monstersBodyR700, () => TrySend(c, 0, 1514, monstersBodyR700, ct))))
				{
					return false;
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
				byte[] enemiesBodyR700 = FiendWarCn115.EncodeEnemies(rows3);
				if (!(await PublishLegacyWireR700Async(run, c, "fiend-enemies", 1515, enemiesBodyR700, () => TrySend(c, 0, 1515, enemiesBodyR700, ct))))
				{
					return false;
				}
				old.Enemies = enemies;
			}
			List<FiendWarCn115.Timer> timers = new List<FiendWarCn115.Timer>();
			if (run.State == RaidRun.Status.Fighting)
			{
				foreach (RaidPhase.TimerView item2 in phase.Timers.Where((RaidPhase.TimerView t) => t.DueMilliseconds > now.ToUnixTimeMilliseconds()))
				{
					byte? b = unchecked(item2.Kind switch
					{
						1000 => (byte?)(byte)0, 
						1001 => (byte?)(byte)10, 
						1002 => (byte?)(byte)1, 
						1003 => (byte?)(byte)4, 
						1004 => (byte?)(byte)5, 
						1005 => (byte?)(byte)6, 
						1006 => (byte?)(byte)2, 
						1007 => (byte?)(byte)3, 
						1008 => (byte?)(byte)7, 
						1009 => (byte?)(byte)8, 
						1010 => (byte?)(byte)9, 
						_ => (byte?)null, 
					});
					if (b.HasValue)
					{
						byte valueOrDefault = b.GetValueOrDefault();
						timers.Add(new FiendWarCn115.Timer((byte)item2.Key, valueOrDefault, (uint)unchecked(item2.DueMilliseconds / 1000), (uint)Math.Ceiling((double)(item2.DueMilliseconds - now.ToUnixTimeMilliseconds()) / 1000.0)));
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
				byte[] fiendTimersBodyR700 = FiendWarCn115.EncodeTimers(array);
				flag = !(await PublishLegacyWireR700Async(run, c, "fiend-timers", 1516, fiendTimersBodyR700, () => TrySend(c, 0, 1516, fiendTimersBodyR700, ct)));
			}
			if (flag)
			{
				return false;
			}
			old.Timers = timers.ToArray();
			RaidPhase.Effect[] warnings = ((run.State == RaidRun.Status.Fighting) ? phase.FiendWarWarnings : Array.Empty<RaidPhase.Effect>());
			(byte, byte)[] array2 = (from w in warnings.Except(old.Warnings)
				select ((byte)w.Dungeon, FiendWarningNativeValue: projection.FiendWarningNativeValue)).ToArray();
			flag = array2.Length != 0;
			if (flag)
			{
				byte[] warningsBodyR700 = FiendWarCn115.EncodeWarnings(array2);
				flag = !(await PublishLegacyWireR700Async(run, c, "fiend-warnings", 1512, warningsBodyR700, () => TrySend(c, 0, 1512, warningsBodyR700, ct)));
			}
			if (flag)
			{
				return false;
			}
			old.Warnings = warnings;
			Cn110LegacyFiendSymbolDeliveryR100.Result result = await Cn110LegacyFiendSymbolDeliveryR100.PublishAsync((from s in phase.Symbols.Where((KeyValuePair<string, int> s) =>
				{
					IReadOnlyDictionary<string, int> symbols = run.Pvf.Symbols;
					KeyValuePair<string, int> keyValuePair2 = s;
					return symbols.ContainsKey(keyValuePair2.Key);
				}).Select((KeyValuePair<string, int> s) =>
				{
					IReadOnlyDictionary<string, int> symbols = run.Pvf.Symbols;
					KeyValuePair<string, int> keyValuePair2 = s;
					int item = symbols[keyValuePair2.Key];
					keyValuePair2 = s;
					return (Id: item, Value: keyValuePair2.Value);
				})
				orderby s.Id
				select s).ToArray(), old.Symbols, 255, ((int Id, int Value)[] chunk) =>
			{
				byte[] fiendSymbolsBodyR700 = FiendWarCn115.EncodeSymbols(chunk);
				return PublishLegacyWireR700Async(run, c, "fiend-symbols", 1518, fiendSymbolsBodyR700, () => TrySend(c, 0, 1518, fiendSymbolsBodyR700, ct));
			});
			old.Symbols = result.Confirmed;
			if (!result.Complete)
			{
				return false;
			}
			RaidPhase.MerchantVisit merchant = ((run.State == RaidRun.Status.Fighting) ? phase.FiendWarMerchant : null);
			if (!old.Initialized || old.Merchant != merchant)
			{
				byte[] merchantBodyR700 = FiendWarCn115.EncodeMerchant((byte)(merchant?.Area ?? 0), (uint)Math.Max(0.0, Math.Ceiling((double)((merchant?.UntilMilliseconds ?? now.ToUnixTimeMilliseconds()) - now.ToUnixTimeMilliseconds()) / 1000.0)));
				if (!(await PublishLegacyWireR700Async(run, c, "fiend-merchant", 1517, merchantBodyR700, () => TrySend(c, 0, 1517, merchantBodyR700, ct))))
				{
					return false;
				}
				old.Merchant = merchant;
			}
			old.Initialized = true;
			return true;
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
		if ((object)controller == null)
		{
			return;
		}
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		string key = $"fiend-boss:{process}:{state.RunId}:{state.RoomGeneration}:{c.ConnectionId}:{sequence}";
		if ((object)runs.Execute(owner, room.Battle.RunId, key, body, Clock.GetUtcNow(), (RaidRun next) =>
		{
			if (!next.Phase.ReportFiendWarBoss(dungeon, room.Battle.Party, report.Kind, report.Value, controller.GroggyMilliseconds))
			{
				throw new InvalidDataException("Fiend War report does not match the owned boss state");
			}
			return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null)
		{
			byte[] fiendBossAckBodyR1160 = new byte[1] { 1 };
			await PublishLegacyWireR1160Async(run, c, $"r1160:fiend-boss-ack:{sequence}", 1546, fiendBossAckBodyR1160, () => TrySend(c, 1, 1546, fiendBossAckBodyR1160, ct));
			await Advance(room.Battle.RunId, owner, ct);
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
						if (limits != null && (((object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null) | clientStatPotion))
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

	private async Task<bool> PublishDungeonPotions(RaidRun run, GameConnectionState c, CancellationToken ct)
	{
		if (PotionRules == null || run.State != RaidRun.Status.Fighting)
		{
			return true;
		}
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure == null)
		{
			return true;
		}
		RaidBattle raid = questAdventure.Raid;
		if (raid == null || !questAdventure.Loaded || run.Battles.GetValueOrDefault(raid.Party) != questAdventure.Profile.Id)
		{
			return true;
		}
		long? selectedCharacterId = c.Session.SelectedCharacterId;
		if (!selectedCharacterId.HasValue)
		{
			return true;
		}
		long valueOrDefault = selectedCharacterId.GetValueOrDefault();
		int valueOrDefault2 = PotionRules.Dungeons.GetValueOrDefault(checked((int)questAdventure.Profile.Id));
		if (valueOrDefault2 <= 0)
		{
			return true;
		}
		(string, long actor, long ConnectionId) key = (GroundEncounter(questAdventure), actor: valueOrDefault, ConnectionId: c.ConnectionId);
		byte[] array = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(array, run.DungeonPotionsRemaining(valueOrDefault, key.Item1, valueOrDefault2));
		return await Cn110LegacyRaidPotionDeliveryR96.PublishAsync(key, potionViews, () => PublishLegacyWireR700Async(run, c, "dungeon-potion:" + key.Item1, 1584, array, () => TrySend(c, 0, 1584, array, ct)));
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
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, death.Character), state.Raid.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (RaidRun next) =>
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
		return runs.PrepareBattleUse(new SpecialDungeonOwner(c.Session.AccountId.Value, death.Character), state.Raid.RunId, Clock.GetUtcNow(), (RaidRun next) =>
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
		RaidRun run = OwnedScene(c, state);
		string id = run.Id.ToString("N");
		byte[] body = CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y);
		foreach (RaidBattle.Participant item in state.Raid.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && p.State.Layer == state.Layer && p.State.Loaded && p.Connection.QuestAdventure == p.State))
		{
			(string, long) key = (id, item.Connection.ConnectionId);
			if (!deliveries.TryGetValue(key, out Delivery value))
			{
				deliveries.Add(key, value = new Delivery());
			}
			value.Life.Enqueue(body);
			await value.Life.PublishPendingAsync((byte[] packet) => PublishLegacyWireR760Async(run, item.Connection, $"r760:room-life:{life.Character}", 32, packet, () => TrySend(item.Connection, 0, 32, packet, ct)));
		}
	}

	public void Recover()
	{
		foreach (int key in catalogs.Keys)
		{
			(RaidRun, SpecialDungeonOwner)[] array = runs.RecoverOpen(key, Clock.GetUtcNow());
			for (int i = 0; i < array.Length; i++)
			{
				var (raidRun, value) = array[i];
				if ((object)raidRun.Recruitment != null)
				{
					raids.RestoreRun(raidRun);
					active[raidRun.Id.ToString("N")] = value;
				}
			}
		}
		Schedule();
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		await RetryDepartures(ct);
		await RetryRecruitmentDeparturesR93(ct);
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
							if (id != null && active.ContainsKey(id) && raids.SameEntry(snapshot.Server, snapshot.Channel, c.Cn115ServerNo, c.Cn115ChannelNo))
							{
								SpecialDungeonOwner owner = new SpecialDungeonOwner(account, character);
								RaidRun raidRun = runs.Find(owner, id, now);
								RaidRun.Member member = raidRun?.Find(character);
								if ((object)member != null && !member.Expired && (member.Connection == c.ConnectionId || member.DisconnectedAt.HasValue))
								{
									if (member.DisconnectedAt.HasValue)
									{
										string text = $"reconnect:{process}:{c.ConnectionId}:{character}";
										if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (RaidRun next) =>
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
		await RetryRecruitmentDeparturesR93(ct);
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
			catch (Exception ex) when (!(ex is OperationCanceledException) || !ct.IsCancellationRequested)
			{
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Run " + pair.Key + " retained for retry: " + ex.Message);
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
		if (raidRun != null && raidRun.State == RaidRun.Status.Closed)
		{
			if (raids.FindRun(id) != null)
			{
				raids.ReturnToRecruitment(raidRun);
			}
			active.Remove(id);
			CompleteLegacyExitStateR370(id);
		}
		else
		{
			if ((object)recruitmentState == null)
			{
				return;
			}
			Cn115RaidDirectory.Snapshot raid = raids.FindRun(id);
			if ((object)raid == null)
			{
				return;
			}
			string text = $"tick:{process}:{++tick}";
			List<Room> arrivals = new List<Room>();
			List<RaidBattle> completed = new List<RaidBattle>();
			List<(RaidBattle.Participant Actor, RaidRun.OzmaInnerVisit? Visit, DungeonCharacterLife? Death)> innerMoves = new List<(RaidBattle.Participant, RaidRun.OzmaInnerVisit, DungeonCharacterLife)>();
			if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (RaidRun run) =>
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
			current = await CompleteSirocoBossDeaths(await CompleteOzmaBossDeaths(await CompleteFiendDeaths(current, ct), ct), ct);
			latency.Mark("pendingDeaths");
			ReconcileRooms(current);
			await Publish(current, ct);
			await RetryRooms(ct);
			await EnterWorldEncounters(current, ct);
			latency.Mark("publish");
			await RetryTowns(ct);
		}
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
		await RecoverLegacyDeparturesR168(run, raid, ct);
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
				if (!(await PublishDungeonPotions(run, c, ct)))
				{
					continue;
				}
				if (!deliveries.TryGetValue((id, c.ConnectionId), out Delivery sent))
				{
					deliveries.Add((id, c.ConnectionId), sent = new Delivery());
				}
				if (!(await sent.Life.PublishPendingAsync((byte[] body) => PublishLegacyWireR700Async(run, c, "life", 32, body, () => TrySend(c, 0, 32, body, ct)))))
				{
					continue;
				}
				RaidRun.Status state = run.State;
				bool flag = ((state == RaidRun.Status.Fighting || state == RaidRun.Status.Intermission) ? true : false);
				if (flag && !ConfirmLegacyCombatResourceR294(run, c))
				{
					continue;
				}
				byte[] roster = (run.Pvf.IsFiendWar ? FiendRoster(run, raid) : RaidRosterCn115.EncodeFull(projection.Record(raid)));
				if (!((ReadOnlySpan<byte>)sent.Roster.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)roster))
				{
					if (!(await PublishLegacyWireR700Async(run, c, "roster", 578, roster, () => TrySend(c, 0, 578, roster, ct))))
					{
						continue;
					}
					sent.Roster = roster;
				}
				flag = !(await PublishPreyWorld(run, c, sent, ct));
				if (!flag)
				{
					flag = !(await PublishSirocoWorld(run, c, sent, ct));
				}
				bool flag2 = flag;
				if (!flag2)
				{
					flag2 = !(await PublishOzmaSymbols(run, c, sent, ct));
				}
				if (flag2)
				{
					continue;
				}
				byte[] result;
				while (true)
				{
					flag2 = sent.PreyNotices.TryPeek(out result);
					if (flag2)
					{
						flag2 = await PublishLegacyWireR760Async(run, c, "r760:prey-notice", 571, result, () => TrySend(c, 0, 571, result, ct));
					}
					if (!flag2)
					{
						break;
					}
					sent.PreyNotices.Dequeue();
				}
				if (sent.PreyNotices.Count != 0)
				{
					continue;
				}
				bool result2 = await PublishResult(run, c, sent, ct);
				ResultDelivery resultDelivery = ResultFor(run, c);
				bool flag3 = (resultDelivery.Waiting && (run.State == RaidRun.Status.Failed || resultDelivery.Cards)) || (run.State == RaidRun.Status.Intermission && resultDelivery.Cards);
				if (((result2 & flag3) && !ConfirmLegacyResultR168(run, c, auction: false)) || !(await sent.MapOrders.Publish(run.RaidType, run.MapOrders, (byte[] body2) => PublishLegacyWireR700Async(run, c, "map-orders", 1778, body2, () => TrySend(c, 0, 1778, body2, ct)))))
				{
					continue;
				}
				if (!result2 && !((ReadOnlySpan<byte>)sent.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)nativeState))
				{
					ushort stateOpcodeR700 = unchecked((ushort)(run.Pvf.IsFiendWar ? 1511u : 574u));
					byte[] stateBodyR700 = (run.Pvf.IsFiendWar ? FiendWarCn115.EncodeState(raid.NativeState, (byte)Math.Max(0, unchecked((int)raid.NativePhase)), success: false) : nativeState);
					if (!(await PublishLegacyWireR700Async(run, c, "native-state", stateOpcodeR700, stateBodyR700, () => TrySend(c, 0, stateOpcodeR700, stateBodyR700, ct))))
					{
						continue;
					}
					sent.State = nativeState;
				}
				if (!(await Cn110LegacyRaidClockDeliveryR95.PublishAsync(new byte[2] { 0, 1 }.Select((byte clock) => new KeyValuePair<byte, DateTimeOffset?>(clock, ((clock == 0 && run.State == RaidRun.Status.Fighting) || (clock == 1 && run.State == RaidRun.Status.Intermission)) ? new DateTimeOffset?(run.Deadline) : ((DateTimeOffset?)null))).ToArray(), sent.Clocks, (byte clock, DateTimeOffset? due) =>
				{
					byte[] legacyClockBodyR760 = projection.LegacyClock(clock, due, Clock.GetUtcNow());
					return PublishLegacyWireR760Async(run, c, $"r760:clock:{clock}", 584, legacyClockBodyR760, () => TrySend(c, 0, 584, legacyClockBodyR760, ct));
				})))
				{
					continue;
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
					catch (OperationCanceledException ex2) when (Cn110LegacyRaidDeliveryR69.IsDisconnectedRecipient(ex2, c, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Admission bag retained: " + ex2.Message, c.ConnectionId);
						continue;
					}
				}
				if (run.Pvf.IsFiendWar)
				{
					if (await PublishFiendWar(run, c, sent, ct) && ConfirmLegacyWorldR170(run, c))
					{
					}
					continue;
				}
				if (run.Pvf.Kind != PvfRaidKind.Siroco && !run.Pvf.IsPrey && !run.Pvf.IsOzma && symbols != null && (sent.Symbols == null || symbols.Length != sent.Symbols.Length || symbols.Where((byte[] array5, int i) => !((ReadOnlySpan<byte>)array5.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)sent.Symbols[i])).Any()))
				{
					if (!(await sent.SymbolDelivery.PublishAsync(symbols, (byte[] body) => PublishLegacyWireR700Async(run, c, "symbols", 570, body, () => TrySend(c, 0, 570, body, ct)))))
					{
						continue;
					}
					sent.Symbols = symbols;
				}
				if (run.Phase == null || !(await PublishPreyOrders(run, c, sent, ct)) || !(await PublishOzmaSanity(run, c, ct)))
				{
					continue;
				}
				LegacyRaidWorldCn115.Party[] participants = run.Battles.OrderBy((KeyValuePair<byte, int> p) =>
				{
					KeyValuePair<byte, int> keyValuePair = p;
					return keyValuePair.Key;
				}).Select((KeyValuePair<byte, int> p) =>
				{
					KeyValuePair<byte, int> keyValuePair = p;
					return new LegacyRaidWorldCn115.Party(keyValuePair.Value, 2, (from m in run.Members.Where((RaidRun.Member m) =>
						{
							if (!m.Expired)
							{
								byte party = m.Party;
								KeyValuePair<byte, int> keyValuePair2 = p;
								return party == keyValuePair2.Key;
							}
							return false;
						})
						orderby m.Character
						select (ushort)m.Character).ToArray());
				}).ToArray();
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
					byte[] participantsBodyR700 = LegacyRaidWorldCn115.EncodeParticipants(new _003C_003Ez__ReadOnlyList<LegacyRaidWorldCn115.Party>(list));
					if (!(await cn115LegacyRaidPreparation.PublishLegacyWireR700Async(run, c2, "participants", 571, participantsBodyR700, () => cn115LegacyRaidPreparation.TrySend(c2, 0, 571, participantsBodyR700, ct))))
					{
						continue;
					}
					sent.Participants = participants;
				}
				LegacyRaidWorldCn115.DungeonState[] dungeons = run.Phase.States.OrderBy((KeyValuePair<int, string> p) => p.Key).Select((KeyValuePair<int, string> p) =>
				{
					int key = p.Key;
					byte state2;
					if (run.Pvf.IsOzma)
					{
						state2 = OzmaRaidCn115.DungeonState(p.Value);
					}
					else
					{
						byte b = (run.Pvf.IsPrey ? PreyCn115.DungeonState(p.Value) : (p.Value switch
						{
							"open" => (byte)0, 
							"clear" => (byte)1, 
							"close" => (byte)2, 
							"hide" => (byte)3, 
							_ => throw new InvalidDataException("Unmapped raid board state"), 
						}));
						state2 = b;
					}
					return new LegacyRaidWorldCn115.DungeonState(key, state2);
				}).ToArray();
				byte[] board = LegacyRaidWorldCn115.EncodeBoard((byte)run.PhaseIndex, dungeons, run.Battles.GetValueOrDefault(owned.Party));
				if (run.Pvf.IsOzma)
				{
					bool complete = true;
					if (sent.OzmaBoardPhase == run.PhaseIndex)
					{
						foreach (RaidPhase.OzmaStateChange change in run.Phase.OzmaStateChanges.Where((RaidPhase.OzmaStateChange p) => p.Revision > sent.OzmaBoardRevision))
						{
							byte[] ozmaDungeonBodyR760 = LegacyRaidWorldCn115.EncodeDungeon(OzmaRaidCn115.DungeonState(change.Previous), new LegacyRaidWorldCn115.DungeonState(change.Dungeon, OzmaRaidCn115.DungeonState(change.State)));
							if (!(await PublishLegacyWireR760Async(run, c, $"r760:ozma-dungeon:{change.Revision}", 573, ozmaDungeonBodyR760, () => TrySend(c, 0, 573, ozmaDungeonBodyR760, ct))))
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
					if (!(await PublishLegacyWireR700Async(run, c, "board", 572, board, () => TrySend(c, 0, 572, board, ct))))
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
					KeyValuePair<int, byte>[] next = dungeons.Select((LegacyRaidWorldCn115.DungeonState dungeon) => new KeyValuePair<int, byte>(dungeon.Dungeon, dungeon.State)).ToArray();
					if (!(await Cn110LegacyRaidDungeonDeliveryR97.PublishAsync(run.PhaseIndex, next, sent.Dungeons, (int dungeon, byte state2) =>
					{
						byte[] dungeonBodyR700 = LegacyRaidWorldCn115.EncodeDungeon((byte)run.PhaseIndex, new LegacyRaidWorldCn115.DungeonState(dungeon, state2));
						return PublishLegacyWireR700Async(run, c, $"dungeon:{dungeon}", 573, dungeonBodyR700, () => TrySend(c, 0, 573, dungeonBodyR700, ct));
					})))
					{
						continue;
					}
				}
				if (await Cn110LegacyRaidTimerDeliveryR98.PublishAsync(Cn115RaidWorldProjection.Timers(run.Phase, sent.Timers.Keys.ToArray()), sent.Timers, (RaidWorldCn115.TimerValue timer) => timer.Kind, (RaidWorldCn115.TimerValue timer) => timer.Key, (RaidWorldCn115.TimerValue timer) => timer.Deadline, (RaidWorldCn115.TimerValue timer) => timer.Remaining == 0, (RaidWorldCn115.TimerValue timer) =>
				{
					byte[] timerBodyR700 = RaidWorldCn115.EncodeTimer(timer);
					return PublishLegacyWireR700Async(run, c, $"timer:{timer.Kind}:{timer.Key}", 583, timerBodyR700, () => TrySend(c, 0, 583, timerBodyR700, ct));
				}) && (run.State is not (RaidRun.Status.Fighting or RaidRun.Status.Intermission) || ConfirmLegacyWorldR170(run, c)))
				{
					QueuePreyReturn(run, c);
				}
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
		string encounter = GroundEncounter(state);
		DungeonDropCn115.Drop[] drops = (from d in run.GroundDrops
			where d.Character == p.Character && d.Encounter == encounter && d.Room == state.Room && d.Layer == state.Layer && d.Monster == actor && !d.PickedSlot.HasValue
			select checked(new DungeonDropCn115.Drop(d.Key, d.Core, 0u, (ushort)p.Character, (ushort)p.Character))).ToArray();
		bool boss = state.CurrentRoom.Map.Records.Any((byte[] r) => Actor(r) == actor && r[13] == 3);
		(string, long) key = (run.Id.ToString("N"), p.Connection.ConnectionId);
		if (!deliveries.TryGetValue(key, out Delivery value))
		{
			deliveries.Add(key, value = new Delivery());
		}
		return Cn110LegacyRaidGroundDeathDeliveryR103.PublishAsync((encounter, state.Room, state.Layer, state.RoomGeneration, actor), value.GroundDeaths, () => adventure.SendTotalWarLootDeath(p.Connection, actor, drops, boss, ct));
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
		await groundInventory.AfterGroundPickupAsync(c, character, groundPickup, ct);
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
				SpecialDungeonCommitResult saved = runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, character), text, key, array, Clock.GetUtcNow(), (RaidRun next) =>
				{
					if (!next.SetMapOrder(character, order))
					{
						throw new InvalidDataException("Raid map order is not owned or valid");
					}
					return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				});
				if ((object)saved != null)
				{
					RaidRun mapOrderRunR1100 = OwnedRun(c, text);
					await Publish(mapOrderRunR1100, ct);
					await PublishLegacyWireR1100Async(mapOrderRunR1100, c, "r1100:map-order-response", 1635, saved.Response, () => TrySend(c, 1, 1635, saved.Response, ct));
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
					byte[] ozmaResetBodyR760 = RaidWorldCn115.EncodeSymbols(Array.Empty<RaidWorldCn115.Symbol>(), reset: true);
					if (!(await PublishLegacyWireR760Async(run, c, "r760:ozma-symbol-reset", 570, ozmaResetBodyR760, () => TrySend(c, 0, 570, ozmaResetBodyR760, ct))))
					{
						return false;
					}
					sent.OzmaSymbolPhase = run.PhaseIndex;
					sent.OzmaSymbols.Clear();
					sent.OzmaSets.Clear();
				}
				List<KeyValuePair<string, int>> list = new List<KeyValuePair<string, int>>();
				foreach (KeyValuePair<string, int> item in phase.Symbols.Where((KeyValuePair<string, int> p) =>
				{
					IReadOnlyDictionary<string, int> symbols = run.Pvf.Symbols;
					KeyValuePair<string, int> keyValuePair2 = p;
					return symbols.ContainsKey(keyValuePair2.Key);
				}).OrderBy((KeyValuePair<string, int> p) =>
				{
					IReadOnlyDictionary<string, int> symbols = run.Pvf.Symbols;
					KeyValuePair<string, int> keyValuePair2 = p;
					return symbols[keyValuePair2.Key];
				}))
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
					byte[] ozmaSymbolsBodyR760 = RaidWorldCn115.EncodeSymbols(chunk.Select((KeyValuePair<string, int> p) => new RaidWorldCn115.Symbol(run.Pvf.Symbols[p.Key], p.Value)).ToArray());
					if (!(await PublishLegacyWireR760Async(run, c, "r760:ozma-symbols", 570, ozmaSymbolsBodyR760, () => TrySend(c, 0, 570, ozmaSymbolsBodyR760, ct))))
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
					if (!(await PublishLegacyWireR760Async(run, c, "r760:ozma-sanity", 2058, body, () => TrySend(c, 0, 2058, body, ct))))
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

	private static RaidBattle.Participant? SelectQueuedBossDeathReporter(Room room, (long Connection, int Room, int Layer, int Generation, ushort Actor) death, out bool anyMemberInRoom)
	{
		anyMemberInRoom = false;
		RaidBattle.Participant? originalAlive = null;
		RaidBattle.Participant? anyAlive = null;
		RaidBattle.Participant? anyLoaded = null;
		foreach (RaidBattle.Participant p in room.Battle.Members)
		{
			if (p.Connection.QuestAdventure != p.State || p.Connection.Disconnected.IsCancellationRequested || p.State.Room != death.Room || p.State.Layer != death.Layer || p.State.RoomGeneration != death.Generation)
			{
				continue;
			}
			anyMemberInRoom = true;
			if (!p.State.Loaded)
			{
				continue;
			}
			DungeonCharacterLife? life = p.State.Life;
			if ((object)life == null || !life.Dead)
			{
				if (p.Connection.ConnectionId == death.Connection)
				{
					originalAlive = p;
					break;
				}
				anyAlive ??= p;
			}
			else
			{
				anyLoaded ??= p;
			}
		}
		return originalAlive ?? anyAlive ?? anyLoaded;
	}

	private async Task<RaidRun> CompleteOzmaBossDeaths(RaidRun run, CancellationToken ct)
	{
		if (!run.Pvf.IsOzma)
		{
			return run;
		}
		string id = run.Id.ToString("N");
		RaidRun.Member owner = run.Members.First();
		Room[] array = rooms.Where((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Key.Item1 == id;
		}).Select((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Value;
		}).ToArray();
		Room[] array2 = array;
		foreach (Room room in array2)
		{
			(long Connection, int Room, int Layer, int Generation, ushort Actor)[] array3 = room.OzmaBossDeaths.ToArray();
			for (int num2 = 0; num2 < array3.Length; num2++)
			{
				(long Connection, int Room, int Layer, int Generation, ushort Actor) death = array3[num2];
				int num3 = checked((int)room.Battle.Profile.Id);
				RaidBattle.Participant? reporter = SelectQueuedBossDeathReporter(room, death, out bool anyMemberInRoom);
				if (!anyMemberInRoom || run.State != RaidRun.Status.Fighting || run.Phase == null || room.Phase != run.PhaseIndex || run.Battles.GetValueOrDefault(room.Battle.Party) != num3)
				{
					room.OzmaBossDeaths.Remove(death);
				}
				else if (reporter != null && run.Phase.BossCompletionReady(num3))
				{
					await MonsterDied(reporter.Connection, run, room, reporter.State, death.Actor, ct);
					run = runs.Find(new SpecialDungeonOwner(owner.Account, owner.Character), id, Clock.GetUtcNow()) ?? run;
					if (reporter.State.Dead.Contains(death.Actor))
					{
						room.OzmaBossDeaths.Remove(death);
					}
				}
			}
		}
		return run;
	}

	private async Task<RaidRun> CompleteSirocoBossDeaths(RaidRun run, CancellationToken ct)
	{
		if (run.Pvf.Kind != PvfRaidKind.Siroco)
		{
			return run;
		}
		string id = run.Id.ToString("N");
		RaidRun.Member owner = run.Members.First();
		Room[] array = rooms.Where((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Key.Item1 == id;
		}).Select((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Value;
		}).ToArray();
		Room[] array2 = array;
		foreach (Room room in array2)
		{
			(long Connection, int Room, int Layer, int Generation, ushort Actor)[] array3 = room.SirocoBossDeaths.ToArray();
			for (int num2 = 0; num2 < array3.Length; num2++)
			{
				(long Connection, int Room, int Layer, int Generation, ushort Actor) death = array3[num2];
				int num3 = checked((int)room.Battle.Profile.Id);
				RaidBattle.Participant? reporter = SelectQueuedBossDeathReporter(room, death, out bool anyMemberInRoom);
				if (!anyMemberInRoom || run.State != RaidRun.Status.Fighting || run.Phase == null || room.Phase != run.PhaseIndex || run.Battles.GetValueOrDefault(room.Battle.Party) != num3)
				{
					room.SirocoBossDeaths.Remove(death);
				}
				else if (reporter != null && run.Phase.BossCompletionReady(num3))
				{
					await MonsterDied(reporter.Connection, run, room, reporter.State, death.Actor, ct);
					run = runs.Find(new SpecialDungeonOwner(owner.Account, owner.Character), id, Clock.GetUtcNow()) ?? run;
					if (reporter.State.Dead.Contains(death.Actor))
					{
						room.SirocoBossDeaths.Remove(death);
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
			byte[] ozmaReturnBodyR1140 = BakalBattleCn115.CrossingAccepted();
			if (await PublishLegacyWireR1140Async(run, c, $"r1140:ozma-return:{key.Item3}", 2062, ozmaReturnBodyR1140, () => TrySend(c, 1, 2062, ozmaReturnBodyR1140, ct)))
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
			if (battle != null && questAdventure.Loaded && questAdventure.Clear && rooms.TryGetValue(key2, out Room value2) && value2.Battle == battle && value2.Phase == run.PhaseIndex && !value2.NavigationRetreat && !value2.AcknowledgeRetreat && !array.Any((Cn115RaidDirectory.Member m) =>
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
			if ((object)runs.Execute(new SpecialDungeonOwner(leader.Account, leader.Character), previous.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (RaidRun next) =>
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
			if ((!returning || (state.Room == value.InnerRoom && target == value.ReturnRoom)) && (object)runs.Execute(owner, id, key, body, Clock.GetUtcNow(), (RaidRun next) =>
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
		foreach (Room item2 in rooms.Where((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Key.Item1 == run.Id.ToString("N");
		}).Select((KeyValuePair<(string Run, byte Party), Room> p) =>
		{
			KeyValuePair<(string, byte), Room> keyValuePair = p;
			return keyValuePair.Value;
		}))
		{
			RaidBattle battle = item2.Battle;
			if (run.Battles.GetValueOrDefault(battle.Party) != battle.Profile.Id)
			{
				continue;
			}
			if (!run.IsSolo && battle.Members.Any((RaidBattle.Participant p) => run.OzmaInner.ContainsKey(p.Character)) && battle.Members.All((RaidBattle.Participant p) =>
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
			foreach (RaidBattle.Participant item3 in battle.Members.Where((RaidBattle.Participant p) =>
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
		HashSet<long> blocked = new HashSet<long>();
		foreach (Room room in rooms.Values.Where((Room r) => r.Battle.IndependentRooms))
		{
			foreach (RaidBattle.Participant actor in room.Battle.Members.Where((RaidBattle.Participant p) => p.State.Life?.Dead ?? false))
			{
				foreach (RaidBattle.Participant item in room.Battle.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && !p.Connection.Disconnected.IsCancellationRequested))
				{
					DungeonCharacterLife life = actor.State.Life;
					await Cn110LegacyOzmaDeathDeliveryR104.PublishAsync((actor.Character, life.Generation, item.Connection.ConnectionId), room.OzmaDeaths, item.Connection.ConnectionId, blocked, () =>
					{
						byte[] ozmaDeathBodyR1160 = CharacterLifeCn115.State(checked((ushort)actor.Character), alive: false, life.X, life.Y);
						RaidRun raidRun = runs.Find(new SpecialDungeonOwner(item.Account, item.Character), room.Battle.RunId, Clock.GetUtcNow());
						return (raidRun != null) ? PublishLegacyWireR1160Async(raidRun, item.Connection, $"r1160:ozma-death:{actor.Character}:{life.Generation}", 32, ozmaDeathBodyR1160, () => TrySend(item.Connection, 0, 32, ozmaDeathBodyR1160, ct)) : TrySend(item.Connection, 0, 32, ozmaDeathBodyR1160, ct);
					});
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
				byte[] preyTimerBodyR700 = RaidWorldCn115.EncodeTimer(timer);
				if (!(await PublishLegacyWireR700Async(run, c, "prey-clock", 583, preyTimerBodyR700, () => TrySend(c, 0, 583, preyTimerBodyR700, ct))))
				{
					return false;
				}
				sent.Timers[(1, 150)] = timer.Deadline;
			}
		}
		if (!sent.PreySymbolsInitialized)
		{
			if (!(await PublishLegacyWireR700Async(run, c, "prey-symbol-reset", 570, snapshot[0], () => TrySend(c, 0, 570, snapshot[0], ct))))
			{
				return false;
			}
			sent.PreySymbolsInitialized = true;
		}
		Cn110LegacyPreySymbolDeliveryR101.Result result = await Cn110LegacyPreySymbolDeliveryR101.PublishAsync(current, sent.PreySymbols, 255, (RaidWorldCn115.Symbol[] chunk) =>
		{
			byte[] preySymbolsBodyR700 = RaidWorldCn115.EncodeSymbols(chunk);
			return PublishLegacyWireR700Async(run, c, "prey-symbols", 570, preySymbolsBodyR700, () => TrySend(c, 0, 570, preySymbolsBodyR700, ct));
		});
		sent.PreySymbols = result.Confirmed;
		if (!result.Complete)
		{
			return false;
		}
		sent.Symbols = snapshot;
		return true;
	}

	private void QueuePreyNotice(RaidRun run, RaidBattle battle, byte operation)
	{
		if (!run.Pvf.IsPrey)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(run.Key);
		if ((object)snapshot == null)
		{
			return;
		}
		byte[] item = LegacyRaidWorldCn115.EncodeParticipants(new _003C_003Ez__ReadOnlySingleElementList<LegacyRaidWorldCn115.Party>(checked(new LegacyRaidWorldCn115.Party((int)battle.Profile.Id, operation, battle.Members.Select((RaidBattle.Participant p) => (ushort)p.Character).ToArray()))));
		foreach (Cn115RaidDirectory.Member item2 in snapshot.Members.Where(Current))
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
			SpecialDungeonCommitResult saved = runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, character), text, key, array, Clock.GetUtcNow(), (RaidRun next) =>
			{
				if (!next.SetPreyOrder(character, mark.Operation, mark.Party, mark.Area))
				{
					throw new InvalidDataException("Prey mark is not allowed by the current raid");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			});
			if ((object)saved != null)
			{
				RaidRun preyOrderRunR1100 = OwnedRun(c, text);
				await Publish(preyOrderRunR1100, ct);
				await PublishLegacyWireR1100Async(preyOrderRunR1100, c, "r1100:prey-order-response", 1635, saved.Response, () => TrySend(c, 1, 1635, saved.Response, ct));
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is DbException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Prey mark rejected: " + ex.Message, c.ConnectionId);
		}
	}

	private Task<bool> PublishPreyOrders(RaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		if (!run.Pvf.IsPrey)
		{
			return Task.FromResult(result: true);
		}
		return Cn110LegacyPreyOrderDeliveryR99.PublishAsync(run.Rules.MaximumParties, (int party) => (run.State == RaidRun.Status.Fighting) ? run.PreyOrders.GetValueOrDefault(party) : 0, sent.PreyOrders, (int party, int area) =>
		{
			byte[] preyOrderBodyR760 = PreyCn115.EncodeMark(new PreyCn115.Mark((area != 0) ? 1 : 2, party, area));
			return PublishLegacyWireR760Async(run, c, $"r760:prey-order:{party}", 1583, preyOrderBodyR760, () => TrySend(c, 0, 1583, preyOrderBodyR760, ct));
		});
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
				flag = move.AreaId <= 1;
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
				goto IL_00b3;
			}
			if (run.HasResult && value.State.Length == 2 && value.State[1] == run.PhaseIndex)
			{
				byte b = value.State[0];
				if (b >= 2 && b <= 6)
				{
					goto IL_00b3;
				}
			}
		}
		return false;
		IL_00b3:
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
			bool flag2;
			if (raidTownPosition.AreaId != 3)
			{
				if (c.QuestTownId != raidTownPosition.TownId)
				{
					goto IL_0151;
				}
				flag2 = c.QuestTownArea == raidTownPosition.AreaId;
			}
			else
			{
				flag2 = flag;
			}
			if (flag2)
			{
				return;
			}
		}
		goto IL_0151;
		IL_0151:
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
								if ((object)roster == null)
								{
									continue;
								}
								Cn115RaidDirectory.Member[] array3 = (from m in run.Members
									where !m.Expired && m.Party == party
									select roster.Members.SingleOrDefault((Cn115RaidDirectory.Member r) => r.Character == m.Character) into r
									where (object)r != null
									select r).ToArray();
								if (array3.Length != Enumerable.Count(run.Members, (RaidRun.Member m) => !m.Expired && m.Party == party) || array3.Any((Cn115RaidDirectory.Member m) =>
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
					byte[] movieBodyR1140 = Array.Empty<byte>();
					flag = await PublishLegacyWireR1140Async(raidRun, c, "r1140:legacy-movie-skip", 586, movieBodyR1140, () => TrySend(c, 0, 586, movieBodyR1140, ct));
				}
				if (flag)
				{
					sent.Skip = true;
				}
				return;
			}
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			string key = $"movie:{raidRun.PhaseIndex}:{raidRun.ResultStartedAt.Value.ToUnixTimeMilliseconds()}:{owner.Character}";
			if ((object)runs.Execute(owner, text, key, new byte[1] { 1 }, Clock.GetUtcNow(), (RaidRun next) =>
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
			RaidRun.PhaseReward phaseReward = run.RewardFor(run.PhaseIndex);
			if ((object)phaseReward == null || !phaseReward.Committed)
			{
				RaidRun.Member member = run.Members.First();
				SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
				string id = run.Id.ToString("N");
				Awards.Complete(actor, id, Clock.GetUtcNow(), System.Random.Shared);
				return runs.Find(actor, id, Clock.GetUtcNow()) ?? run;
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
				byte[] report = projection.Result(run.State != RaidRun.Status.Failed, phase, elapsed);
				byte[] resultStateR490 = RaidCommandCn115.EncodeState(3, phase);
				byte[] fiendStateR490 = (run.Pvf.IsFiendWar ? FiendWarCn115.EncodeState(3, (byte)phase, run.State != RaidRun.Status.Failed) : null);
				LegacyResultHeaderR490 legacyResultHeaderR = await PublishLegacyResultHeaderR490Async(run, c, report, resultStateR490, fiendStateR490, (ushort opcode, byte[] body) => PublishLegacyWireR1160Async(run, c, $"r1160:legacy-result-header:{opcode}", opcode, body, () => TrySend(c, 0, opcode, body, ct)));
				run = legacyResultHeaderR.Run;
				if (legacyResultHeaderR.Stage >= 1)
				{
					sent.Report = true;
				}
				if (legacyResultHeaderR.Stage >= 2)
				{
					delivery.State = resultStateR490;
				}
				if (legacyResultHeaderR.Stage >= 3 && fiendStateR490 != null)
				{
					sent.FiendState = fiendStateR490;
				}
				sent.Movie = legacyResultHeaderR.Complete;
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
			RaidRun.PhaseReward phaseReward = run.RewardFor(run.PhaseIndex);
			if ((object)phaseReward == null || !phaseReward.Committed || Awards == null)
			{
				return true;
			}
			RestoreLegacyPhaseRewardR312(run, c, sent);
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
		bool flag4;
		bool flag2;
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
				LegacyCardPublishR430 legacyCardPublishR = await PublishResultCardsR430Async(run, c, cards, (byte[] body) => PublishLegacyWireR1160Async(run, c, "r1160:legacy-result-card", 587, body, () => TrySend(c, 0, 587, body, ct)));
				run = legacyCardPublishR.Run;
				sent.NextCard = legacyCardPublishR.Cursor;
				if (!legacyCardPublishR.Complete)
				{
					return true;
				}
				if (await State(4))
				{
					sent.Cards = true;
					flag2 = run.State == RaidRun.Status.Succeeded;
					if (flag2)
					{
						flag2 = !(await PublishLegacyRaidFinalProgressR182Async(run, c, sent, ct));
					}
					if (flag2)
					{
						return true;
					}
					if (run.Pvf.IsPrey)
					{
						sent.CardOpenedAt = Clock.GetUtcNow();
					}
					bool flag3 = run.State == RaidRun.Status.Succeeded;
					if (flag3)
					{
						flag3 = (uint)run.Pvf.Kind <= 1u || run.Pvf.IsFiendWar;
					}
					flag4 = flag3;
					if (flag4)
					{
						flag4 = await State(6);
					}
					if (flag4)
					{
						sent.Waiting = true;
					}
				}
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Committed cards retained: " + ex.Message, c.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110LegacyRaidDeliveryR69.IsDisconnectedRecipient(ex2, c, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Committed cards retained: " + ex2.Message, c.ConnectionId);
			}
			return true;
		}
		flag2 = run.State == RaidRun.Status.Succeeded;
		if (flag2)
		{
			flag2 = !(await PublishLegacyRaidFinalProgressR182Async(run, c, sent, ct));
		}
		if (flag2)
		{
			return true;
		}
		if (run.State == RaidRun.Status.Intermission)
		{
			await State(5);
		}
		flag4 = run.State == RaidRun.Status.Succeeded;
		if (flag4)
		{
			flag4 = (uint)run.Pvf.Kind <= 1u || run.Pvf.IsFiendWar;
		}
		flag2 = flag4;
		if (flag2)
		{
			flag2 = await State(6);
		}
		if (flag2)
		{
			sent.Waiting = true;
		}
		if (run.Pvf.IsPrey && run.State == RaidRun.Status.Succeeded)
		{
			DateTimeOffset? cardOpenedAt2 = sent.CardOpenedAt;
			if (cardOpenedAt2.HasValue)
			{
				DateTimeOffset valueOrDefault = cardOpenedAt2.GetValueOrDefault();
				flag2 = Clock.GetUtcNow() >= valueOrDefault + PreyCardPresentation && preyTravel != null && c.QuestTownId == preyTravel.Town && c.QuestTownArea == preyTravel.Waiting;
				if (flag2)
				{
					flag2 = await State(6);
				}
				if (flag2)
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
				if (!(await PublishLegacyWireR1140Async(run, c, $"r1140:legacy-result-state:{state}", 574, body, () => TrySend(c, 0, 574, body, ct))))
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
					if (!(await PublishLegacyWireR1140Async(run, c, $"r1140:fiend-result-state:{state}", 1511, fiend, () => TrySend(c, 0, 1511, fiend, ct))))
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
		if (run.State != RaidRun.Status.Failed || !run.Members.All((RaidRun.Member m) => m.Expired || (run.Released.Contains(m.Character) && run.DepartureDeliveredR370(m.Character)) || (m.Connection > 0 && run.ResultDeliveredR370(m.Character, auction: false) && results.TryGetValue((run.Id.ToString("N"), m.Connection, run.PhaseIndex, run.ResultStartedAt), out ResultDelivery value) && value.Waiting)))
		{
			return;
		}
		RaidRun.Member member = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		string text = run.Id.ToString("N");
		if ((object)runs.Execute(actor, text, "failed-result-closed", new byte[1] { 1 }, Clock.GetUtcNow(), (RaidRun next) =>
		{
			if (!next.Close())
			{
				throw new InvalidDataException("Legacy failure changed");
			}
			return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null)
		{
			Cn115RaidDirectory.Snapshot snapshot = raids.ReturnToRecruitment(runs.Find(actor, text, Clock.GetUtcNow()));
			active.Remove(text);
			CompleteLegacyExitStateR370(text);
			if ((object)snapshot != null)
			{
				await DeliverRecruitmentDepartureR93(snapshot, ct);
			}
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
		string[] array3 = fiendRosters.Where((KeyValuePair<string, RosterProjection> p) =>
		{
			KeyValuePair<string, RosterProjection> keyValuePair = p;
			return keyValuePair.Value.Expires <= Clock.GetUtcNow();
		}).Select((KeyValuePair<string, RosterProjection> p) =>
		{
			KeyValuePair<string, RosterProjection> keyValuePair = p;
			return keyValuePair.Key;
		}).ToArray();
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
						bool flag = (uint)run.Pvf.Kind > 1u;
						RaidRun.Status state;
						if (!flag)
						{
							state = run.State;
							flag = ((uint)(state - 2) > 2u && state != RaidRun.Status.Succeeded) || 1 == 0;
						}
						if (flag)
						{
							return false;
						}
						if (frame.Length != 29)
						{
							return true;
						}
						byte[] body = Cn115PacketCipher.Transform(cn115KeyMaterial, 72, frame.Span.Slice(13), encrypt: false);
						if ((uint)(body[0] - 1) > 1u || body[1] != 2 || body[2] > 1)
						{
							return true;
						}
						SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
						await Advance(id, owner, ct);
						run = OwnedRun(c, id);
						state = run.State;
						if ((uint)(state - 2) > 2u && state != RaidRun.Status.Succeeded)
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
										goto IL_042b;
									}
								}
							}
							return false;
						}
						goto IL_042b;
						IL_042b:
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
					byte[] sirocoResetBodyR1140 = RaidWorldCn115.EncodeSymbols(Array.Empty<RaidWorldCn115.Symbol>(), reset: true);
					if (!(await PublishLegacyWireR1140Async(run, c, $"r1140:siroco-reset:{run.PhaseIndex}", 570, sirocoResetBodyR1140, () => TrySend(c, 0, 570, sirocoResetBodyR1140, ct))))
					{
						return false;
					}
					sent.SirocoSymbolPhase = run.PhaseIndex;
					sent.SirocoSymbols.Clear();
					sent.SirocoSets.Clear();
				}
				Dictionary<string, int> view = phase.Symbols.ToDictionary((KeyValuePair<string, int> p) => p.Key, (KeyValuePair<string, int> p) => p.Value);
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
				foreach (KeyValuePair<string, int> item2 in run.Pvf.Symbols.Where((KeyValuePair<string, int> p) => sent.SirocoSymbols.ContainsKey(p.Value) && !view.ContainsKey(p.Key)))
				{
					view[item2.Key] = 0;
				}
				KeyValuePair<string, int>[] source = view.Where((KeyValuePair<string, int> p) =>
				{
					IReadOnlyDictionary<string, int> symbols = run.Pvf.Symbols;
					KeyValuePair<string, int> keyValuePair2 = p;
					return symbols.ContainsKey(keyValuePair2.Key);
				}).Where((KeyValuePair<string, int> p) =>
				{
					Dictionary<int, int> sirocoSymbols = sent.SirocoSymbols;
					IReadOnlyDictionary<string, int> symbols = run.Pvf.Symbols;
					KeyValuePair<string, int> keyValuePair2 = p;
					if (sirocoSymbols.TryGetValue(symbols[keyValuePair2.Key], out var value2))
					{
						int num2 = value2;
						keyValuePair2 = p;
						if (num2 == keyValuePair2.Value)
						{
							IReadOnlyDictionary<string, long> authoredSets = phase.AuthoredSets;
							keyValuePair2 = p;
							long valueOrDefault = authoredSets.GetValueOrDefault(keyValuePair2.Key);
							Dictionary<string, long> sirocoSets = sent.SirocoSets;
							keyValuePair2 = p;
							return valueOrDefault != sirocoSets.GetValueOrDefault(keyValuePair2.Key);
						}
					}
					return true;
				}).OrderBy((KeyValuePair<string, int> p) =>
				{
					IReadOnlyDictionary<string, int> symbols = run.Pvf.Symbols;
					KeyValuePair<string, int> keyValuePair2 = p;
					return symbols[keyValuePair2.Key];
				})
					.ToArray();
				foreach (KeyValuePair<string, int>[] chunk in source.Chunk(255))
				{
					byte[] sirocoSymbolsBodyR1140 = RaidWorldCn115.EncodeSymbols(chunk.Select((KeyValuePair<string, int> p) => new RaidWorldCn115.Symbol(run.Pvf.Symbols[p.Key], p.Value)).ToArray());
					if (!(await PublishLegacyWireR1140Async(run, c, $"r1140:siroco-symbols:{run.PhaseIndex}:{chunk[0].Key}", 570, sirocoSymbolsBodyR1140, () => TrySend(c, 0, 570, sirocoSymbolsBodyR1140, ct))))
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
				if ((uint)catalogs[snapshot.Options.Raid].Kind <= 1u)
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
						goto IL_0b84;
					}
					byte[] cn115KeyMaterial2 = c.Cn115KeyMaterial;
					if (cn115KeyMaterial2 == null || cn115KeyMaterial2.Length != 334 || frame.Length != 45)
					{
						goto IL_0b84;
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
					bool flag2;
					if (flag)
					{
						flag2 = request2.AreaId <= 1;
						flag = flag2;
					}
					if (flag)
					{
						return await HandleLeaveAsync(c, frame, ct, 36);
					}
					FiendWarRules.Variant rules = raidRun.Pvf.FiendWarVariant(raidRun.IsSolo);
					RaidRun.Member member = raidRun.Find(owner.Character);
					flag = request2.AreaId <= 1;
					flag2 = flag;
					if (!flag2)
					{
						flag2 = c.QuestTownArea <= 1;
					}
					bool supplyVisit = flag2;
					if (raidRun.State != RaidRun.Status.Fighting || c.QuestAdventure != null || c.QuestDungeonMenu || request2.TownId != rules.Town || c.QuestTownId != rules.Town || request2.AreaId > int.MaxValue || (!supplyVisit && c.QuestTownArea != raidRun.FiendWarAreaFor(member.Party)))
					{
						return true;
					}
					string key = $"town:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
					SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(owner, id, key, body, Clock.GetUtcNow(), checked((RaidRun next) =>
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
					goto end_IL_0478;
					IL_0b84:
					return true;
					end_IL_0478:;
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
					goto IL_0284;
				}
				RaidRun raidRun = runs.Find(new SpecialDungeonOwner(item.Account, item.Character), preyRun, Clock.GetUtcNow());
				if (raidRun != null && PreyViewReady(raidRun, c))
				{
					goto IL_0284;
				}
				continue;
				IL_0284:
				await item.Restore.PublishAsync(item.Initialize, () => Cn115TownQuestRefresh.RestoreUserStateAsync(c, item.Character, ct), () => adventure.MoveLegacyTownAsync(c, item.Request, ct));
				townDeliveries.Remove(pair.Key);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Owned town movement retained: " + ex.Message, c.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110LegacyRaidDeliveryR69.IsDisconnectedRecipient(ex2, c, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "LEGACY-RAID", "Owned town movement retained: " + ex2.Message, c.ConnectionId);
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
		byte[] array2 = array;
		foreach (byte party in array2)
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
			if ((object)raid == null)
			{
				continue;
			}
			Cn115RaidDirectory.Member[] array3 = (from m in run.Members
				where !m.Expired && m.Party == party
				select raid.Members.SingleOrDefault((Cn115RaidDirectory.Member r) => r.Character == m.Character) into r
				where (object)r != null
				select r).ToArray();
			if (array3.Length != Enumerable.Count(run.Members, (RaidRun.Member m) => !m.Expired && m.Party == party) || array3.Any((Cn115RaidDirectory.Member m) => !Current(m) || townDeliveries.ContainsKey(m.Connection.ConnectionId) || m.Connection.QuestAdventure != null || m.Connection.QuestDungeonMenu || m.Connection.QuestTownId != rules.Town || m.Connection.QuestTownArea != area))
			{
				continue;
			}
			GameConnectionState leader = array3.SingleOrDefault((Cn115RaidDirectory.Member m) => m.Character == run.PartyLeader(party))?.Connection;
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
