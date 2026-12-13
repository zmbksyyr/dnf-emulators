using System;

using System.Collections.Generic;

using System.Collections.ObjectModel;

using System.Linq;

using System.Runtime.CompilerServices;

using System.Text.RegularExpressions;



namespace PvfLib;



public sealed class LicenseDungeonInfoFile : PvfModelBase

{

	private static readonly Regex IntegerTokenRegex = new Regex("-?\\d+", RegexOptions.Compiled);



	private static readonly Regex TokenRegex = new Regex("`[^`]*`|\\S+", RegexOptions.Compiled);



	public IReadOnlyList<LicenseDungeonInfoRow> LicenseRows

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public IReadOnlyList<LicenseDungeonDailyOpenInfo> DailyOpenRules

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public IReadOnlyList<LicenseDungeonDifficultyInfo> DifficultyRules

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public IReadOnlyList<LicenseDungeonAppearRateInfo> GroupAppearRates

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public IReadOnlyList<int> GroupApplyLicenses

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public IReadOnlyList<LicenseDungeonRewardDefinition> RewardDefinitions

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public IReadOnlyList<LicenseDungeonDailyClearRewardInfo> DailyClearRewards

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public int DailyEnterCount

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public int GroupAppearCountPerMonth

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public bool IsValid

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public string InvalidReason

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public static LicenseDungeonInfoFile Parse(string content)

	{

		LicenseDungeonInfoFile licenseDungeonInfoFile = new LicenseDungeonInfoFile

		{

			Content = (content ?? string.Empty)

		};

		if (string.IsNullOrWhiteSpace(content))

		{

			licenseDungeonInfoFile.Root = new ScriptNode

			{

				Tag = "ROOT"

			};

			licenseDungeonInfoFile.InvalidReason = "license dungeon info is empty";

			return licenseDungeonInfoFile;

		}

		try

		{

			licenseDungeonInfoFile.Root = new ScriptParser().Parse(content);

			licenseDungeonInfoFile.A();

			licenseDungeonInfoFile.IsValid = true;

		}

		catch (Exception ex)

		{

			licenseDungeonInfoFile.InvalidReason = ex.Message;

		}

		return licenseDungeonInfoFile;

	}



	private void A()

	{

		List<int> list = A(Root.GetChild("dungeon license info"));

		if (list.Count == 0 || list.Count % 5 != 0)

		{

			throw new InvalidOperationException("dungeon license info must be a non-empty five-field table");

		}

		List<LicenseDungeonInfoRow> list2 = new List<LicenseDungeonInfoRow>();

		HashSet<int> hashSet = new HashSet<int>();

		for (int i = 0; i < list.Count; i += 5)

		{

			LicenseDungeonInfoRow licenseDungeonInfoRow = new LicenseDungeonInfoRow

			{

				GroupId = list[i],

				DungeonId = list[i + 1],

				LicenseLevel = list[i + 2],

				Field4 = list[i + 3],

				Field5 = list[i + 4]

			};

			if (licenseDungeonInfoRow.GroupId <= 0 || licenseDungeonInfoRow.DungeonId <= 0 || licenseDungeonInfoRow.LicenseLevel <= 0 || !hashSet.Add(licenseDungeonInfoRow.DungeonId))

			{

				DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(51, 1);

				defaultInterpolatedStringHandler.AppendLiteral("invalid or duplicate license dungeon row at offset ");

				defaultInterpolatedStringHandler.AppendFormatted(i);

				throw new InvalidOperationException(defaultInterpolatedStringHandler.ToStringAndClear());

			}

			list2.Add(licenseDungeonInfoRow);

		}

		List<LicenseDungeonDailyOpenInfo> list3 = new List<LicenseDungeonDailyOpenInfo>();

		HashSet<int> hashSet2 = new HashSet<int>();

		foreach (ScriptNode child2 in Root.GetChildren("daily open dungeon"))

		{

			List<int> list4 = A(child2.GetChild("day"));

			List<int> list5 = A(child2.GetChild("dungeon"));

			if (list4.Count != 1 || list4[0] < 0 || list4[0] > 6 || !hashSet2.Add(list4[0]) || list5.Count == 0 || list5.Any((int P_0) => P_0 <= 0))

			{

				throw new InvalidOperationException("daily open dungeon contains an invalid day or dungeon list");

			}

			list3.Add(new LicenseDungeonDailyOpenInfo

			{

				DayIndex = list4[0],

				DungeonIds = new ReadOnlyCollection<int>(list5)

			});

		}

		if (list3.Count != 7)

		{

			throw new InvalidOperationException("daily open dungeon must define day indexes 0 through 6");

		}

		DailyEnterCount = A("daily enter count", Root.GetChild("daily enter count"));

		GroupAppearCountPerMonth = A("groop appear count on month", Root.GetChild("groop appear count on month"));

		List<string> list6 = a(Root.GetChild("dungeon difficulty by license"));

		if (list6.Count == 0 || list6.Count % 2 != 0)

		{

			throw new InvalidOperationException("dungeon difficulty by license must contain level/name pairs");

		}

		List<LicenseDungeonDifficultyInfo> list7 = new List<LicenseDungeonDifficultyInfo>();

		HashSet<int> hashSet3 = new HashSet<int>();

		for (int num = 0; num < list6.Count; num += 2)

		{

			if (!int.TryParse(list6[num], out var result) || result <= 0 || !hashSet3.Add(result))

			{

				throw new InvalidOperationException("dungeon difficulty by license contains an invalid level");

			}

			string text = PvfModelBase.StripBacktick(list6[num + 1]).Trim();

			if (string.IsNullOrWhiteSpace(text))

			{

				throw new InvalidOperationException("dungeon difficulty by license contains an empty name");

			}

			list7.Add(new LicenseDungeonDifficultyInfo

			{

				LicenseLevel = result,

				DifficultyName = text

			});

		}

		List<int> list8 = A(Root.GetChild("groop appear rate by enter count"));

		if (list8.Count == 0 || list8.Count % 2 != 0)

		{

			throw new InvalidOperationException("groop appear rate must contain entry/rate pairs");

		}

		List<LicenseDungeonAppearRateInfo> list9 = new List<LicenseDungeonAppearRateInfo>();

		int num2 = 0;

		for (int num3 = 0; num3 < list8.Count; num3 += 2)

		{

			int num4 = list8[num3];

			int num5 = list8[num3 + 1];

			if (num4 <= num2 || num5 < 0 || num5 > 10000)

			{

				throw new InvalidOperationException("groop appear rate is not strictly ordered or exceeds 10000");

			}

			list9.Add(new LicenseDungeonAppearRateInfo

			{

				EntryCount = num4,

				RatePerTenThousand = num5

			});

			num2 = num4;

		}

		List<int> list10 = A(Root.GetChild("groop apply licence"));

		if (list10.Count == 0 || list10.Any((int P_0) => P_0 <= 0) || list10.Distinct().Count() != list10.Count)

		{

			throw new InvalidOperationException("groop apply licence is empty or invalid");

		}

		ScriptNode child = Root.GetChild("license dungeon reward info");

		if (child == null)

		{

			throw new InvalidOperationException("license dungeon reward info is missing");

		}

		List<LicenseDungeonRewardDefinition> list11 = new List<LicenseDungeonRewardDefinition>();

		HashSet<int> hashSet4 = new HashSet<int>();

		foreach (ScriptNode child3 in child.GetChildren("license"))

		{

			List<int> list12 = A(child3);

			if (list12.Count != 1 || list12[0] <= 0 || !hashSet4.Add(list12[0]))

			{

				throw new InvalidOperationException("license dungeon reward contains an invalid or duplicate license");

			}

			List<int> list13 = A(child3.GetChild("dungeon clear reward"));

			if (list13.Count == 0 || list13.Count % 2 != 0)

			{

				throw new InvalidOperationException("license dungeon clear reward must contain item/count pairs");

			}

			List<LicenseDungeonRewardItem> list14 = new List<LicenseDungeonRewardItem>();

			for (int num6 = 0; num6 < list13.Count; num6 += 2)

			{

				if (list13[num6] <= 0 || list13[num6 + 1] <= 0)

				{

					throw new InvalidOperationException("license dungeon clear reward contains invalid item/count");

				}

				list14.Add(new LicenseDungeonRewardItem

				{

					ItemId = list13[num6],

					Count = list13[num6 + 1]

				});

			}

			List<int> list15 = A(child3.GetChild("groop drop item info"));

			if (list15.Count % 2 != 0)

			{

				throw new InvalidOperationException("license dungeon group drop must contain item/weight pairs");

			}

			List<LicenseDungeonWeightedDropItem> list16 = new List<LicenseDungeonWeightedDropItem>();

			for (int num7 = 0; num7 < list15.Count; num7 += 2)

			{

				if (list15[num7] <= 0 || list15[num7 + 1] <= 0)

				{

					throw new InvalidOperationException("license dungeon group drop contains invalid item/weight");

				}

				list16.Add(new LicenseDungeonWeightedDropItem

				{

					ItemId = list15[num7],

					Weight = list15[num7 + 1]

				});

			}

			list11.Add(new LicenseDungeonRewardDefinition

			{

				LicenseLevel = list12[0],

				DungeonClearRewards = new ReadOnlyCollection<LicenseDungeonRewardItem>(list14),

				GroupDropItems = new ReadOnlyCollection<LicenseDungeonWeightedDropItem>(list16)

			});

		}

		if (list11.Count == 0)

		{

			throw new InvalidOperationException("license dungeon reward info has no license definitions");

		}

		List<int> list17 = A(child.GetChild("daily clear reward"));

		if (list17.Count == 0 || list17.Count % 3 != 0)

		{

			throw new InvalidOperationException("daily clear reward must contain dungeon/item/count triples");

		}

		List<LicenseDungeonDailyClearRewardInfo> list18 = new List<LicenseDungeonDailyClearRewardInfo>();

		for (int num8 = 0; num8 < list17.Count; num8 += 3)

		{

			if (list17[num8] <= 0 || list17[num8 + 1] <= 0 || list17[num8 + 2] <= 0)

			{

				throw new InvalidOperationException("daily clear reward contains invalid dungeon/item/count");

			}

			list18.Add(new LicenseDungeonDailyClearRewardInfo

			{

				DungeonId = list17[num8],

				ItemId = list17[num8 + 1],

				Count = list17[num8 + 2]

			});

		}

		LicenseRows = new ReadOnlyCollection<LicenseDungeonInfoRow>(list2);

		DailyOpenRules = new ReadOnlyCollection<LicenseDungeonDailyOpenInfo>(list3);

		DifficultyRules = new ReadOnlyCollection<LicenseDungeonDifficultyInfo>(list7);

		GroupAppearRates = new ReadOnlyCollection<LicenseDungeonAppearRateInfo>(list9);

		GroupApplyLicenses = new ReadOnlyCollection<int>(list10);

		RewardDefinitions = new ReadOnlyCollection<LicenseDungeonRewardDefinition>(list11);

		DailyClearRewards = new ReadOnlyCollection<LicenseDungeonDailyClearRewardInfo>(list18);

	}



	private int A(string P_0, ScriptNode P_1)

	{

		List<int> list = A(P_1);

		if (list.Count != 1 || list[0] <= 0)

		{

			throw new InvalidOperationException(P_0 + " must be one positive integer");

		}

		return list[0];

	}



	private List<int> A(ScriptNode P_0)

	{

		List<int> list = new List<int>();

		if (P_0 == null)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			foreach (Match item in IntegerTokenRegex.Matches(dataItem.GetContent(Content)))

			{

				if (int.TryParse(item.Value, out var result))

				{

					list.Add(result);

				}

			}

		}

		return list;

	}



	private List<string> a(ScriptNode P_0)

	{

		List<string> list = new List<string>();

		if (P_0 == null)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			foreach (Match item in TokenRegex.Matches(dataItem.GetContent(Content)))

			{

				list.Add(item.Value);

			}

		}

		return list;

	}



	public LicenseDungeonInfoFile()

	{

		LicenseRows = Array.Empty<LicenseDungeonInfoRow>();

		DailyOpenRules = Array.Empty<LicenseDungeonDailyOpenInfo>();

		DifficultyRules = Array.Empty<LicenseDungeonDifficultyInfo>();

		GroupAppearRates = Array.Empty<LicenseDungeonAppearRateInfo>();

		GroupApplyLicenses = Array.Empty<int>();

		RewardDefinitions = Array.Empty<LicenseDungeonRewardDefinition>();

		DailyClearRewards = Array.Empty<LicenseDungeonDailyClearRewardInfo>();

		InvalidReason = string.Empty;

	}

}

