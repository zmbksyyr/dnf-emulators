using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAsrahanPreCatalog
{
	public sealed record Position(int X, int Y);

	public sealed record Cell(Position Position, int[] Maps, int Doors, bool Boss);

	public sealed record Area(int Town, int Index, int X, int Y, int Level, int World, int[] Quests);

	public sealed record Beast(int Id, string Weather, int Passive, int[] Npcs, int SkillMilliseconds);

	public sealed record Boss(int Id, string Weather, string Opposition, int Map, int LinkedMap, int[] PathGates, int[] Monsters);

	public sealed record Mode(int Id, int Fame, int RecoveryItem, int ClearBooster, int? PcRoomBooster, bool ResetCooldown);

	public sealed record Timing(int Clear, int Start, int Select, int Disconnect, int Reward, int Return, int Movie, int[] Retry);

	public const string Path = "contents/2024/asrahanpre/etc/asrahanpre.cos";

	public const string ClientPath = "contents/2024/asrahanpre/etc/clientonly.cos";

	public int Dungeon { get; }

	public int Channel { get; }

	public int ChannelFame { get; }

	public int OpenEvent { get; }

	public int? ChannelQuest { get; }

	public int Level { get; }

	public int BasisLevel { get; }

	public int Members { get; }

	public int Fatigue { get; }

	public int WeeklyEntries { get; }

	public int WeeklyRewards { get; }

	public int CoinLimit { get; }

	public int BirthMemoryCoins { get; }

	public string BirthMemoryText { get; }

	public int AttackMemoryBonus { get; }

	public int[] OppositionBonus { get; }

	public FrozenDictionary<int, int[]> BeastBonuses { get; }

	public int RetryItem { get; }

	public int AdditionalBooster { get; }

	public int[] PathGates { get; }

	public int[] ReviveMonsters { get; }

	public int[] ReviveRates { get; }

	public string[] WeeklyOrder { get; }

	public FrozenDictionary<string, int> WeatherBullets { get; }

	public int[] StartVoteText { get; }

	public int[] GiveUpVoteText { get; }

	public Area Recruiting { get; }

	public Area Waiting { get; }

	public Timing Times { get; }

	public FrozenDictionary<int, Beast> Beasts { get; }

	public FrozenDictionary<int, Boss> Bosses { get; }

	public Mode[] Modes { get; }

	public Cell[] Cells { get; }

	public Position Start { get; }

	public Position Final { get; }

	public Position[] BossPositions { get; }

	public Position[] LinkedPositions { get; }

	public PvfDungeonSpecialRewardCatalog.Dungeon Rewards { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfAsrahanPreCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, Func<string, string> expand, string pvfFingerprint)
	{
		PvfAsrahanPreCatalog pvfAsrahanPreCatalog = this;
		SortedDictionary<string, IReadOnlyList<PvfToken>> sources = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> cos = Read("contents/2024/asrahanpre/etc/asrahanpre.cos");
		IReadOnlyList<PvfToken> script = Read("contents/2024/asrahanpre/etc/clientonly.cos");
		Dungeon = Scalar("incount dungeon index", 1);
		IReadOnlyList<PvfToken> dungeon = Entity("dungeon", Dungeon);
		Level = PvfSpecialFields.Integer(dungeon, "minimum required level");
		BasisLevel = PvfSpecialFields.Integer(dungeon, "basis level");
		Members = Scalar("member limit for client", 1);
		Fatigue = Scalar("need fatigue");
		CoinLimit = Scalar("coin limit");
		bool flag = PvfSpecialFields.Text(dungeon, "dungeon type") != "pre asrahan";
		if (!flag)
		{
			int level = Level;
			flag = ((level < 1 || level > 255) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			int level = BasisLevel;
			flag2 = ((level < 1 || level > 255) ? true : false);
		}
		bool flag3 = flag2 || Level != Scalar("recommand level for client", 1);
		if (!flag3)
		{
			int level = Members;
			flag3 = ((level < 1 || level > 4) ? true : false);
		}
		if (flag3 || Members != PvfSpecialFields.Integer(dungeon, "limit party count") || CoinLimit != PvfSpecialFields.Integer(dungeon, "coin limit") || CoinLimit > 255 || Fatigue != 0 || !new string[3] { "no fatigue", "disable clear reward", "disable exp" }.All((string k) => dungeon.Any((PvfToken t) => t.Kind == 3 && t.Label == k)))
		{
			throw Bad("dungeon policy");
		}
		WeeklyEntries = Scalar("weekly max dungeon incount", 1);
		WeeklyRewards = Scalar("weekly max reward count", 1);
		if (WeeklyRewards > WeeklyEntries || WeeklyEntries > 255)
		{
			throw Bad("weekly limits");
		}
		Times = new Timing(Scalar("dungeon clear limit time", 1), Scalar("start time"), Scalar("select wait time"), Scalar("disconnect wait time"), Scalar("reward time"), Scalar("return to village time"), Scalar("success movie time"), Values(cos, "retry dungeon time"));
		if (Times.Retry.Any((int n) => n <= 0) || !Times.Retry.SequenceEqual(Times.Retry.Order()))
		{
			throw Bad("retry delays");
		}
		RetryItem = Scalar("give retry item", 1);
		AdditionalBooster = Scalar("additional clear reward booster", 1);
		StartVoteText = Values(cos, "dungeon start vote text", 2);
		GiveUpVoteText = Values(cos, "dungeon giveup vote text", 2);
		int[] array = Values(cos, "recruiting area", 4);
		int[] array2 = Values(cos, "party waiting area", 4);
		if (array[0] <= 0 || array[0] != array2[0] || array[1] == array2[1])
		{
			throw Bad("town identity");
		}
		IReadOnlyList<PvfToken> town = Entity("town", array[0]);
		Recruiting = Place(array, "normal");
		Waiting = Place(array2, "dungeon gate");
		if (Recruiting.World != Waiting.World || Recruiting.Level != Level || Waiting.Level != Level)
		{
			throw Bad("town gate");
		}
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(Read("etc/dungeonetc/antievilinfo.etc"), "specific info").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.OptionalInteger(b, "dungeon index") == pvfAsrahanPreCatalog.Dungeon);
		Channel = PvfSpecialFields.Integer(tokens, "channel kind");
		ChannelFame = PvfSpecialFields.Integer(tokens, "channel enter min fame");
		IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(Read("etc/enterablespecialchannel.cos"), "channel").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integer(b, "type") == pvfAsrahanPreCatalog.Channel);
		OpenEvent = PvfSpecialFields.Integer(tokens2, "open event");
		ChannelQuest = PvfSpecialFields.OptionalInteger(tokens2, "quest index");
		if (PvfSpecialFields.Integer(PvfSpecialFields.Blocks(Read("etc/channeltownlist.cos"), "channel info").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integer(b, "channel index") == pvfAsrahanPreCatalog.Channel), "town index") != Recruiting.Town)
		{
			throw Bad("channel town");
		}
		int? channelQuest = ChannelQuest;
		if (channelQuest.HasValue && channelQuest.GetValueOrDefault() > 0)
		{
			Entity("quest", ChannelQuest.Value);
		}
		int[] array3 = Values(cos, "disconnect recover reward item");
		int[] clear = Values(cos, "disconnect clear reward booster", array3.Length);
		int[] pc = PvfSpecialFields.Integers(cos, "disconnect clear reward pcroom booster");
		int[] cooldown = Values(cos, "reset skill cool time", array3.Length);
		PvfToken[][] fameRows = PvfSpecialFields.Blocks(tokens, "difficult").Single().Chunk(2)
			.ToArray();
		if (array3.Length != 2 || (pc.Length != 0 && pc.Length != array3.Length) || cooldown.Any(delegate(int v)
		{
			bool flag4 = (uint)v <= 1u;
			return !flag4;
		}) || fameRows.Length != array3.Length || fameRows.Any((PvfToken[] r) => r.Length != 2 || !r[1].IsInteger || r[1].Bits < 0))
		{
			throw Bad("mode columns");
		}
		Modes = array3.Select(delegate(int item, int i)
		{
			if (fameRows[i][0].Text != ((i == 0) ? "normal" : "expert") || item <= 0 || clear[i] <= 0 || (pc.Length != 0 && pc[i] <= 0))
			{
				throw Bad("mode identity");
			}
			return new Mode(i, fameRows[i][1].Bits, item, clear[i], (pc.Length == 0) ? ((int?)null) : new int?(pc[i]), cooldown[i] != 0);
		}).ToArray();
		foreach (int item in array3.Concat(clear).Concat(pc).Append(RetryItem)
			.Append(AdditionalBooster)
			.Distinct())
		{
			Entity("stackable", item);
		}
		Dictionary<int, int> cooldowns = Values(script, "natural beast skill cool time").Chunk(2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]);
		Beasts = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(cos, "natural beast info").Single(), "info").Select(delegate(IReadOnlyList<PvfToken> b)
		{
			int num2 = PvfSpecialFields.Integer(b, "passive index");
			Entity("passiveobject", num2);
			int[] array6 = Values(b, "npc index", 3);
			int[] array7 = array6;
			foreach (int id2 in array7)
			{
				Entity("npc", id2);
			}
			return new Beast(PvfSpecialFields.Integer(b, "id"), PvfSpecialFields.Text(b, "type"), num2, array6, cooldowns[num2]);
		}).ToFrozenDictionary((Beast b) => b.Id);
		Bosses = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(cos, "monster info").Single(), "info").Select(delegate(IReadOnlyList<PvfToken> b)
		{
			Boss boss = new Boss(PvfSpecialFields.Integer(b, "id"), PvfSpecialFields.Text(b, "type"), PvfSpecialFields.Text(b, "opposition type"), PvfSpecialFields.Integer(b, "map index"), PvfSpecialFields.Integer(b, "linked map index"), Values(b, "pathgate index", 2), Values(b, "monster index", 2));
			int[] monsters = boss.Monsters;
			foreach (int id2 in monsters)
			{
				Entity("monster", id2);
			}
			monsters = boss.PathGates;
			foreach (int id3 in monsters)
			{
				Entity("passiveobject", id3);
			}
			return boss;
		}).ToFrozenDictionary((Boss b) => b.Id);
		WeeklyOrder = (from t in PvfSpecialFields.Field(cos, "weekly beast list")
			select t.Text ?? throw Bad("weekly weather")).ToArray();
		WeatherBullets = PvfSpecialFields.Field(cos, "weather bullet").Chunk(2).ToFrozenDictionary(delegate(PvfToken[] r)
		{
			if (r.Length == 2)
			{
				string text2 = r[0].Text;
				if (text2 != null)
				{
					return text2;
				}
			}
			throw Bad("weather bullet");
		}, delegate(PvfToken[] r)
		{
			if (!r[1].IsInteger || r[1].Bits <= 0)
			{
				throw Bad("weather bullet");
			}
			return r[1].Bits;
		});
		HashSet<string> weatherSet = Beasts.Values.Select((Beast b) => b.Weather).ToHashSet<string>(StringComparer.Ordinal);
		if (Beasts.Count != 5 || Bosses.Count != 5 || Beasts.Keys.Intersect(Bosses.Keys).Any() || weatherSet.Count != 5 || !weatherSet.SetEquals(WeeklyOrder) || WeeklyOrder.Length != 5 || !weatherSet.SetEquals(WeatherBullets.Keys) || !weatherSet.SetEquals(Bosses.Values.Select((Boss b) => b.Weather)) || Bosses.Values.Any((Boss b) => b.Opposition == b.Weather || !weatherSet.Contains(b.Opposition)) || Bosses.Values.SelectMany((Boss b) => b.Monsters).Distinct().Count() != 10 || Beasts.Values.Any((Beast b) => b.Id <= 0 || b.SkillMilliseconds <= 0 || b.Npcs.Distinct().Count() != 3))
		{
			throw Bad("weather and actor identities");
		}
		foreach (int value2 in WeatherBullets.Values)
		{
			Entity("passiveobject", value2);
		}
		AttackMemoryBonus = Scalar("attack bonus room clear damage bonus");
		OppositionBonus = Values(cos, "opposition weak damage bonus", 3);
		BeastBonuses = Values(cos, "natural beast damage bonus").Chunk(4).ToFrozenDictionary((int[] r) => r[0], (int[] r) => r[1..]);
		if (OppositionBonus.Any((int n) => n < 0) || BeastBonuses.Any<KeyValuePair<int, int[]>>((KeyValuePair<int, int[]> b) => b.Value.Length != 3 || b.Value.Any((int n) => n < 0) || !pvfAsrahanPreCatalog.Beasts.Values.Any((Beast v) => v.Passive == b.Key)))
		{
			throw Bad("damage bonuses");
		}
		BirthMemoryText = expand("<32::Pah_Buff_Explain_03>");
		Match match = Regex.Match(BirthMemoryText, "复活币个数\\s*\\+([0-9]+)");
		if (!match.Success || !int.TryParse(match.Groups[1].Value, out var result) || result < 0 || CoinLimit + result > 255)
		{
			throw Bad("current birth memory text");
		}
		BirthMemoryCoins = result;
		BossPositions = Positions("monster positions");
		LinkedPositions = Positions("linked positions");
		Start = Coordinate("start map");
		Final = Coordinate("boss map");
		int[] size = Values(dungeon, "size", 2);
		string[] array4 = (from s in PvfSpecialFields.Text(dungeon, "greed").Split('\n')
			select s.Trim() into s
			where s.Length > 0
			select s).ToArray();
		if (size.Any((int n) => n <= 0) || array4.Length != size[1] || array4.Any((string s) => s.Length != size[0] * 2 || s.Any((char c) => (c < 'A' || c > 'P') ? true : false)) || BossPositions.Concat(LinkedPositions).Distinct().Count() != 10)
		{
			throw Bad("maze dimensions");
		}
		List<Cell> list = new List<Cell>();
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(dungeon, "map specification");
		int num = 0;
		while (num < readOnlyList.Count)
		{
			string text = readOnlyList[num++].Text ?? throw Bad("map kind");
			flag3 = ((text == "map" || text == "boss") ? true : false);
			if (!flag3 || num + 2 >= readOnlyList.Count || !readOnlyList[num].IsInteger || !readOnlyList[num + 1].IsInteger)
			{
				throw Bad("map cell");
			}
			Position position = new Position(readOnlyList[num++].Bits, readOnlyList[num++].Bits);
			List<int> list2 = new List<int>();
			while (num < readOnlyList.Count && readOnlyList[num].IsInteger)
			{
				int bits = readOnlyList[num++].Bits;
				Entity("map", bits);
				list2.Add(bits);
			}
			if (position.X < 0 || position.X >= size[0] || position.Y < 0 || position.Y >= size[1] || list2.Count == 0 || list2.Distinct().Count() != list2.Count || array4[position.Y][position.X * 2] != array4[position.Y][position.X * 2 + 1])
			{
				throw Bad("map bounds/candidates");
			}
			list.Add(new Cell(position, list2.ToArray(), array4[position.Y][position.X * 2] - 65, text == "boss"));
		}
		Cells = list.ToArray();
		if (Cells.Select((Cell c) => c.Position).Distinct().Count() != Cells.Length || !Cells.Any((Cell c) => c.Position == pvfAsrahanPreCatalog.Start && !c.Boss && c.Maps.Length == 1) || Cells.Count((Cell c) => c.Boss) != 1 || !Cells.Any((Cell c) => c.Position == pvfAsrahanPreCatalog.Final && c.Boss) || !BossPositions.Contains(Final))
		{
			throw Bad("start/final cells");
		}
		Cell[] cells = Cells;
		foreach (Cell cell in cells)
		{
			IEnumerable<int> enumerable;
			if (!BossPositions.Contains(cell.Position))
			{
				if (!LinkedPositions.Contains(cell.Position))
				{
					IEnumerable<int> maps = cell.Maps;
					enumerable = maps;
				}
				else
				{
					enumerable = Bosses.Values.Select((Boss b) => b.LinkedMap);
				}
			}
			else
			{
				enumerable = Bosses.Values.Select((Boss b) => b.Map);
			}
			IEnumerable<int> enumerable2 = enumerable;
			if (!cell.Maps.ToHashSet().SetEquals(enumerable2) || (!BossPositions.Contains(cell.Position) && !LinkedPositions.Contains(cell.Position) && cell.Maps.Length != 1))
			{
				throw Bad("paired room candidates");
			}
		}
		PathGates = Values(dungeon, "pathgate object");
		int[] pathGates = PathGates;
		foreach (int id in pathGates)
		{
			Entity("passiveobject", id);
		}
		IReadOnlyList<PvfToken> script2 = PvfSpecialFields.Blocks(dungeon, "revive or reserve in map").Single();
		int[] array5 = Values(script2, "kill monster");
		ReviveMonsters = array5[1..];
		ReviveRates = Values(script2, "revive hp mp rate", 2);
		if (array5[0] != ReviveMonsters.Length || !ReviveMonsters.ToHashSet().SetEquals(Bosses.Values.Select((Boss b) => b.Monsters[0])) || ReviveRates.Any((int n) => (n < 0 || n > 100) ? true : false))
		{
			throw Bad("revival policy");
		}
		Rewards = new PvfDungeonSpecialRewardCatalog(Read("etc/dungeonspecialreward.etc")).Dungeons[Dungeon];
		if (!Rewards.Enabled || Modes.Any((Mode m) => !pvfAsrahanPreCatalog.Rewards.Roots.Any((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind == 0 && r.Difficulty == m.Id && r.Subselector == 1 && r.Weight > 0)))
		{
			throw Bad("normal reward pools");
		}
		foreach (uint item2 in Rewards.Roots.Select((PvfDungeonSpecialRewardCatalog.Root r) => r.Recipe).Distinct())
		{
			Entity("stackable", checked((int)item2));
		}
		if (pvfFingerprint.Length != 64 || !pvfFingerprint.All(Uri.IsHexDigit))
		{
			throw Bad("PVF fingerprint");
		}
		SourcePaths = sources.Keys.ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			pvfFingerprint = pvfFingerprint,
			BirthMemoryText = BirthMemoryText,
			sources = Enumerable.Select(sources, (KeyValuePair<string, IReadOnlyList<PvfToken>> p) => new
			{
				path = p.Key,
				tokens = p.Value.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text })
			})
		}))).ToLowerInvariant();
		Position Coordinate(string name)
		{
			int[] array6 = Values(dungeon, name, 2);
			return new Position(array6[0], array6[1]);
		}
		IReadOnlyList<PvfToken> Entity(string kind, int arg)
		{
			return Read(resolve(kind, arg));
		}
		Area Place(int[] values, string kind)
		{
			IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Blocks(town, "area").Single((IReadOnlyList<PvfToken> a) => a[0].IsInteger && a[0].Bits == values[1]);
			int num2 = readOnlyList2.ToList().FindIndex((PvfToken t) => t.Label == kind);
			if (num2 < 0 || num2 + 1 >= readOnlyList2.Count || !readOnlyList2[num2 + 1].IsInteger || values.Skip(1).Any((int v) => v < 0 || v > 32767))
			{
				throw Bad("town area kind");
			}
			int bits2 = readOnlyList2[num2 + 1].Bits;
			Entity("worldmap", bits2);
			return new Area(values[0], values[1], values[2], values[3], PvfSpecialFields.Integer(readOnlyList2, "need level"), bits2, PvfSpecialFields.Integers(readOnlyList2, "need quest"));
		}
		Position[] Positions(string name)
		{
			return (from r in Values(cos, name, 10).Chunk(2)
				select new Position(r[0], r[1])).ToArray();
		}
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value))
			{
				return sources[path] = read(path);
			}
			return value;
		}
		int Scalar(string name, int min = 0)
		{
			int num2 = PvfSpecialFields.Integer(cos, name);
			if (num2 < min)
			{
				throw Bad(name);
			}
			return num2;
		}
		static int[] Values(IReadOnlyList<PvfToken> tokens3, string name, int? length = null)
		{
			int[] array6 = PvfSpecialFields.Integers(tokens3, name);
			if (array6.Length == 0 || (length.HasValue && array6.Length != length))
			{
				throw Bad(name);
			}
			return array6;
		}
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid current Asrahan Pre " + field);
	}
}
