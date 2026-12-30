using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWisdomCatalog
{
	public sealed record Gate(int World, int[] Quests);

	public const string Path = "dungeon/kcontents3/hell/hell.dgn";

	public int Dungeon { get; }

	public int Level { get; }

	public int BasisLevel { get; }

	public int Cost { get; }

	public int Fatigue { get; }

	public int MinimumFatigue { get; }

	public int ClearActor { get; }

	public byte X { get; }

	public byte Y { get; }

	public int[] Maps { get; }

	public byte[] Difficulties { get; }

	public int Stone { get; }

	public int[] Stones { get; }

	public int[][] Passes { get; }

	public Gate[] Gates { get; }

	public long[][] Epic { get; }

	public long[][] Mythic { get; }

	public uint[] MaterialPreview { get; }

	public PvfLegacyHellCatalog Hell { get; }

	public PvfWisdomCatalog(PvfGameContent content)
	{
		PvfWisdomCatalog pvfWisdomCatalog = this;
		PvfDocuments docs = content.Documents;
		PvfContentSource source = content.Source;
		Dungeon = docs.Index("dungeon").Single<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => docs.Resolve("dungeon", p.Value).Equals("dungeon/kcontents3/hell/hell.dgn", StringComparison.OrdinalIgnoreCase)).Key;
		IReadOnlyList<PvfToken> readOnlyList = source.Read("dungeon/kcontents3/hell/hell.dgn");
		if (PvfSpecialFields.Field(readOnlyList, "dungeon type").Single().Text != "guidance of wisdom")
		{
			throw Bad("dungeon type");
		}
		Level = PvfSpecialFields.Integer(readOnlyList, "minimum required level");
		BasisLevel = PvfSpecialFields.Integer(readOnlyList, "basis level");
		int[] array = PvfSpecialFields.Integers(readOnlyList, "hell party required item count add");
		if (array == null || array.Length != 2 || array[0] != -2 || array[1] <= 0)
		{
			throw Bad("entry cost");
		}
		Cost = array[1];
		Fatigue = PvfSpecialFields.Integer(readOnlyList, "use fatigue only start dungeon");
		MinimumFatigue = PvfSpecialFields.Integer(readOnlyList, "minimum enter fatigue");
		int[] array2 = PvfSpecialFields.Integers(readOnlyList, "hunt monster");
		bool flag = array2 == null || array2.Length != 2 || array2[0] <= 0 || array2[1] != 1;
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
		if (flag2 || Fatigue <= 0 || MinimumFatigue <= 0 || MinimumFatigue > Fatigue)
		{
			throw Bad("dungeon bounds");
		}
		ClearActor = array2[0];
		int[] array3 = PvfSpecialFields.Integers(readOnlyList, "seal door pos");
		if (array3 != null && array3.Length == 2)
		{
			int level = array3[0];
			if (level >= 0 && level < 255)
			{
				int num = array3[1];
				if (num >= 0 && num < 255)
				{
					X = (byte)array3[0];
					Y = (byte)array3[1];
					IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(readOnlyList, "map specification");
					int num2 = readOnlyList2.ToList().FindIndex((PvfToken t) => t.Text == "boss");
					if (num2 < 0 || readOnlyList2[num2 + 1].Bits != X || readOnlyList2[num2 + 2].Bits != Y)
					{
						throw Bad("boss cell");
					}
					Maps = readOnlyList2.Skip(num2 + 3).Select(delegate(PvfToken t)
					{
						if (!t.IsInteger || t.Bits <= 0)
						{
							throw Bad("boss maps");
						}
						return t.Bits;
					}).ToArray();
					Difficulties = (from p in PvfSpecialFields.Integers(readOnlyList, "difficulty level").Select((int value, int index) => (value: value, index: index))
						where p.value != 0
						select checked((byte)p.index)).ToArray();
					if (Maps.Length == 0 || Difficulties.Length == 0 || Difficulties.Any((byte d) => d > 4) || PvfSpecialFields.Integer(readOnlyList, "reward card") != 0 || PvfSpecialFields.Integer(readOnlyList, "result board") != 0 || !readOnlyList.Any((PvfToken t) => t.Kind == 3 && t.Label == "disable clear reward"))
					{
						throw Bad("clear policy");
					}
					IReadOnlyList<PvfToken> tokens = source.Read("etc/detectionstone.etc");
					Stone = PvfSpecialFields.Integer(tokens, "default guidance stone index");
					Stones = PvfSpecialFields.Integers(tokens, "guidance stone list").Append(Stone).Distinct()
						.ToArray();
					int[] array4 = PvfSpecialFields.Integers(source.Read("etc/freepassitem.etc"), "hell guidance of wisdom freepass item");
					if (array4.Length % 2 != 0 || array4.Any((int p) => p <= 0))
					{
						throw Bad("passes");
					}
					Passes = (from p in array4.Chunk(2).DistinctBy((int[] p) => p[0])
						where (object)content.Items.FindStackable((uint)p[0]) != null
						select p).ToArray();
					HashSet<int> known = docs.Index("dungeon").Keys.ToHashSet();
					HashSet<int> quests = docs.Index("quest").Keys.ToHashSet();
					Gates = (from p in Enumerable.Select(docs.Index("worldmap"), (KeyValuePair<int, string> p) => new
						{
							Key = p.Key,
							Entries = (from e in PvfGmWorldmap.Entries(source.Read(docs.Resolve("worldmap", p.Value)), known, quests)
								where e.Dungeon == pvfWisdomCatalog.Dungeon
								select e).ToArray()
						})
						where p.Entries.Length != 0
						select new Gate(p.Key, p.Entries.Select(delegate(PvfGmWorldmap.Entry e)
						{
							if (e.Condition == "is clear quest")
							{
								int? quest = e.Quest;
								if (quest.HasValue && quest.GetValueOrDefault() > 0)
								{
									return e.Quest.Value;
								}
							}
							throw Bad("world quest");
						}).Distinct().ToArray())).ToArray();
					if (Gates.Length == 0)
					{
						throw Bad("world directory");
					}
					Hell = new PvfLegacyHellCatalog(source);
					int[] maps = Maps;
					foreach (int map in maps)
					{
						PvfLegacyHellCatalog.Pillar pillar = Hell.ReadPillar(map);
						PvfLegacyHellCatalog.Choice[] choices = pillar.Choices;
						foreach (PvfLegacyHellCatalog.Choice choice in choices)
						{
							PvfLegacyHellCatalog.Actor[] actors = Hell.Groups[choice.Group].Actors;
							foreach (PvfLegacyHellCatalog.Actor actor in actors)
							{
								Hell.ReadActor(actor);
							}
						}
						if (!pillar.Choices.Where((PvfLegacyHellCatalog.Choice c) => c.Order == pillar.Choices.Max((PvfLegacyHellCatalog.Choice choice2) => choice2.Order)).All(delegate(PvfLegacyHellCatalog.Choice c)
						{
							PvfLegacyHellCatalog.Actor[] actors2 = pvfWisdomCatalog.Hell.Groups[c.Group].Actors;
							if (actors2 != null && actors2.Length == 1)
							{
								PvfLegacyHellCatalog.Actor actor2 = actors2[0];
								if ((object)actor2 != null)
								{
									int template = actor2.Template;
									return template == pvfWisdomCatalog.ClearActor;
								}
							}
							return false;
						}))
						{
							throw Bad("final wave");
						}
					}
					int num4 = 0;
					Dictionary<int, long[][]> dictionary = new Dictionary<int, long[][]>();
					foreach (PvfSection item3 in PvfTokens.Sections(source.Read("etc/helldropepicitemtable.etc"), quotedLabels: false))
					{
						if (item3.Name == "drop area")
						{
							num4 = item3.Integers.Single();
						}
						if (num4 == 78 && !(item3.Name != "drop epic item list"))
						{
							int[] integers = item3.Integers;
							if (integers.Length < 3 || integers.Length % 2 != 1 || item3.Values.Any((PvfToken t) => !t.IsInteger))
							{
								throw Bad("reward pool");
							}
							dictionary.Add(integers[0], (from r in integers[1..].Chunk(2)
								select new long[2]
								{
									r[0],
									r[1]
								}).ToArray());
						}
					}
					Epic = dictionary[2];
					Mythic = dictionary[3];
					(long[][], int)[] array5 = new(long[][], int)[2]
					{
						(Epic, 4),
						(Mythic, 7)
					};
					for (num = 0; num < array5.Length; num++)
					{
						(long[][], int) tuple = array5[num];
						long[][] item = tuple.Item1;
						int item2 = tuple.Item2;
						long[][] array6 = item;
						level = 0;
						while (level < array6.Length)
						{
							long[] array7 = array6[level];
							if (array7[0] <= 0 || array7[1] <= 0)
							{
								throw Bad("reward weight");
							}
							PvfContentRecord pvfContentRecord = content.Items.FindEquipment((uint)array7[0]);
							bool num5;
							if ((object)pvfContentRecord == null)
							{
								if (item2 != 4)
								{
									goto IL_0910;
								}
								num5 = (object)content.Items.FindStackable((uint)array7[0]) == null;
							}
							else
							{
								num5 = PvfNpcShopCatalog.Scalar(pvfContentRecord, "[rarity]") != item2;
							}
							if (!num5)
							{
								level++;
								continue;
							}
							goto IL_0910;
							IL_0910:
							throw Bad("reward metadata");
						}
					}
					MaterialPreview = (from i in PvfSpecialFields.Integers(readOnlyList, "item info").Distinct()
						select checked((uint)i) into i
						where (object)content.Items.FindStackable(i) != null
						select i).ToArray();
					return;
				}
			}
		}
		throw Bad("seal position");
	}

	public PvfLegacyHellCatalog.Selection Waves(int map, bool mythic, Random random)
	{
		PvfLegacyHellCatalog.SelectedGroup[] groups = (from c in Hell.ReadPillar(map).Choices
			group c by c.Order into g
			orderby g.Key
			select g).Select(delegate(IGrouping<ushort, PvfLegacyHellCatalog.Choice> order)
		{
			PvfLegacyHellCatalog.Choice[] array = order.Where((PvfLegacyHellCatalog.Choice c) => c.Weight == 0).ToArray();
			PvfLegacyHellCatalog.Choice[] source = order.Where((PvfLegacyHellCatalog.Choice c) => c.Weight > 0).ToArray();
			PvfLegacyHellCatalog.Choice choice;
			if (mythic && array.Length == 1)
			{
				choice = array[0];
			}
			else
			{
				long roll = random.NextInt64(((IEnumerable<PvfLegacyHellCatalog.Choice>)source).Sum((Func<PvfLegacyHellCatalog.Choice, long>)((PvfLegacyHellCatalog.Choice c) => c.Weight)));
				choice = source.First((PvfLegacyHellCatalog.Choice c) => (roll -= c.Weight) < 0);
			}
			PvfLegacyHellCatalog.Group obj = Hell.Groups[choice.Group];
			return new PvfLegacyHellCatalog.SelectedGroup(order.Key, obj, obj.Actors.Select(Hell.ReadActor).ToArray());
		}).ToArray();
		return new PvfLegacyHellCatalog.Selection("A", 1, groups);
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Current Wisdom PVF: " + field);
	}
}
