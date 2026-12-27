using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ParadoxBattlesR26(PvfGameContent content, PvfAdventureTemplates templates, Cn110ParadoxBattleStoreR26 store, TimeSpan utcOffset = default(TimeSpan))
{
	public sealed record Prize(int Dungeon, uint Item, uint Count, int Center, int Side, int Discovery, int HuntCredit = 0, bool FixedRarity = false, bool Relic = false);

	private sealed record HuntRule(uint Fame, ushort Fatigue, uint Item, uint Quantity);

	public sealed record Plan(Cn110ParadoxBattleStoreR26.Board Board, int Cell, Prize Prize, QuestAdventureProfile Profile);

	public sealed record Battle(Cn110ParadoxBattleStoreR26.Entry Entry, Prize Prize, int NextRegion, int NextPreset, byte[]? ConsumedRelics = null);

	private const string RewardPath = "contents/2026/labyrinthofparadox/etc/labyrinthparadoxreward.ctp";

	private readonly Lazy<Cn110ParadoxBoardR25> boards = new Lazy<Cn110ParadoxBoardR25>(() => Cn110ParadoxBoardR25.Load(content.Source));

	private readonly Lazy<Dictionary<(int, string, string), Prize>> prizes = new Lazy<Dictionary<(int, string, string), Prize>>(() => Read(content.Source.ReadCompiledTable("contents/2026/labyrinthofparadox/etc/labyrinthparadoxreward.ctp")));

	private readonly Dictionary<int, QuestAdventureProfile> profiles = new Dictionary<int, QuestAdventureProfile>();

	private readonly Lazy<PvfAdventureBuilder> adventureBuilder = new Lazy<PvfAdventureBuilder>(() => new PvfAdventureBuilder(content, templates));

	private readonly Lazy<HuntRule> hunt = new Lazy<HuntRule>(() => ReadHunt(content));

	private readonly Lazy<string[]> relics = new Lazy<string[]>(() => ReadRelics(content.Source.ReadCompiledTable("contents/2026/labyrinthofparadox/etc/labyrinthparadox.ctp")));

	public Func<bool>? FreeEntryMaterials { get; init; }

	public (uint Item, uint Quantity) HuntRewardInfo => (Item: hunt.Value.Item, Quantity: hunt.Value.Quantity);

	private static string[] ReadRelics(PvfCompiledTable rules)
	{
		string[] names = new string[7] { "POWER_OF_THE_LABYRINTH", "POWER_OF_DISTORTION", "FLAME_OF_LIFE", "THIRST", "LIFE_FOUNTAIN", "RITE_OF_ABYSS", "VEIL_OF_ABYSS" };
		PvfCompiledCell[][] array = rules.Named("[relic description]").Single().Cells.Chunk(5).ToArray();
		if (array.Length != names.Length || array.Where((PvfCompiledCell[] r, int i) => r.Length != 5 || r[0].Text != names[i] || r[1].Number != (double)i).Any())
		{
			throw new InvalidDataException("当前遗物资源无法核对。");
		}
		return names;
	}

	private static HuntRule ReadHunt(PvfGameContent live)
	{
		PvfCompiledTable rules = live.Source.ReadCompiledTable("contents/2026/labyrinthofparadox/etc/labyrinthparadox.ctp");
		PvfCompiledRecord[] info = (from r in rules.Named("[info]")
			select rules.Records.Where((PvfCompiledRecord x) => x.Parent == r.Index).ToArray()).Single((PvfCompiledRecord[] rows) => rows.Any((PvfCompiledRecord x) => x.Name == "[type]" && x.Cells[0].Text == "Maleficent") && rows.Any((PvfCompiledRecord x) => x.Name == "[fame]"));
		PvfCompiledCell[] array = live.Source.ReadCompiledTable("contents/2026/labyrinthofparadox/etc/labyrinthparadoxreward.ctp").Named("[hunt reward]").Single()
			.Cells.Chunk(8).Single((PvfCompiledCell[] x) => x.Length == 8 && x[0].Text == "MALEFICENTS" && x[1].Text == "EMPTY" && x[2].Text == "normal");
		int num = Positive(array[4]);
		int num2 = Positive(array[5]);
		if (array[6].Number != (double)num || array[7].Number != (double)num2 || !live.Documents.Index("stackable").ContainsKey(num))
		{
			throw new InvalidDataException("当前讨伐的两份基础奖励无法核对。");
		}
		checked
		{
			return new HuntRule((uint)Field("[fame]"), (ushort)Field("[fatigue]"), unchecked((uint)num), (uint)(num2 * 2));
		}
		int Field(string name)
		{
			return Positive(info.Single((PvfCompiledRecord x) => x.Name == name).Cells.Single());
		}
		static int Positive(PvfCompiledCell cell)
		{
			double? number = cell.Number;
			if (number.HasValue)
			{
				double valueOrDefault = number.GetValueOrDefault();
				if (valueOrDefault > 0.0 && valueOrDefault <= 2147483647.0 && valueOrDefault == Math.Truncate(valueOrDefault))
				{
					return (int)valueOrDefault;
				}
			}
			throw new InvalidDataException("当前讨伐资源数值无效。");
		}
	}

	private DateTimeOffset NextReset(DateTimeOffset now)
	{
		return new DateTimeOffset((now.ToOffset(utcOffset) - TimeSpan.FromHours(6)).Date.AddDays(1.0).AddHours(6.0), utcOffset);
	}

	public int HuntQuota(long account, long character, DateTimeOffset now)
	{
		return store.HuntQuota(account, character, NextReset(now).ToUnixTimeSeconds());
	}

	public int CurrentRegion(long account, long character)
	{
		return store.Snapshot(account, character).Region;
	}

	public Cn110ParadoxBattleStoreR26.Board BoardSnapshot(long account, long character)
	{
		return store.Snapshot(account, character);
	}

	public (byte HeldId, byte PendingId, int Ticket) RelicNativeState(long account, long character)
	{
		var s = RelicNativeSlots(account, character);
		return (HeldId: s.Held0, PendingId: s.PendingId, Ticket: s.Ticket);
	}

	public (byte Held0, byte Held1, byte Held2, byte PendingId, int Ticket) RelicNativeSlots(long account, long character)
	{
		Cn110ParadoxStoreR25.RelicSnapshot relicSnapshot = store.ReadRelic(account, character);
		if (relicSnapshot == null)
		{
			return (0, 0, 0, 0, 0);
		}
		string[] names = relics.Value;
		return (MapId(relicSnapshot.Held), MapId(relicSnapshot.Held1), MapId(relicSnapshot.Held2), MapId(relicSnapshot.Pending), relicSnapshot.Ticket);
		byte MapId(string name)
		{
			if (string.IsNullOrEmpty(name))
			{
				return 0;
			}
			int num = Array.IndexOf(names, name);
			if (num < 0)
			{
				return 0;
			}
			return checked((byte)(num + 1));
		}
	}

	public string DecideRelicNative(long account, long character, bool keepNew)
	{
		return store.DecideRelic(account, character, keepNew);
	}

	public string DecideRelicNativeSlot(long account, long character, byte slot)
	{
		return store.DecideRelicSlot(account, character, slot);
	}

	public bool SwitchRegion(long account, long character, int targetRegion, bool updateBookmark = false)
	{
		Cn110ParadoxBoardR25 catalog = boards.Value;
		return store.SwitchRegion(account, character, targetRegion, catalog.RegionCount, (int r) => Random.Shared.Next(catalog.PresetCount(r)), updateBookmark);
	}

	public Dictionary<int, (int Preset, long Visible, long Cleared)> RegionStates(long account, long character, int startRegion, int count)
	{
		return store.ReadRegionStates(account, character, startRegion, count);
	}

	public (int Region, int Area, int Bookmark) BookmarkState(long account, long character)
	{
		return store.ReadBookmark(account, character);
	}

	public string[] ResolveRelicNames(byte relic0, byte relic1, byte relic2)
	{
		List<string> list = new List<string>(3);
		string[] names = relics.Value;
		foreach (byte id in new byte[3] { relic0, relic1, relic2 })
		{
			if (id == 0) continue;
			if (id > names.Length)
				throw new InvalidDataException("所选遗物编号无效。");
			list.Add(names[id - 1]);
		}
		return list.ToArray();
	}

	public int LogicalCell(long account, long character, int area, int visualCell)
	{
		Cn110ParadoxBattleStoreR26.Board board = store.Snapshot(account, character);
		return boards.Value.LogicalCell(board.Region, board.Preset, area, visualCell);
	}

	public byte[] BoardProjection(long account, long character, byte selector, byte mercenaryLevel = 1)
	{
		return Cn110ParadoxBoardProjectionR1734.Build(selector, boards.Value, store.Snapshot(account, character), mercenaryLevel);
	}

	public string Hunt(long account, long character, uint fame, Cn115Fatigue fatigue, DateTimeOffset now)
	{
		HuntRule value = hunt.Value;
		long reset = NextReset(now).ToUnixTimeSeconds();
		MailAttachment mailAttachment = Attachment(value.Item, value.Quantity);
		string result = $"1+1 讨伐完成，基础奖励 {value.Item} ×{value.Quantity} 已寄至邮箱。";
		if (store.HasHuntReceipt(account, character, reset, mailAttachment.Item, mailAttachment.Quantity))
		{
			return result;
		}
		if (fame < value.Fame)
		{
			return $"讨伐要求名望 {value.Fame}，当前 {fame}。";
		}
		CharacterFatigueConsumption characterFatigueConsumption = fatigue.QuoteOrdinary(account, character, value.Fatigue, value.Fatigue, now);
		if (characterFatigueConsumption == null)
		{
			return $"讨伐需要 {value.Fatigue} 点疲劳。";
		}
		store.Hunt(account, character, now.ToUnixTimeSeconds(), reset, characterFatigueConsumption, mailAttachment);
		return result;
	}

	private static Dictionary<(int, string, string), Prize> Read(PvfCompiledTable table)
	{
		Dictionary<(int, string, string), Prize> dictionary = new Dictionary<(int, string, string), Prize>();
		int num = -1;
		foreach (PvfCompiledRecord item in table.Named("[region dungeon reward]"))
		{
			num++;
			foreach (PvfCompiledCell[] item2 in item.Cells.Chunk(9))
			{
				if (item2.Length != 9)
				{
					throw new InvalidDataException("迷宫奖励资源格式已变更。");
				}
				string text = item2[0].Text;
				string text2 = item2[1].Text;
				bool flag;
				switch (text)
				{
				case "MAIN":
				case "LABYRINTH_ANNIHILATION":
				case "LABYRINTH_PURSUIT":
				case "EQUIPMENT_SELECT":
				case "EQUIPMENT_DROP":
				case "CLUE_SELECT":
				case "CLUE_DROP":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				bool flag2 = flag;
				if (text == "MALEFICENTS" && text2 == "EMPTY" && item2[3].Text == "empty" && item2[4].Number == 0.0 && item2[5].Number == 0.0 && item2[6].Text == "cl_meleficents" && item2[7].Number == 1.0 && Int(item2[2]) > 0)
				{
					dictionary.Add((num, text, text2), new Prize(Int(item2[2]), 0u, 0u, 0, 0, 0, 1));
					continue;
				}
				if (text == "BUFF" && text2 == "EMPTY" && Int(item2[2]) > 0 && item2[3].Text == "booster" && item2[4].Number == -1.0 && item2[5].Number == 1.0 && item2[6].Text == "cl_empty" && item2[7].Number == 0.0 && string.IsNullOrEmpty(item2[8].Text))
				{
					dictionary.Add((num, text, text2), new Prize(Int(item2[2]), 0u, 0u, 0, 0, 0, 0, FixedRarity: false, Relic: true));
					continue;
				}
				flag = ((text == "HIGHER_COMPRESSED" || text == "LEGION_COMPRESSED") ? true : false);
				if (flag && text2 != null && Int(item2[2]) > 0 && item2[3].Text == "empty" && Int(item2[4]) > 0 && Int(item2[5]) > 0 && item2[6].Text == "cl_empty" && item2[7].Number == 0.0 && string.IsNullOrEmpty(item2[8].Text))
				{
					dictionary.Add((num, text, text2), checked(new Prize(Int(item2[2]), (uint)Int(item2[4]), (uint)Int(item2[5]), 0, 0, 0)));
				}
				else
				{
					if ((!flag2 && text != "BONUS") || text2 == null || (flag2 && (item2[3].Text != "booster" || item2[6].Text != "cl_empty" || item2[7].Number != 0.0)) || (!flag2 && (item2[3].Text != "empty" || item2[4].Number != 0.0 || item2[5].Number != 0.0)))
					{
						continue;
					}
					bool flag3 = item2[8].Text == "fixed rarity";
					flag = flag3;
					if (flag)
					{
						bool flag4 = ((text == "CLUE_DROP" || text == "EQUIPMENT_DROP") ? true : false);
						flag = !flag4;
					}
					if (flag || (!flag3 && !string.IsNullOrEmpty(item2[8].Text)))
					{
						continue;
					}
					int num2 = Int(item2[4]);
					int num3 = Int(item2[5]);
					int num4 = Int(item2[7]);
					int num5 = Int(item2[2]);
					flag = num5 <= 0 || (flag2 && (num2 <= 0 || num3 <= 0));
					if (!flag)
					{
						bool flag4 = !flag2;
						if (flag4)
						{
							bool flag5 = num4 <= 0;
							if (!flag5)
							{
								bool flag6;
								switch (item2[6].Text)
								{
								case "cl_main_ticket":
								case "cl_side_ticket":
								case "cl_open_ticket":
									flag6 = true;
									break;
								default:
									flag6 = false;
									break;
								}
								flag5 = !flag6;
							}
							flag4 = flag5;
						}
						flag = flag4;
					}
					if (!flag)
					{
						dictionary.Add((num, text, text2), new Prize(num5, (uint)num2, (uint)num3, (item2[6].Text == "cl_main_ticket") ? num4 : 0, (item2[6].Text == "cl_side_ticket") ? num4 : 0, (item2[6].Text == "cl_open_ticket") ? num4 : 0, 0, flag3));
					}
				}
			}
		}
		return dictionary;
		static int Int(PvfCompiledCell c)
		{
			double? number = c.Number;
			if (number.HasValue)
			{
				double valueOrDefault = number.GetValueOrDefault();
				if (valueOrDefault == Math.Truncate(valueOrDefault))
				{
					return checked((int)valueOrDefault);
				}
			}
			throw new InvalidDataException("迷宫资源数值无效。");
		}
	}

	public string Preview(long account, long character, int area, int cell)
	{
		bool flag = ((area < 0 || area >= 5) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((cell < 0 || cell >= 7) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new InvalidDataException("迷宫坐标无效。");
		}
		Cn110ParadoxBattleStoreR26.Board board = store.Snapshot(account, character);
		if ((board.Visible & (1L << area * 7 + cell)) == 0L)
		{
			return "请先调查该格。";
		}
		(string, string) tuple = boards.Value.Cell(board.Region, board.Preset, area, cell);
		if (!prizes.Value.TryGetValue((board.Region, tuple.Item1, tuple.Item2), out Prize value))
		{
			return "此格没有已接通的结算奖励。";
		}
		if (value.Relic)
		{
			return $"遗物发掘地带，通关获得一份遗物，当前目录 {relics.Value.Length} 种。";
		}
		if (value.Item == 0)
		{
			if (value.HuntCredit > 0)
			{
				return $"通关后讨伐额度 +{value.HuntCredit}。";
			}
			return $"通关补给：中心券 +{value.Center}，支线券 +{value.Side}，调查券 +{value.Discovery}。";
		}
		if (!content.Documents.Index("stackable").ContainsKey(checked((int)value.Item)))
		{
			return "未在当前物品表找到节点奖励。";
		}
		return $"本格通关奖励：{value.Item} ×{value.Count}{(value.FixedRarity ? "（固定稀有度）" : "")}。";
	}

	public Plan Prepare(long account, long character, int area, int cell)
	{
		store.ReconcileOrphanedPaidR1777(account, character);
		Cn110ParadoxBattleStoreR26.Board board = store.Snapshot(account, character);
		bool flag = ((area < 0 || area >= 5) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((cell < 0 || cell >= 7) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new InvalidDataException("迷宫坐标无效。");
		}
		int num = area * 7 + cell;
		if ((board.Visible & (1L << num)) == 0L || (board.Cleared & (1L << num)) != 0L)
		{
			throw new InvalidDataException("节点尚未揭示或已经通关。");
		}
		if (cell == 3 && !Cn110ParadoxBoardR25.CanEnterCenter(area, board.Cleared))
		{
			throw new InvalidDataException("请按顺序通关中央区域的中心关卡。");
		}
		if (board.Paid >= 0 && (board.Paid != num || board.PaidBy != character))
		{
			throw new InvalidDataException("已有已付券节点。请用原角色重进，或输入 #pdx x 放弃。");
		}
		(string, string) tuple = boards.Value.Cell(board.Region, board.Preset, area, cell);
		if (!prizes.Value.TryGetValue((board.Region, tuple.Item1, tuple.Item2), out Prize value))
		{
			throw new InvalidDataException("当前节点尚未开放战斗。");
		}
		if (value.Relic)
		{
			_ = relics.Value;
		}
		if (board.Paid != num && ((cell == 3) ? board.Center : board.Side) < 1)
		{
			Func<bool>? freeEntryMaterials = FreeEntryMaterials;
			if (freeEntryMaterials == null || !freeEntryMaterials())
			{
				throw new InvalidDataException((cell == 3) ? "中心券不足。" : "支线券不足。");
			}
		}
		if (value.Item != 0 && !content.Documents.Index("stackable").ContainsKey(checked((int)value.Item)))
		{
			throw new InvalidDataException("节点奖励未在当前物品表找到。");
		}
		lock (profiles)
		{
			if (!profiles.TryGetValue(value.Dungeon, out QuestAdventureProfile value2))
			{
				QuestAdventureProfile built = adventureBuilder.Value.BuildLegacyRaid(value.Dungeon, 0, 0, templates.Ordinary).Profile;
				if (!built.UsesGraph || built.Rooms.Length == 0 || !built.Rooms[^1].Map.Records.Any((byte[] row) => !built.Rooms[^1].NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)))))
				{
					throw new InvalidDataException("当前节点战斗地图缺少可核验的通关目标。");
				}
				value2 = built with
				{
					DisableExperience = true,
					DisableCardReward = true,
					NoClearGold = true,
					DisableDrop = true
				};
				profiles.Add(value.Dungeon, value2);
			}
			return new Plan(board, num, value, value2);
		}
	}

	public Battle Admit(long account, long character, Plan p, out int? activityTicket, Func<Battle, AdventureCheckpoint?>? adventureR460 = null, byte[]? entryRelics = null)
	{
		bool flag = FreeEntryMaterials?.Invoke() ?? false;
		activityTicket = (((p.Board.Paid == p.Cell) | flag) ? ((int?)null) : new int?((p.Cell % 7 == 3) ? 1 : 0));
		int next = Math.Min(p.Board.Region + 1, boards.Value.RegionCount - 1);
		int preset = Random.Shared.Next(boards.Value.PresetCount(next));
		string[]? consumeNames = null;
		byte[]? normalizedRelics = null;
		if (p.Board.Paid != p.Cell && entryRelics != null && entryRelics.Length > 0 && entryRelics.Any((byte r) => r != 0))
		{
			byte r0 = entryRelics.Length > 0 ? entryRelics[0] : (byte)0;
			byte r1 = entryRelics.Length > 1 ? entryRelics[1] : (byte)0;
			byte r2 = entryRelics.Length > 2 ? entryRelics[2] : (byte)0;
			consumeNames = ResolveRelicNames(r0, r1, r2);
			normalizedRelics = new byte[3] { r0, r1, r2 };
		}
		return new Battle(store.Admit(account, character, p.Board, p.Cell, flag, p.Prize.Relic, (Cn110ParadoxBattleStoreR26.Entry entry) => adventureR460?.Invoke(new Battle(entry, p.Prize, next, preset, normalizedRelics)), consumeNames), p.Prize, next, preset, normalizedRelics);
	}

	public bool Complete(Battle b, long now)
	{
		Cn110ParadoxBattleStoreR26.CompleteResult completeResult = CompleteWithDelivery(b, now, null);
		if ((uint)(completeResult - 1) <= 1u)
		{
			return true;
		}
		return false;
	}

	public Cn110ParadoxBattleStoreR26.CompleteResult CompleteWithDelivery(Battle b, long now, Cn110ParadoxBattleStoreR26.BagDelivery? bagDelivery)
	{
		if (store.HasSettlementReceipt(b.Entry))
		{
			return Cn110ParadoxBattleStoreR26.CompleteResult.Replayed;
		}
		MailAttachment reward = ((b.Prize.Item != 0) ? Attachment(b.Prize.Item, b.Prize.Count) : null);
		long huntReset = ((b.Prize.HuntCredit == 0) ? 0 : NextReset(DateTimeOffset.FromUnixTimeSeconds(now)).ToUnixTimeSeconds());
		return store.CompleteWithDelivery(b.Entry, reward, bagDelivery, b.Prize.Center, b.Prize.Side, b.Prize.Discovery, b.NextRegion, b.NextPreset, now, huntReset, b.Prize.Relic ? relics.Value[Random.Shared.Next(relics.Value.Length)] : null);
	}

	public bool HasSettlementReceipt(Cn110ParadoxBattleStoreR26.Entry entry)
	{
		return store.HasSettlementReceipt(entry);
	}

	private static MailAttachment Attachment(uint item, uint quantity)
	{
		byte[] array = new byte[212];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), item);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), quantity);
		return new MailAttachment(item, quantity, array, Array.Empty<byte>(), Array.Empty<byte>());
	}

	public string Abandon(long account, long character)
	{
		return store.Abandon(account, character);
	}

	public string Cleared(long account, long character, int area)
	{
		Cn110ParadoxBattleStoreR26.Board board = store.Snapshot(account, character);
		return string.Concat(" 通关[", string.Concat(from i in Enumerable.Range(0, 7)
			select ((board.Cleared & (1L << 7 * area + i)) == 0L) ? '-' : '*'), "]");
	}
}
