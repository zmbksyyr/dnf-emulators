using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>
/// 主库（角色/存档库）路径的**唯一**解析入口。所有「自己算库路径」的旁路子系统
/// （称号簿、收集箱、拍卖行、角色/外观族、社交/公会、特权结算）都必须走这里，
/// 不许再各自 <c>Path.Combine(cwd, "data", "dnf115cn.db")</c> 探库。
///
/// 为什么必须收敛（实测事故）：
///   发布目录里 server.json 写的是 <c>"dataDirectory": "../data"</c>，真正的库在
///   <c>&lt;发布&gt;/../data/dnf115cn.db</c>；而旁路子系统按 cwd/data 探库，在
///   发布目录下探不到就"就地新建"，SqliteConnectionFactory 又是 ReadWriteCreate，
///   于是开出一个**空库** —— 表现是 (1,404) 称号簿抛 "no such table: character"、
///   客户端点称号栏零回包，且真库数据一条没动，排查极容易被误导。
///
/// 解析顺序（与 ServerConfig.ResolveDatabasePath 同口径）：
///   1) <c>DFO_MAIN_DB</c>：ServerComposition 启动时用配置解析出的绝对路径钉好，
///      这是发布形态下的权威来源；
///   2) server.json 的 <c>dataDirectory</c> + <c>databaseFile</c>（相对 server.json
///      所在目录解析，与 <c>ServerConfig.Load</c> 的 BaseDirectory 一致；
///      该 server.json 的绝对路径由 ServerComposition 钉进 DFO_SERVER_JSON）；
///   3) 兼容老布局：cwd\data 或 二进制目录\data 下**确实像主库**（有 character 表）的同名库。
///
/// 关键不变量：第 2/3 步只在文件**真实存在**时才返回；第 3 步还要求文件里真有
/// <c>character</c> 表 —— &lt;bin&gt;\data 下那些只有旁路表的空库残骸必须被排除。
/// 解析不出来就返回 null，调用方必须整体跳过子系统，绝不允许拿一个"将要新建"的
/// 路径去开库 —— 那正是空库事故的根因。
/// </summary>
public static class MainDatabaseLocator
{
	/// <summary>主库路径覆盖变量；ServerComposition 负责按 server.json 钉值。</summary>
	public const string EnvironmentVariable = "DFO_MAIN_DB";

	/// <summary>公会独立库路径覆盖变量（默认与主库同目录的 guild.db）。</summary>
	public const string GuildEnvironmentVariable = "DFO_GUILD_DB";

	/// <summary>server.json 路径覆盖变量（与 Cn115ServerClock 共用）。</summary>
	public const string ConfigEnvironmentVariable = "DFO_SERVER_JSON";

	private const string DefaultDataDirectory = "data";

	private const string DefaultDatabaseFile = "dnf115cn.db";

	/// <summary>解析主库绝对路径；解析不出来返回 null（调用方必须跳过，不得开空库）。</summary>
	public static string? Resolve()
	{
		return Resolve(DefaultDatabaseFile);
	}

	/// <summary>解析主库同目录的某个库文件（auction.db / guild.db 等）；主库未解析出来则返回 null。</summary>
	public static string? ResolveSibling(string fileName)
	{
		if (string.IsNullOrWhiteSpace(fileName))
		{
			return null;
		}
		string? main = Resolve();
		if (main is null)
		{
			return null;
		}
		string? directory = Path.GetDirectoryName(main);
		return string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, fileName);
	}

	/// <summary>
	/// 读环境变量覆盖（trim 后**必须真实存在**才采用）；不存在返回 null。
	/// 专门给「旁路模块自己的主库别名」（DNF_AUCTION_MAIN_DB / DFO_DB_PATH）用：
	/// 这些别名若指向一个早已不存在的旧路径，直接拿去开库就会由 ReadWriteCreate
	/// 新建空库 —— 正是称号簿 (1,404) 那次事故的形态。主库本体的 DFO_MAIN_DB 不走这里
	/// （那条是 ServerComposition 钉的，首启由 Migrate 建库）。
	/// </summary>
	public static string? ResolveOverride(string variableName)
	{
		string? value = Environment.GetEnvironmentVariable(variableName);
		if (string.IsNullOrWhiteSpace(value))
		{
			return null;
		}
		string candidate = value.Trim();
		try
		{
			return File.Exists(candidate) ? Path.GetFullPath(candidate) : null;
		}
		catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return null;
		}
	}

	/// <summary>解析公会库：DFO_GUILD_DB → 主库同目录 guild.db。</summary>
	public static string? ResolveGuild()
	{
		string? overridden = Environment.GetEnvironmentVariable(GuildEnvironmentVariable);
		if (!string.IsNullOrWhiteSpace(overridden))
		{
			return overridden.Trim();
		}
		return ResolveSibling("guild.db");
	}

	/// <summary>按指定库文件名解析（主库口径：环境变量 → server.json → 老布局）。</summary>
	public static string? Resolve(string databaseFile)
	{
		string? overridden = Environment.GetEnvironmentVariable(EnvironmentVariable);
		if (!string.IsNullOrWhiteSpace(overridden))
		{
			// 显式覆盖优先且不再做存在性检查：ServerComposition 已在启动时把它钉成
			// 配置解析出的路径，此处若是运维手工指定，也应当被尊重（首启由 Migrate 建库）。
			string pinned = overridden.Trim();
			try
			{
				// 归一化成绝对路径：下游要用 GetDirectoryName 推同目录的 guild.db/auction.db，
				// 相对名会让它们推不出目录而整体跳过。
				return Path.GetFullPath(pinned);
			}
			catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is UnauthorizedAccessException)
			{
				return pinned;
			}
		}
		string? fromConfig = ResolveFromConfiguration(databaseFile);
		if (fromConfig is not null)
		{
			return fromConfig;
		}
		return ProbeLegacyLayout(databaseFile);
	}

	/// <summary>
	/// Resolve a database path already selected by the server's authoritative configuration.
	/// This bypasses process cwd/server.json discovery but still refuses missing files and
	/// non-main SQLite files, so sidecar protocols cannot silently open a sibling/empty DB.
	/// </summary>
	public static string? ResolveConfiguredDatabase(string? databasePath)
	{
		if (string.IsNullOrWhiteSpace(databasePath))
		{
			return null;
		}
		try
		{
			string fullPath = Path.GetFullPath(databasePath.Trim());
			return File.Exists(fullPath) && LooksLikeMainDatabase(fullPath) ? fullPath : null;
		}
		catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return null;
		}
	}

	/// <summary>读 server.json 的 dataDirectory/databaseFile，按 server.json 所在目录解析相对路径。</summary>
	private static string? ResolveFromConfiguration(string databaseFile)
	{
		string? configPath = FindConfigFile();
		if (configPath is null)
		{
			return null;
		}
		try
		{
			using JsonDocument document = JsonDocument.Parse(File.ReadAllText(configPath));
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				return null;
			}
			// 口径逐字对齐 ServerConfig（反序列化默认值 = 属性初始值，不是"空即默认"）：
			//   · 属性缺失        → "data"
			//   · 显式 "" / null  → 空串，经 Path.Combine(server.json 目录, "") 落到
			//                       server.json 所在目录。这里若擅自改回 "data"，两侧就会
			//                       指向不同的库（配置写了 "" 的部署会读到错误的库）。
			string dataDirectory = DefaultDataDirectory;
			if (document.RootElement.TryGetProperty("dataDirectory", out JsonElement dataElement))
			{
				dataDirectory = dataElement.ValueKind switch
				{
					JsonValueKind.String => (dataElement.GetString() ?? string.Empty).Trim(),
					JsonValueKind.Null => string.Empty,
					_ => DefaultDataDirectory
				};
			}
			string fileName = databaseFile;
			if (string.Equals(fileName, DefaultDatabaseFile, StringComparison.OrdinalIgnoreCase)
				&& document.RootElement.TryGetProperty("databaseFile", out JsonElement fileElement))
			{
				switch (fileElement.ValueKind)
				{
					case JsonValueKind.String:
						fileName = (fileElement.GetString() ?? string.Empty).Trim();
						break;
					case JsonValueKind.Null:
						fileName = string.Empty;
						break;
				}
			}
			string baseDirectory = Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? Directory.GetCurrentDirectory();
			string directory = Path.IsPathRooted(dataDirectory)
				? dataDirectory
				: Path.GetFullPath(Path.Combine(baseDirectory, dataDirectory));
			string candidate = Path.GetFullPath(Path.Combine(directory, fileName));
			// 只在库真实存在时采用配置结果：不存在说明是首启（由 SqliteBootstrapStore 建库），
			// 旁路子系统此时应当跳过，而不是抢先建一个空库。
			return File.Exists(candidate) ? candidate : null;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException || ex is NotSupportedException)
		{
			return null;
		}
	}

	/// <summary>
	/// 老布局兜底：cwd\data 与二进制目录\data；只认「确实是主库」的文件。
	/// 光看 File.Exists 不够：历次空库事故留下的残骸就躺在 &lt;bin&gt;\data\dnf115cn.db
	/// （只有旁路子系统自建的那几张表），把它当主库就又回到 "no such table: character"。
	/// </summary>
	private static string? ProbeLegacyLayout(string databaseFile)
	{
		foreach (string root in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
		{
			if (string.IsNullOrWhiteSpace(root))
			{
				continue;
			}
			string candidate = Path.Combine(root, DefaultDataDirectory, databaseFile);
			if (File.Exists(candidate) && LooksLikeMainDatabase(candidate))
			{
				return Path.GetFullPath(candidate);
			}
		}
		return null;
	}

	/// <summary>
	/// 主库指纹：真主库一定有 <c>character</c> 表（SqliteBootstrapStore 的 v2 迁移建的表），
	/// 空库残骸没有。只读打开，任何异常都按「不是主库」处理（宁可跳过子系统，也不接错库）。
	/// </summary>
	private static bool LooksLikeMainDatabase(string path)
	{
		try
		{
			SqliteConnectionStringBuilder builder = new SqliteConnectionStringBuilder
			{
				DataSource = path,
				Mode = SqliteOpenMode.ReadOnly,
				Pooling = false
			};
			using SqliteConnection connection = new SqliteConnection(builder.ToString());
			connection.Open();
			using SqliteCommand command = connection.CreateCommand();
			command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='character' LIMIT 1";
			return command.ExecuteScalar() is not null;
		}
		catch (Exception ex) when (ex is SqliteException || ex is IOException || ex is InvalidOperationException || ex is ArgumentException || ex is NotSupportedException || ex is UnauthorizedAccessException)
		{
			return false;
		}
	}

	/// <summary>
	/// server.json 候选：DFO_SERVER_JSON → 二进制目录 → 二进制目录\config →
	/// （开发布局）二进制目录\..\..\..\..\..\..\config → cwd\config → cwd。
	/// 顺序与 Program.FindDefaultConfig 逐项对齐（含第 3 条相对回溯项），
	/// 保证旁路子系统读到的是服务端真正加载的那份配置。
	/// 正常启动还会由 ServerComposition 把实参 --config 的绝对路径钉进 DFO_SERVER_JSON，
	/// 那条才是权威；这里的候选只服务「未经过 ServerComposition」的进程（测试/审计夹具）。
	/// </summary>
	public static string? FindConfigFile()
	{
		List<string> candidates = new List<string>(6);
		string? overridden = Environment.GetEnvironmentVariable(ConfigEnvironmentVariable);
		if (!string.IsNullOrWhiteSpace(overridden))
		{
			candidates.Add(overridden.Trim());
		}
		candidates.Add(Path.Combine(AppContext.BaseDirectory, "server.json"));
		candidates.Add(Path.Combine(AppContext.BaseDirectory, "config", "server.json"));
		string? devLayout = DevLayoutConfig();
		if (devLayout is not null)
		{
			candidates.Add(devLayout);
		}
		candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "config", "server.json"));
		candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "server.json"));
		foreach (string candidate in candidates)
		{
			if (File.Exists(candidate))
			{
				return candidate;
			}
		}
		return null;
	}

	/// <summary>开发布局：&lt;bin&gt;\..\..\..\..\..\..\config\server.json（与 Program.FindDefaultConfig[2] 同）。</summary>
	private static string? DevLayoutConfig()
	{
		try
		{
			string? baseDirectory = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
			if (string.IsNullOrEmpty(baseDirectory))
			{
				return null;
			}
			return Path.GetFullPath(Path.Combine(baseDirectory, "..", "..", "..", "..", "..", "config", "server.json"));
		}
		catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException)
		{
			return null;
		}
	}
}
