using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;



























public sealed class PvfNabelAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	private readonly Dictionary<(int Dungeon, byte Difficulty), QuestAdventureProfile> profiles = new Dictionary<(int, byte), QuestAdventureProfile>();

	/// <summary>
	/// Every [dungeon info] of the Nabel story chain (quests 22910..22922). Rules below are limited
	/// to this set so no unmodified dungeon changes behaviour.
	/// </summary>
	public static readonly uint[] ScenarioDungeons = new uint[10] { 100004480u, 100004481u, 100004482u, 100004483u, 100004484u, 100004485u, 100004486u, 100004487u, 100004488u, 100004489u };

	/// <summary>
	/// The story chain in authored order. Evidence: list/quest.lst objectId of each .qst, then each
	/// quest's <c>[relation quest]</c> (= the successor it hands to) and <c>[pre required quest]</c>
	/// (= its predecessor), read through the editor MCP:
	///   22910 (01.qst, relation 22911) -&gt; 22911 (02, -&gt;22922) -&gt; 22922 (02_1, -&gt;22912)
	///   -&gt; 22912 (03, -&gt;22913) -&gt; 22913 (04, -&gt;22914) -&gt; 22914 (05, -&gt;22915)
	///   -&gt; 22915 (06, -&gt;22918) -&gt; 22918 (09, -&gt;22919) -&gt; 22919 (10, -&gt;22916)
	///   -&gt; 22916 (07, -&gt;22917) -&gt; 22917 (08, -&gt;22920) -&gt; 22920 (11, -&gt;22921)
	///   -&gt; 22921 (12, -&gt;22957).
	/// The .qst file numbers are NOT the chain order (09.qst is 22918, 07.qst is 22916, 08.qst is
	/// 22917, 10.qst is 22919), so anything that walks this chain must use these ids, never the file
	/// index. Everything after 22912 also carries <c>[npc index] -1</c>, i.e. it can never be handed
	/// out by an NPC — that is the mechanical shape of "22912 之后断档".
	/// </summary>
	public static readonly ushort[] ScenarioQuests = new ushort[13] { 22910, 22911, 22922, 22912, 22913, 22914, 22915, 22918, 22919, 22916, 22917, 22920, 22921 };

	/// <summary>
	/// The quest a scenario quest hands to, straight from its <c>[relation quest]</c> row. Used at
	/// settlement so a chain quest that completes inside a dungeon still names (and pushes) its
	/// successor, even though 22913/22914/22915/22916/22917/22918/22919/22920 have no NPC to grant it.
	/// </summary>
	public static ushort? Successor(ushort quest)
	{
		int index = Array.IndexOf(ScenarioQuests, quest);
		if (index < 0 || index + 1 >= ScenarioQuests.Length)
		{
			return null;
		}
		return ScenarioQuests[index + 1];
	}

	/// <summary>True for any quest of the 13-quest Nabel story chain.</summary>
	public static bool IsScenarioChainQuest(ushort quest)
	{
		return Array.IndexOf(ScenarioQuests, quest) >= 0;
	}


	/// <summary>
	/// The scenario quests that actually author a dungeon, i.e. the only ones that can own a dungeon
	/// adventure profile. PVF evidence (editor MCP read_file_slice of each artificialgodraid_*.qst):
	/// 03.qst 22912 -> 100004481, 04.qst 22913 -> 100004482, 05.qst 22914 -> 100004483,
	/// 06.qst 22915 -> 100004484, 07.qst 22916 -> 100004485, 08.qst 22917 -> 100004488,
	/// 09.qst 22918 -> 100004489, 10.qst 22919 -> 100004486, 11.qst 22920 -> 100004487.
	/// 01.qst (22910) and 02.qst (22911) are `[meet npc]`, 02_1.qst (22922) is `[reach the range]` and
	/// 12.qst (22921) is `[meet npc]` + `arrive in town`; none of them carries `[dungeon info]`, so a
	/// dungeon profile is impossible for them by construction and they must not be reported as a gap.
	/// </summary>
	public static readonly ushort[] ScenarioDungeonQuests = new ushort[9] { 22912, 22913, 22914, 22915, 22916, 22917, 22918, 22919, 22920 };

	public static bool IsScenarioDungeon(uint dungeon)
	{
		return Array.IndexOf(ScenarioDungeons, dungeon) >= 0;
	}

	/// <summary>
	/// Maps an authored terminal cell can legally end in: the cell map plus every map of its
	/// `layered` stack, in authoring order (QuestAdventureRoom.Scenes is the base room plus layers).
	/// Empty for a single-map cell, so the caller keeps the unmodified behaviour there.
	/// </summary>
	public static uint[] TerminalEndpoints(QuestAdventureProfile? profile, int room)
	{
		if (profile == null || !profile.Graph || room < 0 || room >= profile.Rooms.Length)
		{
			return Array.Empty<uint>();
		}
		QuestAdventureRoom[] scenes = profile.Rooms[room].Scenes.ToArray();
		if (scenes.Length < 2)
		{
			return Array.Empty<uint>();
		}
		return scenes.Select((QuestAdventureRoom s) => s.Map.MapId).ToArray();
	}

	/// <summary>True when <paramref name="map"/> is one of the authored endpoints of that cell.</summary>
	public static bool IsTerminalEndpoint(QuestAdventureProfile? profile, int room, uint map)
	{
		return Array.IndexOf(TerminalEndpoints(profile, room), map) >= 0;
	}

	/// <summary>
	/// The quest's objective map when the run has already retired that authored endpoint.
	///
	/// Used at settlement: a [clear map] objective names a layered map, while the run may finish on
	/// the cell's base map (or may have left the layered segment through a ReturnToBase edge), so
	/// the settlement must report the objective map that was actually cleared instead of only the
	/// map the player is standing on when the clear fires.
	/// </summary>
	public static int? ClearedObjectiveMap(QuestAdventureState? run)
	{
		if (run == null)
		{
			return null;
		}
		QuestAdventureProfile profile = run.Profile;
		uint objective = profile.ObjectiveMap;
		if (!IsScenarioDungeon(profile.Id) || !profile.Graph || objective == 0)
		{
			return null;
		}
		if (run.Room != profile.Rooms.Length - 1 || run.CurrentRoom.Map.MapId == objective)
		{
			return null;
		}
		QuestAdventureRoom[] scenes = profile.Rooms[run.Room].Scenes.ToArray();
		for (int index = 0; index < scenes.Length; index++)
		{
			QuestAdventureRoom scene = scenes[index];
			if (scene.Map.MapId != objective)
			{
				continue;
			}
			int layer = index - 1;
			if (!run.Visited.Contains((run.Room, layer)))
			{
				return null;
			}
			byte[][] blocking = scene.Map.Records.Where((byte[] r) => !scene.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))).ToArray();
			if (blocking.Length == 0)
			{
				return null;
			}
			if (blocking.Any((byte[] r) => !run.SceneDead(run.Room, layer, BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))
			{
				return null;
			}
			return checked((int)objective);
		}
		return null;
	}

	/// <summary>
	/// True when the run stands on a layered endpoint of its terminal cell and every blocking actor
	/// of that map is retired — a proven dungeon endpoint. The settlement uses it so the
	/// [clear a dungeon] quests 22913/22916/22917/22918 (whose dgn files each carry a `layered`
	/// stack in the last cell) settle from any actual endpoint.
	/// </summary>
	public static bool AtClearedEndpoint(QuestAdventureState? run)
	{
		if (run == null || !IsScenarioDungeon(run.Profile.Id))
		{
			return false;
		}
		QuestAdventureRoom room = run.CurrentRoom;
		if (run.Room != run.Profile.Rooms.Length - 1 || !IsTerminalEndpoint(run.Profile, run.Room, room.Map.MapId) || room.Map.MapId == run.Profile.Rooms[run.Room].Map.MapId)
		{
			return false;
		}
		byte[][] blocking = room.Map.Records.Where((byte[] r) => !room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))).ToArray();
		if (blocking.Length == 0)
		{
			return false;
		}
		return blocking.All((byte[] r) => run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))));
	}

	public QuestAdventureProfile Build(int dungeon, byte difficulty)
	{
		if (!profiles.TryGetValue((dungeon, difficulty), out QuestAdventureProfile value))
		{
			profiles.Add((dungeon, difficulty), value = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildObjectRaid(dungeon, envelope).SelectDifficulty(difficulty));
		}
		return value;
	}
}
