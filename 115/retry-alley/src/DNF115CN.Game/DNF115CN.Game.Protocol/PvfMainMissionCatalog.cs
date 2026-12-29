#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Pvf;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * mainmissionsystem（畅玩任务 / 每日·每周挑战）接入层
 * ============================================================================
 * 数据来源：56.2.17.0 当前主包（已核对两张主任务表）：
 *   contents/2022/110levelextensionsystem/mainmissionsystem/etc/dailymissionsystem.etc
 *   contents/2022/110levelextensionsystem/mainmissionsystem/etc/weeklymissionsystem.etc
 *
 * P0-3 修订（2026-11-24 按 Codex 审核方案）：
 *   · 解析只走 PvfTokens.Sections(quotedLabels:false) + PvfSectionTree 配对，
 *     删掉 JSON / 解码文本两条兜底 —— 那两条会把「读不到」伪装成「表是空的」。
 *   · clear condition / type / point reward 全部保留原始 token。
 *   · mission 数与 [mission] 开标签数不一致、index 重复、reward 形状不认识
 *     —— 一律抛 InvalidDataException，不再「成功返回 1 条」掩盖未闭合。
 *   · 失败结果不进缓存（EvictExact）。
 *
 * 协议字段尚未取证，因此这里【不发帧】；682 只记录不回包。
 * ============================================================================
 */

/// <summary>一条主任务/挑战任务。Clear 仅为 ABI 兼容保留，禁止用于完成判断。</summary>
public sealed record Cn115MissionEntry(
	int Index,
	string Category,
	string Type,
	string Title,
	string Content,
	int Clear,
	int[] RewardItems)
{
	public IReadOnlyList<PvfToken> TypeTokens { get; init; } = Array.Empty<PvfToken>();

	public IReadOnlyList<PvfToken> ClearConditionTokens { get; init; } = Array.Empty<PvfToken>();

	public IReadOnlyList<PvfToken> PointRewardTokens { get; init; } = Array.Empty<PvfToken>();

	public PvfSectionNode? RawNode { get; init; }

	/// <summary>clear condition 的业务含义尚未取证，恒为 false。</summary>
	public bool ConditionMeaningVerified { get; init; }
}

/// <summary>一张 mainmissionsystem 表。</summary>
public sealed record Cn115MissionTable(
	string Path,
	int JoinableLevel,
	int MaxPoint,
	int FreeChangeCount,
	IReadOnlyList<Cn115MissionEntry> Missions)
{
	/// <summary>取值来自默认值而非 PVF 显式配置的字段名。</summary>
	public IReadOnlyList<string> DefaultedFields { get; init; } = Array.Empty<string>();

	public PvfSectionNode? RawNode { get; init; }
}

/// <summary>daily / weekly 两张表的只读目录。</summary>
public static class PvfMainMissionCatalog
{
	public const string DailyPath  = "contents/2022/110levelextensionsystem/mainmissionsystem/etc/dailymissionsystem.etc";
	public const string WeeklyPath = "contents/2022/110levelextensionsystem/mainmissionsystem/etc/weeklymissionsystem.etc";

	private static readonly ConcurrentDictionary<string, Lazy<(Cn115MissionTable? Daily, Cn115MissionTable? Weekly)>> Cache = new();

	/// <summary>当前指纹下的两张表；失败结果立即淘汰，不永久缓存。</summary>
	public static (Cn115MissionTable? Daily, Cn115MissionTable? Weekly) Current(IProtocolLog? log)
	{
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			return (null, null);
		}
		string key = content.Source.Fingerprint;
		Lazy<(Cn115MissionTable? Daily, Cn115MissionTable? Weekly)> lazy = Cache.GetOrAdd(key,
			_ => new Lazy<(Cn115MissionTable? Daily, Cn115MissionTable? Weekly)>(() =>
				Localize(content, log)));
		try
		{
			(Cn115MissionTable? Daily, Cn115MissionTable? Weekly) result = lazy.Value;
			if (result.Daily == null || result.Weekly == null)
			{
				PvfSectionTables.EvictExact(Cache, key, lazy);
			}
			return result;
		}
		catch
		{
			PvfSectionTables.EvictExact(Cache, key, lazy);
			throw;
		}
	}

	/// <summary>启动时调用：落一行装载结果，失败不影响启动。</summary>
	public static void WarmUp(IProtocolLog? log)
	{
		try
		{
			(Cn115MissionTable? daily, Cn115MissionTable? weekly) = Current(log);
			log?.Write(ProtocolLogLevel.Info, "MAINMISSION",
				$"daily={(daily == null ? "缺失" : daily.Missions.Count + " 条")} " +
				$"weekly={(weekly == null ? "缺失" : weekly.Missions.Count + " 条")} " +
				$"source={(daily?.Path ?? weekly?.Path ?? "无")}", null);
		}
		catch (Exception ex)
		{
			log?.Write(ProtocolLogLevel.Warn, "MAINMISSION", $"装载失败：{ex.GetType().Name}: {ex.Message}", null);
		}
	}

    private static (Cn115MissionTable? Daily, Cn115MissionTable? Weekly) Localize(PvfGameContent content,IProtocolLog? log)
    {
        var tables=Load(content.Source,log);
        var strings=new DNF115CN.Persistence.PvfStringTable(content.Documents);
        string Resolve(string value)
        {
            if(!value.StartsWith("<20::",StringComparison.Ordinal) || !value.EndsWith('>'))return value;
            var text=strings.Find(20,value[5..^1]);
            return string.IsNullOrWhiteSpace(text)?value:text;
        }
        Cn115MissionTable? ResolveTable(Cn115MissionTable? table)=>table==null?null:table with
        {
            Missions=table.Missions.Select(m=>m with {Title=Resolve(m.Title), Content=Resolve(m.Content)}).ToArray()
        };
        return (ResolveTable(tables.Daily),ResolveTable(tables.Weekly));
    }

	public static (Cn115MissionTable? Daily, Cn115MissionTable? Weekly) Load(PvfContentSource source, IProtocolLog? log = null)
        => (TryRead(source, DailyPath, log), TryRead(source, WeeklyPath, log));

    private static Cn115MissionTable? TryRead(PvfContentSource content, string path, IProtocolLog? log)
	{
		try
		{
			if (!content.Contains(path))
			{
				log?.Write(ProtocolLogLevel.Warn, "MAINMISSION", $"表不存在：{path}", null);
				return null;
			}
			IReadOnlyList<PvfToken> tokens = content.Read(path);
			IReadOnlyList<PvfSection> sections = PvfTokens.Sections(tokens, quotedLabels: false);
			PvfSectionNode root = PvfSectionTree.Build(sections); // schema 内 mission 必须完整闭合
			PvfSectionNode[] nodes = root.All("mission").ToArray();
			int openTags = tokens.Count(t => t.Kind == 3 && string.Equals(t.Label, "mission", StringComparison.OrdinalIgnoreCase));
			if (nodes.Length == 0 || nodes.Length != openTags)
			{
				throw new InvalidDataException($"mission nesting/count mismatch path={path} nodes={nodes.Length} tags={openTags}");
			}
			Cn115MissionEntry[] missions = nodes.Select(ParseMission).ToArray();
			if (missions.Select(x => x.Index).Distinct().Count() != missions.Length)
			{
				throw new InvalidDataException($"duplicate mission index: {path}");
			}
			List<string> defaults = new List<string>();
			if (One(root, "free change mission count") == null)
			{
				defaults.Add("free change mission count");
			}
			Cn115MissionTable table = new Cn115MissionTable(path,
				Integer(root, "joinable charac level"),
				Integer(root, "max accumulated point"),
				Integer(root, "free change mission count", required: false),
				missions)
			{
				DefaultedFields = defaults,
				RawNode = root
			};
			string detail = "读到 " + path + " mission=" + missions.Length + " level=" + table.JoinableLevel
				+ " maxPoint=" + table.MaxPoint + " freeChange=" + table.FreeChangeCount
				+ " 缺省=[" + string.Join(",", defaults) + "]";
			log?.Write(ProtocolLogLevel.Info, "MAINMISSION", detail, null);
			return table;
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidDataException)
		{
			log?.Write(ProtocolLogLevel.Warn, "MAINMISSION", $"解析 {path} 失败：{ex.GetType().Name}: {ex.Message}", null);
			return null;
		}
	}

	private static PvfSectionNode? One(PvfSectionNode parent, string name, bool required = false)
	{
		PvfSectionNode[] found = parent.All(name).ToArray();
		if (found.Length > 1 || (required && found.Length != 1))
		{
			throw new InvalidDataException($"field cardinality name={name} parentSection={parent.SectionIndex}");
		}
		return found.Length == 0 ? null : found[0];
	}

	private static int Integer(PvfSectionNode parent, string name, bool required = true)
	{
		PvfSectionNode? node = One(parent, name, required);
		if (node == null)
		{
			return 0; // 调用方必须在 DefaultedFields 记录缺省
		}
		if (node.Tokens.Count != 1 || !node.Tokens[0].IsInteger)
		{
			throw new InvalidDataException($"integer required name={name} section={node.SectionIndex}");
		}
		return node.Tokens[0].Bits;
	}

	/// <summary>同名子节点可能有多个（如 Limit 任务的多个 [clear condition]/[reward]），全部保留。</summary>
	private static PvfSectionNode[] Many(PvfSectionNode parent, string name) => parent.All(name).ToArray();

	private static IReadOnlyList<PvfToken> TokensOf(PvfSectionNode node, string field)
	{
		PvfSectionNode[] found = Many(node, field);
		if (found.Length == 0)
		{
			return Array.Empty<PvfToken>();
		}
		return found.Length == 1 ? found[0].Tokens.ToArray() : found.SelectMany(n => n.Tokens).ToArray();
	}

	private static string TextOf(PvfSectionNode node, string field)
	{
		PvfSectionNode[] found = Many(node, field);
		if (found.Length == 0 || found[0].Tokens.Count == 0)
		{
			return string.Empty;
		}
		return PvfSectionTree.Value(found[0].Tokens[0]);
	}

	private static Cn115MissionEntry ParseMission(PvfSectionNode node)
	{
		// 出现新的 mission 嵌套形态先报错，不静默摊平。
		if (node.All("mission").Any())
		{
			throw new InvalidDataException("nested mission requires schema");
		}
		IReadOnlyList<PvfToken> reward = TokensOf(node, "reward");
		if (reward.Any(t => !t.IsInteger) || reward.Count % 2 != 0)
		{
			throw new InvalidDataException($"unrecognized reward shape section={node.SectionIndex}");
		}
		return new Cn115MissionEntry(
			Index: Integer(node, "index"),
			Category: TextOf(node, "category"),
			Type: TextOf(node, "type"),
			Title: TextOf(node, "title"),
			Content: TextOf(node, "content"),
			Clear: 0,
			RewardItems: reward.Select(t => t.Bits).ToArray())
		{
			TypeTokens = TokensOf(node, "type"),
			ClearConditionTokens = TokensOf(node, "clear condition"),
			PointRewardTokens = TokensOf(node, "point reward"),
			RawNode = node,
			ConditionMeaningVerified = false
		};
	}
}

/// <summary>(1,681)/(1,682)/(1,1982) 主任务族请求：只记录，不回包（无 S2C 取证）。</summary>
public sealed class Cn115MainMissionHandler(IProtocolLog log, ushort opCode, string label) : IObservationOnlyHandler
{
	private static readonly ConcurrentDictionary<ushort, int> Seen = new();

	public byte Category => 1;

	public ushort OpCode => opCode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		try
		{
			int n = Seen.AddOrUpdate(OpCode, 1, static (_, v) => v + 1);
			byte[]? body = null;
			string decode = "ok";
			ReadOnlySpan<byte> wire = frame.Span.Slice(Math.Min(13, frame.Length));
			if (!wire.IsEmpty && connection.Cn115KeyMaterial is { Length: 334 } keys)
			{
				try
				{
					body = Cn115PacketCipher.Transform(keys, OpCode, wire, encrypt: false);
				}
				catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is InvalidDataException)
				{
					decode = ex.GetType().Name;
				}
			}
			(Cn115MissionTable? daily, Cn115MissionTable? weekly) = PvfMainMissionCatalog.Current(log);
			if (n <= 3 || n % 50 == 0)
			{
				log.Write(ProtocolLogLevel.Info, "MAINMISSION",
					$"op={OpCode} {label} n={n} len={frame.Length} body={(body == null ? decode : Convert.ToHexString(body))} " +
					$"weekly={weekly?.Missions.Count ?? -1} daily={daily?.Missions.Count ?? -1} reply=none(未取证)",
					connection.ConnectionId);
			}
			return Task.CompletedTask;
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "MAINMISSION", $"op={OpCode} 处理异常：{ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			return Task.CompletedTask;
		}
	}
}

/// <summary>装配 mainmissionsystem 族。</summary>
public static class Cn115MainMissionRegistration
{
	private static readonly object Gate = new object();

	public static IReadOnlyList<IGameMessageHandler> Attach(IProtocolLog? log, IEnumerable<IGameMessageHandler> existing, Cn115MainMissionService? missions = null)
	{
		ArgumentNullException.ThrowIfNull(existing);
		List<IGameMessageHandler> all = new List<IGameMessageHandler>(existing);
		if (log is null)
		{
			return all;
		}
		lock (Gate)
		{
			if (!Cn115BaseGapHandler.Truthy(Environment.GetEnvironmentVariable("DFO_MAINMISSION"), fallback: true))
			{
				log.Write(ProtocolLogLevel.Info, "MAINMISSION", "DFO_MAINMISSION=0：不装配", null);
				return all;
			}
			if (missions != null)
            {
                int chat = all.FindIndex(h => h is Cn115ChatHandler or Cn115ChatRandomBoxHandler);
                if (chat >= 0) all[chat] = all[chat] switch
                {
                    Cn115ChatHandler direct => direct.WithMissions(missions),
                    Cn115ChatRandomBoxHandler router => router.WithMissions(missions),
                    _ => all[chat]
                };
            }
            HashSet<(byte, ushort)> used = all.Select(static h => (h.Category, h.OpCode)).ToHashSet();
			int added = 0;
			(ushort Op, string Label)[] targets = new (ushort, string)[]
			{
				(681, "主任务/每日请求"),
				(682, "每周挑战请求"),
				(1982, "畅玩任务 MainMissionSystem")
			};
			foreach ((ushort op, string label) in targets)
			{
				if (used.Add((1, op)))
				{
					all.Add(new Cn115MainMissionHandler(log, op, label));
					added++;
					log.Write(ProtocolLogLevel.Info, "MAINMISSION", $"[wire] 注册 (1,{op}) {label}（只记录，不回包）", null);
				}
				else
				{
					log.Write(ProtocolLogLevel.Warn, "MAINMISSION", $"[wire] (1,{op}) 已被占用，跳过", null);
				}
			}
			PvfMainMissionCatalog.WarmUp(log);
			PvfNewRandomOptionCatalog.WarmUp(log); // T6
			PvfNamedTableCatalog.WarmUp(log, "etc/customability/", "amalgamationenchant", "CUSTOMABILITY"); // T7
			PvfNamedTableCatalog.WarmUp(log, "etc/changeability/", "changeability", "CHANGEABILITY");     // T8
			if (PvfSystemTableIndex.Truthy(Environment.GetEnvironmentVariable("DFO_CHANGEABILITY"), fallback: true) && PvfGameContent.Current is { } content)
			{
				Cn115ChangeAbilityCatalog.ParseAll(content.Source, log);
			}
			if (PvfGameContent.Current is { } systemContent)
			{
				Cn115PvfSystems2026.WarmUp(systemContent.Source, log);
			}
			PvfSystemRegistry.WarmUp(log);                                                              // T10：97 系统全索引
			// 审计探针默认关闭：装配阶段不再每次重复扫描全表。
			if (PvfSystemTableIndex.Truthy(Environment.GetEnvironmentVariable("DFO_PVF_AUDIT"), fallback: false))
			{
				PvfSystemTableIndex.WarmUp(log);
				PvfSectionTables.Probe(log, "etc/changeability/changeability.etc");
				PvfSectionRows.Probe(log);
				PvfSectionTree.Probe(log);
				PvfFlatTables.Probe(log);
			}
			log.Write(ProtocolLogLevel.Info, "MAINMISSION", $"装配完成：handlers={added}", null);
			return all;
		}
	}
}
