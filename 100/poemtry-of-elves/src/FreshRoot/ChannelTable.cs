using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FreshRoot;

public sealed class ChannelTable
{
	public sealed record ChanEndpoint(ChanDef Def, int Port);

	private const int FieldsPerChannel = 16;
	public const int FreeDuelPort = 10068;
	private const uint FreeDuelGroup = 1;
	private const uint FreeDuelId = 68;
	private const int FreeDuelType = 13;
	public bool FreeDuelListening { get; private set; }

	public static readonly uint[] DirectoryGroupOrder = new uint[26]
	{
		1u, 2u, 3u, 4u, 5u, 6u, 7u, 8u, 9u, 99u,
		100u, 101u, 111u, 103u, 104u, 105u, 106u, 107u, 108u, 110u,
		102u, 115u, 114u, 113u, 109u, 10u
	};

	private static readonly HashSet<int> SpecialTypes = new HashSet<int> { 45, 50, 63, 67, 68, 69, 71, 72, 73, 74, 75, 76, 78 };

	private const string Group111Block = "[server]\n111\n1 `魔界大战` 54 `[evildom_war]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.95~100`\n[/server]\n";

	private const string EvildomDungeonLine = "`[evildom_war]` `魔界大战` 5416 5417 5418 5419 5420 5421 5422 5423 5424 5425 5426 5427 5436 5437 5438 5439 5440 5441 100002670 100002671 100002672 100002673 100002674 100002675";

	public string ScriptText { get; }

	public IReadOnlyList<ChanDef> Channels { get; }

	public IReadOnlyList<ChanEndpoint> Endpoints { get; }

	public IReadOnlyList<ChanEndpoint> DirectoryEndpoints { get; private set; }

	public IReadOnlyList<uint> GroupOrder => DirectoryGroupOrder.Where(g=>g!=10u).Concat(DirectoryEndpoints.Where(e=>e.Def.Dungeon=="[ilrustrea]" || e.Def.Type==NeoDimensionCN.Channel).Select(e=>e.Def.Group)).Append(10u).Distinct().Where(g => DirectoryEndpoints.Any(e => e.Def.Group == g)).ToArray();

	internal void SetBoundGamePorts(IEnumerable<int> ports)
	{
		var bound = ports.ToHashSet();
		FreeDuelListening = bound.Contains(FreeDuelPort) && Endpoints.Any(e => e.Port == FreeDuelPort);
		DirectoryEndpoints = DirectoryEndpoints.Where(e => e.Port != FreeDuelPort || FreeDuelListening).ToArray();
	}

	private const string SeasonChannelsBlock = """
[dungeon]
`[season_anton]` `再战安徒恩` 210 211 212 213 214 215 216 218 219 220 221 222 223 224
`[season_luke]` `再战卢克` 5054 5055 5056 5311 5313 5061 5062 5057 5058 5059 5060 5063 5064 5065 5066
[/dungeon]

[server]
10
1 `再战安徒恩` 23 `[season_anton]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.100~100`
2 `再战卢克` 23 `[season_luke]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.90~100`
[/server]
""";

    public ChannelTable(string scriptText)
	{
		string text = scriptText;
		if (!Regex.IsMatch(text, "\\[server\\]\\s*111\\s*\\r?\\n", RegexOptions.IgnoreCase))
		{
			text = text.TrimEnd() + "\n\n[server]\n111\n1 `魔界大战` 54 `[evildom_war]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.95~100`\n[/server]\n";
		}
		// Type 75 is shared with Black Purgatory. Append a dedicated group after existing ports.
		if (!Regex.IsMatch(text,@"\[server\]\s*117\s*\r?\n",RegexOptions.IgnoreCase) &&
			!Regex.IsMatch(text,@"(?m)^\s*\d+\s+`[^`]+`\s+\d+\s+`\[ilrustrea\]`"))
		{
			if (!text.Contains("`[ilrustrea]`",StringComparison.OrdinalIgnoreCase))
			{
				var maps=AeternaCN.Arenas.Keys.OrderBy(id=>id);
				text=text.TrimEnd()+"\n\n[dungeon]\n`[ilrustrea]` `永恒大陆` "+string.Join(" ",maps)+"\n[/dungeon]\n";
			}
			text=text.TrimEnd()+"\n\n[server]\n117\n1 `永恒大陆` 75 `[ilrustrea]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.100~100`\n[/server]\n";
		}
		if (!Regex.IsMatch(text,@"(?m)^\s*\d+\s+`[^`]+`\s+79\s+"))
        {
            if (Regex.IsMatch(text,@"\[server\]\s*116\s*\r?\n")) throw new InvalidDataException("Channel group 116 already used");
            text=text.TrimEnd()+"\n\n[dungeon]\n`[neo_dimension]` `魂·异界 - 彼方次元` 100000734 100000735 100000736 100000737 100000738 100000739\n[/dungeon]\n"
                +"\n[server]\n116\n1 `魂·异界 - 彼方次元` 79 `[neo_dimension]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.100~100`\n[/server]\n";
        }
        if (!Regex.IsMatch(text,@"\[server\]\s*10\s*\r?\n",RegexOptions.IgnoreCase))
            text=text.TrimEnd()+"\n\n"+SeasonChannelsBlock+"\n";
        ScriptText = BuildScriptText(text);
		List<ChanDef> list = new List<ChanDef>();
		foreach (Match item in Regex.Matches(text, "\\[server\\](.*?)\\[/server\\]", RegexOptions.IgnoreCase | RegexOptions.Singleline))
		{
			string[] array = (from l in item.Groups[1].Value.Split('\n')
				select l.Trim().TrimEnd('\r') into l
				where l.Length > 0
				select l).ToArray();
			if (array.Length < 2 || !uint.TryParse(array[0], NumberStyles.None, CultureInfo.InvariantCulture, out var group))
			{
				continue;
			}
			foreach (string item2 in array.Skip(1))
			{
				string[] array2 = (from m in Regex.Matches(item2, "`[^`]*`|\\S+")
					select m.Value).ToArray();
				if (array2.Length != 16 || !uint.TryParse(array2[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || !int.TryParse(array2[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
				{
					continue;
				}
				string text2 = array2[1].Trim('`');
				string dungeon = array2[3].Trim('`');
				if (text2.Length == 0)
				{
					continue;
				}
				bool flag = true;
				for (int num = 4; num <= 14; num++)
				{
					if (!double.TryParse(array2[num], NumberStyles.Float, CultureInfo.InvariantCulture, out var _))
					{
						flag = false;
						break;
					}
				}
				if (flag && !list.Any((ChanDef d) => d.Group == group && d.Id == id))
				{
					list.Add(new ChanDef(group, id, result, text2, dungeon));
				}
			}
		}
		Channels = list;
		List<ChanEndpoint> list2 = new List<ChanEndpoint>();
		int next = 20000;
		bool first = true;
		ChanDef[] source = (from d in list
			orderby d.Group, d.Id
			select d).ToArray();
		foreach (ChanDef item3 in source.Where((ChanDef d) => d.Type == 22))
		{
			list2.Add(new ChanEndpoint(item3, Assign(item3)));
		}
		foreach (ChanDef item4 in source.Where((ChanDef d) => (SpecialTypes.Contains(d.Type) && d.Type is not (68 or 78)) || d.Group == 111 || d.Type==NeoDimensionCN.Channel).OrderBy(d=>d.Type==NeoDimensionCN.Channel ? 2 : d.Dungeon=="[ilrustrea]" ? 1 : 0))
		{
			list2.Add(new ChanEndpoint(item4, Assign(item4)));
		}
		// Guide channels are appended after every pre-existing endpoint so old port assignments stay stable.
		foreach (ChanDef item5 in source.Where((ChanDef d) => d.Type is 68 or 78).OrderBy(d => d.Group).ThenBy(d => d.Id))
		{
			list2.Add(new ChanEndpoint(item5, Assign(item5)));
		}
        // Keep all existing ports stable, including guide and special channels.
        foreach(var season in source.Where(d=>d.Group==10 && d.Type==23))
            list2.Add(new ChanEndpoint(season,Assign(season)));
		var freeDuel = source.SingleOrDefault(d => d.Group == FreeDuelGroup && d.Id == FreeDuelId && d.Type == FreeDuelType);
		if (freeDuel != null)
		{
			list2.Add(new ChanEndpoint(freeDuel, FreeDuelPort));
		}
		Endpoints = list2;
		DirectoryEndpoints = list2.Where(e => e.Def.Group != 98 && e.Def.Dungeon != "[stormpass]").ToArray();
		int Assign(ChanDef c)
		{
			int result3;
			if (first)
			{
				result3 = 10019;
				first = false;
			}
			else
			{
				if (next >= 49152)
				{
					throw new InvalidDataException("Channel endpoint capacity exceeded");
				}
				result3 = next++;
			}
			return result3;
		}
	}

	public static string BuildScriptText(string raw)
	{
		List<string> list = (from l in raw.Split('\n')
			select l.TrimEnd('\r')).ToList();
		while (list.Count > 0)
		{
			if (list[list.Count - 1].Length != 0)
			{
				break;
			}
			list.RemoveAt(list.Count - 1);
		}
		for (int num = 0; num + 1 < list.Count; num++)
		{
			if (list[num] == "[server]" && list[num + 1] == "111")
			{
				int num2 = list.IndexOf("[/server]", num);
				if (num2 < 0)
				{
					num2 = list.Count - 1;
				}
				int num3 = ((num > 0 && list[num - 1].Length == 0) ? (num - 1) : num);
				list.RemoveRange(num3, num2 - num3 + 1);
				break;
			}
		}
		StringBuilder w = new StringBuilder();
		int num4 = 0;
		while (num4 < list.Count)
		{
			string text = list[num4];
			if (text == "[dungeon]")
			{
				int num5 = list.IndexOf("[/dungeon]", num4);
				if (num5 < 0)
				{
					num5 = list.Count - 1;
				}
				for (int num6 = num4; num6 <= num5; num6++)
				{
					Line(list[num6], "\r\n");
				}
				num4 = num5 + 1;
			}
			else if (text == "[server]")
			{
				int num7 = list.IndexOf("[/server]", num4);
				if (num7 < 0)
				{
					num7 = list.Count - 1;
				}
				uint result = 0u;
				if (num4 + 1 < list.Count)
				{
					uint.TryParse(list[num4 + 1], out result);
				}
				if (result == 98)
				{
					Line("", "\r\n");
				}
				else
				{
					bool flag = result >= 99;
					for (int num8 = num4; num8 <= num7; num8++)
					{
						string text2 = list[num8];
						if (!text2.Contains("[stormpass]"))
						{
							string ending;
							if (flag)
							{
								ending = "\r\n";
							}
							else
							{
								ending = ((text2 == "[/server]") ? "\r\n" : "\n");
							}
							Line(text2, ending);
						}
					}
				}
				num4 = num7 + 1;
			}
			else if (text.Length == 0)
			{
				Line("", "\r\n");
				num4++;
			}
			else
			{
				Line(text, "\n");
				num4++;
			}
		}
		Line("", "\n");
		Line("[dungeon]", "\n");
		Line("`[evildom_war]` `魔界大战` 5416 5417 5418 5419 5420 5421 5422 5423 5424 5425 5426 5427 5436 5437 5438 5439 5440 5441 100002670 100002671 100002672 100002673 100002674 100002675", "\n");
		Line("[/dungeon]", "\n");
		Line("[server]", "\n");
		Line("111", "\n");
		Line("1 `魔界大战` 54 `[evildom_war]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.95~100`", "\n");
		Line("[/server]", "\n");
		return w.ToString();
		void Line(string value, string value2)
		{
			w.Append(value);
			w.Append(value2);
		}
	}

	public bool TryGetChannelByPort(int port, out uint group, out uint id)
	{
		group = 99;
		id = 14;
		foreach (ChanEndpoint endpoint in Endpoints)
		{
			if (endpoint.Port == port)
			{
				group = endpoint.Def.Group;
				id = endpoint.Def.Id;
				return true;
			}
		}
		return false;
	}

	public static ChannelTable Load(string path, FileLog log)
	{
		if (!File.Exists(path))
		{
			log.Write("channel script missing, using built-in default: " + path);
			return new ChannelTable(DefaultScript());
		}
		return new ChannelTable(File.ReadAllText(path));
	}

	public static string DefaultScript()
	{
		return "[server]\n1\n1 `洛兰` 2 `[elven_guard]` 10 0 0 0 0 0 0 0 0 0 0 ``\n10 `格兰之森` 22 `[granfloris]` 5 0 0 0 0 0 0 0 0 0 0 `Lv.01~16`\n[/server]\n[dungeon]\n`[elven_guard]` `艾尔文防线` 1 2\n[/dungeon]\n";
	}

	public byte[] BuildDirectoryPlain(string publicIp, Func<ChanDef, uint> online)
	{
		List<byte> list = new List<byte>();
		uint[] array = GroupOrder.ToArray();
		Wire.PutU32(list, (uint)array.Length);
		uint[] array2 = array;
		foreach (uint g in array2)
		{
			ChanEndpoint[] array3 = (from e in DirectoryEndpoints
				where e.Def.Group == g
				orderby e.Def.Id
				select e).ToArray();
			Wire.PutU32(list, g);
			Wire.PutU32(list, (uint)array3.Length);
			ChanEndpoint[] array4 = array3;
			foreach (ChanEndpoint chanEndpoint in array4)
			{
				Wire.PutFixed(list, "#ch." + chanEndpoint.Def.Id, 20);
				Wire.PutU32(list, 500u);
				Wire.PutU32(list, online(chanEndpoint.Def));
				Wire.PutFixed(list, publicIp, 32);
				Wire.PutU32(list, (uint)chanEndpoint.Port);
			}
		}
		return list.ToArray();
	}
}
