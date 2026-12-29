using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOriginCatalog
{
	public sealed record Cell(int Greed, int X, int Y, int Map, int Doors, bool Contract, int Notice, int Solidarity, int SoulFragment);

	public sealed record PoolRow(int Greed, int Weight);

	public sealed record ContractType(string Id, int Order, int Slot, int BaseWeight, int Unlock, bool Unique, int PityThreshold, int PityBonus);

	public sealed record Card(int Id, string Type, string Effect, double EffectValue, int[] EffectTargets, string[] GainTags, string[] RequiredTags, int? RewardKey, int Grade, int GradeMultiplier, int RelationMultiplier, int LimitedFloors);

	public sealed record RewardEntry(string Category, int RewardKey, int Rarity, int[] Items, int Multiplier);

	public sealed record SoulCut(int Threshold, int Stage, int Count);

	public const string RulesPath = "contents/2026/toweroforigin/etc/toweroforigin.ctp";

	public const string FamePath = "etc/dungeonetc/antievilinfo.etc";

	public int Dungeon { get; }

	public int Level { get; }

	public int BasisLevel { get; }

	public int Fame { get; }

	public int StartGreed { get; }

	public int ResultGreed { get; }

	public int DefaultSolidarity { get; }

	public int DefaultCoin { get; }

	public double CoinFactor { get; }

	public int CoinItem { get; }

	public int MaxSelections { get; }

	public bool ResultNeedsContract { get; }

	public int DailyLimit { get; }

	public int WeeklyLimit { get; }

	public string MailTitle { get; }

	public string MailMessage { get; }

	public FrozenDictionary<int, Cell> Cells { get; }

	public PoolRow[][] Pools { get; }

	public int DefaultPool { get; }

	public int SwitchPool { get; }

	public int SwitchAfterPlays { get; }

	public ContractType[] Types { get; }

	public FrozenDictionary<int, Card> Cards { get; }

	public FrozenDictionary<int, int[]> RewardGroups { get; }

	public RewardEntry[] Rewards { get; }

	public FrozenDictionary<string, SoulCut[]> SoulCuts { get; }

	public IReadOnlySet<uint> Controllers { get; }

	public int[] Worlds { get; }

	public string Fingerprint { get; }

	public Cell[] RoomOrder
	{
		get
		{
			List<Cell> list = new List<Cell>();
			list.Add(Cells[StartGreed]);
			list.AddRange(from c in Cells.Values
				where c.Greed != StartGreed
				orderby c.Greed
				select c);
			return list.ToArray();
		}
	}

	public PvfOriginCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, byte[]> raw, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> worlds, string pvfFingerprint)
	{
		PvfOriginCatalog pvfOriginCatalog = this;
		byte[] array = raw("contents/2026/toweroforigin/etc/toweroforigin.ctp");
		PvfCtpTable table = new PvfCtpTable(array);
		Dungeon = Int("[dungeon index]");
		StartGreed = Int("[start greed id]");
		ResultGreed = Int("[result greed id]");
		DefaultSolidarity = Int("[default solidarity]");
		DefaultCoin = Int("[default coin]");
		CoinItem = Int("[coin item index]");
		MaxSelections = Int("[max contract select count]");
		ResultNeedsContract = Int("[restrict to move result by contract count]") != 0;
		PvfCtpTable.Value[] values = table.Single("[x coin]").Values;
		if (values != null && values.Length == 1)
		{
			PvfCtpTable.Value value = values[0];
			if ((object)value != null)
			{
				double? number = value.Number;
				if (number.HasValue)
				{
					double valueOrDefault = number.GetValueOrDefault();
					CoinFactor = valueOrDefault;
					MailTitle = Text(table.Single("[mail title]"));
					MailMessage = Text(table.Single("[mail message]"));
					int[] array2 = table.Single("[dungeon incount reset]").Values.Select((PvfCtpTable.Value v) => v.Integer).ToArray();
					if (array2 != null && array2.Length == 2)
					{
						int num = array2[0];
						int num2 = array2[1];
						if (num > 0 && num2 >= num)
						{
							DailyLimit = num;
							WeeklyLimit = num2;
							if (DefaultSolidarity <= 0 || DefaultCoin < 0 || CoinFactor < 0.0 || MaxSelections <= 0 || StartGreed == ResultGreed)
							{
								throw Bad("defaults");
							}
							IReadOnlyList<PvfToken> readOnlyList = read(resolve("dungeon", Dungeon));
							Level = PvfSpecialFields.Integer(readOnlyList, "minimum required level");
							BasisLevel = PvfSpecialFields.Integer(readOnlyList, "basis level");
							bool flag = PvfSpecialFields.Text(readOnlyList, "dungeon type") != "tower of origin" || PvfSpecialFields.Integer(readOnlyList, "limit party count") != 1 || !readOnlyList.Any((PvfToken t) => t.Kind == 3 && t.Label == "no fatigue");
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
							if (flag2)
							{
								throw Bad("dungeon policy");
							}
							int[] array3 = PvfSpecialFields.Integers(readOnlyList, "size");
							string[] grid = (from s in PvfSpecialFields.Text(readOnlyList, "greed").Split('\n')
								select s.Trim() into s
								where s.Length > 0
								select s).ToArray();
							IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(readOnlyList, "map specification");
							if (array3 != null && array3.Length == 2)
							{
								int width = array3[0];
								int num3 = array3[1];
								if (grid.Length == num3 && !grid.Any((string text2) => text2.Length != width * 2) && readOnlyList2.Count % 4 == 0)
								{
									Dictionary<(int, int), int> dictionary = new Dictionary<(int, int), int>();
									HashSet<uint> hashSet = new HashSet<uint>();
									foreach (PvfToken[] item in readOnlyList2.Chunk(4))
									{
										string text = item[0].Text;
										flag2 = ((text == "map" || text == "boss") ? true : false);
										if (!flag2 || item.Skip(1).Any((PvfToken t) => !t.IsInteger) || item[1].Bits < 0 || item[1].Bits >= width || item[2].Bits < 0 || item[2].Bits >= num3 || item[3].Bits <= 0 || !dictionary.TryAdd((item[1].Bits, item[2].Bits), item[3].Bits))
										{
											throw Bad("map row");
										}
										IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Field(read(resolve("map", item[3].Bits)), "monster");
										for (int num4 = 0; num4 < readOnlyList3.Count; num4++)
										{
											if (readOnlyList3[num4].IsInteger && (num4 == 0 || !readOnlyList3[num4 - 1].IsInteger) && readOnlyList3[num4].Bits > 0 && resolve("monster", readOnlyList3[num4].Bits).Replace('\\', '/').Contains("/toweroforigin/monster/controller/", StringComparison.OrdinalIgnoreCase))
											{
												hashSet.Add((uint)readOnlyList3[num4].Bits);
											}
										}
									}
									Dictionary<int, Cell> cells = new Dictionary<int, Cell>();
									foreach (PvfCtpTable.Record item2 in table.Children(table.Single("[greed info list]"), "[greed]"))
									{
										int num5 = Field(item2, "[greed id]");
										int[] array4 = Ints(item2, "[position]");
										if (array4 != null && array4.Length == 2)
										{
											int num6 = array4[0];
											int num7 = array4[1];
											if (dictionary.TryGetValue((num6, num7), out var value2))
											{
												Cell cell = new Cell(num5, num6, num7, value2, Doors(num6, num7), Field(item2, "[contract]") != 0, Field(item2, "[noti type]"), Field(item2, "[solidarity]"), Field(item2, "[soul fragment]"));
												if (cell.Solidarity < 0 || cell.SoulFragment < 0 || !cells.TryAdd(num5, cell))
												{
													throw Bad("greed " + num5);
												}
												continue;
											}
										}
										throw Bad("greed position " + num5);
										int Doors(int x, int num14)
										{
											char c = grid[num14][x * 2];
											char c2 = grid[num14][x * 2 + 1];
											if (c != c2 || c < 'A' || c > 'P')
											{
												throw Bad("greed letter");
											}
											return c - 65;
										}
									}
									if (cells.Count == dictionary.Count && cells.ContainsKey(StartGreed) && cells.ContainsKey(ResultGreed))
									{
										int[] array5 = PvfSpecialFields.Integers(readOnlyList, "start map");
										if (array5 != null && array5.Length == 2)
										{
											int num8 = array5[0];
											int num9 = array5[1];
											Cell cell2 = cells[StartGreed];
											if ((object)cell2 != null)
											{
												int level = cell2.X;
												int y = cell2.Y;
												int num10 = num8;
												int num11 = num9;
												if (level == num10 && y == num11)
												{
													array5 = PvfSpecialFields.Integers(readOnlyList, "boss map");
													if (array5 != null && array5.Length == 2)
													{
														int num12 = array5[0];
														int num13 = array5[1];
														Cell cell3 = cells[ResultGreed];
														if ((object)cell3 != null)
														{
															num11 = cell3.X;
															num10 = cell3.Y;
															y = num12;
															level = num13;
															if (num11 == y && num10 == level)
															{
																Cells = cells.ToFrozenDictionary();
																if (hashSet.Count == 0)
																{
																	throw Bad("soul-fragment controller");
																}
																Controllers = hashSet.ToFrozenSet();
																SortedDictionary<int, PoolRow[]> sortedDictionary = new SortedDictionary<int, PoolRow[]>();
																foreach (PvfCtpTable.Record item3 in table.Children(table.Single("[greed pool list]"), "[greed pool]"))
																{
																	int[] array6 = Ints(item3, "[rate]");
																	if (array6.Length == 0 || array6.Length % 2 != 0)
																	{
																		throw Bad("pool rate");
																	}
																	PoolRow[] array7 = (from array9 in array6.Chunk(2)
																		select new PoolRow(array9[0], array9[1])).ToArray();
																	if (array7.Any((PoolRow poolRow) => poolRow.Weight <= 0 || !cells.ContainsKey(poolRow.Greed) || poolRow.Greed == pvfOriginCatalog.StartGreed || poolRow.Greed == pvfOriginCatalog.ResultGreed) || !sortedDictionary.TryAdd(Field(item3, "[pool id]"), array7))
																	{
																		throw Bad("pool");
																	}
																}
																if (!sortedDictionary.Keys.SequenceEqual(Enumerable.Range(0, sortedDictionary.Count)))
																{
																	throw Bad("pool ids");
																}
																Pools = sortedDictionary.Values.ToArray();
																PvfCtpTable.Record r = table.Single("[greed pool condition]");
																DefaultPool = Field(r, "[default pool index]");
																SwitchPool = Field(r, "[change pool id]");
																SwitchAfterPlays = Field(r, "[change play count]");
																if (DefaultPool < 0 || DefaultPool >= Pools.Length || SwitchPool < 0 || SwitchPool >= Pools.Length || SwitchAfterPlays <= 0)
																{
																	throw Bad("pool condition");
																}
																Types = table.Children(table.Single("[contract type list]"), "[contract type]").Select((PvfCtpTable.Record t, int i) => new ContractType(Text(table.Child(t, "[type id]")), i, Field(t, "[slot]"), Field(t, "[base weight]"), Field(t, "[unlock type]"), Field(t, "[is unique]") != 0, Field(t, "[pity threshold]"), Field(t, "[pity bonus]"))).ToArray();
																if (Types.Length == 0 || Types.Select((ContractType t) => t.Id).Distinct().Count() != Types.Length || Types.Any((ContractType t) =>
																{
																	int slot = t.Slot;
																	bool flag3 = ((slot < 0 || slot > 3) ? true : false);
																	return flag3 || t.BaseWeight < 0 || t.Unlock < -1 || t.Unlock >= pvfOriginCatalog.Types.Length;
																}))
																{
																	throw Bad("contract types");
																}
																Dictionary<int, Card> dictionary2 = new Dictionary<int, Card>();
																foreach (PvfCtpTable.Record item4 in table.Children(table.Single("[contract card list]"), "[contract card]"))
																{
																	values = table.Child(item4, "[effect value]").Values;
																	double effectValue;
																	int id;
																	string type;
																	string effect;
																	int[] effectTargets;
																	string[] gainTags;
																	string[] requiredTags;
																	int? rewardKey;
																	if (values != null && values.Length == 1)
																	{
																		value = values[0];
																		if ((object)value != null)
																		{
																			number = value.Number;
																			if (number.HasValue)
																			{
																				double valueOrDefault2 = number.GetValueOrDefault();
																				effectValue = valueOrDefault2;
																				id = Field(item4, "[card id]");
																				type = Text(table.Child(item4, "[type id]"));
																				effect = Text(table.Child(item4, "[effect type]"));
																				PvfCtpTable.Record record = table.OptionalChild(item4, "[effect targets]");
																				effectTargets = (((object)record != null) ? record.Values.Select((PvfCtpTable.Value v) => v.Integer).ToArray() : Array.Empty<int>());
																				gainTags = Labels(item4, "[gain tags]");
																				requiredTags = Labels(item4, "[req tags]");
																				PvfCtpTable.Record record2 = table.OptionalChild(item4, "[reward key]");
																				if ((object)record2 != null)
																				{
																					values = record2.Values;
																					if (values != null && values.Length == 1)
																					{
																						PvfCtpTable.Value value3 = values[0];
																						rewardKey = value3.Integer;
																						goto IL_0c6f;
																					}
																				}
																				rewardKey = null;
																				goto IL_0c6f;
																			}
																		}
																	}
																	throw Bad("effect value");
																	IL_0c6f:
																	Card card = new Card(id, type, effect, effectValue, effectTargets, gainTags, requiredTags, rewardKey, Field(item4, "[grade]"), Field(item4, "[grade mult]"), Field(item4, "[rel mult]"), Field(item4, "[limited floors]"));
																	level = card.Id;
																	flag2 = ((level <= 0 || level > 32767) ? true : false);
																	if (flag2 || Types.All((ContractType t) => t.Id != card.Type) || card.GradeMultiplier < 0 || card.RelationMultiplier < 0 || card.EffectTargets.Any((int g) => !cells.ContainsKey(g)) || !dictionary2.TryAdd(card.Id, card))
																	{
																		throw Bad("card");
																	}
																	string[] Labels(PvfCtpTable.Record parent, string text2)
																	{
																		PvfCtpTable.Record record3 = table.OptionalChild(parent, text2);
																		if ((object)record3 == null)
																		{
																			return Array.Empty<string>();
																		}
																		return record3.Values.Select((PvfCtpTable.Value v) =>
																		{
																			string text3 = v.Text;
																			if (text3 == null || text3.Length <= 0)
																			{
																				throw Bad(text2);
																			}
																			return text3;
																		}).ToArray();
																	}
																}
																Cards = dictionary2.ToFrozenDictionary();
																RewardGroups = table.Children(table.Single("[reward group list]"), "[reward group]").ToFrozenDictionary((PvfCtpTable.Record g) => Field(g, "[name]"), (PvfCtpTable.Record g) => Ints(g, "[entries]"));
																Rewards = table.Children(table.Single("[reward table]"), "[reward entry]").Select((PvfCtpTable.Record e) =>
																{
																	string category = Text(table.Child(e, "[category]"));
																	int rewardKey2 = Field(e, "[reward key]");
																	int rarity = Field(e, "[rarity]");
																	int[] items = Ints(e, "[item index]");
																	PvfCtpTable.Record record3 = table.OptionalChild(e, "[multiplier]");
																	int multiplier;
																	if ((object)record3 != null)
																	{
																		PvfCtpTable.Value[] values2 = record3.Values;
																		if (values2 != null && values2.Length == 1)
																		{
																			PvfCtpTable.Value value4 = values2[0];
																			multiplier = value4.Integer;
																			goto IL_006f;
																		}
																	}
																	multiplier = 100;
																	goto IL_006f;
																	IL_006f:
																	return new RewardEntry(category, rewardKey2, rarity, items, multiplier);
																}).ToArray();
																if (Rewards.Any((RewardEntry rewardEntry) => rewardEntry.Items.Length == 0 || rewardEntry.Items.Any((int i) => i <= 0) || rewardEntry.Multiplier <= 0 || !SoulCutsCategory(rewardEntry.Category)))
																{
																	throw Bad("reward entry");
																}
																SoulCuts = table.Children(table.Single("[soul fragment cut list]"), "[soul fragment cut]").ToFrozenDictionary((PvfCtpTable.Record s) => Text(table.Child(s, "[category key]")), (PvfCtpTable.Record s) =>
																{
																	int[] array9 = Ints(s, "[cuts]");
																	if (array9.Length == 0 || array9.Length % 3 != 0)
																	{
																		throw Bad("soul cut");
																	}
																	SoulCut[] array10 = (from array11 in array9.Chunk(3)
																		select new SoulCut(array11[0], array11[1], array11[2])).ToArray();
																	if (array10[0].Threshold != 0 || array10.Zip(array10.Skip(1)).Any(((SoulCut First, SoulCut Second) p) => p.Second.Threshold <= p.First.Threshold || p.Second.Stage < p.First.Stage))
																	{
																		throw Bad("soul cut order");
																	}
																	return array10;
																}, StringComparer.Ordinal);
																foreach (Card item5 in Cards.Values.Where((Card c) => c.Type == pvfOriginCatalog.Types[0].Id))
																{
																	string[] gainTags2 = item5.GainTags;
																	if (gainTags2 != null && gainTags2.Length == 1)
																	{
																		string key = gainTags2[0];
																		if (SoulCuts.ContainsKey(key) && item5.RewardKey.HasValue)
																		{
																			continue;
																		}
																	}
																	throw Bad("reaper card " + item5.Id);
																}
																IReadOnlyList<PvfToken>[] array8 = (from b in PvfSpecialFields.Blocks(read("etc/dungeonetc/antievilinfo.etc"), "specific info")
																	where PvfSpecialFields.OptionalInteger(b, "dungeon index") == pvfOriginCatalog.Dungeon
																	select b).ToArray();
																if (array8 != null && array8.Length == 1)
																{
																	IReadOnlyList<PvfToken> tokens = array8[0];
																	IReadOnlyList<PvfToken> readOnlyList4 = PvfSpecialFields.Field(tokens, "difficult");
																	if (readOnlyList4 != null && readOnlyList4.Count == 2)
																	{
																		PvfToken pvfToken = readOnlyList4[0];
																		if ((object)pvfToken != null && pvfToken.Text == "all")
																		{
																			PvfToken pvfToken2 = readOnlyList4[1];
																			if ((object)pvfToken2 != null && pvfToken2.IsInteger)
																			{
																				Fame = pvfToken2.Bits;
																				Worlds = (from p in worlds
																					where PvfSpecialFields.Integers(read(p.Value), "dungeon").Contains(pvfOriginCatalog.Dungeon)
																					select p.Key).Order().ToArray();
																				if (Worlds.Length == 0)
																				{
																					throw Bad("world registration");
																				}
																				if (pvfFingerprint.Length != 64 || !pvfFingerprint.All(Uri.IsHexDigit))
																				{
																					throw Bad("PVF fingerprint");
																				}
																				Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
																				{
																					pvfFingerprint = pvfFingerprint,
																					rules = Convert.ToHexString(SHA256.HashData(array)),
																					dgn = readOnlyList.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text })
																				}))).ToLowerInvariant();
																				return;
																			}
																		}
																	}
																}
																throw Bad("fame");
															}
														}
													}
												}
											}
										}
									}
									throw Bad("greed cells");
								}
							}
							throw Bad("dungeon grid");
						}
					}
					throw Bad("entry counts");
				}
			}
		}
		throw Bad("x coin");
		int Field(PvfCtpTable.Record record3, string text2)
		{
			PvfCtpTable.Value[] values2 = table.Child(record3, text2).Values;
			if (values2 == null || values2.Length != 1)
			{
				throw Bad(record3.Key + text2);
			}
			PvfCtpTable.Value value4 = values2[0];
			return value4.Integer;
		}
		int Int(string text2)
		{
			PvfCtpTable.Value[] values2 = table.Single(text2).Values;
			if (values2 == null || values2.Length != 1)
			{
				throw Bad(text2);
			}
			PvfCtpTable.Value value4 = values2[0];
			return value4.Integer;
		}
		int[] Ints(PvfCtpTable.Record parent, string key2)
		{
			return table.Child(parent, key2).Values.Select((PvfCtpTable.Value v) => v.Integer).ToArray();
		}
		static string Text(PvfCtpTable.Record record3)
		{
			PvfCtpTable.Value[] values2 = record3.Values;
			if (values2 != null && values2.Length == 1)
			{
				PvfCtpTable.Value value4 = values2[0];
				if ((object)value4 != null)
				{
					string text2 = value4.Text;
					if (text2 != null && text2.Length > 0)
					{
						return text2;
					}
				}
			}
			throw Bad(record3.Key);
		}
	}

	private static bool SoulCutsCategory(string category)
	{
		return category.StartsWith("RP_", StringComparison.Ordinal);
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid current Tower of Origin " + field);
	}
}
