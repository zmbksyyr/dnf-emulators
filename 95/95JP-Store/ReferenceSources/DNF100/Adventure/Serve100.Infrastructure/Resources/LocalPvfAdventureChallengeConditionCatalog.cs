using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Serve100.Infrastructure.Resources;

internal sealed class LocalPvfAdventureChallengeConditionCatalog : ILocalAdventureChallengeConditionCatalog
{
	private const string IndexPath = "etc/adventurersystem/challengemission/challenge.lst";

	private const string Root = "etc/adventurersystem/challengemission/";

	private readonly CommerceResourceTexts _resources;

	private readonly object _gate = new object();

	private ImmutableArray<LocalChallengeCondition> _conditions;

	private ImmutableDictionary<ushort, LocalChallengeCondition> _byId = ImmutableDictionary<ushort, LocalChallengeCondition>.Empty;

	private bool _ready;

	public ImmutableArray<LocalChallengeCondition> Conditions
	{
		get
		{
			EnsureReady();
			return _conditions;
		}
	}

	public LocalPvfAdventureChallengeConditionCatalog(CommerceResourceTexts resources)
	{
		_resources = resources;
	}

	public LocalChallengeCondition? Find(ushort id)
	{
		EnsureReady();
		if (!_byId.TryGetValue(id, out LocalChallengeCondition value))
		{
			return null;
		}
		return value;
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
			ImmutableArray<LocalChallengeCondition>.Builder builder = ImmutableArray.CreateBuilder<LocalChallengeCondition>();
			foreach (var (id, text) in ParseIndex())
			{
				try
				{
					LocalChallengeCondition localChallengeCondition = ParseCondition(id, _resources.Text("etc/adventurersystem/challengemission/" + text));
					if ((object)localChallengeCondition != null)
					{
						builder.Add(localChallengeCondition);
					}
				}
				catch (IOException)
				{
				}
				catch (InvalidDataException)
				{
				}
			}
			_conditions = builder.ToImmutable();
			_byId = _conditions.ToImmutableDictionary((LocalChallengeCondition item) => item.Id);
			_ready = true;
		}
	}

	private IEnumerable<(ushort Id, string Path)> ParseIndex()
	{
		string[] array = _resources.Text("etc/adventurersystem/challengemission/challenge.lst").Replace("\r", "").Split('\n');
		for (int i = 0; i < array.Length; i++)
		{
			string text = array[i].Trim();
			if (text.Length == 0)
			{
				continue;
			}
			string[] array2 = text.Split(new char[3] { '\t', '\u0001', ' ' }, StringSplitOptions.RemoveEmptyEntries);
			if (array2.Length >= 2 && ushort.TryParse(array2[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) && result != 0)
			{
				string text2 = array2[1].Trim().Trim('`');
				if (text2.Length != 0)
				{
					yield return (Id: result, Path: text2);
				}
			}
		}
	}

	private static LocalChallengeCondition? ParseCondition(ushort id, string text)
	{
		string[] array = (from line in text.Replace("\r", "").Split('\n')
			select line.Trim() into line
			where line.Length > 0
			select line).ToArray();
		string text2 = string.Empty;
		int main = 0;
		int sub = 0;
		ImmutableArray<int>.Builder builder = ImmutableArray.CreateBuilder<int>();
		ImmutableArray<LocalChallengeReward>.Builder builder2 = ImmutableArray.CreateBuilder<LocalChallengeReward>();
		string text3 = null;
		string[] array2 = array;
		foreach (string text4 in array2)
		{
			if (text4[0] == '[')
			{
				int num2 = text4.IndexOf(']');
				if (num2 >= 0)
				{
					string text5 = text4.Substring(1, num2 - 1);
					text3 = (text5.StartsWith('/') ? null : text5);
				}
				continue;
			}
			switch (text3)
			{
			case "condition type":
				text2 = text4.Trim('`');
				break;
			case "main condition":
			{
				if (int.TryParse(text4, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result3))
				{
					main = result3;
				}
				break;
			}
			case "sub condition":
			{
				if (int.TryParse(text4, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result4))
				{
					sub = result4;
				}
				break;
			}
			case "multi condition":
			{
				string[] array4 = text4.Split(new char[3] { '\t', '\u0001', ' ' }, StringSplitOptions.RemoveEmptyEntries);
				for (int num4 = 0; num4 < array4.Length; num4++)
				{
					if (int.TryParse(array4[num4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result2) && result2 != 0)
					{
						builder.Add(result2);
					}
				}
				break;
			}
			case "reward data":
			{
				string[] array3 = text4.Split(new char[3] { '\t', '\u0001', ' ' }, StringSplitOptions.RemoveEmptyEntries);
				uint? num3 = null;
				string[] array4 = array3;
				foreach (string text6 in array4)
				{
					uint result;
					if (text6.StartsWith('`'))
					{
						num3 = null;
					}
					else if (uint.TryParse(text6, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
					{
						if (!num3.HasValue)
						{
							num3 = result;
							continue;
						}
						builder2.Add(new LocalChallengeReward(num3.Value, result));
						num3 = null;
					}
				}
				break;
			}
			}
			if ((!(text3 == "multi condition") && !(text3 == "reward data")) || 1 == 0)
			{
				text3 = null;
			}
		}
		if (text2.Length == 0)
		{
			return null;
		}
		return new LocalChallengeCondition(id, text2, main, sub, builder.ToImmutable(), builder2.ToImmutable());
	}
}
