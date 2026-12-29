using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfLegacyHellCatalog
{
	public sealed record Difficulty(string Key, int[] Columns);

	public sealed record Actor(int Template, int Type);

	public sealed record ActorSource(Actor Actor, string Path, byte Level, bool HellMonster);

	public sealed record Group(int Id, string Difficulty, Actor[] Actors);

	public sealed record Choice(int Group, int Weight, ushort Order);

	public sealed record Pillar(int Map, int Object, int X, int Y, int Z, Choice[] Choices);

	public sealed record Route(int Dungeon, int Map, byte X, byte Y, int Cost, bool LocalCost);

	public sealed record World(int Id, int Ticket, int[] Quests, int[] Dungeons, int[][] Passes);

	public sealed record SelectedGroup(ushort Order, Group Group, ActorSource[] Actors);

	public sealed record Selection(string Difficulty, byte Mode, SelectedGroup[] Groups);

	public const string Path = "etc/hellparty.etc";

	private readonly PvfContentSource source;

	private readonly PvfDocuments documents;

	public IReadOnlyDictionary<string, Difficulty> Difficulties { get; }

	public IReadOnlyDictionary<int, Group> Groups { get; }

	public World[] Worlds { get; }

	public PvfLegacyHellCatalog(PvfContentSource source)
	{
		PvfLegacyHellCatalog pvfLegacyHellCatalog = this;
		this.source = source;
		documents = new PvfDocuments(source);
		IReadOnlyList<PvfToken> tokens = source.Read("etc/hellparty.etc");
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "difficulty");
		bool flag = readOnlyList.Count < 1 || !readOnlyList[0].IsInteger;
		if (!flag)
		{
			int bits = readOnlyList[0].Bits;
			flag = ((bits < 1 || bits > 6) ? true : false);
		}
		if (flag || readOnlyList.Count != 1 + 6 * readOnlyList[0].Bits)
		{
			throw Bad("difficulty table");
		}
		Dictionary<string, Difficulty> dictionary = new Dictionary<string, Difficulty>();
		foreach (PvfToken[] item in readOnlyList.Skip(1).Chunk(6))
		{
			string text = item[0].Text ?? throw Bad("difficulty label");
			int[] array = Numbers(item.Skip(1));
			flag = text.Length != 1;
			if (!flag)
			{
				char c = text[0];
				bool flag2 = ((c < 'A' || c > 'F') ? true : false);
				flag = flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				int bits = array[0];
				bool flag2 = ((bits < 0 || bits > 255) ? true : false);
				flag3 = flag2;
			}
			bool flag4 = flag3;
			if (!flag4)
			{
				int bits = array[1];
				bool flag2 = ((bits < 0 || bits > 65535) ? true : false);
				flag4 = flag2;
			}
			if (flag4 || array.Skip(2).Any((int v) => (v < 0 || v > 255) ? true : false) || !dictionary.TryAdd(text, new Difficulty(text, array)))
			{
				throw Bad("difficulty columns");
			}
		}
		Difficulties = dictionary;
		Dictionary<int, Group> dictionary2 = new Dictionary<int, Group>();
		IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(tokens, "hellparty monster group").Single();
		int num = 0;
		foreach (PvfSection item2 in PvfTokens.Sections(tokens2, quotedLabels: false))
		{
			if (item2.Name == "group index")
			{
				int[] array2 = Numbers(item2.Values);
				if (array2 != null && array2.Length == 1)
				{
					int bits = array2[0];
					if (bits > 0 && bits <= 65535)
					{
						num = array2[0];
						continue;
					}
				}
				throw Bad("group identity");
			}
			if (item2.Name == "group")
			{
				IReadOnlyList<PvfToken> values = item2.Values;
				string text2 = values.FirstOrDefault()?.Text ?? throw Bad("group difficulty");
				if (num == 0 || !dictionary.ContainsKey(text2) || values.Count < 3 || values.Count % 2 != 1)
				{
					throw Bad("group shape");
				}
				Actor[] actors = (from v in Numbers(values.Skip(1)).Chunk(2)
					select new Actor(v[0], v[1])).ToArray();
				if (actors.Any(delegate(Actor a)
				{
					bool flag5 = a.Template <= 0;
					if (!flag5)
					{
						int type = a.Type;
						bool flag6 = ((type < 0 || type > 255) ? true : false);
						flag5 = flag6;
					}
					return flag5;
				}) || !dictionary2.TryAdd(num, new Group(num, text2, actors)))
				{
					throw Bad("group members");
				}
				num = 0;
			}
		}
		Groups = dictionary2;
		int[][] passes = Rows("hell freepass item");
		int[][] exceptions = Rows("hell freepass exception item");
		HashSet<int> known = documents.Index("dungeon").Keys.ToHashSet();
		HashSet<int> quests = documents.Index("quest").Keys.ToHashSet();
		Worlds = documents.Index("worldmap").Select<KeyValuePair<int, string>, World>(delegate(KeyValuePair<int, string> p)
		{
			IReadOnlyList<PvfToken> tokens3 = source.Read(pvfLegacyHellCatalog.documents.Resolve("worldmap", p.Value));
			if (PvfSpecialFields.OptionalInteger(tokens3, "hell dungeon") != 1 || PvfTokens.Sections(tokens3, quotedLabels: false).Any((PvfSection s) => s.Name == "disable hellparty button") || PvfSpecialFields.OptionalInteger(tokens3, "disable hell dungeon button") == 1)
			{
				return (World)null;
			}
			int? num2 = PvfSpecialFields.OptionalInteger(tokens3, "item condition");
			if (!num2.HasValue || num2.GetValueOrDefault() <= 0)
			{
				return (World)null;
			}
			pvfLegacyHellCatalog.Read("stackable", num2.Value);
			return new World(p.Key, num2.Value, PvfSpecialFields.Integers(tokens3, "hell quest"), (from e in PvfGmWorldmap.Entries(tokens3, known, quests)
				select e.Dungeon).Distinct().ToArray(), passes.Where((int[] r) => !exceptions.Any((int[] e) => e[0] == p.Key && e[1] == r[0])).ToArray());
		}).OfType<World>()
			.ToArray();
		int[][] Rows(string name)
		{
			return PvfSpecialFields.Integers(source.Read("etc/freepassitem.etc"), name).Chunk(2).Select(delegate(int[] r)
			{
				if (r.Length != 2)
				{
					throw Bad("freepass row");
				}
				return r;
			})
				.ToArray();
		}
	}

	public Route? FindRoute(int dungeon, int maze = 0)
	{
		PvfToken[] array = Read("dungeon", dungeon).ToArray();
		int[] array2 = (from p in array.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		if (maze < 0 || maze >= array2.Length)
		{
			return null;
		}
		PvfToken[] subArray = array[array2[maze]..((maze + 1 < array2.Length) ? array2[maze + 1] : array.Length)];
		if (PvfTokens.Sections(subArray, quotedLabels: false).Any(delegate(PvfSection s)
		{
			string name = s.Name;
			return (name == "escape hell" || name == "quest connection") ? true : false;
		}))
		{
			return null;
		}
		if (PvfSpecialFields.OptionalInteger(subArray, "hell dungeon") != 1)
		{
			return null;
		}
		int map = PvfSpecialFields.Integer(subArray, "seal door map index");
		int[][] positions = (from s in PvfTokens.Sections(subArray, quotedLabels: false)
			where s.Name == "seal door pos"
			select Numbers(s.Values)).ToArray();
		if (positions.Length != 0)
		{
			int[] array3 = positions[0];
			if (array3 != null && array3.Length == 2)
			{
				int num = array3[0];
				if (num >= 0 && num < 255)
				{
					int num2 = array3[1];
					if (num2 >= 0 && num2 < 255 && !positions.Any((int[] p) => !p.SequenceEqual(positions[0])))
					{
						int? num3 = PvfSpecialFields.OptionalInteger(subArray, "hell party required item count") ?? PvfSpecialFields.OptionalInteger(array[..array2[0]], "hell party required item count");
						int num4 = PvfSpecialFields.Integer(array[..array2[0]], "minimum required level");
						int num5 = num3 ?? ((num4 > 44) ? ((40 * num4 - 1800) / 100 + 10) : 0);
						if (num5 < 0)
						{
							throw Bad("negative admission cost");
						}
						ReadPillar(map);
						return new Route(dungeon, map, (byte)positions[0][0], (byte)positions[0][1], num5, !num3.HasValue);
					}
				}
			}
		}
		throw Bad("conflicting or absent seal position");
	}

	public Pillar ReadPillar(int map)
	{
		PvfSection[] array = (from s in PvfTokens.Sections(Read("map", map), quotedLabels: false)
			where s.Name == "special passive object" && s.Values.Any((PvfToken t) => t.Text == "[hellparty]")
			select s).ToArray();
		if (array.Length != 1)
		{
			throw Bad("legacy pillar count");
		}
		PvfToken[] array2 = array[0].Values.ToArray();
		int num = Array.FindIndex(array2, (PvfToken t) => t.Text == "[/hellparty]");
		if (array2.Length < 10 || array2[5].Text != "[hellparty]" || num < 9 || array2.Count((PvfToken t) => t.Text == "[hellparty]") != 1)
		{
			throw Bad("pillar layout");
		}
		int[] array3 = Numbers(array2.Take(5));
		int[] array4 = Numbers(array2.Skip(6).Take(num - 6));
		if (array3[0] <= 0 || array4.Length == 0 || array4.Length % 3 != 0)
		{
			throw Bad("pillar choices");
		}
		Choice[] choices = array4.Chunk(3).Select(delegate(int[] v)
		{
			if (v[0] > 0 && v[1] >= 0)
			{
				int num2 = v[2];
				if (num2 > 0 && num2 <= 65535 && Groups.ContainsKey(v[0]))
				{
					return new Choice(v[0], v[1], (ushort)v[2]);
				}
			}
			throw Bad("pillar group identity/weight/order");
		}).ToArray();
		return new Pillar(map, array3[0], array3[1], array3[2], array3[3], choices);
	}

	public ActorSource ReadActor(Actor actor)
	{
		string path = Resolve(actor.Type switch
		{
			0 => "monster", 
			1 => "aicharacter", 
			_ => throw Bad("nonlegacy actor type"), 
		}, actor.Template);
		IReadOnlyList<PvfToken> tokens = source.Read(path);
		byte level = 0;
		if (actor.Type == 1)
		{
			IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "minimum info");
			bool flag = readOnlyList.Count < 6 || !readOnlyList[5].IsInteger;
			if (!flag)
			{
				int bits = readOnlyList[5].Bits;
				bool flag2 = ((bits < 1 || bits > 255) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw Bad("APC source level");
			}
			level = (byte)readOnlyList[5].Bits;
		}
		return new ActorSource(actor, path, level, PvfSpecialFields.OptionalInteger(tokens, "hell monster") == 1);
	}

	public Selection Prepare(Pillar pillar, Func<long, long> draw)
	{
		Difficulty[] choices = Difficulties.Values.Where(delegate(Difficulty d)
		{
			string key = d.Key;
			return (key == "A" || key == "B") ? true : false;
		}).ToArray();
		Difficulty selected = Choose(choices, (Difficulty d) => d.Columns[3], draw, zeroFallback: false);
		IGrouping<ushort, Choice>[] array = (from c in pillar.Choices
			where Groups[c.Group].Difficulty == selected.Key
			group c by c.Order into g
			orderby g.Key
			select g).ToArray();
		if (array.Length == 0)
		{
			throw Bad("no groups for selected mode");
		}
		SelectedGroup[] groups = array.Select(delegate(IGrouping<ushort, Choice> order)
		{
			Choice choice = Choose(order.ToArray(), (Choice c) => c.Weight, draw, zeroFallback: true);
			Group obj = Groups[choice.Group];
			return new SelectedGroup(order.Key, obj, obj.Actors.Select(ReadActor).ToArray());
		}).ToArray();
		if (groups.Sum((SelectedGroup g) => g.Actors.Length) > 255)
		{
			throw Bad("native actor count");
		}
		return new Selection(selected.Key, (byte)((selected.Key == "A") ? 1 : 2), groups);
	}

	private static T Choose<T>(T[] choices, Func<T, int> weight, Func<long, long> draw, bool zeroFallback)
	{
		long num = ((IEnumerable<T>)choices).Sum((Func<T, long>)((T c) => weight(c)));
		if (((num == 0) & zeroFallback) && choices.Length != 0)
		{
			return choices[0];
		}
		if (num <= 0)
		{
			throw Bad("empty weighted choice");
		}
		long num2 = draw(num);
		if (num2 < 0 || num2 >= num)
		{
			throw Bad("random result outside range");
		}
		foreach (T val in choices)
		{
			int num4 = weight(val);
			if (num2 < num4)
			{
				return val;
			}
			num2 -= num4;
		}
		throw Bad("weighted choice exhausted");
	}

	private string Resolve(string kind, int id)
	{
		if (!documents.Index(kind).TryGetValue(id, out string value))
		{
			throw Bad($"missing {kind} ID {id}");
		}
		return documents.Resolve(kind, value);
	}

	private IReadOnlyList<PvfToken> Read(string kind, int id)
	{
		return source.Read(Resolve(kind, id));
	}

	private static int[] Numbers(IEnumerable<PvfToken> values)
	{
		return values.Select(delegate(PvfToken t)
		{
			if (!t.IsInteger)
			{
				throw Bad("noninteger field");
			}
			return t.Bits;
		}).ToArray();
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Legacy Hell: " + message);
	}
}
