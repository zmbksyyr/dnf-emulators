using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfHigherDungeonAdmission
{
	public sealed record Ticket(int Kind, int Item, int Count, bool Preferred);

	public sealed record Difficulty(int Id, IReadOnlyList<Ticket> Tickets);

	public const string TicketPath = "contents/2022/higherdungeon/higher_dungeon_enter_item.etc";

	public const string FamePath = "etc/dungeonetc/antievilinfo.etc";

	public IReadOnlyDictionary<string, IReadOnlyList<Difficulty>> Contents { get; }

	public IReadOnlyDictionary<int, IReadOnlyDictionary<string, int>> DungeonFame { get; }

	public string Fingerprint { get; }

	public PvfHigherDungeonAdmission(Func<string, IReadOnlyList<PvfToken>> read)
	{
		IReadOnlyList<PvfToken> readOnlyList = read("contents/2022/higherdungeon/higher_dungeon_enter_item.etc");
		IReadOnlyList<PvfToken> readOnlyList2 = read("etc/dungeonetc/antievilinfo.etc");
		Dictionary<string, IReadOnlyList<Difficulty>> dictionary = new Dictionary<string, IReadOnlyList<Difficulty>>(StringComparer.Ordinal);
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(readOnlyList, "dungeon"))
		{
			if (item.Count != 0)
			{
				string text = item[0].Text;
				if (text != null && text.Length > 0 && item[0].Kind != 3)
				{
					List<Difficulty> list = new List<Difficulty>();
					foreach (PvfSection item2 in from s in PvfTokens.Sections(item, quotedLabels: false)
						where s.Name == "difficulty"
						select s)
					{
						if (item2.Values.Count < 1 || item2.Values.Any((PvfToken t) => !t.IsInteger) || (item2.Values.Count - 1) % 4 != 0)
						{
							throw Bad("truncated ticket alternatives");
						}
						int[] array = item2.Values.Select((PvfToken t) => t.Bits).ToArray();
						if (array[0] < 0 || array[0] > 255)
						{
							throw Bad("difficulty index");
						}
						Ticket[] tickets = array[1..].Chunk(4).Select(delegate(int[] r)
						{
							bool flag = r[0] < 0 || r[1] <= 0 || r[2] <= 0;
							if (!flag)
							{
								int num2 = r[3];
								bool flag2 = ((num2 < 0 || num2 > 1) ? true : false);
								flag = flag2;
							}
							if (flag)
							{
								throw Bad("ticket tuple");
							}
							return new Ticket(r[0], r[1], r[2], r[3] != 0);
						}).ToArray();
						list.Add(new Difficulty(array[0], tickets));
					}
					if (list.Count == 0 || list.Select((Difficulty d) => d.Id).Distinct().Count() != list.Count || !dictionary.TryAdd(text, list.AsReadOnly()))
					{
						throw Bad("duplicate or empty content");
					}
					continue;
				}
			}
			throw Bad("missing content name");
		}
		if (dictionary.Count == 0)
		{
			throw Bad("empty ticket catalog");
		}
		Contents = dictionary;
		Dictionary<int, IReadOnlyDictionary<string, int>> dictionary2 = new Dictionary<int, IReadOnlyDictionary<string, int>>();
		foreach (IReadOnlyList<PvfToken> item3 in PvfSpecialFields.Blocks(readOnlyList2, "specific info"))
		{
			int? num = PvfSpecialFields.OptionalInteger(item3, "dungeon index");
			if (!num.HasValue)
			{
				continue;
			}
			int valueOrDefault = num.GetValueOrDefault();
			if (valueOrDefault == -1 || !PvfTokens.Sections(item3, quotedLabels: false).Any((PvfSection s) => s.Name == "difficult"))
			{
				continue;
			}
			IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Field(item3, "difficult");
			Dictionary<string, int> dictionary3 = new Dictionary<string, int>(StringComparer.Ordinal);
			if (valueOrDefault <= 0 || readOnlyList3.Count == 0 || readOnlyList3.Count % 2 != 0)
			{
				throw Bad("difficulty fame extent");
			}
			foreach (PvfToken[] item4 in readOnlyList3.Chunk(2))
			{
				string text2 = item4[0].Text;
				if (text2 == null || text2.Length <= 0 || item4[0].Kind == 3 || !item4[1].IsInteger || item4[1].Bits < 0 || !dictionary3.TryAdd(text2, item4[1].Bits))
				{
					throw Bad("difficulty fame row");
				}
			}
			if (dictionary2.TryGetValue(valueOrDefault, out IReadOnlyDictionary<string, int> prior))
			{
				if (prior.Count != dictionary3.Count || dictionary3.Any((KeyValuePair<string, int> p) => !prior.TryGetValue(p.Key, out var value) || value != p.Value))
				{
					throw Bad("conflicting fame definitions");
				}
			}
			else
			{
				dictionary2.Add(valueOrDefault, dictionary3);
			}
		}
		DungeonFame = dictionary2;
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", new string[1] { "contents/2022/higherdungeon/higher_dungeon_enter_item.etc" }.Concat(readOnlyList.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Text}")).Concat(new global::_003C_003Ez__ReadOnlySingleElementList<string>("etc/dungeonetc/antievilinfo.etc")).Concat(readOnlyList2.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Text}")))))).ToLowerInvariant();
	}

	public IReadOnlyList<Ticket> Tickets(string content, int difficulty)
	{
		if (Contents.TryGetValue(content, out IReadOnlyList<Difficulty> value))
		{
			Difficulty difficulty2 = value.SingleOrDefault((Difficulty d) => d.Id == difficulty);
			if ((object)difficulty2 != null)
			{
				return difficulty2.Tickets;
			}
		}
		throw Bad("unregistered content difficulty");
	}

	public int MinimumFame(int dungeon, int difficulty)
	{
		if (!DungeonFame.TryGetValue(dungeon, out IReadOnlyDictionary<string, int> value))
		{
			throw Bad("missing dungeon fame");
		}
		if (value.TryGetValue("all", out var value2))
		{
			return value2;
		}
		if (!value.TryGetValue(difficulty switch
		{
			0 => "normal", 
			1 => "expert", 
			2 => "master", 
			3 => "king", 
			4 => "slayer", 
			_ => "", 
		}, out var value3))
		{
			throw Bad("missing difficulty fame");
		}
		return value3;
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid CN higher-dungeon admission: " + field);
	}
}
