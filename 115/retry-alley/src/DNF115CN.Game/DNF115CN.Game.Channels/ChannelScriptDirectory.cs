using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Channel;

namespace DNF115CN.Game.Channels;

/// <summary>
/// 按 etc/channel_info.etc 的 [server]/[dungeon] 真实分组生成频道目录。
///
/// 目录必须与「发给客户端的频道脚本」同源：客户端拿脚本里的 [server] 分组选频道，
/// 再拿目录里的 (服号, 频道号) → 端点建游戏连接。旧路径直接读
/// captured-local-servers.json 的 17 组占位符（captured_10 / #ch.1 …），
/// 与脚本里的分组对不上，客户端点到的频道在目录里没有端点。
///
/// 两种 [server] 写法都认：
///   1) 115 PVF 原始写法（Script.pvf / etc/channel_info.etc）：
///        [server]
///        1 1 {8=`&lt;4::channel_info_cname_1&gt;`} 2 `[elven_guard]` 10 0 0 0 0 0 0 0 0 0 0
///        6 {8=`&lt;4::channel_info_cname_6&gt;`} 3 `[none]` 0 0 0 0 0 0 0 0 0 0 0 …
///        [/server]
///      即 [server] 单独一行，随后是扁平记录流「服号 频道号 {名字域} 类型 `[地牢]` 数值×11」。
///   2) 100 客户端脚本写法（本仓 config/channel_script_literal.txt）：
///        [server] 1
///           11 `Bel Myre` 22 `[bel_myre_duchy]`  0.0 … ``
///        [/server]
///      即服号写在 [server] 同行，每行一条「频道号 `名字` 类型 `[地牢]` 数值…」。
///
/// 类型字段原样保留（2=普通、3=团队，其余是 115 的内容/城镇频道），
/// 目录里每个脚本行都会分到一个独立游戏端口，团队频道与自己所属的服同组落点。
/// </summary>
public static class ChannelScriptDirectory
{
	/// <summary>置 1 时回退到旧的 captured-local-servers.json 占位符目录。</summary>
	public const string CapturedSwitch = "DFO_CHANNEL_CAPTURED";

	public const int NormalType = 2;

	public const int TeamType = 3;

	public const int DefaultMaxUsers = 600;

	/// <summary>[server] 段落里的一行=客户端可见的一个频道。</summary>
	public sealed record Row(int ChannelNo, int Type, string Dungeon, string Name)
	{
		public bool IsTeam => Type == TeamType;

		public bool IsNormal => Type == NormalType;
	}

	/// <summary>一个 [server] 分组：服号 + 该服的频道行（保持脚本顺序）。</summary>
	public sealed record Group(int ServerId, IReadOnlyList<Row> Rows);

	private enum TokenKind
	{
		Integer,
		Number,
		Name,
		Tag,
		Section
	}

	private readonly record struct Token(TokenKind Kind, string Text, int Value);

	private sealed record ParsedScript(IReadOnlyList<Group> Groups, IReadOnlyDictionary<int, int> Twins);

	public static bool UseCapturedPlaceholders()
	{
		return Environment.GetEnvironmentVariable(CapturedSwitch) == "1";
	}

	/// <summary>
	/// 目录解析总入口：开关置 1、脚本没有 [server] 段落、或脚本不是 CP936 可解析文本时，
	/// 原样返回 baseline（旧占位符路径），否则按脚本分组重建。
	/// </summary>
	public static IReadOnlyList<ChannelServer> Resolve(IReadOnlyList<ChannelServer> baseline, string script)
	{
		if (baseline.Count == 0)
		{
			throw new ArgumentException("频道目录为空", "baseline");
		}
		if (UseCapturedPlaceholders())
		{
			return baseline;
		}
		ParsedScript parsed;
		try
		{
			parsed = ParseScript(script);
		}
		catch (InvalidDataException)
		{
			return baseline;
		}
		if (parsed.Groups.Count == 0)
		{
			return baseline;
		}
		return Materialize(baseline, MapToBaseline(baseline, parsed));
	}

	/// <summary>解析脚本里的 [server]/[dungeon] 段落；同一服号重复出现时合并行。</summary>
	public static IReadOnlyList<Group> Parse(string script)
	{
		return ParseScript(script).Groups;
	}

	private static ParsedScript ParseScript(string script)
	{
		if (script == null)
		{
			throw new ArgumentNullException("script");
		}
		List<Token> tokens = Tokenize(script);
		List<Group> order = new List<Group>();
		Dictionary<int, (Group Group, List<Row> Rows)> byId = new Dictionary<int, (Group, List<Row>)>();
		Dictionary<int, int> twins = new Dictionary<int, int>();
		int i = 0;
		while (i < tokens.Count)
		{
			if (tokens[i].Kind == TokenKind.Section && tokens[i].Text == "[twins]")
			{
				i++;
				if (i + 1 >= tokens.Count || tokens[i].Kind != TokenKind.Integer || tokens[i + 1].Kind != TokenKind.Integer)
				{
					throw new InvalidDataException("频道脚本的 [twins] 段落缺少源服号或目标服号");
				}
				if (!twins.TryAdd(tokens[i].Value, tokens[i + 1].Value))
				{
					throw new InvalidDataException("频道脚本包含重复的 [twins] 源服号");
				}
				i += 2;
				if (i < tokens.Count && tokens[i].Kind == TokenKind.Section && tokens[i].Text == "[/twins]")
				{
					i++;
				}
				continue;
			}
			if (tokens[i].Kind != TokenKind.Section || tokens[i].Text != "[server]")
			{
				i++;
				continue;
			}
			i++;
			if (i >= tokens.Count || tokens[i].Kind != TokenKind.Integer)
			{
				throw new InvalidDataException("频道脚本的 [server] 段落缺少服号");
			}
			int serverId = tokens[i].Value;
			i++;
			List<Row> rows;
			HashSet<int> seen;
			if (!byId.TryGetValue(serverId, out var slot))
			{
				rows = new List<Row>();
				seen = new HashSet<int>();
				Group group = new Group(serverId, rows);
				slot = (group, rows);
				byId.Add(serverId, slot);
				order.Add(group);
			}
			else
			{
				rows = slot.Rows;
				seen = new HashSet<int>(rows.Select((Row r) => r.ChannelNo));
			}
			while (i < tokens.Count && !(tokens[i].Kind == TokenKind.Section && (tokens[i].Text == "[/server]" || tokens[i].Text == "[server]" || tokens[i].Text == "[twins]")))
			{
				if (tokens[i].Kind == TokenKind.Section)
				{
					i++;
					continue;
				}
				if (!TryReadRow(tokens, i, out Row row, out int used))
				{
					i++;
					continue;
				}
				if (seen.Add(row.ChannelNo))
				{
					rows.Add(row);
				}
				i += used;
			}
			if (i < tokens.Count && tokens[i].Text == "[/server]")
			{
				i++;
			}
		}
		foreach (int source in twins.Keys)
		{
			if (byId.ContainsKey(source))
			{
				throw new InvalidDataException($"频道脚本服号 {source} 同时定义了 [server] 与 [twins]");
			}
			ResolveTwin(source, twins);
		}
		return new ParsedScript(order, twins);
	}

	private static IReadOnlyList<Group> MapToBaseline(IReadOnlyList<ChannelServer> baseline, ParsedScript script)
	{
		Dictionary<int, Group> groups = script.Groups.ToDictionary((Group group) => group.ServerId);
		List<Group> mapped = new List<Group>(baseline.Count);
		foreach (ChannelServer server in baseline)
		{
			int sourceId = ResolveTwin(server.ServerId, script.Twins);
			if (!groups.TryGetValue(sourceId, out Group source))
			{
				throw new InvalidDataException($"频道目录 server={server.ServerId} 没有对应脚本服组或 [twins] 映射");
			}
			Dictionary<int, Row> scriptRows = source.Rows.ToDictionary((Row row) => row.ChannelNo);
			List<Row> rows = new List<Row>(server.Channels.Count);
			foreach (ChannelEndpoint channel in server.Channels)
			{
				if (!scriptRows.TryGetValue(channel.ChannelNo, out Row row))
				{
					throw new InvalidDataException($"频道脚本映射 server={server.ServerId} channel={channel.ChannelNo} 缺行（目标服组 {sourceId}）");
				}
				rows.Add(row);
			}
			if (rows.Count == 0)
			{
				throw new InvalidDataException($"频道脚本映射 server={server.ServerId} 与 serversFile 频道集合不一致");
			}
			mapped.Add(new Group(server.ServerId, rows));
		}
		return mapped;
	}

	private static int ResolveTwin(int server, IReadOnlyDictionary<int, int> twins)
	{
		HashSet<int> seen = new HashSet<int>();
		while (twins.TryGetValue(server, out int target))
		{
			if (!seen.Add(server))
			{
				throw new InvalidDataException("频道脚本的 [twins] 映射存在循环");
			}
			server = target;
		}
		return server;
	}

	/// <summary>
	/// 把脚本分组落成目录端点：端口取自 baseline 提供的游戏端口池（必须落在真正监听的端口上，
	/// 否则客户端连的是空端口）。(服号, 频道号) 与 baseline 撞上时沿用其端口与人数上限。
	/// </summary>
	public static IReadOnlyList<ChannelServer> Materialize(IReadOnlyList<ChannelServer> baseline, IReadOnlyList<Group> groups)
	{
		if (groups.Count == 0)
		{
			throw new ArgumentException("频道脚本没有 [server] 分组", "groups");
		}
		List<int> pool = baseline.SelectMany((ChannelServer s) => s.Channels).Select((ChannelEndpoint c) => c.Port).Distinct()
			.OrderBy((int p) => p)
			.ToList();
		if (pool.Count == 0)
		{
			throw new InvalidOperationException("频道脚本有 [server] 分组，但 serversFile 没有提供任何游戏端口");
		}
		Dictionary<(int, int), ChannelEndpoint> known = new Dictionary<(int, int), ChannelEndpoint>();
		foreach (ChannelServer server in baseline)
		{
			foreach (ChannelEndpoint channel in server.Channels)
			{
				known[(server.ServerId, channel.ChannelNo)] = channel;
			}
		}
		string host = baseline[0].Channels[0].Host;
		int defaultMax = ModeMaxUsers(baseline);
		int needed = groups.Sum((Group g) => g.Rows.Count);
		int cursor = 0;
		HashSet<int> used = new HashSet<int>();
		List<ChannelServer> result = new List<ChannelServer>(groups.Count);
		foreach (Group group in groups)
		{
			if (group.Rows.Count == 0)
			{
				continue;
			}
			List<ChannelEndpoint> channels = new List<ChannelEndpoint>(group.Rows.Count);
			foreach (Row row in group.Rows)
			{
				int port;
				int maxUsers;
				if (known.TryGetValue((group.ServerId, row.ChannelNo), out ChannelEndpoint reuse) && used.Add(reuse.Port))
				{
					port = reuse.Port;
					maxUsers = reuse.MaxUsers;
				}
				else
				{
					while (cursor < pool.Count && used.Contains(pool[cursor]))
					{
						cursor++;
					}
					if (cursor >= pool.Count)
					{
						throw new InvalidOperationException($"频道脚本要 {needed} 个游戏端口，serversFile 只给了 {pool.Count} 个（{pool[0]}..{pool[^1]}）；缺口出现在 server={group.ServerId} channel={row.ChannelNo}。请补端口，或设 {CapturedSwitch}=1 走旧的占位符目录。");
					}
					port = pool[cursor++];
					used.Add(port);
					maxUsers = defaultMax;
				}
				// 注意：这里是 19 而不是 20。线上名字字段是 20 字节定长，写满 20 个字符就没有结尾 NUL，
				// 客户端解析越界会导致整个频道握手断开（实测：20 字符 → 连不上频道；19 以内 → 正常）。
				string wireName = ((row.Name != null && row.Name.Length <= 19) ? row.Name : $"#ch.{row.ChannelNo}");
				// 实测：把类型号写进这个位置（原 currentUsers）会让客户端每 3 秒重连——该字段不是类型位。
				// 目录里每条记录就是 20+4+4+32+4=64 字节，没有承载 channeltype 的列。
				channels.Add(new ChannelEndpoint(row.ChannelNo, wireName, maxUsers, 0, host, port));
			}
			result.Add(new ChannelServer(group.ServerId, $"#srv.{group.ServerId}", $"频道组 {group.ServerId}", channels));
		}
		if (result.Count == 0)
		{
			throw new InvalidOperationException("频道脚本的 [server] 分组全是空组");
		}
		return result;
	}

	/// <summary>一行摘要，便于启动日志与自检对齐（服号:频道数/其中团队频道数）。</summary>
	public static string Describe(IReadOnlyList<Group> groups)
	{
		return string.Join("; ", groups.Select((Group g) => string.Format(CultureInfo.InvariantCulture, "{0}:{1}(team {2})", g.ServerId, g.Rows.Count, g.Rows.Count((Row r) => r.IsTeam))));
	}

	private static bool TryReadRow(List<Token> tokens, int i, out Row row, out int used)
	{
		row = null;
		used = 0;
		if (tokens[i].Kind != TokenKind.Integer)
		{
			return false;
		}
		int j = i + 1;
		string name = string.Empty;
		if (j < tokens.Count && tokens[j].Kind == TokenKind.Name)
		{
			name = tokens[j].Text;
			j++;
		}
		if (j + 1 >= tokens.Count || tokens[j].Kind != TokenKind.Integer || tokens[j + 1].Kind != TokenKind.Tag)
		{
			return false;
		}
		row = new Row(tokens[i].Value, tokens[j].Value, tokens[j + 1].Text, name);
		used = j + 2 - i;
		return true;
	}

	private static int ModeMaxUsers(IReadOnlyList<ChannelServer> baseline)
	{
		int[] values = baseline.SelectMany((ChannelServer s) => s.Channels).Select((ChannelEndpoint c) => c.MaxUsers).Where((int m) => m > 0).ToArray();
		if (values.Length == 0)
		{
			return DefaultMaxUsers;
		}
		return values.GroupBy((int v) => v).OrderByDescending((IGrouping<int, int> g) => g.Count()).ThenByDescending((IGrouping<int, int> g) => g.Key)
			.First()
			.Key;
	}

	private static List<Token> Tokenize(string script)
	{
		List<Token> tokens = new List<Token>();
		int i = 0;
		while (i < script.Length)
		{
			char c = script[i];
			if (char.IsWhiteSpace(c))
			{
				i++;
				continue;
			}
			if (c == '/' && i + 1 < script.Length && script[i + 1] == '/')
			{
				int eol = script.IndexOf('\n', i);
				i = ((eol < 0) ? script.Length : (eol + 1));
				continue;
			}
			if (c == '`')
			{
				int end = script.IndexOf('`', i + 1);
				if (end < 0)
				{
					break;
				}
				string text = script.Substring(i + 1, end - i - 1).Trim();
				i = end + 1;
				if (text.Length == 0)
				{
					continue;
				}
				tokens.Add(new Token((text[0] == '[') ? TokenKind.Tag : TokenKind.Name, text, 0));
				continue;
			}
			if (c == '{')
			{
				int end2 = script.IndexOf('}', i + 1);
				if (end2 < 0)
				{
					throw new InvalidDataException("频道脚本的名字域 {…} 没有闭合");
				}
				tokens.Add(new Token(TokenKind.Name, script.Substring(i, end2 - i + 1), 0));
				i = end2 + 1;
				continue;
			}
			if (c == '[')
			{
				int end3 = script.IndexOf(']', i + 1);
				if (end3 < 0)
				{
					throw new InvalidDataException("频道脚本的 [ ] 没有闭合");
				}
				string section = script.Substring(i, end3 - i + 1);
				i = end3 + 1;
				if (section == "[server]" || section == "[/server]" || section == "[dungeon]" || section == "[/dungeon]" || section == "[twins]" || section == "[/twins]")
				{
					tokens.Add(new Token(TokenKind.Section, section, 0));
				}
				continue;
			}
			int start = i;
			while (i < script.Length && !char.IsWhiteSpace(script[i]) && script[i] != '`' && script[i] != '[' && script[i] != '{' && script[i] != '}')
			{
				i++;
			}
			string word = script.Substring(start, i - start);
			if (word.Length == 0)
			{
				i++;
				continue;
			}
			if (int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
			{
				tokens.Add(new Token(TokenKind.Integer, word, value));
			}
			else if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
			{
				tokens.Add(new Token(TokenKind.Number, word, 0));
			}
			else
			{
				tokens.Add(new Token(TokenKind.Name, word, 0));
			}
		}
		return tokens;
	}
}
