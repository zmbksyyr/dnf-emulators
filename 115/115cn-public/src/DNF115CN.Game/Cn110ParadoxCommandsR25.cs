using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Persistence;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ParadoxCommandsR25(Cn110ParadoxStoreR25 store, Lazy<Cn110ParadoxBoardR25> boards, TimeSpan utcOffset, TimeProvider clock)
{
	public sealed record Command(char Action, int Area = 0, int Cell = 0);

	public sealed record Discovery(bool Accepted, int Area, int Cell, string Notice);

	public const string UnavailableNotice = "悖论迷宫数据暂不可用。";

	public Func<bool>? FreeEntryMaterials { get; init; }

	public Func<long, (int DiscoveryBonus, int SideBonus)>? MercenaryTicketBonuses { get; set; }

	public static Command? Parse(byte[] title)
	{
		int num = title.Length;
		bool flag = ((num < 4 || num > 18) ? true : false);
		if (flag || !((ReadOnlySpan<byte>)title.AsSpan(0, 4)).SequenceEqual("#pdx"u8))
		{
			return null;
		}
		string text = Encoding.ASCII.GetString(title);
		if (text == "#pdx relic")
		{
			return new Command('v', -1);
		}
		flag = text.Length > 7 && text[4] == ' ';
		if (flag)
		{
			char c = text[5];
			bool flag2 = ((c == 'd' || c == 'k') ? true : false);
			flag = flag2;
		}
		if (flag && text[6] == ' ' && int.TryParse(text.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result > 0)
		{
			return new Command(text[5], result);
		}
		switch (text)
		{
		case "#pdx":
			return new Command('v');
		case "#pdx h":
			return new Command('h');
		case "#pdx q":
			return new Command('q');
		case "#pdx x":
			return new Command('x');
		case "#pdx go":
			return new Command('g');
		default:
		{
			num = text.Length;
			flag = ((num == 8 || num == 10) ? true : false);
			bool flag2 = !flag || text[4] != ' ' || text[6] != ' ';
			if (!flag2)
			{
				char c = text[7];
				bool flag3 = ((c < '1' || c > '5') ? true : false);
				flag2 = flag3;
			}
			if (flag2)
			{
				return null;
			}
			int area = text[7] - 49;
			flag2 = text.Length == 8;
			if (flag2)
			{
				switch (text[5])
				{
				case 'a':
				case 'b':
				case 'c':
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				flag2 = flag;
			}
			if (flag2)
			{
				return new Command(text[5], area);
			}
			flag2 = text.Length == 10;
			if (flag2)
			{
				char c = text[5];
				flag = ((c == 'e' || c == 'r' || c == 's') ? true : false);
				flag2 = flag;
			}
			if (flag2 && text[8] == ' ')
			{
				char c = text[9];
				if (c >= '0' && c <= '6')
				{
					return new Command(text[5], area, text[9] - 48);
				}
			}
			return null;
		}
		}
	}

	public string Execute(long account, long character, Command command)
	{
		try
		{
			char action = command.Action;
			bool flag = ((action == 'd' || action == 'k') ? true : false);
			if (flag || (command.Action == 'v' && command.Area == -1))
			{
				return store.Relic(account, character, command.Action, command.Area);
			}
			if (command.Action == 's')
			{
				return Discover(account, character, null, command.Area, command.Cell).Notice;
			}
			Cn110ParadoxBoardR25 catalog = boards.Value;
			string day = (clock.GetUtcNow().ToOffset(utcOffset) - TimeSpan.FromHours(6)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
			var (targetDiscoveryBonus, targetSideBonus) = MercenaryTicketBonuses?.Invoke(account) ?? (0, 0);
			return store.ApplyWithMercenaryBonus(account, character, (MercenaryTicketBonuses != null) ? day : null, targetDiscoveryBonus, targetSideBonus, (Cn110ParadoxStateR25? prior, (int DiscoveryDelta, int SideDelta) bonusDelta) =>
			{
				Cn110ParadoxStateR25 s = prior ?? new Cn110ParadoxStateR25(0, Random.Shared.Next(catalog.PresetCount(0)), "", 0, 0, 0, Enumerable.Range(0, 5).Sum((int a) => 1L << 7 * a + 3), 0, -1);
				if (s.Preset < 0 || s.Preset >= catalog.PresetCount(s.Region))
				{
					throw new InvalidDataException("Saved board no longer matches resources");
				}
				string value;
				checked
				{
					if (string.CompareOrdinal(day, s.DayKey) > 0)
					{
						s = s with
						{
							DayKey = day,
							CenterTickets = s.CenterTickets + catalog.MainTickets,
							SideTickets = s.SideTickets + catalog.SideTickets,
							DiscoveryTickets = s.DiscoveryTickets + catalog.DiscoveryTickets
						};
					}
					if (bonusDelta.DiscoveryDelta > 0 || bonusDelta.SideDelta > 0)
					{
						s = s with
						{
							SideTickets = s.SideTickets + bonusDelta.SideDelta,
							DiscoveryTickets = s.DiscoveryTickets + bonusDelta.DiscoveryDelta
						};
					}
					value = "";
				}
				switch (command.Action)
				{
				case 'a':
					s = s with
					{
						Area = command.Area
					};
					break;
				case 'b':
					s = s with
					{
						Bookmark = command.Area
					};
					value = $"书签已存到{command.Area + 1}区。";
					break;
				case 'g':
					if (s.Bookmark >= 0)
					{
						s = s with
						{
							Area = s.Bookmark
						};
					}
					else
					{
						value = "还没有书签。";
					}
					break;
				}
				string value2 = new string(Enumerable.Range(0, 7).Select((int i) =>
				{
					char result = (((s.Visible & (1L << 7 * s.Area + i)) != 0L) ? ((i != 3) ? '+' : 'C') : '?');
					return result;
				}).ToArray());
				return (State: s, Notice: $"{value}迷宫{s.Area + 1}区 0至6格 [{value2}] 中心券{s.CenterTickets} 支线券{s.SideTickets} 调查券{s.DiscoveryTickets}");
			});
		}
		catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is InvalidOperationException || ex is IndexOutOfRangeException || ex is PvfFormatException || ex is ArgumentException || ex is FormatException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			return "悖论迷宫数据暂不可用。";
		}
	}

	public Discovery Discover(long account, long character, int? expectedRegion, int area, int cell)
	{
		Discovery result = new Discovery(Accepted: false, area, cell, "悖论迷宫数据暂不可用。");
		try
		{
			Cn110ParadoxBoardR25 catalog = boards.Value;
			string day = (clock.GetUtcNow().ToOffset(utcOffset) - TimeSpan.FromHours(6)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
			(int DiscoveryBonus, int SideBonus) valueTuple = MercenaryTicketBonuses?.Invoke(account) ?? (0, 0);
			int item = valueTuple.DiscoveryBonus;
			int item2 = valueTuple.SideBonus;
			string notice = store.ApplyWithMercenaryBonus(account, character, (MercenaryTicketBonuses != null) ? day : null, item, item2, (Cn110ParadoxStateR25? prior, (int DiscoveryDelta, int SideDelta) bonusDelta) =>
			{
				Cn110ParadoxStateR25 s = prior ?? new Cn110ParadoxStateR25(0, Random.Shared.Next(catalog.PresetCount(0)), "", 0, 0, 0, Enumerable.Range(0, 5).Sum((int a) => 1L << 7 * a + 3), 0, -1);
				if (s.Preset < 0 || s.Preset >= catalog.PresetCount(s.Region))
				{
					throw new InvalidDataException("Saved board no longer matches resources");
				}
				bool flag;
				checked
				{
					if (string.CompareOrdinal(day, s.DayKey) > 0)
					{
						s = s with
						{
							DayKey = day,
							CenterTickets = s.CenterTickets + catalog.MainTickets,
							SideTickets = s.SideTickets + catalog.SideTickets,
							DiscoveryTickets = s.DiscoveryTickets + catalog.DiscoveryTickets
						};
					}
					if (bonusDelta.DiscoveryDelta > 0 || bonusDelta.SideDelta > 0)
					{
						s = s with
						{
							SideTickets = s.SideTickets + bonusDelta.SideDelta,
							DiscoveryTickets = s.DiscoveryTickets + bonusDelta.DiscoveryDelta
						};
					}
					flag = false;
				}
				string text;
				if (expectedRegion.HasValue && expectedRegion.Value != s.Region)
				{
					text = "迷宫区域已更新，请重新打开地图。";
				}
				else
				{
					bool flag2 = ((area < 0 || area >= 5) ? true : false);
					bool flag3 = flag2;
					if (!flag3)
					{
						bool flag4 = ((cell < 0 || cell >= 7) ? true : false);
						flag3 = flag4;
					}
					if (flag3)
					{
						text = "调查位置无效。";
					}
					else
					{
						long num = 1L << 7 * area + cell;
						_ = s.Visible;
						_ = area;
						bool flag5 = FreeEntryMaterials?.Invoke() ?? false;
						if ((s.Visible & num) != 0L)
						{
							flag = true;
							text = $"已揭示{area + 1}区{cell}格。";
						}
						else if (s.DiscoveryTickets <= 0 && !flag5)
						{
							text = "调查券不足。";
						}
						else if (cell == 3)
						{
							text = "中心节点无需调查。";
						}
						else
						{
							flag = true;
							s = s with
							{
								Visible = (s.Visible | num),
								Area = area,
								DiscoveryTickets = s.DiscoveryTickets - ((!flag5) ? 1 : 0)
							};
							text = $"揭示{area + 1}区{cell}格。";
						}
						if (flag)
						{
							(string, string) tuple = catalog.Cell(s.Region, s.Preset, area, cell);
							string text2 = tuple.Item1 + "/" + tuple.Item2;
							text += ((text2.Length <= 48) ? (text2 + " ") : (tuple.Item1 + " "));
						}
					}
				}
				string value = new string(Enumerable.Range(0, 7).Select((int i) =>
				{
					char result2 = (((s.Visible & (1L << 7 * s.Area + i)) != 0L) ? ((i != 3) ? '+' : 'C') : '?');
					return result2;
				}).ToArray());
				string text3 = $"{text}迷宫{s.Area + 1}区 0至6格 [{value}] 中心券{s.CenterTickets} 支线券{s.SideTickets} 调查券{s.DiscoveryTickets}";
				result = new Discovery(flag, area, cell, text3);
				return (State: s, Notice: text3);
			});
			return result with
			{
				Notice = notice
			};
		}
		catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is InvalidOperationException || ex is IndexOutOfRangeException || ex is PvfFormatException || ex is ArgumentException || ex is FormatException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			return result;
		}
	}
}
