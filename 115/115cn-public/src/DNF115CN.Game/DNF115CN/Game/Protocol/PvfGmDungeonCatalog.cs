using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfGmDungeonCatalog
{
	public sealed record Maze(int Index, string Category, bool QuestConnected, int[] QuestIds);

	public sealed record Detail(int Id, int? BasisLevel, int[] StoryMazeIndexes, int[] EpicQuestIds, int[] WorldmapIds, string[] Evidence, Maze[] MazeClasses);

	public string Fingerprint { get; }

	public Cn115GmDungeonRules.Dungeon[] Dungeons { get; }

	public object Details { get; }

	public PvfGmDungeonCatalog(PvfGameContent content)
	{
		Fingerprint = content.Source.Fingerprint;
		HashSet<int> known = content.Documents.Index("dungeon").Keys.ToHashSet();
		HashSet<int> knownQuests = content.Documents.Index("quest").Keys.ToHashSet();
		Dictionary<int, int[]> dictionary = (from r in content.Documents.Index("worldmap").SelectMany((KeyValuePair<int, string> w) => from e in PvfGmWorldmap.Entries(content.Source.Read(content.Documents.Resolve("worldmap", w.Value)), known, knownQuests)
				select (Dungeon: e.Dungeon, World: w.Key))
			group r by r.Dungeon).ToDictionary((IGrouping<int, (int Dungeon, int World)> g) => g.Key, (IGrouping<int, (int Dungeon, int World)> g) => g.Select(((int Dungeon, int World) r) => r.World).Distinct().Order()
			.ToArray());
		HashSet<int> hashSet = (from q in content.Documents.Index("quest")
			where PvfSpecialFields.Field(content.Source.Read(content.Documents.Resolve("quest", q.Value)), "grade").Any((PvfToken t) => t.Label == "epic")
			select q.Key).ToHashSet();
		List<Cn115GmDungeonRules.Dungeon> list = new List<Cn115GmDungeonRules.Dungeon>();
		List<Detail> list2 = new List<Detail>();
		foreach (var (num2, relative) in from p in content.Documents.Index("dungeon")
			orderby p.Key
			select p)
		{
			string text2 = content.Documents.Resolve("dungeon", relative);
			IReadOnlyList<PvfToken> tokens = content.Source.Read(text2);
			Maze[] array = Mazes(tokens);
			string text3 = PvfSpecialFields.Field(tokens, "dungeon type").FirstOrDefault()?.Text;
			bool flag = ((text3 == null || text3 == "dungeon") ? true : false);
			bool flag2 = !flag;
			string category = ((array.Length != 0 && array.All((Maze m) => m.QuestConnected)) ? "story" : (flag2 ? "special" : (array.Any((Maze m) => !m.QuestConnected) ? "leveling-candidate" : "unknown")));
			int[] ordinaryMazeIndexes = (from m in array
				where !m.QuestConnected
				select m.Index).ToArray();
			list.Add(new Cn115GmDungeonRules.Dungeon(num2, text2, category, Number("minimum required level"), ordinaryMazeIndexes));
			int[] epicQuestIds = array.SelectMany((Maze m) => m.QuestIds).Concat(from t in PvfSpecialFields.Field(tokens, "quest list")
				where t.IsInteger
				select t.Bits).Where(hashSet.Contains)
				.Distinct()
				.Order()
				.ToArray();
			list2.Add(new Detail(num2, Number("basis level"), (from m in array
				where m.QuestConnected
				select m.Index).ToArray(), epicQuestIds, dictionary.GetValueOrDefault(num2) ?? Array.Empty<int>(), new string[2]
			{
				"当前115CN PVF：" + text2,
				$"{array.Length}个maze info；dungeon type={text3 ?? "未声明"}。分类仅供展示，不代表入口已开放或已实机验收。"
			}, array));
			int? Number(string tag)
			{
				return PvfSpecialFields.Field(tokens, tag).FirstOrDefault((PvfToken t) => t.IsInteger)?.Bits;
			}
		}
		Dungeons = list.ToArray();
		Details = new
		{
			pvfFingerprint = Fingerprint,
			dungeons = list2
		};
	}

	public static Maze[] Mazes(IReadOnlyList<PvfToken> tokens)
	{
		int[] starts = (from p in tokens.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		return starts.Select((int start, int index) =>
		{
			PvfSection[] array = (from s in PvfTokens.Sections(tokens.Skip(start).Take(((index + 1 < starts.Length) ? starts[index + 1] : tokens.Count) - start), quotedLabels: false)
				where s.Name == "quest connection"
				select s).ToArray();
			int[] questIds = (from s in array
				where s.Values.Count >= 2 && s.Values[1].IsInteger && s.Values[1].Bits > 0
				select s.Values[1].Bits).Distinct().ToArray();
			return new Maze(index, (array.Length != 0) ? "story" : "leveling-candidate", array.Length != 0, questIds);
		}).ToArray();
	}
}
