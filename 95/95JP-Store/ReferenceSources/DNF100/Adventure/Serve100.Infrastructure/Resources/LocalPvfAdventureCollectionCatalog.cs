using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Serve100.Infrastructure.Resources;

internal sealed class LocalPvfAdventureCollectionCatalog : ILocalAdventureCollectionCatalog
{
	private const string Path = "etc/adventurersystem/adventurersystem2018.etc";

	private static readonly string[] JobLabels = new string[16]
	{
		"swordman", "fighter", "gunner", "mage", "priest", "at gunner", "thief", "at fighter", "at mage", "demonic swordman",
		"creator mage", "at swordman", "knight", "demonic lancer", "at priest", "gun blader"
	};

	private static readonly ImmutableDictionary<string, byte> LabelToJob = BuildLabelIndex();

	private readonly CommerceResourceTexts _resources;

	private readonly object _gate = new object();

	private ImmutableDictionary<byte, byte> _jobGroups = ImmutableDictionary<byte, byte>.Empty;

	private ImmutableDictionary<byte, ImmutableArray<(byte Job, byte Branch)>> _slots = ImmutableDictionary<byte, ImmutableArray<(byte, byte)>>.Empty;

	private bool _ready;

	public IReadOnlyDictionary<byte, byte> JobGroups
	{
		get
		{
			EnsureReady();
			return _jobGroups;
		}
	}

	public IReadOnlyDictionary<byte, ImmutableArray<(byte Job, byte Branch)>> Slots => _slots;

	public LocalPvfAdventureCollectionCatalog(CommerceResourceTexts resources)
	{
		_resources = resources;
	}

	public byte? GroupOf(byte job)
	{
		EnsureReady();
		if (!_jobGroups.TryGetValue(job, out var value))
		{
			return null;
		}
		return value;
	}

	public bool IsKnownKey(byte job, byte branch)
	{
		EnsureReady();
		return _slots.Values.Any((ImmutableArray<(byte Job, byte Branch)> list) => list.Any(((byte Job, byte Branch) slot) => slot.Job == job && slot.Branch == branch));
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
			Dictionary<byte, List<(byte, byte)>> dictionary = new Dictionary<byte, List<(byte, byte)>>();
			ImmutableDictionary<byte, byte> immutableDictionary = Parse(_resources.Text("etc/adventurersystem/adventurersystem2018.etc"), dictionary);
			if (immutableDictionary.Count == 0)
			{
				throw new InvalidDataException("Adventure collection groups are missing");
			}
			_jobGroups = immutableDictionary;
			_slots = dictionary.ToImmutableDictionary((KeyValuePair<byte, List<(byte Job, byte Branch)>> pair) => pair.Key, (KeyValuePair<byte, List<(byte Job, byte Branch)>> pair) => (from slot in pair.Value.Distinct()
				orderby slot.Job, slot.Branch
				select slot).ToImmutableArray());
			_ready = true;
		}
	}

	private static ImmutableDictionary<string, byte> BuildLabelIndex()
	{
		ImmutableDictionary<string, byte>.Builder builder = ImmutableDictionary.CreateBuilder<string, byte>(StringComparer.Ordinal);
		for (int i = 0; i < JobLabels.Length; i++)
		{
			builder[JobLabels[i]] = (byte)i;
		}
		return builder.ToImmutable();
	}

	private static ImmutableDictionary<byte, byte> Parse(string text, Dictionary<byte, List<(byte Job, byte Branch)>> slots)
	{
		ImmutableDictionary<byte, byte>.Builder builder = ImmutableDictionary.CreateBuilder<byte, byte>();
		bool flag = false;
		bool flag2 = false;
		bool flag3 = false;
		bool flag4 = false;
		byte b = 0;
		string[] array = text.Replace("\r", "").Split('\n');
		for (int i = 0; i < array.Length; i++)
		{
			string text2 = array[i].Trim();
			if (text2.Length == 0)
			{
				continue;
			}
			if (text2 == "[expert list]")
			{
				flag = true;
			}
			else if (text2.StartsWith("[/expert list]", StringComparison.Ordinal))
			{
				flag = false;
				flag2 = false;
				flag3 = false;
				flag4 = false;
			}
			else
			{
				if (!flag)
				{
					continue;
				}
				if (text2 == "[group]")
				{
					flag2 = true;
					flag3 = true;
					flag4 = false;
				}
				else if (text2.StartsWith("[/group]", StringComparison.Ordinal))
				{
					flag2 = false;
					flag3 = false;
					flag4 = false;
				}
				else
				{
					if (!flag2)
					{
						continue;
					}
					if (flag3)
					{
						int j;
						for (j = 0; j < text2.Length && !char.IsWhiteSpace(text2[j]); j++)
						{
						}
						if (int.TryParse(text2.Substring(0, j), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
						{
							b = (byte)Math.Clamp(result, 0, 255);
							flag3 = false;
						}
					}
					else if (text2.StartsWith("[info]", StringComparison.Ordinal))
					{
						string text3 = ((text2.Length > 6) ? text2.Substring(6).Trim() : string.Empty);
						if (text3.Length > 0)
						{
							Add(builder, slots, b, text3);
						}
						else
						{
							flag4 = true;
						}
					}
					else if (flag4)
					{
						Add(builder, slots, b, text2);
						flag4 = false;
					}
				}
			}
		}
		return builder.ToImmutable();
	}

	private static void Add(ImmutableDictionary<byte, byte>.Builder builder, Dictionary<byte, List<(byte Job, byte Branch)>> slots, byte group, string line)
	{
		string text = FirstBackquoted(line);
		if (text.Length == 0)
		{
			int i;
			for (i = 0; i < line.Length && !char.IsWhiteSpace(line[i]); i++)
			{
			}
			text = line.Substring(0, i);
		}
		string key = text.Trim().Trim(new char[5] { '`', '[', ']', ' ', '"' }).Trim()
			.ToLowerInvariant();
		if (!LabelToJob.TryGetValue(key, out var value))
		{
			return;
		}
		byte? b = FirstInteger(line);
		switch (b)
		{
		case 1:
		case 2:
		case 3:
		case 4:
		case 5:
		{
			if (!slots.TryGetValue(group, out List<(byte, byte)> value2))
			{
				value2 = (slots[group] = new List<(byte, byte)>());
			}
			if (!value2.Contains((value, b.Value)))
			{
				value2.Add((value, b.Value));
			}
			break;
		}
		}
		if (!builder.ContainsKey(value))
		{
			builder.Add(value, group);
		}
	}

	private static byte? FirstInteger(string line)
	{
		int num = 0;
		StringBuilder stringBuilder = new StringBuilder(line.Length);
		while (num < line.Length)
		{
			if (line[num] == '`')
			{
				int num2 = line.IndexOf('`', num + 1);
				if (num2 < 0)
				{
					break;
				}
				stringBuilder.Append(' ');
				num = num2 + 1;
			}
			else
			{
				stringBuilder.Append(line[num]);
				num++;
			}
		}
		string[] array = stringBuilder.ToString().Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
		for (int i = 0; i < array.Length; i++)
		{
			if (byte.TryParse(array[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
			{
				return result;
			}
		}
		return null;
	}

	private static string FirstBackquoted(string line)
	{
		int num = line.IndexOf('`');
		if (num < 0)
		{
			return string.Empty;
		}
		int num2 = line.IndexOf('`', num + 1);
		if (num2 <= num)
		{
			return string.Empty;
		}
		int num3 = num + 1;
		return line.Substring(num3, num2 - num3);
	}
}
