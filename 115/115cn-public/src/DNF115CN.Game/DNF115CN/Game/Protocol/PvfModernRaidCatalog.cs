using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfModernRaidCatalog
{
	public sealed record EntryCost(uint Item, uint Count);

	public sealed record Dungeon(int Index, string? Type, string InitialState, int PartyMax, int? MemberRetryTime, int? RetryTimeGroup, string? HpSymbol, int? Hp);

	public sealed record Rule(PvfSection[] Trigger, PvfSection[] Behavior);

	public sealed record Location(int Index, int DungeonIndex, int[] Coordinates, string? Type, int? MaxPlayer, string? CreatableObject, int[] CreatableObjectIds, int[] MovableLocations, int[] OppositeLocations)
	{
		public string[] CreatableMonsters { get; set; } = Array.Empty<string>();
	}

	public sealed record Phase(int Index, string? Name, int? CoinLimit, int MinimalDungeonClearCount, Dungeon[] Dungeons, Rule[] Rules, Location[] Locations, string RulesFingerprint)
	{
		public PvfRaidSymbols Symbols { get; set; } = new PvfRaidSymbols(Array.Empty<PvfToken>());

		public int RaidId { get; set; }

		public PvfMistRaidBuffCatalog? MistBuffs { get; set; }

		public PvfMistMuHpLocks? MistMuHpLocks { get; set; }

		public PvfNabelCatalog.ModeScript? Nabel { get; set; }

		public PvfNabelCatalog? NabelRules { get; set; }

		public PvfInaeCatalog? Inae { get; set; }

		public int? InaeTimeLimitSeconds { get; set; }

		public int? InaeResetDay { get; set; }
	}

	public sealed record Entry(int Id, string Path, PvfRaidDirectoryCatalog.Family Family, int PhaseMax, int RaidMemberMax, int RaidStartMinimumMember, int[] WaitingRoom, int[] RecruitingRoom, int[] WaitingRoomNpcs, int RaidPartyMax, int? HardRaidPartyMax, int? HardLimitFame, int DisconnMemberWaitTime, int StartDelayTime, int? PhaseTimeOver, int? HardPhaseTimeOver, int? PhaseBreakTime, int[] MovieEndTime, int Retry, int WeeklyClearCount, int? HardWeeklyClearCount, int WeeklyRewardCount, int? BiddingRewardCount, int[] RevivalTime, Phase[] Phases, Location[] Locations, string RulesFingerprint)
	{
		public Phase[] HardPhases { get; set; } = Array.Empty<Phase>();

		public IReadOnlyDictionary<string, Phase[]> ModePhases { get; set; } = new Dictionary<string, Phase[]>();

		public PvfNabelCatalog? Nabel { get; set; }

		public PvfInaeCatalog? Inae { get; set; }

		public PvfRaidAuctionRules.Timing? AuctionTiming { get; set; }

		public int? AuctionProbability { get; set; }

		public IReadOnlyDictionary<string, PvfRaidAuctionRules.Weight[]> AuctionCounts { get; set; } = new Dictionary<string, PvfRaidAuctionRules.Weight[]>();

		public Lazy<Cn110WeeklyAuction?>? WeeklyAuction { get; set; }

		public int? ResetDay { get; set; }

		public int? PartyCoinLimit { get; set; }

        public IReadOnlyDictionary<int, uint> MonsterPieceRewards { get; init; } = new Dictionary<int, uint>();

		public int? MistMaxBeastCount { get; set; }

		public PvfMistMuHpLocks? MistMuHpLocks { get; set; }

		public PvfMistMuHpLocks? MistHardMuHpLocks { get; set; }

		public PvfMistRaidBuffCatalog? MistBuffs { get; set; }

		public int? PotionLimit { get; set; }

		public int? GuaranteePartyCoin { get; set; }

		public int? GuaranteePartyPotion { get; set; }

		public bool PartyCoinShare { get; set; }

		public PvfBakalNavigation? BakalNavigation { get; set; }

		public PvfBakalMonsterCatalog? BakalMonsters { get; set; }

		public PvfBakalEncounters? BakalEncounters { get; set; }

		public PvfRaidSymbols Symbols { get; set; } = new PvfRaidSymbols(Array.Empty<PvfToken>());

		public bool ExtendedParty { get; set; }

		public int PartyMemberMax
		{
			get
			{
				if (!ExtendedParty)
				{
					return 4;
				}
				return RaidMemberMax;
			}
		}

		public EntryCost[] EntryCosts { get; set; } = Array.Empty<EntryCost>();

		public EntryCost[] HardEntryCosts { get; set; } = Array.Empty<EntryCost>();

		public bool HasHardVariant
		{
			get
			{
				if (!HardRaidPartyMax.HasValue && !HardPhaseTimeOver.HasValue && !HardWeeklyClearCount.HasValue && !HardLimitFame.HasValue)
				{
					return HardPhases.Length != 0;
				}
				return true;
			}
		}

		public IReadOnlyList<EntryCost> CostsFor(bool hard)
		{
			if (!hard || HardEntryCosts.Length == 0)
			{
				return EntryCosts;
			}
			return HardEntryCosts;
		}

		public Phase[] PhasesFor(string difficulty)
		{
			if (!(difficulty == "normal"))
			{
				if (difficulty == "hard" && HasHardVariant)
				{
					return (HardPhases.Length == 0) ? Phases : HardPhases;
				}
				if (ModePhases.TryGetValue(difficulty, out Phase[] value))
				{
					return value;
				}
				throw new InvalidDataException("Unknown or unauthored modern raid difficulty");
			}
			return Phases;
		}
	}

	private readonly Dictionary<int, Entry> entries;

	public IReadOnlyDictionary<int, Entry> Entries => entries;

	internal void Register(Entry entry)
	{
		ArgumentNullException.ThrowIfNull(entry);
		entries[entry.Id] = entry;
	}

	public Entry this[int id]
	{
		get
		{
			if (!Entries.TryGetValue(id, out Entry value))
			{
				throw new KeyNotFoundException($"Unknown modern raid id {id}");
			}
			return value;
		}
	}

	public PvfModernRaidCatalog(Func<string, IReadOnlyList<PvfToken>> read, IEnumerable<PvfRaidDirectoryCatalog.Entry> directory, Func<PvfBakalNavigation>? bakalNavigation = null, Func<Entry, PvfBakalEncounters>? bakalEncounters = null, string? rewardFingerprint = null, PvfDungeonPotionCatalog? potions = null, Func<string, PvfCompiledTable>? compiled = null, Func<IEnumerable<string>>? inaeActionPaths = null, Func<string, bool>? weeklyAvailable = null)
	{
		ArgumentNullException.ThrowIfNull(read, "read");
		Dictionary<int, Entry> dictionary = new Dictionary<int, Entry>();
		foreach (PvfRaidDirectoryCatalog.Entry item in directory.Where((PvfRaidDirectoryCatalog.Entry e) => e.IsModernWorldRaid))
		{
			IReadOnlyList<PvfToken> readOnlyList = read(item.Path);
			IReadOnlyList<PvfToken> symbolTokens = read(item.Path + ".symbol");
			PvfBakalNavigation pvfBakalNavigation = ((item.Id != 8) ? null : bakalNavigation?.Invoke());
			PvfBakalMonsterCatalog pvfBakalMonsterCatalog = ((pvfBakalNavigation == null) ? null : new PvfBakalMonsterCatalog(read));
			PvfMistRaidBuffCatalog mistBuffs = ((item.Id == 11) ? new PvfMistRaidBuffCatalog(read("contents/2024/asrahanraid/etc/asrahanbuff.cos")) : null);
			Entry entry = Parse(item, readOnlyList) with
			{
				ResetDay = item.ResetDay,
                WeeklyAuction = item.Id is (8 or 11) && weeklyAvailable != null
                    ? new Lazy<Cn110WeeklyAuction?>(() => Cn110WeeklyAuction.TryLoad(item.Id, weeklyAvailable, read)) : null,
				BakalNavigation = pvfBakalNavigation,
				BakalMonsters = pvfBakalMonsterCatalog,
				MistBuffs = mistBuffs,
				Symbols = new PvfRaidSymbols(symbolTokens),
				PotionLimit = ((potions != null && potions.Raids.TryGetValue(item.Id, out var value)) ? new int?(value) : ((int?)null)),
				RulesFingerprint = Fingerprint(readOnlyList.Concat(symbolTokens).Concat((pvfBakalNavigation == null) ? Array.Empty<PvfToken>() : new PvfToken[2]
				{
					new PvfToken(6, 0, pvfBakalNavigation.Fingerprint),
					new PvfToken(6, 0, pvfBakalMonsterCatalog.Fingerprint)
				}).Concat((mistBuffs == null) ? Array.Empty<PvfToken>() : new PvfToken[1]
				{
					new PvfToken(6, 0, mistBuffs.Fingerprint)
				})
					.ToArray())
			};
			entry = entry with
			{
				Phases = entry.Phases.Select((Phase p) => BindSymbols(p, hard: false)).ToArray(),
				HardPhases = entry.HardPhases.Select((Phase p) => BindSymbols(p, hard: true)).ToArray()
			};
			if (item.Kind == PvfRaidDirectoryCatalog.Family.ArtificialGod)
			{
				entry = WithNabelModes(entry, read, (Phase p) => BindSymbols(p, hard: false));
			}
			if (item.Kind == PvfRaidDirectoryCatalog.Family.InaeDuskWar)
			{
				PvfInaeCatalog inae = new PvfInaeCatalog(read, entry.Locations.Select((Location l) => l.DungeonIndex).Distinct().ToArray(), compiled, inaeActionPaths?.Invoke());
				entry = entry with
				{
					Inae = inae,
					Phases = entry.Phases.Select((Phase p) => p with
					{
						Inae = inae,
						InaeTimeLimitSeconds = entry.PhaseTimeOver,
						InaeResetDay = entry.ResetDay,
						RulesFingerprint = Fingerprint(new _003C_003Ez__ReadOnlyArray<PvfToken>(new PvfToken[2]
						{
							new PvfToken(6, 0, p.RulesFingerprint),
							new PvfToken(6, 0, inae.Fingerprint)
						}))
					}).ToArray(),
					RulesFingerprint = Fingerprint(new _003C_003Ez__ReadOnlyArray<PvfToken>(new PvfToken[2]
					{
						new PvfToken(6, 0, entry.RulesFingerprint),
						new PvfToken(6, 0, inae.Fingerprint)
					}))
				};
			}
			if (item.Id == 8 && bakalEncounters != null)
			{
				PvfBakalEncounters pvfBakalEncounters = bakalEncounters(entry);
				entry = entry with
				{
					BakalEncounters = pvfBakalEncounters,
					RulesFingerprint = Fingerprint(new _003C_003Ez__ReadOnlyArray<PvfToken>(new PvfToken[2]
					{
						new PvfToken(6, 0, entry.RulesFingerprint),
						new PvfToken(6, 0, pvfBakalEncounters.Fingerprint)
					}))
				};
			}
			if (rewardFingerprint != null)
			{
				entry = entry with
				{
					RulesFingerprint = Fingerprint(new _003C_003Ez__ReadOnlyArray<PvfToken>(new PvfToken[2]
					{
						new PvfToken(6, 0, entry.RulesFingerprint),
						new PvfToken(6, 0, rewardFingerprint)
					}))
				};
			}
			if (potions != null)
			{
				entry = entry with
				{
					RulesFingerprint = Fingerprint(new _003C_003Ez__ReadOnlyArray<PvfToken>(new PvfToken[2]
					{
						new PvfToken(6, 0, entry.RulesFingerprint),
						new PvfToken(6, 0, potions.Fingerprint)
					}))
				};
			}
			if (!dictionary.TryAdd(item.Id, entry))
			{
				throw new InvalidDataException($"Duplicate modern raid id {item.Id}");
			}
			Phase BindSymbols(Phase phase, bool hard)
			{
				Phase phase2 = phase with
				{
					Symbols = entry.Symbols,
					RaidId = entry.Id,
					MistBuffs = mistBuffs,
					MistMuHpLocks = (hard ? entry.MistHardMuHpLocks : entry.MistMuHpLocks)
				};
				List<PvfToken> list = new List<PvfToken>();
				list.Add(new PvfToken(6, 0, phase.RulesFingerprint));
				list.AddRange(symbolTokens);
				list.AddRange((mistBuffs == null) ? Array.Empty<PvfToken>() : new PvfToken[1]
				{
					new PvfToken(6, 0, mistBuffs.Fingerprint)
				});
				PvfMistMuHpLocks pvfMistMuHpLocks = (hard ? entry.MistHardMuHpLocks : entry.MistMuHpLocks);
				list.AddRange((pvfMistMuHpLocks == null) ? Array.Empty<PvfToken>() : new PvfToken[1]
				{
					new PvfToken(6, 0, pvfMistMuHpLocks.Fingerprint)
				});
				phase2 = phase2 with { RulesFingerprint = Fingerprint(new _003C_003Ez__ReadOnlyList<PvfToken>(list)) };
				return phase2;
			}
		}
		entries = dictionary;
	}

	private static Entry WithNabelModes(Entry entry, Func<string, IReadOnlyList<PvfToken>> read, Func<Phase, Phase> bind)
	{
		PvfNabelCatalog nabel = new PvfNabelCatalog(read);
		string path = entry.Path;
		int length = ".etc".Length;
		string stem = path.Substring(0, path.Length - length);
		Entry entry2 = entry with
		{
			Nabel = nabel,
			Phases = entry.Phases.Select((Phase p) => Attach(p, "normal")).ToArray(),
			HardPhases = (from p in Load("hard")
				select Attach(p, "hard")).ToArray(),
			ModePhases = new Dictionary<string, Phase[]>(StringComparer.Ordinal)
			{
				["single"] = (from p in Load("single")
					select Attach(p, "single")).ToArray(),
				["match"] = (from p in Load("match")
					select Attach(p, "match")).ToArray()
			}
		};
		List<PvfToken> list = new List<PvfToken>();
		list.Add(new PvfToken(6, 0, entry.RulesFingerprint));
		list.Add(new PvfToken(6, 0, nabel.Fingerprint));
		list.AddRange(new string[3] { "hard", "single", "match" }.SelectMany((string mode) => read(stem + "_" + mode + ".etc")));
		entry2 = entry2 with { RulesFingerprint = Fingerprint(new _003C_003Ez__ReadOnlyList<PvfToken>(list)) };
		return entry2;
		Phase Attach(Phase phase, string mode)
		{
			return phase with
			{
				Nabel = nabel.Modes[mode],
				NabelRules = nabel,
				RulesFingerprint = Fingerprint(new _003C_003Ez__ReadOnlyArray<PvfToken>(new PvfToken[2]
				{
					new PvfToken(6, 0, phase.RulesFingerprint),
					new PvfToken(6, 0, nabel.Modes[mode].Fingerprint)
				}))
			};
		}
		Phase[] Load(string mode)
		{
			Phase[] array = (from p in PvfSpecialFields.Blocks(read(stem + "_" + mode + ".etc"), "phase").Select((IReadOnlyList<PvfToken> body, int index) => ParsePhase(index + 1, body))
				select (p.Locations.Length != 0) ? p : p with
				{
					Locations = entry.Locations
				}).ToArray();
			if (array.Length != entry.PhaseMax)
			{
				throw new InvalidDataException($"Artificial God {mode} phase count {array.Length} != phase max {entry.PhaseMax}");
			}
			return array.Select(bind).ToArray();
		}
	}

	private static Entry Parse(PvfRaidDirectoryCatalog.Entry source, IReadOnlyList<PvfToken> tokens)
	{
		int num = PvfSpecialFields.Integer(tokens, "phase max");
		Location[] locations = ParseLocations(tokens);
		Phase[] array = PvfSpecialFields.Blocks(tokens, "phase").Select((IReadOnlyList<PvfToken> body, int index) => WithWorld(ParsePhase(index + 1, body))).ToArray();
		Phase[] array2 = PvfSpecialFields.Blocks(tokens, "raid phase of hardmode").Select((IReadOnlyList<PvfToken> body, int index) => WithWorld(ParsePhase(index + 1, body))).ToArray();
		bool flag = source.Id == 11 || source.Kind == PvfRaidDirectoryCatalog.Family.ArtificialGod;
		if (!flag)
		{
			PvfRaidDirectoryCatalog.Family kind = source.Kind;
			bool flag2 = ((kind == PvfRaidDirectoryCatalog.Family.Bakal || kind == PvfRaidDirectoryCatalog.Family.InaeDuskWar) ? true : false);
			flag = flag2;
		}
		(PvfRaidAuctionRules.Timing, IReadOnlyDictionary<string, PvfRaidAuctionRules.Weight[]>) tuple = (flag ? PvfRaidAuctionRules.Parse(tokens) : default((PvfRaidAuctionRules.Timing, IReadOnlyDictionary<string, PvfRaidAuctionRules.Weight[]>)));
		int? auctionProbability = source.Kind == PvfRaidDirectoryCatalog.Family.ArtificialGod ? Cn110NabelAuction.HardProbability(tokens) : null;
		if (source.Kind == PvfRaidDirectoryCatalog.Family.InaeDuskWar)
		{
			int[] array3 = PvfSpecialFields.Integers(PvfSpecialFields.Blocks(tokens, "bidding system prob").SingleOrDefault() ?? throw new InvalidDataException("Missing Inae auction probability"), "difficulty");
			int num2 = default;
			int num3;
			if (array3 != null && array3.Length == 2 && array3[0] == 0)
			{
				num2 = array3[1];
				num3 = 1;
			}
			else
			{
				num3 = 0;
			}
			flag = num3 == 0;
			if (!flag)
			{
				bool flag2 = ((num2 < 0 || num2 > 10000) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Invalid Inae auction probability");
			}
			auctionProbability = num2;
		}
		if (array.Length != num)
		{
			throw new InvalidDataException($"Modern raid {source.Id} phase count {array.Length} != phase max {num}");
		}
		if (array2.Length != 0 && array2.Length != num)
		{
			throw new InvalidDataException($"Modern raid {source.Id} hard phase count differs from phase max {num}");
		}
		return new Entry(source.Id, source.Path, source.Kind, num, PvfSpecialFields.Integer(tokens, "raid member max"), PvfSpecialFields.OptionalInteger(tokens, "raid start minimum member").GetValueOrDefault(), OptionalIntegers(tokens, "waiting room"), OptionalIntegers(tokens, "recruiting room"), OptionalIntegers(tokens, "waiting room npc"), PvfSpecialFields.Integer(tokens, "raid party max"), PvfSpecialFields.OptionalInteger(tokens, "hard raid party max"), PvfSpecialFields.OptionalInteger(tokens, "hard limit fame"), PvfSpecialFields.OptionalInteger(tokens, "disconn member wait time").GetValueOrDefault(), PvfSpecialFields.OptionalInteger(tokens, "start delay time").GetValueOrDefault(), PvfSpecialFields.OptionalInteger(tokens, "phase time over"), PvfSpecialFields.OptionalInteger(tokens, "hard phase time over"), PvfSpecialFields.OptionalInteger(tokens, "phase break time"), OptionalIntegers(tokens, "movie end time"), PvfSpecialFields.OptionalInteger(tokens, "retry").GetValueOrDefault(), PvfSpecialFields.OptionalInteger(tokens, "weekly clear count").GetValueOrDefault(), PvfSpecialFields.OptionalInteger(tokens, "hard weekly clear count"), PvfSpecialFields.OptionalInteger(tokens, "weekly reward count").GetValueOrDefault(), OptionalSingleInteger(tokens, "bidding reward count"), OptionalIntegers(tokens, "revival time"), array, ParseLocations(tokens), Fingerprint(tokens))
		{
			HardPhases = array2,
			AuctionTiming = tuple.Item1,
			AuctionCounts = (tuple.Item2 ?? new Dictionary<string, PvfRaidAuctionRules.Weight[]>()),
			AuctionProbability = auctionProbability,
			PartyCoinLimit = PvfSpecialFields.OptionalInteger(tokens, "party coin limit"),
            MonsterPieceRewards = Cn110RaidMonsterPieces.Parse(tokens),
			MistMaxBeastCount = ((source.Id == 11) ? PvfSpecialFields.OptionalInteger(tokens, "max divine beast count") : ((int?)null)),
			MistMuHpLocks = ((source.Id == 11) ? PvfMistMuHpLocks.Parse(tokens, "mu hp lock info") : null),
			MistHardMuHpLocks = ((source.Id == 11) ? PvfMistMuHpLocks.Parse(tokens, "hard mu hp lock info") : null),
			GuaranteePartyCoin = PvfSpecialFields.OptionalInteger(tokens, "guarantee party coin"),
			GuaranteePartyPotion = PvfSpecialFields.OptionalInteger(tokens, "guarantee party potion"),
			PartyCoinShare = tokens.Any((PvfToken t) => t.Kind == 3 && t.Label == "party coin share"),
			EntryCosts = ParseCosts(tokens, "entry cost"),
			HardEntryCosts = ParseCosts(tokens, "hard entry cost"),
			ExtendedParty = tokens.Any((PvfToken t) => t.Kind == 3 && t.Label == "raid extended party")
		};
		Phase WithWorld(Phase phase)
		{
			if (phase.Locations.Length != 0)
			{
				return phase;
			}
			return phase with
			{
				Locations = locations
			};
		}
	}

	private static Phase ParsePhase(int index, IReadOnlyList<PvfToken> body)
	{
		IReadOnlyList<PvfToken>[] array = PvfSpecialFields.Blocks(body, "trigger").ToArray();
		IReadOnlyList<PvfToken>[] behaviors = PvfSpecialFields.Blocks(body, "behavior").ToArray();
		if (array.Length != behaviors.Length)
		{
			throw new InvalidDataException($"Modern raid phase {index} trigger/behavior count mismatch");
		}
		Rule[] rules = array.Select((IReadOnlyList<PvfToken> trigger, int i) => new Rule(PvfTokens.Sections(trigger, quotedLabels: false).ToArray(), PvfTokens.Sections(behaviors[i], quotedLabels: false).ToArray())).ToArray();
		Location[] locations = ParseLocations(body);
		return new Phase(index, OptionalText(body, "phase name"), PvfSpecialFields.OptionalInteger(body, "phase coin limit"), PvfSpecialFields.OptionalInteger(body, "minimal dungeon clear count").GetValueOrDefault(), PvfSpecialFields.Blocks(body, "dungeon info").Select(ParseDungeon).ToArray(), rules, locations, Fingerprint(body));
	}

	private static EntryCost[] ParseCosts(IReadOnlyList<PvfToken> tokens, string name)
	{
		int[] pairs = OptionalIntegers(tokens, name);
		if (pairs.Length % 2 != 0 || pairs.Any((int n) => n <= 0))
		{
			throw new InvalidDataException("Invalid [" + name + "] alternatives");
		}
		return (from i in Enumerable.Range(0, pairs.Length / 2)
			select new EntryCost((uint)pairs[i * 2], (uint)pairs[i * 2 + 1])).ToArray();
	}

	private static Dungeon ParseDungeon(IReadOnlyList<PvfToken> body)
	{
		int index = PvfSpecialFields.Integer(body, "index");
		PvfSection pvfSection = PvfTokens.Sections(body, quotedLabels: false).FirstOrDefault((PvfSection s) => s.Name.EndsWith(" dgn hp", StringComparison.Ordinal));
		string? type = OptionalText(body, "type");
		string initialState = PvfSpecialFields.Text(body, "init state");
		int valueOrDefault = PvfSpecialFields.OptionalInteger(body, "party max").GetValueOrDefault();
		int? memberRetryTime = PvfSpecialFields.OptionalInteger(body, "member retry time");
		int? retryTimeGroup = PvfSpecialFields.OptionalInteger(body, "retry time group");
		string hpSymbol = pvfSection?.Name;
		int[] array = pvfSection?.Integers;
		return new Dungeon(index, type, initialState, valueOrDefault, memberRetryTime, retryTimeGroup, hpSymbol, (array != null && array.Length > 0) ? new int?(array[0]) : ((int?)null));
	}

	private static Location[] ParseLocations(IReadOnlyList<PvfToken> body)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(body, "locations").FirstOrDefault();
		if (readOnlyList == null)
		{
			return Array.Empty<Location>();
		}
		return PvfSpecialFields.Blocks(readOnlyList, "location info").Select((IReadOnlyList<PvfToken> info) =>
		{
			IReadOnlyList<PvfToken> source = PvfSpecialFields.Field(info, "creatable object");
			return new Location(PvfSpecialFields.Integer(info, "location index"), PvfSpecialFields.Integer(info, "dungeon index"), OptionalIntegers(info, "location xy"), OptionalText(info, "location type"), PvfSpecialFields.OptionalInteger(info, "max player"), source.FirstOrDefault((PvfToken t) => t.Text != null)?.Text, (from t in source
				where t.IsInteger
				select t.Bits).ToArray(), OptionalIntegers(info, "movable location"), OptionalIntegers(info, "opposite location"))
			{
				CreatableMonsters = (from t in PvfSpecialFields.Field(info, "creatable monster")
					select t.Text ?? throw new InvalidDataException("Invalid creatable monster name")).ToArray()
			};
		}).ToArray();
	}

	private static string? OptionalText(IReadOnlyList<PvfToken> tokens, string name)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, name);
		if (readOnlyList.Count == 0)
		{
			return null;
		}
		if (readOnlyList.Count == 1)
		{
			string text = readOnlyList[0].Text;
			if (text != null && text.Length > 0)
			{
				return text;
			}
		}
		throw new InvalidDataException("Invalid text [" + name + "]");
	}

	private static int[] OptionalIntegers(IReadOnlyList<PvfToken> tokens, string name)
	{
		IReadOnlyList<PvfToken> source = PvfSpecialFields.Field(tokens, name);
		if (source.Any((PvfToken t) => !t.IsInteger))
		{
			throw new InvalidDataException("Invalid integers [" + name + "]");
		}
		return source.Select((PvfToken t) => t.Bits).ToArray();
	}

	private static int? OptionalSingleInteger(IReadOnlyList<PvfToken> tokens, string name)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, name);
		if (readOnlyList.Count != 1 || !readOnlyList[0].IsInteger)
		{
			return null;
		}
		return readOnlyList[0].Bits;
	}

	internal static string Fingerprint(IEnumerable<PvfToken> tokens)
	{
		string s = string.Join("\n", tokens.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Single:R}|{t.Text}"));
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
	}
}
