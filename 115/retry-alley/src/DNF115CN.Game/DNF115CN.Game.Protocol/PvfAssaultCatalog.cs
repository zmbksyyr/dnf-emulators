using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAssaultCatalog
{
	public sealed record Mission(int Root, int Dungeon, int Kind, int MinimumLevel, int BasisLevel, int Difficulty, int Ticket, int Cost, int Fatigue);

	public sealed record DayRule(int Day, int[] Roots, int Hidden);

	public const string Path = "etc/dungeonetc/assaultmodedungeoninfo.etc";

	public const int UnlockQuest = 6119;

	public const int NormalLimit = 3;

	public const int HiddenLimit = 1;

	public int HiddenRoot { get; }

	public int World { get; }

	public int[] DisplayRoots { get; }

	public FrozenDictionary<int, Mission> Missions { get; }

	public FrozenDictionary<int, DayRule> Days { get; }

	public int[] ClearRewardFields { get; }

	public int ClearDisplayItem { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfAssaultCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> worldmaps)
	{
		PvfAssaultCatalog pvfAssaultCatalog = this;
		Dictionary<string, IReadOnlyList<PvfToken>> sources = new Dictionary<string, IReadOnlyList<PvfToken>>(StringComparer.OrdinalIgnoreCase);
		IReadOnlyList<PvfToken> tokens = Read("etc/dungeonetc/assaultmodedungeoninfo.etc");
		HiddenRoot = PvfSpecialFields.Integer(tokens, "hidden base dungeon");
		DisplayRoots = PvfSpecialFields.Integers(tokens, "exclude display dungeon");
		int[] array = PvfSpecialFields.Integers(tokens, "mission info list");
		if (array.Length == 0 || array.Length % 3 != 0 || HiddenRoot <= 0 || !DisplayRoots.Contains(HiddenRoot) || DisplayRoots.Distinct().Count() != DisplayRoots.Length)
		{
			throw Bad("mission directory");
		}
		List<Mission> missions = new List<Mission>();
		foreach (int[] item in array.Chunk(3))
		{
			IReadOnlyList<PvfToken> tokens2 = Read(resolve("dungeon", item[1]));
			int[] array2 = PvfSpecialFields.Integers(tokens2, "required item");
			if (!DisplayRoots.Contains(item[0]) || item[1] <= 0 || array2.Length != 3 || array2[0] <= 0 || array2[1] <= 0 || array2[2] != 1 || PvfSpecialFields.Text(tokens2, "dungeon type") != "assaultmode dungeon" || PvfSpecialFields.Integer(tokens2, "prohibit practice") != 1)
			{
				throw Bad("mission cost or type");
			}
			Mission mission = new Mission(item[0], item[1], item[2], PvfSpecialFields.Integer(tokens2, "minimum required level"), PvfSpecialFields.Integer(tokens2, "basis level"), PvfSpecialFields.Integer(tokens2, "designate dungeon difficulty"), array2[0], array2[1], PvfSpecialFields.Integer(tokens2, "use fatigue only start dungeon"));
			bool flag = mission.MinimumLevel <= 0 || mission.BasisLevel <= 0 || mission.Fatigue <= 0;
			if (!flag)
			{
				int difficulty = mission.Difficulty;
				bool flag2 = ((difficulty < 0 || difficulty > 4) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw Bad("admission");
			}
			missions.Add(mission);
			Read(resolve("stackable", mission.Ticket));
		}
		if (missions.DistinctBy((Mission m) => m.Dungeon).Count() != missions.Count)
		{
			throw Bad("duplicate mission");
		}
		Missions = missions.ToFrozenDictionary((Mission m) => m.Dungeon);
		DayRule[] source = (from b in PvfSpecialFields.Blocks(tokens, "daily open dungeon")
			select new DayRule(PvfSpecialFields.Integer(b, "day"), PvfSpecialFields.Integers(b, "dungeon"), PvfSpecialFields.Integer(b, "hidden dungeon"))).ToArray();
		if (!source.Select((DayRule d) => d.Day).Order().SequenceEqual(Enumerable.Range(0, 7)) || source.Any((DayRule d) => d.Roots.Length == 0 || d.Roots.Contains(pvfAssaultCatalog.HiddenRoot) || d.Roots.Distinct().Count() != d.Roots.Length || d.Roots.Any((int r) => !missions.Any((Mission m) => m.Root == r)) || !pvfAssaultCatalog.Missions.TryGetValue(d.Hidden, out Mission value) || value.Root != pvfAssaultCatalog.HiddenRoot))
		{
			throw Bad("daily rotation");
		}
		Days = source.ToFrozenDictionary((DayRule d) => d.Day);
		KeyValuePair<int, string>[] array3 = worldmaps.Where<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => PvfSpecialFields.Blocks(read(p.Value), "dungeon").ToArray().Any((IReadOnlyList<PvfToken> b) => pvfAssaultCatalog.DisplayRoots.All((int r) => b.Any((PvfToken t) => t.IsInteger && t.Bits == r)))).ToArray();
		if (array3.Length != 1)
		{
			throw Bad("world map");
		}
		World = array3[0].Key;
		Read(array3[0].Value);
		Read(resolve("quest", 6119));
		ClearRewardFields = PvfSpecialFields.Integers(tokens, "clear reward");
		ClearDisplayItem = PvfSpecialFields.Integer(tokens, "clear reward display special item index");
		SourcePaths = sources.Keys.Order<string>(StringComparer.Ordinal).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(SourcePaths.Select((string p) => new
		{
			path = p,
			tokens = sources[p].Select((PvfToken t) => new
			{
				Kind = t.Kind,
				Bits = ((t.Text == null) ? t.Bits : 0),
				Text = t.Text
			})
		})))).ToLowerInvariant();
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value))
			{
				value = (sources[path] = read(path));
			}
			return value;
		}
	}

	public Mission[] Available(int day, int root, int normalClears, int hiddenClears, bool unlimitedDaily = false)
	{
		if (!Days.TryGetValue(day, out DayRule rule) || normalClears < 0 || hiddenClears < 0)
		{
			return Array.Empty<Mission>();
		}
		return (from m in Missions.Values.Where(delegate(Mission m)
			{
				if (m.Root == root)
				{
					if (root != HiddenRoot)
					{
						if (unlimitedDaily || normalClears < 3)
						{
							return rule.Roots.Contains(root);
						}
						return false;
					}
					if (normalClears >= 3 && (unlimitedDaily || hiddenClears < 1))
					{
						return m.Dungeon == rule.Hidden;
					}
					return false;
				}
				return false;
			})
			orderby m.Dungeon
			select m).ToArray();
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid current Assault " + reason);
	}
}
