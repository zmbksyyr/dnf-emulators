using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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

		public Cn110ModernRaidLifeDeliveryR87 Life = new Cn110ModernRaidLifeDeliveryR87();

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

		public int RaidCardCursor;

		public bool AuctionPreview;

		public bool AuctionMembers;

		public bool AuctionComplete;

		public int AuctionBase;

		public int AuctionStarted = -1;

		public Cn110RaidAuctionStartDeliveryR78 AuctionStart = new Cn110RaidAuctionStartDeliveryR78();

		public long AuctionRevision = -1L;

		public long AuctionWalletRevision = -1L;

		public RaidAuction.Stage? AuctionState;

		public int? Potions;

		public string? DungeonPotionEntry;

		public Dictionary<string, int>? Symbols;

		public Cn110RaidSymbolDeliveryR83 SymbolDelivery = new Cn110RaidSymbolDeliveryR83();

		public Dictionary<(int, int), int> Timers = new Dictionary<(int, int), int>();

		public IReadOnlyDictionary<int, BakalWorldCn115.Monster>? Monsters;

		public Cn110BakalPortraitDeliveryR82 BakalPortraits = new Cn110BakalPortraitDeliveryR82();

		public Cn110BakalLifeDeliveryR86 BakalLife = new Cn110BakalLifeDeliveryR86();

		public byte[] Parties = Array.Empty<byte>();

		public byte[] BuffStock = Array.Empty<byte>();

		public byte[] MistMembers = Array.Empty<byte>();

		public byte[] MistChoices = Array.Empty<byte>();

		public DateTimeOffset? MistDeadline;

		public MistBoardDelivery? MistBoard;

		public long? MistBeastPulseSerial;

		public long MistBeastPulseStarted;

		public bool MistWorldProjectionConfirmedR124;

		public long? BuffCastSerial;

		public Dictionary<int, bool> Availability = new Dictionary<int, bool>();

		public Cn110NabelBoardDeliveryR117 NabelBoard = new Cn110NabelBoardDeliveryR117();

		public Cn110NabelLifeDeliveryR85 NabelLife = new Cn110NabelLifeDeliveryR85();

		public byte[]? InaeLocations;

		public byte[]? InaeObjects;

		public DateTimeOffset? InaeDeadline;

		public byte[]? InaeCoins;

		public (int Phase, int Floor, byte Used, byte Bonus)? MistCoins;

		public byte[]? InaeBoard;

		public Dictionary<int, byte[]> InaeParticipants = new Dictionary<int, byte[]>();

		public Cn110InaeProgressDeliveryR81 InaeProgress = new Cn110InaeProgressDeliveryR81();

		public bool DiregiePartyPrompt;

		public bool DiregieObjects;

		public byte[]? DiregieLocations;

		public bool DiregieMarker;

		public bool DiregieSymbolClear;

		public bool DiregieSymbolTable;

		public bool DiregiePhaseFlag;

		public bool DiregieTimer;

		public DateTimeOffset DiregieEnergyBase;

		public DateTimeOffset DiregieHeartbeatAt;

		public int DiregieEnergy;

		public bool DiregieLimit;

		public bool DiregiePhaseMarker;

		public bool DiregieObjectRows;

		public bool DiregieGates;

		public bool DiregieOwners;

		public bool DiregieSquad;

		public bool DiregieSquadOwners;

		public bool DiregieRoute;

		public bool DiregieRouteClock;

		public bool DiregieStatus;

		public bool DiregieTimerTail;

		public int DiregieOutboxSent;

		public readonly HashSet<int> ActiveMarkers = new HashSet<int>();

		public readonly HashSet<(int Main, int Sub)> ActiveBoardTimers = new HashSet<(int, int)>();

		public int? FusionResult;

		public readonly HashSet<long> DiregieOutboxDelivered = new HashSet<long>();

		public Cn110MistResultDelivery MistResult { get; } = new Cn110MistResultDelivery();
	}

	private sealed record Receipt(byte[] Identity, uint Raid);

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

	private sealed class NabelRoomLoadBarrier
	{
		public required RaidBattle Battle { get; init; }

		public required int Room { get; init; }

		public DateTimeOffset StartedAt { get; init; }

		public Dictionary<long, RaidBattle.Participant> Expected { get; } = new Dictionary<long, RaidBattle.Participant>();

		public HashSet<long> Loaded { get; } = new HashSet<long>();

		public bool Released;
	}

	private Lazy<QuestAdventureProfile>? michaelaField;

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

	private long loopGeneration;

	private long tick;

	public const int InaeRaid = 13;

	private Func<int, QuestAdventureProfile>? inaeScene;

	private Func<int, int, int, int, PvfInaeAdventure.Spawn>? inaeSpawn;

	private readonly HashSet<(string Run, long Character)> inaeTownEntries = new HashSet<(string, long)>();

	private readonly Dictionary<(long Connection, long Character, ushort Sequence), Cn110ModernRaidLeaveDeliveryR80> modernLeaves = new Dictionary<(long, long, ushort), Cn110ModernRaidLeaveDeliveryR80>();

	private readonly Dictionary<long, Cn110ModernRaidRecruitmentRosterDeliveryR88> recruitmentRosters = new Dictionary<long, Cn110ModernRaidRecruitmentRosterDeliveryR88>();

	private readonly List<InaeMapConsent> inaeMapVotes = new List<InaeMapConsent>();

	private readonly Dictionary<(long Connection, ushort Opcode, ushort Sequence), (string Run, byte[] Body)> inaeVoteReceipts = new Dictionary<(long, ushort, ushort), (string, byte[])>();

	private const ushort StackableDungeonLimit = 1584;

	private Func<PvfModernRaidCatalog.Entry, int, QuestAdventureProfile>? mistScene;

	private readonly Dictionary<long, int> mistMenus = new Dictionary<long, int>();

	private readonly Dictionary<(string Run, long Character, long Connection), Cn110MistCombatPartyDeliveryR84> mistCombatPartyDeliveriesR84 = new Dictionary<(string, long, long), Cn110MistCombatPartyDeliveryR84>();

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

	private readonly Dictionary<(string Run, byte Party), NabelRoomLoadBarrier> nabelLoadBarriers = new Dictionary<(string, byte), NabelRoomLoadBarrier>();

	public TimeSpan NabelLoadBarrierTimeout { get; set; } = TimeSpan.FromSeconds(10L);

	private readonly Dictionary<(long Connection, ushort Sequence), Cn110NabelLeaveDeliveryR79> nabelLeaves = new Dictionary<(long, ushort), Cn110NabelLeaveDeliveryR79>();

	private readonly Dictionary<(long Connection, ushort Sequence), Cn110NabelAuctionDepartureDeliveryR109> nabelAuctionDeparturesR109 = new Dictionary<(long, ushort), Cn110NabelAuctionDepartureDeliveryR109>();

	private readonly Dictionary<(long Connection, ushort Sequence), Cn110NabelPartyCreateDeliveryR110> nabelPartyCreatesR110 = new Dictionary<(long, ushort), Cn110NabelPartyCreateDeliveryR110>();

	private readonly Dictionary<string, Cn110InaePartyRosterDeliveryR111> inaePartyRostersR111 = new Dictionary<string, Cn110InaePartyRosterDeliveryR111>();

	private readonly Dictionary<(long Connection, ushort Sequence), Cn110RaidMapOrderCommitDeliveryR112> mapOrderCommitsR112 = new Dictionary<(long, ushort), Cn110RaidMapOrderCommitDeliveryR112>();

	private readonly Dictionary<(long Connection, ushort Sequence), Cn110InaePhaseReviveDeliveryR115> inaePhaseRevivesR115 = new Dictionary<(long, ushort), Cn110InaePhaseReviveDeliveryR115>();

	private readonly Dictionary<(string Run, long Character), RaidBattle.Participant> roomReturns = new Dictionary<(string, long), RaidBattle.Participant>();

	private readonly HashSet<(string Run, long Character)> roomReturnAcknowledgements = new HashSet<(string, long)>();

	private readonly HashSet<(string Run, long Character)> roomReturnExits = new HashSet<(string, long)>();

	private readonly Dictionary<long, Cn110ModernRaidLeaveDeliveryR80> pendingNpcLeaves = new Dictionary<long, Cn110ModernRaidLeaveDeliveryR80>();

	private static readonly (int Main, int Sub)[] DiregieTeardownTimerIds = new (int, int)[7]
	{
		(0, 0),
		(1, 0),
		(2, 0),
		(3, 0),
		(1002, 0),
		(5001, 0),
		(5002, 0)
	};

	public Cn115RaidAuction? Auction { get; private set; }

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public SemaphoreSlim? OperationGate { get; set; }

	public Cn115LegacyRaidPreparation? Legacy { get; set; }

	public TimeSpan VoteLifetime { get; set; } = TimeSpan.FromSeconds(21L);

	public Cn115Fatigue? RosterFatigue { get; set; }

	public Cn115PartyWireOptions InaePartyWire { get; set; } = new Cn115PartyWireOptions();

	public PvfDungeonPotionCatalog? PotionRules { get; set; }

	public Cn115PartyWireOptions MistPartyWire { get; set; } = new Cn115PartyWireOptions();

	public TimeSpan NabelHomeGrace { get; set; } = TimeSpan.FromSeconds(3L);

	public Cn115PartyWireOptions NabelPartyWire { get; set; } = new Cn115PartyWireOptions();

	public Cn115RaidAwards? Awards { get; set; }

	public Func<GameConnectionState, long, long, CancellationToken, Task>? PublishClearQuests { get; set; }

	public Cn115AiDungeonLearningService? DungeonLearning { get; set; }

	internal bool IsSuppressedRaidCampOrRelay(GameConnectionState c, QuestAdventureState state)
	{
		if (state.Raid == null)
		{
			return false;
		}
		if (c.Session.AccountId is not long acc || c.Session.SelectedCharacterId is not long ch)
		{
			return false;
		}
		Cn115RaidDirectory.Snapshot? raidSnap = raids.Find(c);
		if (raidSnap == null || !catalog.Entries.ContainsKey(raidSnap.Options.Raid))
		{
			return false;
		}
		ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(acc, ch), state.Raid.RunId, Clock.GetUtcNow());
		if (run == null)
		{
			return false;
		}
		int dungeonId = unchecked((int)state.Profile.Id);
		if (run.IsMistRelayDungeon(dungeonId))
		{
			return true;
		}
		if (run.IsNabel)
		{
			int campDungeon = run.NabelLocation(90)?.DungeonIndex ?? 0;
			if (campDungeon > 0 && dungeonId == campDungeon)
			{
				return true;
			}
		}
		return false;
	}

	public void AttachMichaelaField(Cn115QuestAdventure scenes, Func<QuestAdventureProfile> readField)
	{
		michaelaField = new Lazy<QuestAdventureProfile>(readField);
		scenes.MichaelaFieldRequest = HandleMichaelaField;
	}

	private Lobby31? OwnedMichaelaField(GameConnectionState c)
	{
		if (michaelaField != null && adventure != null)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long account = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long actor = accountId.GetValueOrDefault();
					if (!c.StreamBroken && !c.Disconnected.IsCancellationRequested)
					{
						Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
						if (!(snapshot == null) && michaelaLobbies.TryGetValue(snapshot.Key, out Lobby31 value) && !(snapshot.RunId != value.Id) && value.Presented && snapshot.Options.Raid == 15 && snapshot.Members.Any((Cn115RaidDirectory.Member m) => m.Connection == c && m.Account == account && m.Character == actor && m.Current) && raids.SameEntry(snapshot.Server, snapshot.Channel, c.Cn115ServerNo, c.Cn115ChannelNo))
						{
							QuestAdventureState questAdventure = c.QuestAdventure;
							if ((questAdventure == null || !(questAdventure.MichaelaLobbyId != value.Id)) && !c.PendingReturnTownCharacterId.HasValue && !c.PendingTownTeleport.HasValue)
							{
								return value;
							}
						}
						return null;
					}
				}
			}
		}
		return null;
	}

	private async Task<QuestAdventureProfile?> FieldFor(GameConnectionState c, CancellationToken ct)
	{
		try
		{
			QuestAdventureProfile value = michaelaField.Value;
			adventure.ValidateLegacyRaidMember(c, value);
			return value;
		}
		catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is ArgumentException || ex is PvfFormatException || ex is InvalidOperationException || ex is KeyNotFoundException || ex is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Michaela field rejected [tag=michaela-parity-56.0.21.0-v2]: " + ex.Message, c.ConnectionId);
			return null;
		}
	}

	private async Task EnterField32(GameConnectionState c, Lobby31 lobby, QuestAdventureProfile field, CancellationToken ct)
	{
		LogicalSession.IdentityStamp ownerR620 = c.Session.ReadIdentity();
		if (await adventure.EnterMichaelaLobby(c, c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, lobby.Id, field, ct) && c.Session.Owns(ownerR620) && !c.Disconnected.IsCancellationRequested && c.QuestAdventure?.MichaelaLobbyId == lobby.Id)
		{
			lobby.VisitedField = true;
			lobby.MenuOwners.Remove(c.ConnectionId);
			long? character = ownerR620.Character;
			if (character.HasValue)
			{
				long valueOrDefault = character.GetValueOrDefault();
				lobby.FieldMembers.Add(valueOrDefault);
			}
		}
	}

	public async Task<bool> HandleMichaelaTitle(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length >= 45 && (frame.Length - 13) % 16 == 0 && Cn110CharacterBulk.InTown(c))
		{
			Lobby31 lobby = OwnedMichaelaField(c);
			if (lobby != null)
			{
				PartyCn115.CreateRequest createRequest;
				ReadOnlySpan<byte> span;
				try
				{
					span = frame.Span;
					createRequest = PartyCn115.ParseCreate(Cn115PacketCipher.Transform(cn115KeyMaterial, 12, span.Slice(13, span.Length - 13), encrypt: false));
				}
				catch (InvalidDataException)
				{
					return false;
				}
				if ((object)createRequest == null || createRequest.Mode != 0 || createRequest.Action != 0)
				{
					return false;
				}
				if (((ReadOnlySpan<byte>)createRequest.Title.AsSpan()).SequenceEqual("#mch info"u8))
				{
					await TrySend(c, 1, 12, LegionCommandCn115.Failure(MistPartyWire.FailureCode), ct);
					Cn110MichaelaFieldR32.Requests fieldRequests = lobby.FieldRequests;
					long connectionId = c.ConnectionId;
					span = frame.Span;
					if (fieldRequests.Accept(connectionId, BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(11, span.Length - 11))))
					{
						Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
						if ((object)snapshot != null)
						{
							await PublishMichaelaWorldSnapshotR2Async(snapshot, lobby, resetSymbols: false, ct, c);
						}
					}
					return true;
				}
				if (!((ReadOnlySpan<byte>)createRequest.Title.AsSpan()).SequenceEqual("#mch field"u8))
				{
					return false;
				}
				await TrySend(c, 1, 12, LegionCommandCn115.Failure(MistPartyWire.FailureCode), ct);
				Cn110MichaelaFieldR32.Requests fieldRequests2 = lobby.FieldRequests;
				long connectionId2 = c.ConnectionId;
				span = frame.Span;
				bool flag = fieldRequests2.Accept(connectionId2, BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(11, span.Length - 11)));
				QuestAdventureProfile field = default;
				if (flag)
				{
					field = await FieldFor(c, ct);
					flag = (object)field != null;
				}
				if (flag)
				{
					await EnterField32(c, lobby, field, ct);
				}
				return true;
			}
		}
		return false;
	}

	private async Task<bool> HandleMichaelaField(GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Lobby31 lobby;
		LogicalSession.IdentityStamp ownerR640;
		if (frame.Length >= 13)
		{
			byte[] keys = c.Cn115KeyMaterial;
			if (keys != null && keys.Length == 334)
			{
				lobby = OwnedMichaelaField(c);
				if (lobby != null)
				{
					QuestAdventureState scene = c.QuestAdventure;
					bool inField = scene != null && scene.Profile.Id != lobby.Home.Id;
					bool flag = lobby.MenuOwners.Contains(c.ConnectionId) && c.QuestDungeonMenu;
					ownerR640 = c.Session.ReadIdentity();
					if (!CurrentR())
					{
						return true;
					}
					ReadOnlySpan<byte> span = frame.Span;
					ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(11, span.Length - 11));
					bool flag2;
					switch (op)
					{
					case 2305:
					{
						if (frame.Length < 45)
						{
							return true;
						}
						ushort op4 = op;
						span = frame.Span;
						byte[] array2 = Cn115PacketCipher.Transform(keys, op4, span.Slice(13, span.Length - 13), encrypt: false);
						RaidObjectDamageCn115.Damage damage;
						try
						{
							damage = RaidObjectDamageCn115.ParseDamage(array2);
						}
						catch (InvalidDataException)
						{
							return true;
						}
						Cn115RaidDirectory.Snapshot dmgGroup = raids.Find(c);
						if ((object)dmgGroup != null)
						{
							long value = c.Session.SelectedCharacterId.Value;
							byte partyNo = EffectiveMichaelaParty(dmgGroup, value);
							MichaelaNodeState targetNode = FindMichaelaDamageTarget(lobby, damage, scene);
							if (targetNode != null && !targetNode.Removed)
							{
								targetNode.ApplyCumulativePartyDamage(partyNo, damage.Total);
								await TrySend(c, 1, op, new byte[1] { 1 }, ct);
								byte[] updated2946 = MichaelaWorldCn115.Encode(2946, new _003C_003Ez__ReadOnlySingleElementList<byte[]>(EncodeMichaelaObjectHp2946(targetNode, lobby.Mode == MichaelaMode.Single)));
								foreach (GameConnectionState item in from m in dmgGroup.Members.Where(Current)
									select m.Connection)
								{
									await TrySend(item, 0, 2946, updated2946, ct);
								}
								if (targetNode.IsDefeatedByObjectDamage())
								{
									targetNode.ClearedByObjectDamage = true;
									lobby.AstrolabeCombat = true;
									Lobby31 lobby2 = lobby;
									lobby2.ActiveLocationId.GetValueOrDefault();
									if (!lobby2.ActiveLocationId.HasValue)
									{
										int locId = targetNode.LocId;
										lobby2.ActiveLocationId = locId;
									}
									if (inField && scene != null)
									{
										lobby2 = lobby;
										lobby2.ActiveDungeonId.GetValueOrDefault();
										if (!lobby2.ActiveDungeonId.HasValue)
										{
											uint id = scene.Profile.Id;
											lobby2.ActiveDungeonId = id;
										}
										foreach (Cn115RaidDirectory.Member item2 in dmgGroup.Members.Where((Cn115RaidDirectory.Member m) =>
										{
											if (Current(m))
											{
												QuestAdventureState questAdventure4 = m.Connection.QuestAdventure;
												if (questAdventure4 != null && questAdventure4.MichaelaLobbyId == lobby.Id)
												{
													return questAdventure4.Profile.Id == scene.Profile.Id || questAdventure4.Profile.Id == (uint)targetNode.DungeonId;
												}
											}
											return false;
										}))
										{
											GameConnectionState mc = item2.Connection;
											QuestAdventureState qs = mc.QuestAdventure;
											byte[][] records = qs.CurrentRoom.Map.Records;
											for (int num3 = 0; num3 < records.Length; num3++)
											{
												ushort num4 = BinaryPrimitives.ReadUInt16LittleEndian(records[num3].AsSpan(6));
												if ((!qs.CurrentRoom.NonBlockingEntities.Contains(num4) || qs.CurrentRoom.ClearSignalEntities.Contains(num4)) && qs.Dead.Add(num4))
												{
													await adventure.LegionDeathAsync(mc, num4, ct);
												}
											}
											if (!qs.Clear)
											{
												await adventure.TryClearMichaelaFieldR1739(mc, qs, ct);
												if (!qs.Clear)
												{
													await adventure.ForceClearMichaelaRouteR32Async(mc, qs, ct);
												}
											}
										}
									}
									lobby2 = lobby;
									lobby2.CombatClearedAt.GetValueOrDefault();
									if (!lobby2.CombatClearedAt.HasValue)
									{
										DateTimeOffset utcNow = Clock.GetUtcNow();
										lobby2.CombatClearedAt = utcNow;
									}
									await PublishMichaelaClearedNodeNoticeR2Async(c, dmgGroup, lobby, scene, ct, targetNode);
									Schedule(michaelaOnly: true);
								}
								return true;
							}
						}
						await TrySend(c, 1, op, new byte[1] { 1 }, ct);
						return true;
					}
					case 2307:
						if (frame.Length >= 30)
						{
							Cn115RaidDirectory.Snapshot snapshot3 = raids.Find(c);
							if ((object)snapshot3 != null)
							{
								ushort op3 = op;
								span = frame.Span;
								byte[] plain = Cn115PacketCipher.Transform(keys, op3, span.Slice(13, span.Length - 13), encrypt: false);
								if (c.QuestAdventure != null)
								{
									DungeonLearning?.OnGroggyWindowTriggered((int)c.QuestAdventure.Profile.Id, snapshot3.Members.Select(m => m.Account), 15);
								}
								return await HandleMichaelaObjectNeutralizeAsync(c, snapshot3, lobby, plain, ct);
							}
						}
						await TrySend(c, 1, op, new byte[1] { 1 }, ct);
						return true;
					case 2468:
						if (frame.Length >= 21)
						{
							Cn115RaidDirectory.Snapshot snapshot5 = raids.Find(c);
							if ((object)snapshot5 != null)
							{
								ushort op6 = op;
								span = frame.Span;
								byte[] buffPlain = Cn115PacketCipher.Transform(keys, op6, span.Slice(13, span.Length - 13), encrypt: false);
								if (c.QuestAdventure != null)
								{
									DungeonLearning?.OnGroggyWindowTriggered((int)c.QuestAdventure.Profile.Id, snapshot5.Members.Select(m => m.Account), 15);
								}
								return await HandleMichaelaChainPullAsync(c, snapshot5, lobby, buffPlain, ct);
							}
						}
						await TrySend(c, 1, op, new byte[1] { 1 }, ct);
						return true;
					case 2470:
						if (frame.Length >= 29)
						{
							Cn115RaidDirectory.Snapshot snapshot4 = raids.Find(c);
							if ((object)snapshot4 != null)
							{
								ushort op5 = op;
								span = frame.Span;
								byte[] array3 = Cn115PacketCipher.Transform(keys, op5, span.Slice(13, span.Length - 13), encrypt: false);
								if (array3.Length >= 16)
								{
									long value2 = c.Session.SelectedCharacterId.Value;
									long num5 = BinaryPrimitives.ReadInt32LittleEndian(array3.AsSpan(4, 4));
									long num6 = BinaryPrimitives.ReadInt32LittleEndian(array3.AsSpan(8, 4));
									long num7 = BinaryPrimitives.ReadInt32LittleEndian(array3.AsSpan(12, 4));
									long num8 = num5 - num6 * 120000 - num7 * 200000;
									lobby.MemberScores[value2] = lobby.MemberScores.GetValueOrDefault(value2) + num8;
									await BroadcastMichaelaScoresR2Async(snapshot4, lobby, ct);
								}
							}
						}
						await TrySend(c, 1, op, new byte[1] { 1 }, ct);
						return true;
					case 2500:
					{
						long valueOrDefault = c.Session.SelectedCharacterId.GetValueOrDefault();
						log.Write(ProtocolLogLevel.Info, "RAID", $"Michaela Hard DemiGod ascend C2500 received [tag={"michaela-parity-56.0.21.0-v2"}] actor={valueOrDefault} pickedDemiGod={lobby.PickedDemiGodActorId} phase={lobby.Phase}", c.ConnectionId);
						if (c.QuestAdventure != null)
						{
							IEnumerable<long> demiAccounts = raids.Find(c) is { } demiSnap
								? demiSnap.Members.Select(m => m.Account)
								: (c.Session.AccountId is long accId ? new long[] { accId } : Array.Empty<long>());
							DungeonLearning?.OnGroggyWindowTriggered((int)c.QuestAdventure.Profile.Id, demiAccounts, 20);
						}
						await TrySend(c, 1, op, new byte[1] { 1 }, ct);
						return true;
					}
					case 2469:
					{
						Cn115RaidDirectory.Snapshot snapshot2 = raids.Find(c);
						if ((object)snapshot2 != null)
						{
							await HandleMichaelaIntrudeBindingC2469Async(c, snapshot2, lobby, ct);
							return true;
						}
						await TrySend(c, 1, op, new byte[1] { 1 }, ct);
						return true;
					}
					case 2369:
						if (frame.Length >= 21)
						{
							Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
							if ((object)snapshot != null)
							{
								ushort op2 = op;
								span = frame.Span;
								byte[] array = Cn115PacketCipher.Transform(keys, op2, span.Slice(13, span.Length - 13), encrypt: false);
								if (array.Length >= 8)
								{
									int num = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(0, 4));
									int num2 = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(4, 4));
									if (num == 2 && num2 >= 2 && num2 <= 28)
									{
										byte key = EffectiveMichaelaParty(snapshot, c.Session.SelectedCharacterId.GetValueOrDefault());
										lobby.PartyPendingChainDestLoc[key] = num2;
									}
								}
							}
						}
						await TrySend(c, 1, op, new byte[1] { 1 }, ct);
						return true;
					case 2366:
					case 2368:
					case 2370:
					case 2371:
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					if (flag2)
					{
						await TrySend(c, 1, op, new byte[1] { 1 }, ct);
						return true;
					}
					if (op == 2367)
					{
						int locId = frame.Length;
						flag2 = ((locId == 21 || locId == 29) ? true : false);
						if (!flag2 || PartyRunStoreR1729 == null)
						{
							return true;
						}
						span = frame.Span;
						byte[] updated2946 = Cn115PacketCipher.Transform(keys, 2367, span.Slice(13, span.Length - 13), encrypt: false);
						if (((updated2946.Length == 16) & inField) && !scene.Loaded)
						{
							if (((ReadOnlySpan<byte>)updated2946.AsSpan(13)).IndexOfAnyExcept((byte)0) >= 0)
							{
								return true;
							}
							if (!CurrentR())
							{
								return true;
							}
							long value3 = c.Session.SelectedCharacterId.Value;
							SpecialDungeonOwner actor = new SpecialDungeonOwner(c.Session.AccountId.Value, value3);
							if (lobby.FieldEntryGenerations.GetValueOrDefault(value3) == 0 && !PartyRunStoreR1729.AcknowledgePartyMemberR1725(actor, lobby.Id, "c2367", updated2946.AsSpan(0, 13).ToArray(), new byte[1] { 1 }))
							{
								return true;
							}
							if (!CurrentR())
							{
								return true;
							}
							await TrySend(c, 1, 2367, new byte[1] { 1 }, ct);
							return true;
						}
						int locId2 = ((updated2946.Length >= 5 && ((ReadOnlySpan<byte>)updated2946.AsSpan(1, 4)).IndexOfAnyExcept((byte)0) >= 0) ? BinaryPrimitives.ReadInt32LittleEndian(updated2946.AsSpan(1, 4)) : updated2946[0]);
						if (inField && !lobby.AstrolabeCombat && scene.Profile.Id == michaelaField?.Value.Id && frame.Length == 21 && updated2946.Length == 8 && Cn110MichaelaFieldR32.FieldXForLocation(locId2) >= 0)
						{
							if (!(await TrySend(c, 1, 2367, new byte[1] { 1 }, ct)))
							{
								return true;
							}
							if (!CurrentR())
							{
								return true;
							}
							lobby.TeleportRouteActive = true;
							if (scene.Loaded)
							{
								await MoveMichaelaLobbyPartyToLocationAsync(c, lobby, scene, locId2, ct);
							}
							return true;
						}
						if (inField && !scene.Loaded && lobby.AstrolabeCombat && lobby.ActiveLocationId == locId2)
						{
							await TrySend(c, 1, 2367, new byte[1] { 1 }, ct);
							return true;
						}
						if (lobby.BlockTeleportFlag && lobby.IntrudeStarted && !lobby.IntrudeCompleted)
						{
							log.Write(ProtocolLogLevel.Warn, "MICHAELA", $"C2367 loc={locId2} rejected: teleport blocked during active Intrude (stage={lobby.IntrudeStage})", c.ConnectionId);
							await TrySend(c, 1, 2367, new byte[1], ct);
							return true;
						}
						QuestAdventureProfile questAdventureProfile;
						DateTimeOffset enterNow;
						MichaelaMode mode;
						checked
						{
							if (locId2 == 1)
							{
								Cn115RaidDirectory.Snapshot homeGroup = raids.Find(c);
								if ((object)homeGroup != null)
								{
									long value4 = c.Session.SelectedCharacterId.Value;
									byte squadParty = EffectiveMichaelaParty(homeGroup, value4);
									long num9 = ResolveRaidSquadLeader(homeGroup, squadParty);
									if (num9 != 0L && value4 != num9)
									{
										log.Write(ProtocolLogLevel.Warn, "MICHAELA", $"C2367 home return rejected: char={value4} is not party={squadParty} leader={num9}", c.ConnectionId);
										await TrySend(c, 1, 2367, new byte[1], ct);
										return true;
									}
									await TrySend(c, 1, 2367, new byte[1] { 1 }, ct);
									List<(long CharId, int PrevLoc)> movedMembers = new List<(long, int)>();
									Dictionary<int, List<ushort>> leftByDungeon = new Dictionary<int, List<ushort>>();
									List<ushort> enteredHomeChars = new List<ushort>();
									foreach (Cn115RaidDirectory.Member member in homeGroup.Members.Where((Cn115RaidDirectory.Member m) => Current(m) && EffectiveMichaelaParty(homeGroup, m.Character) == squadParty))
									{
										int valueOrDefault2 = lobby.MemberLocations.GetValueOrDefault(member.Character, 1);
										lobby.MemberLocations[member.Character] = 1;
										movedMembers.Add((member.Character, valueOrDefault2));
										GameConnectionState connection = member.Connection;
										if (connection.QuestAdventure?.Profile.Id != lobby.Home.Id)
										{
											QuestAdventureState questAdventure = connection.QuestAdventure;
											if (questAdventure != null && questAdventure.MichaelaLobbyId == lobby.Id)
											{
												int key2 = (int)questAdventure.Profile.Id;
												if (!leftByDungeon.TryGetValue(key2, out List<ushort> value5))
												{
													value5 = (leftByDungeon[key2] = new List<ushort>());
												}
												value5.Add((ushort)member.Character);
											}
											lobby.FieldEntryGenerations[member.Character] = unchecked(lobby.FieldEntryGenerations.GetValueOrDefault(member.Character) + 1);
											if (await adventure.EnterMichaelaLobby(connection, member.Account, member.Character, lobby.Id, lobby.Home, ct))
											{
												enteredHomeChars.Add((ushort)member.Character);
											}
										}
										lobby.FieldMembers.Remove(member.Character);
									}
									foreach (KeyValuePair<int, List<ushort>> item3 in leftByDungeon)
									{
										await BroadcastMichaelaParticipantOpR2Async(homeGroup, item3.Key, 0, item3.Value.ToArray(), ct);
									}
									if (enteredHomeChars.Count > 0)
									{
										await BroadcastMichaelaParticipantOpR2Async(homeGroup, (int)lobby.Home.Id, 1, enteredHomeChars.ToArray(), ct);
									}
									await BroadcastMichaelaMemberLocationsR2Async(homeGroup, movedMembers, 1, ct);
									await ResetConvergeProgressIfBossEmptyAsync(homeGroup, lobby, Clock.GetUtcNow(), ct);
									await BroadcastMichaelaRosterUpdateR2Async(homeGroup, lobby, ct);
									await BroadcastMichaelaSanctuaryTickR2Async(homeGroup, lobby, Clock.GetUtcNow(), ct);
									return true;
								}
							}
							questAdventureProfile = await FieldFor(c, ct);
							EnsureMichaelaPhaseNodesInitializedR2(lobby);
							enterNow = Clock.GetUtcNow();
							mode = lobby.Mode;
						}
						flag2 = (uint)mode <= 1u;
						if (flag2 && IsMichaelaLocationLocked(lobby, locId2, enterNow))
						{
							lobby.LocationLocks.TryGetValue(locId2, out MichaelaLocationLock value6);
							log.Write(ProtocolLogLevel.Warn, "MICHAELA", $"C2367 loc={locId2} rejected: location locked/destroyed cell8={value6?.Cell8State} expires={value6?.ExpiresAt?.ToString("O") ?? "permanent"}", c.ConnectionId);
							await TrySend(c, 1, 2367, new byte[1], ct);
							return true;
						}
						MichaelaPvfWorldData worldData = Cn110MichaelaFieldR32.GetWorldData();
						MichaelaNodeState targetNode = null;
						if (lobby.Mode == MichaelaMode.Single)
						{
							targetNode = lobby.Nodes.Values.FirstOrDefault((MichaelaNodeState n) => !n.Removed && (n.LocId == locId2 || (locId2 >= lobby.SingleSavePoint && locId2 <= n.LocId)));
						}
						else
						{
							lobby.Nodes.TryGetValue(locId2, out targetNode);
						}
						if (targetNode != null && !targetNode.Removed && (targetNode.IsReserveDummy
							|| (lobby.Mode == MichaelaMode.Hard && targetNode.Blocked && MichaelaHardRules.EnforceGatekeeperLock)
							|| (lobby.Mode == MichaelaMode.Match && targetNode.Blocked)
							|| (lobby.Mode == MichaelaMode.Normal && targetNode.ObjectIndex is 281 or 381 && !Cn110MichelRaidR39.CanEnterSummon(!targetNode.Blocked, lobby.VesperaGauge >= 10))))
						{
							log.Write(ProtocolLogLevel.Warn, "MICHAELA", $"C2367 loc={locId2} rejected: obj={targetNode.ObjectType}({targetNode.ObjectIndex}) reserveDummy={targetNode.IsReserveDummy} blocked={targetNode.Blocked} vesperaGauge={lobby.VesperaGauge}", c.ConnectionId);
							await TrySend(c, 1, 2367, new byte[1], ct);
							return true;
						}
						MichaelaPvfLocation emptyFieldLoc = null;
						flag2 = targetNode?.Removed ?? true;
						if (flag2)
						{
							mode = lobby.Mode;
							bool flag3 = (uint)mode <= 1u;
							flag2 = flag3;
						}
						if (flag2)
						{
							emptyFieldLoc = worldData.LocationsFor(lobby.Mode).FirstOrDefault((MichaelaPvfLocation l) => l.LocId == locId2 && l.DungeonIndex > 0);
						}
						if ((targetNode == null || targetNode.Removed) && emptyFieldLoc == null)
						{
							log.Write(ProtocolLogLevel.Warn, "MICHAELA", $"C2367 loc={locId2} rejected: no active node or enterable empty field location (phase={lobby.Phase}, mode={lobby.Mode})", c.ConnectionId);
							await TrySend(c, 1, 2367, new byte[1], ct);
							return true;
						}
						int num3 = 0;
						QuestAdventureProfile targetProfile;
						int targetLocId;
						if (targetNode != null && !targetNode.Removed)
						{
							targetProfile = worldData.TryGetStageProfile(targetNode.DungeonId) ?? questAdventureProfile;
							targetLocId = targetNode.LocId;
						}
						else
						{
							targetProfile = worldData.TryGetStageProfile(emptyFieldLoc.DungeonIndex) ?? questAdventureProfile;
							targetLocId = emptyFieldLoc.LocId;
							if (targetProfile != null)
							{
								int num10 = Array.FindIndex(targetProfile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == emptyFieldLoc.X && r.Map.Prefix[1] == emptyFieldLoc.Y);
								if (num10 >= 0)
								{
									num3 = num10;
								}
							}
						}
						if (targetProfile == null || !CurrentR())
						{
							return true;
						}
						long enterActor = c.Session.SelectedCharacterId.Value;
						Cn115RaidDirectory.Snapshot enterGuardGroup = raids.Find(c);
						if ((object)enterGuardGroup != null)
						{
							byte enterGuardParty = EffectiveMichaelaParty(enterGuardGroup, enterActor);
							long num11 = ResolveRaidSquadLeader(enterGuardGroup, enterGuardParty);
							if (num11 != 0L && enterActor != num11)
							{
								log.Write(ProtocolLogLevel.Warn, "MICHAELA", $"C2367 node={targetLocId} rejected: char={enterActor} is not party={enterGuardParty} leader={num11}", c.ConnectionId);
								await TrySend(c, 1, 2367, new byte[1], ct);
								return true;
							}
							mode = lobby.Mode;
							if ((uint)mode <= 1u)
							{
								IEnumerable<long> memberChars = from m in enterGuardGroup.Members
									where Current(m) && EffectiveMichaelaParty(enterGuardGroup, m.Character) == enterGuardParty
									select m.Character;
								if (HasActiveMichaelaRetryCooldown(lobby, memberChars, checked((int)targetProfile.Id), enterNow))
								{
									log.Write(ProtocolLogLevel.Info, "MICHAELA", $"C2367 node={targetLocId} dgn={targetProfile.Id} rejected: active member retry cooldown", c.ConnectionId);
									await TrySend(c, 1, 2367, new byte[1], ct);
									return true;
								}
							}
						}
						SpecialDungeonOwner actor2 = new SpecialDungeonOwner(c.Session.AccountId.Value, enterActor);
						if (lobby.FieldEntryGenerations.GetValueOrDefault(enterActor) == 0)
						{
							PartyRunStoreR1729.AcknowledgePartyMemberR1725(actor2, lobby.Id, "c2367", updated2946.Take(Math.Min(13, updated2946.Length)).ToArray(), new byte[1] { 1 });
						}
						if (!CurrentR())
						{
							return true;
						}
						await TrySend(c, 1, 2367, new byte[1] { 1 }, ct);
						if (!CurrentR())
						{
							return true;
						}
						lobby.ActiveLocationId = targetLocId;
						lobby.ActiveDungeonId = targetProfile.Id;
						lobby.AstrolabeCombat = true;
						lobby.CombatClearedAt = null;
						Cn115RaidDirectory.Snapshot enterGroup = raids.Find(c);
						if ((object)enterGroup != null)
						{
							byte squadParty2 = EffectiveMichaelaParty(enterGroup, enterActor);
							targetNode?.PartySessionOffset.Remove(squadParty2);
							uint fieldDgnId = (uint)worldData.FieldDungeonId;
							bool preClearedEmptyField = (targetNode?.Removed ?? true) && IsMichaelaFieldLocationCleared(lobby, targetLocId);
							Cn115RaidDirectory.Member[] squadMembers = (from m in enterGroup.Members
								where Current(m) && EffectiveMichaelaParty(enterGroup, m.Character) == squadParty2
								where m.Connection == c || m.Connection.QuestAdventure == null || m.Connection.QuestAdventure.Profile.Id == lobby.Home.Id || m.Connection.QuestAdventure.Profile.Id == fieldDgnId
								select m).ToArray();
							List<(long, int)> list2 = new List<(long, int)>();
							Dictionary<int, List<ushort>> leftByDungeon = new Dictionary<int, List<ushort>>();
							Cn115RaidDirectory.Member[] array4 = squadMembers;
							checked
							{
								foreach (Cn115RaidDirectory.Member member2 in array4)
								{
									GameConnectionState? connection2 = member2.Connection;
									list2.Add(new ValueTuple<long, int>(item2: lobby.MemberLocations.GetValueOrDefault(member2.Character, (lobby.Mode != MichaelaMode.Single) ? 1 : 0), item1: member2.Character));
									QuestAdventureState questAdventure2 = connection2.QuestAdventure;
									if (questAdventure2 != null && questAdventure2.MichaelaLobbyId == lobby.Id && questAdventure2.Profile.Id != targetProfile.Id)
									{
										int key3 = (int)questAdventure2.Profile.Id;
										if (!leftByDungeon.TryGetValue(key3, out List<ushort> value7))
										{
											value7 = (leftByDungeon[key3] = new List<ushort>());
										}
										value7.Add((ushort)member2.Character);
									}
								}
								await BroadcastMichaelaMemberLocationsR2Async(enterGroup, list2, locId2, ct);
								foreach (KeyValuePair<int, List<ushort>> item4 in leftByDungeon)
								{
									await BroadcastMichaelaParticipantOpR2Async(enterGroup, item4.Key, 0, item4.Value.ToArray(), ct);
								}
								List<ushort> enteredHomeChars = new List<ushort>();
								Cn115RaidDirectory.Member[] array5 = squadMembers;
								foreach (Cn115RaidDirectory.Member member in array5)
								{
									GameConnectionState mc = member.Connection;
									if ((!preClearedEmptyField) ? (await adventure.EnterMichaelaLobby(mc, member.Account, member.Character, lobby.Id, targetProfile, ct, num3)) : (await adventure.EnterMichaelaLobbyPreCleared(mc, member.Account, member.Character, lobby.Id, targetProfile, ct, num3)))
									{
										lobby.MemberLocations[member.Character] = locId2;
										lobby.VisitedField = true;
										lobby.MenuOwners.Remove(mc.ConnectionId);
										lobby.FieldMembers.Add(member.Character);
										enteredHomeChars.Add((ushort)member.Character);
									}
								}
								if (enteredHomeChars.Count > 0)
								{
									await BroadcastMichaelaParticipantOpR2Async(enterGroup, (int)targetProfile.Id, 1, enteredHomeChars.ToArray(), ct);
									if (targetNode != null && !targetNode.Removed)
									{
										await BroadcastMichaelaEngagedEventR2Async(enterGroup, lobby, targetNode, squadParty2, ct);
										await TryActivateArmedConvergeOnBossEntryAsync(enterGroup, lobby, targetNode, enterNow, ct);
									}
									await BroadcastMichaelaRosterUpdateR2Async(enterGroup, lobby, ct);
								}
							}
						}
						return true;
					}
					if ((op == 45) & inField)
					{
						if (frame.Length == 141 && lobby.FieldRequests.Accept(c.ConnectionId, sequence))
						{
							span = frame.Span;
							byte[] updated2946 = Cn115PacketCipher.Transform(keys, 45, span.Slice(13, span.Length - 13), encrypt: false);
							int prevRoom = scene.Room;
							bool preClearedEmptyField = Cn115QuestAdventure.IsMichaelaRoomClearR32(scene);
							await adventure.MoveMichaelaField(c, scene, updated2946, ct);
							if (scene.Room != prevRoom)
							{
								Cn115RaidDirectory.Snapshot group45 = raids.Find(c);
								if ((object)group45 != null)
								{
									byte senderParty45 = EffectiveMichaelaParty(group45, c.Session.SelectedCharacterId.GetValueOrDefault());
									if (!scene.Profile.IndividualMapMovement)
									{
										foreach (Cn115RaidDirectory.Member item5 in group45.Members.Where((Cn115RaidDirectory.Member m) =>
										{
											if (Current(m) && m.Connection != c && EffectiveMichaelaParty(group45, m.Character) == senderParty45)
											{
												QuestAdventureState questAdventure4 = m.Connection.QuestAdventure;
												if (questAdventure4 != null && questAdventure4.MichaelaLobbyId == lobby.Id && questAdventure4.Profile.Id == scene.Profile.Id)
												{
													return questAdventure4.Room == prevRoom;
												}
											}
											return false;
										}))
										{
											QuestAdventureState questAdventure3 = item5.Connection.QuestAdventure;
											if (preClearedEmptyField)
											{
												byte[][] records2 = questAdventure3.CurrentRoom.Map.Records;
												for (int locId = 0; locId < records2.Length; locId++)
												{
													ushort num13 = BinaryPrimitives.ReadUInt16LittleEndian(records2[locId].AsSpan(6));
													if (!questAdventure3.CurrentRoom.NonBlockingEntities.Contains(num13))
													{
														questAdventure3.Dead.Add(num13);
													}
												}
											}
											await adventure.MoveMichaelaField(item5.Connection, questAdventure3, updated2946, ct);
										}
									}
									else
									{
										byte[] peerPlacement = MoveMapCn115.Placement(updated2946);
										bool hasPeerPlacement = ((ReadOnlySpan<byte>)peerPlacement.AsSpan()).IndexOfAnyExcept((byte)0) >= 0;
										GameConnectionState[] peerObservers = (from m in group45.Members
											where Current(m) && m.Connection != c && EffectiveMichaelaParty(group45, m.Character) == senderParty45
												&& m.Connection.QuestAdventure != null && m.Connection.QuestAdventure.MichaelaLobbyId == lobby.Id
												&& m.Connection.QuestAdventure.Profile.Id == scene.Profile.Id
											select m.Connection).ToArray();
										if (peerObservers.Length != 0)
										{
											await adventure.BroadcastPeerRoomAsync(scene, peerObservers, ct, 0, null, hasPeerPlacement ? peerPlacement : null);
										}
									}
								}
							}
						}
						return true;
					}
					if ((op == 39) & inField)
					{
						if (!scene.Loaded || frame.Length < 21 || frame.Length > 525 || (frame.Length - 13) % 8 != 0)
						{
							return true;
						}
						span = frame.Span;
						ushort actor3 = BinaryPrimitives.ReadUInt16LittleEndian(Cn115PacketCipher.Transform(keys, 39, span.Slice(13, span.Length - 13), encrypt: false));
						QuestAdventureRoom currentRoom = scene.CurrentRoom;
						int targetLocId = Array.FindIndex(currentRoom.Map.Records, (byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)) == actor3);
						if ((!currentRoom.NonBlockingEntities.Contains(actor3) || currentRoom.ClearSignalEntities.Contains(actor3)) && targetLocId >= 0)
						{
							scene.Dead.Add(actor3);
							await adventure.LegionDeathAsync(c, actor3, ct);
							Cn115RaidDirectory.Snapshot group46 = raids.Find(c);
							if ((object)group46 != null)
							{
								byte senderParty46 = EffectiveMichaelaParty(group46, c.Session.SelectedCharacterId.GetValueOrDefault());
								foreach (Cn115RaidDirectory.Member member in group46.Members.Where((Cn115RaidDirectory.Member m) =>
								{
									if (Current(m) && m.Connection != c && EffectiveMichaelaParty(group46, m.Character) == senderParty46)
									{
										QuestAdventureState questAdventure4 = m.Connection.QuestAdventure;
										if (questAdventure4 != null && questAdventure4.MichaelaLobbyId == lobby.Id && questAdventure4.Profile.Id == scene.Profile.Id)
										{
											return questAdventure4.Room == scene.Room;
										}
									}
									return false;
								}))
								{
									QuestAdventureState qs = member.Connection.QuestAdventure;
									ushort num14 = ((targetLocId < qs.CurrentRoom.Map.Records.Length) ? BinaryPrimitives.ReadUInt16LittleEndian(qs.CurrentRoom.Map.Records[targetLocId].AsSpan(6)) : actor3);
									qs.Dead.Add(num14);
									if (num14 != actor3)
									{
										qs.Dead.Add(actor3);
									}
									await adventure.LegionDeathAsync(member.Connection, num14, ct);
									if (lobby.AstrolabeCombat && scene.Profile.Id == (uint)Cn110MichaelaFieldR32.GetWorldData().FieldDungeonId)
									{
										if (Cn115QuestAdventure.IsMichaelaRoomClearR32(qs))
										{
											qs.ClearedPhysicalRooms.Add(qs.Room);
										}
									}
									else if (!lobby.TeleportRouteActive)
									{
										await adventure.TryClearMichaelaFieldR1739(member.Connection, qs, ct);
									}
								}
							}
						}
						if (lobby.TeleportRouteActive && Cn115QuestAdventure.IsMichaelaRoomClearR32(scene))
						{
							await AdvanceMichaelaRouteR32Async(c, lobby, scene, ct);
						}
						else if (lobby.AstrolabeCombat && scene.Profile.Id == (uint)Cn110MichaelaFieldR32.GetWorldData().FieldDungeonId)
						{
							if (Cn115QuestAdventure.IsMichaelaRoomClearR32(scene))
							{
								Cn115RaidDirectory.Snapshot snapshot6 = raids.Find(c);
								if ((object)snapshot6 != null)
								{
									scene.ClearedPhysicalRooms.Add(scene.Room);
									await MarkMichaelaEmptyFieldLocationClearedAsync(c, snapshot6, lobby, ct);
								}
							}
						}
						else
						{
							bool preClearedEmptyField = scene.Clear;
							await adventure.TryClearMichaelaFieldR1739(c, scene, ct);
							if (!preClearedEmptyField && scene.Clear && lobby.AstrolabeCombat)
							{
								Cn115RaidDirectory.Snapshot snapshot7 = raids.Find(c);
								if ((object)snapshot7 != null)
								{
									lobby.CombatClearedAt = Clock.GetUtcNow();
									await PublishMichaelaClearedNodeNoticeR2Async(c, snapshot7, lobby, scene, ct);
									Schedule(michaelaOnly: true);
								}
							}
						}
						return true;
					}
					if (op == 72 && scene != null)
					{
						if (inField && scene.Clear && lobby.AstrolabeCombat)
						{
							Cn115RaidDirectory.Snapshot snapshot8 = raids.Find(c);
							if ((object)snapshot8 != null)
							{
								await AdvanceMichaelaClearedCombatR2Async(c, snapshot8, lobby, ct);
								return true;
							}
						}
						if (frame.Length == 29)
						{
							span = frame.Span;
							byte[] array6 = Cn115PacketCipher.Transform(keys, 72, span.Slice(13, span.Length - 13), encrypt: false);
							if (array6.Length == 16 && array6[0] == 1 && array6[1] == 2 && array6[2] <= 1)
							{
								byte[] updated2946 = ((!string.IsNullOrEmpty(Bootstrap?.SettlementExitHex)) ? Convert.FromHexString(Bootstrap.SettlementExitHex) : new byte[3] { 1, 1, 2 });
								await TrySend(c, 1, 72, updated2946, ct);
								Cn115RaidDirectory.Snapshot retreatGroup = raids.Find(c);
								if ((object)retreatGroup != null)
								{
									long value8 = c.Session.SelectedCharacterId.Value;
									byte squadParty72 = EffectiveMichaelaParty(retreatGroup, value8);
									uint retreatDgnId = scene.Profile.Id;
									foreach (MichaelaNodeState item6 in lobby.Nodes.Values.Where((MichaelaNodeState n) => n.DungeonId == (int)retreatDgnId))
									{
										item6.PartySessionOffset.Remove(squadParty72);
									}
									int targetLocId = ((lobby.Mode != MichaelaMode.Single) ? 1 : 0);
									Cn115RaidDirectory.Member[] squadMembers = retreatGroup.Members.Where((Cn115RaidDirectory.Member m) =>
									{
										if (Current(m))
										{
											if (m.Connection != c)
											{
												if (EffectiveMichaelaParty(retreatGroup, m.Character) == squadParty72)
												{
													QuestAdventureState? questAdventure4 = m.Connection.QuestAdventure;
													if (questAdventure4 == null)
													{
														return false;
													}
													return questAdventure4.Profile.Id == retreatDgnId;
												}
												return false;
											}
											return true;
										}
										return false;
									}).ToArray();
									ushort[] retreatChars;
									List<(long CharId, int PrevLoc)> movedMembers;
									Cn115RaidDirectory.Member[] array5;
									checked
									{
										retreatChars = squadMembers.Select((Cn115RaidDirectory.Member m) => (ushort)m.Character).ToArray();
										array5 = squadMembers;
										foreach (Cn115RaidDirectory.Member member in array5)
										{
											GameConnectionState mc = member.Connection;
											if (mc != c)
											{
												await TrySend(mc, 1, 72, updated2946, ct);
											}
											DungeonCharacterLife deadLife72 = mc.QuestAdventure?.Life;
											if ((object)deadLife72 != null && deadLife72.Dead)
											{
												await TrySend(mc, 0, 32, CharacterLifeCn115.State((ushort)member.Character, alive: true, deadLife72.X, deadLife72.Y), ct);
												mc.QuestAdventure.Life = deadLife72 with
												{
													Dead = false
												};
											}
										}
										await BroadcastMichaelaParticipantOpR2Async(retreatGroup, (int)retreatDgnId, 3, retreatChars, ct);
										await BroadcastMichaelaParticipantOpR2Async(retreatGroup, (int)retreatDgnId, 0, retreatChars, ct);
										movedMembers = new List<(long, int)>();
										array5 = squadMembers;
									}
									foreach (Cn115RaidDirectory.Member member in array5)
									{
										GameConnectionState connection3 = member.Connection;
										int num12 = lobby.MemberLocations.GetValueOrDefault(member.Character, targetLocId);
										lobby.MemberLocations[member.Character] = targetLocId;
										lobby.FieldEntryGenerations[member.Character] = lobby.FieldEntryGenerations.GetValueOrDefault(member.Character) + 1;
										await adventure.ExitMichaelaLobby(connection3, member.Account, member.Character, lobby.Id, ct);
										lobby.FieldMembers.Remove(member.Character);
										movedMembers.Add((member.Character, num12));
									}
									Cn115RaidDirectory.Member member3 = retreatGroup.Members.FirstOrDefault((Cn115RaidDirectory.Member m) =>
									{
										if (Current(m))
										{
											QuestAdventureState questAdventure4 = m.Connection.QuestAdventure;
											if (questAdventure4 != null && questAdventure4.MichaelaLobbyId == lobby.Id)
											{
												return questAdventure4.Profile.Id != lobby.Home.Id;
											}
										}
										return false;
									});
									if (member3 != null)
									{
										lobby.ActiveDungeonId = member3.Connection.QuestAdventure.Profile.Id;
										lobby.ActiveLocationId = lobby.MemberLocations.GetValueOrDefault(member3.Character, targetLocId);
										lobby.AstrolabeCombat = true;
									}
									else
									{
										lobby.ActiveLocationId = null;
										lobby.ActiveDungeonId = null;
										lobby.AstrolabeCombat = false;
									}
									DateTimeOffset enterNow = Clock.GetUtcNow();
									await RecordMichaelaRetreatEffectsAsync(retreatGroup, lobby, retreatDgnId, squadMembers, enterNow, ct);
									if (lobby.Failed)
									{
										return true;
									}
									await ResetConvergeProgressIfBossEmptyAsync(retreatGroup, lobby, enterNow, ct);
									await BroadcastMichaelaMemberLocationsR2Async(retreatGroup, movedMembers, targetLocId, ct);
									await BroadcastMichaelaRosterUpdateR2Async(retreatGroup, lobby, ct);
									await BroadcastMichaelaSanctuaryTickR2Async(retreatGroup, lobby, enterNow, ct);
									log.Write(ProtocolLogLevel.Info, "RAID", $"Michaela C72 retreated to waiting town group={retreatGroup.Key} mode={lobby.Mode} fromDgn={retreatDgnId} chars={retreatChars.Length}", c.ConnectionId);
								}
								return true;
							}
						}
						return true;
					}
					if (((op == 46) & inField) && scene.Clear && lobby.AstrolabeCombat)
					{
						Cn115RaidDirectory.Snapshot snapshot9 = raids.Find(c);
						if ((object)snapshot9 != null)
						{
							await AdvanceMichaelaClearedCombatR2Async(c, snapshot9, lobby, ct);
							return true;
						}
					}
					if (op == 42 && scene != null)
					{
						if (frame.Length != 13 || !lobby.FieldRequests.Accept(c.ConnectionId, sequence))
						{
							return true;
						}
						if (!inField)
						{
							lobby.MenuOwners.Remove(c.ConnectionId);
							c.QuestDungeonMenu = false;
							return false;
						}
						if (scene.Clear && lobby.AstrolabeCombat)
						{
							Cn115RaidDirectory.Snapshot snapshot10 = raids.Find(c);
							if ((object)snapshot10 != null)
							{
								await AdvanceMichaelaClearedCombatR2Async(c, snapshot10, lobby, ct);
								return true;
							}
						}
						long enterActor = c.Session.SelectedCharacterId.Value;
						DungeonCharacterLife deadLife72 = scene.Life;
						if ((object)deadLife72 != null && deadLife72.Dead)
						{
							await TrySend(c, 0, 32, CharacterLifeCn115.State(checked((ushort)enterActor), alive: true, deadLife72.X, deadLife72.Y), ct);
							scene.Life = deadLife72 with
							{
								Dead = false
							};
						}
						lobby.FieldEntryGenerations[enterActor] = lobby.FieldEntryGenerations.GetValueOrDefault(enterActor) + 1;
						await TrySend(c, 1, 42, Convert.FromHexString(scene.Profile.LoadingAckHex), ct);
						if (!CurrentR())
						{
							return true;
						}
						await adventure.EnterMichaelaLobby(c, c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, lobby.Id, lobby.Home, ct);
						if (!CurrentR())
						{
							return true;
						}
						if (c.QuestAdventure?.Profile.Id == lobby.Home.Id)
						{
							lobby.FieldMembers.Remove(enterActor);
							Cn115RaidDirectory.Snapshot dmgGroup = raids.Find(c);
							if ((object)dmgGroup != null)
							{
								int valueOrDefault3 = lobby.MemberLocations.GetValueOrDefault(enterActor, 1);
								int num15 = ((lobby.Mode != MichaelaMode.Single) ? 1 : 0);
								lobby.MemberLocations[enterActor] = num15;
								await BroadcastMichaelaMemberLocationsR2Async(dmgGroup, new _003C_003Ez__ReadOnlySingleElementList<(long, int)>((enterActor, valueOrDefault3)), num15, ct);
								await ResetConvergeProgressIfBossEmptyAsync(dmgGroup, lobby, Clock.GetUtcNow(), ct);
								await BroadcastMichaelaParticipantsR2Async(dmgGroup, lobby, ct);
								await BroadcastMichaelaSanctuaryTickR2Async(dmgGroup, lobby, Clock.GetUtcNow(), ct, c);
							}
						}
						return true;
					}
					if ((op == 132) & flag)
					{
						if (frame.Length != 13 || !lobby.FieldRequests.Accept(c.ConnectionId, sequence))
						{
							return true;
						}
						lobby.MenuOwners.Remove(c.ConnectionId);
						if (scene == null)
						{
							return false;
						}
						c.QuestDungeonMenu = false;
						await TrySend(c, 0, 132, new byte[1], ct);
						if (!CurrentR())
						{
							return true;
						}
						await adventure.EnterMichaelaLobby(c, c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, lobby.Id, lobby.Home, ct);
						if (!CurrentR())
						{
							return true;
						}
						if (c.QuestAdventure?.Profile.Id == lobby.Home.Id)
						{
							long? selectedCharacterId = c.Session.SelectedCharacterId;
							if (selectedCharacterId.HasValue)
							{
								long valueOrDefault4 = selectedCharacterId.GetValueOrDefault();
								lobby.FieldMembers.Remove(valueOrDefault4);
							}
						}
						return true;
					}
					if (op == 15 && !inField && frame.Length == 21 && ((scene?.Loaded ?? false) || (lobby.VisitedField && (Cn110CharacterBulk.InTown(c) | flag))))
					{
						span = frame.Span;
						byte[] updated2946 = Cn115PacketCipher.Transform(keys, 15, span.Slice(13, span.Length - 13), encrypt: false);
						if (((ReadOnlySpan<byte>)updated2946.AsSpan(4)).IndexOfAnyExcept((byte)0) >= 0)
						{
							return false;
						}
						QuestAdventureProfile questAdventureProfile2 = await FieldFor(c, ct);
						if (questAdventureProfile2 == null)
						{
							return true;
						}
						uint num16 = BinaryPrimitives.ReadUInt32LittleEndian(updated2946);
						if (num16 != 0 && num16 != questAdventureProfile2.Id)
						{
							return false;
						}
						if (!lobby.FieldRequests.Accept(c.ConnectionId, sequence))
						{
							return true;
						}
						await adventure.OpenLegacyRaidAsync(c, questAdventureProfile2, ct);
						if (!CurrentR())
						{
							return true;
						}
						lobby.MenuOwners.Add(c.ConnectionId);
						return true;
					}
					if ((op == 16) & flag)
					{
						if (frame.Length != 45)
						{
							return true;
						}
						QuestAdventureProfile questAdventureProfile3 = await FieldFor(c, ct);
						if (questAdventureProfile3 == null)
						{
							return true;
						}
						span = frame.Span;
						if (!Cn110MichaelaFieldR32.MatchesSelection(Cn115PacketCipher.Transform(keys, 16, span.Slice(13, span.Length - 13), encrypt: false), questAdventureProfile3.Id))
						{
							await TrySend(c, 1, 16, Cn115DungeonEntry.Failure(), ct);
							return true;
						}
						if (lobby.FieldRequests.Accept(c.ConnectionId, sequence))
						{
							await EnterField32(c, lobby, questAdventureProfile3, ct);
						}
						return true;
					}
					return false;
				}
			}
		}
		return false;
		bool CurrentR()
		{
			if (c.Session.Owns(ownerR640) && OwnedMichaelaField(c) == lobby)
			{
				return !c.Disconnected.IsCancellationRequested;
			}
			return false;
		}
	}

	private async Task<bool> MoveMichaelaLobbyPartyToLocationAsync(GameConnectionState c, Lobby31 lobby, QuestAdventureState scene, int location, CancellationToken ct)
	{
		if (adventure == null)
		{
			return false;
		}
		int x = Cn110MichaelaFieldR32.FieldXForLocation(location);
		if (x < 0)
		{
			return false;
		}
		int target = Array.FindIndex(scene.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == 0);
		if (target < 0)
		{
			return false;
		}
		lobby.CurrentLocation = location;
		if (scene.Room == target)
		{
			return true;
		}
		await adventure.MoveMichaelaFieldToLocationAsync(c, scene, target, ct);
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		if ((object)snapshot != null)
		{
			foreach (Cn115RaidDirectory.Member item in snapshot.Members.Where((Cn115RaidDirectory.Member m) =>
			{
				if (Current(m) && m.Connection != c)
				{
					QuestAdventureState questAdventure = m.Connection.QuestAdventure;
					if (questAdventure != null && questAdventure.MichaelaLobbyId == lobby.Id)
					{
						return questAdventure.Profile.Id == scene.Profile.Id;
					}
				}
				return false;
			}))
			{
				await adventure.MoveMichaelaFieldToLocationAsync(item.Connection, item.Connection.QuestAdventure, target, ct);
			}
		}
		return true;
	}

	private async Task AdvanceMichaelaRouteR32Async(GameConnectionState c, Lobby31 lobby, QuestAdventureState scene, CancellationToken ct)
	{
		int num = Cn110MichaelaFieldR32.LocationForFieldX(scene.CurrentRoom.Map.Prefix[0]);
		if (num > 0)
		{
			lobby.ClearedLocations.Add(num);
		}
		lobby.ClearedLocations.Add(lobby.CurrentLocation);
		int[] michaelaRoute = lobby.MichaelaRoute;
		foreach (int next in michaelaRoute)
		{
			if (!lobby.ClearedLocations.Contains(next))
			{
				if (await MoveMichaelaLobbyPartyToLocationAsync(c, lobby, scene, next, ct))
				{
					return;
				}
				lobby.ClearedLocations.Add(next);
			}
		}
		await adventure.TryClearMichaelaFieldR1739(c, scene, ct);
		if (scene.Clear)
		{
			return;
		}
		await adventure.ForceClearMichaelaRouteR32Async(c, scene, ct);
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		if ((object)snapshot == null)
		{
			return;
		}
		foreach (Cn115RaidDirectory.Member item in snapshot.Members.Where((Cn115RaidDirectory.Member m) =>
		{
			if (Current(m) && m.Connection != c)
			{
				QuestAdventureState questAdventure = m.Connection.QuestAdventure;
				if (questAdventure != null && questAdventure.MichaelaLobbyId == lobby.Id && questAdventure.Profile.Id == scene.Profile.Id)
				{
					return !questAdventure.Clear;
				}
			}
			return false;
		}))
		{
			await adventure.ForceClearMichaelaRouteR32Async(item.Connection, item.Connection.QuestAdventure, ct);
		}
	}

	private static MichaelaNodeState? FindMichaelaDamageTarget(Lobby31 lobby, RaidObjectDamageCn115.Damage report, QuestAdventureState? scene)
	{
		if (report.NativeTail > 0)
		{
			MichaelaNodeState michaelaNodeState = lobby.Nodes.Values.FirstOrDefault((MichaelaNodeState n) => !n.Removed && n.ObjectIndex == report.NativeTail);
			if (michaelaNodeState != null)
			{
				return michaelaNodeState;
			}
		}
		if (report.Object > 0)
		{
			MichaelaNodeState michaelaNodeState2 = lobby.Nodes.Values.FirstOrDefault((MichaelaNodeState n) => !n.Removed && (n.ObjectIndex == report.Object || n.InstanceId == report.Object));
			if (michaelaNodeState2 != null)
			{
				return michaelaNodeState2;
			}
		}
		int? activeLocationId = lobby.ActiveLocationId;
		if (activeLocationId.HasValue)
		{
			int valueOrDefault = activeLocationId.GetValueOrDefault();
			if (lobby.Nodes.TryGetValue(valueOrDefault, out MichaelaNodeState value) && !value.Removed)
			{
				return value;
			}
		}
		if (scene != null)
		{
			return lobby.Nodes.Values.FirstOrDefault((MichaelaNodeState n) => !n.Removed && n.DungeonId == (int)scene.Profile.Id);
		}
		return null;
	}

	private static bool IsMichaelaFieldLocationCleared(Lobby31 lobby, int locId)
	{
		if (!lobby.ClearedFieldLocations.Contains(locId))
		{
			if (lobby.Nodes.TryGetValue(locId, out MichaelaNodeState value))
			{
				return value.Removed;
			}
			return false;
		}
		return true;
	}

	private async Task MarkMichaelaEmptyFieldLocationClearedAsync(GameConnectionState c, Cn115RaidDirectory.Snapshot group, Lobby31 lobby, CancellationToken ct)
	{
		long valueOrDefault = c.Session.SelectedCharacterId.GetValueOrDefault();
		int fieldLoc = lobby.MemberLocations.GetValueOrDefault(valueOrDefault, lobby.ActiveLocationId.GetValueOrDefault());
		if (fieldLoc >= 2 && fieldLoc <= 28 && (!lobby.Nodes.TryGetValue(fieldLoc, out MichaelaNodeState value) || value.Removed))
		{
			bool newlyCleared = lobby.ClearedFieldLocations.Add(fieldLoc);
			await BroadcastMichaelaLocationsUpdateR2Async(group, new _003C_003Ez__ReadOnlySingleElementList<MichaelaWorldCn115.Record2944>(new MichaelaWorldCn115.Record2944(fieldLoc, -1, 0, 0L, 0, 1)), ct);
			await BroadcastMichaelaSanctuaryTickR2Async(group, lobby, Clock.GetUtcNow(), ct);
			if (newlyCleared)
			{
				log.Write(ProtocolLogLevel.Info, "RAID", $"Michaela empty field location cleared & ready for chains group={group.Key} mode={lobby.Mode} loc={fieldLoc}", c.ConnectionId);
			}
		}
	}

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

	internal uint? WeeklyAuctionPreview(int raid, DateTimeOffset now)
	{
		if (catalog.Entries.TryGetValue(raid, out PvfModernRaidCatalog.Entry value))
		{
			Cn110WeeklyAuction cn110WeeklyAuction = value.WeeklyAuction?.Value;
			if (cn110WeeklyAuction != null)
			{
				return cn110WeeklyAuction.Candidate(admission.WeeklyPeriod(raid, now));
			}
		}
		return null;
	}

	public async Task HandleBidAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Legacy?.Owns(c) ?? false)
		{
			await Legacy.HandleBidAsync(c, frame, ct);
			return;
		}
		if (await TryHandleMichaelaHardBidAsync(c, frame, ct))
		{
			return;
		}
		byte[] array = null;
		int num;
		if (Auction != null && frame.Length == 29)
		{
			array = c.Cn115KeyMaterial;
			if (array != null && array.Length == 334 && c.QuestAdventure == null)
			{
				num = (c.Disconnected.IsCancellationRequested ? 1 : 0);
				goto IL_0172;
			}
		}
		num = 1;
		goto IL_0172;
		IL_0172:
		bool flag = (byte)num != 0;
		string id = null;
		if (flag)
		{
			goto IL_0215;
		}
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		bool flag3;
		if ((object)snapshot != null)
		{
			id = snapshot.RunId;
			if (id != null)
			{
				RaidCommandCn115.CreateRequest options = snapshot.Options;
				if ((object)options != null)
				{
					bool flag2;
					switch (options.Raid)
					{
					case 8:
					case 11:
					case 12:
					case 13:
					case 15:
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					if (flag2)
					{
						flag3 = true;
						goto IL_0715;
					}
				}
			}
		}
		flag3 = false;
		goto IL_0715;
		IL_0715:
		flag = !flag3;
		goto IL_0215;
		IL_0215:
		if (flag || !delivery.TryGetValue((id, c.ConnectionId), out Delivery sent) || !sent.Cards || !sent.AuctionPreview)
		{
			return;
		}
		try
		{
			ModernRaidRun run = ((raids.Find(c)?.Options.Raid == 12) ? OwnedNabelRun(c, id) : OwnedRun(c, id));
			byte[] array2 = Cn115PacketCipher.Transform(array, 1902, frame.Span.Slice(13), encrypt: false);
			RaidAuctionCn115.Request request = RaidAuctionCn115.ParseBid(array2);
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			string text = $"bid:{process}:{c.ConnectionId}:{owner.Character}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			if (!Auction.Bid(owner, c.ConnectionId, id, text, array2[..5], request.Quick, request.Amount, Clock.GetUtcNow()))
			{
				byte[] auctionFailureBodyR1100 = projection.AuctionFailure();
				await PublishModernWireR1100Async(run, c, "r1100:auction-failure:" + text, 1902, auctionFailureBodyR1100, () => TrySend(c, 1, 1902, auctionFailureBodyR1100, ct));
			}
			sent.AuctionRevision = -1L;
			await PublishResult(runs.Find(owner, id, Clock.GetUtcNow()), ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is DbException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "C1902 rejected: " + ex.Message, c.ConnectionId);
			await TrySend(c, 1, 1902, projection.AuctionFailure(), ct);
		}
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
		Delivery sent = default;
		foreach (Cn115RaidDirectory.Member item in snapshot.Members.Where(Current))
		{
			GameConnectionState c = item.Connection;
			bool flag = !run.Owns(item.Account, item.Character, c.ConnectionId) || !delivery.TryGetValue((id, c.ConnectionId), out sent) || !sent.Cards || sent.AuctionComplete;
			if (!flag)
			{
				flag = !(await PublishAuctionModel(run, c, sent, ct));
			}
			if (flag || auction.State == RaidAuction.Stage.Preview)
			{
				continue;
			}
			if (auction.State == RaidAuction.Stage.Ready)
			{
				bool flag2 = sent.AuctionState != auction.State;
				if (flag2)
				{
					byte[] auctionReadyBodyR1100 = RaidCommandCn115.EncodeState(8, phase);
					flag2 = await PublishModernWireR1100Async(run, c, "r1100:auction-ready", 574, auctionReadyBodyR1100, () => TrySend(c, 0, 574, auctionReadyBodyR1100, ct));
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
					if (!(await PublishModernAuctionWireR530Async(run, c, "start", new (ushort, byte[])[2]
					{
						(574, RaidCommandCn115.EncodeState(9, phase)),
						(2059, projection.AuctionStart(auction.Current, Auction.Minimum))
					}, (ushort opcode, byte[] body) => PublishModernWireR1160Async(run, c, $"r1160:auction-start:{auction.Index}:{opcode}", opcode, body, () => TrySend(c, 0, opcode, body, ct)))).Complete)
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
						catch (OperationCanceledException ex2) when (Cn110ModernRaidSettlementDeliveryR73.IsDisconnectedRecipient(ex2, c, ct))
						{
							log.Write(ProtocolLogLevel.Warn, "RAID", "Auction balance delivery retained after member disconnect: " + ex2.Message, c.ConnectionId);
							continue;
						}
					}
					byte[] auctionUpdateBodyR1100 = projection.AuctionUpdate(run, sent.AuctionBase, Clock.GetUtcNow());
					if (!(await PublishModernWireR1100Async(run, c, $"r1100:auction-update:{auction.Revision}", 1902, auctionUpdateBodyR1100, () => TrySend(c, 1, 1902, auctionUpdateBodyR1100, ct))))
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
				bool flag2 = !run.IsInae || auction.Lots.Count != 0;
				if (flag2)
				{
					byte[] auctionStateBodyR1100 = RaidCommandCn115.EncodeState((byte)auction.State, phase);
					flag2 = !(await PublishModernWireR1100Async(run, c, $"r1100:auction-state:{(byte)auction.State}", 574, auctionStateBodyR1100, () => TrySend(c, 0, 574, auctionStateBodyR1100, ct)));
				}
				if (flag2)
				{
					continue;
				}
				sent.AuctionState = auction.State;
				if (auction.State >= RaidAuction.Stage.Bidding && !ConfirmAuctionProjectionR174(run, c))
				{
					continue;
				}
			}
			if (auction.State == RaidAuction.Stage.Complete)
			{
				if (run.IsNabel && !ConfirmNabelAuctionViewR125(run, id, item, c))
				{
					continue;
				}
				sent.AuctionComplete = true;
			}
			sent = null;
		}
		if (auction.State != RaidAuction.Stage.Complete || !run.Members.All((ModernRaidRun.Member m) => m.Expired || m.ExitAfterAuction || (m.Connection == 0L && (!run.Participants.Contains(m.Character) || run.Acknowledgements.Contains(m.Character))) || (m.Connection > 0 && delivery.TryGetValue((id, m.Connection), out Delivery value) && value.AuctionComplete)) || !((!run.IsNabel) ? (await DeliverAuctionDeparturesR74(id, snapshot, run, ct)) : (await DeliverNabelAuctionDeparturesR125(id, snapshot, run, ct))))
		{
			return;
		}
		ModernRaidRun.Member member = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		if ((object)runs.Execute(actor, id, "auction-delivered", new byte[1] { 1 }, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
		if (run.Closed)
		{
			ReportSeasonRaidClear(run);
			await NotifySeasonRaidAsync(run, ct);
			Cn115RaidDirectory.Snapshot snapshot2 = raids.ReturnToRecruitment(run);
			CompleteAuctionDeparturesR74(id);
			CompleteNabelAuctionDeparturesR125(id);
			active.Remove(id);
			CompleteModernExitStateR370(id);
			if ((object)snapshot2 != null)
			{
				// Auction departures already disbanded leavers. The Inae members
				// returning to recruitment still own the combat N9 on the client.
				if (run.IsInae)
				{
					await SendInaePartyDisbandAsync(snapshot2, ct);
				}
				await DeliverRecruitmentRosterR88(snapshot2, ct);
			}
		}
	}

	private async Task DeliverRecruitmentRosterR88(Cn115RaidDirectory.Snapshot recruitment, CancellationToken ct)
	{
		byte[] body = RaidRosterCn115.EncodeFull(projection.Record(recruitment));
		foreach (Cn115RaidDirectory.Member member in recruitment.Members.Where(Current))
		{
			long connection = member.Connection.ConnectionId;
			if (!recruitmentRosters.TryGetValue(connection, out Cn110ModernRaidRecruitmentRosterDeliveryR88 value))
			{
				recruitmentRosters.Add(connection, value = new Cn110ModernRaidRecruitmentRosterDeliveryR88());
			}
			value.Begin(body);
			if (await value.PublishPendingAsync((byte[] packet) => TrySend(member.Connection, 0, 578, packet, ct)))
			{
				recruitmentRosters.Remove(connection);
			}
		}
	}

	private async Task RetryRecruitmentRosterR88(GameConnectionState c, CancellationToken ct)
	{
		if (recruitmentRosters.TryGetValue(c.ConnectionId, out Cn110ModernRaidRecruitmentRosterDeliveryR88 value))
		{
			if (c.Disconnected.IsCancellationRequested)
			{
				recruitmentRosters.Remove(c.ConnectionId);
			}
			else if (await value.PublishPendingAsync((byte[] packet) => TrySend(c, 0, 578, packet, ct)))
			{
				recruitmentRosters.Remove(c.ConnectionId);
			}
		}
	}

	private async Task<bool> PublishAuctionModel(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		RaidAuction auction = run.Auction;
		if (auction == null)
		{
			return false;
		}
		if (sent.AuctionMembers && sent.AuctionPreview)
		{
			return true;
		}
		int first = auction.Index + ((auction.State == RaidAuction.Stage.Settled) ? 1 : 0);
		Cn110RaidAuctionWirePublishR530 cn110RaidAuctionWirePublishR = await PublishModernAuctionWireR530Async(run, c, "model", new (ushort, byte[])[2]
		{
			(2061, projection.AuctionMembers(run)),
			(2060, projection.AuctionPreview(auction, first))
		}, (ushort opcode, byte[] body) => PublishModernWireR1160Async(run, c, $"r1160:auction-model:{first}:{opcode}", opcode, body, () => TrySend(c, 0, opcode, body, ct)));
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

	public void AttachAdventure(Cn115QuestAdventure engine, Func<PvfBakalNavigation.Destination, QuestAdventureProfile> scene)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Raid adventure already attached");
		}
		adventure = engine;
		if (runs != null)
		{
			runs.AdmissionEngine = engine;
		}
		bakalScene = scene;
		engine.Raids = this;
	}

	private ModernRaidRun OwnedRun(GameConnectionState c, string id)
	{
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		ModernRaidRun modernRaidRun = runs.Find(specialDungeonOwner, id, Clock.GetUtcNow());
		if (modernRaidRun == null || !modernRaidRun.Owns(specialDungeonOwner.Account, specialDungeonOwner.Character, c.ConnectionId) || (modernRaidRun.RaidId != 8 && modernRaidRun.RaidId != 14 && modernRaidRun.RaidId != 15 && !modernRaidRun.IsInae) || modernRaidRun.Closed)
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
		Cn115RaidDirectory.Member[] array = (from m in (from m in run.ActiveMembers
				where m.Party == member.Party
				orderby m.Seat
				select m).ToArray()
			select raid.Members.Single((Cn115RaidDirectory.Member r) => r.Account == m.Account && r.Character == m.Character) with
			{
				Party = m.Party
			} into m
			where Current(m) && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)
			select m).ToArray();
		if (array.Length == 0 || array[ResolveRaidSquadLeaderSeat(array, run.Leader)].Character != actor)
		{
			throw new InvalidDataException("Only the active connected party leader can move the party");
		}
		return array;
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
				RaidCommandCn115.CreateRequest options2 = raid.Options;
				if ((object)options2 != null && options2.Raid == 12)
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
		if (id != null && raid.Options.Raid == 15 && (opcode == 2305 || opcode == 2307))
		{
			return await HandleMichaelaField(c, opcode, frame, ct);
		}
		if (id != null && raid.Options.Raid == 14 && opcode == 2305)
		{
			return await HandleDiregieObjectDamageAsync(c, frame, ct);
		}
		if (id != null && raid.Options.Raid == 14 && opcode == 654)
		{
			return await HandleDiregieSetSymbolAsync(c, frame, ct);
		}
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
					if (opcode != 72 && modernRaidRun.ActiveMembers.Any((ModernRaidRun.Member m) => m.Party == movingParty && campDeliveries.ContainsKey((id, m.Character))))
					{
						await RetryBakalCamps(ct);
						if (modernRaidRun.ActiveMembers.Any((ModernRaidRun.Member m) => m.Party == movingParty && campDeliveries.ContainsKey((id, m.Character))))
						{
							return true;
						}
					}
					switch (opcode)
					{
					case 72:
					{
						QuestAdventureState loaded = c.QuestAdventure;
						if (loaded != null && loaded.Loaded)
						{
							RaidBattle raid2 = loaded.Raid;
							if (raid2 != null && raid2.RunId == id && raid2.Members.Any((RaidBattle.Participant p) => p.Connection == c && p.State == loaded && p.EntrySent && p.RoomSent) && array.Length == 16 && array[0] == 1 && array[1] == 2 && array[2] <= 1)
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
							byte[] movementReplayBodyR1140 = new byte[1] { 1 };
							await PublishModernWireR1140Async(modernRaidRun, c, $"r1140:bakal-move-replay:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}", opcode, movementReplayBodyR1140, () => TrySend(c, 1, opcode, movementReplayBodyR1140, ct));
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
						(string, long) key = (id, c.ConnectionId);
						if (!delivery.TryGetValue(key, out Delivery value2))
						{
							value2 = new Delivery();
							delivery.Add(key, value2);
						}
						byte[][] next = battle.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && (object)p.State.Life != null).Select((RaidBattle.Participant item) =>
						{
							DungeonCharacterLife life2 = item.State.Life;
							return CharacterLifeCn115.State(checked((ushort)item.Character), !life2.Dead, life2.X, life2.Y);
						}).ToArray();
						value2.BakalLife.Begin(next);
						await value2.BakalLife.PublishPendingAsync((byte[] body) => PublishModernWireR1100Async(modernRaidRun, c, "r1100:bakal-load-life", 32, body, () => TrySend(c, 0, 32, body, ct)));
						return true;
					}
					if (!state.Loaded)
					{
						goto IL_1565;
					}
					DungeonCharacterLife life = state.Life;
					if ((object)life != null && life.Dead && opcode != 2070 && opcode != 654 && opcode != 39)
					{
						goto IL_1565;
					}
					if (opcode != 39)
					{
						goto IL_156c;
					}
					int num2 = array.Length;
					if (num2 < 88 || num2 > 512 || array.Length % 8 != 0)
					{
						goto IL_156c;
					}
					await RaidMonsterDied(c, modernRaidRun, state, BinaryPrimitives.ReadUInt16LittleEndian(array), ct);
					goto end_IL_07e8;
					IL_1565:
					return true;
					IL_156c:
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
							string key2 = $"damage:{world.Location}:{world.Generation}:{change.Id}:{change.Value}";
							if ((object)runs.Execute(owner, id, key2, array, Clock.GetUtcNow(), (ModernRaidRun modernRaidRun2) =>
							{
								if (!modernRaidRun2.ReportWorldDamage(owner.Character, world.Location, world.Generation, change.Id, change.Value, Clock.GetUtcNow()))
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
					end_IL_07e8:;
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
			byte[] crossingReplayBodyR1100 = BakalBattleCn115.CrossingAccepted();
			await PublishModernWireR1100Async(run, c, $"r1100:bakal-cross-replay:{key.Item3}", 2062, crossingReplayBodyR1100, () => TrySend(c, 1, 2062, crossingReplayBodyR1100, ct));
			await DeliverBakalEntriesR68(previous.Scene.Members.Where((RaidBattle.Participant participant) => participant.Connection.QuestAdventure == participant.State && !participant.EntrySent), ct, "crossing replay");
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
					goto IL_0415;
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
						goto IL_0415;
					}
				}
			}
			throw new InvalidDataException("Party is not in its owned camp");
		}
		IL_0415:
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
		bool flag2 = destination.Dungeon == palace.Dungeon;
		bool flag3 = flag2 && run.RuntimePhase.Symbol("is bakal first enter") != 0;
		if (flag2)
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
				int humanX = palace.HumanX;
				int humanY = palace.HumanY;
				y = humanY;
				x = humanX;
			}
		}
		(string, byte, int) key2 = (run.Id.ToString("N"), group[0].Party, destination.Dungeon);
		checked
		{
			if (!rooms.TryGetValue(key2, out RaidBattle battle))
			{
				battle = adventure.PrepareRaid(group, source2, key2.Item1, key2.Item2, (int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1);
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
			int num = (flag3 ? Array.FindIndex(questAdventureRoom.Layers, (QuestAdventureRoom r) => r.Map.MapId == palace.IntroMap) : (-1));
			if (flag3 && num < 0)
			{
				throw new InvalidDataException("Missing authored Bakal intro room");
			}
			if (num >= 0)
			{
				questAdventureRoom = questAdventureRoom.Layers[num];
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
					int num2 = bakalStartArea[0];
					int num3 = bakalStartArea[1];
					int num4 = bakalStartArea[2];
					height = bakalStartArea[3];
					width = num4;
					y2 = num3;
					x2 = num2;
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
			if (flag2)
			{
				int[] bakalStartArea2 = questAdventureRoom.BakalStartArea;
				if (bakalStartArea2 == null || bakalStartArea2.Length != 4)
				{
					throw new InvalidDataException("Missing Bakal palace start area");
				}
				int num5 = bakalStartArea2[0];
				int num6 = bakalStartArea2[1];
				int num7 = bakalStartArea2[2];
				height = bakalStartArea2[3];
				width = num7;
				y2 = num6;
				x2 = num5;
			}
			byte[] placement = Placement(questAdventureRoom, x2, y2, width, height);
			RaidBattle.Actor actor2 = PrepareWorldActor(run, battle, target);
			SpecialDungeonOwner actor3 = new SpecialDungeonOwner(c.Session.AccountId.Value, actor);
			string key3 = $"cross:{process}:{c.ConnectionId}:{key.Item3}";
			if ((object)runs.Execute(actor3, key2.Item1, key3, body, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
			rooms[key2] = battle;
			Cn115QuestAdventure.BindRaid(battle, target, placement);
			foreach (RaidBattle.Participant member in battle.Members)
			{
				member.State.Layer = num;
			}
			battleRequests.Add(key, (body, battle));
			ModernRaidRun crossedRunR1100 = OwnedRun(c, key2.Item1);
			byte[] crossingAcceptedBodyR1100 = BakalBattleCn115.CrossingAccepted();
			await PublishModernWireR1100Async(crossedRunR1100, c, $"r1100:bakal-cross:{key.Item3}", 2062, crossingAcceptedBodyR1100, () => TrySend(c, 1, 2062, crossingAcceptedBodyR1100, ct));
			await Publish(crossedRunR1100, ct);
			await DeliverBakalEntriesR68(battle.Members, ct, "crossing");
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
			int num3 = x - map.Prefix[0];
			int num4 = y - map.Prefix[1];
			(int, int) tuple;
			switch (num3)
			{
			case -1:
				if (num4 == 0)
				{
					tuple = (4, 1);
					break;
				}
				goto default;
			case 1:
				if (num4 == 0)
				{
					tuple = (1, 4);
					break;
				}
				goto default;
			case 0:
				if (num4 != -1)
				{
					if (num4 == 1)
					{
						tuple = (8, 2);
						break;
					}
					goto default;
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
			bool num5 = item != 0 && (currentRoom.Doors & item) != 0 && (battle.Profile.Rooms[target].Doors & item2) != 0;
			PvfBakalLayout bakalLayout = battle.Profile.BakalLayout;
			bool flag = bakalLayout.Arenas.Any((int[] a) => a.Chunk(2).Any((int[] p) => p[0] == map.Prefix[0] && p[1] == map.Prefix[1]) && a.Chunk(2).Any((int[] p) => p[0] == x && p[1] == y));
			bool flag2 = flag && bakalLayout.MechanicRoutes.Any((int[] r) => ((r[0] == -1 && r[1] == -1) || (r[0] == map.Prefix[0] && r[1] == map.Prefix[1])) && r[2] == x && r[3] == y);
			if ((!num5 && !flag2) || ((object)gm == null && !RoomCleared(state) && !flag))
			{
				return;
			}
			placement = gm?.Placement.ToArray() ?? MoveMapCn115.Placement(ordinary);
		}
		long bakalActor = c.Session.SelectedCharacterId.Value;
		long bodyShiftGeneration = 0L;
		if (bodyShift)
		{
			ModernRaidRun.WorldBattle worldBattle = run.WorldBattles.SingleOrDefault((ModernRaidRun.WorldBattle b) => b.Party == battle.Party && b.Location == palace.Location);
			if ((object)worldBattle == null || !run.BeginBakalDragonForm(bakalActor, worldBattle.Generation, Clock.GetUtcNow()))
			{
				return;
			}
			bodyShiftGeneration = worldBattle.Generation;
		}
		RaidBattle.Actor pending = PrepareWorldActor(run, battle, target);
		string text = gm?.Receipt ?? $"room:{process}:{c.ConnectionId}:{battle.SceneId}:{state.RoomGeneration}:{target}";
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, bakalActor), battle.RunId, text, gm?.Identity ?? Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
		{
			if (bodyShift && !next.BeginBakalDragonForm(bakalActor, pending?.Generation ?? bodyShiftGeneration, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Bakal body transition changed");
			}
			EnterLocation(next, bakalActor, battle, target);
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
			ModernRaidRun run2 = OwnedRun(c, battle.RunId);
			byte[] movementBodyR1140 = new byte[1] { 1 };
			await PublishModernWireR1140Async(run2, c, $"r1140:bakal-move:{valueOrDefault.Item1}", 2070, movementBodyR1140, () => TrySend(c, 1, 2070, movementBodyR1140, ct));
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
			bool hasMonsterHp = run.RuntimePhase.Symbols.TryGetValue(dynamic.Monster + " hp", out var monsterHp);
			int? secondIndex = catalog[8].BakalMonsters.Monsters[dynamic.Monster].SecondIndex;
			if (secondIndex.HasValue)
			{
				int valueOrDefault = secondIndex.GetValueOrDefault();
				if (dynamic.Wire.Code != valueOrDefault && (!hasMonsterHp || monsterHp > 1))
				{
					return;
				}
			}
			if (run.WorldBattles.Any((ModernRaidRun.WorldBattle b) => b.Location == dynamic.Location && b.Generation == dynamic.Generation && b.Party == battle.Party) && hasMonsterHp && monsterHp > 1)
			{
				dynamic.DeathReported = true;
				return;
			}
			string text = $"world-death:{dynamic.Location}:{dynamic.Generation}";
			if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
		bool finale = state.Profile.Id == catalog[8].BakalEncounters.Palace.FinaleDungeon && state.Profile.HuntMonster != 0 && array != null && BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(8)) == state.Profile.HuntMonster && state.CurrentRoom.Map.Records.All((byte[] r) =>
		{
			ushort num = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6));
			return num == actor || state.Dead.Contains(num) || state.CurrentRoom.NonBlockingEntities.Contains(num);
		});
		if (finale)
		{
			string text2 = $"finale-clear:{battle.Party}";
			if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
			catch (OperationCanceledException ex2) when (Cn110SharedDeathFanoutR67.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Committed death retained: " + ex2.Message, p.Connection.ConnectionId);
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
		RaidBattle[] array2 = array;
		foreach (RaidBattle battle in array2)
		{
			long? activeLeader = ((IEnumerable<ModernRaidRun.Member>)(from m in run.ActiveMembers
				where m.Party == battle.Party
				orderby m.Seat
				select m)).Select((Func<ModernRaidRun.Member, long?>)((ModernRaidRun.Member m) => m.Character)).FirstOrDefault();
			RaidBattle.Participant leader = battle.Members.FirstOrDefault((RaidBattle.Participant p) => p.Character == (activeLeader ?? battle.Leader) && p.Connection.QuestAdventure == p.State && p.State.Loaded && !(p.State.Life?.Dead ?? false)) ?? (from p in battle.Members
				where p.Connection.QuestAdventure == p.State && p.State.Loaded && !(p.State.Life?.Dead ?? false)
				orderby p.Seat
				select p).FirstOrDefault();
			if (leader != null)
			{
				RaidBattle.Actor[] array3 = battle.Actors.Where((RaidBattle.Actor a) => a.DeathReported && !a.Defeated && (a.Room == leader.State.Room || SameArena(battle, a.Room, leader.State.Room))).ToArray();
				RaidBattle.Actor[] array4 = array3;
				foreach (RaidBattle.Actor actor in array4)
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
		string runId = snapshot.RunId;
		if (runId == null)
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
			string text = $"skill:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			OwnedRun(c, runId);
			SpecialDungeonCommitResult specialDungeonCommitResult = runs.Receipt(owner, runId, text, array);
			if ((object)specialDungeonCommitResult == null)
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure != null && questAdventure.Raid != null && questAdventure.Loaded && !questAdventure.DeferredLayerMove)
				{
					DungeonCharacterLife life = questAdventure.Life;
					if ((object)life == null || !life.Dead)
					{
						OwnedScene(c, questAdventure);
						specialDungeonCommitResult = runs.Execute(owner, runId, text, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
						{
							if (!next.Owns(owner.Account, owner.Character, c.ConnectionId) || !next.UseBakalSkill(owner.Character, type, Clock.GetUtcNow()))
							{
								throw new InvalidDataException("Bakal skill stock, cooldown or party changed");
							}
							return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						});
						goto IL_0306;
					}
				}
				throw new InvalidDataException("Bakal skill requires an owned loaded room");
			}
			goto IL_0306;
			IL_0306:
			if ((object)specialDungeonCommitResult == null)
			{
				throw new InvalidDataException("Bakal skill checkpoint conflict");
			}
			ModernRaidRun run = OwnedRun(c, runId);
			await PublishModernWireR1140Async(run, c, "r1140:bakal-skill:" + text, 2072, specialDungeonCommitResult.Response, () => TrySend(c, 1, 2072, specialDungeonCommitResult.Response, ct));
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
			byte[] campReplayBodyR1140 = new byte[1] { 1 };
			await PublishModernWireR1140Async(run, c, $"r1140:bakal-camp-replay:{key.Item2}", 2074, campReplayBodyR1140, () => TrySend(c, 1, 2074, campReplayBodyR1140, ct));
			return;
		}
		int area = BakalCampCn115.ParseMove(body);
		Cn115RaidDirectory.Member[] array = OwnedParty(raid, run, c.Session.SelectedCharacterId.Value);
		if (array.Any((Cn115RaidDirectory.Member m) =>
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
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), id, key2, body, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
		run = OwnedRun(c, id);
		byte[] campBodyR1140 = new byte[1] { 1 };
		await PublishModernWireR1140Async(run, c, $"r1140:bakal-camp:{key.Item2}", 2074, campBodyR1140, () => TrySend(c, 1, 2074, campBodyR1140, ct));
		await Publish(run, ct);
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
			if (member == null || !Current(member))
			{
				campDeliveries.Remove(pending.Key);
				continue;
			}
			GameConnectionState gameConnectionState = member.Connection;
			if (gameConnectionState != null && gameConnectionState.QuestAdventure == null)
			{
				if (await DeliverCommittedBakalCampR72(member, pending.Value.Area, ct) || !Current(member))
				{
					campDeliveries.Remove(pending.Key);
				}
			}
		}
	}

	private void ClearBakalCampDeliveries(string runId)
	{
		foreach ((string Run, long Character) key in campDeliveries.Keys.Where(((string Run, long Character) k) => k.Run == runId).ToArray())
		{
			campDeliveries.Remove(key);
		}
	}

	private static bool Current(Cn115RaidDirectory.Member member)
	{
		if (member.Current)
		{
			byte[] cn115KeyMaterial = member.Connection.Cn115KeyMaterial;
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
		DateTimeOffset utcNow = Clock.GetUtcNow();
		foreach (int key in catalog.Entries.Keys)
		{
			ModernRaidRun[] array = runs.RecoverOpen(key, utcNow);
			foreach (ModernRaidRun modernRaidRun in array)
			{
				string text = modernRaidRun.Id.ToString("N");
				if (IsFullySettledResult(modernRaidRun))
				{
					ModernRaidRun.Member member = modernRaidRun.Members.First();
					SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
					try
					{
						string text2 = "recover-finish:" + process + ":" + text;
						runs.Execute(actor, text, text2, Encoding.UTF8.GetBytes(text2), utcNow, (ModernRaidRun next) =>
						{
							next.FinishResultDelivery();
							return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						});
					}
					catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false)
					{
						log.Write(ProtocolLogLevel.Warn, "RAID", $"Recover finalize failed raid={key} run={text}: {ex.Message}");
					}
					ModernRaidRun modernRaidRun2 = runs.Find(actor, text, utcNow);
					if (modernRaidRun2 != null && modernRaidRun2.Closed)
					{
						ReportSeasonRaidClear(modernRaidRun2);
						log.Write(ProtocolLogLevel.Info, "RAID", $"Auto-closed settled raid on recover raid={key} run={text}");
						continue;
					}
				}
				if (modernRaidRun.Recruitment != null && !modernRaidRun.Closed && modernRaidRun.Members.Any((ModernRaidRun.Member m) => !modernRaidRun.ReleasedFromRecruitment(m)))
				{
					PvfModernRaidCatalog.Entry entry = catalog[key];
					raids.RestoreRun(modernRaidRun, new Cn115RaidDirectory.Limits(entry.RaidMemberMax, Math.Max(entry.RaidPartyMax, entry.HardRaidPartyMax.GetValueOrDefault()), entry.PartyMemberMax));
					ModernRaidRun.Member member2 = modernRaidRun.Members.First((ModernRaidRun.Member m) => !modernRaidRun.ReleasedFromRecruitment(m));
					active[text] = new SpecialDungeonOwner(member2.Account, member2.Character);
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
				ushort requestSequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
				bool flag = startRequest.Action == 2 && startRequest.NativePrefix == 168 && startRequest.NativeMode == 1 && snapshot != null && snapshot.Options.Raid == 15;
				if (startRequest.Action == 2 && !flag)
				{
					await HandleNpcAbandonAsync(c, account, character, requestSequence, array, ct);
					return;
				}
				if ((!flag && startRequest.Action != 1) || startRequest.NativeFlag > 1)
				{
					throw new InvalidDataException($"Unmapped raid start action action={startRequest.Action} flag={startRequest.NativeFlag} prefix={startRequest.NativePrefix} mode={startRequest.NativeMode} len={array.Length}");
				}
				Cn115RaidDirectory.Snapshot snapshot2 = snapshot ?? throw new InvalidDataException("Start request has no owned raid");
				if (snapshot2.Options.Raid == 15)
				{
					await StartMichaelaLobby(c, snapshot2, array, requestSequence, ct);
					return;
				}
				if (snapshot2.Options.Raid == 14)
				{
					if (!UseDiregieInteractiveBoard || diregieSingleRunsR1740.ContainsKey(snapshot2.Key))
					{
						await StartDiregieSingleR1740(c, snapshot2, array, requestSequence, ct);
						return;
					}
					if (await HandleDiregieInteractiveLegacyArchiveR1796Async(c, snapshot2, array, requestSequence, ct))
					{
						return;
					}
				}
				(long, long, ushort) key = (c.ConnectionId, character, requestSequence);
				if (receipts.TryGetValue(key, out Receipt value))
				{
					if (value.Raid != snapshot2.Key || !((ReadOnlySpan<byte>)value.Identity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
					{
						throw new InvalidDataException("Raid start replay differs");
					}
					byte[] replayAckBodyR1640 = RaidVoteCn115.StartResponse();
					await PublishModernCommittedWireR1640Async(snapshot2.Key, c, "r1640:start-replay", 2089, replayAckBodyR1640, () => TrySend(c, 1, 2089, replayAckBodyR1640, ct));
					await ReconcileAsync(c, ct);
					return;
				}
				if (snapshot2.RunId != null)
				{
					throw new InvalidDataException("An admitted run cannot start another vote");
				}
				if (snapshot2.Options.Raid == 14 && character == snapshot2.Leader && snapshot2.Members.Length == 1 && snapshot2.Members[0].Party == 0)
				{
					Cn115RaidDirectory.Snapshot snapshot3 = raids.AssignParty(c, checked((uint)character), 1u);
					byte[] assignBody = RaidRosterCn115.EncodeFull(projection.Record(snapshot3));
					foreach (Cn115RaidDirectory.Member item in snapshot3.Members.Where(Current))
					{
						if (item.Connection != null)
						{
							await TrySend(item.Connection, 0, 578, assignBody, ct);
						}
					}
					snapshot2 = raids.Find(c) ?? snapshot2;
				}
				if (!votes.TryGetValue(snapshot2.Key, out Consent value2) || value2.Vote.State != RaidStartVote.VoteState.Pending)
				{
					if (character != snapshot2.Leader || (value2 != null && !VoteDelivered(value2)))
					{
						throw new InvalidDataException("Only the leader can begin an available vote");
					}
					RaidStartVote vote = new RaidStartVote(snapshot2.Revision, snapshot2.Leader, Cn115RaidAdmission.Electorate(snapshot2), startRequest.NativeMode, Clock.GetUtcNow(), VoteLifetime);
					admission.Validate(snapshot2, vote, Clock.GetUtcNow());
					votes[snapshot2.Key] = new Consent(snapshot2, vote);
				}
				else
				{
					value2.Vote.Reconcile(snapshot2.Revision, snapshot2.Leader, Cn115RaidAdmission.Electorate(snapshot2), Clock.GetUtcNow());
					RaidStartVote.Member member = value2.Vote.Members.SingleOrDefault((RaidStartVote.Member m) => m.Account == account && m.Character == character && m.Connection == c.ConnectionId);
					if ((object)member == null || !value2.Vote.Cast(member, startRequest.NativeFlag != 0, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Raid ballot is expired, changed or unowned");
					}
				}
				receipts.Add(key, new Receipt(array, snapshot2.Key));
				await ProcessVotes(ct);
				await TrySend(c, 1, 2089, RaidVoteCn115.StartResponse(), ct);
				Schedule();
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is KeyNotFoundException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "C2089 rejected: " + ex.Message, c.ConnectionId);
				await TrySend(c, 0, 488, Cn110RaidWave3.Notice("攻坚队无法启动：" + ex.Message), ct);
			}
		}
	}

	private async Task RetryNpcLeaveAsync(Cn110ModernRaidLeaveDeliveryR80 receipt, CancellationToken ct)
	{
		GameConnectionState c = receipt.Connection;
		if (c.Disconnected.IsCancellationRequested || c.StreamBroken || c.Session.AccountId != receipt.Account || c.Session.SelectedCharacterId != receipt.Character || raids.Find(c) != null)
		{
			pendingNpcLeaves.Remove(c.ConnectionId);
		}
		else if (await receipt.PublishAsync(() => TrySend(c, 0, 9, PartyCn115.EncodeDisband((ushort)receipt.Raid, c.Cn115ServerNo, c.Cn115ChannelNo), ct), () => TrySend(c, 0, 578, RaidCommandCn115.Remove(receipt.Raid), ct), () => TrySend(c, 1, 2089, RaidVoteCn115.StartResponse(), ct), (receipt.RaidId > 0) ? ((Func<Task<bool>>)(() => SendRaidHudTeardownAsync(c, receipt.RaidId, receipt.RunId, ct, receipt.FusionResult))) : null))
		{
			pendingNpcLeaves.Remove(c.ConnectionId);
		}
		else
		{
			Schedule();
		}
	}

	private async Task HandleNpcAbandonAsync(GameConnectionState c, long account, long character, ushort sequence, byte[] identity, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot existingSnapshot = raids.Find(c);
		if (existingSnapshot == null && pendingNpcLeaves.TryGetValue(c.ConnectionId, out Cn110ModernRaidLeaveDeliveryR80 value))
		{
			await RetryNpcLeaveAsync(value, ct);
			return;
		}
		bool flag = existingSnapshot == null;
		if (flag)
		{
			flag = await FlushPendingMichaelaSettlementTeardownAsync(c, ct);
		}
		if (flag)
		{
			await TrySend(c, 1, 2089, RaidVoteCn115.StartResponse(), ct);
			log.Write(ProtocolLogLevel.Info, "RAID", $"Npc abandon flushed deferred Michaela settlement teardown actor={character}", c.ConnectionId);
			return;
		}
		Cn115RaidDirectory.Snapshot snapshot = existingSnapshot ?? throw new InvalidDataException("Npc abandon has no owned raid");
		uint oldKey = snapshot.Key;
		string runId = snapshot.RunId;
		DateTimeOffset now = Clock.GetUtcNow();
		if (michaelaLobbies.TryGetValue(snapshot.Key, out Lobby31 michaelaLobby))
		{
			foreach (Cn115RaidDirectory.Member mchMember in snapshot.Members.Where(Current))
			{
				GameConnectionState mc = mchMember.Connection;
				if (michaelaLobby.MenuOwners.Remove(mc.ConnectionId) && mc.QuestDungeonMenu)
				{
					mc.QuestDungeonMenu = false;
					await TrySend(mc, 0, 132, new byte[1], ct);
				}
				if (adventure != null && mc.QuestAdventure?.MichaelaLobbyId == michaelaLobby.Id)
				{
					await adventure.ExitMichaelaLobby(mc, mchMember.Account, mchMember.Character, michaelaLobby.Id, ct);
				}
				if (mc != c)
				{
					await TrySend(mc, 0, 574, RaidCommandCn115.EncodeState8(0, -1), ct);
					await TrySend(mc, 0, 9, PartyCn115.EncodeDisband((ushort)oldKey, mc.Cn115ServerNo, mc.Cn115ChannelNo), ct);
					await TrySend(mc, 0, 578, RaidCommandCn115.Remove(oldKey), ct);
				}
			}
			EndMichaela(snapshot.Key, michaelaLobby);
		}
		bool flag2 = false;
		if (diregieSingleRunsR1740.TryGetValue(snapshot.Key, out DiregieSingleRunR1740 value2))
		{
			flag2 = true;
			SpecialDungeonOwner abandonOwner = new SpecialDungeonOwner(account, character);
			if (PartyRunStoreR1729 != null)
			{
				PartyRunSnapshotR1725 partyRunSnapshotR = PartyRunStoreR1729.PartySnapshotR1725(abandonOwner, value2.Id);
				PartyRunMemberR1725 partyRunMemberR = partyRunSnapshotR?.Members.SingleOrDefault((PartyRunMemberR1725 m) => m.Owner == abandonOwner);
				if ((object)partyRunSnapshotR != null && !partyRunSnapshotR.Closed && (object)partyRunMemberR != null && partyRunMemberR.Active)
				{
					string text = (partyRunMemberR.Loaded ? "abandoned" : "cancelled");
					PartyRunStoreR1729.AcknowledgePartyMemberR1725(abandonOwner, value2.Id, text, Encoding.UTF8.GetBytes($"npc-abandon-diregie:{value2.Id}:{character}:{text}"), new byte[1] { 1 });
				}
			}
			explicitResumeGrantsR1796.Remove(abandonOwner);
			diregieSingleRunsR1740.Remove(snapshot.Key);
			if (value2.Id == runId)
			{
				raids.ReleaseRun(runId);
			}
		}
		bool needsHudTeardown = ((runId != null) | flag2) || michaelaLobby != null;
		int? diregieFusionResult = ((runId != null && diregieWorlds.TryGetValue(runId, out DiregieWorldState value3) && value3.Fusion != null) ? new int?(checked((int)value3.Fusion.Result)) : ((int?)null));
		if (runId != null && snapshot.Options.Raid != 15 && !flag2)
		{
			SpecialDungeonOwner actor = new SpecialDungeonOwner(account, character);
			ModernRaidRun modernRaidRun = runs.Find(actor, runId, now);
			if (modernRaidRun != null)
			{
				if (modernRaidRun.Closed)
				{
					raids.ReleaseRun(runId);
					active.Remove(runId);
					ClearBakalCampDeliveries(runId);
					CleanupDiregieState(runId, clearPendingTown: true);
				}
				else if (modernRaidRun.State is ModernRaidRun.RunState.Succeeded or ModernRaidRun.RunState.Result)
				{
					if (!TryDiscardStaleRun(actor, runId, modernRaidRun, character, "npc-abandon", c))
					{
						throw new InvalidDataException("Raid settlement cannot be abandoned by NPC");
					}
				}
				else if (modernRaidRun.Members.FirstOrDefault((ModernRaidRun.Member m) => m.Character == character)?.Expired == true)
				{
					if (!TryDiscardStaleRun(actor, runId, modernRaidRun, character, "npc-abandon", c))
					{
						throw new InvalidDataException("Raid cannot be abandoned by NPC");
					}
				}
				else
				{
					if ((object)runs.Execute(actor, runId, $"npc-abandon:{process}:{c.ConnectionId}:{sequence}", identity, now, (ModernRaidRun next) =>
					{
						if (!next.WithdrawMember(character, Clock.GetUtcNow()))
						{
							throw new InvalidDataException("Raid cannot be abandoned by NPC");
						}
						return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						return;
					}
					modernRaidRun = runs.Find(actor, runId, Clock.GetUtcNow());
					if (modernRaidRun.Closed)
					{
						raids.ReleaseRun(runId);
						active.Remove(runId);
						ClearBakalCampDeliveries(runId);
						CleanupDiregieState(runId, clearPendingTown: true);
					}
					else
					{
						campDeliveries.Remove((runId, character));
						raids.SynchronizeRun(modernRaidRun);
						await Publish(modernRaidRun, ct);
					}
				}
			}
			else
			{
				raids.ReleaseRun(runId);
				active.Remove(runId);
				ClearBakalCampDeliveries(runId);
				CleanupDiregieState(runId, clearPendingTown: true);
			}
		}
		else if (runId == null)
		{
			int num = AbandonDetachedRunsByNpcR1796(c, new SpecialDungeonOwner(account, character));
			if (num > 0)
			{
				needsHudTeardown = true;
				await TrySend(c, 0, 488, Cn110RaidWave3.Notice($"已通过 NPC 明确放弃 {num} 条保留的团本进度。"), ct);
			}
			Cn115RaidDirectory.Snapshot after = raids.Leave(c).After;
			if (after != null)
			{
				byte[] roster = RaidRosterCn115.EncodeFull(projection.Record(after));
				foreach (Cn115RaidDirectory.Member item in after.Members.Where(Current))
				{
					if (item.Connection != null)
					{
						await TrySend(item.Connection, 0, 578, roster, ct);
					}
				}
			}
		}
		Cn115RaidDirectory.Snapshot snapshot2 = raids.Find(c);
		if ((object)snapshot2 != null)
		{
			uint key = snapshot2.Key;
			if (key == oldKey)
			{
				raids.Leave(c);
			}
		}
		Cn110ModernRaidLeaveDeliveryR80 cn110ModernRaidLeaveDeliveryR = new Cn110ModernRaidLeaveDeliveryR80(c, account, character, identity, oldKey, needsHudTeardown ? snapshot.Options.Raid : 0, runId)
		{
			FusionResult = diregieFusionResult
		};
		pendingNpcLeaves[c.ConnectionId] = cn110ModernRaidLeaveDeliveryR;
		await RetryNpcLeaveAsync(cn110ModernRaidLeaveDeliveryR, ct);
		log.Write(ProtocolLogLevel.Info, "RAID", $"Npc abandon raid key={oldKey} run={runId ?? "none"} actor={character}", c.ConnectionId);
	}

	private async Task<bool> SendRaidHudTeardownAsync(GameConnectionState c, int raidId, string? runId, CancellationToken ct, int? diregieFusionResult = null)
	{
		diregieRooms.Remove(c.ConnectionId);
		ClearDiregieConnectionDeath(c.ConnectionId);
		diregieTownPending.Remove(c.ConnectionId);
		HashSet<int> markers = new HashSet<int> { 2, 3, 4 };
		HashSet<(int Main, int Sub)> boardTimers = new HashSet<(int, int)>(DiregieTeardownTimerIds);
		HashSet<(int Kind, int Key)> cancelledTimers = new HashSet<(int, int)>();
		if (!string.IsNullOrEmpty(runId) && delivery.TryGetValue((runId, c.ConnectionId), out Delivery sent))
		{
			(int, int)[] array = sent.Timers.Keys.ToArray();
			for (int i = 0; i < array.Length; i++)
			{
				(int, int) item = array[i];
				cancelledTimers.Add(item);
				if (!(await TrySend(c, 0, 583, RaidWorldCn115.EncodeTimer(new RaidWorldCn115.TimerValue(item.Item1, item.Item2, 0, 0)), ct)))
				{
					return false;
				}
			}
			markers.UnionWith(sent.ActiveMarkers);
			boardTimers.UnionWith(sent.ActiveBoardTimers);
			int? num = diregieFusionResult;
			if (!num.HasValue)
			{
				diregieFusionResult = sent.FusionResult;
			}
		}
		if (raidId == 14)
		{
			foreach (var (num2, num3) in boardTimers)
			{
				if (cancelledTimers.Add((num2, num3)) && !(await TrySend(c, 0, 583, DiregieWorldCn115.EncodeTimerReset(num2, num3), ct)))
				{
					return false;
				}
			}
			foreach (int item2 in markers)
			{
				if (!(await TrySend(c, 0, 2783, DiregieWorldCn115.EncodePhaseMarkerStop(item2), ct)))
				{
					return false;
				}
			}
			int? num4 = diregieFusionResult;
			if (!num4.HasValue && !string.IsNullOrEmpty(runId) && diregieWorlds.TryGetValue(runId, out DiregieWorldState value) && value.Fusion != null)
			{
				num4 = checked((int)value.Fusion.Result);
			}
			if (num4.HasValue && !(await TrySend(c, 0, 2784, DiregieWorldCn115.EncodeSynthesisTimerCancel(77, num4.Value), ct)))
			{
				return false;
			}
			if (!(await TrySend(c, 0, 2787, DiregieWorldCn115.EncodeObjects(Array.Empty<DiregieWorldCn115.ObjectRow>()), ct)))
			{
				return false;
			}
			if (!(await TrySend(c, 0, 570, DiregieWorldCn115.EncodeSymbolClear(), ct)))
			{
				return false;
			}
		}
		byte[] body = ((raidId == 14 || raidId == 15) ? RaidCommandCn115.EncodeState8(0, -1) : RaidCommandCn115.EncodeState(0, -1));
		bool flag = raidId > 0;
		if (flag)
		{
			flag = !(await TrySend(c, 0, 574, body, ct));
		}
		if (flag)
		{
			return false;
		}
		if (runId != null)
		{
			delivery.Remove((runId, c.ConnectionId));
		}
		return true;
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		if (c.Disconnected.IsCancellationRequested || c.StreamBroken) await RefreshCombatLinksAsync(ct);
		await RecoverDetachedRaidRewardAsync(c, ct);
		await ReconcileMichaela(c, ct);
		await ReconcileDiregieSingleR1760(c, ct);
		await RetryModernDepartures(ct);
		await RetryRecruitmentRosterR88(c, ct);
		if (Legacy != null)
		{
			await Legacy.ReconcileAsync(c, ct);
		}
		await FlushDiregiePendingTownReturnsAsync(ct);
		if (c.Disconnected.IsCancellationRequested || c.StreamBroken)
		{
			diregieRooms.Remove(c.ConnectionId);
			pendingMichaelaSettlementTeardowns.Remove(c.ConnectionId);
			await FlushDiregieLoadingBarriersAsync(ct);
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
								ModernRaidRun modernRaidRun = runs.Find(owner, id, now);
								ModernRaidRun.Member member = modernRaidRun?.Members.SingleOrDefault((ModernRaidRun.Member m) => m.Account == account && m.Character == character);
								if (modernRaidRun != null && (object)member != null && !member.Expired && (member.Connection == c.ConnectionId || member.DisconnectedAt.HasValue) && raids.SameEntry(snapshot.Server, snapshot.Channel, c.Cn115ServerNo, c.Cn115ChannelNo))
								{
									bool justReconnected = member.DisconnectedAt.HasValue;
									if (justReconnected)
									{
										string text = $"reconnect:{process}:{c.ConnectionId}:{character}";
										runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, (ModernRaidRun value) =>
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
									await RecoverMistStaticRoomsAfterRestart(modernRaidRun, snapshot, ct);
									await RecoverInaeBattleRoomAfterRestart(c, modernRaidRun, snapshot, ct);
									await ReconcileRoom(c, ct);
									ModernRaidRun latestRun = runs.Find(owner, id, now);
									if (latestRun != null)
									{
										await Publish(latestRun, ct);
										Cn115RaidDirectory.Snapshot snapshot2 = raids.FindRun(id) ?? snapshot;
										if (snapshot2 != null)
										{
											await ReconcileDiregieInteractiveRoomAsync(c, latestRun, snapshot2, ct, justReconnected);
										}
									}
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
				Cn115RaidDirectory.Snapshot snapshot3 = raids.Find(recruitmentState.Key);
				if ((object)snapshot3 != null && snapshot3.Members.Any((Cn115RaidDirectory.Member m) => m.Connection == c && !Current(m)))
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
		Consent[] array2 = array;
		foreach (Consent consent in array2)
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
					GameConnectionState gameConnectionState = consent.Roster.Members.FirstOrDefault((Cn115RaidDirectory.Member m) => m.Character == vote.Leader)?.Connection;
					try
					{
						GameConnectionState gameConnectionState2 = gameConnectionState ?? throw new InvalidDataException("Missing raid leader connection");
						ModernRaidRun modernRaidRun = admission.Commit(gameConnectionState2, vote, Clock.GetUtcNow());
						consent.Committed = true;
						active[modernRaidRun.Id.ToString("N")] = new SpecialDungeonOwner(gameConnectionState2.Session.AccountId.Value, vote.Leader);
					}
					catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
					{
						vote.Cancel();
						log.Write(ProtocolLogLevel.Warn, "RAID", "Unpaid start cancelled: " + ex.Message);
						if (gameConnectionState != null && ex.Message.Contains("Another special run owns this character", StringComparison.Ordinal))
						{
							await TrySend(gameConnectionState, 0, 488, Cn110RaidWave3.Notice("攻坚队无法开启：检测到角色仍有未结束的其他团本/副本进度锁。请先完成原进度，或在聊天框输入 #raid status 查看、#raid abandon 放弃后再试。"), ct);
						}
					}
				}
			}
			byte[] body = VoteBody(consent);
			foreach (Cn115RaidDirectory.Member item in consent.Roster.Members.Where(Current))
			{
				GameConnectionState c = item.Connection;
				if (!consent.Opened.Contains(c.ConnectionId))
				{
					if (!(await PublishModernCommittedWireR1640Async(consent.Roster.Key, c, "r1640:vote-open", 2343, body, () => TrySend(c, 0, 2343, body, ct))))
					{
						continue;
					}
					consent.Opened.Add(c.ConnectionId);
				}
				bool flag = !consent.Published.TryGetValue(c.ConnectionId, out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body);
				if (flag)
				{
					flag = await PublishModernCommittedWireR1640Async(consent.Roster.Key, c, "r1640:vote-state", 2344, body, () => TrySend(c, 0, 2344, body, ct));
				}
				if (flag)
				{
					consent.Published[c.ConnectionId] = body;
				}
			}
			if (!consent.Committed)
			{
				if (VoteDelivered(consent))
				{
					votes.Remove(consent.Roster.Key);
				}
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
			if (VoteDelivered(consent))
			{
				votes.Remove(consent.Roster.Key);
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
		if (Auction?.HasDetachedBids == true)
		{
			Auction.SettleDetachedBids(Clock.GetUtcNow(), () =>
				log.Write(ProtocolLogLevel.Warn, "RAID", "Detached Michaela settlement retained for retry"));
		}
		await RefreshCombatLinksAsync(ct);
		await AdvanceDiregieCountdownsR1789(ct);
		await AdvanceMichaelaCountdownsR1794(ct);
		KeyValuePair<uint, Lobby31>[] array = michaelaLobbies.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<uint, Lobby31> keyValuePair = array[i];
			try
			{
				await TickMichaela(keyValuePair.Key, keyValuePair.Value, Clock.GetUtcNow(), ct);
			}
			catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Michaela lobby delivery retained: " + ex.Message);
			}
		}
		await ProcessVotes(ct);
		KeyValuePair<string, SpecialDungeonOwner>[] array2 = active.ToArray();
		for (int i = 0; i < array2.Length; i++)
		{
			KeyValuePair<string, SpecialDungeonOwner> pair = array2[i];
			try
			{
				await Advance(pair.Key, pair.Value, ct);
			}
			catch (DbException ex2)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Run " + pair.Key + " retained for database retry: " + ex2.Message);
			}
		}
		await RetryRooms(ct);
		await RetryModernDepartures(ct);
		await FlushDiregiePendingFieldTransitionsAsync(ct);
		await FlushDiregieLoadingBarriersAsync(ct);
		await FlushNabelLoadingBarriersAsync(ct);
		await FlushDiregiePendingTownReturnsAsync(ct);
		await FlushDueMichaelaSettlementTeardownsAsync(ct);
	}

	private async Task Advance(string id, SpecialDungeonOwner owner, CancellationToken ct)
	{
		long started = Clock.GetTimestamp();
		DateTimeOffset now = Clock.GetUtcNow();
		ModernRaidRun previous = runs.Find(owner, id, now);
		if (ReleaseExpiredClosedRaid(previous, id))
		{
			return;
		}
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
		string text = $"tick:{process}:{++tick}";
		if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, checked((ModernRaidRun modernRaidRun) =>
		{
			foreach (ModernRaidRun.Member member in modernRaidRun.Members.Where((ModernRaidRun.Member m) => m.Connection > 0))
			{
				if (!raid.Members.Any((Cn115RaidDirectory.Member m) => m.Account == member.Account && m.Character == member.Character && m.Connection?.ConnectionId == member.Connection && Current(m)))
				{
					modernRaidRun.Disconnect(member.Character, member.Connection, now);
				}
			}
			modernRaidRun.Advance(now);
			bool flag2 = modernRaidRun.RaidId == 14 && modernRaidRun.State == ModernRaidRun.RunState.Failed && diregieWorlds.TryGetValue(id, out DiregieWorldState value) && value.FailedAt.HasValue && now >= value.FailedAt.Value.AddSeconds(3.0);
			if ((modernRaidRun.RaidId == 8 || modernRaidRun.RaidId == 11 || modernRaidRun.RaidId == 14 || modernRaidRun.RaidId == 15 || modernRaidRun.IsNabel || modernRaidRun.IsInae) && (modernRaidRun.MovieElapsed(now) | flag2))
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
		if (ReleaseExpiredClosedRaid(run, id))
		{
			return;
		}
		if ((run.RaidId == 11 || run.RaidId == 14 || run.RaidId == 15 || run.IsNabel || run.IsInae) && run.State == ModernRaidRun.RunState.Failed && run.Members.All((ModernRaidRun.Member m) => m.Expired))
		{
			string key;
			if (run.RaidId == 11)
			{
				key = "mist-expired-failure";
			}
			else if (run.RaidId == 14)
			{
				key = "diregie-expired-failure";
			}
			else if (run.RaidId != 15)
			{
				key = (run.IsInae ? "inae-expired-failure" : "nabel-expired-failure");
			}
			else
			{
				key = "michaela-expired-failure";
			}
			if ((object)runs.Execute(owner, id, key, new byte[1] { 1 }, now, (ModernRaidRun next) =>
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
				CleanupDiregieState(id, clearPendingTown: true);
			}
			return;
		}
		await ReconcileFinale(run, ct);
		run = runs.Find(owner, id, now);
		if (run != null)
		{
			int raidId = run.RaidId;
			if ((raidId == 8 || raidId == 11) ? true : false)
			{
				await ReconcileWorldRooms(run, ct);
				run = runs.Find(owner, id, now);
			}
			else if (run.IsNabel)
			{
				await ReconcileNabelRooms(run, ct);
				run = runs.Find(owner, id, now);
			}
			else if (run.IsInae)
			{
				await ReconcileInaeRooms(run, ct);
				run = runs.Find(owner, id, now);
			}
			if (run != null)
			{
				await Publish(run, ct);
			}
		}
		bool flag = previous.RaidId == 11;
		if (flag)
		{
			flag = (uint)previous.State <= 1u;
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
		if ((uint)run.State > 2u)
		{
			foreach (Cn115RaidDirectory.Member item3 in raids.SynchronizeRun(run).Members.Where(Current))
			{
				GameConnectionState c = item3.Connection;
				if (!run.Owns(item3.Account, item3.Character, c.ConnectionId))
				{
					continue;
				}
				(string, long) key = (run.Id.ToString("N"), c.ConnectionId);
				if (!this.delivery.TryGetValue(key, out Delivery value))
				{
					Dictionary<(string, long), Delivery> dictionary = this.delivery;
					Delivery value2;
					value = (value2 = new Delivery());
					dictionary.Add(key, value2);
				}
				if (!(await value.Life.PublishPendingAsync((byte[] body) => PublishModernWireR720Async(run, c, "r720:late-life", 32, body, () => TrySend(c, 0, 32, body, ct)))))
				{
					continue;
				}
				await value.MapOrders.Publish(run.RaidId, run.MapOrders, (byte[] body2) => PublishModernWireR720Async(run, c, "r720:late-map-orders", 1778, body2, () => TrySend(c, 0, 1778, body2, ct)));
				value = null;
			}
			await PublishResult(run, ct);
			return;
		}
		Cn115RaidDirectory.Snapshot raid = raids.SynchronizeRun(run);
		PvfModernRaidCatalog.Entry rule = catalog[run.RaidId];
		string id = run.Id.ToString("N");
		bool flag = run.RaidId == 8;
		if (flag)
		{
			flag = !(await RecoverBakalCampsR169(run, raid, ct));
		}
		if (flag)
		{
			return;
		}
		bool fighting = run.State == ModernRaidRun.RunState.Fighting || (run.State == ModernRaidRun.RunState.Waiting && run.Capture().PhaseStartedAt.HasValue);
		byte state2 = (byte)((!fighting) ? 1u : 2u);
		bool flag2 = run.RaidId == 14 || run.RaidId == 15;
		sbyte phase = (sbyte)(fighting ? checked((sbyte)run.PhaseIndex) : ((!flag2) ? (-1) : 0));
		byte[] nativeState = (flag2 ? RaidCommandCn115.EncodeState8(state2, fighting ? run.PhaseIndex : 0) : RaidCommandCn115.EncodeState(state2, phase));
		bool fastModernWire = run.IsNabel || run.RaidId is 11 or 14 or 15;
		foreach (Cn115RaidDirectory.Member item2 in raid.Members.Where(Current))
		{
			if (run.RaidId == 8 && campDeliveries.ContainsKey((id, item2.Character)))
			{
				continue;
			}
			GameConnectionState c2 = item2.Connection;
			(string, long) key2 = (id, c2.ConnectionId);
			if (!this.delivery.TryGetValue(key2, out Delivery sent))
			{
				this.delivery.Add(key2, sent = new Delivery());
			}
			if (!(await sent.Life.PublishPendingAsync((byte[] body) => fastModernWire
				? TrySend(c2, 0, 32, body, ct)
				: PublishModernWireR720Async(run, c2, "r720:life", 32, body, () => TrySend(c2, 0, 32, body, ct)))))
			{
				continue;
			}
			Delivery delivery = sent;
			delivery.BuffCastSerial.GetValueOrDefault();
			if (!delivery.BuffCastSerial.HasValue)
			{
				long value3 = run.BakalBuffs?.CastSerial ?? 0;
				delivery.BuffCastSerial = value3;
			}
			Cn115RaidProjection cn115RaidProjection = projection;
			Cn115RaidDirectory.Snapshot raid2 = raid;
			byte? state3 = state2;
			sbyte? phase2 = phase;
			Func<long, int?> memberBattleLocations = (((run.RaidId == 14) & fighting) ? ((Func<long, int?>)((long ch) => DiregieLocation(run, ResolveDiregieParty(raid, run, ch)))) : null);
			byte[] roster = RaidRosterCn115.EncodeFull(cn115RaidProjection.Record(raid2, state3, phase2, null, memberBattleLocations));
			if (!((ReadOnlySpan<byte>)sent.Roster.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)roster))
			{
				if (!(await (fastModernWire
					? TrySend(c2, 0, 578, roster, ct)
					: PublishModernWireR720Async(run, c2, "r720:roster", 578, roster, () => TrySend(c2, 0, 578, roster, ct)))))
				{
					continue;
				}
				sent.Roster = roster;
			}
			bool flag3 = run.RaidId == 11;
			if (flag3)
			{
				flag3 = !(await PublishMistBoard(run, c2, sent, ct));
			}
			if (flag3)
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
						byte[] mistDeadlineBodyR720 = projection.LegacyClock(0, due, Clock.GetUtcNow());
						if (!(await TrySend(c2, 0, 584, mistDeadlineBodyR720, ct)))
						{
							continue;
						}
						sent.MistDeadline = due;
					}
				}
			}
			if (!((ReadOnlySpan<byte>)sent.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)nativeState))
			{
				if (!(await (fastModernWire
					? TrySend(c2, 0, 574, nativeState, ct)
					: PublishModernWireR720Async(run, c2, "r720:native-state", 574, nativeState, () => TrySend(c2, 0, 574, nativeState, ct)))))
				{
					continue;
				}
				sent.State = nativeState;
			}
			if (!(await PublishPotions(run, c2, force: false, ct)))
			{
				continue;
			}
			ModernRaidRun.RunState state4 = run.State;
			flag = ((state4 == ModernRaidRun.RunState.Fighting || state4 == ModernRaidRun.RunState.Intermission) ? true : false);
			if ((!fastModernWire && flag && !ConfirmCombatResourcesR172(run, id, c2)) || !(await sent.MapOrders.Publish(run.RaidId, run.MapOrders, (byte[] body2) => fastModernWire
				? TrySend(c2, 0, 1778, body2, ct)
				: PublishModernWireR720Async(run, c2, "r720:map-orders", 1778, body2, () => TrySend(c2, 0, 1778, body2, ct)))))
			{
				continue;
			}
			flag = run.IsInae;
			if (flag)
			{
				flag = !(await PublishInae(run, c2, sent, ct));
			}
			if (flag)
			{
				continue;
			}
			if (run.RaidId == 14)
			{
				await PublishDiregieWorld(run, c2, sent, ct, fighting);
			}
			if (run.State == ModernRaidRun.RunState.Countdown && !sent.Countdown)
			{
				byte[] countdownBodyR720 = Array.Empty<byte>();
				if (!(await (fastModernWire
					? TrySend(c2, 0, 581, countdownBodyR720, ct)
					: PublishModernWireR720Async(run, c2, "r720:countdown", 581, countdownBodyR720, () => TrySend(c2, 0, 581, countdownBodyR720, ct)))))
				{
					continue;
				}
				sent.Countdown = true;
			}
			flag = run.RaidId == 11;
			if (flag)
			{
				flag = !(await PublishMist(run, c2, sent, ct));
			}
			if (flag || !fighting)
			{
				continue;
			}
			// Diregie (RaidId=14) owns all N570 symbols inside PublishDiregieWorld; skip generic N570 reset that would wipe them.
			if (run.RaidId != 14)
			{
				Dictionary<string, int> symbols = run.RuntimePhase.Symbols.Where((KeyValuePair<string, int> p) => rule.Symbols.Ids.ContainsKey(p.Key)).ToDictionary();
				if (WaitForMistMuActorDelivery(run, c2))
				{
					symbols.Remove("mu dungeon battle state");
				}
				bool reset = sent.Symbols == null || sent.Symbols.Keys.Any((string k) => !symbols.ContainsKey(k));
				RaidWorldCn115.Symbol[] source = (from p in symbols.Where((KeyValuePair<string, int> p) =>
					{
						if (!reset)
						{
							Dictionary<string, int>? symbols2 = sent.Symbols;
							KeyValuePair<string, int> keyValuePair = p;
							if (symbols2.TryGetValue(keyValuePair.Key, out var value5))
							{
								int num2 = value5;
								keyValuePair = p;
								return num2 != keyValuePair.Value;
							}
						}
						return true;
					}).Select((KeyValuePair<string, int> p) =>
					{
						IReadOnlyDictionary<string, int> ids = rule.Symbols.Ids;
						KeyValuePair<string, int> keyValuePair = p;
						int id2 = ids[keyValuePair.Key];
						keyValuePair = p;
						return new RaidWorldCn115.Symbol(id2, keyValuePair.Value);
					})
					orderby p.Id
					select p).ToArray();
				List<byte[]> list = new List<byte[]>();
				if (reset)
				{
					list.Add(RaidWorldCn115.EncodeSymbols(Array.Empty<RaidWorldCn115.Symbol>(), reset: true));
				}
				foreach (RaidWorldCn115.Symbol[] item4 in source.Chunk(255))
				{
					list.Add(RaidWorldCn115.EncodeSymbols(item4));
				}
				if (!(await sent.SymbolDelivery.PublishAsync(list, (byte[] body) => fastModernWire
					? TrySend(c2, 0, 570, body, ct)
					: PublishModernWireR720Async(run, c2, "r720:symbols", 570, body, () => TrySend(c2, 0, 570, body, ct)))))
				{
					continue;
				}
				sent.Symbols = symbols;
			}
			if (run.RaidId == 11)
			{
				if (!(await PublishMistBeasts(run, c2, sent, ct)))
				{
					continue;
				}
				await PublishMistActors(run, c2, ct);
				if (!sent.MistWorldProjectionConfirmedR124)
				{
					if (!ConfirmMistWorldProjectionR124(run, id, c2))
					{
						continue;
					}
					sent.MistWorldProjectionConfirmedR124 = true;
				}
			}
			if (run.RaidId == 8)
			{
				if (!(await sent.BakalLife.PublishPendingAsync((byte[] body) => PublishModernWireR720Async(run, c2, "r720:bakal-life", 32, body, () => TrySend(c2, 0, 32, body, ct)))) || !(await Cn110BakalAvailabilityDeliveryR91.PublishAsync(run.RuntimePhase.DungeonStates.Select((KeyValuePair<int, string> dungeon) => new KeyValuePair<int, bool>(dungeon.Key, dungeon.Value == "open")).ToArray(), sent.Availability, (int dungeon, bool open) =>
				{
					byte[] availabilityBodyR720 = BakalBattleCn115.EncodeAvailability(dungeon, checked((byte)run.PhaseIndex), open);
					return PublishModernWireR720Async(run, c2, $"r720:bakal-availability:{dungeon}", 573, availabilityBodyR720, () => TrySend(c2, 0, 573, availabilityBodyR720, ct));
				})))
				{
					continue;
				}
				byte[][] next = Cn115BakalWorldProjection.Changes(run, sent.Monsters);
				if (!(await sent.BakalPortraits.PublishAsync(next, (byte[] body) => PublishModernWireR720Async(run, c2, "r720:bakal-portraits", 2286, body, () => TrySend(c2, 0, 2286, body, ct)))))
				{
					continue;
				}
				sent.Monsters = Cn115BakalWorldProjection.Monsters(run);
				byte[] stock = Cn115BakalBuffProjection.Stock(run);
				long serial = run.BakalBuffs?.CastSerial ?? 0;
				bool flag4 = serial > sent.BuffCastSerial;
				if (flag4 || !((ReadOnlySpan<byte>)sent.BuffStock.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)stock))
				{
					byte[] bakalStockBodyR720 = (flag4 ? Cn115BakalBuffProjection.Stock(run, cast: true) : stock);
					if (!(await PublishModernWireR720Async(run, c2, "r720:bakal-buff-stock", 2288, bakalStockBodyR720, () => TrySend(c2, 0, 2288, bakalStockBodyR720, ct))))
					{
						continue;
					}
					sent.BuffStock = stock;
					sent.BuffCastSerial = serial;
				}
				byte[] parties = Cn115BakalWorldProjection.Parties(run);
				if (!((ReadOnlySpan<byte>)sent.Parties.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)parties))
				{
					if (!(await PublishModernWireR720Async(run, c2, "r720:bakal-parties", 2285, parties, () => TrySend(c2, 0, 2285, parties, ct))))
					{
						continue;
					}
					sent.Parties = parties;
				}
				if (!ConfirmBakalProjectionR169(run, id, item2, c2))
				{
					continue;
				}
			}
			if (run.IsNabel)
			{
				bool flag5;
				try
				{
					flag5 = await PublishNabel(run, c2, sent, ct);
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "NABEL", "Board publication skipped: " + ex.Message, c2.ConnectionId);
					flag5 = true;
				}
				if (!flag5)
				{
					continue;
				}
			}
			RaidWorldCn115.TimerValue[] array = Cn115RaidWorldProjection.Timers(run.RuntimePhase, sent.Timers.Keys.ToArray());
			bool worldTimersCompleteR176 = true;
			RaidWorldCn115.TimerValue[] array2 = array;
			foreach (RaidWorldCn115.TimerValue timer in array2)
			{
				if (WaitForMistMuLoadingAck(run, c2, timer))
				{
					continue;
				}
				(int Kind, int Key) timerKey = (Kind: timer.Kind, Key: timer.Key);
				if (!sent.Timers.TryGetValue(timerKey, out var value4) || value4 != timer.Deadline)
				{
					byte[] worldTimerBodyR720 = RaidWorldCn115.EncodeTimer(timer);
					if (!(await (fastModernWire
						? TrySend(c2, 0, 583, worldTimerBodyR720, ct)
						: PublishModernWireR720Async(run, c2, $"r720:world-timer:{timer.Kind}:{timer.Key}", 583, worldTimerBodyR720, () => TrySend(c2, 0, 583, worldTimerBodyR720, ct)))))
					{
						worldTimersCompleteR176 = false;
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
			if (worldTimersCompleteR176 && run.IsInae && !ConfirmInaeWorldProjectionR177(run, id, item2, c2))
			{
			}
		}
		if (run.RaidId == 11 && fighting)
		{
			await EnsureMistSquadPartiesAsync(run, raid, ct);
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
			log.Write(ProtocolLogLevel.Warn, "RAID", $"Committed N/S{opcode} retained for retry: {ex.Message}", c.ConnectionId);
			return false;
		}
	}

	private void Schedule(bool michaelaOnly = false)
	{
		if (!michaelaOnly && (active.Count != 0 || votes.Count != 0 || diregieSingleRunsR1740.Count != 0))
		{
			michaelaOnlyLoop = false;
		}
		if (OperationGate != null && !stopping.IsCancellationRequested && (active.Count != 0 || votes.Count != 0 || michaelaLobbies.Count != 0 || Auction?.HasDetachedBids == true || diregieSingleRunsR1740.Count != 0 || pendingMichaelaSettlementTeardowns.Count != 0 || pendingNpcLeaves.Count != 0) && (loop == null || loop.IsCompleted))
		{
			michaelaOnlyLoop = michaelaOnly && active.Count == 0 && votes.Count == 0 && diregieSingleRunsR1740.Count == 0;
			long generation = Interlocked.Increment(ref loopGeneration);
			loop = Tick(generation);
		}
	}

	private async Task Tick(long generation)
	{
		using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromSeconds(1L), Clock);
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
					if (michaelaOnlyLoop && michaelaLobbies.Count == 0 && Auction?.HasDetachedBids != true && diregieSingleRunsR1740.Count == 0 && pendingMichaelaSettlementTeardowns.Count == 0 && votes.Count == 0 && active.Count == 0 && rooms.Count == 0 && roomReturns.Count == 0 && pendingNpcLeaves.Count == 0 && modernLeaves.Values.All((Cn110ModernRaidLeaveDeliveryR80 item) => item.Delivered))
					{
						if (Volatile.Read(ref loopGeneration) == generation)
						{
							loop = null;
						}
						break;
					}
				}
				catch (OperationCanceledException) when (stopping.IsCancellationRequested)
				{
					break;
				}
				catch (Exception ex) when (((ex is InvalidDataException || ex is IOException || ex is ArgumentException || ex is OverflowException || ex is DbException) ? 1 : 0) != 0)
				{
					log.Write(ProtocolLogLevel.Warn, "RAID", "Raid scheduler retained state: " + ex.Message);
				}
				catch (Exception ex)
				{
					log.Write(ProtocolLogLevel.Warn, "RAID", $"Raid scheduler tick failed: {ex.GetType().Name}: {ex.Message}");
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
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", $"Raid scheduler loop exited unexpectedly: {ex.GetType().Name}: {ex.Message}");
		}
		finally
		{
			if (Volatile.Read(ref loopGeneration) == generation)
			{
				loop = null;
			}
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
		combatLinks?.Dispose();
		combatRosters.Clear();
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
				if ((object)runs.Execute(actor, text, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
				await DeliverBakalEntriesR68(battle.Members, ct, "finale");
				return;
			}
		}
		throw new InvalidDataException("Missing authored Bakal finale start area");
	}

	public async Task<bool> HandleBakalPartyAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot raid = raids.Find(c);
		if (raid == null || raid.Options.Raid != 8 || raid.RunId == null)
		{
			return false;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length <= 13)
		{
			return false;
		}
		Cn115PartyWireOptions wire = Bootstrap?.PartyWire ?? NabelPartyWire ?? InaePartyWire ?? MistPartyWire;
		if (wire == null)
		{
			return false;
		}
		try
		{
			ModernRaidRun run = OwnedRun(c, raid.RunId);
			if (c.QuestAdventure != null || c.PendingReturnTownCharacterId.HasValue || (uint)run.State > 2u)
			{
				throw new InvalidDataException("Bakal combat party requires its paid town roster");
			}
			ReadOnlySpan<byte> span = frame.Span;
			PartyCn115.CreateRequest options = PartyCn115.ParseCreate(Cn115PacketCipher.Transform(cn115KeyMaterial, 12, span.Slice(13), encrypt: false)) with
			{
				Capacity = checked((byte)catalog[8].PartyMemberMax)
			};
			long value = c.Session.SelectedCharacterId.Value;
			Cn115RaidDirectory.Member[] group = OwnedParty(raid, run, value);
			byte leaderSeat = (byte)Math.Max(0, Array.FindIndex(group, (Cn115RaidDirectory.Member m) => m.Character == run.Leader));
			PartyCn115.Member[] members = group.Select((Cn115RaidDirectory.Member m, int seat) => checked(new PartyCn115.Member((byte)seat, (ushort)m.Character, Convert.FromHexString(wire.MemberHex)))).ToArray();
			byte[] body = PartyCn115.EncodeRoster((ushort)raid.Key, raid.Server, raid.Channel, options, members, leaderSeat, Convert.FromHexString(wire.InfoHex), Convert.FromHexString(wire.TailHex), default, 0, default);
			body = Cn110PartyRosterFatigue.FromMembers(body, 0, RosterFatigue, group.Select((Cn115RaidDirectory.Member m) => (Account: m.Account, Character: m.Character)));
			bool delivered = false;
			foreach (Cn115RaidDirectory.Member member in group.Where(Current))
			{
				if (await SendRaidPartyNetworkPreludeAsync(group, member, raid.Key, "BAKAL", ct) &&
					await TrySend(member.Connection, 0, 9, body, ct) && member.Connection == c)
					delivered = true;
			}
			await TrySend(c, 1, 12, delivered ? new byte[1] { 1 } : LegionCommandCn115.Failure(wire.FailureCode), ct);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is InvalidOperationException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "BAKAL", "C12 rejected: " + ex.Message, c.ConnectionId);
			await TrySend(c, 1, 12, LegionCommandCn115.Failure(wire.FailureCode), ct);
		}
		return true;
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
								flag = (uint)modernRaidRun.State > 2u;
							}
							if (flag)
							{
								throw new InvalidDataException("Inae combat party requires its paid town roster");
							}
							ReadOnlySpan<byte> span = frame.Span;
							PartyCn115.CreateRequest request = PartyCn115.ParseCreate(Cn115PacketCipher.Transform(cn115KeyMaterial, 12, span.Slice(13), encrypt: false)) with
							{
								Capacity = checked((byte)catalog[modernRaidRun.RaidId].RaidMemberMax)
							};
							if (await SendInaeParty(snapshot, modernRaidRun, request, ct))
							{
								byte[] inaePartyResponseR1100 = new byte[1] { 1 };
								await PublishModernWireR1100Async(modernRaidRun, c, "r1100:inae-party-response", 12, inaePartyResponseR1100, () => TrySend(c, 1, 12, inaePartyResponseR1100, ct));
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
			orderby m.Seat
			select m).ToArray();
		if (array.Length == 0)
		{
			return false;
		}
		byte seat = (array.FirstOrDefault((Cn115RaidDirectory.Member m) => m.Character == run.Leader) ?? array[0]).Seat;
		byte[] roster = PartyCn115.EncodeRoster((ushort)raid.Key, raid.Server, raid.Channel, request, array.Select((Cn115RaidDirectory.Member m) => new PartyCn115.Member(m.Seat, checked((ushort)m.Character), Convert.FromHexString(InaePartyWire.MemberHex))).ToArray(), seat, Convert.FromHexString(InaePartyWire.InfoHex), Convert.FromHexString(InaePartyWire.TailHex), default, 0, default);
		roster = Cn110PartyRosterFatigue.FromMembers(roster, 0, RosterFatigue, array.Select((Cn115RaidDirectory.Member m) => (Account: m.Account, Character: m.Character)));
		string key = run.Id.ToString("N");
		if (!inaePartyRostersR111.TryGetValue(key, out Cn110InaePartyRosterDeliveryR111 value))
		{
			value = new Cn110InaePartyRosterDeliveryR111();
			inaePartyRostersR111.Add(key, value);
		}
		Dictionary<long, Cn115RaidDirectory.Member> recipientMembers = array.ToDictionary((Cn115RaidDirectory.Member member) => member.Connection.ConnectionId, (Cn115RaidDirectory.Member member) => member);
		var inaeSeats = array.ToDictionary(m => m.Character, m => m.Seat);
		return await value.PublishAsync(recipientMembers.Keys.ToArray(), roster, async (long connection, byte[] packet) =>
		{
			Cn115RaidDirectory.Member recipientMember = recipientMembers[connection];
			return await SendRaidPartyNetworkPreludeAsync(array, recipientMember, raid.Key, "INAE", ct,
				party: 1, wireSeats: inaeSeats) &&
				await PublishModernWireR1100Async(run, recipientMember.Connection, $"r1100:inae-party-roster:{connection}", 9, packet, () => TrySend(recipientMember.Connection, 0, 9, packet, ct));
		});
	}

	public IEnumerable<(int Group, long Character)> ActiveInaeBindings(long account, DateTimeOffset now)
	{
		List<(int, long)> list = new List<(int, long)>();
		KeyValuePair<string, SpecialDungeonOwner>[] array = active.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			var (text2, actor) = array[i];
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
				byte[] inaeReportBodyR1120 = new byte[1] { 1 };
				await PublishModernWireR1120Async(run, c, $"r1120:inae-report:{opcode}", opcode, inaeReportBodyR1120, () => TrySend(c, 1, opcode, inaeReportBodyR1120, ct));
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
				if (raid2 == null || !(raid2.RunId == id))
				{
					break;
				}
				if (run.RuntimePhase.DungeonStates.GetValueOrDefault((int)questAdventure.Profile.Id) != "open" || run.IsFinalResult)
				{
					byte[] noCardBodyR1120 = DungeonRewardsCn115.NoCardCompletion(0u, 0u);
					await PublishModernWireR1120Async(run, c, "r1120:inae-no-card", 35, noCardBodyR1120, () => TrySend(c, 0, 35, noCardBodyR1120, ct));
				}
				return true;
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
				ushort reviveSequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				string key = $"inae-phase-revive:{process}:{c.ConnectionId}:{reviveSequence}";
				if ((object)Cn110InaeCommittedCallbackR114.Resolve(() => runs.Receipt(owner, id, key, array), () => runs.Execute(owner, id, key, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
				{
					if (!next.ReviveInaePhase(owner.Character, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("No owned Inae phase revival");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				})) == null)
				{
					break;
				}
				run = OwnedRun(c, id);
				if (run.DeadMembers.Contains(owner.Character))
				{
					throw new InvalidDataException("Inae revival replay belongs to an earlier death");
				}
				(long, ushort) key2 = (c.ConnectionId, reviveSequence);
				if (!inaePhaseRevivesR115.TryGetValue(key2, out Cn110InaePhaseReviveDeliveryR115 value2))
				{
					value2 = new Cn110InaePhaseReviveDeliveryR115(array);
					inaePhaseRevivesR115.Add(key2, value2);
				}
				else if (!value2.Matches(array))
				{
					throw new InvalidDataException("Inae phase revival replay differs");
				}
				QuestAdventureState questAdventure2 = c.QuestAdventure;
				byte[] reviveBodyR1120 = InaeCn115.PhaseRevived(checked((ushort)owner.Character), 0);
				await value2.PublishAsync(async () =>
				{
					DungeonCharacterLife life = questAdventure2.Life;
					if ((object)life != null)
					{
						questAdventure2.Life = life with
						{
							Dead = false
						};
						await NotifyLifeAsync(c, questAdventure2, questAdventure2.Life, ct);
					}
				}, () => PublishModernWireR1120Async(run, c, $"r1120:inae-revive:{reviveSequence}", opcode, reviveBodyR1120, () => TrySend(c, 1, opcode, reviveBodyR1120, ct)));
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
					if (delivery.TryGetValue((id, c.ConnectionId), out Delivery value3))
					{
						value3.InaeLocations = null;
						value3.InaeObjects = null;
						value3.InaeDeadline = null;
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
						string key4 = $"inae-intrusion:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
						if ((object)Cn110InaeCommittedCallbackR114.Resolve(() => runs.Receipt(owner, id, key4, array), () => runs.Execute(owner, id, key4, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
						{
							if (!next.ReserveInaeMove(owner.Character, target.Index, move.NativeFlag, Clock.GetUtcNow()))
							{
								throw new InvalidDataException("Inae intrusion is not available");
							}
							return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						})) != null)
						{
							run = OwnedRun(c, id);
							byte[] intrusionBodyR1120 = InaeCn115.MovementResult(move);
							await PublishModernWireR1120Async(run, c, "r1120:inae-intrusion:" + key4, 2346, intrusionBodyR1120, () => TrySend(c, 1, 2346, intrusionBodyR1120, ct));
							await Publish(run, ct);
						}
						break;
					}
				}
				throw new InvalidDataException("Invalid Inae intrusion destination");
			}
			case 2307:
			{
				if (!scene)
				{
					break;
				}
				InaeCn115.Rigidity report = InaeCn115.ParseRigidity(array);
				string key3 = $"inae-rigidity:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)Cn110InaeCommittedCallbackR114.Resolve(() => runs.Receipt(owner, id, key3, array), () => runs.Execute(owner, id, key3, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
				{
					if (!next.RigidityInae(owner.Character, report.Object, report.Percent, report.NativeState, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Unowned or stale Inae rigidity");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				})) != null)
				{
					run = OwnedRun(c, id);
					byte[] rigidityBodyR1120 = new byte[1] { 1 };
					await PublishModernWireR1120Async(run, c, "r1120:inae-rigidity:" + key3, opcode, rigidityBodyR1120, () => TrySend(c, 1, opcode, rigidityBodyR1120, ct));
					await Publish(run, ct);
				}
				break;
			}
			case 2305:
			{
				if (!scene)
				{
					break;
				}
				RaidObjectDamageCn115.Damage report2 = RaidObjectDamageCn115.ParseDamage(array);
				long normalizedTotal = (report2.Total == long.MinValue) ? long.MaxValue : Math.Abs(report2.Total);
				string key6 = $"inae-damage:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if ((object)Cn110InaeCommittedCallbackR114.Resolve(() => runs.Receipt(owner, id, key6, array), () => runs.Execute(owner, id, key6, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
				{
					if (!next.DamageInae(owner.Character, report2.Object, report2.Monster, normalizedTotal, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Unowned or stale Inae damage");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				})) != null)
				{
					run = OwnedRun(c, id);
					byte[] damageBodyR1120 = new byte[1] { 1 };
					await PublishModernWireR1120Async(run, c, "r1120:inae-damage:" + key6, opcode, damageBodyR1120, () => TrySend(c, 1, opcode, damageBodyR1120, ct));
					await Publish(run, ct);
				}
				break;
			}
			case 654:
				if (scene)
				{
					BakalBattleCn115.SymbolChange change = BakalBattleCn115.ParseSymbolChange(array);
					string key5 = $"inae-symbol:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
					if ((object)runs.Execute(owner, id, key5, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
					if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
				if (((num2 == 2059 || (uint)(num2 - 2272) <= 1u) ? 1 : 0) != 0)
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
					if (((num2 == 45 || num2 == 2070) ? 1 : 0) != 0)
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
				select raid.Members.Single((Cn115RaidDirectory.Member r) => r.Character == m.Character) with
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
				byte[] inaeExistingAckBodyR1100 = BakalBattleCn115.CrossingAccepted();
				await PublishModernWireR1100Async(run, c, "r1100:inae-entry-existing", 2062, inaeExistingAckBodyR1100, () => TrySend(c, 1, 2062, inaeExistingAckBodyR1100, ct));
			}
			return;
		}
		bool flag = run.InaeVisits.Count == 0 || value.Members.Any((RaidBattle.Participant p) => p.Connection.QuestAdventure?.Raid?.RunId == id && p.Connection.QuestAdventure.Profile.Id != dungeon && run.RuntimePhase.DungeonStates.GetValueOrDefault((int)p.Connection.QuestAdventure.Profile.Id) == "close");
		RaidBattle.Participant[] entering = (flag ? value.Members.Where((RaidBattle.Participant p) => p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character && run.Owns(p.Account, p.Character, p.Connection.ConnectionId) && !p.Connection.Disconnected.IsCancellationRequested && p.Connection.QuestAdventure != p.State).ToArray() : new RaidBattle.Participant[1] { participant });
		Cn110InaeSceneRoutingR57.Route route = Cn110InaeSceneRoutingR57.Select(run, value.Profile, character);
		int room = route.Room;
		QuestAdventureRoom room2 = value.Profile.Rooms[room];
		PvfModernRaidCatalog.Location location = route.Location;
		if (location.DungeonIndex != dungeon || room2.Map.Prefix[0] != location.Coordinates[0] || room2.Map.Prefix[1] != location.Coordinates[1])
		{
			throw new InvalidDataException("Inae routed scene changed before entry");
		}
		SpecialDungeonOwner actor = new SpecialDungeonOwner(c.Session.AccountId.Value, character);
		string text = $"inae-enter:{process}:{c.ConnectionId}:{++tick}";
		if ((object)runs.Execute(actor, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
		{
			RaidBattle.Participant[] array4 = entering;
			foreach (RaidBattle.Participant participant3 in array4)
			{
				if (!next.EnterInae(participant3.Character, location.Index, checked((int)room2.Map.MapId), Clock.GetUtcNow()))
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
			SetInaeRoom(participant2, room, Array.Empty<byte>());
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
			byte[] inaeCommittedAckBodyR1100 = BakalBattleCn115.CrossingAccepted();
			await PublishModernWireR1100Async(run, c, "r1100:inae-entry-committed", 2062, inaeCommittedAckBodyR1100, () => TrySend(c, 1, 2062, inaeCommittedAckBodyR1100, ct));
		}
		RaidBattle.Participant[] array2 = entering;
		RaidBattle.Participant[] array3 = array2;
		foreach (RaidBattle.Participant member2 in array3)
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
				byte[] inaeMoveReplayBodyR1100 = BakalBattleCn115.CrossingAccepted();
				await PublishModernWireR1100Async(run, c, $"r1100:inae-move-replay:{sequence}", opcode, inaeMoveReplayBodyR1100, () => TrySend(c, 1, opcode, inaeMoveReplayBodyR1100, ct));
			}
			state.Loaded = false;
			await adventure.SendRaidRoomAsync(participant, retry: true, ct);
			return;
		}
		if (!state.Loaded)
		{
			if (opcode == 2062)
			{
				log.Write(ProtocolLogLevel.Warn, "INAE", $"C2062 deferred/rejected while room loading run={battle.RunId} char={participant.Character} room={state.Room} target=({x},{y})", c.ConnectionId);
				await TrySend(c, 1, 2062, new byte[16], ct);
				return;
			}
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
				byte[] inaeSameRoomBodyR1100 = BakalBattleCn115.CrossingAccepted();
				await PublishModernWireR1100Async(run, c, $"r1100:inae-same-room:{sequence}", opcode, inaeSameRoomBodyR1100, () => TrySend(c, 1, opcode, inaeSameRoomBodyR1100, ct));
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
				if (num2 == 0)
				{
					tuple = (4, 1);
					break;
				}
				goto default;
			case 1:
				if (num2 == 0)
				{
					tuple = (1, 4);
					break;
				}
				goto default;
			case 0:
				if (num2 != -1)
				{
					if (num2 == 1)
					{
						tuple = (8, 2);
						break;
					}
					goto default;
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
			bool flag = currentRoom.WarpTargets.Any((int[] w) =>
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
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(owner, battle.RunId, key, identity, Clock.GetUtcNow(), (ModernRaidRun next) =>
		{
			bool flag2 = (reserved ? next.CompleteInaeMove(owner.Character, location.Index, (int)battle.Profile.Rooms[target].Map.MapId, Clock.GetUtcNow()) : next.EnterInae(owner.Character, location.Index, (int)battle.Profile.Rooms[target].Map.MapId, Clock.GetUtcNow()));
			return new ModernRaidRunStore.Transition(new byte[1] { flag2 ? ((byte)1) : ((byte)0) }, Array.Empty<SpecialDungeonEconomy>());
		});
		if ((object)specialDungeonCommitResult == null)
		{
			return;
		}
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
			byte[] inaeMovedBodyR1100 = BakalBattleCn115.CrossingAccepted();
			await PublishModernWireR1100Async(run, c, $"r1100:inae-moved:{sequence}", opcode, inaeMovedBodyR1100, () => TrySend(c, 1, opcode, inaeMovedBodyR1100, ct));
		}
		await adventure.SendRaidRoomAsync(participant, retry: true, ct);
		await Publish(run, ct);
	}

	private static void SetInaeRoom(RaidBattle.Participant participant, int target, byte[] placement)
	{
		QuestAdventureState state = participant.State;
		state.Room = target;
		state.Layer = -1;
		state.Loaded = false;
		QuestAdventureRoom currentRoom = state.CurrentRoom;
		int[] bakalStartArea = currentRoom.BakalStartArea;
		byte[] raidPlacement;
		if (placement.Length != 18)
		{
			raidPlacement = ((bakalStartArea.Length == 4) ? Placement(currentRoom, bakalStartArea[0], bakalStartArea[1], bakalStartArea[2], bakalStartArea[3]) : Array.Empty<byte>());
		}
		else
		{
			raidPlacement = placement.ToArray();
		}
		state.RaidPlacement = raidPlacement;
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
			if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
		await DeliverInaeCombatR64(battle.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && p.Connection.QuestAdventure == p.State && p.State.Loaded), (RaidBattle.Participant p) => adventure.LegionDeathAsync(p.Connection, actor, ct), "enemy death");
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
		KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle>[] array = rooms.Where((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> p) => p.Key.Run == id).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> pair = array[num];
			RaidBattle battle = pair.Value;
			if ((uint)(run.State - 1) > 1u)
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
					if ((object)runs.Execute(actor, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
			await DeliverInaeCombatR64(battle.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && p.State.Loaded && !p.Connection.Disconnected.IsCancellationRequested), (RaidBattle.Participant p) => adventure.SpawnRaidActorsAsync(p, ct), "actor spawn");
		}
		await RetryRooms(ct);
	}

	private async Task<bool> PublishInae(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		if (run.State == ModernRaidRun.RunState.Countdown)
		{
			return true;
		}
		if (!(await PublishInaeProgress(run, c, sent, ct)))
		{
			return false;
		}
		DateTimeOffset? deadline = run.Deadline;
		if (deadline.HasValue)
		{
			DateTimeOffset deadline2 = deadline.GetValueOrDefault();
			if (sent.InaeDeadline != deadline2)
			{
				byte[] inaeDeadlineBodyR720 = projection.LegacyClock(checked((byte)run.PhaseIndex), deadline2, Clock.GetUtcNow());
				if (!(await PublishModernWireR720Async(run, c, "r720:inae-deadline", 584, inaeDeadlineBodyR720, () => TrySend(c, 0, 584, inaeDeadlineBodyR720, ct))))
				{
					return false;
				}
				sent.InaeDeadline = deadline2;
			}
		}
		ModernRaidRun.PartyState partyState = run.Parties.Single();
		byte[] next = InaeCn115.EncodePhaseCoins(partyState.CoinsUsed, partyState.CoinsGranted);
		if (!(await Cn110InaeStateSnapshotDeliveryR89.PublishChangedAsync(sent.InaeCoins, next, (byte[] body) => PublishModernWireR720Async(run, c, "r720:inae-coins", 766, body, () => TrySend(c, 0, 766, body, ct)), (byte[] body) =>
		{
			sent.InaeCoins = body;
		})))
		{
			return false;
		}
		int floor = ((c.QuestAdventure?.Raid?.RunId == run.Id.ToString("N")) ? ((int)c.QuestAdventure.Profile.Id) : run.Phase.Locations.Select((PvfModernRaidCatalog.Location l) => l.DungeonIndex).First((int d) => run.RuntimePhase.DungeonStates.GetValueOrDefault(d) == "open" || run.IsFinalResult));
		byte[] next2 = InaeCn115.EncodeLocations(run.Phase.Locations.Where((PvfModernRaidCatalog.Location l) => l.DungeonIndex == floor).Select((PvfModernRaidCatalog.Location l) =>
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
			int state = ((valueOrDefault == "blocked") ? 2 : ((valueOrDefault == "cleared") ? 3 : (((object)inaeObject != null && inaeObject.Dead) ? 3 : ((l.Type == "RESTRICT LOCATION") ? 1 : 0))));
			PvfInaeCatalog.Group obj = (((object)inaeObject == null) ? null : run.InaeRules.GroupFor(inaeObject.Id));
			bool flag = (object)obj != null && obj.PenaltyGroups.Contains(run.RuntimePhase.Symbol("penalty group")) && (obj.OccupyPenalty || num2 == 0);
			return new InaeCn115.Location(l.Index, num, reservedObject, state, flag ? ((byte)1) : ((byte)0), num2);
		}).ToArray());
		if (!(await Cn110InaeStateSnapshotDeliveryR89.PublishChangedAsync(sent.InaeLocations, next2, (byte[] body) => PublishModernWireR720Async(run, c, "r720:inae-locations", 2753, body, () => TrySend(c, 0, 2753, body, ct)), (byte[] body) =>
		{
			sent.InaeLocations = body;
		})))
		{
			return false;
		}
		byte[] next3 = InaeCn115.EncodeObjects(run.RuntimePhase.InaeObjects.Values.Select((ModernRaidPhase.InaeObject o) =>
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
		if (!(await Cn110InaeStateSnapshotDeliveryR89.PublishChangedAsync(sent.InaeObjects, next3, (byte[] body) => PublishModernWireR720Async(run, c, "r720:inae-objects", 2754, body, () => TrySend(c, 0, 2754, body, ct)), (byte[] body) =>
		{
			sent.InaeObjects = body;
		})))
		{
			return false;
		}
		return true;
	}

	public Task<bool> HandleInaeLeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return HandleLeaveAsync(c, frame, ct);
	}

	private static bool IsFullySettledResult(ModernRaidRun run)
	{
		if (run.State != ModernRaidRun.RunState.Result)
		{
			return false;
		}
		if (run.HasAuction)
		{
			RaidAuction auction = run.Auction;
			if (auction == null || auction.State != RaidAuction.Stage.Complete)
			{
				return false;
			}
		}
		return run.Participants.All((long id) => run.Acknowledgements.Contains(id) || run.Members.Any((ModernRaidRun.Member m) => m.Character == id && m.Expired));
	}

	private bool TryDiscardStaleRun(SpecialDungeonOwner owner, string runId, ModernRaidRun? previous, long character, string reason, GameConnectionState c)
	{
		ModernRaidRun.Member member = previous?.Members.FirstOrDefault((ModernRaidRun.Member m) => m.Character == character);
		if (previous == null || member == null)
		{
			return false;
		}
		if (previous.Closed)
		{
			if (previous.State == ModernRaidRun.RunState.Complete)
			{
				ReportSeasonRaidClear(previous);
			}
			raids.ReleaseRun(runId);
			active.Remove(runId);
			ClearBakalCampDeliveries(runId);
			CleanupDiregieState(runId, clearPendingTown: true);
			log.Write(ProtocolLogLevel.Info, "RAID", $"Released already-closed raid [{reason} raid={previous.RaidId} run={runId} state={previous.State}]", c.ConnectionId);
			return true;
		}
		if (IsFullySettledResult(previous) && (previous.Acknowledgements.Contains(character) || !previous.Participants.Contains(character) || member.Expired))
		{
			try
			{
				string text = $"{reason}-finish:{process}:{c.ConnectionId}:{runId}";
				runs.Execute(owner, runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
				{
					next.FinishResultDelivery();
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				});
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Settled raid finish failed: " + ex.Message, c.ConnectionId);
			}
			ModernRaidRun modernRaidRun = runs.Find(owner, runId, Clock.GetUtcNow());
			if (modernRaidRun != null && modernRaidRun.Closed)
			{
				ReportSeasonRaidClear(modernRaidRun);
				raids.ReleaseRun(runId);
				active.Remove(runId);
				ClearBakalCampDeliveries(runId);
				CleanupDiregieState(runId, clearPendingTown: true);
				log.Write(ProtocolLogLevel.Info, "RAID", $"Closed settled post-auction raid [{reason} raid={previous.RaidId} run={runId}]", c.ConnectionId);
				return true;
			}
		}
		if (!member.Expired || previous.FrozenReward.Length != 0 || previous.Auction != null)
		{
			return false;
		}
		if (previous.ActiveMembers.Count > 0)
		{
			campDeliveries.Remove((runId, character));
			if (raids.FindRun(runId) != null)
			{
				raids.SynchronizeRun(previous);
			}
			log.Write(ProtocolLogLevel.Info, "RAID", $"Released expired member {character} from active raid [{reason} raid={previous.RaidId} run={runId} active={previous.ActiveMembers.Count}]", c.ConnectionId);
			return true;
		}
		try
		{
			string text2 = $"{reason}:{process}:{c.ConnectionId}:{runId}";
			runs.Execute(owner, runId, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (ModernRaidRun next) =>
			{
				if (next.ActiveMembers.Count > 0 || next.FrozenReward.Length != 0 || next.Auction != null)
				{
					throw new InvalidDataException("Stale raid still has active members or rewards");
				}
				next.Fail();
				if (!next.Closed && !next.CloseFailed())
				{
					throw new InvalidDataException("Stale raid could not be closed");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			});
		}
		catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException || ex2 is DbException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Stale raid close failed: " + ex2.Message, c.ConnectionId);
		}
		ModernRaidRun closedRun = runs.Find(owner, runId, Clock.GetUtcNow());
		if (closedRun == null || !closedRun.Closed)
		{
			return false;
		}
		raids.ReleaseRun(runId);
		active.Remove(runId);
		ClearBakalCampDeliveries(runId);
		CleanupDiregieState(runId, clearPendingTown: true);
		log.Write(ProtocolLogLevel.Warn, "RAID", $"Stale raid membership discarded [{reason} raid={previous.RaidId} run={runId} state={previous.State}]", c.ConnectionId);
		return true;
	}

	public async Task ReleasePreviousChannelAsync(GameConnectionState c, ushort sequence, byte[] identity, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot snapshot = raids.FindPreviousChannelMembership(c);
		if ((object)snapshot == null)
		{
			return;
		}
		string runId = snapshot.RunId;
		if (runId == null && Cn110CharacterBulk.InTown(c))
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					if (raids.PurgeStaleMembership(c, valueOrDefault, valueOrDefault2))
					{
						log.Write(ProtocolLogLevel.Info, "RAID", $"Purged stale previous-channel unpaid raid membership key={snapshot.Key} char={valueOrDefault2}", c.ConnectionId);
					}
					return;
				}
			}
		}
		DiregieSingleRunR1740 diregieRun;
		if (michaelaLobbies.TryGetValue(snapshot.Key, out Lobby31 value) && value.Id == runId && Cn110CharacterBulk.InTown(c))
		{
			if (!snapshot.Members.Any((Cn115RaidDirectory.Member m) => m.Character != c.Session.SelectedCharacterId && Current(m)))
			{
				EndMichaela(snapshot.Key, value);
				log.Write(ProtocolLogLevel.Info, "RAID", $"Released previous-channel Michaela lobby key={snapshot.Key} run={runId}", c.ConnectionId);
				return;
			}
			long? accountId = c.Session.AccountId;
			if (!accountId.HasValue)
			{
				return;
			}
			long valueOrDefault3 = accountId.GetValueOrDefault();
			accountId = c.Session.SelectedCharacterId;
			if (!accountId.HasValue)
			{
				return;
			}
			long valueOrDefault4 = accountId.GetValueOrDefault();
			SpecialDungeonOwner leavingOwner = new SpecialDungeonOwner(valueOrDefault3, valueOrDefault4);
			if (PartyRunStoreR1729 != null)
			{
				PartyRunSnapshotR1725 partyRunSnapshotR = PartyRunStoreR1729.PartySnapshotR1725(leavingOwner, value.Id);
				PartyRunMemberR1725 partyRunMemberR = partyRunSnapshotR?.Members.SingleOrDefault((PartyRunMemberR1725 m) => m.Owner == leavingOwner);
				if ((object)partyRunMemberR != null && partyRunMemberR.Active && !HasProtectedPartyProgressR1796(leavingOwner, partyRunSnapshotR.Content, value.Id, partyRunMemberR, out var _, out var _))
				{
					string text = (partyRunMemberR.Loaded ? "abandoned" : "cancelled");
					PartyRunStoreR1729.AcknowledgePartyMemberR1725(leavingOwner, value.Id, text, Encoding.UTF8.GetBytes($"michaela-prev-ch:{value.Id}:{valueOrDefault4}:{text}"), new byte[1] { 1 });
				}
			}
			raids.ReleaseStaleRunMember(value.Id, valueOrDefault3, valueOrDefault4);
		}
		else if (diregieSingleRunsR1740.TryGetValue(snapshot.Key, out diregieRun) && diregieRun.Id == runId && Cn110CharacterBulk.InTown(c))
		{
			if (snapshot.Members.Any((Cn115RaidDirectory.Member m) => m.Character != c.Session.SelectedCharacterId && Current(m)))
			{
				return;
			}
			bool hasProtected = false;
			if (PartyRunStoreR1729 != null)
			{
				long? accountId = c.Session.AccountId;
				if (accountId.HasValue)
				{
					long valueOrDefault5 = accountId.GetValueOrDefault();
					accountId = c.Session.SelectedCharacterId;
					if (accountId.HasValue)
					{
						long valueOrDefault6 = accountId.GetValueOrDefault();
						SpecialDungeonOwner actor = new SpecialDungeonOwner(valueOrDefault5, valueOrDefault6);
						PartyRunSnapshotR1725 snap = PartyRunStoreR1729.PartySnapshotR1725(actor, diregieRun.Id);
						if ((object)snap != null && !snap.Closed)
						{
							hasProtected = snap.Members.Any((PartyRunMemberR1725 m) => m.Active && HasProtectedPartyProgressR1796(m.Owner, snap.Content, diregieRun.Id, m, out var _, out var _));
							if (!hasProtected)
							{
								foreach (PartyRunMemberR1725 item in snap.Members.Where((PartyRunMemberR1725 m) => m.Active))
								{
									string text2 = (item.Loaded ? "abandoned" : "cancelled");
									PartyRunStoreR1729.AcknowledgePartyMemberR1725(item.Owner, diregieRun.Id, text2, Encoding.UTF8.GetBytes($"diregie-prev-ch:{diregieRun.Id}:{item.Owner.Character}:{text2}"), new byte[1] { 1 });
								}
							}
						}
					}
				}
			}
			if (hasProtected)
			{
				await RetainDiregieSingleR1762(c, snapshot, diregieRun, "prev-channel-retain", ct);
			}
			else
			{
				raids.ReleaseRun(diregieRun.Id);
				diregieSingleRunsR1740.Remove(snapshot.Key);
			}
			log.Write(ProtocolLogLevel.Info, "RAID", $"Released previous-channel Diregie staged run key={snapshot.Key} run={runId} retained={hasProtected}", c.ConnectionId);
		}
		else
		{
			if (runId == null || !catalog.Entries.ContainsKey(snapshot.Options.Raid) || !c.QuestTownId.HasValue || c.QuestAdventure != null || c.PendingReturnTownCharacterId.HasValue)
			{
				return;
			}
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			ModernRaidRun previous = runs.Find(owner, runId, Clock.GetUtcNow());
			if (!TryDiscardStaleRun(owner, runId, previous, owner.Character, "channel-create", c))
			{
				string withdrawalKey = $"channel-create:{process}:{c.ConnectionId}:{sequence}";
				if ((object)Cn110RaidPreviousChannelWithdrawalR113.Resolve(() => runs.Receipt(owner, runId, withdrawalKey, identity), () => runs.Execute(owner, runId, withdrawalKey, identity, Clock.GetUtcNow(), (ModernRaidRun next) =>
				{
					if (!next.WithdrawMember(owner.Character, Clock.GetUtcNow()))
					{
						throw new InvalidDataException("Earned raid result cannot be discarded by channel creation");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				})) == null)
				{
					throw new InvalidDataException("Previous raid departure conflicted");
				}
				ModernRaidRun modernRaidRun = runs.Find(owner, runId, Clock.GetUtcNow());
				if (modernRaidRun.Closed)
				{
					raids.ReleaseRun(runId);
					active.Remove(runId);
					ClearBakalCampDeliveries(runId);
					CleanupDiregieState(runId, clearPendingTown: true);
				}
				else
				{
					campDeliveries.Remove((runId, owner.Character));
					raids.SynchronizeRun(modernRaidRun);
					await Publish(modernRaidRun, ct);
				}
				log.Write(ProtocolLogLevel.Info, "RAID", "Previous channel membership withdrawn before C656", c.ConnectionId);
			}
		}
	}

	public async Task<bool> HandleLeaveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (await LeaveMichaela(c, frame, ct))
		{
			return true;
		}
		if (await LeaveDiregieSingleR1740(c, frame, ct))
		{
			return true;
		}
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
					bool flag = modernLeaves.TryGetValue(key, out Cn110ModernRaidLeaveDeliveryR80 value);
					Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
					if (!flag && ((object)snapshot == null || snapshot.RunId == null || !catalog.Entries.ContainsKey(snapshot.Options.Raid)))
					{
						return false;
					}
					try
					{
						byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 657, frame.Span.Slice(13), encrypt: false);
						if (RaidCommandCn115.ParseLeave(array) != actor || c.PendingReturnTownCharacterId.HasValue)
						{
							goto IL_0793;
						}
						QuestAdventureState questAdventure = c.QuestAdventure;
						if (questAdventure != null && (questAdventure.Raid?.RunId != snapshot?.RunId || adventure == null))
						{
							goto IL_0793;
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
							value.PrepareReplay();
						}
						else
						{
							string runId = snapshot.RunId;
							SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(account, actor);
							ModernRaidRun previous = runs.Find(specialDungeonOwner, runId, Clock.GetUtcNow());
							if (TryDiscardStaleRun(specialDungeonOwner, runId, previous, actor, "raid-leave", c))
							{
								return true;
							}
							if (snapshot.Options.Raid == 11)
							{
								OwnedMistRun(c, runId);
							}
							else if (snapshot.Options.Raid == 12)
							{
								OwnedNabelRun(c, runId);
							}
							else
							{
								OwnedRun(c, runId);
							}
							if ((object)runs.Execute(specialDungeonOwner, runId, $"raid-leave:{process}:{c.ConnectionId}:{key.Item3}", array, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
							ModernRaidRun modernRaidRun = runs.Find(specialDungeonOwner, runId, Clock.GetUtcNow());
							int? fusionResult = ((diregieWorlds.TryGetValue(runId, out DiregieWorldState value2) && value2.Fusion != null) ? new int?(checked((int)value2.Fusion.Result)) : ((int?)null));
							if (modernRaidRun.Closed)
							{
								raids.ReleaseRun(runId);
								active.Remove(runId);
								ClearBakalCampDeliveries(runId);
								CleanupDiregieState(runId, clearPendingTown: true);
								foreach ((string Run, byte Party) barrierKey in nabelLoadBarriers.Keys.Where(((string Run, byte Party) k) => k.Run == runId).ToArray())
								{
									nabelLoadBarriers.Remove(barrierKey);
								}
							}
							else
							{
								campDeliveries.Remove((runId, actor));
								raids.SynchronizeRun(modernRaidRun);
								diregieRooms.Remove(c.ConnectionId);
								ClearDiregieConnectionDeath(c.ConnectionId);
								diregieTownPending.Remove(c.ConnectionId);
							}
							RaidBattle battle = c.QuestAdventure?.Raid;
							if (battle != null)
							{
								RaidBattle.Participant participant = battle.Members.Single((RaidBattle.Participant m) => m.Account == account && m.Character == actor);
								roomReturns[(runId, actor)] = participant;
								battle.Roster.Remove(participant);
								if (snapshot.Options.Raid == 12)
								{
									if (battle.Members.Count <= 1)
									{
										nabelLoadBarriers.Remove((runId, battle.Party));
									}
									else if (nabelLoadBarriers.TryGetValue((runId, battle.Party), out NabelRoomLoadBarrier nabelBarrier) && nabelBarrier.Battle == battle)
									{
										nabelBarrier.Expected.Remove(c.ConnectionId);
										nabelBarrier.Loaded.Remove(c.ConnectionId);
									}
								}
								if (battle.Members.Count == 0)
								{
									(string, byte, int)[] array2 = rooms.Where((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> p) =>
									{
										KeyValuePair<(string, byte, int), RaidBattle> keyValuePair = p;
										return keyValuePair.Value == battle;
									}).Select((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> p) =>
									{
										KeyValuePair<(string, byte, int), RaidBattle> keyValuePair = p;
										return ((string Run, byte Party, int Dungeon))keyValuePair.Key;
									}).ToArray();
									foreach ((string, byte, int) key2 in array2)
									{
										rooms.Remove(key2);
									}
								}
							}
							value = new Cn110ModernRaidLeaveDeliveryR80(c, account, actor, array, snapshot.Key, snapshot.Options.Raid, runId)
							{
								FusionResult = fusionResult
							};
							modernLeaves.Add(key, value);
							if (!modernRaidRun.Closed)
							{
								await Publish(modernRaidRun, ct);
								if (snapshot.Options.Raid == 12 && battle != null)
								{
									await FlushNabelLoadingBarriersAsync(ct);
								}
							}
						}
						await RetryModernDepartures(ct);
						goto end_IL_0265;
						IL_0793:
						throw new InvalidDataException("Raid departure requires the owned member or room");
						end_IL_0265:;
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
		Cn110ModernRaidLeaveDeliveryR80[] array = pendingNpcLeaves.Values.ToArray();
		foreach (Cn110ModernRaidLeaveDeliveryR80 receipt in array)
		{
			await RetryNpcLeaveAsync(receipt, ct);
		}
		await RetryRooms(ct);
		KeyValuePair<(long Connection, long Character, ushort Sequence), Cn110ModernRaidLeaveDeliveryR80>[] array2 = modernLeaves.ToArray();
		for (int i = 0; i < array2.Length; i++)
		{
			KeyValuePair<(long, long, ushort), Cn110ModernRaidLeaveDeliveryR80> keyValuePair = array2[i];
			Cn110ModernRaidLeaveDeliveryR80 receipt2 = keyValuePair.Value;
			GameConnectionState c = receipt2.Connection;
			if (c.Disconnected.IsCancellationRequested || c.Session.AccountId != receipt2.Account || c.Session.SelectedCharacterId != receipt2.Character)
			{
				modernLeaves.Remove(keyValuePair.Key);
			}
			else
			{
				if (receipt2.Delivered)
				{
					continue;
				}
				Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
				if (((object)snapshot == null || snapshot.Key == receipt2.Raid) && c.QuestAdventure == null)
				{
					await receipt2.PublishAsync(() => TrySend(c, 0, 9, PartyCn115.EncodeDisband((ushort)receipt2.Raid, c.Cn115ServerNo, c.Cn115ChannelNo), ct), () => TrySend(c, 0, 578, RaidCommandCn115.Remove(receipt2.Raid), ct), () => TrySend(c, 1, 657, RaidCommandCn115.LeaveResponse(0), ct), (receipt2.RaidId > 0) ? ((Func<Task<bool>>)(() => SendRaidHudTeardownAsync(c, receipt2.RaidId, receipt2.RunId, ct, receipt2.FusionResult))) : null);
				}
			}
		}
	}

	private async Task<bool> PublishInaeProgress(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		int[] dungeons = run.Phase.Locations.Select((PvfModernRaidCatalog.Location l) => l.DungeonIndex).Distinct().ToArray();
		checked
		{
			byte[] next = LegacyRaidWorldCn115.EncodeBoard((byte)run.PhaseIndex, dungeons.Select((int d) => new LegacyRaidWorldCn115.DungeonState(d, (!(run.RuntimePhase.DungeonStates.GetValueOrDefault(d) == "open")) ? ((byte)1) : ((byte)0))).ToArray(), 0);
			if (!(await Cn110InaeStateSnapshotDeliveryR89.PublishChangedAsync(sent.InaeBoard, next, (byte[] body) => PublishModernWireR720Async(run, c, "r720:inae-board", 572, body, () => TrySend(c, 0, 572, body, ct)), (byte[] body) =>
			{
				sent.InaeBoard = body;
			})))
			{
				return false;
			}
			int[] array = dungeons;
			foreach (int dungeon in array)
			{
				ushort[] array2 = (from v in run.InaeVisits.Values.Where((ModernRaidRun.InaeVisit v) =>
					{
						PvfModernRaidCatalog.Location location = run.InaeLocation(v.Location);
						return (object)location != null && location.DungeonIndex == dungeon && run.ActiveMembers.Any((ModernRaidRun.Member m) => m.Character == v.Character);
					})
					select (ushort)v.Character).Order().ToArray();
				bool clear = array2.Length != 0 && (run.IsFinalResult || run.RuntimePhase.DungeonStates.GetValueOrDefault(dungeon) == "close");
				byte operation = unchecked((byte)((!clear) ? 1u : 4u));
				byte[] participantState = LegacyRaidWorldCn115.EncodeParticipants(new _003C_003Ez__ReadOnlySingleElementList<LegacyRaidWorldCn115.Party>(new LegacyRaidWorldCn115.Party(dungeon, operation, array2)));
				byte[] clearState = (clear ? LegacyRaidWorldCn115.EncodeDungeon((byte)run.PhaseIndex, new LegacyRaidWorldCn115.DungeonState(dungeon, 3)) : null);
				if (!clear)
				{
					sent.InaeProgress.Reset(dungeon);
				}
				bool flag;
				if (sent.InaeParticipants.TryGetValue(dungeon, out byte[] value) && ((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)participantState))
				{
					flag = clear;
					if (flag)
					{
						flag = !(await sent.InaeProgress.PublishClearAsync(dungeon, clearState, (byte[] body) => PublishModernWireR720Async(run, c, $"r720:inae-clear:{dungeon}", 573, body, () => TrySend(c, 0, 573, body, ct))));
					}
					if (flag)
					{
						return false;
					}
					continue;
				}
				byte[] participantWire = participantState;
				if (array2.Length == 0)
				{
					if (value == null)
					{
						continue;
					}
					participantWire = LegacyRaidWorldCn115.EncodeParticipants(new _003C_003Ez__ReadOnlySingleElementList<LegacyRaidWorldCn115.Party>(new LegacyRaidWorldCn115.Party(dungeon, 0, run.Members.Select((ModernRaidRun.Member m) => (ushort)m.Character).ToArray())));
				}
				if (!(await PublishModernWireR720Async(run, c, $"r720:inae-participants:{dungeon}", 571, participantWire, () => TrySend(c, 0, 571, participantWire, ct))))
				{
					return false;
				}
				sent.InaeParticipants[dungeon] = participantState;
				flag = clear;
				if (flag)
				{
					flag = !(await sent.InaeProgress.PublishClearAsync(dungeon, clearState, (byte[] body) => PublishModernWireR720Async(run, c, $"r720:inae-clear-changed:{dungeon}", 573, body, () => TrySend(c, 0, 573, body, ct))));
				}
				if (flag)
				{
					return false;
				}
			}
			return true;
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
		HydrateInaeMapVotesR178(run);
		(long, ushort, ushort) key = (c.ConnectionId, opcode, sequence);
		if (inaeVoteReceipts.TryGetValue(key, out (string, byte[]) value))
		{
			if (value.Item1 != id || !((ReadOnlySpan<byte>)value.Item2.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				throw new InvalidDataException("Inae ballot replay changed");
			}
			await ProcessInaeMapVotes(run, ct);
			byte[] ballotReplayBodyR1120 = new byte[1] { 1 };
			await PublishModernWireR1120Async(run, c, $"r1120:inae-ballot-replay:{opcode}:{sequence}", opcode, ballotReplayBodyR1120, () => TrySend(c, 1, opcode, ballotReplayBodyR1120, ct));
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
				if (inaeMapVotes.Any((InaeMapConsent v) =>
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
			if (!PersistInaeVoteStartR178(run, id, inaeMapConsent, actor))
			{
				throw new InvalidDataException("Inae map vote was not durably started");
			}
			inaeMapVotes.Add(inaeMapConsent);
		}
		else
		{
			bool flag = InaeCn115.ParseMapBallot(body);
			InaeMapConsent inaeMapConsent2 = inaeMapVotes.SingleOrDefault((InaeMapConsent v) =>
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
			bool? flag2 = inaeMapConsent2.Choices[actor.Seat];
			if (flag2.HasValue && flag2 == true != flag)
			{
				throw new InvalidDataException("Inae ballot cannot change");
			}
			if (!PersistInaeBallotR178(run, id, inaeMapConsent2, actor, flag))
			{
				throw new InvalidDataException("Inae map ballot was not durably recorded");
			}
			inaeMapConsent2.Choices[actor.Seat] = flag;
		}
		inaeVoteReceipts.Add(key, (id, body.ToArray()));
		await ProcessInaeMapVotes(run, ct);
		byte[] ballotBodyR1120 = new byte[1] { 1 };
		await PublishModernWireR1120Async(run, c, $"r1120:inae-ballot:{opcode}:{sequence}", opcode, ballotBodyR1120, () => TrySend(c, 1, opcode, ballotBodyR1120, ct));
	}

	private async Task ProcessInaeMapVotes(ModernRaidRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		HydrateInaeMapVotesR178(run);
		InaeMapConsent[] array = inaeMapVotes.Where((InaeMapConsent v) => v.Run == id).ToArray();
		InaeMapConsent[] array2 = array;
		foreach (InaeMapConsent vote in array2)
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
			foreach (KeyValuePair<byte, RaidBattle.Participant> item in vote.Members.Where((KeyValuePair<byte, RaidBattle.Participant> p) => OwnsInaeVoter(p.Value)))
			{
				item.Deconstruct(out key, out value);
				byte seat = key;
				RaidBattle.Participant peer = value;
				if (!vote.Opened.Contains(seat))
				{
					byte[] voteStartBodyR1120 = InaeCn115.EncodeMapVoteStart(vote.Request, vote.Choices.Keys.ToArray());
					if (!(await PublishModernWireR1120Async(run, peer.Connection, $"r1120:inae-vote-start:{vote.Key}:{seat}", 2618, voteStartBodyR1120, () => TrySend(peer.Connection, 0, 2618, voteStartBodyR1120, ct))))
					{
						continue;
					}
					vote.Opened.Add(seat);
				}
				bool flag = !vote.Published.TryGetValue(seat, out byte[] value3) || !((ReadOnlySpan<byte>)value3.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)choices);
				if (flag)
				{
					flag = await PublishModernWireR1120Async(run, peer.Connection, $"r1120:inae-vote-state:{vote.Key}:{seat}", 2619, choices, () => TrySend(peer.Connection, 0, 2619, choices, ct));
				}
				if (flag)
				{
					vote.Published[seat] = choices;
				}
			}
			moved = vote.Moved;
			if (!moved.HasValue && (run.State != ModernRaidRun.RunState.Fighting || vote.Choices.Values.All((bool? v) => v.HasValue)))
			{
				RaidBattle.Participant[] movers = vote.Members.Where((KeyValuePair<byte, RaidBattle.Participant> p) =>
				{
					Dictionary<byte, bool?> choices2 = vote.Choices;
					KeyValuePair<byte, RaidBattle.Participant> keyValuePair = p;
					return choices2[keyValuePair.Key] == true;
				}).Select((KeyValuePair<byte, RaidBattle.Participant> p) =>
				{
					KeyValuePair<byte, RaidBattle.Participant> keyValuePair = p;
					return keyValuePair.Value;
				}).ToArray();
				PvfModernRaidCatalog.Location location = run.InaeLocationAt(vote.Rule.Dungeon, vote.Request.X, vote.Request.Y);
				vote.Moved = false;
				if (run.State == ModernRaidRun.RunState.Fighting && movers.Length != 0 && (object)location != null)
				{
					SpecialDungeonOwner actor = new SpecialDungeonOwner(movers[0].Account, movers[0].Character);
					try
					{
						vote.Moved = (object)runs.Execute(actor, id, vote.Key, Encoding.UTF8.GetBytes(vote.Key), Clock.GetUtcNow(), (ModernRaidRun next) =>
						{
							if (!next.CompleteInaeMapVoteR178(vote.Key, run.PhaseIndex))
							{
								throw new InvalidDataException("Inae map vote generation changed during movement");
							}
							RaidBattle.Participant[] array4 = movers;
							foreach (RaidBattle.Participant participant2 in array4)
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
						RaidBattle.Participant[] array3 = movers;
						foreach (RaidBattle.Participant obj in array3)
						{
							int target = Array.FindIndex(obj.State.Profile.Rooms, (QuestAdventureRoom r) => r.Map.MapId == vote.Request.Map && r.Map.Prefix[0] == vote.Request.X && r.Map.Prefix[1] == vote.Request.Y);
							SetInaeRoom(obj, target, Array.Empty<byte>());
						}
					}
				}
				if (vote.Moved == false && run.InaeMapVotesR178.Any((ModernRaidRun.InaeMapVoteR178 saved) => saved.Key == vote.Key))
				{
					try
					{
						if (!CompleteInaeVoteWithoutMoveR178(run, id, vote))
						{
							RaidBattle.Participant fallbackActor = vote.Members.Values.OrderBy((RaidBattle.Participant member) => member.Seat).First();
							ModernRaidRun? refreshed = runs.Find(new SpecialDungeonOwner(fallbackActor.Account, fallbackActor.Character), id, Clock.GetUtcNow());
							if (refreshed != null && refreshed.InaeMapVotesR178.Any((ModernRaidRun.InaeMapVoteR178 saved) => saved.Key == vote.Key))
							{
								vote.Moved = null;
							}
						}
					}
					catch (InvalidDataException)
					{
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
				RaidBattle.Participant peer2 = value;
				if (!OwnsInaeVoter(peer2))
				{
					vote.Finished.Add(seat);
					continue;
				}
				bool flag2 = vote.Finished.Contains(seat);
				if (!flag2)
				{
					byte[] voteResultBodyR1120 = InaeCn115.EncodeMapVoteResult(vote.Request, moved2);
					flag2 = !(await PublishModernWireR1120Async(run, peer2.Connection, $"r1120:inae-vote-result:{vote.Key}:{seat}", 2620, voteResultBodyR1120, () => TrySend(peer2.Connection, 0, 2620, voteResultBodyR1120, ct)));
				}
				if (!flag2)
				{
					bool flag = moved2 && vote.Choices[seat] == true && peer2.Connection.QuestAdventure == peer2.State;
					if (flag)
					{
						flag = !(await TryDeliverInaeVoteRoomR65(peer2, ct));
					}
					if (!flag)
					{
						vote.Finished.Add(seat);
					}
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
		if (state == null)
		{
			return null;
		}
		if (state.MichaelaLobbyId != null)
		{
			Cn115RaidDirectory.Snapshot? mRoster = raids.Find(c);
			if (mRoster == null || !michaelaLobbies.TryGetValue(mRoster.Key, out var mLobby) || mLobby.Id != state.MichaelaLobbyId)
			{
				return null;
			}
			if (state.Profile.Id == mLobby.Home.Id)
			{
				return null;
			}
			if (!state.Loaded || state.Clear || state.Settled || state.DeferredLayerMove || (state.Life?.Dead ?? false))
			{
				throw new InvalidDataException("Michaela raid is not ready for item use");
			}
			if (PotionRules != null && PotionRules.Items.Contains(item) && !clientStatPotion)
			{
				// 1.1.0 Ch.1 #41: ordinary recovery potions are capped at 8 per combat; Michaela mode-specific potions bypass the cap.
				long actorId = c.Session.SelectedCharacterId ?? 0;
				int used = mLobby.MemberPotionUses.GetValueOrDefault(actorId);
				if (used >= 8)
				{
					throw new InvalidDataException("Michaela recovery potion limit (8) reached");
				}
				mLobby.MemberPotionUses[actorId] = used + 1;
				SaveMichaelaRuntimeCheckpoint(mLobby);
			}
			return null;
		}
		if (state.Raid == null)
		{
			return null;
		}
		Cn115LegacyRaidPreparation legacy = Legacy;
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

	private async Task<bool> PublishPotions(ModernRaidRun run, GameConnectionState c, bool force, CancellationToken ct)
	{
		if (PotionRules == null || run.State != ModernRaidRun.RunState.Fighting)
		{
			return true;
		}
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure == null || questAdventure.Raid == null || !questAdventure.Loaded || questAdventure.Raid.RunId != run.Id.ToString("N") || !run.Owns(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, c.ConnectionId))
		{
			return true;
		}
		(string, long) key = (questAdventure.Raid.RunId, c.ConnectionId);
		if (!delivery.TryGetValue(key, out Delivery sent))
		{
			delivery.Add(key, sent = new Delivery());
		}
		if (!catalog[run.RaidId].PotionLimit.HasValue)
		{
			bool flag = !run.IsNabel;
			if (!flag)
			{
				flag = await PublishDungeonPotions(run, c, questAdventure, sent, ct);
			}
			return flag;
		}
		if (force)
		{
			sent.Potions = null;
		}
		int remaining = run.RemainingPotions(c.Session.SelectedCharacterId.Value);
		bool fastWire = run.IsNabel || run.RaidId == 11;
		return await Cn110RaidPotionStateDeliveryR92.PublishRemainingAsync(sent.Potions, remaining, () =>
		{
			byte[] potionBodyR700 = RaidPotionCn115.EncodeRemaining(remaining);
			return fastWire
				? TrySend(c, 0, 2291, potionBodyR700, ct)
				: PublishModernWireR700Async(run, c, "potions", 2291, potionBodyR700, () => TrySend(c, 0, 2291, potionBodyR700, ct));
		}, (int value) =>
		{
			sent.Potions = value;
		});
	}

	private async Task<bool> PublishDungeonPotions(ModernRaidRun run, GameConnectionState c, QuestAdventureState state, Delivery sent, CancellationToken ct)
	{
		int valueOrDefault = PotionRules.Dungeons.GetValueOrDefault(checked((int)state.Profile.Id));
		string encounter = DungeonEncounter(state);
		if (valueOrDefault <= 0)
		{
			return true;
		}
		int value = run.DungeonPotionsRemaining(c.Session.SelectedCharacterId.Value, encounter, valueOrDefault);
		byte[] array = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(array, value);
		string next = $"{encounter}:{value}";
		bool fastWire = run.IsNabel || run.RaidId == 11;
		return await Cn110RaidPotionStateDeliveryR92.PublishEncounterAsync(sent.DungeonPotionEntry, next, () => fastWire
			? TrySend(c, 0, 1584, array, ct)
			: PublishModernWireR700Async(run, c, "dungeon-potion:" + encounter, 1584, array, () => TrySend(c, 0, 1584, array, ct)), (string dungeonPotionEntry) =>
		{
			sent.DungeonPotionEntry = dungeonPotionEntry;
		});
	}

	private string DungeonEncounter(QuestAdventureState state)
	{
		return process + ":" + state.RunId;
	}

	private ModernRaidRun OwnedScene(GameConnectionState c, QuestAdventureState state)
	{
		RaidBattle raidBattle = state.Raid ?? throw new InvalidDataException("Missing raid scene");
		ModernRaidRun modernRaidRun = ((raids.Find(c)?.Options.Raid == 12) ? OwnedNabelRun(c, raidBattle.RunId) : OwnedRun(c, raidBattle.RunId));
		if (modernRaidRun.State != ModernRaidRun.RunState.Fighting || c.QuestAdventure != state || !raidBattle.Members.Any((RaidBattle.Participant m) => m.Connection == c && m.State == state && m.Character == c.Session.SelectedCharacterId))
		{
			throw new InvalidDataException("Raid life belongs to another scene");
		}
		return modernRaidRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		Cn115LegacyRaidPreparation legacy = Legacy;
		if (legacy != null && legacy.Owns(c))
		{
			Legacy.RecordDeath(c, state, death);
			return;
		}
		OwnedScene(c, state);
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (death.Character != owner.Character)
		{
			throw new InvalidDataException("Raid death belongs to another member");
		}
		string key = $"death:{state.RunId}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, state.Raid.RunId, key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), (ModernRaidRun next) =>
		{
			if (!checked(next.RecordPartyDeath(owner.Character, (int)state.Profile.Id, (int)state.CurrentRoom.Map.MapId, Clock.GetUtcNow())))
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
		Cn115LegacyRaidPreparation legacy = Legacy;
		if (legacy != null && legacy.Owns(c))
		{
			return Legacy.UsesPreyBattleCoins(c, state);
		}
		return false;
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		Cn115LegacyRaidPreparation legacy = Legacy;
		if (legacy != null && legacy.Owns(c))
		{
			return Legacy.PrepareRevive(c, state, death);
		}
		QuestAdventureState payerState = c.QuestAdventure ?? state;
		OwnedScene(c, payerState);
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (death.Character != owner.Character)
		{
			if (payerState.Raid == null || state.Raid != payerState.Raid || state.Room != payerState.Room || !state.Raid.Members.Any((RaidBattle.Participant m) => m.State == state && m.Character == death.Character))
			{
				throw new InvalidDataException("Raid revive belongs to another scene");
			}
		}
		return runs.PrepareBattleUse(owner, state.Raid.RunId, Clock.GetUtcNow(), (ModernRaidRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && checked(next.RevivePartyMember(owner.Character, death.Character, (int)state.Profile.Id, (int)state.CurrentRoom.Map.MapId, Clock.GetUtcNow())));
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		if (Legacy?.Owns(c) ?? false)
		{
			await Legacy.NotifyLifeAsync(c, state, life, ct);
			return;
		}
		ModernRaidRun run = OwnedScene(c, c.QuestAdventure ?? state);
		string id = run.Id.ToString("N");
		bool fastWire = run.IsNabel || run.RaidId == 11;
		byte[] body = CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y);
		foreach (RaidBattle.Participant item in state.Raid.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && p.State.Loaded && p.Connection.QuestAdventure == p.State && run.Owns(p.Account, p.Character, p.Connection.ConnectionId)))
		{
			(string, long) key = (id, item.Connection.ConnectionId);
			if (!delivery.TryGetValue(key, out Delivery value))
			{
				delivery.Add(key, value = new Delivery());
			}
			value.Life.Enqueue(body);
			await value.Life.PublishPendingAsync((byte[] packet) => fastWire
				? TrySend(item.Connection, 0, 32, packet, ct)
				: PublishModernWireR760Async(run, item.Connection, $"r760:room-life:{life.Character}", 32, packet, () => TrySend(item.Connection, 0, 32, packet, ct)));
		}
		await Publish(run, ct);
	}

	public async Task NotifySpecialRaidLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		byte[] body = CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y);
		Cn115RaidDirectory.Snapshot roster = raids.Find(c);
		if (roster == null || state.MichaelaLobbyId == null)
		{
			await TrySend(c, 0, 32, body, ct);
			return;
		}
		bool sentAny = false;
		byte senderParty = EffectiveMichaelaParty(roster, c.Session.SelectedCharacterId ?? life.Character);
		Cn115RaidDirectory.Member[] members = roster.Members;
		foreach (Cn115RaidDirectory.Member member in members)
		{
			GameConnectionState connection = member.Connection;
			if (member.Current && !connection.StreamBroken && !connection.Disconnected.IsCancellationRequested)
			{
				QuestAdventureState questAdventure = connection.QuestAdventure;
				if ((connection == c || (questAdventure != null && questAdventure.Loaded && EffectiveMichaelaParty(roster, member.Character) == senderParty && questAdventure.Profile.Id == state.Profile.Id && questAdventure.Room == state.Room && questAdventure.MichaelaLobbyId == state.MichaelaLobbyId)) && await TrySend(connection, 0, 32, body, ct))
				{
					sentAny = true;
				}
			}
		}
		if (!sentAny)
		{
			await TrySend(c, 0, 32, body, ct);
		}
		if (!life.Dead && state.MichaelaLobbyId != null)
		{
			ConsumeMichaelaPhaseCoin(c, state);
		}
		if (!life.Dead || !michaelaLobbies.TryGetValue(roster.Key, out Lobby31 mchLobby) || !(roster.RunId == mchLobby.Id) || state.Profile.Id == mchLobby.Home.Id)
		{
			return;
		}
		mchLobby.MemberScores[life.Character] = mchLobby.MemberScores.GetValueOrDefault(life.Character) - 800000;
		checked
		{
			MichaelaWorldCn115.Score2950[] ranked = (from m in roster.Members
				orderby mchLobby.MemberScores.GetValueOrDefault(m.Character) descending, m.Seat
				select new MichaelaWorldCn115.Score2950((int)m.Character, mchLobby.MemberScores.GetValueOrDefault(m.Character))).ToArray();
			foreach (Cn115RaidDirectory.Member item in roster.Members.Where(Current))
			{
				GameConnectionState connection2 = item.Connection;
				long valueOrDefault = connection2.Session.SelectedCharacterId.GetValueOrDefault();
				byte[] body2 = MichaelaWorldCn115.EncodeRanking2951(new MichaelaWorldCn115.Score2950((int)valueOrDefault, mchLobby.MemberScores.GetValueOrDefault(valueOrDefault)), ranked);
				await TrySend(connection2, 0, 2951, body2, ct);
			}
		}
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
			ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			(long Connection, ushort Sequence) deliveryKey = (Connection: c.ConnectionId, Sequence: num);
			string key = $"map-order:{process}:{c.ConnectionId}:{num}";
			SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, character), text, key, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
			{
				if (!next.SetMapOrder(character, order))
				{
					throw new InvalidDataException("Raid map order is not owned or valid");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			});
			if (!mapOrderCommitsR112.TryGetValue(deliveryKey, out Cn110RaidMapOrderCommitDeliveryR112 committed))
			{
				if ((object)specialDungeonCommitResult == null)
				{
					return;
				}
				byte[] broadcast = (RaidMapOrders.Transient(run.RaidId, order) ? RaidMapOrderCn115.Encode(run.RaidId, order) : null);
				committed = new Cn110RaidMapOrderCommitDeliveryR112(array, specialDungeonCommitResult.Response, broadcast);
				mapOrderCommitsR112.Add(deliveryKey, committed);
			}
			else if (!committed.Matches(array))
			{
				throw new InvalidDataException("Raid map order replay differs");
			}
			await Publish(OwnedMapRun(c, text), ct);
			Dictionary<long, GameConnectionState> recipients = (from item in raids.Find(c).Members.Where(Current)
				where run.Owns(item.Account, item.Character, item.Connection.ConnectionId)
				select item).ToDictionary((Cn115RaidDirectory.Member item) => item.Connection.ConnectionId, (Cn115RaidDirectory.Member item) => item.Connection);
			ModernRaidRun committedRunR760 = OwnedMapRun(c, text);
			await committed.PublishAsync(recipients.Keys.ToArray(), (long connection, byte[] packet) => PublishModernWireR760Async(committedRunR760, recipients[connection], $"r760:map-order:{connection}", 1778, packet, () => TrySend(recipients[connection], 0, 1778, packet, ct)), (byte[] response) => PublishModernWireR760Async(committedRunR760, c, $"r760:map-response:{deliveryKey.Sequence}", 1635, response, () => TrySend(c, 1, 1635, response, ct)));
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
									string text = $"mist-control:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
									if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, text, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
									{
										if (!next.ReportMistControl(actor, change, Clock.GetUtcNow()))
										{
											throw new InvalidDataException("Mist control is outside current leader selection");
										}
										return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
									}) != null)
									{
										run = OwnedMistRun(c, id);
										byte[] mistControlBodyR1120 = MistRaidCn115.SymbolAccepted(change);
										await PublishModernWireR1120Async(run, c, "r1120:mist-control:" + text, 654, mistControlBodyR1120, () => TrySend(c, 1, 654, mistControlBodyR1120, ct));
										await Publish(run, ct);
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
									// Empty relay rooms are reached by a checked C2062 crossing, never a monster entry.
									if (c.QuestAdventure != null || run.IsMistRelayDungeon(num) || !run.CanEnterMistDungeon(actor, num, Clock.GetUtcNow()))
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
											(long, ushort, ushort) key = (c.ConnectionId, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
											if (battleRequests.TryGetValue(key, out (byte[], RaidBattle) value))
											{
												if (!((ReadOnlySpan<byte>)value.Item1.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array))
												{
													throw new InvalidDataException("Mist entry replay changed");
												}
												await DeliverMistEntriesR62(value.Item2.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && !p.EntrySent), ct);
												return true;
											}
											if (run.IsMistRelayDungeon(dungeon) || !run.CanEnterMistDungeon(actor, dungeon, Clock.GetUtcNow()))
											{
												throw new InvalidDataException("Mist party cannot enter this dungeon directly");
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
											int num3 = Math.Max(run.MistLastActor + 1, group.Max((Cn115RaidDirectory.Member m) => Math.Max(m.Connection.NextOrdinaryMonster, (int)m.Character + 1)));
											BakalBattleCn115.Monster wire = (flag2 ? null : mistSpawn(catalog[11], dungeon, num3));
											battle.IndependentRooms = run.Phase.Dungeons.Single((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon).Type == "fors";
											string key2 = $"mist-entry:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
											if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, key2, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
											{
												long[] array5 = group.Select((Cn115RaidDirectory.Member m) => m.Character).ToArray();
												if (!(((object)wire == null) ? next.EnterMistStaticBattle(actor, battle.Profile, Clock.GetUtcNow(), array5) : next.EnterMistBattle(actor, dungeon, wire, Clock.GetUtcNow(), array5)))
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
												Cn115RaidDirectory.Member[] array4 = group;
												for (int num4 = 0; num4 < array4.Length; num4 = unchecked(num4 + 1))
												{
													array4[num4].Connection.NextOrdinaryMonster = num3 + 1;
												}
											}
											rooms[(id, battle.Party, dungeon)] = battle;
											battleRequests.Add(key, (array.ToArray(), battle));
											Cn115QuestAdventure.BindRaid(battle, 0, Array.Empty<byte>());
											await DeliverMistEntriesR62(battle.Members, ct);
											Cn115RaidDirectory.Member[] array3 = group;
											foreach (Cn115RaidDirectory.Member member3 in array3)
											{
												mistMenus.Remove(member3.Connection.ConnectionId);
												member3.Connection.QuestDungeonMenu = false;
											}
											await Publish(OwnedMistRun(c, id), ct);
											return true;
										}
									}
								}
								if (opcode == 2192)
								{
									MistRaidCn115.Choice choice = MistRaidCn115.ParseChoice(array);
									string key3 = $"mist-choice:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
									if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, key3, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
									goto IL_3040;
								}
								RaidBattle scene = state.Raid;
								if (scene == null || scene.RunId != id || !scene.Members.Any((RaidBattle.Participant p) => p.Connection == c && p.State == state && p.Character == actor))
								{
									goto IL_3040;
								}
								RaidBattle.Participant member4 = scene.Members.Single((RaidBattle.Participant p) => p.Connection == c);
								if (opcode == 37 && array.Length == 16)
								{
									await adventure.LoadRaidAsync(member4, ct, !run.MistStaticBattles.Any((ModernRaidRun.MistStaticBattle b) => b.Dungeon == state.Profile.Id), spawnActors: false);
									return true;
								}
								ushort num5 = opcode;
								if (((num5 == 45 || num5 == 2070) ? 1 : 0) != 0)
								{
									await MoveMistRoom(c, run, member4, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
									return true;
								}
								switch (opcode)
								{
								case 72:
									if (array.Length == 16 && array[0] == 1 && array[1] == 2 && array[2] <= 1 && state.Loaded && member4.EntrySent && member4.RoomSent)
									{
										await RetreatMistRoom(c, raid, run, member4, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
									}
									return true;
								case 42:
									if (array.Length == 0)
									{
										await RetreatMistRoom(c, raid, run, member4, opcode, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array, ct);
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
										byte[] relayReadyBodyR1120 = Convert.FromHexString(state.Profile.LoadingAckHex);
										if (await PublishModernWireR1120Async(run, c, $"r1120:mist-relay-ready:{state.Profile.Id}:{state.RoomGeneration}", 2188, relayReadyBodyR1120, () => TrySend(c, 1, 2188, relayReadyBodyR1120, ct)))
										{
											member4.MistReady = true;
										}
										return true;
									}
									if (await ReadyMistStatics(c, run, member4, ct))
									{
										return true;
									}
									ModernRaidRun.MistActor target = run.MistActors.SingleOrDefault((ModernRaidRun.MistActor a) => a.Dungeon == state.Profile.Id) ?? throw new InvalidDataException("Mist ready has no frozen owned actor");
									if (!scene.Actors.Any((RaidBattle.Actor a) => a.Generation == target.Generation && a.Wire.Actor == target.Wire.Actor))
									{
										scene.Actors.Add(new RaidBattle.Actor(target.Dungeon, target.Generation, target.Type, 0, target.Wire)
										{
											Defeated = target.Defeated
										});
									}
									await adventure.SpawnRaidActorsAsync(member4, ct);
									bool initialMu = target.Type == "mu" && target.Dungeon == 100003667;
									if (initialMu || PvfMistRaidAdventure.IsInitialTerminus(target.Dungeon, target.Type))
									{
										if (run.RuntimePhase.Symbol("floor") != 3 || run.RuntimePhase.Symbol("mu dungeon phase") != 1 || target.Defeated)
										{
											throw new InvalidDataException("Mist ready is outside the initial form stage");
										}
										if (!member4.Spawned.Contains((state.RoomGeneration, target.Wire.Actor)))
										{
											throw new InvalidDataException("Mist ready precedes its admitted actor delivery");
										}
										string text2 = $"mist-{(initialMu ? "mu" : "terminus")}-ready:{target.Dungeon}:{target.Generation}";
										if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, text2, Encoding.UTF8.GetBytes(text2), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
										byte[] actorReadyBodyR1120 = Convert.FromHexString(state.Profile.LoadingAckHex);
										if (await PublishModernWireR1120Async(run, c, $"r1120:mist-actor-ready:{target.Dungeon}:{target.Generation}", 2188, actorReadyBodyR1120, () => TrySend(c, 1, 2188, actorReadyBodyR1120, ct)))
										{
											member4.MistReady = true;
											if (initialMu)
											{
												await Publish(OwnedMistRun(c, id), ct);
											}
										}
									}
									else
									{
										byte[] fieldReadyBodyR1120 = Convert.FromHexString(state.Profile.LoadingAckHex);
										if (await PublishModernWireR1120Async(run, c, $"r1120:mist-field-ready:{target.Dungeon}:{target.Generation}", 2188, fieldReadyBodyR1120, () => TrySend(c, 1, 2188, fieldReadyBodyR1120, ct)))
										{
											member4.MistReady = true;
										}
									}
									return true;
								}
								if (opcode == 39 && state.Loaded)
								{
									int num6 = array.Length;
									if (num6 >= 88 && num6 <= 512 && unchecked(array.Length % 8) == 0)
									{
										int instance = BinaryPrimitives.ReadUInt16LittleEndian(array);
										ModernRaidRun.MistStaticBattle statics = run.MistStaticBattles.SingleOrDefault((ModernRaidRun.MistStaticBattle b) => b.Dungeon == state.Profile.Id);
										if ((object)statics != null)
										{
											if (!member4.MistReady || !member4.RoomSent || !statics.Actors.Any((ModernRaidRun.MistStaticActor a) => a.Room == state.Room && a.Instance == instance) || !run.OwnsMistStaticRoom(actor, statics.Dungeon, state.Room, state.CurrentRoom.Map))
											{
												return true;
											}
											string text3 = $"mist-static-death:{statics.Dungeon}:{statics.Generation}";
											if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, text3, Encoding.UTF8.GetBytes(text3), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
										if ((object)target2 == null || !member4.Spawned.Contains((state.RoomGeneration, instance)))
										{
											return true;
										}
										string text4 = $"mist-death:{target2.Dungeon}:{target2.Generation}";
										if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, text4, Encoding.UTF8.GetBytes(text4), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
									if (flag && !member4.MistReady)
									{
										throw new InvalidDataException("Mist report precedes its owned loading acknowledgement");
									}
									if ((!member4.MistReady || !member4.RoomSent || !run.MistStaticBattles.Any((ModernRaidRun.MistStaticBattle b) => b.Dungeon == state.Profile.Id) || !run.OwnsMistStaticRoom(actor, (int)state.Profile.Id, state.Room, state.CurrentRoom.Map)) && ((object)mistActor == null || !member4.Spawned.Contains((state.RoomGeneration, mistActor.Wire.Actor))))
									{
										throw new InvalidDataException("Mist damage precedes delivery of its owned actor");
									}
									BakalBattleCn115.SymbolChange change2 = BakalBattleCn115.ParseSymbolChange(array);
									string text5 = $"mist-damage:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
									if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, text5, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
									{
										if (!next.ReportMistDamage(actor, (int)state.Profile.Id, change2, Clock.GetUtcNow()) && !next.ReportMistNeutralize(actor, (int)state.Profile.Id, change2, Clock.GetUtcNow()))
										{
											throw new InvalidDataException("Mist report differs from owned COS battle");
										}
										return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
									}) != null)
									{
										run = OwnedMistRun(c, id);
										byte[] mistDamageBodyR1120 = MistRaidCn115.SymbolAccepted(change2);
										await PublishModernWireR1120Async(run, c, "r1120:mist-damage:" + text5, 654, mistDamageBodyR1120, () => TrySend(c, 1, 654, mistDamageBodyR1120, ct));
										await Publish(run, ct);
									}
									return true;
								}
								switch (opcode)
								{
								case 2193:
								{
									MistRaidCn115.ParseSunMoonBuff(array);
									throw new InvalidDataException("No verified Sun/Moon selection is active for this scene");
								}
								case 2194:
								{
									int value4 = MistRaidCn115.ParseKeyPatternResult(array);
									int patternDungeon = checked((int)state.Profile.Id);
									ModernRaidRun.MistActor? patternTarget = run.MistActors.SingleOrDefault(a => a.Dungeon == patternDungeon);
									if (!state.Loaded || !member4.EntrySent || !member4.RoomSent || !member4.MistReady ||
										(patternTarget == null ? !run.OwnsMistStaticRoom(actor, patternDungeon, state.Room, state.CurrentRoom.Map)
											: patternTarget.Defeated || !member4.Spawned.Contains((state.RoomGeneration, patternTarget.Wire.Actor))))
									{
										throw new InvalidDataException("Mist pattern result precedes its owned ready scene");
									}
									string keyPatternReceipt = $"mist-key-pattern:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
									if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, keyPatternReceipt, array, Clock.GetUtcNow(), (ModernRaidRun next) =>
									{
										if (!next.ReportMistKeyPatternResult(actor, patternDungeon, value4, Clock.GetUtcNow()))
										{
											throw new InvalidDataException("Mist pattern result differs from its battle or HP lock");
										}
										return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
									}) == null)
									{
										throw new InvalidDataException("Mist pattern checkpoint conflict");
									}
									await TrySend(c, 1, 2194, new byte[1] { 1 }, ct);
									await Publish(OwnedMistRun(c, id), ct);
									return true;
								}
								default:
									log.Write(ProtocolLogLevel.Warn, "MIST-RAID", $"C{opcode} has no verified Mist transition", c.ConnectionId);
									break;
								}
								goto end_IL_0200;
								IL_3040:
								return true;
								end_IL_0200:;
							}
							catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
							{
								log.Write(ProtocolLogLevel.Warn, "MIST-RAID", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
								if (opcode == 2062)
								{
									await TrySend(c, 1, 2062, new byte[3] { 0, 1, 0 }, ct);
								}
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
		KeyValuePair<(string, byte, int), RaidBattle>[] array = rooms.Where((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> p) => p.Key.Run == id).ToArray();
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

	private async Task<bool> PublishMist(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		if (run.State == ModernRaidRun.RunState.Fighting)
		{
			int num = run.Parties.Sum((ModernRaidRun.PartyState p) => p.CoinsUsed);
			int num2 = run.Parties.Sum((ModernRaidRun.PartyState p) => p.CoinsGranted);
			int num3 = ((num > 255 || num2 > 255) ? Math.Min(num, num2) : 0);
			byte[] coins = InaeCn115.EncodePhaseCoins(Math.Min(255, num - num3), Math.Min(255, num2 - num3));
			(int PhaseIndex, int, byte, byte) current = (PhaseIndex: run.PhaseIndex, run.RuntimePhase.Symbol("floor"), coins[0], coins[1]);
			(int, int, byte, byte)? mistCoins = sent.MistCoins;
			(int, int, byte, byte) tuple = current;
			bool hasValue = mistCoins.HasValue;
			int num4;
			if (!hasValue)
			{
				num4 = 1;
			}
			else if (!hasValue)
			{
				num4 = 0;
			}
			else
			{
				(int, int, byte, byte) valueOrDefault = mistCoins.GetValueOrDefault();
				(int, int, byte, byte) tuple2 = tuple;
				num4 = ((valueOrDefault.Item1 != tuple2.Item1 || valueOrDefault.Item2 != tuple2.Item2 || valueOrDefault.Item3 != tuple2.Item3 || valueOrDefault.Item4 != tuple2.Item4) ? 1 : 0);
			}
			if (num4 != 0)
			{
				if (!(await TrySend(c, 0, 766, coins, ct)))
				{
					return false;
				}
				sent.MistCoins = current;
			}
		}
		Dictionary<long, ModernRaidRun.MistChoice> choices = run.MistChoices.Where((ModernRaidRun.MistChoice m) => m.Floor == run.RuntimePhase.Symbol("buff select floor")).ToDictionary((ModernRaidRun.MistChoice m) => m.Character);
		byte[] next = MistRaidCn115.EncodeChoices(((IEnumerable<ModernRaidRun.Member>)run.ActiveMembers).ToDictionary((Func<ModernRaidRun.Member, int>)((ModernRaidRun.Member m) => m.Seat), (Func<ModernRaidRun.Member, MistRaidCn115.Selection>)((ModernRaidRun.Member m) => new MistRaidCn115.Selection(checked((int)m.Character), choices.TryGetValue(m.Character, out ModernRaidRun.MistChoice value) ? value.First : ushort.MaxValue, choices.TryGetValue(m.Character, out value) ? value.Second : ushort.MaxValue))));
		return await Cn110MistStateSnapshotDeliveryR90.PublishChangedAsync(sent.MistChoices, next, (byte[] packet) => TrySend(c, 0, 2518, packet, ct), (byte[] packet) =>
		{
			sent.MistChoices = packet;
		});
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
				byte[] mistPulseStartBodyR760 = RaidWorldCn115.EncodeSymbols(new _003C_003Ez__ReadOnlySingleElementList<RaidWorldCn115.Symbol>(new RaidWorldCn115.Symbol(pulse.Symbol, 1)));
				if (!(await TrySend(c, 0, 570, mistPulseStartBodyR760, ct)))
				{
					return false;
				}
				sent.MistBeastPulseStarted = pulse.Serial;
			}
			byte[] mistPulseEndBodyR760 = RaidWorldCn115.EncodeSymbols(new _003C_003Ez__ReadOnlySingleElementList<RaidWorldCn115.Symbol>(new RaidWorldCn115.Symbol(pulse.Symbol, 0)));
			if (!(await TrySend(c, 0, 570, mistPulseEndBodyR760, ct)))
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
			flag = (uint)(run.State - 1) > 1u;
		}
		if (flag || (run.State == ModernRaidRun.RunState.Waiting && !run.Capture().PhaseStartedAt.HasValue))
		{
			return true;
		}
		checked
		{
			try
			{
				LegacyRaidWorldCn115.DungeonState[] dungeons = run.RuntimePhase.DungeonStates.OrderBy((KeyValuePair<int, string> p) => p.Key).Select((KeyValuePair<int, string> p) =>
				{
					int key = p.Key;
					string value = p.Value;
					byte state;
					if (!(value == "open"))
					{
						if (!(value == "hide"))
						{
							throw new InvalidDataException("Unverified Mist board state: " + p.Value);
						}
						state = 2;
					}
					else
					{
						state = 0;
					}
					return new LegacyRaidWorldCn115.DungeonState(key, state);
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
					bool flag2 = board.Phase != phase;
					board.Phase = phase;
					board.Current = current;
					board.Dungeons = dungeons.ToDictionary((LegacyRaidWorldCn115.DungeonState d) => d.Dungeon, (LegacyRaidWorldCn115.DungeonState d) => d.State);
					if (flag2)
					{
						sent.MistCoins = null;
						sent.MistChoices = Array.Empty<byte>();
						sent.MistMembers = Array.Empty<byte>();
						sent.MistDeadline = null;
						sent.MistBeastPulseSerial = run.MistBeastPulseSerial;
						sent.MistBeastPulseStarted = 0L;
						sent.MistWorldProjectionConfirmedR124 = false;
					}
					return true;
				}
				LegacyRaidWorldCn115.DungeonState[] array = dungeons;
				foreach (LegacyRaidWorldCn115.DungeonState dungeon in array)
				{
					byte b = board.Dungeons[dungeon.Dungeon];
					if (b != dungeon.State)
					{
						byte[] mistDungeonBodyR760 = LegacyRaidWorldCn115.EncodeDungeon(b, dungeon);
						if (!(await TrySend(c, 0, 573, mistDungeonBodyR760, ct)))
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
			await DeliverMistCrossingMembersR66(value.Item2.Members.Where((RaidBattle.Participant participant2) => participant2.Connection.QuestAdventure == participant2.State), ct);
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
						if (group.Any((Cn115RaidDirectory.Member m) =>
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
						Cn115RaidDirectory.Member[] array2 = array;
						foreach (Cn115RaidDirectory.Member member in array2)
						{
							adventure.ValidateLegacyRaidMember(member.Connection, questAdventureProfile);
						}
						int num3 = Math.Max(run.MistLastActor + 1, group.Max((Cn115RaidDirectory.Member m) => Math.Max(m.Connection.NextOrdinaryMonster, (int)m.Character + 1)));
						RaidBattle battle = adventure.PrepareRaid(group, questAdventureProfile, id, group[0].Party, Math.Max(num3, (int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1));
						battle.IndependentRooms = run.Phase.Dungeons.Single((PvfModernRaidCatalog.Dungeon d) => d.Index == target.Dungeon).Type == "fors";
						battle.ReturnSerial = run.Parties.Single((ModernRaidRun.PartyState partyState) => partyState.Party == battle.Party).ReturnSerial;
						BakalBattleCn115.Monster wire = (run.IsMistRelayDungeon(target.Dungeon) ? null : mistSpawn(catalog[11], target.Dungeon, num3));
						foreach (RaidBattle.Participant p2 in battle.Members)
						{
							RaidBattle.Participant participant = source.Members.Single((RaidBattle.Participant old) => old.Character == p2.Character && old.Account == p2.Account);
							p2.State.Life = participant.State.Life;
							p2.State.LifeRequests.UnionWith(participant.State.LifeRequests);
						}
						string key2 = $"mist-cross:{source.SceneId}:{process}:{c.ConnectionId}:{sequence}";
						if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, actor), id, key2, body, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
							for (int num4 = 0; num4 < array.Length; num4 = unchecked(num4 + 1))
							{
								array[num4].Connection.NextOrdinaryMonster = num3 + 1;
							}
						}
						(string, byte, int)[] array3 = rooms.Where((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> keyValuePair) =>
						{
							KeyValuePair<(string, byte, int), RaidBattle> keyValuePair2 = keyValuePair;
							if (keyValuePair2.Key.Item1 == id)
							{
								keyValuePair2 = keyValuePair;
								return keyValuePair2.Key.Item2 == battle.Party;
							}
							return false;
						}).Select((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> keyValuePair) =>
						{
							KeyValuePair<(string, byte, int), RaidBattle> keyValuePair2 = keyValuePair;
							return ((string Run, byte Party, int Dungeon))keyValuePair2.Key;
						}).ToArray();
						foreach ((string, byte, int) key3 in array3)
						{
							rooms.Remove(key3);
						}
						rooms[(id, battle.Party, target.Dungeon)] = battle;
						Cn115QuestAdventure.BindRaid(battle, num, Array.Empty<byte>());
						mistCrossings[(id, battle.Party)] = new MistCrossingDelivery(battle, target.ContinuationMask);
						mistCrossRequests.Add(key, (body.ToArray(), battle));
						await DeliverMistCrossingMembersR66(battle.Members, ct);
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
			ModernRaidRun run = OwnedMistRun(p.Connection, raid.RunId);
			byte[] crossingBodyR1120 = BakalBattleCn115.CrossingAccepted();
			if (!(await PublishModernWireR1120Async(run, p.Connection, $"r1120:mist-crossing:{p.Character}", 2062, crossingBodyR1120, () => TrySend(p.Connection, 1, 2062, crossingBodyR1120, ct))))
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
			raid.Actors.Add(new RaidBattle.Actor(target.Dungeon, target.Generation, target.Type, 0, target.Wire)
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
			flag = (uint)(timer.Kind - 42) > 1u;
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

	private async Task EnsureMistSquadPartiesAsync(ModernRaidRun run, Cn115RaidDirectory.Snapshot raid, CancellationToken ct)
	{
		if (run.RaidId != 11 || run.State != ModernRaidRun.RunState.Fighting || MistPartyWire == null || projection == null)
		{
			return;
		}
		string runId = run.Id.ToString("N");
		byte[] distinctParties = run.ActiveMembers
			.Where((ModernRaidRun.Member m) => m.Party > 0)
			.Select((ModernRaidRun.Member m) => m.Party)
			.Distinct()
			.OrderBy((byte p) => p)
			.ToArray();
		foreach (byte party in distinctParties)
		{
			Cn115RaidDirectory.Member[] group = (from m in (from m in run.ActiveMembers
					where m.Party == party
					orderby m.Seat
					select m).ToArray()
				select raid.Members.SingleOrDefault((Cn115RaidDirectory.Member r) => r.Account == m.Account && r.Character == m.Character) into r
				where r != null && Current(r) && run.Owns(r.Account, r.Character, r.Connection.ConnectionId)
				select r! with { Party = party }).ToArray();
			if (group.Length == 0 || group.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure != null || m.Connection.PendingReturnTownCharacterId.HasValue || !m.Connection.QuestTownId.HasValue))
			{
				continue;
			}
			if (group.All((Cn115RaidDirectory.Member m) => mistCombatPartyDeliveriesR84.TryGetValue((runId, m.Character, m.Connection.ConnectionId), out Cn110MistCombatPartyDeliveryR84? d) && d.HasDelivered))
			{
				continue;
			}
			PartyCn115.CreateRequest options = new PartyCn115.CreateRequest(0, 0, Encoding.ASCII.GetBytes($"Party : {party}"), checked((byte)catalog[11].PartyMemberMax), uint.MaxValue, 5, 0, 0, 0, 0, new byte[8] { 7, 7, 7, 7, 7, 7, 7, 7 }, 0u, 0u, 0, 0, 0u);
			try
			{
				if (await DeliverMistCombatPartyAsync(raid, run, runId, group, options, "r760:mist-party-auto", ct))
				{
					byte leaderSeat = ResolveRaidSquadLeaderSeat(group, run.Leader);
					log.Write(ProtocolLogLevel.Info, "MIST", $"Auto-pushed combat party N9+N11 raid={raid.Key} party={party} leaderSeat={leaderSeat} members={group.Length}", group[leaderSeat].Connection.ConnectionId);
				}
			}
			catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
			{
				log.Write(ProtocolLogLevel.Warn, "MIST", $"Auto combat party push retained for party={party}: {ex.Message}", group[0].Connection.ConnectionId);
			}
		}
	}

	private async Task<bool> DeliverMistCombatPartyAsync(Cn115RaidDirectory.Snapshot raid, ModernRaidRun modernRaidRun, string runId, Cn115RaidDirectory.Member[] group, PartyCn115.CreateRequest options2, string wireTagPrefix, CancellationToken ct)
	{
		byte leaderSeat = ResolveRaidSquadLeaderSeat(group, modernRaidRun.Leader);
		byte[] body = PartyCn115.EncodeRoster((ushort)raid.Key, raid.Server, raid.Channel, options2, group.Select((Cn115RaidDirectory.Member m, int seat) => checked(new PartyCn115.Member((byte)seat, (ushort)m.Character, Convert.FromHexString(MistPartyWire.MemberHex)))).ToArray(), leaderSeat, Convert.FromHexString(MistPartyWire.InfoHex), Convert.FromHexString(MistPartyWire.TailHex), default, 0, default);
		body = Cn110PartyRosterFatigue.FromMembers(body, 0, RosterFatigue, group.Select((Cn115RaidDirectory.Member m) => (Account: m.Account, Character: m.Character)));
		Dictionary<long, byte[][]> identities = group.ToDictionary((Cn115RaidDirectory.Member m) => m.Character, (Cn115RaidDirectory.Member member2) => (from m in @group
			where m.Character != member2.Character
			select projection.CombatPartyIdentity(member2.Connection, m)).ToArray());
		bool delivered = true;
		foreach (Cn115RaidDirectory.Member member in group)
		{
			GameConnectionState recipient = member.Connection;
			try
			{
				(string, long, long) key = (runId, member.Character, recipient.ConnectionId);
				if (!mistCombatPartyDeliveriesR84.TryGetValue(key, out Cn110MistCombatPartyDeliveryR84 value))
				{
					value = new Cn110MistCombatPartyDeliveryR84();
					mistCombatPartyDeliveriesR84.Add(key, value);
				}
				byte[][] nextIdentities = identities[member.Character];
				if (!(await value.PublishAsync(nextIdentities, body, (byte[] packet) => recipient.Sink.SendAsync(packet, "CN115 Mist combat party member identity", ct), async (byte[] packet) => await SendRaidPartyNetworkPreludeAsync(group, member, raid.Key, "MIST", ct, sendAppearances: false) && await PublishModernWireR760Async(modernRaidRun, recipient, $"{wireTagPrefix}:{member.Character}", 9, packet, () => TrySend(recipient, 0, 9, packet, ct)))))
				{
					delivered = false;
				}
			}
			catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
			{
				log.Write(ProtocolLogLevel.Warn, "MIST", "Combat party identity retained for retry: " + ex.Message, recipient.ConnectionId);
				delivered = false;
			}
		}
		return delivered;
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
								flag = (uint)modernRaidRun.State > 2u;
							}
							if (flag)
							{
								throw new InvalidDataException("Mist combat party requires its paid town roster");
							}
							ReadOnlySpan<byte> span = frame.Span;
							PartyCn115.CreateRequest options2 = PartyCn115.ParseCreate(Cn115PacketCipher.Transform(cn115KeyMaterial, 12, span.Slice(13), encrypt: false)) with
							{
								Capacity = checked((byte)catalog[11].PartyMemberMax)
							};
							Cn115RaidDirectory.Member[] group = OwnedParty(raid, modernRaidRun, c.Session.SelectedCharacterId.Value);
							if (!c.QuestTownId.HasValue || group.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure != null || m.Connection.PendingReturnTownCharacterId.HasValue || m.Connection.QuestTownId != c.QuestTownId || m.Connection.QuestTownArea != c.QuestTownArea || !raids.SameEntry(raid.Server, raid.Channel, m.Connection.Cn115ServerNo, m.Connection.Cn115ChannelNo)))
							{
								throw new InvalidDataException("Mist combat party is not in its owned camp");
							}
							bool delivered = await DeliverMistCombatPartyAsync(raid, modernRaidRun, runId, group, options2, "r760:mist-party-roster", ct);
							if (delivered)
							{
								byte[] mistPartyResponseR760 = new byte[1] { 1 };
								await PublishModernWireR760Async(modernRaidRun, c, "r760:mist-party-response", 12, mistPartyResponseR760, () => TrySend(c, 1, 12, mistPartyResponseR760, ct));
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
		if (run.RaidId != 11 || !run.IsFinalResult)
		{
			return;
		}
		await RetryRooms(ct);
		string id = run.Id.ToString("N");
		Cn115RaidDirectory.Snapshot raid;
		Cn110MistRaidSettlement.Report committedReward;
		sbyte phase2;
		byte[] report;
		byte[] state;
		checked
		{
			if (run.State == ModernRaidRun.RunState.Failed)
			{
				Cn115RaidDirectory.Snapshot failedRaid = raids.SynchronizeRun(run);
				sbyte phase = (sbyte)run.PhaseIndex;
				ModernRaidRun.Checkpoint checkpoint = run.Capture();
				uint elapsed = (uint)Math.Clamp((run.RuntimePhase.Now - (checkpoint.PhaseStartedAt ?? run.RuntimePhase.Now)).TotalSeconds, 0.0, 4294967295.0);
				byte[] failedReport = RaidResultCn115.Encode(success: false, phase, elapsed, 0, 0, 0);
				byte[] failedState = RaidCommandCn115.EncodeState(6, phase);
				foreach (Cn115RaidDirectory.Member item in failedRaid.Members.Where(Current))
				{
					GameConnectionState mc = item.Connection;
					if (mc.QuestAdventure == null && !roomReturns.ContainsKey((id, item.Character)))
					{
						await TrySend(mc, 0, 588, failedReport, ct);
						await TrySend(mc, 0, 574, failedState, ct);
						await TrySend(mc, 0, 488, Cn110RaidWave3.Notice("雾神攻坚战挑战失败，已返回准备频道。"), ct);
					}
				}
				if (!failedRaid.Members.Where(Current).All((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure == null && !roomReturns.ContainsKey((id, m.Character))))
				{
					return;
				}
				ModernRaidRun.Member member = run.Members.First();
				SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
				if (runs.Execute(actor, id, "mist-failed-close", new byte[1] { 1 }, Clock.GetUtcNow(), (ModernRaidRun next) =>
				{
					if (!next.CloseFailed())
					{
						throw new InvalidDataException("Mist failed close conflicted");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) != null)
				{
					Cn115RaidDirectory.Snapshot snapshot = raids.ReturnToRecruitment(run);
					active.Remove(id);
					CompleteModernExitStateR370(id);
					if (snapshot != null)
					{
						await DeliverRecruitmentRosterR88(snapshot, ct);
					}
				}
				return;
			}
			if (run.State == ModernRaidRun.RunState.Succeeded && Awards != null)
			{
				ModernRaidRun.Member member2 = run.Members.First();
				SpecialDungeonOwner actor2 = new SpecialDungeonOwner(member2.Account, member2.Character);
				if (Awards.Complete(actor2, id, Clock.GetUtcNow(), Random.Shared))
				{
					run = runs.Find(actor2, id, Clock.GetUtcNow());
				}
			}
			if (run.State == ModernRaidRun.RunState.Result && Auction != null && run.HasAuction)
			{
				run = AdvanceAuction(run);
			}
			raid = raids.SynchronizeRun(run);
			committedReward = Cn110RaidMemberRewardRecoveryR58.Read(runs, run, id);
			ModernRaidRun.Checkpoint checkpoint2 = run.Capture();
			phase2 = (sbyte)run.PhaseIndex;
			uint elapsed2 = (uint)Math.Clamp((run.RuntimePhase.Now - (checkpoint2.PhaseStartedAt ?? run.RuntimePhase.Now)).TotalSeconds, 0.0, 4294967295.0);
			report = projection.MistResult(phase2, elapsed2);
			state = RaidCommandCn115.EncodeState(3, phase2);
		}
		foreach (Cn115RaidDirectory.Member member3 in raid.Members.Where(Current))
		{
			GameConnectionState c = member3.Connection;
			if (c.QuestAdventure != null || roomReturns.ContainsKey((id, member3.Character)) || !run.Owns(member3.Account, member3.Character, c.ConnectionId) || !Cn110RaidMemberRewardRecoveryR58.Owns(committedReward, member3.Account, member3.Character))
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
			if (Cn110MistMemberResultAckR118.Confirmed(run, member3.Character))
			{
				sent.CardsTown = true;
				sent.Cards = true;
			}
			byte[] roster = RaidRosterCn115.EncodeFull(projection.Record(raid, 3, phase2));
			if (!((ReadOnlySpan<byte>)sent.Roster.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)roster))
			{
				if (!(await PublishModernWireR1140Async(run, c, "r1140:mist-result-roster", 578, roster, () => TrySend(c, 0, 578, roster, ct))))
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
						if (Auction == null || !run.HasAuction)
						{
							goto IL_11f0;
						}
						RaidAuction auction = run.Auction;
						if (auction != null)
						{
							if (sent.AuctionMembers)
							{
								goto IL_1107;
							}
							byte[] auctionMembersBodyR1140 = projection.AuctionMembers(run);
							if (await PublishModernWireR1140Async(run, c, "r1140:mist-auction-members", 2061, auctionMembersBodyR1140, () => TrySend(c, 0, 2061, auctionMembersBodyR1140, ct)))
							{
								sent.AuctionMembers = true;
								goto IL_1107;
							}
						}
						continue;
						IL_11f0:
						if (await sent.MistResult.PublishAsync(() => c.Session.AccountId == member3.Account && c.Session.SelectedCharacterId == member3.Character, () => projection.RewardInventory(c, ct), (PublishClearQuests == null) ? null : ((Func<Task>)(() => PublishClearQuests(c, member3.Account, member3.Character, ct))), (IOException ex3) =>
						{
							log.Write(ProtocolLogLevel.Warn, "MIST-RAID", "Committed reward notification pending: " + ex3.Message, c.ConnectionId);
						}))
						{
							if (sent.CardsTown)
							{
								goto IL_0d3b;
							}
							byte[] cardsTownBodyR1140 = RaidCommandCn115.EncodeState(4, phase2);
							if (await PublishModernWireR1140Async(run, c, "r1140:mist-cards-town", 574, cardsTownBodyR1140, () => TrySend(c, 0, 574, cardsTownBodyR1140, ct)))
							{
								sent.CardsTown = true;
								goto IL_0d3b;
							}
						}
						continue;
						IL_0d3b:
						byte[][] cards = projection.MistCards(Awards.Read(run), member3.Character);
						CardPublishR390 cardPublishR = await PublishResultCardsR390Async(run, id, member3.Account, member3.Character, c.ConnectionId, cards, sent.MistCardCursor, (byte[] body) => PublishModernWireR1160Async(run, c, "r1160:mist-result-card", 587, body, () => TrySend(c, 0, 587, body, ct)));
						run = cardPublishR.Run;
						sent.MistCardCursor = cardPublishR.Cursor;
						flag = cardPublishR.Complete;
						if (flag)
						{
							byte[] cardsDoneBodyR1140 = RaidCommandCn115.EncodeState(6, phase2);
							flag = await PublishModernWireR1140Async(run, c, "r1140:mist-cards-done", 574, cardsDoneBodyR1140, () => TrySend(c, 0, 574, cardsDoneBodyR1140, ct));
						}
						if (flag)
						{
							flag = await PublishModernRaidProgressR311Async(run, id, c, member3.Account, member3.Character, genericDungeonSpec: true, ct);
						}
						if (flag)
						{
							sent.Cards = true;
							run = Cn110MistMemberResultAckR118.Confirm(runs, run, id, member3.Account, member3.Character, process, c.ConnectionId, Clock.GetUtcNow());
						}
						goto IL_158f;
						IL_1107:
						if (sent.AuctionPreview)
						{
							goto IL_11f0;
						}
						byte[] auctionPreviewBodyR1140 = projection.MistAuctionPreview(auction);
						if (!(await PublishModernWireR1140Async(run, c, "r1140:mist-auction-preview", 2060, auctionPreviewBodyR1140, () => TrySend(c, 0, 2060, auctionPreviewBodyR1140, ct))))
						{
							continue;
						}
						sent.AuctionPreview = true;
						goto IL_11f0;
					}
					catch (IOException ex)
					{
						log.Write(ProtocolLogLevel.Warn, "MIST-RAID", "Committed cards retained: " + ex.Message, c.ConnectionId);
						goto IL_158f;
					}
					catch (OperationCanceledException ex2) when (Cn110ModernRaidSettlementDeliveryR73.IsDisconnectedRecipient(ex2, c, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "MIST-RAID", "Committed cards retained after member disconnect: " + ex2.Message, c.ConnectionId);
						goto IL_158f;
					}
					continue;
				}
				goto IL_158f;
			}
			ModernResultHeaderR490 modernResultHeaderR = await PublishModernResultHeaderR490Async(run, id, member3.Account, member3.Character, c.ConnectionId, report, state, (ushort opcode, byte[] body) => PublishModernWireR1160Async(run, c, $"r1160:mist-result-header:{opcode}", opcode, body, () => TrySend(c, 0, opcode, body, ct)));
			run = modernResultHeaderR.Run;
			if (modernResultHeaderR.Stage >= 1)
			{
				sent.Result = report;
			}
			if (modernResultHeaderR.Stage >= 2)
			{
				sent.State = state;
			}
			if (modernResultHeaderR.Complete)
			{
				sent = null;
			}
			continue;
			IL_158f:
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
				byte[] auctionStateBodyR1140 = RaidCommandCn115.EncodeState(7, phase2);
				flag = await PublishModernWireR1140Async(run, c, "r1140:mist-auction-state", 574, auctionStateBodyR1140, () => TrySend(c, 0, 574, auctionStateBodyR1140, ct));
			}
			if (flag)
			{
				sent.AuctionState = RaidAuction.Stage.Preview;
			}
			sent = null;
		}
		if (Auction != null && run.HasAuction && run.Auction != null)
		{
			await PublishAuction(run, ct);
		}
		await CompleteMistResultR336Async(run, id, ct);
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
			if (!modernRaidRun.IsFinalResult || !((ReadOnlySpan<byte>)sent.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)RaidCommandCn115.EncodeState(3, checked((sbyte)modernRaidRun.PhaseIndex))))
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
					byte[] mistMovieBodyR1140 = Array.Empty<byte>();
					flag = await PublishModernWireR1140Async(modernRaidRun, c, "r1140:mist-movie-skip", 586, mistMovieBodyR1140, () => TrySend(c, 0, 586, mistMovieBodyR1140, ct));
				}
				if (flag)
				{
					sent.MovieSkip = true;
				}
			}
			else
			{
				SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
				if ((object)runs.Execute(owner, runId, $"movie-finished:{owner.Character}", new byte[1] { 1 }, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
			if ((object)runs.Execute(new SpecialDungeonOwner(member.Account, member.Character), id, key, identity, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
			if (target >= 0 && target != state.Room && (object)runs.Execute(actor, id, key, body, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
		byte[] staticReadyBodyR1120 = Convert.FromHexString(state.Profile.LoadingAckHex);
		if (await PublishModernWireR1120Async(run, c, $"r1120:mist-static-ready:{state.Profile.Id}:{state.RoomGeneration}", 2188, staticReadyBodyR1120, () => TrySend(c, 1, 2188, staticReadyBodyR1120, ct)))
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
			flag = ((uint)(num - 15) > 1u && num != 46 && (uint)(num - 69) > 3u) || 1 == 0;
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
			bool shouldAdvance = modernRaidRun.State == ModernRaidRun.RunState.Fighting
				&& (opcode == 2305
					? Clock.GetUtcNow() >= modernRaidRun.RuntimePhase.Now.AddSeconds(1.0)
					: Clock.GetUtcNow() > modernRaidRun.RuntimePhase.Now);
			if (shouldAdvance)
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
				if (opcode == 2062)
				{
					await TrySend(c, 1, 2062, new byte[3] { 0, 1, 0 }, ct);
				}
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
			case 654:
			{
				BakalBattleCn115.SymbolChange change = BakalBattleCn115.ParseSymbolChange(body);
				string symKey = $"nabel-sym:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				bool applied = runs.Execute(owner, id, symKey, body, Clock.GetUtcNow(), (ModernRaidRun next) =>
				{
					if (!next.ReportNabelSymbol(owner.Character, change, Clock.GetUtcNow()))
					{
						throw new InvalidDataException($"Unsupported Nabel symbol {change.Id}");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) != null;
				if (applied)
				{
					await TrySend(c, 1, 654, MistRaidCn115.SymbolAccepted(change), ct);
					await Publish(OwnedNabelRun(c, id), ct);
				}
				break;
			}
			case 2304:
			{
				if (body.Length < 12)
				{
					throw new InvalidDataException("Truncated Nabel party command");
				}
				int cmdOp = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(0, 4));
				int cmdParty = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4, 4));
				int cmdLoc = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(8, 4));
				byte[] ack = new byte[21];
				ack[0] = 1;
				BinaryPrimitives.WriteInt32LittleEndian(ack.AsSpan(1), cmdOp);
				BinaryPrimitives.WriteInt32LittleEndian(ack.AsSpan(5), cmdParty);
				BinaryPrimitives.WriteInt32LittleEndian(ack.AsSpan(9), cmdLoc);
				await TrySend(c, 1, 2304, ack, ct);
				break;
			}
			case 2062:
				if (scene)
				{
					await CrossNabel(c, raid, modernRaidRun, frame, body, ct);
				}
				else
				{
					await TrySend(c, 1, 2062, new byte[3] { 0, 1, 0 }, ct);
				}
				break;
			case 2305:
				if (scene)
				{
					await ReportNabelDamage(c, modernRaidRun, RaidObjectDamageCn115.ParseDamage(body), ct);
				}
				break;
			case 2309:
			{
				int num3 = NabelCn115.ParseUseBuff(body);
				long value = c.Session.SelectedCharacterId.Value;
				byte buffParty = modernRaidRun.NabelParty(value)?.Party ?? 0;
				bool buffUsed = false;
				if (buffParty >= 1 && buffParty <= 3 && num3 >= 0 && num3 < PvfNabelCatalog.BuffOrder.Length)
				{
					string buffType = PvfNabelCatalog.BuffOrder[num3];
					SpecialDungeonOwner actor = new SpecialDungeonOwner(c.Session.AccountId.Value, value);
					string key = $"nabel-buff:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}:{num3}";
					SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(actor, id, key, body, Clock.GetUtcNow(), (ModernRaidRun next) =>
					{
						if (!next.RuntimePhase.UseNabelBuff(buffParty, buffType))
						{
							throw new InvalidDataException("Nabel raid skill unavailable");
						}
						return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					});
					buffUsed = specialDungeonCommitResult != null;
				}
				byte[] useBuffBodyR1120 = NabelCn115.UseBuffResult(buffUsed, (ushort)(buffUsed ? checked((ushort)num3) : 0));
				await TrySend(c, 1, 2309, useBuffBodyR1120, ct);
				if (buffUsed)
				{
					await Publish(OwnedNabelRun(c, id), ct);
				}
				break;
			}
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
				if (scene && body.Length >= 3 && body[0] == 1 && body[1] == 2 && body[2] <= 1 && ((ReadOnlySpan<byte>)body.AsSpan(3)).IndexOfAnyExcept((byte)0) < 0)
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
				else
				{
					await TrySend(c, 1, 2070, new byte[3] { 0, 1, 0 }, ct);
				}
				break;
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "NABEL", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
			if (opcode == 2062)
			{
				await TrySend(c, 1, 2062, new byte[3] { 0, 1, 0 }, ct);
			}
			else if (opcode == 2070)
			{
				await TrySend(c, 1, 2070, new byte[3] { 0, 1, 0 }, ct);
			}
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
		DateTimeOffset? dateTimeOffset = run.NabelParty(value)?.RecoveryUntil;
		if (dateTimeOffset.HasValue)
		{
			DateTimeOffset valueOrDefault = dateTimeOffset.GetValueOrDefault();
			if (valueOrDefault > Clock.GetUtcNow())
			{
				int num = (int)Math.Ceiling((valueOrDefault - Clock.GetUtcNow()).TotalSeconds);
				byte[] retreatBodyR1120 = Cn110RaidWave3.RetreatNotice(Math.Max(1, num));
				await TrySend(c, 0, 488, retreatBodyR1120, ct);
				return;
			}
		}
		Cn115RaidDirectory.Member[] array = OwnedParty(raid, run, value);
		uint? questTownId = c.QuestTownId;
		int num2;
		int num3;
		if (questTownId.HasValue)
		{
			uint town = questTownId.GetValueOrDefault();
			if (!array.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure != null || m.Connection.QuestTownId != town || m.Connection.QuestTownArea != c.QuestTownArea || m.Connection.PendingReturnTownCharacterId.HasValue))
			{
				ModernRaidRun.PartyState partyState = run.NabelParty(value) ?? throw new InvalidDataException("No Artificial God party");
				(string, byte) partyKey = (run.Id.ToString("N"), partyState.Party);
				if (!nabelParties.Contains(partyKey))
				{
					await SendNabelParty(raid, run, array, ct);
				}
				ModernRaidPhase phase = run.RuntimePhase;
				int? location;
				if (dungeon == NabelHomeDungeon(run))
				{
					location = partyState.Location;
					if (location.HasValue)
					{
						int valueOrDefault2 = location.GetValueOrDefault();
						PvfModernRaidCatalog.Location location2 = run.NabelLocation(valueOrDefault2);
						if ((object)location2 != null && location2.DungeonIndex == dungeon)
						{
							num2 = valueOrDefault2;
							goto IL_0449;
						}
					}
					num2 = 90;
					goto IL_0449;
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
					int valueOrDefault3 = location.GetValueOrDefault();
					if (array2.Contains(valueOrDefault3))
					{
						num3 = valueOrDefault3;
						goto IL_03c6;
					}
				}
				num3 = array2.FirstOrDefault((int l) => !phase.NabelObjects.Values.Any((ModernRaidPhase.NabelObject o) => o.Placed && !o.Dead && o.Location == l), array2[0]);
				goto IL_03c6;
			}
		}
		throw new InvalidDataException("Artificial God party is not in its town camp");
		IL_03c6:
		int location3 = num3;
		goto IL_0440;
		IL_0449:
		location3 = num2;
		goto IL_0440;
		IL_0440:
		await EnterNabelLocation(c, array, run, location3, null, NabelEntry.Requested, null, ct);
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
			await DeliverNabelEntriesR63(previous.Scene.Members.Where((RaidBattle.Participant p) => p.Connection.QuestAdventure == p.State && !p.EntrySent), (RaidBattle.Participant p) => adventure.EnterNabelRaidAsync(p, fromTown: false, ct), "crossing replay");
			return;
		}
		long value = c.Session.SelectedCharacterId.Value;
		Cn115RaidDirectory.Member[] array = OwnedParty(raid, run, value);
		RaidBattle source = c.QuestAdventure.Raid;
		if (!c.QuestAdventure.Loaded || array.Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != source))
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
			await CommitNabelRoom(c, group, run, questAdventureProfile, num, spawn, entry, wire, receipt, (ModernRaidRun next) =>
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
		await CommitNabelRoom(c, group, run, questAdventureProfile, num, spawn, NabelEntry.Crossed, wire, receipt, (ModernRaidRun next) =>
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
		int[] array = spawn;
		if (array == null)
		{
			int[] bakalStartArea = questAdventureRoom.BakalStartArea;
			array = ((bakalStartArea != null && bakalStartArea.Length == 4) ? bakalStartArea : new int[4]);
		}
		int[] array2 = array;
		byte[] placement = Placement(questAdventureRoom, array2[0], array2[1], array2[2], array2[3]);
		byte party = run.NabelParty(value).Party;
		checked
		{
			RaidBattle battle = adventure.PrepareRaid(group, profile, id, party, (int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1);
			foreach (RaidBattle.Participant member in battle.Members)
			{
				member.State.Life = member.Connection.QuestAdventure?.Life;
			}
			SpecialDungeonOwner actor = new SpecialDungeonOwner(c.Session.AccountId.Value, value);
			if (wire.HasValue)
			{
				receipt = Cn110NabelRoomCommitRecoveryR116.WireReceipt(process, wire.Value.Key);
			}
			byte[] commitIdentity = wire?.Body ?? Encoding.UTF8.GetBytes(receipt);
			if ((object)Cn110NabelRoomCommitRecoveryR116.Resolve(() => runs.Receipt(actor, id, receipt, commitIdentity), () => runs.Execute(actor, id, receipt, commitIdentity, Clock.GetUtcNow(), (ModernRaidRun next) =>
			{
				mutate(next);
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			})) == null)
			{
				throw new InvalidDataException("Artificial God move checkpoint conflict");
			}
			battle.ReturnSerial = runs.Find(actor, id, Clock.GetUtcNow()).NabelParty(value).NabelMoveSerial;
			(string, byte, int)[] array3 = rooms.Keys.Where(((string Run, byte Party, int Dungeon) k) => k.Run == id && k.Party == party).ToArray();
			foreach ((string, byte, int) key in array3)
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
			ArmNabelLoadBarrier(battle, target);
			await Publish(OwnedNabelRun(c, id), ct);
			await DeliverNabelEntriesR63(battle.Members, (RaidBattle.Participant p) => adventure.EnterNabelRaidAsync(p, fromTown: entry != NabelEntry.Crossed, ct), "room");
		}
	}

	private void ArmNabelLoadBarrier(RaidBattle battle, int room)
	{
		(string RunId, byte Party) key = (battle.RunId, battle.Party);
		if (battle.Members.Count <= 1)
		{
			nabelLoadBarriers.Remove(key);
			return;
		}
		NabelRoomLoadBarrier barrier = new NabelRoomLoadBarrier
		{
			Battle = battle,
			Room = room,
			StartedAt = Clock.GetUtcNow()
		};
		foreach (RaidBattle.Participant member in battle.Members)
		{
			if (!member.Connection.StreamBroken && !member.Connection.Disconnected.IsCancellationRequested)
			{
				barrier.Expected[member.Connection.ConnectionId] = member;
			}
		}
		if (barrier.Expected.Count > 1)
		{
			nabelLoadBarriers[key] = barrier;
		}
		else
		{
			nabelLoadBarriers.Remove(key);
		}
	}

	private bool IsNabelBarrierReady(NabelRoomLoadBarrier barrier, DateTimeOffset now)
	{
		if (barrier.Released || barrier.Loaded.Count == 0)
		{
			return false;
		}
		if (NabelLoadBarrierTimeout > TimeSpan.Zero && now >= barrier.StartedAt + NabelLoadBarrierTimeout)
		{
			return true;
		}
		int aliveExpected = 0;
		foreach (KeyValuePair<long, RaidBattle.Participant> kv in barrier.Expected)
		{
			RaidBattle.Participant p = kv.Value;
			if (p.Connection.StreamBroken || p.Connection.Disconnected.IsCancellationRequested || p.Connection.QuestAdventure != p.State || p.State.Room != barrier.Room)
			{
				continue;
			}
			aliveExpected++;
			if (!barrier.Loaded.Contains(kv.Key))
			{
				return false;
			}
		}
		return aliveExpected > 0;
	}

	private async Task ReleaseNabelBarrierAsync(NabelRoomLoadBarrier barrier, ModernRaidRun? run, string reason, CancellationToken ct)
	{
		if (barrier.Released)
		{
			return;
		}
		barrier.Released = true;
		int released = 0;
		foreach (long connId in barrier.Loaded.ToArray())
		{
			if (!barrier.Expected.TryGetValue(connId, out RaidBattle.Participant? participant))
			{
				continue;
			}
			GameConnectionState mc = participant.Connection;
			if (mc.StreamBroken || mc.Disconnected.IsCancellationRequested || mc.QuestAdventure != participant.State || participant.State.Room != barrier.Room)
			{
				continue;
			}
			ModernRaidRun? effectiveRun = run;
			if (effectiveRun == null && mc.Session.AccountId.HasValue && mc.Session.SelectedCharacterId.HasValue)
			{
				effectiveRun = runs.Find(new SpecialDungeonOwner(mc.Session.AccountId.Value, mc.Session.SelectedCharacterId.Value), barrier.Battle.RunId, Clock.GetUtcNow());
			}
			await FinishNabelParticipantLoadAsync(participant, effectiveRun, ct);
			released++;
		}
		log.Write(ProtocolLogLevel.Info, "NABEL", $"Nabel C37 barrier released run={barrier.Battle.RunId} party={barrier.Battle.Party} reason={reason} released={released}/{barrier.Expected.Count}");
	}

	private async Task FlushNabelLoadingBarriersAsync(CancellationToken ct)
	{
		if (nabelLoadBarriers.Count == 0)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		foreach (KeyValuePair<(string Run, byte Party), NabelRoomLoadBarrier> kv in nabelLoadBarriers.ToArray())
		{
			NabelRoomLoadBarrier barrier = kv.Value;
			if (barrier.Released)
			{
				if (now >= barrier.StartedAt.AddMinutes(2.0))
				{
					nabelLoadBarriers.Remove(kv.Key);
				}
				continue;
			}
			if (barrier.Loaded.Count == 0)
			{
				if (NabelLoadBarrierTimeout > TimeSpan.Zero && now >= barrier.StartedAt + NabelLoadBarrierTimeout + TimeSpan.FromSeconds(15.0))
				{
					nabelLoadBarriers.Remove(kv.Key);
				}
				continue;
			}
			if (IsNabelBarrierReady(barrier, now))
			{
				bool timedOut = NabelLoadBarrierTimeout > TimeSpan.Zero && now >= barrier.StartedAt + NabelLoadBarrierTimeout;
				await ReleaseNabelBarrierAsync(barrier, null, timedOut ? "timeout" : "peer-disconnected", ct);
			}
		}
	}

	private async Task FinishNabelParticipantLoadAsync(RaidBattle.Participant participant, ModernRaidRun? run, CancellationToken ct)
	{
		GameConnectionState c = participant.Connection;
		QuestAdventureState state = participant.State;
		RaidBattle battle = state.Raid;
		await adventure.FinishRaidLoadingAsync(participant, ct);
		await NotifyPotionsAsync(c, ct);
		if (run == null)
		{
			return;
		}
		(string, long) key = (run.Id.ToString("N"), c.ConnectionId);
		if (!delivery.TryGetValue(key, out Delivery value))
		{
			value = new Delivery();
			delivery.Add(key, value);
		}
		byte[][] next = battle.Members.Where((RaidBattle.Participant p) => p.State.Room == state.Room && (object)p.State.Life != null).Select((RaidBattle.Participant item) =>
		{
			DungeonCharacterLife life = item.State.Life;
			return CharacterLifeCn115.State(checked((ushort)item.Character), !life.Dead, life.X, life.Y);
		}).ToArray();
		value.NabelLife.Begin(next);
		if (await value.NabelLife.PublishPendingAsync((byte[] body) => TrySend(c, 0, 32, body, ct)))
		{
			await PublishNabel(run, c, value, ct);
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
		await adventure.AcknowledgeRaidLoadingAsync(participant, ct);
		(string RunId, byte Party) barrierKey = (battle.RunId, battle.Party);
		if (battle.Members.Count > 1 && nabelLoadBarriers.TryGetValue(barrierKey, out NabelRoomLoadBarrier? barrier) && barrier.Battle == battle && barrier.Room == state.Room)
		{
			barrier.Expected[c.ConnectionId] = participant;
			barrier.Loaded.Add(c.ConnectionId);
			if (barrier.Released)
			{
				await FinishNabelParticipantLoadAsync(participant, run, ct);
				return;
			}
			if (IsNabelBarrierReady(barrier, Clock.GetUtcNow()))
			{
				await ReleaseNabelBarrierAsync(barrier, run, "all-loaded", ct);
			}
			else
			{
				log.Write(ProtocolLogLevel.Info, "NABEL", $"Nabel C37 waiting party={battle.Party} loaded={barrier.Loaded.Count}/{barrier.Expected.Count}", c.ConnectionId);
			}
			return;
		}
		await FinishNabelParticipantLoadAsync(participant, run, ct);
	}

	private async Task MoveNabel(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, int x, int y, byte[] placement, bool nativeAuto, CancellationToken ct, bool scripted = false)
	{
		QuestAdventureState questAdventure = c.QuestAdventure;
		RaidBattle battle = questAdventure.Raid;
		if (nativeAuto || !questAdventure.Loaded || OwnedParty(raid, run, c.Session.SelectedCharacterId.Value).Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != battle))
		{
			if (scripted)
			{
				await TrySend(c, 1, 2070, new byte[3] { 0, 1, 0 }, ct);
			}
			return;
		}
		int num = Array.FindIndex(battle.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
		if (num < 0 || num == questAdventure.Room)
		{
			if (scripted)
			{
				await TrySend(c, 1, 2070, new byte[3] { 0, 1, 0 }, ct);
			}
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
				if (num3 == 0)
				{
					tuple = (4, 1);
					break;
				}
				goto default;
			case 1:
				if (num3 == 0)
				{
					tuple = (1, 4);
					break;
				}
				goto default;
			case 0:
				if (num3 != -1)
				{
					if (num3 == 1)
					{
						tuple = (8, 2);
						break;
					}
					goto default;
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
			bool flag = currentRoom.WarpTargets.Any((int[] w) =>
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
		long nabelActor = c.Session.SelectedCharacterId.Value;
		int? location = run.NabelLocationAt(checked((int)battle.Profile.Id), x, y);
		if (location.HasValue && run.NabelParty(nabelActor)?.NabelBattle == null)
		{
			string text = $"nabel-room:{process}:{c.ConnectionId}:{questAdventure.RoomGeneration}:{num}";
			if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, nabelActor), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
			{
				if (!next.PlaceNabelParty(nabelActor, location.Value, Clock.GetUtcNow()))
				{
					throw new InvalidDataException($"Artificial God location {location} is locked");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				if (scripted)
				{
					await TrySend(c, 1, 2070, new byte[3] { 0, 1, 0 }, ct);
				}
				return;
			}
		}
		if (scripted)
		{
			await TrySend(c, 1, 2070, new byte[1] { 1 }, ct);
		}
		ArmNabelLoadBarrier(battle, num);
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
				if ((object)runs.Execute(owner, battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
			catch (OperationCanceledException ex2) when (Cn110SharedDeathFanoutR67.IsDisconnectedRecipient(ex2, p.Connection, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "NABEL", "Committed death retained: " + ex2.Message, p.Connection.ConnectionId);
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
			long total = ((report.Total == long.MinValue) ? long.MaxValue : Math.Abs(report.Total));
			bool hasObj = run.RuntimePhase.NabelObjects.TryGetValue(id, out ModernRaidPhase.NabelObject? currentObj);
			long prevLastReported = (hasObj && currentObj!.PartyLastReported is { Length: 4 } lastArr && partyState.Party < 4) ? lastArr[partyState.Party] : 0L;
			long priorOffset = (hasObj && currentObj!.PartySessionOffset is { Length: 4 } offArr && partyState.Party < 4) ? offArr[partyState.Party] : 0L;
			long priorCommitted = (hasObj && partyState.Party < currentObj!.Damage.Length) ? currentObj.Damage[partyState.Party] : 0L;
			bool isExactNoOp = total <= 0L || (prevLastReported > 0L && total == prevLastReported && (currentObj == null || currentObj.HpLock >= 0 || (total <= long.MaxValue - priorOffset && priorOffset + total <= priorCommitted)));
			if (!isExactNoOp)
			{
				(Guid, string, byte) key = (run.Id, id, partyState.Party);
				if (!nabelDamageLog.TryGetValue(key, out var value) || total / 1000 != value / 1000)
				{
					nabelDamageLog[key] = total;
					log.Write(ProtocolLogLevel.Info, "NABEL", $"C2305 {id} level{report.Level} monster{report.Monster} reported{report.Total} tail{report.NativeTail}", c.ConnectionId);
				}
				string text = $"nabel-damage:{id}:{currentObj?.Generation ?? 0}:{partyState.Party}:{currentObj?.HpLock ?? -1}:{priorOffset}:{priorCommitted}:{total}";
				SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
				if ((object)runs.Execute(owner, run.Id.ToString("N"), text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
				{
					next.ReportNabelDamage(owner.Character, id, total, Clock.GetUtcNow());
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) != null)
				{
					await Publish(OwnedNabelRun(c, run.Id.ToString("N")), ct);
				}
			}
		}
		await TrySend(c, 1, RaidObjectDamageCn115.ObjectDamage, new byte[1] { 1 }, ct);
	}

	private async Task RetreatNabel(GameConnectionState c, Cn115RaidDirectory.Snapshot raid, ModernRaidRun run, bool exit, CancellationToken ct)
	{
		RaidBattle battle = c.QuestAdventure.Raid;
		if (OwnedParty(raid, run, c.Session.SelectedCharacterId.Value).Any((Cn115RaidDirectory.Member m) => m.Connection.QuestAdventure?.Raid != battle) || !c.QuestTownId.HasValue)
		{
			return;
		}
		string text = $"nabel-retreat:{battle.Members[0].State.RunId}:{process}:{++tick}";
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
		{
			if (!next.ReturnNabelParty(c.Session.SelectedCharacterId.Value, Clock.GetUtcNow()))
			{
				throw new InvalidDataException("Artificial God retreat changed");
			}
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return;
		}
		nabelLoadBarriers.Remove((battle.RunId, battle.Party));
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
		(string, byte, int)[] array = rooms.Keys.Where(((string Run, byte Party, int Dungeon) k) => k.Run == battle.RunId && k.Party == battle.Party).ToArray();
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
		KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle>[] array = rooms.Where((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> keyValuePair3) =>
		{
			KeyValuePair<(string, byte, int), RaidBattle> keyValuePair2 = keyValuePair3;
			return keyValuePair2.Key.Item1 == id;
		}).OrderBy((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> keyValuePair3) =>
		{
			KeyValuePair<(string, byte, int), RaidBattle> keyValuePair2 = keyValuePair3;
			return keyValuePair2.Key.Item2;
		}).ToArray();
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
			checked
			{
				if (run.State != ModernRaidRun.RunState.Fighting || !(partyState?.Location).HasValue)
				{
					nabelLoadBarriers.Remove((id, battle.Party));
					foreach (RaidBattle.Participant item in battle.Members.Where((RaidBattle.Participant participant2) => participant2.Connection.QuestAdventure == participant2.State))
					{
						roomReturns[(id, item.Character)] = item;
					}
					rooms.Remove(keyValuePair.Key);
				}
				else if (battle.Members.Count == 0)
				{
					nabelLoadBarriers.Remove((id, battle.Party));
					rooms.Remove(keyValuePair.Key);
				}
				else
				{
					if (partyState.NabelMoveSerial <= battle.ReturnSerial || battle.Members.Any((RaidBattle.Participant participant2) => participant2.Connection.QuestAdventure != participant2.State || participant2.Connection.Disconnected.IsCancellationRequested || !run.Owns(participant2.Account, participant2.Character, participant2.Connection.ConnectionId)))
					{
						continue;
					}
					Cn110NabelBattleRecoveryR59.Route route;
					try
					{
						route = Cn110NabelBattleRecoveryR59.Select(run, partyState, nabelScene);
					}
					catch (InvalidDataException ex)
					{
						log.Write(ProtocolLogLevel.Warn, "NABEL", $"Party {battle.Party} recovery retained: {ex.Message}");
						continue;
					}
					QuestAdventureProfile profile = route.Profile;
					int room = route.Room;
					QuestAdventureRoom questAdventureRoom = profile.Rooms[room];
					int[] bakalStartArea = questAdventureRoom.BakalStartArea;
					int[] array3 = ((bakalStartArea != null && bakalStartArea.Length == 4) ? bakalStartArea : new int[4]);
					Cn115RaidDirectory.Member[] members = (from participant2 in battle.Members
						orderby participant2.Seat
						select new Cn115RaidDirectory.Member(participant2.Account, participant2.Character, participant2.Seat, battle.Party, participant2.Connection)).ToArray();
					RaidBattle raidBattle = adventure.PrepareRaid(members, profile, id, battle.Party, (int)run.Members.Max((ModernRaidRun.Member m) => m.Character) + 1);
					foreach (RaidBattle.Participant member in raidBattle.Members)
					{
						member.State.Life = member.Connection.QuestAdventure?.Life;
					}
					raidBattle.ReturnSerial = partyState.NabelMoveSerial;
					rooms.Remove(keyValuePair.Key);
					rooms[(id, battle.Party, (int)profile.Id)] = raidBattle;
					Cn115QuestAdventure.BindRaid(raidBattle, room, Placement(questAdventureRoom, array3[0], array3[1], array3[2], array3[3]));
					ArmNabelLoadBarrier(raidBattle, room);
					log.Write(ProtocolLogLevel.Info, "NABEL", $"Party {battle.Party} moved by the board to location {partyState.Location}");
					await DeliverNabelEntriesR63(raidBattle.Members, (RaidBattle.Participant p) => adventure.EnterNabelRaidAsync(p, fromTown: false, ct), "relocation");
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
		ModernRaidRun.PartyState[] array2 = array;
		foreach (ModernRaidRun.PartyState party in array2)
		{
			if (rooms.Keys.Any(((string Run, byte Party, int Dungeon) k) => k.Run == id && k.Party == party.Party))
			{
				continue;
			}
			ModernRaidRun.Member leader = ModernRaidRun.ResolveNabelLeader(run.ActiveMembers, party.Party, run.Leader);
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
		byte leaderSeat = ResolveRaidSquadLeaderSeat(group, run.Leader);
		byte[] roster = PartyCn115.EncodeRoster((ushort)raid.Key, raid.Server, raid.Channel, options, group.Select((Cn115RaidDirectory.Member m, int seat) => checked(new PartyCn115.Member((byte)seat, (ushort)m.Character, Convert.FromHexString(NabelPartyWire.MemberHex)))).ToArray(), leaderSeat, Convert.FromHexString(NabelPartyWire.InfoHex), Convert.FromHexString(NabelPartyWire.TailHex), default, 0, default);
		roster = Cn110PartyRosterFatigue.FromMembers(roster, 0, RosterFatigue, group.Select((Cn115RaidDirectory.Member m) => (Account: m.Account, Character: m.Character)));
		if (!(await DeliverNabelPartyRosterR71(group, roster, ct, raid.Key)))
		{
			return false;
		}
		nabelParties.Add((run.Id.ToString("N"), party));
		return true;
	}

	private async Task<bool> PublishNabel(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct)
	{
		if (!(await sent.NabelLife.PublishPendingAsync((byte[] body) => TrySend(c, 0, 32, body, ct))))
		{
			return false;
		}
		ModernRaidPhase phase = run.RuntimePhase;
		checked
		{
			byte[] nextLocations = NabelCn115.EncodeLocations((from l in run.Phase.Locations
				where ModernRaidPhase.IsNabelField(l.Index)
				orderby l.Index
				select new NabelCn115.Location((ushort)l.Index, phase.IsNabelLocked(l.Index))).ToArray());
			Dictionary<int, (NabelCn115.ObjectState Row, byte[] Key)> nextObjects = phase.NabelObjects.Values.Select((ModernRaidPhase.NabelObject o) => NabelRow(run, o)).ToDictionary((NabelCn115.ObjectState row) => row.Type, (NabelCn115.ObjectState row) => (row, NabelCn115.EncodeObjects(new _003C_003Ez__ReadOnlySingleElementList<NabelCn115.ObjectState>(row))));
			byte[] nextBuffs = NabelCn115.EncodeBuffs(PvfNabelCatalog.BuffOrder.Select((string b) => (byte)phase.NabelBuffStock.GetValueOrDefault(b)).ToArray());
			byte[] nextParties = NabelCn115.EncodeParties((from p in run.Parties
				where p.Party >= 1 && p.Party <= 3
				orderby p.Party
				select new NabelCn115.Party(p.Party, run.NabelRemainingPartyCoins(p.Party), new long[6])).ToArray());
			return await sent.NabelBoard.PublishBatchedAsync(nextLocations, nextObjects, (int type) =>
			{
				NabelCn115.ObjectState cleared = new NabelCn115.ObjectState(type, new long[10], -1, 0, Battle: false, 0);
				return (cleared, NabelCn115.EncodeObjects(new _003C_003Ez__ReadOnlySingleElementList<NabelCn115.ObjectState>(cleared)));
			}, NabelCn115.EncodeObjects, nextBuffs, nextParties, (byte[] body) => TrySend(c, 0, 2685, body, ct), (byte[] body) => TrySend(c, 0, 2686, body, ct), (byte[] body) => TrySend(c, 0, 2687, body, ct), (byte[] body) => TrySend(c, 0, 2688, body, ct));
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
				num = checked((ushort)location.GetValueOrDefault());
				goto IL_006b;
			}
		}
		num = 0;
		goto IL_006b;
		IL_006b:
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
							byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 12, frame.Span.Slice(13), encrypt: false);
							PartyCn115.CreateRequest options2 = PartyCn115.ParseCreate(array);
							long actor = c.Session.SelectedCharacterId.Value;
							byte partyNo = run.NabelParty(actor)?.Party ?? 1;
							ModernRaidRun.Member[] partyMembers = (from m in run.ActiveMembers
								where m.Party == partyNo
								orderby m.Seat
								select m).ToArray();
							if (partyMembers.Length == 0)
							{
								partyMembers = run.ActiveMembers.Where((ModernRaidRun.Member m) => m.Character == actor).ToArray();
							}
							bool flag = partyMembers.Length == 0 || c.QuestAdventure != null;
							if (!flag)
							{
								flag = (uint)run.State > 2u;
							}
							if (flag)
							{
								throw new InvalidDataException("Nabel raid party no longer owns its town member");
							}
							PartyCn115.Member[] members = partyMembers.Select((ModernRaidRun.Member m, int idx) => checked(new PartyCn115.Member((byte)idx, (ushort)m.Character, Convert.FromHexString(NabelPartyWire.MemberHex)))).ToArray();
							Cn115RaidDirectory.Member[] squadDirMembers = (from pm in partyMembers
								select snapshot.Members.FirstOrDefault((Cn115RaidDirectory.Member m) => m.Account == pm.Account && m.Character == pm.Character) into m
								where m != null
								select (m)).ToArray();
							byte leaderSeat = (byte)Math.Max(0, Array.FindIndex(partyMembers, (ModernRaidRun.Member m) => m.Character == run.Leader));
							byte[] body = PartyCn115.EncodeRoster((ushort)snapshot.Key, snapshot.Server, snapshot.Channel, options2, members, leaderSeat, Convert.FromHexString(NabelPartyWire.InfoHex), Convert.FromHexString(NabelPartyWire.TailHex), default, 0, default);
							body = Cn110PartyRosterFatigue.FromMembers(body, 0, RosterFatigue, partyMembers.Select((ModernRaidRun.Member m) => (Account: m.Account, Character: m.Character)).ToArray());
							(long Connection, ushort Sequence) deliveryKey = (Connection: c.ConnectionId, Sequence: BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
							if (!nabelPartyCreatesR110.TryGetValue(deliveryKey, out Cn110NabelPartyCreateDeliveryR110 value))
							{
								value = new Cn110NabelPartyCreateDeliveryR110(array);
								nabelPartyCreatesR110.Add(deliveryKey, value);
							}
							else if (!value.Matches(array))
							{
								throw new InvalidDataException("Nabel party creation replay differs");
							}
							Cn115RaidDirectory.Member actorDirMember = squadDirMembers.FirstOrDefault((Cn115RaidDirectory.Member m) => m.Character == actor);
							var nabelSeats = members.ToDictionary(m => (long)m.Actor, m => m.Seat);
							byte[] nabelPartyResponseR760 = new byte[1] { 1 };
							if (await value.PublishAsync(async () =>
							{
								bool flag2 = actorDirMember != null;
								if (flag2)
								{
									flag2 = !(await SendRaidPartyNetworkPreludeAsync(squadDirMembers, actorDirMember, snapshot.Key, "NABEL", ct,
										party: partyNo == 0 ? (byte)1 : partyNo, wireSeats: nabelSeats));
								}
								return !flag2 && await PublishModernWireR760Async(run, c, $"r760:nabel-party-roster:{deliveryKey.Sequence}", 9, body, () => TrySend(c, 0, 9, body, ct));
							}, () =>
							{
								nabelParties.Add((id, partyNo));
							}, () => PublishModernWireR760Async(run, c, $"r760:nabel-party-response:{deliveryKey.Sequence}", 12, nabelPartyResponseR760, () => TrySend(c, 1, 12, nabelPartyResponseR760, ct))))
							{
								ModernRaidRun.Member[] array2 = partyMembers;
								foreach (ModernRaidRun.Member teammate in array2)
								{
									if (teammate.Character == actor)
									{
										continue;
									}
									Cn115RaidDirectory.Member member = snapshot.Members.FirstOrDefault((Cn115RaidDirectory.Member m) => m.Account == teammate.Account && m.Character == teammate.Character && Current(m));
									GameConnectionState mc = member?.Connection;
									if (mc != null && run.Owns(member.Account, member.Character, mc.ConnectionId) && !mc.StreamBroken && !mc.Disconnected.IsCancellationRequested)
									{
										if (!await SendRaidPartyNetworkPreludeAsync(squadDirMembers, member, snapshot.Key, "NABEL", ct,
											party: partyNo == 0 ? (byte)1 : partyNo, wireSeats: nabelSeats)) continue;
										await PublishModernWireR760Async(run, mc, $"r760:nabel-party-roster:{deliveryKey.Sequence}:{mc.ConnectionId}", 9, body, () => TrySend(mc, 0, 9, body, ct));
									}
								}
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
		Cn110NabelLeaveDeliveryR79 receipt;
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
								goto IL_0190;
							}
						}
						return false;
					}
					goto IL_0190;
				}
			}
		}
		return false;
		IL_0190:
		try
		{
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 657, frame.Span.Slice(13), encrypt: false);
			if (RaidCommandCn115.ParseLeave(array) != valueOrDefault2 || c.PendingReturnTownCharacterId.HasValue || c.Disconnected.IsCancellationRequested)
			{
				return true;
			}
			if (c.QuestAdventure != null)
			{
				return flag;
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
				if (modernRaidRun.IsNabel && modernRaidRun.HasAuction && modernRaidRun.State == ModernRaidRun.RunState.Result)
				{
					if (!nabelAuctionDeparturesR109.TryGetValue(key, out Cn110NabelAuctionDepartureDeliveryR109 value))
					{
						SpecialDungeonOwner bidder = new SpecialDungeonOwner(valueOrDefault, valueOrDefault2);
						if (runs.Execute(bidder, runId, $"leave-auction:{bidder.Character}", BitConverter.GetBytes(bidder.Character), Clock.GetUtcNow(), (ModernRaidRun next) =>
						{
							if (!next.RequestAuctionDeparture(bidder.Account, bidder.Character, c.ConnectionId))
							{
								throw new InvalidDataException("Raid auction departure no longer owns the seat");
							}
							return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
						}) == null)
						{
							return true;
						}
						value = new Cn110NabelAuctionDepartureDeliveryR109(array);
						nabelAuctionDeparturesR109.Add(key, value);
					}
					else if (!value.Matches(array))
					{
						throw new InvalidDataException("Raid auction departure replay differs");
					}
					byte[] nabelAuctionLeaveBodyR760 = RaidCommandCn115.LeaveResponse(0);
					await value.PublishAsync(() => PublishModernWireR760Async(modernRaidRun, c, $"r760:nabel-auction-leave:{key.Item2}", 657, nabelAuctionLeaveBodyR760, () => TrySend(c, 1, 657, nabelAuctionLeaveBodyR760, ct)));
					return true;
				}
				if (modernRaidRun.Difficulty != "single" || modernRaidRun.Members.Count != 1 || modernRaidRun.Leader != valueOrDefault2)
				{
					return false;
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
				if ((object)runs.Execute(actor, runId, $"single-leave:{process}:{c.ConnectionId}:{key.Item2}", array, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
				receipt = new Cn110NabelLeaveDeliveryR79(array, snapshot.Key);
				nabelLeaves.Add(key, receipt);
			}
			await receipt.PublishAsync(() => TrySend(c, 0, 9, PartyCn115.EncodeDisband((ushort)receipt.Raid, c.Cn115ServerNo, c.Cn115ChannelNo), ct), () => TrySend(c, 0, 578, RaidCommandCn115.Remove(receipt.Raid), ct), () => TrySend(c, 1, 657, RaidCommandCn115.LeaveResponse(0), ct));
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
			ConfigurationDungeon = (ModernRaidRun run) => checked((uint)((run.RaidId == 8) ? catalog[8].BakalEncounters.Palace.FinaleDungeon : rewardCatalog.Definitions[run.RaidId].RepresentativeDungeon))
		};
		AttachMichaelaSingleAwardsR1730(rewardCatalog, storage, rewards);
	}

	public async Task HandleMovieAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Legacy?.Owns(c) ?? false)
		{
			await Legacy.HandleMovieAsync(c, frame, ct);
			return;
		}
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		byte? raidId = snapshot?.Options.Raid;
		bool flag = raidId == 15;
		if (flag)
		{
			flag = await HandleMichaelaSingleMovieR1732(c, frame, ct);
		}
		if (flag)
		{
			return;
		}
		flag = raidId == 14;
		if (flag)
		{
			flag = await HandleDiregieSingleMovieR1740(c, frame, ct);
		}
		if (flag)
		{
			return;
		}
		if (raidId == 11)
		{
			await HandleMistMovie(c, frame, ct);
			return;
		}
		byte[] cn115KeyMaterial = default;
		string id = default;
		int num;
		if (frame.Length == 21)
		{
			cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (c.QuestAdventure == null || raidId == 13 || raidId == 14 || raidId == 15) && !c.Disconnected.IsCancellationRequested && (object)snapshot != null)
			{
				id = snapshot.RunId;
				num = ((id == null) ? 1 : 0);
				goto IL_04f5;
			}
		}
		num = 1;
		goto IL_04f5;
		IL_04f5:
		flag = (byte)num != 0;
		bool flag2;
		bool flag3;
		if (!flag)
		{
			flag2 = raidId == 8 || raidId == 14 || raidId == 15;
			if (!flag2)
			{
				if (raidId.HasValue)
				{
					byte valueOrDefault = raidId.GetValueOrDefault();
					if ((uint)(valueOrDefault - 12) <= 1u)
					{
						flag3 = true;
						goto IL_05ee;
					}
				}
				flag3 = false;
				goto IL_05ee;
			}
			goto IL_05f2;
		}
		goto IL_05f9;
		IL_05ee:
		flag2 = flag3;
		goto IL_05f2;
		IL_05f2:
		flag = !flag2;
		goto IL_05f9;
		IL_05f9:
		if (flag)
		{
			return;
		}
		if (raidId == 14 && !delivery.ContainsKey((id, c.ConnectionId)))
		{
			try
			{
				ModernRaidRun modernRaidRun = OwnedRun(c, id);
				if (modernRaidRun.IsFinalResult)
				{
					try
					{
						raids.AttachRun(c, id);
					}
					catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException) ? true : false)
					{
						log.Write(ProtocolLogLevel.Warn, "RAID", "C651 attach Diregie run member: " + ex.Message, c.ConnectionId);
					}
					await PublishResult(modernRaidRun, ct);
				}
			}
			catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "C651 recover delivery failed: " + ex2.Message, c.ConnectionId);
			}
		}
		if (!delivery.TryGetValue((id, c.ConnectionId), out Delivery sent) || sent.Result.Length == 0 || sent.Cards || sent.FailureWaiting)
		{
			return;
		}
		try
		{
			ModernRaidRun run = ((snapshot.Options.Raid == 12) ? OwnedNabelRun(c, id) : OwnedRun(c, id));
			if (!run.IsFinalResult)
			{
				return;
			}
			if (RaidResultCn115.ParseMovie(Cn115PacketCipher.Transform(cn115KeyMaterial, 651, frame.Span.Slice(13), encrypt: false)) == 0)
			{
				if (!sent.MovieSkip)
				{
					byte[] raidMovieBodyR1140 = Array.Empty<byte>();
					if (!(await PublishModernWireR1140Async(run, c, "r1140:raid-movie-skip", 586, raidMovieBodyR1140, () => TrySend(c, 0, 586, raidMovieBodyR1140, ct))))
					{
						return;
					}
					sent.MovieSkip = true;
				}
				if (run.RaidId != 14 && run.RaidId != 15)
				{
					return;
				}
			}
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			if ((object)runs.Execute(owner, id, $"movie-finished:{owner.Character}", new byte[1] { 1 }, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
		}
		catch (Exception ex3) when ((ex3 is InvalidDataException || ex3 is ArgumentException || ex3 is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "C651 rejected: " + ex3.Message, c.ConnectionId);
		}
	}

	private async Task PublishResult(ModernRaidRun run, CancellationToken ct)
	{
		if (run.RaidId == 11)
		{
			await PublishMistResult(run, ct);
			return;
		}
		bool flag = run.RaidId != 8 && run.RaidId != 14 && run.RaidId != 15 && !run.IsNabel && !run.IsInae;
		if (!flag)
		{
			ModernRaidRun.RunState state = run.State;
			flag = (state != ModernRaidRun.RunState.PhaseResult && (uint)(state - 5) > 2u) || 1 == 0;
		}
		if (flag)
		{
			return;
		}
		await RetryRooms(ct);
		Cn115RaidDirectory.Snapshot raid = raids.SynchronizeRun(run);
		string id = run.Id.ToString("N");
		if (run.State == ModernRaidRun.RunState.Succeeded && Awards != null && (run.RaidId == 8 || run.RaidId == 14 || run.RaidId == 15 || run.IsInae || run.IsNabel))
		{
			ModernRaidRun.Member member = run.Members.First();
			SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
			if (Awards.Complete(actor, id, Clock.GetUtcNow(), Random.Shared))
			{
				run = runs.Find(actor, id, Clock.GetUtcNow());
			}
		}
		run = AdvanceAuction(run);
		ModernRaidRun.Checkpoint checkpoint = run.Capture();
		bool isDiregieOrMichaela = run.RaidId == 14 || run.RaidId == 15;
		sbyte phase;
		byte[] report;
		byte[] state2;
		checked
		{
			uint elapsed = (uint)Math.Clamp((run.RuntimePhase.Now - (checkpoint.PhaseStartedAt ?? run.RuntimePhase.Now)).TotalSeconds, 0.0, 4294967295.0);
			phase = (sbyte)run.PhaseIndex;
			report = projection.Result(run.State != ModernRaidRun.RunState.Failed, phase, elapsed, run.IsInae);
			state2 = (isDiregieOrMichaela ? RaidCommandCn115.EncodeState8(3, run.PhaseIndex) : RaidCommandCn115.EncodeState(3, phase));
		}
		foreach (Cn115RaidDirectory.Member member2 in raid.Members.Where(Current))
		{
			GameConnectionState c = member2.Connection;
			QuestAdventureState questAdventure = c.QuestAdventure;
			if ((questAdventure != null && !isDiregieOrMichaela && (!run.IsInae || questAdventure.Raid?.RunId != id)) || roomReturns.ContainsKey((id, member2.Character)) || !run.Owns(member2.Account, member2.Character, c.ConnectionId))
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
			RestoreBakalResultR335(run, member2.Character, sent);
			if (!(await sent.MapOrders.Publish(run.RaidId, run.MapOrders, (byte[] body2) => PublishModernWireR1140Async(run, c, "r1140:result-map-orders", 1778, body2, () => TrySend(c, 0, 1778, body2, ct)))))
			{
				continue;
			}
			byte[] roster = RaidRosterCn115.EncodeFull(projection.Record(raid, 3, phase));
			if (!((ReadOnlySpan<byte>)sent.Roster.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)roster))
			{
				if (!(await PublishModernWireR1140Async(run, c, "r1140:result-roster", 578, roster, () => TrySend(c, 0, 578, roster, ct))))
				{
					continue;
				}
				sent.Roster = roster;
			}
			if (run.MovieFinished.Contains(member2.Character))
			{
				if (run.State == ModernRaidRun.RunState.Failed)
				{
					flag = !sent.FailureWaiting;
					if (flag)
					{
						byte[] failureBodyR1140 = (isDiregieOrMichaela ? RaidCommandCn115.EncodeState8(0, -1) : RaidCommandCn115.EncodeState(0, -1));
						flag = await PublishModernWireR1140Async(run, c, "r1140:result-failure", 574, failureBodyR1140, () => TrySend(c, 0, 574, failureBodyR1140, ct));
					}
					if (flag)
					{
						ModernRaidRun modernRaidRun = Cn110RaidFailureDeliveryR175.Confirm(runs, run, id, member2.Account, member2.Character, process, c.ConnectionId, Clock.GetUtcNow());
						if (modernRaidRun != null)
						{
							run = modernRaidRun;
							sent.FailureWaiting = true;
						}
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
						if (run.IsNabel)
						{
							if (await sent.MistResult.PublishAsync(() => c.Session.AccountId == member2.Account && c.Session.SelectedCharacterId == member2.Character, () => projection.RewardInventory(c, ct), (PublishClearQuests == null) ? null : ((Func<Task>)(() => PublishClearQuests(c, member2.Account, member2.Character, ct))), (IOException ex4) =>
							{
								log.Write(ProtocolLogLevel.Warn, "NABEL-RAID", "Committed quest notification pending: " + ex4.Message, c.ConnectionId);
							}))
							{
								goto IL_0d6e;
							}
							continue;
						}
						if (!sent.RewardInventory)
						{
							await projection.RewardInventory(c, ct);
							sent.RewardInventory = true;
						}
						goto IL_0d6e;
						IL_0d6e:
						if (sent.CardsTown)
						{
							goto IL_0e9b;
						}
						byte[] resultTownBodyR1140 = (isDiregieOrMichaela ? RaidCommandCn115.EncodeState8(4, run.PhaseIndex) : RaidCommandCn115.EncodeState((byte)(run.IsInae ? 4u : 6u), phase));
						if (!(await PublishModernWireR1140Async(run, c, "r1140:result-cards-town", 574, resultTownBodyR1140, () => TrySend(c, 0, 574, resultTownBodyR1140, ct))))
						{
							continue;
						}
						sent.CardsTown = true;
						goto IL_0e9b;
						IL_0e9b:
						Cn115RaidAwards.Draw draw = Awards.Read(run);
						byte[][] cards = ((run.IsInae || run.RaidId == 14 || (run.RaidId == 15 && draw.Members.Length == 1 && draw.Raid == 15)) ? projection.InaeCards(draw) : projection.Cards(draw));
						CardPublishR390 cardPublishR = await PublishResultCardsR390Async(run, id, member2.Account, member2.Character, c.ConnectionId, cards, sent.RaidCardCursor, (byte[] body) => PublishModernWireR1160Async(run, c, "r1160:raid-result-card", 587, body, () => TrySend(c, 0, 587, body, ct)));
						run = cardPublishR.Run;
						sent.RaidCardCursor = cardPublishR.Cursor;
						flag = cardPublishR.Complete;
						if (flag)
						{
							byte[] resultDoneBodyR1140 = (isDiregieOrMichaela ? RaidCommandCn115.EncodeState8(6, run.PhaseIndex) : RaidCommandCn115.EncodeState((byte)(run.IsInae ? 6u : 4u), phase));
							flag = await PublishModernWireR1140Async(run, c, "r1140:result-cards-done", 574, resultDoneBodyR1140, () => TrySend(c, 0, 574, resultDoneBodyR1140, ct));
						}
						if (flag && run.RaidId == 15)
						{
							flag = await TrySend(c, 0, 2952, new byte[4], ct);
						}
						if (flag && !isDiregieOrMichaela)
						{
							flag = await PublishModernRaidProgressR311Async(run, id, c, member2.Account, member2.Character, genericDungeonSpec: true, ct);
						}
						if (flag)
						{
							sent.Cards = true;
							if (isDiregieOrMichaela)
							{
								diregieCardsAt.TryAdd(id, Clock.GetUtcNow());
							}
							else
							{
								run = ((run.RaidId == 8) ? Cn110BakalMemberResultR335.Confirm(runs, run, id, member2.Account, member2.Character, process, c.ConnectionId, Clock.GetUtcNow()) : Cn110ModernRaidMemberDeliveryR123.Confirm(runs, run, id, member2.Account, member2.Character, process, c.ConnectionId, Clock.GetUtcNow()));
							}
						}
					}
					catch (IOException ex)
					{
						log.Write(ProtocolLogLevel.Warn, "RAID", "Committed cards retained: " + ex.Message, c.ConnectionId);
					}
					catch (OperationCanceledException ex2) when (Cn110ModernRaidSettlementDeliveryR73.IsDisconnectedRecipient(ex2, c, ct))
					{
						log.Write(ProtocolLogLevel.Warn, "RAID", "Committed cards retained after member disconnect: " + ex2.Message, c.ConnectionId);
					}
				}
			}
			else
			{
				if (isDiregieOrMichaela && sent.Cards)
				{
					continue;
				}
				ModernResultHeaderR490 modernResultHeaderR = await PublishModernResultHeaderR490Async(run, id, member2.Account, member2.Character, c.ConnectionId, report, state2, (ushort opcode, byte[] body) => PublishModernWireR1160Async(run, c, $"r1160:raid-result-header:{opcode}", opcode, body, () => TrySend(c, 0, opcode, body, ct)));
				run = modernResultHeaderR.Run;
				if (modernResultHeaderR.Stage >= 1)
				{
					sent.Result = report;
				}
				if (modernResultHeaderR.Stage >= 2)
				{
					sent.State = state2;
				}
				if (modernResultHeaderR.Complete)
				{
					sent = null;
				}
			}
		}
		await PublishAuction(run, ct);
		bool flag2 = run.Members.All((ModernRaidRun.Member m) => m.Expired || (m.Connection > 0 && delivery.TryGetValue((id, m.Connection), out Delivery value3) && value3.Cards));
		ModernRaidRun.Member[] array = run.Members.Where((ModernRaidRun.Member m) => !m.Expired && m.Connection > 0).ToArray();
		bool flag3 = array.Length != 0 && array.All((ModernRaidRun.Member m) => delivery.TryGetValue((id, m.Connection), out Delivery value3) && value3.Cards);
		if (((run.State == ModernRaidRun.RunState.Result) & isDiregieOrMichaela) && diregieCardsAt.TryGetValue(id, out var value2) && ((flag2 && Clock.GetUtcNow() >= value2.AddSeconds(8.0)) || (flag3 && Clock.GetUtcNow() >= value2.AddSeconds(20.0))))
		{
			ModernRaidRun.Member member3 = run.Members.First();
			SpecialDungeonOwner actor2 = new SpecialDungeonOwner(member3.Account, member3.Character);
			bool flag4 = run.RaidId == 14;
			bool michaelaCardsDone = run.RaidId == 15;
			string key2 = (flag4 ? "diregie-cards-delivered" : "michaela-cards-delivered");
			if ((object)runs.Execute(actor2, id, key2, new byte[1] { 1 }, Clock.GetUtcNow(), (ModernRaidRun next) =>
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
			ModernRaidRun modernRaidRun2 = runs.Find(actor2, id, Clock.GetUtcNow());
			if (!modernRaidRun2.Closed)
			{
				return;
			}
			diregieCardsAt.Remove(id);
			CleanupDiregieState(id);
			ReportSeasonRaidClear(modernRaidRun2);
			await NotifySeasonRaidAsync(modernRaidRun2, ct);
			Cn115RaidDirectory.Snapshot recruitment = raids.ReturnToRecruitment(modernRaidRun2);
			active.Remove(id);
			CompleteModernExitStateR370(id);
			if ((object)recruitment == null)
			{
				return;
			}
			foreach (Cn115RaidDirectory.Member item in recruitment.Members.Where(Current))
			{
				if (!michaelaCardsDone || recruitment.Members.Length != 1)
				{
					await TrySend(item.Connection, 0, 578, RaidRosterCn115.EncodeFull(projection.Record(recruitment)), ct);
					await TrySend(item.Connection, 0, 574, RaidCommandCn115.EncodeState8(0, -1), ct);
				}
				else
				{
					try
					{
						Cn115RaidDirectory.Departure departure = raids.Leave(item.Connection);
						await TrySend(item.Connection, 0, 9, PartyCn115.EncodeDisband((ushort)(departure.Before.Key & 0xFFFF), item.Connection.Cn115ServerNo, item.Connection.Cn115ChannelNo), ct);
						await TrySend(item.Connection, 0, 578, RaidCommandCn115.Remove(departure.Before.Key), ct);
					}
					catch (Exception ex3) when ((ex3 is InvalidDataException || ex3 is ArgumentException) ? true : false)
					{
						log.Write(ProtocolLogLevel.Warn, "RAID", "Michaela disband failed: " + ex3.Message, item.Connection.ConnectionId);
					}
				}
				long? selectedCharacterId = item.Connection.Session.SelectedCharacterId;
				if (selectedCharacterId.HasValue && item.Connection.Session.AccountId.HasValue)
				{
					diregieTownPending[item.Connection.ConnectionId] = (item.Connection.Session.AccountId.Value, selectedCharacterId.Value, Clock.GetUtcNow().AddSeconds(2.0), id);
				}
			}
		}
		else
		{
			if (await CompleteModernRaidResultR123Async(run, id, ct) || await CompleteBakalResultR335Async(run, id, ct))
			{
				ClearBakalCampDeliveries(id);
				return;
			}
			flag = run.IsNabel;
			if (flag)
			{
				ModernRaidRun.RunState state3 = run.State;
				flag = ((state3 == ModernRaidRun.RunState.Succeeded || state3 == ModernRaidRun.RunState.Result) ? true : false);
			}
			if (flag && run.Members.All((ModernRaidRun.Member m) => m.Expired || (m.Connection > 0 && delivery.TryGetValue((id, m.Connection), out Delivery value3) && value3.FailureWaiting)))
			{
				ModernRaidRun.Member member4 = run.Members.First();
				SpecialDungeonOwner actor3 = new SpecialDungeonOwner(member4.Account, member4.Character);
				if ((object)runs.Execute(actor3, id, "nabel-result-complete", new byte[1] { 1 }, Clock.GetUtcNow(), (ModernRaidRun next) =>
				{
					if (!next.CloseNabelWithoutCards())
					{
						throw new InvalidDataException("Artificial God result changed");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) != null)
				{
					Cn115RaidDirectory.Snapshot snapshot = raids.ReturnToRecruitment(runs.Find(actor3, id, Clock.GetUtcNow()));
					active.Remove(id);
					CompleteModernExitStateR370(id);
					if ((object)snapshot != null)
					{
						await DeliverRecruitmentRosterR88(snapshot, ct);
					}
				}
			}
			else
			{
				if (run.State != ModernRaidRun.RunState.Failed || !run.Members.All((ModernRaidRun.Member m) => m.Expired || run.FailureDeliveredR175(m.Character, process)))
				{
					return;
				}
				ModernRaidRun.Member member5 = run.Members.First();
				SpecialDungeonOwner actor4 = new SpecialDungeonOwner(member5.Account, member5.Character);
				if ((object)runs.Execute(actor4, id, "failure-movie-complete", new byte[1] { 1 }, Clock.GetUtcNow(), (ModernRaidRun next) =>
				{
					if (!next.CloseFailed())
					{
						throw new InvalidDataException("Raid failure changed");
					}
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) != null)
				{
					Cn115RaidDirectory.Snapshot snapshot2 = raids.ReturnToRecruitment(runs.Find(actor4, id, Clock.GetUtcNow()));
					if (run.IsInae && (object)snapshot2 != null)
					{
						await SendInaePartyDisbandAsync(snapshot2, ct);
					}
					active.Remove(id);
					ClearBakalCampDeliveries(id);
					CompleteModernExitStateR370(id);
					CleanupDiregieState(id, clearPendingTown: true);
					if ((object)snapshot2 != null)
					{
						await DeliverRecruitmentRosterR88(snapshot2, ct);
					}
				}
			}
		}
	}

	private async Task ReconcileWorldRooms(ModernRaidRun run, CancellationToken ct)
	{
		if (adventure == null)
		{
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
			KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle>[] array = rooms.Where((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> keyValuePair3) =>
			{
				KeyValuePair<(string, byte, int), RaidBattle> keyValuePair2 = keyValuePair3;
				return keyValuePair2.Key.Item1 == id;
			}).OrderBy((KeyValuePair<(string Run, byte Party, int Dungeon), RaidBattle> keyValuePair3) =>
			{
				KeyValuePair<(string, byte, int), RaidBattle> keyValuePair2 = keyValuePair3;
				return keyValuePair2.Key.Item2;
			}).ToArray();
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
				if (((state == ModernRaidRun.RunState.PhaseResult || (uint)(state - 5) <= 2u) ? 1 : 0) != 0 || run.Parties.Single((ModernRaidRun.PartyState partyState) => partyState.Party == battle.Party).ReturnSerial > battle.ReturnSerial)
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
					long? activeLeader = ((IEnumerable<ModernRaidRun.Member>)(from m in run.ActiveMembers
						where m.Party == battle.Party
						orderby m.Seat
						select m)).Select((Func<ModernRaidRun.Member, long?>)((ModernRaidRun.Member m) => m.Character)).FirstOrDefault();
					RaidBattle.Participant leader = battle.Members.FirstOrDefault((RaidBattle.Participant participant2) => participant2.Character == (activeLeader ?? battle.Leader)) ?? battle.Members.FirstOrDefault((RaidBattle.Participant participant2) => participant2.Character == battle.Leader) ?? battle.Members.OrderBy((RaidBattle.Participant participant2) => participant2.Seat).FirstOrDefault();
					if (leader == null)
					{
						continue;
					}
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
						if ((object)runs.Execute(actor2, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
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
					await DeliverBakalCombatR69(battle.Members, (RaidBattle.Participant p) => adventure.SpawnRaidActorsAsync(p, ct), "patrol");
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
		if ((object)runs.Execute(new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value), battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), (ModernRaidRun next) =>
		{
			if (!checked(next.RetreatParty(c.Session.SelectedCharacterId.Value, (int)town, (int)c.QuestTownArea, Clock.GetUtcNow())))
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
		(string, byte, int)[] array = rooms.Keys.Where(((string Run, byte Party, int Dungeon) k) => k.Run == battle.RunId && k.Party == battle.Party).ToArray();
		foreach ((string, byte, int) key in array)
		{
			rooms.Remove(key);
		}
		await RetryRooms(ct);
		await Publish(OwnedRun(c, battle.RunId), ct);
	}

	private async Task ReconcileRoom(GameConnectionState c, CancellationToken ct)
	{
		long account = 0L;
		long character = 0L;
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
				goto IL_00d2;
			}
		}
		num2 = 1;
		goto IL_00d2;
		IL_00d2:
		bool flag = (byte)num2 != 0;
		Cn115RaidDirectory.Snapshot snapshot = null;
		string id = null;
		if (flag)
		{
			goto IL_0146;
		}
		snapshot = raids.Find(c);
		bool flag2;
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
						goto IL_068e;
					}
				}
			}
		}
		flag2 = false;
		goto IL_068e;
		IL_0146:
		if (flag)
		{
			return;
		}
		ModernRaidRun modernRaidRun;
		if (snapshot.Options.Raid != 11)
		{
			modernRaidRun = ((snapshot.Options.Raid == 12) ? OwnedNabelRun(c, id) : OwnedRun(c, id));
		}
		else
		{
			modernRaidRun = OwnedMistRun(c, id);
		}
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
		if (((state == ModernRaidRun.RunState.PhaseResult || (uint)(state - 5) <= 2u) ? 1 : 0) != 0 || modernRaidRun.Parties.Single((ModernRaidRun.PartyState p) => p.Party == active.Battle.Party).ReturnSerial > active.Battle.ReturnSerial)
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
		else if (modernRaidRun.IsNabel)
		{
			await adventure.EnterNabelRaidAsync(next, fromTown: false, ct);
		}
		else
		{
			await adventure.EnterRaidAsync(next, ct);
		}
		return;
		IL_068e:
		flag = !flag2;
		goto IL_0146;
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
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Committed return retained: " + ex.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex2) when (Cn110RaidRecoveryCancellationR77.IsTargetDisconnect(p, ex2, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Committed return retained after member disconnect: " + ex2.Message, p.Connection.ConnectionId);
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
					byte? retryRaid = raids.Find(p.Connection)?.Options.Raid;
					if (retryRaid == 11)
					{
						await adventure.EnterMistRaidAsync(p, ct);
					}
					else if (retryRaid == 12)
					{
						await adventure.EnterNabelRaidAsync(p, fromTown: false, ct);
					}
					else
					{
						await adventure.EnterRaidAsync(p, ct);
					}
				}
				else if (!p.RoomSent)
				{
					await adventure.SendRaidRoomAsync(p, retry: true, ct);
				}
			}
			catch (IOException ex3)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Raid room delivery retained: " + ex3.Message, p.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex4) when (Cn110RaidRecoveryCancellationR77.IsTargetDisconnect(p, ex4, ct))
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Raid room delivery retained after member disconnect: " + ex4.Message, p.Connection.ConnectionId);
			}
		}
	}
}
