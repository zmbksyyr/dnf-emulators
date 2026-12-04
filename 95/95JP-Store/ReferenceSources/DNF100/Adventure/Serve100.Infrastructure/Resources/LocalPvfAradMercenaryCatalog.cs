using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;

namespace Serve100.Infrastructure.Resources;

internal sealed class LocalPvfAradMercenaryCatalog : ILocalAradMercenaryCatalog
{
	private const string Path = "aradadventure/aradadvinfo.evt";

	private readonly CommerceResourceTexts _resources;

	private readonly object _gate = new object();

	private ImmutableArray<int> _weights = ImmutableArray.Create(1);

	private ImmutableArray<int> _duplicates = ImmutableArray.Create(0, 0, 0, 0);

	private ImmutableDictionary<string, LocalAradPick> _picks = ImmutableDictionary<string, LocalAradPick>.Empty;

	private int _weeklyGold = 1;

	private uint _dailyTokenItem;

	private int _dailyTokenCount;

	private ImmutableArray<int> _levelRewards = ImmutableArray<int>.Empty;

	private ImmutableArray<int> _antievil = ImmutableArray.Create(0, 0, 0, 0);

	private int _levelAntievil;

	private ImmutableDictionary<string, ImmutableArray<uint>> _pickItems = ImmutableDictionary<string, ImmutableArray<uint>>.Empty;

	private bool _ready;

	public ImmutableArray<int> GradeWeights
	{
		get
		{
			EnsureReady();
			return _weights;
		}
	}

	public ImmutableArray<int> DuplicateCapsules
	{
		get
		{
			EnsureReady();
			return _duplicates;
		}
	}

	public ImmutableDictionary<string, LocalAradPick> Picks
	{
		get
		{
			EnsureReady();
			return _picks;
		}
	}

	public int WeeklyGoldPicks
	{
		get
		{
			EnsureReady();
			return _weeklyGold;
		}
	}

	public uint DailyTokenItem
	{
		get
		{
			EnsureReady();
			return _dailyTokenItem;
		}
	}

	public int DailyTokenCount
	{
		get
		{
			EnsureReady();
			// PVF [adventure token reward]/[connect] 正常是 100；
			// 万一解析没命中（老版本 PVF 段名不同），退回 100，避免"领取奖励是 0"。
			return _dailyTokenCount > 0 ? _dailyTokenCount : 100;
		}
	}

	public ImmutableArray<int> LevelRewards
	{
		get
		{
			EnsureReady();
			return _levelRewards;
		}
	}

	public ImmutableArray<int> Antievil
	{
		get
		{
			EnsureReady();
			return _antievil;
		}
	}

	public int LevelAntievil
	{
		get
		{
			EnsureReady();
			return _levelAntievil;
		}
	}

	public ImmutableDictionary<string, ImmutableArray<uint>> PickItems
	{
		get
		{
			EnsureReady();
			return _pickItems;
		}
	}

	public LocalPvfAradMercenaryCatalog(CommerceResourceTexts resources)
	{
		_resources = resources;
	}

	public byte RollGrade(Random random)
	{
		EnsureReady();
		int num = _weights.Sum();
		if (num <= 0)
		{
			return 1;
		}
		int num2 = random.Next(num);
		int num3 = 0;
		for (int i = 0; i < _weights.Length; i++)
		{
			num3 += _weights[i];
			if (num2 < num3)
			{
				return (byte)i;
			}
		}
		return (byte)Math.Max(0, _weights.Length - 1);
	}

	private void EnsureReady()
	{
		if (_ready)
		{
			return;
		}
		lock (_gate)
		{
			if (_ready)
			{
				return;
			}
			string[] array = Split(_resources.Text("aradadventure/aradadvinfo.evt"));
			string text = null;
			string[] array2 = array;
			foreach (string text2 in array2)
			{
				if (text2[0] == '[')
				{
					int num = text2.IndexOf(']');
					if (num >= 0)
					{
						string text3 = text2.Substring(1, num - 1);
						text = ((!text3.StartsWith('/')) ? (text3 switch
						{
							"grade rate" => "grade rate", 
							"pick info" => "pick info", 
							"duplicate to grow capsule" => "duplicate to grow capsule", 
							"level reward item index" => "level reward item index", 
							"connect" => "connect", 
							"level reward" => "level reward", 
							"antievil" => "antievil", 
							"level antievil" => "level antievil", 
							"pick item" => "pick item", 
							"weekly gold pick count" => "weekly gold pick count", 
							_ => null, 
						}) : null);
					}
				}
				else
				{
					if (text == null)
					{
						continue;
					}
					List<int> list = Numbers(text2);
					switch (text)
					{
					case "level reward item index":
						if (list.Count > 0 && list[0] > 0)
						{
							_dailyTokenItem = (uint)list[0];
						}
						text = null;
						break;
					case "pick item":
					{
						Dictionary<string, List<uint>> dictionary = new Dictionary<string, List<uint>>(StringComparer.Ordinal);
						string[] array4 = (from token in text2.Split(new char[3] { '\t', '\u0001', ' ' }, StringSplitOptions.RemoveEmptyEntries)
							select token.Trim()).ToArray();
						for (int num3 = 0; num3 + 1 < array4.Length; num3 += 3)
						{
							string text5 = array4[num3].Trim('`');
							if (text5.Length != 0 && uint.TryParse(array4[num3 + 1], out var result3) && result3 != 0)
							{
								if (!dictionary.TryGetValue(text5, out var value))
								{
									value = (dictionary[text5] = new List<uint>());
								}
								if (!value.Contains(result3))
								{
									value.Add(result3);
								}
							}
						}
						if (dictionary.Count > 0)
						{
							_pickItems = dictionary.ToImmutableDictionary((KeyValuePair<string, List<uint>> pair) => pair.Key, (KeyValuePair<string, List<uint>> pair) => pair.Value.ToImmutableArray());
						}
						text = null;
						break;
					}
					case "antievil":
						if (list.Count >= 4)
						{
							_antievil = list.ToImmutableArray();
						}
						text = null;
						break;
					case "level antievil":
						if (list.Count > 0)
						{
							_levelAntievil = list[0];
						}
						text = null;
						break;
					case "level reward":
						if (list.Count >= 6)
						{
							_levelRewards = list.ToImmutableArray();
						}
						text = null;
						break;
					case "connect":
						if (list.Count > 0)
						{
							_dailyTokenCount = list[0];
						}
						text = null;
						break;
					case "duplicate to grow capsule":
						if (list.Count > 0)
						{
							_duplicates = list.ToImmutableArray();
						}
						text = null;
						break;
					case "grade rate":
						if (list.Count > 0)
						{
							_weights = list.ToImmutableArray();
						}
						text = null;
						break;
					case "weekly gold pick count":
						if (list.Count > 0)
						{
							_weeklyGold = list[0];
						}
						text = null;
						break;
					case "pick info":
					{
						ImmutableDictionary<string, LocalAradPick>.Builder builder = ImmutableDictionary.CreateBuilder<string, LocalAradPick>();
						string[] array3 = (from token in text2.Split(new char[3] { '\t', '\u0001', ' ' }, StringSplitOptions.RemoveEmptyEntries)
							select token.Trim()).ToArray();
						for (int num2 = 0; num2 + 2 < array3.Length; num2 += 3)
						{
							string text4 = array3[num2].Trim('`');
							if (text4.Length != 0 && int.TryParse(array3[num2 + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) && int.TryParse(array3[num2 + 2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result2) && result > 0 && result2 > 0)
							{
								builder[text4] = new LocalAradPick(text4, result, result2);
							}
						}
						if (builder.Count > 0)
						{
							_picks = builder.ToImmutable();
						}
						break;
					}
					}
				}
			}
			if (_weights.Length == 0)
			{
				_weights = ImmutableArray.Create(1);
			}
			_ready = true;
		}
	}

	private static List<int> Numbers(string line)
	{
		List<int> list = new List<int>();
		string[] array = line.Split(new char[3] { '\t', '\u0001', ' ' }, StringSplitOptions.RemoveEmptyEntries);
		for (int i = 0; i < array.Length; i++)
		{
			if (int.TryParse(array[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
			{
				list.Add(result);
			}
		}
		return list;
	}

	private static string[] Split(string text)
	{
		return (from line in text.Replace("\r", "").Split('\n')
			select line.Trim() into line
			where line.Length > 0
			select line).ToArray();
	}
}
