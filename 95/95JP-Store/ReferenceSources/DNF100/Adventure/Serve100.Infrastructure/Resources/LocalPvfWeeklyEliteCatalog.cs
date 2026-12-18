using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;

namespace Serve100.Infrastructure.Resources;

internal sealed class LocalPvfWeeklyEliteCatalog : ILocalWeeklyEliteCatalog
{
	private const string ContentsPath = "etc/mycharactersapc/mycharacters_apc_contents.etc";

	private const string SystemPath = "etc/adventurersystem/adventurersystem2018.etc";

	private readonly CommerceResourceTexts _resources;

	private readonly object _gate = new object();

	private ImmutableDictionary<ushort, ImmutableArray<int>>? _groups;

	private ImmutableArray<int> _columns = ImmutableArray<int>.Empty;

	public ImmutableDictionary<ushort, ImmutableArray<int>> Groups
	{
		get
		{
			EnsureReady();
			return _groups;
		}
	}

	public ImmutableArray<int> DefaultColumns
	{
		get
		{
			EnsureReady();
			return _columns;
		}
	}

	public LocalPvfWeeklyEliteCatalog(CommerceResourceTexts resources)
	{
		_resources = resources;
	}

	private void EnsureReady()
	{
		if (_groups != null)
		{
			return;
		}
		lock (_gate)
		{
			if (_groups == null)
			{
				_groups = ParseGroups();
				_columns = ParseDefaultColumns();
			}
		}
	}

	private ImmutableDictionary<ushort, ImmutableArray<int>> ParseGroups()
	{
		string[] array = Split(_resources.Text("etc/mycharactersapc/mycharacters_apc_contents.etc"));
		ImmutableDictionary<ushort, ImmutableArray<int>>.Builder builder = ImmutableDictionary.CreateBuilder<ushort, ImmutableArray<int>>();
		ushort num = 0;
		bool flag = false;
		for (int i = 0; i < array.Length; i++)
		{
			string text = array[i];
			if (text.Equals("[contents]", StringComparison.Ordinal))
			{
				flag = true;
				num = 0;
			}
			else if (text.Equals("[/contents]", StringComparison.Ordinal))
			{
				flag = false;
			}
			else
			{
				if (!flag)
				{
					continue;
				}
				int result2;
				if (text.Equals("[dungeons]", StringComparison.Ordinal))
				{
					ImmutableArray<int>.Builder builder2 = ImmutableArray.CreateBuilder<int>();
					for (int j = i + 1; j < array.Length && !array[j].Equals("[/dungeons]", StringComparison.Ordinal); j++)
					{
						string[] array2 = array[j].Split(new char[3] { '\t', '\u0001', ' ' }, StringSplitOptions.RemoveEmptyEntries);
						for (int k = 0; k < array2.Length; k++)
						{
							if (int.TryParse(array2[k], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) && result > 0)
							{
								builder2.Add(result);
							}
						}
					}
					if (num > 0 && !builder.ContainsKey(num))
					{
						builder[num] = builder2.ToImmutable();
					}
				}
				else if (num == 0 && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out result2) && result2 > 0 && result2 <= 255)
				{
					num = (ushort)result2;
				}
			}
		}
		return builder.ToImmutable();
	}

	private ImmutableArray<int> ParseDefaultColumns()
	{
		string[] array = Split(_resources.Text("etc/adventurersystem/adventurersystem2018.etc"));
		for (int i = 0; i < array.Length; i++)
		{
			if (!array[i].Equals("[first weekly dungeon info config]", StringComparison.Ordinal))
			{
				continue;
			}
			if (i + 1 >= array.Length)
			{
				break;
			}
			ImmutableArray<int>.Builder builder = ImmutableArray.CreateBuilder<int>();
			string[] array2 = array[i + 1].Split(new char[3] { '\t', '\u0001', ' ' }, StringSplitOptions.RemoveEmptyEntries);
			for (int j = 0; j < array2.Length; j++)
			{
				if (int.TryParse(array2[j], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) && result > 0)
				{
					builder.Add(result);
				}
			}
			return builder.ToImmutable();
		}
		return ImmutableArray<int>.Empty;
	}

	private static string[] Split(string text)
	{
		return (from line in text.Replace("\r", "").Split('\n')
			select line.Trim() into line
			where line.Length > 0
			select line).ToArray();
	}
}
