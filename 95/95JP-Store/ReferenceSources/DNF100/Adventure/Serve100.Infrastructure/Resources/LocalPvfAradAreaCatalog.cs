using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;

namespace Serve100.Infrastructure.Resources;

internal sealed class LocalPvfAradAreaCatalog(CommerceResourceTexts resources) : ILocalAradAreaCatalog
{
	private const string Path = "etc/adventurersystem/adventurerexpeditionsystem.etc";

	private ImmutableArray<LocalAradArea>? _areas;

	public ImmutableArray<LocalAradArea> Areas
	{
		get
		{
			ImmutableArray<LocalAradArea> valueOrDefault = _areas.GetValueOrDefault();
			if (!_areas.HasValue)
			{
				valueOrDefault = Parse();
				_areas = valueOrDefault;
				return valueOrDefault;
			}
			return valueOrDefault;
		}
	}

	private ImmutableArray<LocalAradArea> Parse()
	{
		string text = resources.Text("etc/adventurersystem/adventurerexpeditionsystem.etc").Replace("\r", "");
		ImmutableArray<LocalAradArea>.Builder builder = ImmutableArray.CreateBuilder<LocalAradArea>();
		int num = 0;
		ushort requiredLevel = 0;
		byte type = 0;
		byte rewardConditionBlind = 0;
		ImmutableArray<string>.Builder builder2 = ImmutableArray.CreateBuilder<string>();
		ImmutableArray<LocalAradRewardTier>.Builder builder3 = ImmutableArray.CreateBuilder<LocalAradRewardTier>();
		bool flag = false;
		string text2 = null;
		string[] array = text.Split('\n');
		for (int i = 0; i < array.Length; i++)
		{
			string text3 = array[i].Trim();
			if (text3.Length == 0)
			{
				continue;
			}
			if (text3.Equals("[area]", StringComparison.Ordinal))
			{
				flag = true;
				num = 0;
				requiredLevel = 0;
				type = 0;
				rewardConditionBlind = 0;
				text2 = null;
				builder2.Clear();
				builder3.Clear();
			}
			else if (text3.Equals("[/area]", StringComparison.Ordinal))
			{
				if (flag && num > 0)
				{
					builder.Add(new LocalAradArea((byte)num, type, requiredLevel, builder2.ToImmutable(), builder3.ToImmutable(), rewardConditionBlind));
				}
				flag = false;
				text2 = null;
			}
			else
			{
				if (!flag)
				{
					continue;
				}
				if (text3[0] == '[')
				{
					int num2 = text3.IndexOf(']');
					if (num2 >= 0)
					{
						string text4 = text3.Substring(1, num2 - 1);
						text2 = (text4.StartsWith('/') ? null : text4);
					}
				}
				else
				{
					if (text2 == null)
					{
						continue;
					}
					string[] array2 = text3.Split(new char[3] { '\t', '\u0001', ' ' }, StringSplitOptions.RemoveEmptyEntries);
					switch (text2)
					{
					case "index":
					{
						if (array2.Length != 0 && byte.TryParse(array2[0].Trim(), out var result3))
						{
							num = result3;
						}
						break;
					}
					case "type":
					{
						if (array2.Length != 0 && byte.TryParse(array2[0].Trim(), out var result6))
						{
							type = result6;
						}
						break;
					}
					case "required level":
					{
						if (array2.Length != 0 && ushort.TryParse(array2[0].Trim(), out var result4))
						{
							requiredLevel = result4;
						}
						break;
					}
					case "reward condition blind":
					{
						if (array2.Length != 0 && byte.TryParse(array2[0].Trim(), out var result5))
						{
							rewardConditionBlind = result5;
						}
						break;
					}
					case "designated attribute":
					{
						string text5 = text3.Trim().Trim('`').Trim()
							.Trim(new char[2] { '[', ']' });
						if (text5.Length > 0)
						{
							builder2.Add(text5);
						}
						break;
					}
					case "reward info":
					{
						for (int j = 0; j + 1 < array2.Length; j += 2)
						{
							if (uint.TryParse(array2[j].Trim(), out var result) && result != 0 && double.TryParse(array2[j + 1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result2) && !(result2 <= 0.0))
							{
								builder3.Add(new LocalAradRewardTier(checked(result * 3600), result2));
							}
						}
						break;
					}
					}
					text2 = null;
				}
			}
		}
		if (builder.Count == 0)
		{
			throw new InvalidDataException("Arad expedition area table is empty: etc/adventurersystem/adventurerexpeditionsystem.etc");
		}
		return builder.ToImmutable();
	}
}
