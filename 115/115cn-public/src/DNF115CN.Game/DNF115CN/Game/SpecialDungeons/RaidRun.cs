using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class RaidRun
{
	public sealed record MemberCheckpoint(long Account, long Character, byte Party, DateTimeOffset? Disconnected, int[] Clears, DateTimeOffset RetryAfter)
	{
		public long Connection { get; set; }

		public bool Expired { get; set; }

		public byte PreySlot { get; set; }

		public Dictionary<int, DateTimeOffset> GroupRetryAfter { get; set; } = new Dictionary<int, DateTimeOffset>();
	}

	public sealed record Checkpoint(Guid Id, uint Key, long Leader, RaidRules.Mode Mode, int Route, Status State, int PhaseIndex, DateTimeOffset Deadline, DateTimeOffset PhaseStartedAt, bool Paid, MemberCheckpoint[] Members, Dictionary<byte, long> Captains, Dictionary<byte, int> Battles, RaidPhase.Checkpoint? Phase)
	{
		public int Version { get; set; } = 1;

		public RaidMapOrders.Snapshot? MapOrders { get; set; }

		public string RulesHash { get; set; } = "";

		public int RaidType { get; set; }

		public bool FiendWarSinglePlayer { get; set; }

		public bool SirocoSinglePlayer { get; set; }

		public bool OzmaSinglePlayer { get; set; }

	public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

		public RecruitmentState? Recruitment { get; set; }

		public Dictionary<int, PhaseReward> Rewards { get; set; } = new Dictionary<int, PhaseReward>();

		public DateTimeOffset? ResultStartedAt { get; set; }

		public long[] MovieFinished { get; set; } = Array.Empty<long>();

		public RaidAuction.Checkpoint? Auction { get; set; }

		public long[] Released { get; set; } = Array.Empty<long>();

		public Dictionary<long, Departure> Departures { get; set; } = new Dictionary<long, Departure>();

		public Dictionary<byte, DateTimeOffset> BattleDeadlines { get; set; } = new Dictionary<byte, DateTimeOffset>();

		public Dictionary<byte, int> BattleCoins { get; set; } = new Dictionary<byte, int>();

		public Dictionary<int, int> PreyOrders { get; set; } = new Dictionary<int, int>();

		public long[] Deaths { get; set; } = Array.Empty<long>();

		public int[] ClearedDungeons { get; set; } = Array.Empty<int>();

		public int[] EnteredDungeons { get; set; } = Array.Empty<int>();

		public long[] RevivedCharacters { get; set; } = Array.Empty<long>();

		public OzmaSanity.Snapshot? Sanity { get; set; }

		public Dictionary<long, OzmaInnerVisit> OzmaInner { get; set; } = new Dictionary<long, OzmaInnerVisit>();

		public GroundDrop[] GroundDrops { get; set; } = Array.Empty<GroundDrop>();

		public Dictionary<long, DungeonPotionUse> DungeonPotions { get; set; } = new Dictionary<long, DungeonPotionUse>();

		public DateTimeOffset? RaidDeadline { get; set; }

		public Dictionary<int, int> OzmaOrders { get; set; } = new Dictionary<int, int>();

		public Dictionary<byte, int> FiendWarPartyAreas { get; set; } = new Dictionary<byte, int>();

		public Dictionary<long, int> FiendWarRetreats { get; set; } = new Dictionary<long, int>();

		public Dictionary<long, RaidTownPosition> FiendWarBasePlacements { get; set; } = new Dictionary<long, RaidTownPosition>();

		public Dictionary<long, RaidTownPosition> FiendWarPlacements { get; set; } = new Dictionary<long, RaidTownPosition>();

		public Dictionary<long, Cn110LegacyRaidMemberDeliveryR168> DeliveryR168 { get; set; } = new Dictionary<long, Cn110LegacyRaidMemberDeliveryR168>();

        public Dictionary<long, Cn110LegacyAuctionProjectionR174> AuctionProjectionR174 { get; set; } = new Dictionary<long, Cn110LegacyAuctionProjectionR174>();

		public Dictionary<long, Cn110LegacyRaidWorldDeliveryR170> WorldDeliveryR170 { get; set; } = new Dictionary<long, Cn110LegacyRaidWorldDeliveryR170>();

		public Dictionary<long, Cn110LegacyRaidCombatResourceR294> CombatResourceR294 { get; set; } = new Dictionary<long, Cn110LegacyRaidCombatResourceR294>();

		public Dictionary<long, Cn110LegacyRaidProgressCommitR310> ProgressCommitR310 { get; set; } = new Dictionary<long, Cn110LegacyRaidProgressCommitR310>();

        public Dictionary<long, Cn110LegacyRaidCardCursorR430> CardCursorR430 { get; set; } = new Dictionary<long, Cn110LegacyRaidCardCursorR430>();

        public Dictionary<long, Cn110LegacyRaidResultHeaderR490> ResultHeaderR490 { get; set; } = new Dictionary<long, Cn110LegacyRaidResultHeaderR490>();

        public Dictionary<long, Dictionary<string, Cn110RaidAuctionWireR530>> AuctionWireR530 { get; set; } = new();

        public Dictionary<long, Dictionary<string, Cn110RaidWireIdentityR700>> WireIdentityR700 { get; set; } = new();
	}

	public enum Status
	{
		Recruiting,
		Preparing,
		Fighting,
		PhaseResult,
		Intermission,
		Failed,
		Succeeded,
		Closed
	}

	public sealed record Member(long Account, long Character, byte Party, long Connection)
	{
		public byte PreySlot { get; internal set; }

		public DateTimeOffset? DisconnectedAt { get; internal set; }

		public bool Expired { get; internal set; }

		public int[] Clears { get; internal set; } = Array.Empty<int>();

		public DateTimeOffset RetryAfter { get; internal set; }

		public Dictionary<int, DateTimeOffset> GroupRetryAfter { get; } = new Dictionary<int, DateTimeOffset>();
	}

	public sealed record Departure(RaidTownPosition Position, bool Saved = false)
	{
		public bool Withdrawn { get; set; }
	}

	public sealed record GroundDrop(long Character, uint Key, string Encounter, int Phase, byte Party, int Dungeon, int Room, int Layer, ushort Monster, byte[] Core, short? PickedSlot = null);

	public sealed record OzmaInnerVisit(int Dungeon, int ReturnRoom, int ReturnLayer, byte ReturnX, byte ReturnY, int InnerRoom, DateTimeOffset Deadline, bool Special, string Pattern, long PatternGeneration, long? CounterStartedAt);

	public sealed record DungeonPotionUse(string Encounter, int Dungeon, int Maximum, int Used);

	public sealed record RecruitmentState(uint Key, byte Server, byte Channel, RaidCommandCn115.CreateRequest Options, Guid Admission, byte VoteMode, Dictionary<long, byte> Seats);

	public sealed record PhaseReward(byte[] Draw, byte[] Plan, bool Committed);

	private readonly Dictionary<long, Member> _members = new Dictionary<long, Member>();

	private readonly Dictionary<byte, int> _battles = new Dictionary<byte, int>();

	private readonly Dictionary<byte, long> _captains = new Dictionary<byte, long>();

	private readonly Dictionary<byte, DateTimeOffset> _battleDeadlines = new Dictionary<byte, DateTimeOffset>();

	private readonly Dictionary<byte, int> _battleCoins = new Dictionary<byte, int>();

	private readonly PvfRaidCatalog _pvf;

	private readonly HashSet<long> released = new HashSet<long>();

	private readonly Dictionary<long, Departure> departures = new Dictionary<long, Departure>();

	private bool applyingEvictions;

	private bool fiendRetreatInProgress;

	private Checkpoint? _pendingPaidStart;

	private readonly Dictionary<byte, int> _fiendPartyAreas = new Dictionary<byte, int>();

	private readonly Dictionary<long, int> _fiendRetreats = new Dictionary<long, int>();

	private readonly Dictionary<long, RaidTownPosition> _fiendBasePlacements = new Dictionary<long, RaidTownPosition>();

	private readonly Dictionary<long, RaidTownPosition> _fiendPlacements = new Dictionary<long, RaidTownPosition>();

	private readonly List<GroundDrop> groundDrops = new List<GroundDrop>();

	private readonly RaidMapOrders mapOrders = new RaidMapOrders();

	private readonly HashSet<long> movieFinished = new HashSet<long>();

	private readonly Dictionary<long, OzmaInnerVisit> ozmaInner = new Dictionary<long, OzmaInnerVisit>();

	private readonly Dictionary<int, int> _ozmaOrders = new Dictionary<int, int>();

	private readonly Dictionary<long, DungeonPotionUse> dungeonPotions = new Dictionary<long, DungeonPotionUse>();

	private readonly Dictionary<int, int> _preyOrders = new Dictionary<int, int>();

	private readonly Dictionary<int, PhaseReward> rewards = new Dictionary<int, PhaseReward>();

	public RaidAuction? Auction { get; private set; }

	public IReadOnlyDictionary<byte, DateTimeOffset> BattleDeadlines => _battleDeadlines;

	public PvfRaidCatalog Pvf => _pvf;

	public static bool AllowSmallGroupStart { get; set; }

	public bool FiendWarSinglePlayer { get; set; }

	public bool SirocoSinglePlayer { get; set; }

	public bool OzmaSinglePlayer { get; set; }

	public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

	public int RaidType => _pvf.ClientRaidId;

	public OzmaSanity? Sanity { get; private set; }

	public int Chaos => Math.Clamp(Phase?.Symbol("hardmode clear count") ?? 0, 0, 3);

	public Guid Id { get; private set; } = Guid.NewGuid();

	public uint Key { get; }

	public long Leader { get; private set; }

	public RaidRules.Variant Rules { get; }

	public Status State { get; private set; }

	public int PhaseIndex { get; private set; } = -1;

	public int Route { get; }

	public RaidPhase? Phase { get; private set; }

	public DateTimeOffset Deadline { get; private set; }

	public DateTimeOffset PhaseStartedAt { get; private set; }

	public DateTimeOffset? RaidDeadline { get; private set; }

	public bool Paid { get; private set; }

	public IReadOnlyCollection<Member> Members => _members.Values;

	public IReadOnlyDictionary<byte, int> Battles => _battles;

	public HashSet<long> Deaths { get; } = new HashSet<long>();

	public HashSet<int> ClearedDungeons { get; } = new HashSet<int>();

	public HashSet<int> EnteredDungeons { get; } = new HashSet<int>();

	public HashSet<long> RevivedCharacters { get; } = new HashSet<long>();

	public bool IsSolo
	{
		get
		{
			RaidRules.Mode mode = Rules.Mode;
			if ((uint)(mode - 2) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public int DisconnectWaitSeconds => _pvf.Integer("disconn member wait time");

	public IReadOnlyDictionary<long, Departure> Departures => new Dictionary<long, Departure>(departures);

	public IReadOnlyCollection<long> Released => released.Order().ToArray();

	public IReadOnlyDictionary<byte, int> FiendWarPartyAreas => _fiendPartyAreas;

	public IReadOnlyList<GroundDrop> GroundDrops => groundDrops.Select(CopyGround).ToArray();

	public RaidMapOrders.Snapshot MapOrders => mapOrders.Capture(PhaseIndex, State == Status.Fighting);

	public IReadOnlyCollection<long> MovieFinished => movieFinished.Order().ToArray();

	public DateTimeOffset? ResultStartedAt { get; private set; }

	public bool HasResult
	{
		get
		{
			bool flag = ResultStartedAt.HasValue;
			if (flag)
			{
				Status state = State;
				bool flag2 = (uint)(state - 3) <= 3u;
				flag = flag2;
			}
			return flag;
		}
	}

	public DateTimeOffset? MovieDeadline => ResultStartedAt?.AddSeconds(_pvf.Integers("movie end time")[PhaseIndex * 2 + ((State == Status.Failed) ? 1 : 0)]);

	public IReadOnlyDictionary<long, OzmaInnerVisit> OzmaInner => ozmaInner;

	public IReadOnlyDictionary<int, int> OzmaOrders => _ozmaOrders;

	public IReadOnlyDictionary<long, DungeonPotionUse> DungeonPotions => new Dictionary<long, DungeonPotionUse>(dungeonPotions);

	public IReadOnlyDictionary<int, int> PreyOrders => _preyOrders;

	public RecruitmentState? Recruitment { get; set; }

	public bool OpenAuction(RaidAuction auction)
	{
		if (State == Status.Succeeded && Auction == null && Pvf.HasAuction(Rules.Mode, Chaos))
		{
			PhaseReward? phaseReward = RewardFor(PhaseIndex);
			if ((object)phaseReward != null && phaseReward.Committed && auction.State == RaidAuction.Stage.Preview && !auction.Eligible.Any((long c) => !RewardEligible(c, PhaseIndex)))
			{
				Auction = new RaidAuction(auction.Capture());
				return true;
			}
		}
		return false;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, Key, Leader, Rules.Mode, Route, State, PhaseIndex, Deadline, PhaseStartedAt, Paid, _members.Values.Select((Member m) => new MemberCheckpoint(m.Account, m.Character, m.Party, m.DisconnectedAt, m.Clears.ToArray(), m.RetryAfter)
		{
			Connection = m.Connection,
			Expired = m.Expired,
			PreySlot = m.PreySlot,
			GroupRetryAfter = new Dictionary<int, DateTimeOffset>(m.GroupRetryAfter)
		}).ToArray(), new Dictionary<byte, long>(_captains), new Dictionary<byte, int>(_battles), Phase?.Capture())
		{
			MapOrders = MapOrders,
			RulesHash = _pvf.RulesFingerprint,
			RaidType = RaidType,
			Recruitment = CopyRecruitment(Recruitment),
			Rewards = CopyRewards(rewards),
			ResultStartedAt = ResultStartedAt,
			MovieFinished = MovieFinished.ToArray(),
			BattleDeadlines = new Dictionary<byte, DateTimeOffset>(_battleDeadlines),
			BattleCoins = new Dictionary<byte, int>(_battleCoins),
			PreyOrders = new Dictionary<int, int>(_preyOrders),
			Deaths = Deaths.ToArray(),
			ClearedDungeons = ClearedDungeons.ToArray(),
			EnteredDungeons = EnteredDungeons.ToArray(),
			RevivedCharacters = RevivedCharacters.ToArray(),
			Sanity = Sanity?.Capture(),
			OzmaInner = new Dictionary<long, OzmaInnerVisit>(ozmaInner),
			RaidDeadline = RaidDeadline,
			GroundDrops = GroundDrops.ToArray(),
			DungeonPotions = new Dictionary<long, DungeonPotionUse>(dungeonPotions),
			Departures = new Dictionary<long, Departure>(departures),
			Released = Released.ToArray(),
			Auction = Auction?.Capture(),
			OzmaOrders = new Dictionary<int, int>(_ozmaOrders),
			FiendWarPartyAreas = new Dictionary<byte, int>(_fiendPartyAreas),
			FiendWarRetreats = new Dictionary<long, int>(_fiendRetreats),
			FiendWarBasePlacements = new Dictionary<long, RaidTownPosition>(_fiendBasePlacements),
			FiendWarPlacements = new Dictionary<long, RaidTownPosition>(_fiendPlacements),
			FiendWarSinglePlayer = FiendWarSinglePlayer,
			SirocoSinglePlayer = SirocoSinglePlayer,
			DeliveryR168 = new Dictionary<long, Cn110LegacyRaidMemberDeliveryR168>(deliveryR168),
            AuctionProjectionR174 = new Dictionary<long, Cn110LegacyAuctionProjectionR174>(auctionProjectionR174),
			WorldDeliveryR170 = new Dictionary<long, Cn110LegacyRaidWorldDeliveryR170>(worldDeliveryR170),
			CombatResourceR294 = new Dictionary<long, Cn110LegacyRaidCombatResourceR294>(combatResourceR294),
			ProgressCommitR310 = new Dictionary<long, Cn110LegacyRaidProgressCommitR310>(progressCommitR310),
            CardCursorR430 = new Dictionary<long, Cn110LegacyRaidCardCursorR430>(cardCursorR430),
            ResultHeaderR490 = new Dictionary<long, Cn110LegacyRaidResultHeaderR490>(resultHeaderR490),
            AuctionWireR530 = auctionWireR530.ToDictionary(pair => pair.Key, pair => new Dictionary<string, Cn110RaidAuctionWireR530>(pair.Value)),
            WireIdentityR700 = wireIdentityR700.ToDictionary(pair => pair.Key, pair => new Dictionary<string, Cn110RaidWireIdentityR700>(pair.Value)),
			OzmaSinglePlayer = OzmaSinglePlayer
		};
	}

	public Checkpoint PaidStartCheckpoint(DateTimeOffset now)
	{
		if (State != Status.Preparing || Paid || now < Deadline)
		{
			throw new InvalidOperationException("Raid is not ready to pay.");
		}
		if ((object)_pendingPaidStart == null)
		{
			RaidRun raidRun = Restore(_pvf, Capture(), now, disconnect: false, SquadFriendly);
			if (!raidRun.StageStart(now))
			{
				throw new InvalidOperationException("Invalid paid start checkpoint.");
			}
			_pendingPaidStart = raidRun.Capture();
		}
		return JsonSerializer.Deserialize<Checkpoint>(JsonSerializer.SerializeToUtf8Bytes(_pendingPaidStart));
	}

	public static RaidRun Restore(PvfRaidCatalog pvf, Checkpoint saved, DateTimeOffset now, bool disconnect = true, RaidSquadFriendlyOptions? squadFriendly = null)
	{
		ValidateDeliveryState(pvf, saved);
		ValidateDeliveryR168(saved);
        ValidateAuctionProjectionR174(saved);
		ValidateWorldDeliveryR170(saved);
		ValidateCombatResourceR294(saved);
		ValidateProgressCommitR310(saved);
        ValidateCardCursorR430(saved);
        ValidateResultHeaderR490(saved);
        ValidateAuctionWireR530(saved);
        ValidateWireIdentityR700(saved);
		if (saved.OzmaSinglePlayer && (!pvf.IsOzma || saved.Mode != RaidRules.Mode.Normal || saved.Members.Length != 1))
		{
			throw new InvalidDataException("Invalid Ozma single-player checkpoint.");
		}
		bool flag = saved.SirocoSinglePlayer;
		if (flag)
		{
			bool flag2 = pvf.Kind != PvfRaidKind.Siroco;
			if (!flag2)
			{
				RaidRules.Mode mode = saved.Mode;
				bool flag3 = (uint)mode <= 1u;
				flag2 = !flag3;
			}
			flag = flag2 || saved.Members.Length != 1;
		}
		if (flag || ((object)saved.Phase != null && saved.Phase.SirocoSinglePlayer != saved.SirocoSinglePlayer))
		{
			throw new InvalidDataException("Invalid single-player Siroco admission");
		}
		if ((saved.FiendWarSinglePlayer && (!pvf.IsFiendWar || saved.Mode != RaidRules.Mode.Normal || saved.Members.Length != 1)) || ((object)saved.Phase != null && saved.Phase.FiendWarSinglePlayer != saved.FiendWarSinglePlayer))
		{
			throw new InvalidDataException("Invalid single-player Fiend War admission");
		}
		if (saved.Version != 1 || saved.RulesHash != pvf.RulesFingerprint || saved.RaidType != pvf.ClientRaidId || saved.Id == Guid.Empty || saved.Members.Length < 1 || saved.Members.Length > pvf.Integer("raid member max") || !Enum.IsDefined(saved.State) || saved.Members.Select((MemberCheckpoint m) => m.Character).Distinct().Count() != saved.Members.Length || saved.Members.Select((MemberCheckpoint m) => m.Account).Distinct().Count() != saved.Members.Length || !saved.Members.Any((MemberCheckpoint m) => m.Character == saved.Leader) || saved.Members.Any((MemberCheckpoint m) =>
		{
			bool flag4 = m.Account < 0 || m.Character <= 0 || m.Clears.Length != pvf.For(saved.Mode).Phases.Length || m.Clears.Any((int c) => c < 0) || m.Party > pvf.For(saved.Mode).MaximumParties || (m.Expired && (m.Party != 0 || !m.Disconnected.HasValue));
			if (!flag4)
			{
				bool flag8;
				if (pvf.IsPrey)
				{
					bool flag5;
					if (m.Party == 0)
					{
						flag5 = m.PreySlot != 0;
					}
					else
					{
						bool flag6 = m.PreySlot / 10 != m.Party;
						if (!flag6)
						{
							int num3 = m.PreySlot % 10;
							bool flag7 = ((num3 < 1 || num3 > 4) ? true : false);
							flag6 = flag7;
						}
						flag5 = flag6;
					}
					flag8 = flag5;
				}
				else
				{
					flag8 = m.PreySlot != 0;
				}
				flag4 = flag8;
			}
			return flag4;
		}) || (from m in saved.Members
			where m.PreySlot != 0
			select m.PreySlot).Distinct().Count() != saved.Members.Count((MemberCheckpoint m) => m.PreySlot != 0) || (from m in saved.Members
			where m.Party != 0
			group m by m.Party).Any((IGrouping<byte, MemberCheckpoint> g) => g.Count() > 4) || (saved.Paid && (saved.PhaseIndex < 0 || saved.PhaseIndex >= pvf.For(saved.Mode).Phases.Length || (object)saved.Phase == null)))
		{
			throw new InvalidDataException("Invalid Siroco checkpoint.");
		}
		MemberCheckpoint memberCheckpoint = saved.Members.Single((MemberCheckpoint m) => m.Character == saved.Leader);
		RaidRun raid = new RaidRun(pvf, saved.Mode, saved.Key, new Member(memberCheckpoint.Account, memberCheckpoint.Character, 0, 1L), saved.Route)
		{
			Id = saved.Id,
			State = saved.State,
			PhaseIndex = saved.PhaseIndex,
			Deadline = saved.Deadline,
			PhaseStartedAt = saved.PhaseStartedAt,
			Paid = saved.Paid,
			RaidDeadline = saved.RaidDeadline,
			ResultStartedAt = saved.ResultStartedAt,
			Recruitment = CopyRecruitment(saved.Recruitment),
			FiendWarSinglePlayer = saved.FiendWarSinglePlayer,
			SirocoSinglePlayer = saved.SirocoSinglePlayer,
			OzmaSinglePlayer = saved.OzmaSinglePlayer,
			SquadFriendly = squadFriendly ?? RaidSquadFriendlyOptions.Official
		};
		foreach (KeyValuePair<int, PhaseReward> item in CopyRewards(saved.Rewards))
		{
			raid.rewards.Add(item.Key, item.Value);
		}
		raid.movieFinished.UnionWith(saved.MovieFinished);
		raid.released.UnionWith(saved.Released);
		raid.RestoreDeliveryR168(saved.DeliveryR168);
        raid.RestoreAuctionProjectionR174(saved.AuctionProjectionR174);
		raid.RestoreWorldDeliveryR170(saved.WorldDeliveryR170);
		raid.RestoreCombatResourceR294(saved.CombatResourceR294);
		raid.RestoreProgressCommitR310(saved.ProgressCommitR310);
        raid.RestoreCardCursorR430(saved.CardCursorR430);
        raid.RestoreResultHeaderR490(saved.ResultHeaderR490);
        raid.RestoreAuctionWireR530(saved.AuctionWireR530);
        raid.RestoreWireIdentityR700(saved.WireIdentityR700);
		foreach (KeyValuePair<long, Departure> departure in saved.Departures)
		{
			raid.departures.Add(departure.Key, departure.Value);
		}
		if (!raid.ResultStartedAt.HasValue && saved.State == Status.PhaseResult)
		{
			raid.ResultStartedAt = saved.Deadline.AddSeconds(-pvf.Integers("movie end time")[saved.PhaseIndex * 2]);
		}
		else
		{
			flag = !raid.ResultStartedAt.HasValue;
			if (flag)
			{
				Status state = saved.State;
				bool flag2 = (uint)(state - 4) <= 2u;
				flag = flag2;
			}
			if (flag)
			{
				RaidRun raidRun = raid;
				RaidPhase.Checkpoint phase = saved.Phase;
				raidRun.ResultStartedAt = (((object)phase != null) ? DateTimeOffset.FromUnixTimeMilliseconds(phase.Now) : saved.PhaseStartedAt);
			}
		}
		raid._members.Clear();
		raid.Deaths.UnionWith(saved.Deaths);
		raid.ClearedDungeons.UnionWith(saved.ClearedDungeons);
		raid.EnteredDungeons.UnionWith(saved.EnteredDungeons);
		raid.RevivedCharacters.UnionWith(saved.RevivedCharacters);
		MemberCheckpoint[] members = saved.Members;
		foreach (MemberCheckpoint memberCheckpoint2 in members)
		{
			Member member = new Member(memberCheckpoint2.Account, memberCheckpoint2.Character, memberCheckpoint2.Party, disconnect ? 0 : memberCheckpoint2.Connection)
			{
				Clears = new int[raid.Rules.Phases.Length],
				DisconnectedAt = (memberCheckpoint2.Expired ? memberCheckpoint2.Disconnected : (disconnect ? new DateTimeOffset?(memberCheckpoint2.Disconnected ?? now) : memberCheckpoint2.Disconnected)),
				RetryAfter = memberCheckpoint2.RetryAfter,
				Expired = memberCheckpoint2.Expired,
				PreySlot = memberCheckpoint2.PreySlot
			};
			memberCheckpoint2.Clears.CopyTo(member.Clears, 0);
			raid._members.Add(memberCheckpoint2.Character, member);
			foreach (KeyValuePair<int, DateTimeOffset> retry in memberCheckpoint2.GroupRetryAfter)
			{
				if (!pvf.IsOzma || retry.Key <= 0 || !raid.Rules.Phases.SelectMany((RaidRules.Phase p) => p.Dungeons).Any((RaidRules.Dungeon d) => d.RetryGroup == retry.Key))
				{
					throw new InvalidDataException("Invalid Ozma retry group.");
				}
				member.GroupRetryAfter.Add(retry.Key, retry.Value);
			}
		}
		raid.RestoreDungeonPotions(saved.DungeonPotions);
		foreach (KeyValuePair<byte, long> captain in saved.Captains)
		{
			if (raid.Find(captain.Value)?.Party != captain.Key || captain.Key == 0)
			{
				throw new InvalidDataException("Invalid Siroco captain.");
			}
			raid._captains.Add(captain.Key, captain.Value);
		}
		foreach (KeyValuePair<byte, int> b in saved.Battles)
		{
			if (saved.Paid && saved.State == Status.Fighting && b.Key != 0 && saved.Members.Any((MemberCheckpoint m) => m.Party == b.Key && !m.Expired))
			{
				RaidPhase.Checkpoint? phase2 = saved.Phase;
				if ((object)phase2 != null)
				{
					byte[]? valueOrDefault = phase2.Occupants.GetValueOrDefault(b.Value);
					if (((valueOrDefault != null) ? new bool?(valueOrDefault.Contains(b.Key)) : ((bool?)null)) == true)
					{
						raid._battles.Add(b.Key, b.Value);
						continue;
					}
				}
			}
			throw new InvalidDataException("Raid battle ownership differs from phase occupancy.");
		}
		if ((object)saved.Phase != null && saved.State == Status.Fighting && saved.Phase.Occupants.Any((KeyValuePair<int, byte[]> p) => p.Value.Any((byte team) => saved.Battles.GetValueOrDefault(team) != p.Key)))
		{
			throw new InvalidDataException("Raid phase contains an unowned battle.");
		}
		foreach (KeyValuePair<byte, DateTimeOffset> battleDeadline in saved.BattleDeadlines)
		{
			if (!saved.Battles.ContainsKey(battleDeadline.Key))
			{
				throw new InvalidDataException("Raid deadline has no battle.");
			}
			raid._battleDeadlines.Add(battleDeadline.Key, battleDeadline.Value);
		}
		foreach (KeyValuePair<byte, int> battleCoin in saved.BattleCoins)
		{
			if (!saved.Battles.ContainsKey(battleCoin.Key) || battleCoin.Value < 0)
			{
				throw new InvalidDataException("Invalid battle coin checkpoint.");
			}
			raid._battleCoins.Add(battleCoin.Key, battleCoin.Value);
		}
		foreach (KeyValuePair<byte, int> position in saved.FiendWarPartyAreas)
		{
			if (!pvf.IsFiendWar || position.Key == 0 || position.Key > raid.Rules.MaximumParties || !pvf.FiendWarVariant(raid.IsSolo).Areas.Any((FiendWarRules.Area a) => a.Id == position.Value))
			{
				throw new InvalidDataException("Invalid Fiend War team location.");
			}
			raid._fiendPartyAreas.Add(position.Key, position.Value);
		}
		foreach (KeyValuePair<long, int> fiendWarRetreat in saved.FiendWarRetreats)
		{
			if (!pvf.IsFiendWar || fiendWarRetreat.Value < 0 || (object)raid.Find(fiendWarRetreat.Key) == null)
			{
				throw new InvalidDataException("Invalid Fiend War retreat history.");
			}
			raid._fiendRetreats.Add(fiendWarRetreat.Key, fiendWarRetreat.Value);
		}
		foreach (KeyValuePair<long, RaidTownPosition> fiendWarBasePlacement in saved.FiendWarBasePlacements)
		{
			if (!pvf.IsFiendWar || (object)raid.Find(fiendWarBasePlacement.Key) == null || fiendWarBasePlacement.Value.TownId != pvf.FiendWarVariant(raid.IsSolo).Town || fiendWarBasePlacement.Value.AreaId != pvf.FiendWarVariant(raid.IsSolo).WaitingArea)
			{
				throw new InvalidDataException("Invalid Fiend War base placement.");
			}
			raid._fiendBasePlacements.Add(fiendWarBasePlacement.Key, fiendWarBasePlacement.Value);
		}
		foreach (KeyValuePair<long, RaidTownPosition> position2 in saved.FiendWarPlacements)
		{
			flag = !pvf.IsFiendWar || (object)raid.Find(position2.Key) == null || position2.Value.TownId != pvf.FiendWarVariant(raid.IsSolo).Town;
			if (!flag)
			{
				int num = position2.Value.AreaId;
				bool flag2 = (uint)num <= 1u;
				flag = !flag2 && !pvf.FiendWarVariant(raid.IsSolo).Areas.Any((FiendWarRules.Area a) => a.Id == position2.Value.AreaId);
			}
			if (flag)
			{
				throw new InvalidDataException("Invalid Fiend War character position.");
			}
			raid._fiendPlacements.Add(position2.Key, position2.Value);
		}
		OzmaSanity sanity = raid.Sanity;
		if (sanity != null)
		{
			OzmaSanity.Snapshot sanity2 = saved.Sanity;
			if ((object)sanity2 == null)
			{
				throw new InvalidDataException("Ozma checkpoint has no sanity state.");
			}
			sanity.Restore(sanity2, raid._members.Keys.ToHashSet());
		}
		if ((object)saved.Phase != null)
		{
			raid.Phase = RaidPhase.Restore(raid.Rules.Phases[saved.PhaseIndex], saved.Route, saved.Phase, raid.SquadFriendly);
		}
		RaidAuction.Checkpoint auction = saved.Auction;
		if ((object)auction != null)
		{
			Status state = saved.State;
			flag = (uint)(state - 6) <= 1u;
			if (flag && pvf.HasAuction(saved.Mode, raid.Chaos) && saved.PhaseIndex == raid.Rules.Phases.Length - 1)
			{
				PhaseReward? phaseReward = raid.RewardFor(saved.PhaseIndex);
				if ((object)phaseReward != null && phaseReward.Committed && !auction.Eligible.Any((long c) => !raid.RewardEligible(c, saved.PhaseIndex)) && (saved.State != Status.Closed || auction.State == RaidAuction.Stage.Complete))
				{
					raid.Auction = new RaidAuction(auction);
					goto IL_1215;
				}
			}
			throw new InvalidDataException("Legacy auction differs from earned final result");
		}
		goto IL_1215;
		IL_1215:
		foreach (KeyValuePair<int, int> ozmaOrder in saved.OzmaOrders)
		{
			if (pvf.IsOzma && ozmaOrder.Key >= 0 && ozmaOrder.Key < raid.Rules.MaximumParties)
			{
				RaidPhase? phase3 = raid.Phase;
				if (phase3 != null && phase3.States.ContainsKey(ozmaOrder.Value) && pvf.SelectableDungeon(saved.Mode, ozmaOrder.Value))
				{
					raid._ozmaOrders.Add(ozmaOrder.Key, ozmaOrder.Value);
					continue;
				}
			}
			throw new InvalidDataException("Invalid Ozma raid order.");
		}
		foreach (KeyValuePair<int, int> preyOrder in saved.PreyOrders)
		{
			if (pvf.IsPrey && preyOrder.Key >= 0 && preyOrder.Key < raid.Rules.MaximumParties)
			{
				int? num2 = raid.Phase?.PreyAreaDungeon(preyOrder.Value);
				if (num2.HasValue && num2.GetValueOrDefault() > 0)
				{
					raid._preyOrders.Add(preyOrder.Key, preyOrder.Value);
					continue;
				}
			}
			throw new InvalidDataException("Invalid Prey raid order.");
		}
		raid.RestoreOzmaInner(saved.OzmaInner);
		raid.mapOrders.Restore(raid.RaidType, raid.PhaseIndex, saved.MapOrders);
		raid.ValidateGround(saved.GroundDrops);
		raid.groundDrops.AddRange(saved.GroundDrops.Select(CopyGround));
		if (disconnect)
		{
			byte[] array = raid._battles.Keys.ToArray();
			foreach (byte party in array)
			{
				raid.Retreat(party, now, penalty: false);
			}
		}
		return raid;
	}

	public bool CanRevive(long owner, int dungeon, DateTimeOffset now)
	{
		if (State == Status.Fighting && now < Deadline)
		{
			Member member = Find(owner);
			if ((object)member != null && _battles.GetValueOrDefault(member.Party) == dungeon && (!_battleDeadlines.TryGetValue(member.Party, out var value) || now < value))
			{
				return _battleCoins.GetValueOrDefault(member.Party) < _pvf.DungeonInteger(dungeon, "coin limit", int.MaxValue);
			}
		}
		return false;
	}

	public void CommitRevive(long owner)
	{
		Member member = Find(owner);
		if ((object)member == null || member.Party <= 0 || !_battles.ContainsKey(member.Party))
		{
			throw new InvalidOperationException("No owned raid battle to revive.");
		}
		_battleCoins[Find(owner).Party] = _battleCoins.GetValueOrDefault(Find(owner).Party) + 1;
		RevivedCharacters.Add(owner);
		Sanity?.Recover(owner, "revival coin");
	}

	public bool ClearedType(string type)
	{
		return Rules.Phases.SelectMany((RaidRules.Phase p) => p.Dungeons).Any((RaidRules.Dungeon d) => d.Type == type && ClearedDungeons.Contains(d.Id));
	}

	public RaidRun(PvfRaidCatalog pvf, RaidRules.Mode mode, uint key, Member leader, int route)
	{
		if (((route < 0 || route > 1) ? true : false) || key == 0 || leader.Account < 0 || leader.Character <= 0 || leader.Connection <= 0)
		{
			throw new ArgumentException("Invalid authenticated Siroco raid owner.");
		}
		_pvf = pvf;
		Rules = pvf.For(mode);
		Key = key;
		Route = route;
		Leader = leader.Character;
		_members.Add(leader.Character, leader with
		{
			Party = 0,
			Clears = new int[Rules.Phases.Length]
		});
		if (pvf.IsOzma)
		{
			Sanity = new OzmaSanity(pvf, IsSolo);
			Sanity.Add(leader.Character);
		}
	}

	public Member? Find(long character)
	{
		return _members.GetValueOrDefault(character);
	}

	public long PartyLeader(byte party)
	{
		return _captains.GetValueOrDefault(party);
	}

	public bool Close()
	{
		Status state = State;
		if ((uint)(state - 5) <= 1u)
		{
			RaidAuction auction = Auction;
			if ((auction == null || auction.State == RaidAuction.Stage.Complete) && !departures.Values.Any((Departure d) => !d.Saved))
			{
				State = Status.Closed;
				return true;
			}
		}
		return false;
	}

	public bool Add(long actor, Member member)
	{
		if (State != Status.Recruiting || actor != Leader || IsSolo || member.Account < 0 || member.Character <= 0 || member.Connection <= 0 || _members.Count >= _pvf.Integer("raid member max") || _members.Values.Any((Member m) => m.Account == member.Account || m.Character == member.Character || m.Connection == member.Connection))
		{
			return false;
		}
		_members.Add(member.Character, member with
		{
			Party = 0,
			Clears = new int[Rules.Phases.Length]
		});
		Sanity?.Add(member.Character);
		return true;
	}

	public bool Assign(long actor, long character, byte party)
	{
		bool flag = actor != Leader;
		if (!flag)
		{
			bool flag2;
			switch (State)
			{
			case Status.Recruiting:
			case Status.Fighting:
			case Status.Intermission:
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag || !_members.TryGetValue(character, out Member member) || party > (IsSolo ? 1 : Rules.MaximumParties) || member.Expired || _battles.ContainsKey(member.Party) || _battles.ContainsKey(party) || (party != 0 && Enumerable.Count(_members.Values, (Member m) => m.Character != character && m.Party == party) >= 4))
		{
			return false;
		}
		byte preySlot = (byte)((_pvf.IsPrey && party != 0) ? ((member.Party == party && member.PreySlot != 0) ? member.PreySlot : (from s in Enumerable.Range(party * 10 + 1, 4)
			select (byte)s).First((byte s) => !_members.Values.Any((Member m) => m.Character != character && m.PreySlot == s))) : 0);
		_members[character] = member with
		{
			Party = party,
			PreySlot = preySlot
		};
		if (member.Party != 0 && _captains.GetValueOrDefault(member.Party) == character)
		{
			Member member2 = _members.Values.FirstOrDefault((Member m) => m.Party == member.Party);
			if ((object)member2 == null)
			{
				_captains.Remove(member.Party);
			}
			else
			{
				_captains[member.Party] = member2.Character;
			}
		}
		if (party != 0)
		{
			_captains.TryAdd(party, character);
		}
		return true;
	}

	public bool AssignPrey(long actor, long character, byte slot)
	{
		bool flag = !_pvf.IsPrey;
		if (!flag)
		{
			bool flag2 = slot != 0;
			if (flag2)
			{
				int num = slot / 10;
				bool flag3 = ((num < 1 || num > 3) ? true : false);
				bool flag4 = flag3;
				if (!flag4)
				{
					int num2 = slot % 10;
					bool flag5 = ((num2 < 1 || num2 > 4) ? true : false);
					flag4 = flag5;
				}
				flag2 = flag4;
			}
			flag = flag2;
		}
		if (flag || (slot != 0 && _members.Values.Any((Member m) => m.Character != character && m.PreySlot == slot)) || !Assign(actor, character, (byte)(slot / 10)))
		{
			return false;
		}
		_members[character].PreySlot = slot;
		return true;
	}

	public bool Transfer(long actor, long target)
	{
		if (actor != Leader || State != Status.Recruiting || !_members.TryGetValue(target, out Member value) || value.DisconnectedAt.HasValue)
		{
			return false;
		}
		Leader = target;
		return true;
	}

	public bool Remove(long actor, long target)
	{
		if (Paid)
		{
			if (actor == Leader || actor == target)
			{
				return ReleaseCompletedMember(target);
			}
			return false;
		}
		Status state = State;
		bool flag = ((state == Status.Recruiting || (uint)(state - 5) <= 1u) ? true : false);
		if (!flag || (actor != Leader && actor != target) || !_members.Remove(target, out Member removed))
		{
			return false;
		}
		Sanity?.Remove(target);
		if (_captains.GetValueOrDefault(removed.Party) == target)
		{
			Member member = _members.Values.FirstOrDefault((Member m) => m.Party == removed.Party);
			if ((object)member == null)
			{
				_captains.Remove(removed.Party);
			}
			else
			{
				_captains[removed.Party] = member.Character;
			}
		}
		if (_members.Count == 0)
		{
			State = Status.Closed;
		}
		else if (Leader == target)
		{
			Leader = _members.Values.OrderBy((Member m) => m.Character).First().Character;
		}
		return true;
	}

	public bool ReleaseCompletedMember(long owner)
	{
		Status state = State;
		bool flag = (uint)(state - 5) <= 1u;
		if ((!flag && (State != Status.PhaseResult || PhaseIndex != Rules.Phases.Length - 1)) || !_members.TryGetValue(owner, out Member member))
		{
			return false;
		}
		_members[owner] = member with
		{
			Party = 0,
			PreySlot = 0
		};
		if (member.Party != 0 && _captains.GetValueOrDefault(member.Party) == owner)
		{
			Member member2 = _members.Values.FirstOrDefault((Member m) => m.Party == member.Party && !m.Expired);
			if ((object)member2 == null)
			{
				_captains.Remove(member.Party);
			}
			else
			{
				_captains[member.Party] = member2.Character;
			}
		}
		if (Leader == owner)
		{
			Member member3 = _members.Values.FirstOrDefault((Member m) => m.Party != 0 && !m.Expired);
			if ((object)member3 != null)
			{
				Leader = member3.Character;
			}
		}
		return true;
	}

	public bool Prepare(long actor, DateTimeOffset now)
	{
		int minimumMembers = (AllowSmallGroupStart || IsSolo || FiendWarSinglePlayer || SirocoSinglePlayer || OzmaSinglePlayer)
			? 1
			: _pvf.Integer("raid start minimum member");
		if (actor != Leader || State != Status.Recruiting || _members.Count < minimumMembers || _members.Values.Any((Member m) => m.DisconnectedAt.HasValue))
		{
			return false;
		}
		if (_members.Count == 1 && _members[Leader].Party == 0)
		{
			Assign(Leader, Leader, 1);
		}
		if (_members.Values.Any((Member m) => m.Party == 0))
		{
			return false;
		}
		State = Status.Preparing;
		Deadline = now.AddSeconds(_pvf.Integer((_pvf.IsPrey && IsSolo) ? "single start delay time" : "start delay time"));
		return true;
	}

	public void CancelPreparation()
	{
		if (State == Status.Preparing && !Paid)
		{
			State = Status.Recruiting;
			_pendingPaidStart = null;
		}
	}

	public bool CommitStart(DateTimeOffset now)
	{
		if (State == Status.Preparing && !(now < Deadline) && !Paid)
		{
			Checkpoint pendingPaidStart = _pendingPaidStart;
			if ((object)pendingPaidStart != null && !_members.Values.Any((Member m) => m.DisconnectedAt.HasValue))
			{
				Paid = true;
				RaidDeadline = pendingPaidStart.RaidDeadline;
				OzmaSanity sanity = Sanity;
				if (sanity != null)
				{
					OzmaSanity.Snapshot sanity2 = pendingPaidStart.Sanity;
					if ((object)sanity2 != null)
					{
						sanity.Restore(sanity2, _members.Keys.ToHashSet());
					}
				}
				BeginPhase(pendingPaidStart.PhaseIndex, pendingPaidStart.PhaseStartedAt, RaidPhase.Restore(Rules.Phases[0], Route, pendingPaidStart.Phase, SquadFriendly));
				Deadline = pendingPaidStart.Deadline;
				_pendingPaidStart = null;
				if (_pvf.IsFiendWar)
				{
					FiendWarStart();
				}
				return true;
			}
		}
		return false;
	}

	private bool StageStart(DateTimeOffset now)
	{
		if (State != Status.Preparing || now < Deadline || Paid || _members.Values.Any((Member m) => m.DisconnectedAt.HasValue))
		{
			return false;
		}
		Paid = true;
		if (_pvf.IsPrey)
		{
			RaidDeadline = now.AddSeconds(SquadFriendly.EffectiveRaidDurationSeconds(_pvf.Integer("phase total time over")));
		}
		else if ((_pvf.IsOzma || _pvf.IsFiendWar) && IsSolo)
		{
			RaidDeadline = now.AddSeconds(SquadFriendly.EffectiveRaidDurationSeconds(_pvf.Integer("single raid time over")));
		}
		BeginPhase(0, now);
		if (_pvf.IsFiendWar)
		{
			FiendWarStart();
		}
		return true;
	}

	private void BeginPhase(int index, DateTimeOffset now, RaidPhase? prepared = null)
	{
		_ozmaOrders.Clear();
		_preyOrders.Clear();
		ozmaInner.Clear();
		mapOrders.Reset(index);
		PhaseIndex = index;
		PhaseStartedAt = now;
		ResultStartedAt = null;
		movieFinished.Clear();
		RaidPhase phase = Phase;
		IReadOnlyDictionary<string, int> previous = ((!_pvf.IsOzma && !_pvf.IsPrey) ? null : phase?.Symbols);
		if (prepared == null && phase == null && index == 0 && _pvf.IsOzma && Rules.Mode == RaidRules.Mode.Normal)
		{
			RecruitmentState recruitment = Recruitment;
			if ((object)recruitment != null)
			{
				previous = new Dictionary<string, int> { ["fix difficulty"] = ((recruitment.Options.NativeOptions[4] == 1) ? 1 : 0) };
			}
		}
		Phase = prepared ?? new RaidPhase(Rules.Phases[index], Route, now, previous, squadFriendly: SquadFriendly);
		Phase.SquadFriendly = SquadFriendly;
		Phase.FiendWarSinglePlayer = FiendWarSinglePlayer;
		Phase.SirocoSinglePlayer = SirocoSinglePlayer;
		if (prepared == null)
		{
			Phase.CarryPreyRaidTimers(phase);
		}
		Deadline = RaidDeadline ?? now.AddSeconds(SquadFriendly.EffectiveRaidDurationSeconds(_pvf.Integers("phase time over")[index]));
		State = Status.Fighting;
		_battles.Clear();
		_battleDeadlines.Clear();
		_battleCoins.Clear();
		ApplyOzmaSanity(now);
	}

	public bool IsOzmaBattleTransfer(int from, int to)
	{
		if (_pvf.IsOzma && from != to)
		{
			if (!_pvf.OzmaArea(from) || (_pvf.OzmaAreaFor(to) != from && !_pvf.OzmaAreaHasGate(from, to)))
			{
				if (PhaseIndex == 1 && Rules.Phases[1].SharedBossDamage.ContainsKey(from) && !Rules.Phases[1].SharedBossDamage.ContainsKey(to))
				{
					return Rules.Phases[1].Dungeons.Any((RaidRules.Dungeon d) => d.Id == to);
				}
				return false;
			}
			return true;
		}
		return false;
	}

	public bool CanEnter(long actor, int dungeon, DateTimeOffset now)
	{
		if (State != Status.Fighting || now >= Deadline || !_members.TryGetValue(actor, out Member member) || member.Party == 0 || !_pvf.SelectableDungeon(Rules.Mode, dungeon) || !FiendWarCanEnter(actor, dungeon))
		{
			return false;
		}
		int valueOrDefault = _battles.GetValueOrDefault(member.Party);
		bool num;
		if (valueOrDefault == 0)
		{
			RaidPhase? phase = Phase;
			if (phase != null)
			{
				num = !phase.CanEnter(dungeon, member.Party);
				goto IL_0102;
			}
		}
		else if (IsOzmaBattleTransfer(valueOrDefault, dungeon))
		{
			RaidPhase? phase2 = Phase;
			if (phase2 != null)
			{
				num = !phase2.CanTransfer(valueOrDefault, dungeon, member.Party);
				goto IL_0102;
			}
		}
		goto IL_0104;
		IL_0102:
		if (!num)
		{
			Member[] source = (from m in _members.Values
				where m.Party == member.Party
				orderby m.Character
				select m).ToArray();
			if (PartyLeader(member.Party) == actor)
			{
				return source.All((Member m) => !m.DisconnectedAt.HasValue && now >= m.RetryAfter && (!_pvf.IsOzma || OzmaSinglePlayer || now >= m.GroupRetryAfter.GetValueOrDefault(Rules.Phases[PhaseIndex].Dungeons.Single((RaidRules.Dungeon d) => d.Id == dungeon).RetryGroup)) && (Sanity?.CanEnter(m.Character, _pvf.DamageSymbol(dungeon) != null) ?? true));
			}
			return false;
		}
		goto IL_0104;
		IL_0104:
		return false;
	}

	public bool Enter(long actor, int dungeon, DateTimeOffset now)
	{
		if (!CanEnter(actor, dungeon, now))
		{
			return false;
		}
		byte party = _members[actor].Party;
		RaidPhase.Checkpoint checkpoint = (_battles.TryGetValue(party, out var value) ? Phase.Capture() : null);
		if ((object)checkpoint != null)
		{
			Phase.Leave(value, party);
		}
		if (!Phase.Enter(dungeon, party))
		{
			if ((object)checkpoint != null)
			{
				Phase = RaidPhase.Restore(Rules.Phases[PhaseIndex], Route, checkpoint, SquadFriendly);
			}
			return false;
		}
		ApplyOzmaSanity(now);
		_battles[party] = dungeon;
		_battleCoins[party] = 0;
		EnteredDungeons.Add(dungeon);
		foreach (Member item in _members.Values.Where((Member m) => m.Party == party))
		{
			Sanity?.Enter(item.Character, _pvf.DamageSymbol(dungeon) != null);
		}
		int num = (_pvf.IsFiendWar ? _pvf.FiendWarVariant(IsSolo).Areas.Single((FiendWarRules.Area a) => a.Dungeon == dungeon).LimitSeconds : _pvf.DungeonInteger(dungeon, "limit time"));
		if (num > 0)
		{
			_battleDeadlines[party] = now.AddSeconds(SquadFriendly.EffectiveLegacyDungeonLimitSeconds(num));
		}
		else
		{
			_battleDeadlines.Remove(party);
		}
		return true;
	}

	public bool Complete(byte party, int dungeon, IReadOnlySet<long> participants, DateTimeOffset now)
	{
		if (State != Status.Fighting || now >= Deadline || _battles.GetValueOrDefault(party) != dungeon || participants.Count == 0 || participants.Any((long c) => !_members.TryGetValue(c, out Member value) || value.Party != party) || (!Phase.Cleared && !Phase.CompleteDungeon(dungeon, party)))
		{
			return false;
		}
		foreach (long participant in participants)
		{
			_members[participant].Clears[PhaseIndex]++;
		}
		ApplyOzmaSanity(now);
		ClearedDungeons.Add(dungeon);
		ClearOzmaInner(party);
		_battles.Remove(party);
		_battleDeadlines.Remove(party);
		_battleCoins.Remove(party);
		SynchronizePhase(now);
		return true;
	}

	public bool SynchronizePhase(DateTimeOffset now)
	{
		ApplyLegacyEvictions(now);
		ApplyOzmaSanity(now);
		if (State == Status.Fighting)
		{
			RaidPhase? phase = Phase;
			if (phase != null && phase.Cleared)
			{
				if (_pvf.IsOzma)
				{
					foreach (KeyValuePair<byte, int> item2 in _battles.Where((KeyValuePair<byte, int> keyValuePair2) => Phase.States.GetValueOrDefault(keyValuePair2.Value) == "clear"))
					{
						var (party, item) = item2;
						foreach (Member item3 in _members.Values.Where((Member m) => m.Party == party && !m.Expired))
						{
							item3.Clears[PhaseIndex]++;
						}
						ClearedDungeons.Add(item);
					}
				}
				_battles.Clear();
				_battleDeadlines.Clear();
				_battleCoins.Clear();
				ozmaInner.Clear();
				State = Status.PhaseResult;
				BeginResult(now);
				Deadline = now.AddSeconds(_pvf.Integers("movie end time")[PhaseIndex * 2]);
				return true;
			}
		}
		return false;
	}

	public bool Retreat(byte party, DateTimeOffset now, bool penalty, bool forced = false)
	{
		if (State != Status.Fighting || !_battles.TryGetValue(party, out var dungeon))
		{
			return false;
		}
		ApplyOzmaSanity(now);
		_battles.Remove(party);
		ClearOzmaInner(party);
		Phase.Leave(dungeon, party, forced);
		if (_pvf.IsFiendWar)
		{
			_fiendPartyAreas[party] = _pvf.FiendWarVariant(IsSolo).WaitingArea;
		}
		foreach (Member item in _members.Values.Where((Member m) => m.Party == party))
		{
			Sanity?.Recover(item.Character, "return village");
		}
		_battleDeadlines.Remove(party);
		_battleCoins.Remove(party);
		if (penalty)
		{
			RaidRules.Dungeon dungeon2 = Rules.Phases[PhaseIndex].Dungeons.Single((RaidRules.Dungeon d) => d.Id == dungeon);
			int num = dungeon2.RetrySeconds;
			if (num == 0)
			{
				num = _pvf.Integers("revival time")[PhaseIndex];
			}
			foreach (Member item2 in _members.Values.Where((Member m) => m.Party == party))
			{
				int retrySeconds = _pvf.IsFiendWar ? FiendWarRetreatPenalty(item2.Character) : ((_pvf.IsOzma && dungeon2.RetryGroup > 0) ? _pvf.Integers("revival time")[PhaseIndex] : num);
				item2.RetryAfter = now.AddSeconds(SquadFriendly.EffectiveRetreatRetrySeconds(retrySeconds));
				if (_pvf.IsOzma && !OzmaSinglePlayer && dungeon2.RetryGroup > 0)
				{
					item2.GroupRetryAfter[dungeon2.RetryGroup] = now.AddSeconds(SquadFriendly.EffectiveRetreatRetrySeconds(dungeon2.RetrySeconds));
				}
			}
		}
		ReconcileFiendWarRetreat(dungeon, now);
		ApplyLegacyEvictions(now);
		return true;
	}

	public void Advance(DateTimeOffset now, bool rewardsCommitted = false)
	{
		RaidPhase phase = Phase;
		bool active;
		if (phase != null)
		{
			Status state = State;
			active = (uint)(state - 2) <= 2u;
			phase.ReconcilePreyMerchant(active, now);
		}
		if (State == Status.Intermission)
		{
			DateTimeOffset? raidDeadline = RaidDeadline;
			if (raidDeadline.HasValue)
			{
				DateTimeOffset valueOrDefault = raidDeadline.GetValueOrDefault();
				if (now >= valueOrDefault)
				{
					Fail(now);
				}
			}
		}
		if (State == Status.Fighting)
		{
			byte[] array = (from p in _battleDeadlines
				where now >= p.Value
				select p.Key).ToArray();
			foreach (byte party in array)
			{
				Retreat(party, now, penalty: true, forced: true);
			}
			Phase.Advance((now < Deadline) ? now : Deadline);
			ApplyLegacyEvictions(now);
			if (Phase.FiendWarFailed || Phase.PreyFailed)
			{
				Fail(now);
			}
			if (!SynchronizePhase(now) && now >= Deadline)
			{
				Fail(now);
			}
		}
		FinishElapsedMovies(now);
		active = (State == Status.PhaseResult) & rewardsCommitted;
		if (active)
		{
			bool flag = now >= Deadline;
			if (!flag)
			{
				PvfRaidKind kind = _pvf.Kind;
				bool flag2 = (uint)kind <= 1u;
				flag = flag2 && _members.Values.All((Member m) => m.Expired || Released.Contains(m.Character) || movieFinished.Contains(m.Character));
			}
			active = flag;
		}
		if (active)
		{
			EndMovie(now, rewardsCommitted);
		}
		if (State == Status.Intermission && now >= Deadline)
		{
			BeginPhase(PhaseIndex + 1, now);
		}
		ApplyOzmaSanity(now);
	}

	public bool EndMovie(DateTimeOffset now, bool rewardsCommitted)
	{
		if (State != Status.PhaseResult || !rewardsCommitted)
		{
			return false;
		}
		State = ((PhaseIndex == Rules.Phases.Length - 1) ? Status.Succeeded : Status.Intermission);
		Phase?.ReconcilePreyMerchant(State == Status.Intermission, now);
		Deadline = ((State == Status.Intermission) ? now.AddSeconds(_pvf.Integer("phase break time")) : now);
		return true;
	}

	public bool Continue(long actor, DateTimeOffset now)
	{
		if (actor == Leader && State == Status.Intermission && _members.Values.Any((Member m) => !m.Expired))
		{
			DateTimeOffset? raidDeadline = RaidDeadline;
			if (raidDeadline.HasValue)
			{
				DateTimeOffset valueOrDefault = raidDeadline.GetValueOrDefault();
				if (now >= valueOrDefault)
				{
					goto IL_009b;
				}
			}
			if (!_members.Values.Any((Member m) => !m.Expired && m.DisconnectedAt.HasValue))
			{
				BeginPhase(PhaseIndex + 1, now);
				return true;
			}
		}
		goto IL_009b;
		IL_009b:
		return false;
	}

	public bool RewardEligible(long owner, int phase)
	{
		if (phase >= 0 && phase < Rules.Phases.Length && _members.TryGetValue(owner, out Member value))
		{
			if (!_pvf.IsPrey)
			{
				return value.Clears[phase] >= Rules.Phases[phase].RequiredClears;
			}
			if (phase == Rules.Phases.Length - 1)
			{
				return value.Clears.Sum() >= _pvf.Integer("total minimal dungeon clear count");
			}
			return false;
		}
		return false;
	}

	public void Fail(DateTimeOffset? now = null)
	{
		Status state = State;
		if ((state == Status.Fighting || state == Status.Intermission) ? true : false)
		{
			State = Status.Failed;
			BeginResult(now ?? Phase.Now);
			Phase?.ReconcilePreyMerchant(active: false);
			_battles.Clear();
			_battleDeadlines.Clear();
			_battleCoins.Clear();
			ozmaInner.Clear();
		}
	}

	public bool Disconnect(long owner, long connection, DateTimeOffset now)
	{
		if (!_members.TryGetValue(owner, out Member value) || value.Connection != connection || value.DisconnectedAt.HasValue)
		{
			return false;
		}
		value.DisconnectedAt = now;
		return true;
	}

	public byte[] ExpireDisconnected(DateTimeOffset now)
	{
		if (_members.Count == 0)
		{
			return Array.Empty<byte>();
		}
		Member[] array = _members.Values.Where((Member m) =>
		{
			if (!m.Expired)
			{
				DateTimeOffset? disconnectedAt = m.DisconnectedAt;
				if (disconnectedAt.HasValue)
				{
					DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
					return now >= valueOrDefault.AddSeconds(DisconnectWaitSeconds);
				}
			}
			return false;
		}).ToArray();
		byte[] array2 = (from m in array
			select m.Party into p
			where p != 0
			select p).Distinct().ToArray();
		byte[] array3 = array2;
		foreach (byte party in array3)
		{
			Retreat(party, now, penalty: false);
		}
		Member[] array4 = array;
		foreach (Member member in array4)
		{
			_members[member.Character] = member with
			{
				Party = 0,
				PreySlot = 0,
				Expired = true
			};
		}
		array3 = array2;
		foreach (byte party2 in array3)
		{
			Member member2 = (from m in _members.Values
				where m.Party == party2 && !m.Expired
				orderby m.DisconnectedAt.HasValue, m.Character
				select m).FirstOrDefault();
			if ((object)member2 == null)
			{
				_captains.Remove(party2);
			}
			else
			{
				_captains[party2] = member2.Character;
			}
		}
		if (_members.TryGetValue(Leader, out Member value) && value.Expired)
		{
			Member member3 = (from m in _members.Values
				where !m.Expired
				orderby m.DisconnectedAt.HasValue, m.Character
				select m).FirstOrDefault();
			if ((object)member3 != null)
			{
				Leader = member3.Character;
			}
		}
		if (_members.Values.All((Member m) => m.Expired))
		{
			Fail(now);
		}
		return array2;
	}

	public bool Reconnect(long account, long owner, long connection, DateTimeOffset now)
	{
		if (!released.Contains(owner) && _members.TryGetValue(owner, out Member value) && !value.Expired && value.Account == account)
		{
			DateTimeOffset? disconnectedAt = value.DisconnectedAt;
			if (disconnectedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
				if (connection > 0 && !(now >= valueOrDefault.AddSeconds(_pvf.Integer("disconn member wait time"))) && State != Status.Closed)
				{
					_members[owner] = value with
					{
						Connection = connection,
						DisconnectedAt = null
					};
					return true;
				}
			}
		}
		return false;
	}

	public bool WithdrawFiendWarMember(long character, RaidTownPosition position, DateTimeOffset now)
	{
		if (Pvf.IsFiendWar)
		{
			return WithdrawMember(character, position, now);
		}
		return false;
	}

	public bool WithdrawMember(long character, RaidTownPosition position, DateTimeOffset now)
	{
		if (released.Contains(character))
		{
			return departures[character].Position == position;
		}
		bool flag = !Paid;
		if (!flag)
		{
			Status state = State;
			bool flag2 = (((uint)(state - 1) <= 1u || state == Status.Intermission) ? true : false);
			flag = !flag2;
		}
		Member member = default;
		int num;
		if (!flag)
		{
			member = Find(character);
			if ((object)member != null && !member.Expired && position.TownId > 0)
			{
				num = ((position.AreaId < 0) ? 1 : 0);
				goto IL_0095;
			}
		}
		num = 1;
		goto IL_0095;
		IL_0095:
		bool flag3 = (byte)num != 0;
		if (!flag3)
		{
			int x = position.X;
			bool flag2 = ((x < 0 || x > 65535) ? true : false);
			flag3 = flag2;
		}
		bool flag4 = flag3;
		if (!flag4)
		{
			int x = position.Y;
			bool flag2 = ((x < 0 || x > 65535) ? true : false);
			flag4 = flag2;
		}
		if (flag4)
		{
			return false;
		}
		if (_battles.ContainsKey(member.Party))
		{
			Retreat(member.Party, now, penalty: true, forced: true);
		}
		_members[character] = member with
		{
			Party = 0,
			PreySlot = 0,
			Expired = true,
			DisconnectedAt = now
		};
		if (_captains.GetValueOrDefault(member.Party) == character)
		{
			Member member2 = (from m in _members.Values
				where m.Party == member.Party && !m.Expired
				orderby m.Character
				select m).FirstOrDefault();
			if ((object)member2 == null)
			{
				_captains.Remove(member.Party);
			}
			else
			{
				_captains[member.Party] = member2.Character;
			}
		}
		if (Leader == character)
		{
			Member member3 = _members.Values.FirstOrDefault((Member m) => !m.Expired);
			if ((object)member3 != null)
			{
				Leader = member3.Character;
			}
		}
		if (_members.Values.All((Member m) => m.Expired))
		{
			Fail(now);
		}
		released.Add(character);
		departures.Add(character, new Departure(position)
		{
			Withdrawn = true
		});
		return true;
	}

	public bool DetachCompletedMember(long character, RaidTownPosition position)
	{
		if (released.Contains(character))
		{
			return departures[character].Position == position;
		}
		bool flag = position.TownId <= 0 || position.AreaId < 0;
		if (!flag)
		{
			int x = position.X;
			bool flag2 = ((x < 0 || x > 65535) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			int x = position.Y;
			bool flag2 = ((x < 0 || x > 65535) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			return false;
		}
		if (State == Status.Failed)
		{
			goto IL_00bc;
		}
		if (PhaseIndex == Rules.Phases.Length - 1)
		{
			PhaseReward? phaseReward = RewardFor(PhaseIndex);
			if ((object)phaseReward != null && phaseReward.Committed)
			{
				goto IL_00bc;
			}
		}
		goto IL_00d3;
		IL_00bc:
		if (MovieFinished.Contains(character) && ReleaseCompletedMember(character))
		{
			released.Add(character);
			departures.Add(character, new Departure(position));
			return true;
		}
		goto IL_00d3;
		IL_00d3:
		return false;
	}

	public bool SaveDeparture(long character)
	{
		if (!departures.TryGetValue(character, out Departure value))
		{
			return false;
		}
		departures[character] = value with
		{
			Saved = true
		};
		return true;
	}

	private void ApplyLegacyEvictions(DateTimeOffset now)
	{
		if (applyingEvictions || State != Status.Fighting || Phase == null || Phase.Cleared)
		{
			return;
		}
		applyingEvictions = true;
		try
		{
			for (int i = 0; i < 100; i++)
			{
				RaidPhase.Effect[] array = Phase.TakeEffects((RaidPhase.Effect e) =>
				{
					switch (e.Kind)
					{
					case "kick out dungeon":
					case "kick out dungeon no penalty":
					case "kick out character":
						return true;
					default:
						return false;
					}
				});
				if (array.Length == 0)
				{
					return;
				}
				RaidPhase.Effect[] array2 = array;
				foreach (RaidPhase.Effect effect in array2)
				{
					byte[] array3 = (from b in _battles
						where effect.Kind == "kick out character" || b.Value == effect.Dungeon
						select b.Key).ToArray();
					foreach (byte party in array3)
					{
						Retreat(party, now, effect.Kind != "kick out dungeon no penalty", forced: true);
					}
				}
			}
			throw new InvalidOperationException("Legacy raid eviction cycle exceeded its bound.");
		}
		finally
		{
			applyingEvictions = false;
		}
	}

	private void ReconcileFiendWarRetreat(int dungeon, DateTimeOffset now)
	{
		if (!Pvf.IsFiendWar || IsSolo || fiendRetreatInProgress || !Pvf.FiendWarVariant(guide: false).Areas.Any((FiendWarRules.Area a) => a.Dungeon == dungeon && a.Roles.Any((string r) => (r == "top boss area" || r == "bot boss area") ? true : false)))
		{
			return;
		}
		fiendRetreatInProgress = true;
		try
		{
			HashSet<int> bosses = (from a in Pvf.FiendWarVariant(guide: false).Areas
				where a.Roles.Any((string r) => (r == "top boss area" || r == "bot boss area") ? true : false)
				select a.Dungeon).ToHashSet();
			byte[] array = (from p in _battles
				where bosses.Contains(p.Value)
				select p.Key).ToArray();
			foreach (byte party in array)
			{
				Retreat(party, now, penalty: true, forced: true);
			}
		}
		finally
		{
			fiendRetreatInProgress = false;
		}
	}

	private void ApplyFiendWarEffects(DateTimeOffset now)
	{
		if (!Pvf.IsFiendWar || State != Status.Fighting || Phase == null)
		{
			return;
		}
		RaidPhase.Effect[] array = Phase.TakeEffects((RaidPhase.Effect e) => e.Kind == "kick out dungeon");
		foreach (RaidPhase.Effect effect in array)
		{
			byte[] array2 = (from p in _battles
				where p.Value == effect.Dungeon
				select p.Key).ToArray();
			foreach (byte party in array2)
			{
				Retreat(party, now, penalty: true, forced: true);
			}
		}
	}

	public void RememberFiendWarPosition(long character, RaidTownPosition placement)
	{
		if (Pvf.IsFiendWar && Paid)
		{
			Member member = Find(character);
			if ((object)member != null && member.Party > 0 && placement.TownId == Pvf.FiendWarVariant(IsSolo).Town && placement.AreaId == FiendWarAreaFor(member.Party))
			{
				_fiendPlacements[character] = placement;
			}
		}
	}

	public void RememberFiendWarBase(long character, RaidTownPosition placement)
	{
		if (!Pvf.IsFiendWar || Paid || State != Status.Recruiting || (object)Find(character) == null || placement.TownId != Pvf.FiendWarVariant(IsSolo).Town || placement.AreaId != Pvf.FiendWarVariant(IsSolo).WaitingArea)
		{
			throw new InvalidOperationException("Fiend War base requires the owned pre-start waiting room.");
		}
		_fiendBasePlacements[character] = placement;
	}

	public RaidTownPosition FiendWarReturnPlacement(long character, RaidTownPosition previous)
	{
		if (Pvf.IsFiendWar && Paid)
		{
			Member member = Find(character);
			if ((object)member != null && member.Party > 0)
			{
				int num = FiendWarAreaFor(member.Party);
				RaidTownPosition value = default;
				bool flag = State == Status.Fighting && num == Pvf.FiendWarVariant(IsSolo).WaitingArea && _fiendPlacements.TryGetValue(character, out value);
				if (flag)
				{
					int areaId = value.AreaId;
					bool flag2 = (uint)areaId <= 1u;
					flag = flag2;
				}
				if (flag)
				{
					return value;
				}
				if (num == Pvf.FiendWarVariant(IsSolo).WaitingArea && _fiendBasePlacements.TryGetValue(character, out RaidTownPosition value2))
				{
					return value2;
				}
				if (!_fiendPlacements.TryGetValue(character, out RaidTownPosition value3) || value3.AreaId != num)
				{
					return previous with
					{
						TownId = Pvf.FiendWarVariant(IsSolo).Town,
						AreaId = num
					};
				}
				return value3;
			}
		}
		return previous;
	}

	public int FiendWarAreaFor(byte party)
	{
		bool flag = Pvf.IsFiendWar;
		if (flag)
		{
			Status state = State;
			bool flag2 = ((state == Status.PhaseResult || (uint)(state - 5) <= 2u) ? true : false);
			flag = flag2;
		}
		if (!flag)
		{
			return _fiendPartyAreas.GetValueOrDefault(party, Pvf.IsFiendWar ? Pvf.FiendWarVariant(IsSolo).WaitingArea : 0);
		}
		return Pvf.FiendWarVariant(IsSolo).WaitingArea;
	}

	public bool VisitFiendWarTown(long character, int from, RaidTownPosition destination, DateTimeOffset now)
	{
		if (Pvf.IsFiendWar && State == Status.Fighting && !(now >= Deadline))
		{
			Member member = Find(character);
			if ((object)member != null && member.Party > 0 && !member.Expired && !member.DisconnectedAt.HasValue && !_battles.ContainsKey(member.Party) && !(now < member.RetryAfter))
			{
				FiendWarRules.Variant variant = Pvf.FiendWarVariant(IsSolo);
				if (destination.TownId != variant.Town || FiendWarAreaFor(member.Party) != variant.WaitingArea)
				{
					return false;
				}
				bool flag = _fiendPlacements.TryGetValue(character, out RaidTownPosition value);
				if (flag)
				{
					int areaId = value.AreaId;
					bool flag2 = (uint)areaId <= 1u;
					flag = flag2;
				}
				int num = (flag ? value.AreaId : variant.WaitingArea);
				if (from != num || (destination.AreaId != from && (from != variant.WaitingArea || destination.AreaId != 1) && (from != 1 || (destination.AreaId != 0 && destination.AreaId != variant.WaitingArea)) && (from != 0 || destination.AreaId != 1)))
				{
					return false;
				}
				_fiendPlacements[character] = destination;
				return true;
			}
		}
		return false;
	}

	public bool CanMoveFiendWar(long actor, int destination, DateTimeOffset now)
	{
		if (Pvf.IsFiendWar && State == Status.Fighting && !(now >= Deadline))
		{
			Member member = Find(actor);
			if ((object)member != null && member.Party > 0 && !member.Expired && !member.DisconnectedAt.HasValue && !_battles.ContainsKey(member.Party) && !(now < member.RetryAfter) && Phase != null && Phase.FiendWarCanMove(FiendWarAreaFor(member.Party), destination))
			{
				FiendWarRules.Area area = Pvf.FiendWarVariant(IsSolo).Areas.Single((FiendWarRules.Area a) => a.Id == destination);
				if (Enumerable.Count(Members, (Member m) => m.Character != actor && !m.Expired && m.Party != 0 && FiendWarAreaFor(m.Party) == destination) < area.MemberMax)
				{
					return !Phase.FiendWarAreas[destination].Fighting;
				}
				return false;
			}
		}
		return false;
	}

	public bool MoveFiendWar(long actor, int destination, DateTimeOffset now)
	{
		if (!CanMoveFiendWar(actor, destination, now))
		{
			return false;
		}
		Member member = Find(actor);
		byte oldParty = member.Party;
		byte b = (from m in Members
			where m.Character != actor && m.Party != 0 && !m.Expired && !m.DisconnectedAt.HasValue && !_battles.ContainsKey(m.Party) && FiendWarAreaFor(m.Party) == destination
			select m.Party).Distinct().FirstOrDefault((byte p) => Enumerable.Count(Members, (Member m) => m.Party == p) < 4);
		if (b == 0)
		{
			b = ((Enumerable.Count(Members, (Member m) => m.Party == oldParty) == 1) ? oldParty : (from p in Enumerable.Range(1, Rules.MaximumParties)
				select (byte)p).FirstOrDefault((byte p) => Members.All((Member m) => m.Party != p)));
		}
		if (b == 0 || (b != oldParty && !Assign(Leader, actor, b)))
		{
			return false;
		}
		_fiendPartyAreas[b] = destination;
		if (Members.All((Member m) => m.Party != oldParty))
		{
			_fiendPartyAreas.Remove(oldParty);
		}
		return true;
	}

	private bool FiendWarCanEnter(long actor, int dungeon)
	{
		if (Pvf.IsFiendWar)
		{
			Member member = Find(actor);
			if ((object)member != null && member.Party > 0)
			{
				return Pvf.FiendWarVariant(IsSolo).Areas.Any((FiendWarRules.Area a) => a.Id == FiendWarAreaFor(member.Party) && a.Dungeon == dungeon && Phase.FiendWarHasEncounter(a.Id));
			}
			return false;
		}
		return true;
	}

	private void FiendWarStart()
	{
		_fiendPartyAreas.Clear();
		foreach (byte item in Members.Select((Member m) => m.Party).Distinct())
		{
			_fiendPartyAreas.Add(item, Pvf.FiendWarVariant(IsSolo).WaitingArea);
		}
	}

	private int FiendWarRetreatPenalty(long character)
	{
		int[] array = (from r in Pvf.Rows("die imprison time", 1)
			select r[0]).ToArray();
		int valueOrDefault = _fiendRetreats.GetValueOrDefault(character);
		_fiendRetreats[character] = checked(valueOrDefault + 1);
		return array[Math.Min(valueOrDefault, array.Length - 1)];
	}

	public void AddGroundDrops(byte party, int dungeon, string encounter, int room, int layer, ushort monster, IReadOnlyList<GroundDrop> drops)
	{
		if (State != Status.Fighting || _battles.GetValueOrDefault(party) != dungeon || string.IsNullOrWhiteSpace(encounter) || room < 0 || layer < -1 || monster == 0 || drops.Any((GroundDrop d) =>
		{
			if (d.Phase == PhaseIndex && d.Party == party && d.Dungeon == dungeon && !(d.Encounter != encounter) && d.Room == room && d.Layer == layer && d.Monster == monster && !d.PickedSlot.HasValue)
			{
				Member member = Find(d.Character);
				if ((object)member != null && !member.Expired && !member.DisconnectedAt.HasValue)
				{
					return member.Party != party;
				}
			}
			return true;
		}) || groundDrops.Any((GroundDrop d) => d.Encounter == encounter && d.Room == room && d.Layer == layer && d.Monster == monster))
		{
			throw new InvalidDataException("Legacy loot is not owned by a new battle death");
		}
		ValidateGround(groundDrops.Concat(drops).ToArray());
		groundDrops.AddRange(drops.Select(CopyGround));
	}

	public bool PickGround(long actor, long connection, string encounter, int room, int layer, uint key, short slot)
	{
		Status state = State;
		bool flag = (uint)(state - 2) <= 1u;
		if (flag && slot >= 0)
		{
			Member member = Find(actor);
			if ((object)member != null && !member.Expired && !member.DisconnectedAt.HasValue && member.Connection == connection)
			{
				int num = groundDrops.FindIndex((GroundDrop d) => d.Key == key && d.Character == actor && d.Encounter == encounter && d.Phase == PhaseIndex && d.Party == member.Party && d.Room == room && d.Layer == layer && !d.PickedSlot.HasValue);
				if (num < 0)
				{
					return false;
				}
				groundDrops[num] = groundDrops[num] with
				{
					PickedSlot = slot
				};
				return true;
			}
		}
		return false;
	}

	private void ValidateGround(IReadOnlyList<GroundDrop> drops)
	{
		if (drops.Count > 65535 || drops.Select((GroundDrop d) => d.Key).Distinct().Count() != drops.Count || drops.Any((GroundDrop d) =>
		{
			uint key = d.Key;
			bool flag = ((key == 0 || key == uint.MaxValue) ? true : false);
			if (!flag && (object)Find(d.Character) != null && !string.IsNullOrWhiteSpace(d.Encounter) && d.Encounter.Length <= 256 && d.Phase >= 0 && d.Phase < Rules.Phases.Length && d.Party != 0 && d.Party <= Rules.MaximumParties && Rules.Phases[d.Phase].Dungeons.Any((RaidRules.Dungeon r) => r.Id == d.Dungeon) && d.Room >= 0 && d.Layer >= -1 && d.Monster != 0 && d.Core.Length == 212)
			{
				short? pickedSlot = d.PickedSlot;
				if ((!pickedSlot.HasValue || pickedSlot.GetValueOrDefault() >= 0) && BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) != uint.MaxValue)
				{
					if (BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) == 0)
					{
						return BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(6)) == 0;
					}
					return false;
				}
			}
			return true;
		}))
		{
			throw new InvalidDataException("Invalid owned legacy ground loot");
		}
	}

	private static GroundDrop CopyGround(GroundDrop d)
	{
		return d with
		{
			Core = d.Core.ToArray()
		};
	}

	public bool SetMapOrder(long actor, RaidMapOrderCn115.Order order)
	{
		if (actor == Leader)
		{
			Member member = Find(actor);
			if ((object)member != null && !member.Expired && !member.DisconnectedAt.HasValue && State == Status.Fighting)
			{
				return mapOrders.Apply(RaidType, PhaseIndex, order);
			}
		}
		return false;
	}

	private void BeginResult(DateTimeOffset now)
	{
		ResultStartedAt = now;
		movieFinished.Clear();
	}

	public bool FinishMovie(long character)
	{
		if (HasResult)
		{
			Member member = Find(character);
			if ((object)member != null && !member.Expired && !member.DisconnectedAt.HasValue && member.Connection > 0)
			{
				movieFinished.Add(character);
				return true;
			}
		}
		return false;
	}

	public void FinishElapsedMovies(DateTimeOffset now)
	{
		if (!HasResult)
		{
			return;
		}
		DateTimeOffset? movieDeadline = MovieDeadline;
		if (movieDeadline.HasValue)
		{
			DateTimeOffset valueOrDefault = movieDeadline.GetValueOrDefault();
			if (now >= valueOrDefault)
			{
				movieFinished.UnionWith(_members.Keys);
			}
		}
	}

	private void ApplyOzmaSanity(DateTimeOffset now)
	{
		if (Sanity == null || Phase == null)
		{
			return;
		}
		HashSet<long> inDungeon = (from m in Members
			where _battles.TryGetValue(m.Party, out var value) && !_pvf.OzmaArea(value)
			select m.Character).ToHashSet();
		RaidPhase.Effect[] array = Phase.TakeEffects((RaidPhase.Effect e) =>
		{
			switch (e.Kind)
			{
			case "init sanity":
			case "set sanity max":
			case "sanity gage recovery":
			case "sanity gage recovery always":
			case "sanity gage full recovery":
				return true;
			default:
				return false;
			}
		});
		foreach (RaidPhase.Effect effect in array)
		{
			DateTimeOffset now2 = DateTimeOffset.FromUnixTimeMilliseconds(effect.AtMilliseconds);
			Sanity.Advance(now2, inDungeon);
			Sanity.Apply(effect, now2);
		}
		Sanity.Advance(now, inDungeon);
	}

	public bool ReportOzmaSymbol(long actor, int dungeon, int map, string name, int value, bool liveBoss)
	{
		if (_pvf.IsOzma && State == Status.Fighting && Phase != null)
		{
			Member member = Find(actor);
			if ((object)member != null && member.Party > 0 && !member.Expired && !member.DisconnectedAt.HasValue && _battles.GetValueOrDefault(member.Party) == dungeon)
			{
				if (name == "khazan hp")
				{
					if (liveBoss && Phase.Rules.Dungeons.Single((RaidRules.Dungeon d) => d.Id == dungeon).HpSymbol == "100000601 dgn hp" && value >= 0 && value <= 100 && value <= Phase.Symbol(name))
					{
						return Phase.ApplyBattleSymbol(name, value);
					}
					return false;
				}
				if (name == "counter success" && value == 1 && Phase.Symbol("ozma pattern counter start") == 1 && Phase.Symbol("ozma pattern counter total count") > 0 && ozmaInner.TryGetValue(actor, out OzmaInnerVisit value2) && value2.Special && value2.Pattern == "ozma pattern counter start" && value2.CounterStartedAt.HasValue && value2.CounterStartedAt == Phase.OzmaCounterStartedAt && value2.PatternGeneration == Phase.OzmaSpecialGeneration(value2.Pattern))
				{
					return Phase.PulseBattleSymbol(name);
				}
				if (ozmaInner.ContainsKey(actor))
				{
					return false;
				}
				if (!_pvf.OzmaBossMap(map))
				{
					return false;
				}
				if (name == _pvf.DamageSymbol(dungeon) && value >= 0 && value <= 10000)
				{
					int num = ((IsSolo && Phase.Symbol("ozma 2phase") == 0) ? _pvf.OzmaSoloExitHp(dungeon, map) : 0);
					if (num > 0)
					{
						value = Math.Min(value, Math.Max(0, Phase.Symbol("ozma hp") - num));
					}
					if (value >= Phase.Symbol(name))
					{
						return Phase.ApplyBattleSymbol(name, value);
					}
					return false;
				}
				if (name == $"ozma pattern emblem {member.Party}party end" && value == 1 && Phase.Symbol(name) == 0 && Phase.Symbol("ozma pattern emblem start") != 0 && (IsSolo || Phase.Symbol("ozma pattern emblem start") != member.Party))
				{
					return Phase.ApplyBattleSymbol(name, value);
				}
				bool flag = IsSolo;
				if (flag)
				{
					bool flag2 = (uint)(value - 1) <= 1u;
					flag = flag2;
				}
				if (flag && name.StartsWith("ozma pattern ", StringComparison.Ordinal) && name.EndsWith(" timer on", StringComparison.Ordinal) && value == Phase.Symbol(name) + 1)
				{
					if (Phase.Symbol(name.Substring(0, name.Length - 9) + " start") != 0)
					{
						return Phase.ApplyBattleSymbol(name, value);
					}
				}
				return false;
			}
		}
		return false;
	}

	public bool OzmaIndependentRooms(int dungeon)
	{
		if (_pvf.IsOzma)
		{
			if (!IsSolo)
			{
				return _pvf.DungeonInteger(dungeon, "individual map movement") != 0;
			}
			return true;
		}
		return false;
	}

	public bool IsOzmaInnerCell(byte x, byte y)
	{
		if (_pvf.IsOzma)
		{
			return Enumerable.Range(0, 4).SelectMany((int slot) => new int[2][]
			{
				_pvf.OzmaInnerGrid(IsSolo, special: false, (byte)slot),
				_pvf.OzmaInnerGrid(IsSolo, special: true, (byte)slot)
			}).Any((int[] p) => p[0] == x && p[1] == y);
		}
		return false;
	}

	public bool EnterOzmaInner(long actor, int dungeon, int map, byte slot, int fromRoom, int fromLayer, byte fromX, byte fromY, int innerRoom, byte x, byte y, int spawnX, int spawnY, DateTimeOffset now)
	{
		if (State == Status.Fighting && Phase != null && OzmaIndependentRooms(dungeon) && slot <= 3)
		{
			Member member = Find(actor);
			if ((object)member != null && member.Party > 0 && !member.Expired && !member.DisconnectedAt.HasValue && _battles.GetValueOrDefault(member.Party) == dungeon && !ozmaInner.ContainsKey(actor) && fromRoom >= 0 && fromLayer >= -1 && innerRoom >= 0 && !IsOzmaInnerCell(fromX, fromY))
			{
				string text = new string[2] { "ozma pattern counter start", "ozma pattern bwhall start" }.FirstOrDefault((string s) => Phase.Symbol(s) != 0);
				int[] array = _pvf.OzmaInnerGrid(IsSolo, special: true, slot);
				bool flag = _pvf.OzmaBossMap(map) && text != null && array[0] == x && array[1] == y;
				int[] array2 = (flag ? array : _pvf.OzmaInnerGrid(IsSolo, special: false, slot));
				if (array2[0] != x || array2[1] != y || array2[2] != spawnX || array2[3] != spawnY || (!flag && !Sanity.EnterInnerWorld(actor)))
				{
					return false;
				}
				ozmaInner.Add(actor, new OzmaInnerVisit(dungeon, fromRoom, fromLayer, fromX, fromY, innerRoom, now.AddSeconds(_pvf.Sanity(flag ? "special ego in chaos map time" : "ego in chaos map time").Single()), flag, flag ? text : "", flag ? Phase.OzmaSpecialGeneration(text) : 0, flag ? Phase.OzmaCounterStartedAt : ((long?)null)));
				return true;
			}
		}
		return false;
	}

	public bool OzmaSpecialEnded(OzmaInnerVisit visit, DateTimeOffset now)
	{
		if (visit.Special)
		{
			RaidPhase phase = Phase;
			if (phase != null)
			{
				if (phase.Symbol(visit.Pattern) != 0 && !(now >= visit.Deadline) && phase.OzmaSpecialGeneration(visit.Pattern) == visit.PatternGeneration)
				{
					if (visit.Pattern == "ozma pattern counter start")
					{
						return visit.CounterStartedAt != phase.OzmaCounterStartedAt;
					}
					return false;
				}
				return true;
			}
		}
		return false;
	}

	public bool OzmaInnerExpired(OzmaInnerVisit visit, DateTimeOffset now)
	{
		if (!visit.Special)
		{
			return now > visit.Deadline.AddMilliseconds(_pvf.Sanity("ego in chaos map return mercy time").Single());
		}
		return false;
	}

	public bool ExitOzmaInner(long actor, byte x, byte y, int spawnX, int spawnY, bool cleared, DateTimeOffset now)
	{
		if (ozmaInner.TryGetValue(actor, out OzmaInnerVisit value) && x == value.ReturnX && y == value.ReturnY && spawnX == 0 && spawnY == 0)
		{
			bool num;
			if (!value.Special)
			{
				if (!cleared)
				{
					goto IL_0052;
				}
				num = OzmaInnerExpired(value, now);
			}
			else
			{
				num = !OzmaSpecialEnded(value, now);
			}
			if (!num)
			{
				ozmaInner.Remove(actor);
				if (!value.Special)
				{
					Sanity.Recover(actor, "ego in chaos map clear");
				}
				return true;
			}
		}
		goto IL_0052;
		IL_0052:
		return false;
	}

	public bool RemoveOzmaInner(long actor)
	{
		return ozmaInner.Remove(actor);
	}

	private void ClearOzmaInner(byte party)
	{
		long[] array = ozmaInner.Keys.Where((long c) => Find(c)?.Party == party).ToArray();
		foreach (long key in array)
		{
			ozmaInner.Remove(key);
		}
	}

	private void RestoreOzmaInner(Dictionary<long, OzmaInnerVisit> visits)
	{
		foreach (var (num2, ozmaInnerVisit2) in visits)
		{
			bool num3;
			if (_pvf.IsOzma && State == Status.Fighting)
			{
				Member member = Find(num2);
				if ((object)member != null && member.Party > 0 && !member.Expired && _battles.GetValueOrDefault(member.Party) == ozmaInnerVisit2.Dungeon && OzmaIndependentRooms(ozmaInnerVisit2.Dungeon) && ozmaInnerVisit2.ReturnRoom >= 0 && ozmaInnerVisit2.ReturnLayer >= -1 && ozmaInnerVisit2.InnerRoom >= 0 && !IsOzmaInnerCell(ozmaInnerVisit2.ReturnX, ozmaInnerVisit2.ReturnY))
				{
					if (!ozmaInnerVisit2.Special)
					{
						if (ozmaInnerVisit2.Pattern.Length == 0)
						{
							num3 = !Sanity[num2].Exhausted;
							goto IL_010f;
						}
					}
					else if (RaidPhase.IsOzmaSpecialPattern(ozmaInnerVisit2.Pattern))
					{
						num3 = ozmaInnerVisit2.PatternGeneration <= 0;
						goto IL_010f;
					}
				}
			}
			goto IL_0111;
			IL_0111:
			throw new InvalidDataException("Invalid owned Ozma inner-world checkpoint");
			IL_010f:
			if (!num3)
			{
				ozmaInner.Add(num2, ozmaInnerVisit2);
				continue;
			}
			goto IL_0111;
		}
	}

	public bool SetOzmaOrder(long actor, int operation, int party, int dungeon)
	{
		bool flag = !_pvf.IsOzma || actor != Leader || State != Status.Fighting || Phase == null;
		if (!flag)
		{
			bool flag2 = ((operation < 0 || operation > 1) ? true : false);
			flag = flag2;
		}
		if (flag || party < 0 || party >= Rules.MaximumParties || !Phase.States.ContainsKey(dungeon) || !_pvf.SelectableDungeon(Rules.Mode, dungeon))
		{
			return false;
		}
		if (operation == 1)
		{
			if (_ozmaOrders.GetValueOrDefault(party) != dungeon)
			{
				return false;
			}
			return _ozmaOrders.Remove(party);
		}
		if (_ozmaOrders.GetValueOrDefault(party) == dungeon)
		{
			return false;
		}
		_ozmaOrders[party] = dungeon;
		return true;
	}

	public int DungeonPotionsRemaining(long actor, string encounter, int maximum)
	{
		if (!dungeonPotions.TryGetValue(actor, out DungeonPotionUse value) || value.Encounter != encounter)
		{
			return maximum;
		}
		if (value.Maximum != maximum)
		{
			throw new InvalidDataException("Legacy dungeon potion limit changed during its encounter");
		}
		return maximum - value.Used;
	}

	public bool UseDungeonPotion(long actor, long connection, int dungeon, string encounter, int maximum)
	{
		if (State == Status.Fighting && maximum >= 0 && !string.IsNullOrWhiteSpace(encounter) && encounter.Length <= 256)
		{
			Member member = Find(actor);
			if ((object)member != null && !member.Expired && !member.DisconnectedAt.HasValue && member.Connection == connection && _battles.GetValueOrDefault(member.Party) == dungeon)
			{
				if (maximum == 0)
				{
					return true;
				}
				int num = DungeonPotionsRemaining(actor, encounter, maximum);
				if (num <= 0)
				{
					return false;
				}
				dungeonPotions[actor] = new DungeonPotionUse(encounter, dungeon, maximum, maximum - num + 1);
				return true;
			}
		}
		return false;
	}

	private void RestoreDungeonPotions(IReadOnlyDictionary<long, DungeonPotionUse> saved)
	{
		foreach (KeyValuePair<long, DungeonPotionUse> item in saved)
		{
			var (num2, row) = item;
			if ((object)Find(num2) == null || string.IsNullOrWhiteSpace(row.Encounter) || row.Encounter.Length > 256 || !Rules.Phases.Any((RaidRules.Phase p) => p.Dungeons.Any((RaidRules.Dungeon d) => d.Id == row.Dungeon)) || row.Maximum <= 0 || row.Used < 1 || row.Used > row.Maximum)
			{
				throw new InvalidDataException("Invalid owned legacy dungeon potion usage");
			}
			dungeonPotions.Add(num2, row);
		}
	}

	public bool CompletePreyPreparation(DateTimeOffset now)
	{
		if (!_pvf.IsPrey || State != Status.Preparing || Paid || _members.Values.Any((Member m) => m.DisconnectedAt.HasValue))
		{
			return false;
		}
		if (now < Deadline)
		{
			Deadline = now;
		}
		return true;
	}

	public bool SetPreyOrder(long actor, int operation, int party, int area)
	{
		bool flag = !_pvf.IsPrey || actor != Leader || State != Status.Fighting || Phase == null || party < 0 || party >= Rules.MaximumParties;
		if (!flag)
		{
			bool flag2 = (uint)(operation - 1) <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		if (operation == 2)
		{
			if (area == 0)
			{
				return _preyOrders.Remove(party);
			}
			return false;
		}
		if (Phase.PreyAreaDungeon(area) == 0 || _preyOrders.GetValueOrDefault(party) == area)
		{
			return false;
		}
		_preyOrders[party] = area;
		return true;
	}

	public PhaseReward? RewardFor(int phase)
	{
		if (!rewards.TryGetValue(phase, out PhaseReward value))
		{
			return null;
		}
		return new PhaseReward(value.Draw.ToArray(), value.Plan.ToArray(), value.Committed);
	}

	public bool SaveRewardDraw(byte[] payload)
	{
		bool flag = State != Status.PhaseResult;
		if (!flag)
		{
			int num = payload.Length;
			bool flag2 = ((num > 524288 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return false;
		}
		if (rewards.TryGetValue(PhaseIndex, out PhaseReward value))
		{
			return ((ReadOnlySpan<byte>)value.Draw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)payload);
		}
		rewards.Add(PhaseIndex, new PhaseReward(payload.ToArray(), Array.Empty<byte>(), Committed: false));
		return true;
	}

	public bool CommitPhaseReward(byte[] plan)
	{
		bool flag = State != Status.PhaseResult;
		if (!flag)
		{
			int num = plan.Length;
			bool flag2 = ((num > 2097152 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag || !rewards.TryGetValue(PhaseIndex, out PhaseReward value))
		{
			return false;
		}
		if (value.Committed)
		{
			return ((ReadOnlySpan<byte>)value.Plan.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)plan);
		}
		rewards[PhaseIndex] = value with
		{
			Plan = plan.ToArray(),
			Committed = true
		};
		return true;
	}

	private static RecruitmentState? CopyRecruitment(RecruitmentState? state)
	{
		if ((object)state != null)
		{
			return state with
			{
				Options = state.Options with
				{
					Title = state.Options.Title.ToArray(),
					NativeOptions = state.Options.NativeOptions.ToArray()
				},
				Seats = new Dictionary<long, byte>(state.Seats)
			};
		}
		return null;
	}

	private static Dictionary<int, PhaseReward> CopyRewards(IReadOnlyDictionary<int, PhaseReward> source)
	{
		return source.ToDictionary((KeyValuePair<int, PhaseReward> p) => p.Key, (KeyValuePair<int, PhaseReward> p) => new PhaseReward(p.Value.Draw.ToArray(), p.Value.Plan.ToArray(), p.Value.Committed));
	}

	private static void ValidateDeliveryState(PvfRaidCatalog pvf, Checkpoint saved)
	{
		bool flag = !saved.Released.ToHashSet().SetEquals(saved.Departures.Keys) || saved.Departures.Values.Any((Departure d) =>
		{
			bool flag5 = d.Position.TownId <= 0 || d.Position.AreaId < 0;
			if (!flag5)
			{
				int x = d.Position.X;
				bool flag6 = ((x < 0 || x > 65535) ? true : false);
				flag5 = flag6;
			}
			bool flag7 = flag5;
			if (!flag7)
			{
				int x = d.Position.Y;
				bool flag6 = ((x < 0 || x > 65535) ? true : false);
				flag7 = flag6;
			}
			return flag7;
		}) || saved.Released.Distinct().Count() != saved.Released.Length || saved.Released.Any((long c) =>
		{
			if (saved.Members.Any((MemberCheckpoint m) => m.Character == c && m.Party == 0))
			{
				if (!saved.Departures[c].Withdrawn)
				{
					return !saved.MovieFinished.Contains(c);
				}
				if (saved.Paid)
				{
					return !saved.Members.Any((MemberCheckpoint m) => m.Character == c && m.Expired && m.Disconnected.HasValue);
				}
				return true;
			}
			return true;
		});
		if (!flag)
		{
			bool flag2 = saved.Departures.Values.Any((Departure d) => !d.Withdrawn);
			if (flag2)
			{
				Status state = saved.State;
				bool flag3 = (((uint)state <= 2u || state == Status.Intermission) ? true : false);
				flag2 = flag3 || (saved.State != Status.Failed && saved.PhaseIndex != pvf.For(saved.Mode).Phases.Length - 1 && saved.State != Status.Closed);
			}
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid legacy raid result departure");
		}
		flag = saved.MovieFinished.Distinct().Count() != saved.MovieFinished.Length || saved.MovieFinished.Any((long c) => !saved.Members.Any((MemberCheckpoint m) => m.Character == c));
		if (!flag)
		{
			bool flag2 = saved.ResultStartedAt.HasValue;
			if (flag2)
			{
				bool flag3 = !saved.Paid || saved.ResultStartedAt < saved.PhaseStartedAt;
				if (!flag3)
				{
					Status state = saved.State;
					bool flag4 = (uint)state <= 2u;
					flag3 = flag4;
				}
				flag2 = flag3;
			}
			flag = flag2;
		}
		if (flag || (saved.MovieFinished.Length != 0 && !saved.ResultStartedAt.HasValue))
		{
			throw new InvalidDataException("Invalid legacy raid movie receipt");
		}
		RecruitmentState recruitment = saved.Recruitment;
		flag = (object)recruitment != null;
		if (flag)
		{
			bool flag2 = recruitment.Admission == Guid.Empty || recruitment.Key != saved.Key;
			if (!flag2)
			{
				ushort num = (ushort)recruitment.Key;
				bool flag4 = ((num == 0 || num == ushort.MaxValue) ? true : false);
				flag2 = flag4;
			}
			bool flag3 = flag2 || recruitment.Key != RaidRosterCn115.MakeKey((ushort)recruitment.Key, recruitment.Server, recruitment.Channel) || recruitment.Options.Raid != pvf.ClientRaidId || recruitment.Options.NativeOptions.Length != 6;
			if (!flag3)
			{
				int num2 = recruitment.Options.Title.Length;
				bool flag4 = ((num2 < 1 || num2 > 255) ? true : false);
				flag3 = flag4;
			}
			flag = flag3 || ((ReadOnlySpan<byte>)recruitment.Options.Title).Contains((byte)0) || !recruitment.Seats.Keys.ToHashSet().SetEquals(saved.Members.Select((MemberCheckpoint m) => m.Character)) || recruitment.Seats.Values.Distinct().Count() != saved.Members.Length || recruitment.Seats.Values.Any((byte s) => s >= pvf.Integer("raid member max"));
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid legacy raid recruitment checkpoint");
		}
		if (saved.Rewards.Any((KeyValuePair<int, PhaseReward> p) =>
		{
			bool flag5 = !saved.Paid || p.Key < 0 || p.Key > saved.PhaseIndex;
			if (!flag5)
			{
				int num3 = p.Value.Draw.Length;
				bool flag6 = ((num3 > 524288 || num3 == 0) ? true : false);
				flag5 = flag6;
			}
			return flag5 || p.Value.Plan.Length > 2097152 || p.Value.Committed != (p.Value.Plan.Length != 0);
		}))
		{
			throw new InvalidDataException("Invalid legacy raid phase rewards");
		}
	}
}
