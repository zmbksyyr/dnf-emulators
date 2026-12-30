using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfStormCatalog
{
	public sealed record Variant(int Dungeon, bool Weekly, int Difficulty, int Level, int BasisLevel, int Fame, int Fatigue, int? MinimumFatigue, int StoneCost, int PcRoomDiscount, int PartyLimit, int Mazes, bool RewardCard, bool ResultBoard, bool DisableClearReward, int[] PathGateObjects);

	public const string Path = "etc/dungeonetc/outrageofstormdungeoninfo.cos";

	public const string FamePath = "etc/dungeonetc/antievilinfo.etc";

	public int WeeklyRoot { get; }

	public int CharacterLimit { get; }

	public int RewardLimit { get; }

	public int[] Stones { get; }

	public int[] Worlds { get; }

	public FrozenDictionary<int, Variant> Variants { get; }

	public PvfDungeonSpecialRewardCatalog.Dungeon WeeklyRewards { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfStormCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> dungeons, IReadOnlyDictionary<int, string> worlds, string pvfFingerprint)
	{
		PvfStormCatalog pvfStormCatalog = this;
		if (pvfFingerprint.Length != 64 || !pvfFingerprint.All(Uri.IsHexDigit))
		{
			throw Bad("PVF fingerprint");
		}
		Dictionary<string, IReadOnlyList<PvfToken>> sources = new Dictionary<string, IReadOnlyList<PvfToken>>(StringComparer.OrdinalIgnoreCase);
		IReadOnlyList<PvfToken> tokens = Read("etc/dungeonetc/outrageofstormdungeoninfo.cos");
		WeeklyRoot = PvfSpecialFields.Integer(tokens, "dungeon index");
		CharacterLimit = PvfSpecialFields.Integer(tokens, "max charac count");
		RewardLimit = PvfSpecialFields.Integer(tokens, "max reward count");
		if (WeeklyRoot <= 0 || CharacterLimit <= 0 || RewardLimit <= 0 || RewardLimit > 255)
		{
			throw Bad("weekly settings");
		}
		WeeklyRewards = new PvfDungeonSpecialRewardCatalog(Read("etc/dungeonspecialreward.etc")).Dungeons[WeeklyRoot];
		if (!WeeklyRewards.Enabled || WeeklyRewards.Limit != RewardLimit)
		{
			throw Bad("weekly reward limit");
		}
		Stones = PvfSpecialFields.Integers(Read("etc/detectionstone.etc"), "outrage of storm stone list");
		if (Stones.Length == 0 || Stones.Any((int i) => i <= 0) || Stones.Distinct().Count() != Stones.Length)
		{
			throw Bad("stones");
		}
		int[] stones = Stones;
		int key;
		for (key = 0; key < stones.Length; key++)
		{
			int arg = stones[key];
			Read(resolve("stackable", arg));
		}
		foreach (uint item in WeeklyRewards.Roots.Select((PvfDungeonSpecialRewardCatalog.Root r) => r.Recipe).Distinct())
		{
			Read(resolve("stackable", checked((int)item)));
		}
		IEnumerable<IReadOnlyList<PvfToken>> source = PvfSpecialFields.Blocks(Read("etc/dungeonetc/antievilinfo.etc"), "specific info");
		List<Variant> list = new List<Variant>();
		foreach (KeyValuePair<int, string> item2 in dungeons.Where<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => p.Value.Contains("110levelmiddledungeon/", StringComparison.OrdinalIgnoreCase)))
		{
			item2.Deconstruct(out key, out var value);
			int id = key;
			IReadOnlyList<PvfToken> readOnlyList = read(resolve("dungeon", id));
			string text = PvfSpecialFields.Field(readOnlyList, "dungeon type").SingleOrDefault()?.Text;
			if ((!(text == "outrage of storm") && !(text == "outrage of storm normal")) || 1 == 0)
			{
				continue;
			}
			Read(resolve("dungeon", id));
			bool flag = text == "outrage of storm";
			int valueOrDefault = PvfSpecialFields.OptionalInteger(readOnlyList, "designate dungeon difficulty").GetValueOrDefault();
			value = valueOrDefault switch
			{
				0 => "normal", 
				1 => "expert", 
				2 => "master", 
				_ => throw Bad("difficulty"), 
			};
			string text2 = value;
			IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Blocks(source.Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.OptionalInteger(b, "dungeon index") == id), "difficult").Single();
			int fame = 0;
			for (int num = 0; num < readOnlyList2.Count; num += 2)
			{
				if (num + 1 >= readOnlyList2.Count || readOnlyList2[num].Text == null || !readOnlyList2[num + 1].IsInteger)
				{
					throw Bad("fame row");
				}
				if (readOnlyList2[num].Text == text2)
				{
					fame = readOnlyList2[num + 1].Bits;
				}
			}
			int[] array = PvfSpecialFields.Integers(readOnlyList, "hell party required item count add");
			if (!flag && (array.Length != 2 || array[0] != -4 || array[1] <= 0))
			{
				throw Bad("stone cost");
			}
			int fatigue = PvfSpecialFields.Integer(readOnlyList, flag ? "use fatigue only first enter" : "use fatigue only start dungeon");
			Variant variant = new Variant(id, flag, valueOrDefault, PvfSpecialFields.Integer(readOnlyList, "minimum required level"), PvfSpecialFields.Integer(readOnlyList, "basis level"), fame, fatigue, PvfSpecialFields.OptionalInteger(readOnlyList, "minimum enter fatigue"), (!flag) ? array[1] : 0, PvfSpecialFields.OptionalInteger(readOnlyList, "pcroom discount").GetValueOrDefault(), PvfSpecialFields.OptionalInteger(readOnlyList, "limit party count") ?? 4, Math.Max(1, readOnlyList.Count((PvfToken t) => t.Kind == 3 && t.Label == "maze info")), (PvfSpecialFields.OptionalInteger(readOnlyList, "reward card") ?? 1) != 0, (PvfSpecialFields.OptionalInteger(readOnlyList, "result board") ?? 1) != 0, readOnlyList.Any((PvfToken t) => t.Kind == 3 && t.Label == "disable clear reward"), PvfSpecialFields.Integers(readOnlyList, "pathgate object"));
			int num2;
			if (variant.Level > 0 && variant.BasisLevel > 0 && variant.Fame >= 0 && variant.Fatigue > 0)
			{
				int? minimumFatigue = variant.MinimumFatigue;
				key = 0;
				if (!(minimumFatigue < key))
				{
					minimumFatigue = variant.MinimumFatigue;
					key = variant.Fatigue;
					if (!(minimumFatigue > key) && variant.PcRoomDiscount >= 0)
					{
						num2 = ((variant.PcRoomDiscount > variant.StoneCost) ? 1 : 0);
						goto IL_062a;
					}
				}
			}
			num2 = 1;
			goto IL_062a;
			IL_062a:
			bool flag2 = (byte)num2 != 0;
			if (!flag2)
			{
				key = variant.PartyLimit;
				bool flag3 = ((key < 1 || key > 4) ? true : false);
				flag2 = flag3;
			}
			if (flag2)
			{
				throw Bad("entry limits");
			}
			list.Add(variant);
		}
		Variants = list.ToFrozenDictionary((Variant v) => v.Dungeon);
		if (!Variants.Keys.Any() || !Variants[WeeklyRoot].Weekly || !(from v in Variants.Values
			where v.Weekly
			select v.Dungeon).ToHashSet().SetEquals(WeeklyRewards.Aliases.Append(WeeklyRoot)))
		{
			throw Bad("weekly directory");
		}
		Worlds = (from p in worlds
			where PvfSpecialFields.Blocks(read(p.Value), "dungeon").Any((IReadOnlyList<PvfToken> b) => b.Any((PvfToken t) => t.IsInteger && pvfStormCatalog.Variants.ContainsKey(t.Bits)))
			select p.Key).Order().ToArray();
		if (Worlds.Length == 0)
		{
			throw Bad("world directory");
		}
		stones = Worlds;
		foreach (int key2 in stones)
		{
			Read(worlds[key2]);
		}
		SourcePaths = sources.Keys.Order<string>(StringComparer.Ordinal).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			pvfFingerprint = pvfFingerprint,
			scripts = SourcePaths.Select((string p) => new
			{
				path = p,
				tokens = sources[p].Select((PvfToken t) => new
				{
					Kind = t.Kind,
					Bits = ((t.Text == null) ? t.Bits : 0),
					Text = t.Text
				})
			})
		}))).ToLowerInvariant();
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value2))
			{
				value2 = (sources[path] = read(path));
			}
			return value2;
		}
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid current Storm " + field);
	}
}
