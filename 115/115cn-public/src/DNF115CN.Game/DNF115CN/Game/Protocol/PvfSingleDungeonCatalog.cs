using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSingleDungeonCatalog
{
	public sealed record Group(int Id, int MaximumCharacters, int ResetDay, int[] Dungeons, int? ClearDungeon, bool HigherDungeon);

	public const string Path = "etc/dungeonetc/dungeonincountinfo.etc";

	public IReadOnlyDictionary<int, Group> Groups { get; }

	public string Fingerprint { get; }

	public PvfSingleDungeonCatalog(IReadOnlyList<PvfToken> tokens)
	{
		Dictionary<int, Group> dictionary = new Dictionary<int, Group>();
		HashSet<int> dungeons = new HashSet<int>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens, "single dungeon").Single(), "group"))
		{
			if (item.Count == 0 || !item[0].IsInteger)
			{
				throw new InvalidDataException("Missing single-dungeon group identity");
			}
			Group obj = new Group(item[0].Bits, PvfSpecialFields.Integer(item, "character limit"), PvfSpecialFields.Integer(item, "reset day"), PvfSpecialFields.Integers(item, "dungeon index"), PvfSpecialFields.OptionalInteger(item, "clear dungeon index"), item.Any((PvfToken t) => t.Kind == 3 && t.Label == "higher dungeon rule"));
			bool flag = obj.Id <= 0 || obj.MaximumCharacters <= 0;
			if (!flag)
			{
				int resetDay = obj.ResetDay;
				bool flag2 = ((resetDay < 0 || resetDay > 6) ? true : false);
				flag = flag2;
			}
			if (!flag && obj.Dungeons.Length != 0 && !obj.Dungeons.Any((int d) => d <= 0 || !dungeons.Add(d)))
			{
				int? clearDungeon = obj.ClearDungeon;
				if (clearDungeon.HasValue)
				{
					int valueOrDefault = clearDungeon.GetValueOrDefault();
					if (!obj.Dungeons.Contains(valueOrDefault))
					{
						goto IL_018b;
					}
				}
				if (dictionary.TryAdd(obj.Id, obj))
				{
					continue;
				}
			}
			goto IL_018b;
			IL_018b:
			throw new InvalidDataException("Invalid single-dungeon character roster rule");
		}
		Groups = dictionary;
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(dictionary.Values.OrderBy((Group g) => g.Id)))).ToLowerInvariant();
	}

	public Group? Find(int dungeon)
	{
		return Groups.Values.SingleOrDefault((Group g) => g.Dungeons.Contains(dungeon));
	}

	public static string Period(Group group, DateTimeOffset now, TimeSpan offset, TimeSpan reset)
	{
		if (reset < TimeSpan.Zero || reset >= TimeSpan.FromDays(1))
		{
			throw new ArgumentOutOfRangeException("reset");
		}
		DateTime dateTime = now.ToOffset(offset).DateTime - reset;
		return dateTime.Date.AddDays(-((int)(dateTime.DayOfWeek - group.ResetDay + 7) % 7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}
}
