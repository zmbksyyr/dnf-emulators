using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class PvfQuestChain
{
	private readonly Cn110ExpertJobs? expertJobs;

	private readonly PvfSkillCatalog? professions;

	private readonly Cn115ShopInventory? delivery;

	private readonly IReadOnlyDictionary<ushort, PvfContentRecord> quests;

	private readonly IReadOnlySet<long> equipment;

	private readonly Dictionary<ushort, HashSet<ushort>> collisions = new Dictionary<ushort, HashSet<ushort>>();

	private readonly ConcurrentDictionary<ushort, PvfQuestObjectives.ParseResult> _objectives = new ConcurrentDictionary<ushort, PvfQuestObjectives.ParseResult>();

	private readonly HashSet<ushort> _supported = new HashSet<ushort>();

	private readonly Dictionary<ushort, string> _excluded = new Dictionary<ushort, string>();

	private static readonly HashSet<string> OrdinaryGrades = new HashSet<string>
	{
		"[normal]", "[side]", "[sub]", "[epic]", "[episode]", "[guide]", "[realization]", "[achievement]", "[daily]", "[daily random]",
		"[normaly repeat]", "[special daily]", "[common unique]", "[system]", "[arad odyssey]"
	};

    public bool IsFirstAwakeningQuest(CharacterRecord owner, uint id)
    {
        return id <= ushort.MaxValue && quests.TryGetValue((ushort)id, out var record)
            && record.Sections.TryGetProperty("[deprecated awakening quest]", out var marker)
            && marker.ValueKind == JsonValueKind.Array && marker.GetArrayLength() > 0
            && !InvalidTargets(record.Sections) && MatchesCharacter(owner, record.Sections);
    }

	public PvfOdysseyCatalog? Odyssey { get; set; }

	public PvfTownQuestContext? TownContext { get; }

	public PvfQuestTravel? Travel { get; }

	internal Cn115ShopInventory? ItemRuntime => delivery;

	public IReadOnlySet<ushort> SupportedQuestIds => _supported;

	public IReadOnlyDictionary<ushort, string> ExcludedQuestIds => _excluded;

	public Func<CharacterRecord, uint>? NabelQuestFame { get; set; }

	public Func<long, long, IReadOnlyDictionary<ushort, byte>>? AnswerSource { get; set; }

	public bool TrainingStoryRepairEligible(CharacterRecord character, IReadOnlyList<QuestRecord> active, IReadOnlyList<uint> completed, PvfBoostUpTrainingQuestClear rules, int goal)
	{
		if (character.Level == goal && active.Any((QuestRecord q) => Past(q.Id)) && !active.Any((QuestRecord q) =>
		{
			if (quests.TryGetValue(q.Id, out PvfContentRecord value) && IsEpic(value.Sections))
			{
				int? num = MinimumLevel(value.Sections);
				if (num.HasValue)
				{
					int valueOrDefault = num.GetValueOrDefault();
					return valueOrDefault >= goal;
				}
			}
			return false;
		}))
		{
			return !completed.Any(RetainedCurrent);
		}
		return false;
		bool Past(ushort id)
		{
			if (quests.TryGetValue(id, out PvfContentRecord value) && IsEpic(value.Sections))
			{
				int? num = MinimumLevel(value.Sections);
				if (num.HasValue)
				{
					int valueOrDefault = num.GetValueOrDefault();
					if (valueOrDefault < goal)
					{
						return !rules.Excluded.Contains(id);
					}
				}
			}
			return false;
		}
		bool RetainedCurrent(uint id)
		{
			if (id < 65535 && quests.TryGetValue((ushort)id, out PvfContentRecord value) && IsEpic(value.Sections))
			{
				int? num = MinimumLevel(value.Sections);
				if (num.HasValue)
				{
					int valueOrDefault = num.GetValueOrDefault();
					if (valueOrDefault >= goal)
					{
						return rules.Excluded.Contains((ushort)id);
					}
				}
			}
			return false;
		}
	}

	public BoostUpTrainingQuestPlan TrainingQuestCompletion(CharacterRecord character, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord> active, PvfBoostUpTrainingQuestClear rules, IReadOnlyList<ushort> slotQuests, IReadOnlyDictionary<ushort, byte> savedAnswers, IReadOnlyDictionary<ushort, byte>? explicitQuestionOverrides = null)
	{
		if (!character.TutorialCompleted || character.Level == 0 || rules.Identity.Length != 64)
		{
			throw new InvalidDataException("Invalid training quest-clear owner");
		}
		HashSet<uint> cleared = completed.ToHashSet();
		Dictionary<ushort, byte> chosen = savedAnswers.ToDictionary();
		Dictionary<ushort, byte> dictionary = new Dictionary<ushort, byte>();
		List<ushort> result = new List<ushort>();
		HashSet<ushort> hashSet = rules.Overrides.Concat(slotQuests).ToHashSet();
		List<ushort> list = (from p in quests.Where((KeyValuePair<ushort, PvfContentRecord> p) =>
			{
				int num3;
				string value4 = default;
				if (p.Key < ushort.MaxValue && !cleared.Contains(p.Key) && (!rules.Excluded.Contains(p.Key) || slotQuests.Contains(p.Key)))
				{
					int? num2 = MinimumLevel(p.Value.Sections);
					if (num2.HasValue)
					{
						int valueOrDefault = num2.GetValueOrDefault();
						if (valueOrDefault <= character.Level)
						{
							num3 = (SingleString(p.Value.Sections, "[grade]", out value4) ? 1 : 0);
							goto IL_009f;
						}
					}
				}
				num3 = 0;
				goto IL_009f;
				IL_009f:
				bool flag2 = (byte)num3 != 0;
				if (flag2)
				{
					bool flag3;
					switch (value4)
					{
					case "[epic]":
					case "[side]":
					case "[hidden]":
						flag3 = true;
						break;
					default:
						flag3 = false;
						break;
					}
					bool flag4 = flag3;
					if (!flag4)
					{
						bool flag5 = ((value4 == "[mission]" || value4 == "[invisible]") ? true : false);
						flag4 = flag5 && SingleString(p.Value.Sections, "[difficulty]", out string value5) && string.Equals(value5, "G", StringComparison.OrdinalIgnoreCase);
					}
					flag2 = flag4;
				}
				bool flag6 = flag2 && (!p.Value.Sections.TryGetProperty("[isNotClear LevelUp System]", out var value6) || value6.EnumerateArray().SelectMany((JsonElement g) => g.EnumerateArray()).All((JsonElement v) => v.TryGetInt32(out var value7) && value7 == 0));
				if (flag6)
				{
					bool flag4 = !SingleString(p.Value.Sections, "[grade]", out value4);
					if (!flag4)
					{
						bool flag3;
						switch (value4)
						{
						case "[hidden]":
						case "[mission]":
						case "[invisible]":
							flag3 = true;
							break;
						default:
							flag3 = false;
							break;
						}
						flag4 = flag3;
					}
					flag6 = flag4 || (!InvalidTargets(p.Value.Sections) && MatchesCharacter(character, p.Value.Sections));
				}
				return flag6;
			})
			select p.Key).Order().ToList();
		bool flag;
		do
		{
			flag = false;
			ushort[] array = list.ToArray();
			foreach (ushort id in array)
			{
				JsonElement sections = quests[id].Sections;
				if ((!hashSet.Contains(id) && !MeetsPrerequisites(id, cleared)) || (sections.TryGetProperty("[pre required quest answer]", out var value) && !value.EnumerateArray().Any((JsonElement g) => g.GetArrayLength() == 2 && g[0].TryGetUInt16(out var value4) && g[1].TryGetByte(out var value5) && cleared.Contains(value4) && chosen.TryGetValue(value4, out var value6) && value6 == value5)) || CollisionIds(sections).Any((ushort c) => c != id && (cleared.Contains(c) || active.Any((QuestRecord q) => q.Id == c))))
				{
					continue;
				}
				if (SingleString(sections, "[type]", out string value2) && value2 == "[question]" && !chosen.ContainsKey(id))
				{
					if (!sections.TryGetProperty("[question info]", out var value3) || value3.GetArrayLength() != 1 || value3[0].GetArrayLength() < 4)
					{
						throw new InvalidDataException("Unverified training auto-clear question shape");
					}
					if (!TryCapturedTrainingQuestionAnswer(id, value3[0].GetArrayLength() - 2, out var answer) && (explicitQuestionOverrides == null || !explicitQuestionOverrides.TryGetValue(id, out answer)))
					{
						throw new TrainingQuestionAnswerRequiredException(id);
					}
					if (answer >= value3[0].GetArrayLength() - 2)
					{
						throw new InvalidDataException("Training question override is outside authored choices");
					}
					chosen[id] = answer;
					dictionary[id] = answer;
				}
				cleared.Add(id);
				list.Remove(id);
				flag = true;
				if (!Account(id))
				{
					result.Add(id);
				}
			}
		}
		while (flag);
		foreach (ushort item in slotQuests.Where((ushort num2) => !completed.Contains(num2) && !result.Contains(num2)))
		{
			if (!quests.ContainsKey(item))
			{
				throw new InvalidDataException("Missing capsule slot quest");
			}
			result.Add(item);
		}
		return new BoostUpTrainingQuestPlan(result.Order().ToArray(), dictionary.Where((KeyValuePair<ushort, byte> p) => result.Contains(p.Key)).ToDictionary());
		bool Account(ushort key)
		{
			JsonElement value5;
			if (quests.TryGetValue(key, out PvfContentRecord value4))
			{
				return value4.Sections.TryGetProperty("[synchronization server group account quest]", out value5);
			}
			return false;
		}
	}

	private bool TryCapturedTrainingQuestionAnswer(ushort id, int choices, out byte answer)
	{
		// Job variants of Zelba 17 expose two choices. Use the first authored route
		// only when the matching follow-up still declares that answer in the current PVF.
		answer = id is 3869 or 23134 ? (byte)0 : (byte)1;
		var (num, key) = id switch
		{
			3868 => (3, (ushort)3871),
			3869 => (2, (ushort)3872),
			23134 => (2, (ushort)23135), 
			12884 => (2, (ushort)12885), 
			22987 => (3, (ushort)22991), 
			_ => (0, (ushort)0), 
		};
		if (num != 0 && choices == num && quests.TryGetValue(key, out PvfContentRecord value) && value.Sections.TryGetProperty("[pre required quest answer]", out var value2) && value2.GetArrayLength() == 1 && value2[0].GetArrayLength() == 2 && value2[0][0].TryGetUInt16(out var value3) && value3 == id && value2[0][1].TryGetByte(out var value4))
		{
			return value4 == answer;
		}
		return false;
	}

	public bool AnswerAllows(CharacterRecord character, ushort quest, IReadOnlyList<uint> completed)
	{
		if (!quests.TryGetValue(quest, out PvfContentRecord value))
		{
			return false;
		}
		if (!value.Sections.TryGetProperty("[pre required quest answer]", out var value2))
		{
			return true;
		}
		IReadOnlyDictionary<ushort, byte> answers = AnswerSource?.Invoke(character.AccountId, character.Id);
		if (answers != null)
		{
			return value2.EnumerateArray().Any((JsonElement g) => g.GetArrayLength() == 2 && g[0].TryGetUInt16(out var value3) && g[1].TryGetByte(out var value4) && completed.Contains(value3) && answers.TryGetValue(value3, out var value5) && value5 == value4);
		}
		return false;
	}

	public PvfQuestChain(PvfContentStore content, PvfSkillCatalog? professions = null, IReadOnlySet<ushort>? adventureQuests = null, IReadOnlySet<uint>? adventureDungeons = null, Cn115ShopInventory? delivery = null, PvfTownQuestContext? townContext = null, PvfQuestTravel? travel = null, Cn110ExpertJobs? expertJobs = null)
	{
		this.expertJobs = expertJobs;
		this.professions = professions;
		this.delivery = delivery;
		TownContext = townContext;
		Travel = travel;
		quests = content.QuestRecords().Where((PvfContentRecord pvfContentRecord) =>
		{
			long id = pvfContentRecord.Id;
			return id > 0 && id <= 65535;
		}).ToDictionary((PvfContentRecord pvfContentRecord) => (ushort)pvfContentRecord.Id);
		equipment = content.EquipmentIds();
		if (adventureQuests == null)
		{
			adventureQuests = Cn115QuestEvidence.Entries.Select((Cn115QuestEvidence.Entry e) => e.Id).ToHashSet();
		}
		ushort key;
		PvfContentRecord value;
		foreach (KeyValuePair<ushort, PvfContentRecord> quest in quests)
		{
			quest.Deconstruct(out key, out value);
			ushort num = key;
			PvfContentRecord record = value;
			string text = UnsupportedReason(record, adventureQuests, adventureDungeons);
			if (text == null)
			{
				_supported.Add(num);
			}
			else
			{
				_excluded[num] = text;
			}
		}
		foreach (KeyValuePair<ushort, PvfContentRecord> quest2 in quests)
		{
			quest2.Deconstruct(out key, out value);
			ushort num2 = key;
			foreach (ushort item in CollisionIds(value.Sections).Where(quests.ContainsKey))
			{
				if (!collisions.TryGetValue(num2, out HashSet<ushort> value2))
				{
					value2 = (collisions[num2] = new HashSet<ushort>());
				}
				if (!collisions.TryGetValue(item, out HashSet<ushort> value3))
				{
					value3 = (collisions[item] = new HashSet<ushort>());
				}
				value2.Add(item);
				value3.Add(num2);
			}
		}
	}

	public bool Supports(ushort quest)
	{
		return _supported.Contains(quest);
	}

	public bool CanAbandon(ushort quest)
	{
		if (Supports(quest))
		{
			if (quests[quest].Sections.TryGetProperty("[cant giveup]", out var value))
			{
				if (value.GetArrayLength() > 0)
				{
					return value.EnumerateArray().All((JsonElement group) => group.GetArrayLength() > 0 && group.EnumerateArray().All((JsonElement jsonElement) => jsonElement.TryGetInt32(out var value2) && value2 == 0));
				}
				return false;
			}
			return true;
		}
		return false;
	}

	public bool IsStory(ushort quest)
	{
		if (quests.TryGetValue(quest, out PvfContentRecord value))
		{
			return IsEpic(value.Sections);
		}
		return false;
	}

	public ushort[] OdysseyGraduationCompletion(CharacterRecord character, byte maximumLevel)
	{
		return (from p in quests.Where((KeyValuePair<ushort, PvfContentRecord> p) =>
			{
				if (p.Key < ushort.MaxValue && IsEpic(p.Value.Sections))
				{
					int? num = MinimumLevel(p.Value.Sections);
					if (num.HasValue)
					{
						int valueOrDefault = num.GetValueOrDefault();
						if (valueOrDefault > 0 && valueOrDefault < maximumLevel)
						{
							return MatchesCharacter(character, p.Value.Sections);
						}
					}
				}
				return false;
			})
			select p.Key).Order().ToArray();
	}

	public int? SlotExpansion(ushort quest)
	{
		if (!quests.TryGetValue(quest, out PvfContentRecord value))
		{
			return null;
		}
		return SlotExpansionIndex(value.Sections);
	}

	public (ushort Quest, byte Level)? Handoff(ushort previous, CharacterRecord character, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord> active, byte maximumLevel)
	{
		if (!Supports(previous) || !IsStory(previous) || !completed.Contains(previous))
		{
			return null;
		}
		ushort[] array = (quests[previous].Sections.TryGetProperty("[relation quest]", out var value) ? (from v in value.EnumerateArray().SelectMany((JsonElement g) => g.EnumerateArray())
			where v.ValueKind == JsonValueKind.Number && v.TryGetUInt16(out var _)
			select v.GetUInt16()).Distinct().ToArray() : Array.Empty<ushort>());
		ushort[] obj = ((array.Length != 0) ? array : _supported.Where((ushort quest) => Follows(quest, previous, completed)).ToArray());
		List<(ushort, byte)> list = new List<(ushort, byte)>();
		ushort[] array2 = obj;
		foreach (ushort id in array2)
		{
			if (!Supports(id) || !IsStory(id) || active.Any((QuestRecord q) => q.Id == id) || !Follows(id, previous, completed))
			{
				continue;
			}
			int @int = quests[id].Sections.GetProperty("[level]")[0][0].GetInt32();
			if (@int >= 1 && @int <= maximumLevel)
			{
				CharacterRecord character2 = character with
				{
					Level = checked((byte)Math.Max(character.Level, @int))
				};
				if (CanAccept(character2, id, completed, active))
				{
					list.Add((id, (byte)@int));
				}
			}
		}
		if (list.Count != 1)
		{
			return null;
		}
		return list[0];
	}

	public uint CompletionExperience(ushort quest, CharacterRecord character, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord> active, uint baseExperience, PvfQuestRewards rewards, byte maximumLevel)
	{
		if (completed.Contains(quest))
		{
			return baseExperience;
		}
		(ushort, byte)? tuple = Handoff(quest, character, completed.Append(quest).ToArray(), active, maximumLevel);
		if (!tuple.HasValue)
		{
			return baseExperience;
		}
		return (uint)Math.Clamp(Math.Max(baseExperience, rewards.MinimumExperience(tuple.GetValueOrDefault().Item2) - character.Experience), 0L, 4294967295L);
	}

	public bool Follows(ushort quest, ushort previous, IReadOnlyList<uint> completed)
	{
		if (!quests.TryGetValue(quest, out PvfContentRecord value) || !completed.Contains(previous) || !MeetsPrerequisites(quest, completed))
		{
			return false;
		}
		if (!value.Sections.TryGetProperty("[pre required quest]", out var value2) || !value2.EnumerateArray().Any((JsonElement group) => group.EnumerateArray().Any((JsonElement jsonElement) => jsonElement.TryGetUInt32(out var value4) && value4 == previous) && group.EnumerateArray().All((JsonElement jsonElement) => jsonElement.TryGetUInt32(out var value4) && completed.Contains(value4))))
		{
			if (value.Sections.TryGetProperty("[pre required quest answer]", out var value3))
			{
				return value3.EnumerateArray().Any((JsonElement g) => g.GetArrayLength() == 2 && g[0].TryGetUInt16(out var value4) && value4 == previous);
			}
			return false;
		}
		return true;
	}

	public IReadOnlyList<QuestRecord> VisibleActive(CharacterRecord character, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord> active)
	{
		return active.Where((QuestRecord q) => !quests.ContainsKey(q.Id) || AnswerAllows(character, q.Id, completed)).ToArray();
	}

	public PvfQuestObjectives.Objective? Objective(ushort quest)
	{
		return _objectives.GetOrAdd(quest, (ushort id) =>
		{
			PvfContentRecord valueOrDefault = quests.GetValueOrDefault(id);
			return ((object)valueOrDefault == null) ? new PvfQuestObjectives.ParseResult("missing", null, "Missing PVF quest") : ReadObjective(valueOrDefault);
		}).Rule;
	}

	public uint InitialRemaining(ushort quest)
	{
		PvfQuestObjectives.Objective objective = Objective(quest);
        if (objective is Cn110RaidClearQuest raidClear) return raidClear.Count;
		checked
		{
			if (!(objective is PvfQuestObjectives.Hunt hunt))
			{
				if (!(objective is PvfQuestObjectives.Checkpoints checkpoints))
				{
					if (!(objective is PvfQuestObjectives.GraveEntrance graveEntrance))
					{
						if (objective is PvfQuestObjectives.ClearDungeon clearDungeon)
						{
							return (uint)clearDungeon.Count;
						}
						return 1u;
					}
					return (uint)graveEntrance.Count;
				}
				if (Cn115CheckpointQuests.Verified(quest, checkpoints))
				{
					return Cn115CheckpointQuests.ProgressMask(quest, checkpoints);
				}
				return (uint)checkpoints.Targets.Length;
			}
			return (uint)hunt.Count;
		}
	}

	public bool IsMeetNpc(ushort quest)
	{
		return Objective(quest) is PvfQuestObjectives.MeetNpc;
	}

    public QuestMaterialDrop? SpiralMaterial(int raid, int sourcePhase) =>
        Cn110SpiralQuest.Read(quests.GetValueOrDefault(Cn110SpiralQuest.Quest), raid, sourcePhase);

	public QuestMaterialDrop[] MaterialDrops(ushort quest)
	{
		if (!quests.TryGetValue(quest, out PvfContentRecord value))
		{
			return Array.Empty<QuestMaterialDrop>();
		}
		return PvfQuestMaterialDrops.Read(value.Sections);
	}

	public static bool IsMeetNpc(JsonElement sections)
	{
		return PvfQuestObjectives.Read(sections).Rule is PvfQuestObjectives.MeetNpc;
	}

	public uint DungeonMap(ushort quest, uint dungeon)
	{
		if (!(PvfQuestObjectives.Read((quests.GetValueOrDefault(quest) ?? throw new InvalidDataException("Missing quest objective")).Sections).Rule is PvfQuestObjectives.ClearMap clearMap) || clearMap.Dungeon != dungeon)
		{
			throw new InvalidDataException("Quest dungeon disagrees with PVF");
		}
		return checked((uint)clearMap.Map);
	}

	public bool MatchesAdventure(ushort quest, uint dungeon, uint map, int cinematicScene, uint huntMonster = 0u)
	{
        if (Objective(quest) is PvfQuestObjectives.TownRange range)
            return Cn110QuestScenarios.MatchesAdventure(range, dungeon, map, cinematicScene);
		PvfQuestObjectives.Objective objective = Objective(quest);
        if (objective is PvfQuestObjectives.ClearDungeon { Alternatives.Length: 1 } clearDungeon)
            return cinematicScene == 0 && map != 0 && clearDungeon.Alternatives[0].Dungeon == dungeon;
		if (!(objective is PvfQuestObjectives.ClearMap clearMap))
		{
			if (!(objective is PvfQuestObjectives.Hunt hunt))
			{
				if (!(objective is PvfQuestObjectives.ClearRooms clearRooms))
				{
					if (!(objective is PvfQuestObjectives.Checkpoints checkpoints))
					{
						if (!(objective is PvfQuestObjectives.Collect collect))
						{
							if (!(objective is PvfQuestObjectives.Cinematic { Dungeon: var dungeon2 } cinematic))
							{
								if (objective is PvfQuestObjectives.NpcRange npcRange)
								{
									PvfQuestObjectives.DungeonEntrance scenario = npcRange.Scenario;
									if ((object)scenario != null)
									{
										return scenario.Dungeon == dungeon && cinematicScene > 0 && map != 0;
									}
								}
								return false;
							}
							return dungeon2 == dungeon && cinematic.Scene == cinematicScene && map != 0;
						}
						return cinematicScene == 0 && collect.Dungeon == dungeon && map != 0;
					}
					return cinematicScene == 0 && checkpoints.Dungeon == dungeon && map != 0 && checkpoints.Targets[^1].Monster == huntMonster;
				}
				return cinematicScene == 0 && clearRooms.Dungeon == dungeon && map != 0;
			}
			return cinematicScene == 0 && hunt.Dungeon == dungeon && map != 0 && hunt.Monster == huntMonster;
		}
		return cinematicScene == 0 && clearMap.Dungeon == dungeon && clearMap.Map == map;
	}

	private string? UnsupportedReason(PvfContentRecord record, IReadOnlySet<ushort> adventureQuests, IReadOnlySet<uint>? adventureDungeons)
	{
		JsonElement sections = record.Sections;
		string text = VisibilityReason(sections);
		if (text != null)
		{
			return text;
		}
		PvfQuestObjectives.ParseResult parseResult = ReadObjective(record);
		_objectives[(ushort)record.Id] = parseResult;
		if ((object)parseResult.Rule == null)
		{
			return parseResult.UnsupportedReason ?? "Unsupported objective";
		}
        if (parseResult.Rule is Cn110ExpertPractice.ExpertEnchant && expertJobs == null)
            return "No expert practice runtime";
		if (parseResult.Rule is PvfQuestObjectives.DazzlementEvent)
		{
			IReadOnlySet<uint>? readOnlySet = adventureDungeons;
			if (readOnlySet == null || !readOnlySet.Contains(7601u))
			{
				return "No Dazzlement event runtime";
			}
		}
		if (parseResult.Rule is PvfQuestObjectives.GraveEntrance graveEntrance)
		{
			IReadOnlySet<uint>? readOnlySet2 = adventureDungeons;
			if (readOnlySet2 == null || !readOnlySet2.Contains(checked((uint)graveEntrance.Dungeon)))
			{
				return "No Grave passive quest runtime";
			}
		}
		if (parseResult.Rule is PvfQuestObjectives.UseItem useItem && ((object)Travel == null || !PvfQuestTravel.Supports(delivery?.Stackable(useItem.Item))))
		{
			return "No verified quest item travel runtime";
		}
		if (parseResult.Rule is PvfQuestObjectives.NpcRange { Scenario: null } npcRange)
		{
			PvfTownQuestContext? townContext = TownContext;
			if (townContext == null || !townContext.HasNpc(npcRange.Npc))
			{
				return "No current PVF town position for NPC range";
			}
		}
        if (parseResult.Rule is PvfQuestObjectives.TownRange { Scenario: not null } && !adventureQuests.Contains((ushort)record.Id))
            return "No verified range scenario quest dungeon route";
		if (parseResult.Rule is PvfQuestObjectives.NpcRange { Scenario: not null } && !adventureQuests.Contains((ushort)record.Id))
		{
			return "No verified NPC scenario quest dungeon route";
		}
		if (parseResult.Rule is PvfQuestObjectives.Cinematic { Dungeon: not null } && !adventureQuests.Contains((ushort)record.Id))
		{
			return "No verified cinematic quest dungeon route";
		}
		if (parseResult.Rule is PvfQuestObjectives.Collect collect && (delivery == null || collect.Items.Any((PvfQuestObjectives.ItemNeed item) => delivery.Reject(item.Item, allowQuest: true) != null)))
		{
			return "No verified physical quest material runtime";
		}
		if (parseResult.Rule is PvfQuestObjectives.Collect { Dungeon: not null } collect2 && (!adventureQuests.Contains((ushort)record.Id) || (!collect2.Npc.HasValue && MaterialDrops((ushort)record.Id).Length == 0)))
		{
			return "No authored material drop and quest dungeon route";
		}
		if (parseResult.Rule is PvfQuestObjectives.Checkpoints && !adventureQuests.Contains((ushort)record.Id))
		{
			return "No verified checkpoint actor and quest dungeon route";
		}
		if (parseResult.Rule is PvfQuestObjectives.ClearRooms && !adventureQuests.Contains((ushort)record.Id))
		{
			return "No authored clear-room quest route";
		}
		if (parseResult.Rule is PvfQuestObjectives.ClearMap clearMap && !adventureQuests.Contains((ushort)record.Id))
		{
			if (!IsEpic(sections))
			{
				IReadOnlySet<uint>? readOnlySet3 = adventureDungeons;
				if (readOnlySet3 != null && readOnlySet3.Contains(checked((uint)clearMap.Dungeon)))
				{
					goto IL_02c6;
				}
			}
			return "No verified quest dungeon profile";
		}
		goto IL_02c6;
		IL_02c6:
		checked
		{
			if (ConquestGuides.ContainsKey(record.Id) && (parseResult.Rule is not PvfQuestObjectives.ClearDungeon guideObjective ||
                !GuideThreshold(record, guideObjective).HasValue))
                return "Invalid conquest guide identity, fame or clear condition";
            if (parseResult.Rule is PvfQuestObjectives.ClearDungeon clearDungeon && adventureDungeons != null &&
                record.Id != EmberGuide && !ConquestGuides.ContainsKey(record.Id) && !clearDungeon.Alternatives.Any((PvfQuestObjectives.DungeonTarget t) => t.Dungeon == -1 || adventureDungeons.Contains((uint)t.Dungeon)))
			{
				return "No supported dungeon profile for clear objective";
			}
			if (parseResult.Rule is PvfQuestObjectives.Hunt hunt && adventureDungeons != null && hunt.Dungeon > 0 && !adventureDungeons.Contains((uint)hunt.Dungeon))
			{
				return "No supported dungeon profile for hunt";
			}
            if (parseResult.Rule is PvfQuestObjectives.Hunt multiHunt && !Cn110MultiDungeonHunt.Supported(multiHunt, adventureDungeons))
                return "No supported dungeon profiles for multi-dungeon hunt";
			if (InvalidTargets(sections))
			{
				return "Invalid target-character rule";
			}
			if (!sections.TryGetProperty("[level]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 2 || !value[0][0].TryGetInt32(out var value2) || !value[0][1].TryGetInt32(out value2))
			{
				return "Missing or ambiguous level bounds";
			}
			if (!SingleString(sections, "[difficulty]", out string _))
			{
				return "Missing or ambiguous reward difficulty";
			}
			if (sections.TryGetProperty("[reward selection int data]", out var value4) && value4.EnumerateArray().Any((JsonElement group) => group.GetArrayLength() != 0))
			{
				return "Selectable rewards are not implemented";
			}
			if (sections.TryGetProperty("[depend give item]", out var value5) && value5.EnumerateArray().Any((JsonElement group) => group.GetArrayLength() != 0))
			{
				return "Accept-time items are not implemented";
			}
			return RewardReason(sections);
		}
	}

	private PvfQuestObjectives.ParseResult ReadObjective(PvfContentRecord record)
    {
        if (record.Id == EmberGuide) return ReadEmberGuide(record);
        if (Cn110RaidClearQuest.Read(record) is { } raidClear)
            return new PvfQuestObjectives.ParseResult("[raid phase clear]", raidClear, null);
        if (Cn110StoryReading.Matches(record))
            return new PvfQuestObjectives.ParseResult("[play only]", new Cn110StoryReading.Reading(), null);
		JsonElement sections = record.Sections;
		if (record.Id == 12476 && record.Path.Replace('\\', '/').Equals("n_quest/towers/tower_of_grave/tower_of_grave_2.qst", StringComparison.OrdinalIgnoreCase) && SingleString(sections, "[type]", out string value) && value == "[hunt enemy]" && Integers(sections, "[sub type]").SequenceEqual(new _003C_003Ez__ReadOnlySingleElementList<int>(0)) && Integers(sections, "[int data]").SequenceEqual(new _003C_003Ez__ReadOnlyArray<int>(new int[5] { -1, -1, 109079575, 3, 1 })) && Integers(sections, "[dungeon info]").SequenceEqual(new _003C_003Ez__ReadOnlyArray<int>(new int[2] { 100002473, -1 })) && Integers(sections, "[pre required quest]").SequenceEqual(new _003C_003Ez__ReadOnlySingleElementList<int>(12475)))
		{
			return new PvfQuestObjectives.ParseResult(value, new PvfQuestObjectives.GraveEntrance(100002473, 109079575, 3), null);
		}
		long id = record.Id;
		if (id >= 6401 && id <= 6403 && record.Path.Replace('\\', '/').Equals($"n_quest/towers/achievement_towerofdazzlement_{record.Id - 6399}.qst", StringComparison.OrdinalIgnoreCase) && SingleString(sections, "[type]", out string value2) && value2 == "[custom multi condition]" && Integers(sections, "[sub type]").SequenceEqual(new _003C_003Ez__ReadOnlySingleElementList<int>(1)) && Integers(sections, "[int data]").SequenceEqual(new _003C_003Ez__ReadOnlyArray<int>(new int[4] { 1, 0, 0, 0 })) && Integers(sections, "[pre required quest]").SequenceEqual(new _003C_003Ez__ReadOnlySingleElementList<int>(checked((int)record.Id - 1))) && Integers(sections, "[npc index]").SequenceEqual(new _003C_003Ez__ReadOnlySingleElementList<int>(72)))
		{
			return new PvfQuestObjectives.ParseResult(value2, new PvfQuestObjectives.DazzlementEvent(checked((ushort)record.Id)), null);
		}
        if (Cn110ExpertPractice.Matches(record, quests))
            return new PvfQuestObjectives.ParseResult("[custom quest]", new Cn110ExpertPractice.ExpertEnchant(), null);
		return PvfQuestObjectives.Read(sections, Cn110MultiDungeonHunt.Enabled(record.Path));
	}

	private static bool IsEpic(JsonElement sections)
	{
		if (SingleString(sections, "[grade]", out string value))
		{
			return value == "[epic]";
		}
		return false;
	}

	internal static string? VisibilityReason(JsonElement sections)
	{
		if (!SingleString(sections, "[grade]", out string value) || (!OrdinaryGrades.Contains(value) && !value.StartsWith("[daily ", StringComparison.Ordinal) && !value.StartsWith("[special daily ", StringComparison.Ordinal)))
		{
			return "Not an ordinary quest-book grade";
		}
		if (Integers(sections, "[exposed by npc]").FirstOrDefault(-1) == 0)
		{
			return "Hidden from the ordinary quest list";
		}
		if (Integers(sections, "[creature kind]").Any((int num) => num >= 0))
		{
			return "Creature quests are not implemented";
		}
		if (Integers(sections, "[expertjob level]").Take(2).Count((int num) => num >= 0) == 2)
		{
			return "Expert-job quests are not implemented";
		}
		return null;
	}

	private static IEnumerable<int> Integers(JsonElement sections, string name)
	{
		if (!sections.TryGetProperty(name, out var value))
		{
			return Array.Empty<int>();
		}
		return from jsonElement in value.EnumerateArray().SelectMany((JsonElement @group) => @group.EnumerateArray())
			where jsonElement.ValueKind == JsonValueKind.Number && jsonElement.TryGetInt32(out var _)
			select jsonElement.GetInt32();
	}

	internal static bool IsNoneRewardType(JsonElement sections)
	{
		if (!sections.TryGetProperty("[reward type]", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
		{
			return false;
		}
		string[] array = (from @group in value.EnumerateArray()
			select (@group.GetArrayLength() != 1 || @group[0].ValueKind != JsonValueKind.String) ? null : @group[0].GetString()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		return array.Length == 1 && string.Equals(array[0], "[none]", StringComparison.OrdinalIgnoreCase);
	}

	internal static string? RewardType(JsonElement sections)
	{
		if (!sections.TryGetProperty("[reward type]", out var value) || value.GetArrayLength() == 0)
		{
			return "[item]";
		}
		string[] array = (from @group in value.EnumerateArray()
			select (@group.GetArrayLength() != 1 || @group[0].ValueKind != JsonValueKind.String) ? null : @group[0].GetString()).Distinct().ToArray();
		if (array.Length != 1)
		{
			return null;
		}
		return string.Equals(array[0], "[none]", StringComparison.OrdinalIgnoreCase) ? "[item]" : array[0];
	}

	internal static int? SlotExpansionIndex(JsonElement sections)
	{
		if (!(RewardType(sections) == "[slot expansion]") || !sections.TryGetProperty("[reward int data]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1 || !value[0][0].TryGetInt32(out var value2) || value2 < 0 || value2 > 2)
		{
			return null;
		}
		return value2;
	}

	private string? RewardReason(JsonElement sections)
	{
        if (RewardType(sections) == "[expert job]")
        {
            byte? job = Cn110ExpertJobCatalog.QuestJob(sections);
            if (!job.HasValue) return "Unsupported expert job reward";
            return expertJobs?.Catalog.Initial(job.Value) != null ? null : "No expert-job runtime";
        }
		if (Cn110HellChallengeReward.Matches(sections)) return null;
		string text = RewardType(sections);
		if (text == "[slot expansion]")
		{
			if (SlotExpansionIndex(sections).HasValue)
			{
				return null;
			}
			return "Unsupported slot expansion";
		}
		if (text != "[item]")
		{
			return "Reward type is not implemented";
		}
		if (!sections.TryGetProperty("[reward int data]", out var groups) || groups.GetArrayLength() == 0)
		{
			return IsNoneRewardType(sections) ? null : "Missing or ambiguous reward rows";
		}
		if (groups.EnumerateArray().Skip(1).Any((JsonElement group) => !JsonElement.DeepEquals(group, groups[0])))
		{
			return "Missing or ambiguous reward rows";
		}
		JsonElement[] array = groups[0].EnumerateArray().ToArray();
		int num = 0;
		while (num < array.Length)
		{
			if (!array[num++].TryGetUInt32(out var value))
			{
				return "Invalid reward item";
			}
			if (num < array.Length && array[num].ValueKind == JsonValueKind.String && array[num].GetString() == "[job]")
			{
				num++;
				if (num + 1 >= array.Length || !array[num++].TryGetInt32(out var value2) || !array[num++].TryGetInt32(out value2))
				{
					return "Invalid conditional reward";
				}
			}
			if (num >= array.Length || !array[num++].TryGetInt32(out var value3) || value3 < 0 || value3 > 255)
			{
				return "Unsupported reward count";
			}
			if (value != 0 && value3 > 0 && !equipment.Contains(value) && (delivery == null || delivery.Reject(value, allowQuest: true) != null))
			{
				return "Reward item is not deliverable";
			}
		}
		return null;
	}

	private static bool InvalidTargets(JsonElement sections)
	{
		return new string[2] { "[target character]", "[non target character]" }.Any((string key) => sections.TryGetProperty(key, out var value) && value.EnumerateArray().Any((JsonElement group) => group.GetArrayLength() % 3 != 0 || group.EnumerateArray().Select((JsonElement item, int index) => (value: item, index: index)).Any(((JsonElement value, int index) pair) => (pair.index % 3 != 0) ? (!pair.value.TryGetInt32(out var _)) : (pair.value.ValueKind != JsonValueKind.String))));
	}

	private static bool SingleString(JsonElement sections, string name, out string? value)
	{
		value = null;
		if (!sections.TryGetProperty(name, out var value2) || value2.GetArrayLength() != 1 || value2[0].GetArrayLength() != 1 || value2[0][0].ValueKind != JsonValueKind.String)
		{
			return false;
		}
		value = value2[0][0].GetString();
		return value != null;
	}

	private bool MatchesCharacter(CharacterRecord character, JsonElement sections)
	{
        if (Cn110ExpertJobCatalog.QuestJob(sections) is byte expertJob && expertJobs?.Prepare(character, expertJob) == null)
            return false;
		string text = professions?.For(character.Job).JobToken;
		if (sections.TryGetProperty("[non target character]", out var value))
		{
			if (text == null)
			{
				return false;
			}
			foreach (JsonElement item in value.EnumerateArray())
			{
				for (int i = 0; i < item.GetArrayLength(); i += 3)
				{
					if ((item[i].GetString() == "[all]" || item[i].GetString() == text) && (item[i + 1].GetInt32() == -1 || item[i + 1].GetInt32() == character.Growth) && (item[i + 2].GetInt32() == -1 || item[i + 2].GetInt32() == character.Awakening))
					{
						return false;
					}
				}
			}
		}
		if (sections.TryGetProperty("[job]", out var value2))
		{
			HashSet<string> hashSet = (from jsonElement in value2.EnumerateArray().SelectMany((JsonElement @group) => @group.EnumerateArray())
				where jsonElement.ValueKind == JsonValueKind.String
				select jsonElement.GetString()).ToHashSet();
			if (!hashSet.Contains("[all]") && (text == null || !hashSet.Contains(text)))
			{
				return false;
			}
		}
		if (sections.TryGetProperty("[grow type]", out var value3))
		{
			HashSet<int> hashSet2 = (from jsonElement in value3.EnumerateArray().SelectMany((JsonElement @group) => @group.EnumerateArray())
				where jsonElement.ValueKind == JsonValueKind.Number && jsonElement.TryGetInt32(out var _)
				select jsonElement.GetInt32()).ToHashSet();
			if (hashSet2.Count != 0 && !hashSet2.Contains(-1) && !hashSet2.Contains(character.Growth))
			{
				return false;
			}
		}
		if (sections.TryGetProperty("[target character]", out var value4))
		{
			if (text == null)
			{
				return false;
			}
			bool flag = false;
			foreach (JsonElement item2 in value4.EnumerateArray())
			{
				JsonElement[] array = item2.EnumerateArray().ToArray();
				for (int num = 0; num < array.Length; num += 3)
				{
					string text2 = array[num].GetString();
					int @int = array[num + 1].GetInt32();
					int int2 = array[num + 2].GetInt32();
					if ((text2 == "[all]" || text2 == text) && (@int == -1 || @int == character.Growth) && (int2 == -1 || int2 == character.Awakening))
					{
						flag = true;
					}
				}
			}
			if (!flag)
			{
				return false;
			}
		}
		return true;
	}

    private readonly ConcurrentDictionary<ushort, uint[][]> prerequisiteGroups = new();

    private bool MeetsPrerequisites(ushort quest, IEnumerable<uint> completed)
    {
        var groups = prerequisiteGroups.GetOrAdd(quest, static (id, records) =>
        {
            if (!records[id].Sections.TryGetProperty("[pre required quest]", out var value))
                return Array.Empty<uint[]>();
            return value.EnumerateArray()
                .Select(group => group.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetUInt32(out _)).Select(x => x.GetUInt32()).ToArray())
                .Where(group => group.Length > 0).ToArray();
        }, quests);
        return groups.Length == 0 || groups.Any(group => group.All(completed.Contains));
    }

	private static IEnumerable<ushort> CollisionIds(JsonElement sections)
	{
		if (!sections.TryGetProperty("[collision quest]", out var value))
		{
			yield break;
		}
		foreach (JsonElement item in value.EnumerateArray().SelectMany((JsonElement group) => group.EnumerateArray()))
		{
			if (item.ValueKind == JsonValueKind.Number && item.TryGetUInt16(out var value2))
			{
				yield return value2;
			}
		}
	}

	private bool Collides(ushort quest, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord>? active)
	{
		if (!collisions.TryGetValue(quest, out HashSet<ushort> ids))
		{
			return false;
		}
		if (!completed.Any((uint id) => id <= 65535 && ids.Contains((ushort)id)))
		{
			return active?.Any((QuestRecord record) => ids.Contains(record.Id)) ?? false;
		}
		return true;
	}

	public bool CanAccept(CharacterRecord character, ushort quest, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord>? active = null, bool readingStoryBook = false)
	{
		if (IsStoryBook(quest) && !readingStoryBook && StoryBookUnlocked?.Invoke(character.AccountId, character.Id, quest) != true) return false;
        if (!character.TutorialCompleted || completed.Contains(quest) || !Supports(quest))
		{
			return false;
		}
		PvfContentRecord pvfContentRecord = quests[quest];
		if (SingleString(pvfContentRecord.Sections, "[grade]", out string value) && value == "[arad odyssey]")
		{
			if (!character.IsOdyssey || Odyssey == null)
			{
				return false;
			}
		}
		else
		{
			PvfOdysseyCatalog? odyssey = Odyssey;
			if (odyssey != null && !odyssey.CanAccept(character, quest) && !OdysseyBranchChoices(character.Level, character.Job).Contains(quest))
			{
				return false;
			}
		}
		if (!MatchesCharacter(character, pvfContentRecord.Sections))
		{
			return false;
		}
		JsonElement jsonElement = pvfContentRecord.Sections.GetProperty("[level]")[0];
		if (character.Level < jsonElement[0].GetInt32() || character.Level > jsonElement[1].GetInt32())
		{
			return false;
		}
		if (quest == EmberGuide && (NabelQuestFame?.Invoke(character) ?? 0) < EmberFame) return false;
        if (ConquestGuides.ContainsKey(quest) && Objective(quest) is PvfQuestObjectives.ClearDungeon guide &&
            GuideThreshold(pvfContentRecord, guide) is uint threshold && (NabelQuestFame?.Invoke(character) ?? 0) < threshold)
            return false;
        if (quest is 22947 or 22948 && (NabelQuestFame?.Invoke(character) ?? 0) < Cn110RaidClearQuest.NabelMinimumFame)
            return false;
        if (MeetsPrerequisites(quest, completed) && AnswerAllows(character, quest, completed))
		{
			return !Collides(quest, completed, active);
		}
		return false;
	}

	public IReadOnlyList<ushort> PastStoryCompletion(CharacterRecord character, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord> active)
	{
		return PastStoryCompletion(character, completed, active, includeCurrentLevel: false);
	}

	public IReadOnlyList<ushort> PastStoryCompletion(CharacterRecord character, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord> active, bool includeCurrentLevel, IReadOnlySet<ushort>? sameLevelHistory = null)
	{
		if (!character.TutorialCompleted || character.Level <= 1)
		{
			return Array.Empty<ushort>();
		}
		List<uint> list = completed.ToList();
		HashSet<ushort> branchChoices = (character.IsOdyssey ? OdysseyBranchChoices() : new HashSet<ushort>());
		List<ushort> list2 = (from pair in quests.Where((KeyValuePair<ushort, PvfContentRecord> pair) =>
			{
				if (pair.Key < ushort.MaxValue && !completed.Contains(pair.Key) && !branchChoices.Contains(pair.Key) && SingleString(pair.Value.Sections, "[grade]", out string value) && value == "[epic]")
				{
					int? num3 = MinimumLevel(pair.Value.Sections);
					if (num3.HasValue)
					{
						int valueOrDefault = num3.GetValueOrDefault();
						if (valueOrDefault < character.Level || (valueOrDefault == character.Level && (includeCurrentLevel || sameLevelHistory?.Contains(pair.Key) == true)))
						{
							return !InvalidTargets(pair.Value.Sections);
						}
					}
				}
				return false;
			})
			select pair.Key).Order().ToList();
		List<ushort> list3 = new List<ushort>();
		bool flag;
		do
		{
			flag = false;
			ushort[] array = list2.ToArray();
			foreach (ushort num2 in array)
			{
				JsonElement sections = quests[num2].Sections;
				if (MatchesCharacter(character, sections) && MeetsPrerequisites(num2, list) && !Collides(num2, list, active))
				{
					list.Add(num2);
					list3.Add(num2);
					list2.Remove(num2);
					flag = true;
				}
			}
		}
		while (flag);
		return list3;
	}

	private HashSet<ushort> OdysseyBranchChoices(byte? level = null, byte? job = null)
	{
		HashSet<ushort> hashSet = new HashSet<ushort>();
		if (Odyssey == null)
		{
			return hashSet;
		}
		PvfOdysseyCatalog.Branch[] branches = Odyssey.Branches;
		foreach (PvfOdysseyCatalog.Branch branch in branches)
		{
			if (level.HasValue)
			{
				byte valueOrDefault = level.GetValueOrDefault();
				if (branch.Level > valueOrDefault)
				{
					continue;
				}
			}
			if (job.HasValue)
			{
				byte valueOrDefault2 = job.GetValueOrDefault();
				if (branch.Job != -1 && branch.Job != valueOrDefault2)
				{
					continue;
				}
			}
			hashSet.Add(branch.Quest);
			if (!quests.TryGetValue(branch.Quest, out PvfContentRecord value) || !SingleString(value.Sections, "[type]", out string value2) || value2 != "[question]")
			{
				continue;
			}
			foreach (int item in Integers(value.Sections, "[collision quest]"))
			{
				if (item > 0 && item < 65535 && quests.TryGetValue((ushort)item, out PvfContentRecord value3) && SingleString(value3.Sections, "[type]", out string value4) && value4 == "[question]")
				{
					hashSet.Add((ushort)item);
				}
			}
		}
		return hashSet;
	}

	private static int? MinimumLevel(JsonElement sections)
	{
		if (!sections.TryGetProperty("[level]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 2 || !value[0][0].TryGetInt32(out var value2) || !value[0][1].TryGetInt32(out var _) || value2 < 1)
		{
			return null;
		}
		return value2;
	}

	public bool CanGmComplete(CharacterRecord character, ushort quest, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord> active)
	{
		if (character.TutorialCompleted && quests.TryGetValue(quest, out PvfContentRecord value) && SingleString(value.Sections, "[grade]", out string value2) && value2 == "[epic]")
		{
			int? num = MinimumLevel(value.Sections);
			if (num.HasValue)
			{
				int valueOrDefault = num.GetValueOrDefault();
				if (valueOrDefault <= character.Level && !InvalidTargets(value.Sections) && MatchesCharacter(character, value.Sections) && MeetsPrerequisites(quest, completed))
				{
					return !Collides(quest, completed, active);
				}
			}
		}
		return false;
	}

	public ulong[] Available(CharacterRecord character, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord> active)
	{
		return ((IEnumerable<ushort>)_supported.Where((ushort quest) => !active.Any((QuestRecord q) => q.Id == quest) && CanAccept(character, quest, completed, active)).Order()).Select((Func<ushort, ulong>)((ushort quest) => quest)).ToArray();
	}

	public sealed record QuestAcceptDiagnostics(bool Supported, bool CanAccept, string? BlockReason, ushort[] BlockingCollisions, ushort[] MissingPrerequisites);

	public sealed record QuestCascadePlan(ushort[] Uncomplete, ushort[] Abandon);

	private Dictionary<ushort, List<ushort>>? reverseDependencies;

	private Dictionary<ushort, List<ushort>> GetReverseDependencies()
	{
		if (reverseDependencies != null)
		{
			return reverseDependencies;
		}
		var map = new Dictionary<ushort, List<ushort>>();
		foreach (KeyValuePair<ushort, PvfContentRecord> pair in quests)
		{
			HashSet<ushort> deps = new HashSet<ushort>();
			if (pair.Value.Sections.TryGetProperty("[pre required quest]", out JsonElement preElem))
			{
				foreach (JsonElement item in preElem.EnumerateArray().SelectMany((JsonElement g) => g.EnumerateArray()))
				{
					if (item.ValueKind == JsonValueKind.Number && item.TryGetUInt16(out ushort depId) && depId > 0 && depId < ushort.MaxValue)
					{
						deps.Add(depId);
					}
				}
			}
			if (pair.Value.Sections.TryGetProperty("[pre required quest answer]", out JsonElement ansElem))
			{
				foreach (JsonElement group in ansElem.EnumerateArray())
				{
					if (group.GetArrayLength() >= 1 && group[0].ValueKind == JsonValueKind.Number && group[0].TryGetUInt16(out ushort depId) && depId > 0 && depId < ushort.MaxValue)
					{
						deps.Add(depId);
					}
				}
			}
			foreach (ushort depId in deps)
			{
				if (!map.TryGetValue(depId, out List<ushort>? list))
				{
					list = new List<ushort>();
					map[depId] = list;
				}
				list.Add(pair.Key);
			}
		}
		reverseDependencies = map;
		return map;
	}

	public bool IsAccountScopedQuest(ushort quest)
	{
		if (quest == 23146 || IsStoryBook(quest))
		{
			return true;
		}
		return quests.TryGetValue(quest, out PvfContentRecord? rec) && rec.Sections.TryGetProperty("[synchronization server group account quest]", out JsonElement _);
	}

	public (ushort[] Collisions, ushort[] Dependents) InspectQuestRelations(ushort quest, IReadOnlySet<uint> completed, IReadOnlySet<ushort> active)
	{
		ushort[] blockingCollisions = collisions.TryGetValue(quest, out HashSet<ushort>? collSet)
			? collSet.Where((ushort c) => c != quest && (completed.Contains(c) || active.Contains(c))).Order().ToArray()
			: Array.Empty<ushort>();

		Dictionary<ushort, List<ushort>> rev = GetReverseDependencies();
		ushort[] dependents = rev.TryGetValue(quest, out List<ushort>? depList)
			? depList.Where((ushort d) => d != quest && (completed.Contains(d) || active.Contains(d))).Distinct().Order().ToArray()
			: Array.Empty<ushort>();
		return (blockingCollisions, dependents);
	}

	public Dictionary<ushort, byte> DefaultQuestionAnswers(IEnumerable<ushort> completedQuests, IReadOnlyDictionary<ushort, byte>? existingAnswers = null)
	{
		HashSet<ushort> batch = completedQuests.ToHashSet();
		Dictionary<ushort, byte> result = new Dictionary<ushort, byte>();
		foreach (ushort qid in batch)
		{
			if (!quests.TryGetValue(qid, out PvfContentRecord? rec) || !rec.Sections.TryGetProperty("[pre required quest answer]", out JsonElement ansElem))
			{
				continue;
			}
			foreach (JsonElement g in ansElem.EnumerateArray())
			{
				if (g.GetArrayLength() == 2 && g[0].TryGetUInt16(out ushort preId) && g[1].TryGetByte(out byte requiredAns) && batch.Contains(preId))
				{
					if (existingAnswers == null || !existingAnswers.ContainsKey(preId))
					{
						result.TryAdd(preId, requiredAns);
					}
				}
			}
		}
		foreach (ushort qid in batch)
		{
			if (result.ContainsKey(qid) || (existingAnswers != null && existingAnswers.ContainsKey(qid)))
			{
				continue;
			}
			if (!quests.TryGetValue(qid, out PvfContentRecord? rec) || !SingleString(rec.Sections, "[type]", out string? qType) || qType != "[question]")
			{
				continue;
			}
			if (rec.Sections.TryGetProperty("[question info]", out JsonElement qInfo) && qInfo.GetArrayLength() == 1 && qInfo[0].GetArrayLength() >= 4)
			{
				int choices = qInfo[0].GetArrayLength() - 2;
				if (TryCapturedTrainingQuestionAnswer(qid, choices, out byte captured))
				{
					result[qid] = captured;
					continue;
				}
			}
			// Fallback: pick first authored answer referenced by any follower, else 0.
			byte fallback = 0;
			if (GetReverseDependencies().TryGetValue(qid, out List<ushort>? followers))
			{
				foreach (ushort fId in followers.Order())
				{
					if (quests.TryGetValue(fId, out PvfContentRecord? fRec) && fRec.Sections.TryGetProperty("[pre required quest answer]", out JsonElement fAns))
					{
						foreach (JsonElement g in fAns.EnumerateArray())
						{
							if (g.GetArrayLength() == 2 && g[0].TryGetUInt16(out ushort p) && p == qid && g[1].TryGetByte(out byte a))
							{
								fallback = a;
								goto FoundFallback;
							}
						}
					}
				}
			}
			FoundFallback:
			result[qid] = fallback;
		}
		return result;
	}

	public Dictionary<ushort, byte> BackfillMissingPreAnswers(IEnumerable<ushort> uncompletedQuests, IReadOnlySet<uint> remainingCompleted, IReadOnlyDictionary<ushort, byte>? existingAnswers)
	{
		Dictionary<ushort, byte> backfill = new Dictionary<ushort, byte>();
		foreach (ushort qid in uncompletedQuests)
		{
			if (!quests.TryGetValue(qid, out PvfContentRecord? rec) || !rec.Sections.TryGetProperty("[pre required quest answer]", out JsonElement ansElem))
			{
				continue;
			}
			foreach (JsonElement g in ansElem.EnumerateArray())
			{
				if (g.GetArrayLength() == 2 && g[0].TryGetUInt16(out ushort preId) && g[1].TryGetByte(out byte requiredAns))
				{
					if (remainingCompleted.Contains(preId) && (existingAnswers == null || !existingAnswers.ContainsKey(preId)))
					{
						backfill.TryAdd(preId, requiredAns);
					}
				}
			}
		}
		return backfill;
	}

	public QuestCascadePlan PlanCascadeUncomplete(IEnumerable<ushort> roots, IReadOnlyCollection<uint> completed, IReadOnlyList<QuestRecord> active)
	{
		HashSet<uint> remainingCompleted = completed.ToHashSet();
		HashSet<ushort> activeIds = active.Select((QuestRecord q) => q.Id).ToHashSet();
		HashSet<ushort> uncomplete = new HashSet<ushort>();
		HashSet<ushort> abandon = new HashSet<ushort>();
		Queue<ushort> queue = new Queue<ushort>();

		foreach (ushort root in roots)
		{
			if (remainingCompleted.Remove(root) && uncomplete.Add(root))
			{
				queue.Enqueue(root);
			}
		}

		Dictionary<ushort, List<ushort>> rev = GetReverseDependencies();
		while (queue.Count > 0)
		{
			ushort current = queue.Dequeue();
			// 1. Any colliding quest that is currently completed or active blocks re-accepting `current`.
			if (collisions.TryGetValue(current, out HashSet<ushort>? collSet))
			{
				foreach (ushort collId in collSet)
				{
					if (collId == current) continue;
					if (remainingCompleted.Remove(collId) && uncomplete.Add(collId))
					{
						queue.Enqueue(collId);
					}
					if (activeIds.Remove(collId))
					{
						abandon.Add(collId);
					}
				}
			}
			// 2. Any downstream quest whose prerequisites or pre-answer are no longer met without `current`.
			if (rev.TryGetValue(current, out List<ushort>? depList))
			{
				foreach (ushort depId in depList)
				{
					if (depId == current) continue;
					bool stillCompleted = remainingCompleted.Contains(depId);
					bool stillActive = activeIds.Contains(depId);
					if (!stillCompleted && !stillActive) continue;

					bool prereqBroken = !MeetsPrerequisites(depId, remainingCompleted);
					bool preAnswerBroken = quests.TryGetValue(depId, out PvfContentRecord? depRec)
						&& depRec.Sections.TryGetProperty("[pre required quest answer]", out JsonElement ansElem)
						&& !ansElem.EnumerateArray().Any((JsonElement g) => g.GetArrayLength() == 2 && g[0].TryGetUInt16(out ushort p) && remainingCompleted.Contains(p));

					if (prereqBroken || preAnswerBroken)
					{
						if (stillCompleted && remainingCompleted.Remove(depId) && uncomplete.Add(depId))
						{
							queue.Enqueue(depId);
						}
						if (stillActive && activeIds.Remove(depId))
						{
							abandon.Add(depId);
						}
					}
				}
			}
		}
		return new QuestCascadePlan(uncomplete.Order().ToArray(), abandon.Order().ToArray());
	}

	public bool IsHiddenOrNonQuestBook(ushort quest)
	{
		return _excluded.TryGetValue(quest, out string? exReason)
			&& (exReason == "Hidden from the ordinary quest list" || exReason == "Not an ordinary quest-book grade");
	}

	public QuestAcceptDiagnostics ExplainAcceptBlock(
		CharacterRecord character,
		ushort quest,
		IReadOnlySet<uint> completedSet,
		IReadOnlySet<ushort> activeSet,
		IReadOnlyDictionary<ushort, byte>? preloadedAnswers = null,
		uint? preloadedFame = null,
		Func<ushort, bool>? storyBookUnlockedOverride = null)
	{
		if (!quests.TryGetValue(quest, out PvfContentRecord? record))
		{
			return new QuestAcceptDiagnostics(false, false, "任务不在当前 PVF 目录中", Array.Empty<ushort>(), Array.Empty<ushort>());
		}
		bool supported = Supports(quest);
		if (!supported)
		{
			string detail;
			if (_excluded.TryGetValue(quest, out string? exReason) && !string.IsNullOrWhiteSpace(exReason))
			{
				detail = exReason switch
				{
					"Hidden from the ordinary quest list" => "PVF 标记为隐藏或历史活动任务，游戏普通任务栏不展示",
					"Not an ordinary quest-book grade" => "属于称号簿、地下城与生活等独立系统分类，非普通任务栏接取",
					_ => $"服务端暂未实现该任务目标（{exReason}），取消后无法在游戏内重新接取",
				};
			}
			else
			{
				detail = "服务端暂未实现该任务目标，取消后无法在游戏内重新接取";
			}
			return new QuestAcceptDiagnostics(false, false, detail, Array.Empty<ushort>(), Array.Empty<ushort>());
		}
		if (!character.TutorialCompleted)
		{
			return new QuestAcceptDiagnostics(true, false, "需先完成序章/赛丽亚房间教程", Array.Empty<ushort>(), Array.Empty<ushort>());
		}
		if (character.Level < 2)
		{
			return new QuestAcceptDiagnostics(true, false, "角色等级需 ≥ 2 才能接取任务", Array.Empty<ushort>(), Array.Empty<ushort>());
		}
		if (IsStoryBook(quest))
		{
			bool unlocked = storyBookUnlockedOverride != null
				? storyBookUnlockedOverride(quest)
				: StoryBookUnlocked?.Invoke(character.AccountId, character.Id, quest) == true;
			if (!unlocked)
			{
				return new QuestAcceptDiagnostics(true, false, "需先在游戏内使用对应故事簿道具解锁", Array.Empty<ushort>(), Array.Empty<ushort>());
			}
		}
		if (SingleString(record.Sections, "[grade]", out string? gradeVal) && gradeVal == "[arad odyssey]")
		{
			if (!character.IsOdyssey || Odyssey == null)
			{
				return new QuestAcceptDiagnostics(true, false, "仅限阿拉德探险模式未毕业角色接取", Array.Empty<ushort>(), Array.Empty<ushort>());
			}
		}
		else if (Odyssey != null && !Odyssey.CanAccept(character, quest) && !OdysseyBranchChoices(character.Level, character.Job).Contains(quest))
		{
			return new QuestAcceptDiagnostics(true, false, "阿拉德探险阶段角色无法接取该普通任务", Array.Empty<ushort>(), Array.Empty<ushort>());
		}
		if (!MatchesCharacter(character, record.Sections))
		{
			return new QuestAcceptDiagnostics(true, false, "当前角色职业、转职或觉醒阶段与任务要求不匹配", Array.Empty<ushort>(), Array.Empty<ushort>());
		}
		if (record.Sections.TryGetProperty("[level]", out JsonElement levelElem) && levelElem.GetArrayLength() > 0 && levelElem[0].GetArrayLength() >= 2)
		{
			int minLv = levelElem[0][0].GetInt32();
			int maxLv = levelElem[0][1].GetInt32();
			if (character.Level < minLv || character.Level > maxLv)
			{
				return new QuestAcceptDiagnostics(true, false, $"角色等级需在 Lv.{minLv}–{maxLv} 区间（当前 Lv.{character.Level}）", Array.Empty<ushort>(), Array.Empty<ushort>());
			}
		}
		uint fame = preloadedFame ?? NabelQuestFame?.Invoke(character) ?? 0u;
		if (quest == EmberGuide && fame < EmberFame)
		{
			return new QuestAcceptDiagnostics(true, false, $"名望不足（需要 {EmberFame}，当前 {fame}）", Array.Empty<ushort>(), Array.Empty<ushort>());
		}
		if (ConquestGuides.ContainsKey(quest) && Objective(quest) is PvfQuestObjectives.ClearDungeon guide && GuideThreshold(record, guide) is uint threshold && fame < threshold)
		{
			return new QuestAcceptDiagnostics(true, false, $"名望不足（需要 {threshold}，当前 {fame}）", Array.Empty<ushort>(), Array.Empty<ushort>());
		}
		if (quest is 22947 or 22948 && fame < Cn110RaidClearQuest.NabelMinimumFame)
		{
			return new QuestAcceptDiagnostics(true, false, $"名望不足（需要 {Cn110RaidClearQuest.NabelMinimumFame}，当前 {fame}）", Array.Empty<ushort>(), Array.Empty<ushort>());
		}

		if (!MeetsPrerequisites(quest, completedSet))
		{
			var groups = prerequisiteGroups.GetValueOrDefault(quest) ?? Array.Empty<uint[]>();
			ushort[] missing = groups.Length > 0
				? groups[0].Where((uint id) => id <= ushort.MaxValue && !completedSet.Contains(id)).Select((uint id) => (ushort)id).ToArray()
				: Array.Empty<ushort>();
			string hint = missing.Length > 0
				? "前置任务未完成：" + string.Join("、", missing.Take(5).Select((ushort m) => $"#{m}"))
				: "前置任务未完成";
			return new QuestAcceptDiagnostics(true, false, hint, Array.Empty<ushort>(), missing);
		}

		if (record.Sections.TryGetProperty("[pre required quest answer]", out JsonElement preAnsElem))
		{
			IReadOnlyDictionary<ushort, byte>? answers = preloadedAnswers ?? AnswerSource?.Invoke(character.AccountId, character.Id);
			bool answerOk = answers != null && preAnsElem.EnumerateArray().Any((JsonElement g) =>
				g.GetArrayLength() == 2 && g[0].TryGetUInt16(out ushort preQ) && g[1].TryGetByte(out byte reqA)
				&& completedSet.Contains(preQ) && answers.TryGetValue(preQ, out byte actualA) && actualA == reqA);
			if (!answerOk)
			{
				List<string> expected = new List<string>();
				foreach (JsonElement g in preAnsElem.EnumerateArray())
				{
					if (g.GetArrayLength() == 2 && g[0].TryGetUInt16(out ushort preQ) && g[1].TryGetByte(out byte reqA))
					{
						if (!completedSet.Contains(preQ))
							expected.Add($"#{preQ}(未完成)");
						else if (answers == null || !answers.TryGetValue(preQ, out byte actualA))
							expected.Add($"#{preQ}(缺少问答记录)");
						else
							expected.Add($"#{preQ}(已选分支{actualA}，需分支{reqA})");
					}
				}
				string ansHint = expected.Count > 0
					? "前置问答分支未满足：" + string.Join(" / ", expected.Take(3))
					: "前置问答分支未满足";
				return new QuestAcceptDiagnostics(true, false, ansHint, Array.Empty<ushort>(), Array.Empty<ushort>());
			}
		}

		if (collisions.TryGetValue(quest, out HashSet<ushort>? collSet))
		{
			ushort[] blocking = collSet.Where((ushort c) => c != quest && (completedSet.Contains(c) || activeSet.Contains(c))).Order().ToArray();
			if (blocking.Length > 0)
			{
				string collHint = "与互斥任务冲突：" + string.Join("、", blocking.Take(5).Select((ushort b) => $"#{b}"));
				return new QuestAcceptDiagnostics(true, false, collHint, blocking, Array.Empty<ushort>());
			}
		}

		return new QuestAcceptDiagnostics(true, true, null, Array.Empty<ushort>(), Array.Empty<ushort>());
	}
}
