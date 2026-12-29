using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfBakalMonsterCatalog
{
	public sealed record Choice(string Name, int Weight);

	public sealed record Monster(string Name, int Index, int? SecondIndex, int[] SecondGrid, int SpecificMap, int X, int Y, string Partner, int Count, Choice[] Choices, Choice[] Additional, int? HardCount, Choice[]? HardChoices, Choice[]? HardAdditional);

	public sealed record Buff(string Name, int Cooldown, int Duration, int ServerValue, int[] AppendageValues);

	public const string MonsterPath = "contents/2022/bakalraid/etc/bakalmonster.cos";

	public const string BuffPath = "contents/2022/bakalraid/etc/bakalbuff.cos";

	public IReadOnlyDictionary<string, Monster> Monsters { get; }

	public IReadOnlyDictionary<string, Buff> Buffs { get; }

	public IReadOnlyDictionary<string, Buff> RaidBuffs { get; }

	public int RaidBuffCooldown { get; }

	public string Fingerprint { get; }

	public PvfBakalMonsterCatalog(Func<string, IReadOnlyList<PvfToken>> read)
	{
		IReadOnlyList<PvfToken> readOnlyList = read("contents/2022/bakalraid/etc/bakalmonster.cos");
		IReadOnlyList<PvfToken> buffTokens = read("contents/2022/bakalraid/etc/bakalbuff.cos");
		Dictionary<string, Monster> dictionary = new Dictionary<string, Monster>(StringComparer.Ordinal);
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(readOnlyList, "monster info"))
		{
			int[] array = PvfSpecialFields.Integers(item, "position");
			if (array.Length != 2)
			{
				throw new InvalidDataException("Invalid Bakal monster position");
			}
			Monster monster = new Monster(PvfSpecialFields.Text(item, "monster type"), PvfSpecialFields.Integer(item, "monster index"), PvfSpecialFields.OptionalInteger(item, "monster index2"), PvfSpecialFields.Integers(item, "appear grid2"), PvfSpecialFields.Integer(item, "specific map"), array[0], array[1], PvfSpecialFields.Text(item, "buff check"), PvfSpecialFields.Integer(item, "buff count"), Choices(item, "buff list") ?? Array.Empty<Choice>(), Choices(item, "additional buff list") ?? Array.Empty<Choice>(), PvfSpecialFields.OptionalInteger(item, "hard buff count"), Choices(item, "hard buff list"), Choices(item, "hard additional buff list"));
			int num;
			if (monster.Index > 0)
			{
				int? secondIndex = monster.SecondIndex;
				if ((!secondIndex.HasValue || secondIndex.GetValueOrDefault() > 0) && monster.Count >= 0)
				{
					secondIndex = monster.HardCount;
					num = ((secondIndex.HasValue && secondIndex.GetValueOrDefault() < 0) ? 1 : 0);
					goto IL_0172;
				}
			}
			num = 1;
			goto IL_0172;
			IL_0172:
			bool flag = (byte)num != 0;
			if (!flag)
			{
				int num2 = monster.SecondGrid.Length;
				bool flag2 = ((num2 == 0 || num2 == 2) ? true : false);
				flag = !flag2;
			}
			if (flag || monster.SecondGrid.Any((int i) => i < 0) || !dictionary.TryAdd(monster.Name, monster))
			{
				throw new InvalidDataException("Invalid Bakal monster identity");
			}
		}
		foreach (Monster item2 in dictionary.Values.Where((Monster m) => m.Partner != "none"))
		{
			if (!dictionary.TryGetValue(item2.Partner, out var value) || value.Partner != item2.Name)
			{
				throw new InvalidDataException("Bakal paired buff identity is not reciprocal");
			}
		}
		Monsters = dictionary;
		Buffs = ReadBuffs("party buff");
		RaidBuffs = ReadBuffs("raid buff");
		RaidBuffCooldown = PvfSpecialFields.Integer(buffTokens, "raid buff cooltime");
		if (RaidBuffCooldown < 0 || Buffs.Keys.Intersect(RaidBuffs.Keys).Any() || dictionary.Values.SelectMany((Monster m) => m.Choices.Concat(m.Additional).Concat(m.HardChoices ?? Array.Empty<Choice>()).Concat(m.HardAdditional ?? Array.Empty<Choice>())).Any((Choice c) => !Buffs.ContainsKey(c.Name) && !RaidBuffs.ContainsKey(c.Name)))
		{
			throw new InvalidDataException("Unknown Bakal reward buff");
		}
		string s = string.Join("\n", from t in readOnlyList.Concat(buffTokens)
			select $"{t.Kind}|{t.Bits}|{t.Text}");
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
		Dictionary<string, Buff> ReadBuffs(string section)
		{
			Dictionary<string, Buff> dictionary2 = new Dictionary<string, Buff>(StringComparer.Ordinal);
			foreach (IReadOnlyList<PvfToken> item3 in PvfSpecialFields.Blocks(buffTokens, section))
			{
				Buff buff = new Buff(PvfSpecialFields.Text(item3, "type"), PvfSpecialFields.Integer(item3, "cooltime"), PvfSpecialFields.Integer(item3, "duration"), PvfSpecialFields.Integer(item3, "server value"), PvfSpecialFields.Integers(item3, "appendage value"));
				if (buff.Cooldown < 0 || buff.Duration < 0 || buff.ServerValue < 0 || !dictionary2.TryAdd(buff.Name, buff))
				{
					throw new InvalidDataException("Invalid Bakal buff");
				}
			}
			return dictionary2;
		}
	}

	private static Choice[]? Choices(IReadOnlyList<PvfToken> tokens, string name)
	{
		if (!tokens.Any((PvfToken t) => t.Kind == 3 && t.Label == name))
		{
			return null;
		}
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, name);
		if (readOnlyList.Count % 2 != 0)
		{
			throw new InvalidDataException("Incomplete Bakal buff choices");
		}
		return readOnlyList.Chunk(2).Select(delegate(PvfToken[] row)
		{
			if (row != null && row.Length == 2)
			{
				PvfToken pvfToken = row[0];
				if ((object)pvfToken != null)
				{
					string text = pvfToken.Text;
					if (text != null && text.Length > 0)
					{
						PvfToken pvfToken2 = row[1];
						if ((object)pvfToken2 != null && pvfToken2.IsInteger && pvfToken2.Bits > 0)
						{
							return new Choice(text, pvfToken2.Bits);
						}
					}
				}
			}
			throw new InvalidDataException("Invalid Bakal buff weight");
		}).ToArray();
	}
}
