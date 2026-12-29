using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;















































public sealed class Cn115Achievements
{
	/// <summary>PVF 成就目录前缀（实测 6 个文件都在此目录）。</summary>
	public const string Directory = "etc/achievements/";

	public const string ListPath = Directory + "achievements.cos";

	public const string CategoriesPath = Directory + "categories.cos";

	public const string ClearTypePath = Directory + "cleartype.cos";

	public const string LevelGroupsPath = Directory + "levelgroups.cos";

	public const string ReputationPath = Directory + "reputation.cos";

	public const string TargetObjectsPath = Directory + "targetobjects.cos";

	
	public const int ReputationMaximum = 32767;

	private readonly PvfAchievementCatalog catalog;

	private readonly Cn115AchievementSchema schema;

	private readonly IProtocolLog? log;

	public Cn115Achievements(PvfAchievementCatalog catalog, Cn115AchievementSchema schema, IProtocolLog? log = null)
	{
		this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
		this.schema = schema ?? throw new ArgumentNullException(nameof(schema));
		this.log = log;
	}

	public PvfAchievementCatalog Catalog => catalog;

	public Cn115AchievementSchema Schema => schema;

	/// <summary>读一个账号的成就投影（进度 + 台账 + 名望 + 已领取点数）。</summary>
	public AchievementSnapshot Read(long account)
	{
		using SqliteConnection connection = schema.Open();
		return new AchievementSnapshot(
			Progress(connection, account),
			Claims(connection, account),
			Reputation(connection, account),
			Conditions(connection, account));
	}

	public int Reputation(long account)
	{
		using SqliteConnection connection = schema.Open();
		return Reputation(connection, account);
	}

	
	public int SetReputation(long account, int value)
	{
		if (account <= 0)
		{
			throw new InvalidDataException("Achievement reputation requires a positive account");
		}
		if (value < 0 || value > ReputationMaximum)
		{
			throw new InvalidDataException($"Achievement reputation {value} is outside 0..{ReputationMaximum}");
		}
		using SqliteConnection connection = schema.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO account_achievement_setting(account_id, reputation) VALUES($a, $r)
			ON CONFLICT(account_id) DO UPDATE SET reputation = excluded.reputation;
			""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$r", value);
		command.ExecuteNonQuery();
		log?.Write(ProtocolLogLevel.Info, "ACHIEVEMENT", $"reputation account={account} value={value}");
		return value;
	}

	




	public IReadOnlyList<PvfAchievementCatalog.ReputationTier> UnlockedTiers(int reputation)
	{
		return catalog.Reputations.Where(tier => tier.Level <= reputation).ToArray();
	}

	/// <summary>
	/// 记一次触发条件计数（返回累计值）。
	/// <paramref name="condition"/> 必须是 <c>cleartype.cos</c> 里出现过的条件名（大小写不敏感），否则抛
	/// <see cref="InvalidDataException"/> —— 宁可炸也不把拼错的条件名静默吞成 0。
	/// </summary>
	public long Observe(long account, string condition, long amount, string day)
	{
		if (account <= 0)
		{
			throw new InvalidDataException("Achievement observation requires a positive account");
		}
		if (amount == 0)
		{
			throw new ArgumentOutOfRangeException(nameof(amount), "Zero increment is not an observation");
		}
		string key = catalog.NormalizeCondition(condition);
		if (day.Length == 0)
		{
			throw new InvalidDataException("Achievement observation requires a day key");
		}
		using SqliteConnection connection = schema.Open();
		using (SqliteCommand command = connection.CreateCommand())
		{
			command.CommandText = """
				INSERT INTO account_achievement_condition(account_id, condition, amount, day) VALUES($a, $c, MAX($n, 0), $d)
				ON CONFLICT(account_id, condition) DO UPDATE SET
					amount = MAX(account_achievement_condition.amount + $n, 0),
					day = excluded.day;
				""";
			command.Parameters.AddWithValue("$a", account);
			command.Parameters.AddWithValue("$c", key);
			command.Parameters.AddWithValue("$n", amount);
			command.Parameters.AddWithValue("$d", day);
			command.ExecuteNonQuery();
		}
		long total;
		using (SqliteCommand read = connection.CreateCommand())
		{
			// 单独一条命令读回：多语句 + ExecuteScalar 的取值位置依赖驱动实现，不赌这个细节。
			read.CommandText = "SELECT amount FROM account_achievement_condition WHERE account_id = $a AND condition = $c;";
			read.Parameters.AddWithValue("$a", account);
			read.Parameters.AddWithValue("$c", key);
			total = Convert.ToInt64(read.ExecuteScalar(), CultureInfo.InvariantCulture);
		}
		log?.Write(ProtocolLogLevel.Info, "ACHIEVEMENT", $"condition account={account} {key}+{amount} => {total}");
		return total;
	}

	/// <summary>写某条成就的进度值（累积口径由调用方决定；本方法只做「成就必须存在于 PVF」的校验）。</summary>
	public int SetProgress(long account, int achievementId, int progress, DateTimeOffset now)
	{
		if (!catalog.Achievements.TryGetValue(achievementId, out PvfAchievementCatalog.Achievement? definition))
		{
			throw new InvalidDataException($"Achievement {achievementId} is not in {ListPath}");
		}
		if (progress < 0)
		{
			throw new InvalidDataException($"Achievement {achievementId} progress {progress} is negative");
		}
		using SqliteConnection connection = schema.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO account_achievement_progress(account_id, achievement_id, progress, updated_at)
			VALUES($a, $i, $p, $t)
			ON CONFLICT(account_id, achievement_id) DO UPDATE SET progress = excluded.progress, updated_at = excluded.updated_at;
			""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$i", achievementId);
		command.Parameters.AddWithValue("$p", progress);
		command.Parameters.AddWithValue("$t", now.ToUnixTimeSeconds());
		command.ExecuteNonQuery();
		log?.Write(ProtocolLogLevel.Info, "ACHIEVEMENT", $"progress account={account} achievement={definition.Id} value={progress}");
		return progress;
	}

	/// <summary>
	/// 领取一条成就（写 <c>account_achievement_claim</c>，点数取 PVF 定义值）。
	/// 校验链：成就存在 → 等级 ≥ 1 → 进度 &gt; 0 → 该等级未领过。
	/// 不校验「进度是否达到目标值」，因为 PVF 里没有给出目标值列（见类注释「未取证」）。
	/// </summary>
	public AchievementClaim Claim(long account, int achievementId, int level, DateTimeOffset now)
	{
		if (!catalog.Achievements.TryGetValue(achievementId, out PvfAchievementCatalog.Achievement? definition))
		{
			throw new InvalidDataException($"Achievement {achievementId} is not in {ListPath}");
		}
		if (level < 1)
		{
			throw new InvalidDataException($"Achievement {achievementId} claim level {level} is not positive");
		}
		using SqliteConnection connection = schema.Open();
		using (SqliteTransaction transaction = connection.BeginTransaction())
		{
			int progress = Progress(connection, account, achievementId, transaction);
			if (progress <= 0)
			{
				throw new InvalidDataException($"Achievement {achievementId} has no recorded progress");
			}
			using (SqliteCommand claimed = connection.CreateCommand())
			{
				claimed.Transaction = transaction;
				claimed.CommandText = """
					SELECT COUNT(*) FROM account_achievement_claim
					WHERE account_id = $a AND achievement_id = $i AND level = $l;
					""";
				claimed.Parameters.AddWithValue("$a", account);
				claimed.Parameters.AddWithValue("$i", achievementId);
				claimed.Parameters.AddWithValue("$l", level);
				if (Convert.ToInt64(claimed.ExecuteScalar(), CultureInfo.InvariantCulture) != 0L)
				{
					throw new InvalidDataException($"Achievement {achievementId} level {level} is already claimed");
				}
			}
			using (SqliteCommand insert = connection.CreateCommand())
			{
				insert.Transaction = transaction;
				insert.CommandText = """
					INSERT INTO account_achievement_claim(account_id, achievement_id, level, points, claimed_at)
					VALUES($a, $i, $l, $p, $at);
					""";
				insert.Parameters.AddWithValue("$a", account);
				insert.Parameters.AddWithValue("$i", achievementId);
				insert.Parameters.AddWithValue("$l", level);
				insert.Parameters.AddWithValue("$p", definition.Points);
				insert.Parameters.AddWithValue("$at", now.ToString("O", CultureInfo.InvariantCulture));
				insert.ExecuteNonQuery();
			}
			transaction.Commit();
		}
		log?.Write(ProtocolLogLevel.Info, "ACHIEVEMENT", $"claim account={account} achievement={achievementId} level={level} points={definition.Points}");
		return new AchievementClaim(achievementId, level, definition.Points, now.ToUnixTimeSeconds());
	}

	




	public bool DailyAvailable(long account, int achievementId, string day)
	{
		using SqliteConnection connection = schema.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			SELECT COUNT(*) FROM account_achievement_daily
			WHERE account_id = $a AND achievement_id = $i AND day = $d;
			""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$i", achievementId);
		command.Parameters.AddWithValue("$d", day);
		return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0L;
	}

	/// <summary>占用当天名额（配合 <see cref="DailyAvailable"/> 使用，同一天重复调用是幂等的）。</summary>
	public void MarkDaily(long account, int achievementId, string day)
	{
		if (day.Length == 0)
		{
			throw new InvalidDataException("Achievement daily key must not be empty");
		}
		using SqliteConnection connection = schema.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO account_achievement_daily(account_id, achievement_id, day) VALUES($a, $i, $d)
			ON CONFLICT(account_id, achievement_id) DO UPDATE SET day = excluded.day;
			""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$i", achievementId);
		command.Parameters.AddWithValue("$d", day);
		command.ExecuteNonQuery();
	}

	private static int Reputation(SqliteConnection connection, long account)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT reputation FROM account_achievement_setting WHERE account_id = $a;";
		command.Parameters.AddWithValue("$a", account);
		object? value = command.ExecuteScalar();
		return (value == null || value is DBNull) ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
	}

	private static IReadOnlyList<AchievementProgress> Progress(SqliteConnection connection, long account)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			SELECT achievement_id, progress, updated_at FROM account_achievement_progress
			WHERE account_id = $a ORDER BY achievement_id;
			""";
		command.Parameters.AddWithValue("$a", account);
		List<AchievementProgress> rows = new List<AchievementProgress>();
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new AchievementProgress(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt64(2)));
		}
		return rows;
	}

	private static int Progress(SqliteConnection connection, long account, int achievementId, SqliteTransaction transaction)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
			SELECT progress FROM account_achievement_progress WHERE account_id = $a AND achievement_id = $i;
			""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$i", achievementId);
		object? value = command.ExecuteScalar();
		return (value == null || value is DBNull) ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
	}

	private static IReadOnlyList<AchievementClaim> Claims(SqliteConnection connection, long account)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			SELECT achievement_id, level, points, claimed_at FROM account_achievement_claim
			WHERE account_id = $a ORDER BY achievement_id, level;
			""";
		command.Parameters.AddWithValue("$a", account);
		List<AchievementClaim> rows = new List<AchievementClaim>();
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new AchievementClaim(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), ParseUnix(reader.GetString(3))));
		}
		return rows;
	}

	private static IReadOnlyList<AchievementCondition> Conditions(SqliteConnection connection, long account)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			SELECT condition, amount, day FROM account_achievement_condition
			WHERE account_id = $a ORDER BY condition;
			""";
		command.Parameters.AddWithValue("$a", account);
		List<AchievementCondition> rows = new List<AchievementCondition>();
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new AchievementCondition(reader.GetString(0), reader.GetInt64(1), reader.GetString(2)));
		}
		return rows;
	}

	private static long ParseUnix(string text)
	{
		return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset value) ? value.ToUnixTimeSeconds() : 0L;
	}

	public sealed record AchievementProgress(int AchievementId, int Progress, long UpdatedAt);

	public sealed record AchievementClaim(int AchievementId, int Level, int Points, long ClaimedAt);

	public sealed record AchievementCondition(string Condition, long Amount, string Day);

	public sealed record AchievementSnapshot(
		IReadOnlyList<AchievementProgress> Progress,
		IReadOnlyList<AchievementClaim> Claims,
		int Reputation,
		IReadOnlyList<AchievementCondition> Conditions)
	{
		/// <summary>已领取点数合计（<c>account_achievement_claim.points</c> 之和）。</summary>
		public int Points => Claims.Sum(claim => claim.Points);
	}
}







public sealed class Cn115AchievementSchema(string path)
{
	public const string ModuleName = "achievements";

	public const int ModuleVersion = 1;

	public static readonly string[] Tables =
	{
		"account_achievement_progress",
		"account_achievement_claim",
		"account_achievement_daily",
		"account_achievement_setting",
		"account_achievement_condition",
	};

	public string Path { get; } = path;

	public string ConnectionString { get; } = new SqliteConnectionStringBuilder
	{
		DataSource = path,
		Mode = SqliteOpenMode.ReadWriteCreate,
		Cache = SqliteCacheMode.Shared,
		Pooling = true,
	}.ToString();

	public SqliteConnection Open()
	{
		SqliteConnection connection = new SqliteConnection(ConnectionString);
		connection.Open();
		using SqliteCommand pragma = connection.CreateCommand();
		pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
		pragma.ExecuteNonQuery();
		return connection;
	}

	/// <summary>建库 + 幂等迁移；缺表直接抛，不静默降级。</summary>
	public void EnsureCreated()
	{
		string? directory = System.IO.Path.GetDirectoryName(Path);
		if (!string.IsNullOrEmpty(directory))
		{
			Directory.CreateDirectory(directory);
		}
		using SqliteConnection connection = Open();
		using (SqliteCommand create = connection.CreateCommand())
		{
			create.CommandText = Ddl;
			create.ExecuteNonQuery();
		}
		using (SqliteCommand stamp = connection.CreateCommand())
		{
			stamp.CommandText = "INSERT OR REPLACE INTO origin_migration(module, version, applied_at) VALUES($m, $v, $at);";
			stamp.Parameters.AddWithValue("$m", ModuleName);
			stamp.Parameters.AddWithValue("$v", ModuleVersion);
			stamp.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
			stamp.ExecuteNonQuery();
		}
		List<string> missing = new List<string>();
		foreach (string table in Tables)
		{
			using SqliteCommand probe = connection.CreateCommand();
			probe.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name = $n;";
			probe.Parameters.AddWithValue("$n", table);
			if (probe.ExecuteScalar() == null)
			{
				missing.Add(table);
			}
		}
		if (missing.Count != 0)
		{
			throw new InvalidDataException("Achievement schema is missing tables: " + string.Join(", ", missing));
		}
	}

	



	private const string Ddl = """
		CREATE TABLE IF NOT EXISTS origin_migration(module TEXT PRIMARY KEY, version INTEGER NOT NULL, applied_at TEXT NOT NULL);

		CREATE TABLE IF NOT EXISTS account_achievement_progress(
		    account_id INTEGER NOT NULL,
		    achievement_id INTEGER NOT NULL CHECK(achievement_id>0),
		    progress INTEGER NOT NULL CHECK(progress>=0),
		    updated_at INTEGER NOT NULL DEFAULT 0,
		    PRIMARY KEY(account_id,achievement_id));

		CREATE TABLE IF NOT EXISTS account_achievement_claim(
		    account_id INTEGER NOT NULL,
		    achievement_id INTEGER NOT NULL CHECK(achievement_id>0),
		    level INTEGER NOT NULL CHECK(level>0),
		    points INTEGER NOT NULL CHECK(points>=0),
		    claimed_at TEXT NOT NULL,
		    PRIMARY KEY(account_id,achievement_id,level));

		CREATE TABLE IF NOT EXISTS account_achievement_daily(
		    account_id INTEGER NOT NULL,
		    achievement_id INTEGER NOT NULL CHECK(achievement_id>0),
		    day TEXT NOT NULL,
		    PRIMARY KEY(account_id,achievement_id));

		CREATE TABLE IF NOT EXISTS account_achievement_setting(
		    account_id INTEGER PRIMARY KEY,
		    reputation INTEGER NOT NULL CHECK(reputation BETWEEN 0 AND 32767));

		CREATE TABLE IF NOT EXISTS account_achievement_condition(
		    account_id INTEGER NOT NULL,
		    condition TEXT NOT NULL CHECK(length(condition) BETWEEN 1 AND 64),
		    amount INTEGER NOT NULL CHECK(amount>=0),
		    day TEXT NOT NULL CHECK(length(day) BETWEEN 1 AND 32),
		    PRIMARY KEY(account_id,condition));
		""";
}

/// <summary>
/// <c>etc/achievements/*.cos</c> 的目录层。构造即全量校验，任何一条不成立就抛 <see cref="InvalidDataException"/>。
/// </summary>
public sealed class PvfAchievementCatalog
{
	/// <summary>成就定义。<see cref="Raw"/> 保留整行原始格（第 0/1 格已被拆出来），语义未取证的列不要二次解释。</summary>
	public sealed record Achievement(int Id, int Points, string Detail, string Title, string[] Raw, int? Trailing);

	/// <summary>分类：<c>[no]</c> / <c>[name]</c> / <c>[explain]</c> / <c>[basic]</c> / <c>[sub categories]</c>。</summary>
	public sealed record Category(int No, string Name, string Explain, int LevelGroup, SubCategory[] SubCategories);

	/// <summary>子分类行：3 格（子分类号、等级组号、名字）。</summary>
	public sealed record SubCategory(int No, int LevelGroup, string Name);

	/// <summary>名望档：等级 + 三列里唯一的非零成就 id + 标题/说明。</summary>
	public sealed record ReputationTier(int Level, int AchievementId, string Title, string Explain);

	/// <summary>触发条件定义：id + 反引号里的条件名 + 其余整数格（原样）。</summary>
	public sealed record ClearType(int Id, string Condition, int[] Values);

	/// <summary>等级组：<c>[no]</c> + 每行原始整数（列语义未取证）。</summary>
	public sealed record LevelGroup(int No, int[][] Values);

	/// <summary>条件名集合（小写、去重、排序），供 <see cref="NormalizeCondition"/> 校验。</summary>
	public FrozenSet<string> Conditions { get; }

	public FrozenDictionary<int, Achievement> Achievements { get; }

	public FrozenDictionary<int, Category> Categories { get; }

	public IReadOnlyList<ReputationTier> Reputations { get; }

	public FrozenDictionary<int, ClearType> ClearTypes { get; }

	public FrozenDictionary<int, LevelGroup> LevelGroups { get; }

	public FrozenDictionary<int, int[]> TargetObjects { get; }

	/// <summary>分类等级标题（<c>[category level title]</c>：等级 → 本地化键）。</summary>
	public FrozenDictionary<int, string> CategoryLevelTitles { get; }

	/// <summary><c>[impossible achievement]</c> 列出的成就 id（PVF 自己声明「不可能达成」）。</summary>
	public FrozenSet<int> Impossible { get; }

	/// <summary><c>[unusable proceed achievement]</c> 列出的成就 id。</summary>
	public FrozenSet<int> UnusableProceed { get; }

	/// <summary>源文件指纹（由调用方给 PVF fingerprint，长度必须 64 位十六进制）。</summary>
	public string Fingerprint { get; }

	public PvfAchievementCatalog(Func<string, string> readText, string pvfFingerprint)
	{
		ArgumentNullException.ThrowIfNull(readText);
		if (pvfFingerprint.Length != 64 || !pvfFingerprint.All(Uri.IsHexDigit))
		{
			throw Bad("PVF fingerprint");
		}
		Fingerprint = pvfFingerprint;

		IReadOnlyList<PvfTextSections.Node> list = PvfTextSections.Read(readText(Cn115Achievements.ListPath));
		PvfTextSections.Node listNode = First(list, "achievement list");
		Dictionary<int, Achievement> achievements = new Dictionary<int, Achievement>();
		foreach (string[] row in listNode.Rows)
		{
			if (row.Length < 12)
			{
				throw Bad("achievement row width " + row.Length);
			}
			int id = PvfTextSections.Int(row, 0, "achievement id");
			int points = PvfTextSections.Int(row, 1, "achievement points");
			if (id <= 0 || points < 0)
			{
				throw Bad("achievement id/points");
			}
			if (!achievements.TryAdd(id, new Achievement(
				id,
				points,
				row[6],
				row[11],
				row,
				row.Length > 12 ? PvfTextSections.Int(row, 12, "achievement trailing") : null)))
			{
				throw Bad("duplicate achievement " + id);
			}
		}
		if (achievements.Count == 0)
		{
			throw Bad("empty achievement list");
		}
		Achievements = achievements.ToFrozenDictionary();

		IReadOnlyList<PvfTextSections.Node> categories = PvfTextSections.Read(readText(Cn115Achievements.CategoriesPath));
		PvfTextSections.Node categoryRoot = First(categories, "categories");
		List<Category> categoryRows = new List<Category>();
		foreach (PvfTextSections.Node node in categoryRoot.Descendants("category"))
		{
			int no = Single(node, "no", "category no");
			int levelGroup = Single(node, "basic", "category basic");
			string name = Text(node, "name");
			string explain = Text(node, "explain");
			PvfTextSections.Node? subs = node.Child("sub categories");
			List<SubCategory> subRows = new List<SubCategory>();
			if (subs != null)
			{
				foreach (string[] row in subs.Rows)
				{
					if (row.Length != 3)
					{
						throw Bad("sub category width " + row.Length);
					}
					subRows.Add(new SubCategory(
						PvfTextSections.Int(row, 0, "sub category no"),
						PvfTextSections.Int(row, 1, "sub category level group"),
						row[2]));
				}
			}
			categoryRows.Add(new Category(no, name, explain, levelGroup, subRows.ToArray()));
		}
		if (categoryRows.Count == 0)
		{
			throw Bad("empty category table");
		}
		if (categoryRows.Select(category => category.No).Distinct().Count() != categoryRows.Count)
		{
			throw Bad("duplicate category no");
		}
		Categories = categoryRows.ToFrozenDictionary(category => category.No);

		PvfTextSections.Node reputationNode = First(PvfTextSections.Read(readText(Cn115Achievements.ReputationPath)), "reputation data");
		List<ReputationTier> reputationRows = new List<ReputationTier>();
		foreach (string[] row in reputationNode.Rows)
		{
			if (row.Length != 6)
			{
				throw Bad("reputation row width " + row.Length);
			}
			int level = PvfTextSections.Int(row, 0, "reputation level");
			int a = PvfTextSections.Int(row, 1, "reputation column 1");
			int b = PvfTextSections.Int(row, 2, "reputation column 2");
			int c = PvfTextSections.Int(row, 3, "reputation column 3");
			int nonZero = (a != 0 ? 1 : 0) + (b != 0 ? 1 : 0) + (c != 0 ? 1 : 0);
			// 实测 58/58 行恰有一个非零；这条不变量就是本表唯一可用的结构事实，破坏了必须炸。
			if (level <= 0 || nonZero != 1)
			{
				throw Bad("reputation row invariant");
			}
			int achievement = (a != 0) ? a : ((b != 0) ? b : c);
			reputationRows.Add(new ReputationTier(level, achievement, row[4], row[5]));
		}
		if (reputationRows.Count == 0 || reputationRows.Select(tier => tier.Level).Distinct().Count() != reputationRows.Count)
		{
			throw Bad("reputation table duplicate or empty");
		}
		Reputations = reputationRows.OrderBy(tier => tier.Level).ToArray();

		PvfTextSections.Node clearTypeNode = First(PvfTextSections.Read(readText(Cn115Achievements.ClearTypePath)), "achievement clear type");
		Dictionary<int, ClearType> clearTypes = new Dictionary<int, ClearType>();
		HashSet<string> conditions = new HashSet<string>(StringComparer.Ordinal);
		foreach (string[] row in clearTypeNode.Rows)
		{
			if (row.Length < 3)
			{
				throw Bad("clear type row width " + row.Length);
			}
			int id = PvfTextSections.Int(row, 0, "clear type id");
			string condition = row[1].Trim().ToLowerInvariant();
			if (condition.Length == 0)
			{
				throw Bad("clear type condition");
			}
			int[] values = new int[row.Length - 2];
			for (int i = 0; i < values.Length; i++)
			{
				values[i] = PvfTextSections.Int(row, i + 2, "clear type value");
			}
			if (!clearTypes.TryAdd(id, new ClearType(id, condition, values)))
			{
				throw Bad("duplicate clear type " + id);
			}
			conditions.Add(condition);
		}
		if (clearTypes.Count == 0)
		{
			throw Bad("empty clear type table");
		}
		ClearTypes = clearTypes.ToFrozenDictionary();
		Conditions = conditions.ToFrozenSet(StringComparer.Ordinal);

		PvfTextSections.Node groupRoot = First(PvfTextSections.Read(readText(Cn115Achievements.LevelGroupsPath)), "level group");
		Dictionary<int, LevelGroup> groups = new Dictionary<int, LevelGroup>();
		foreach (PvfTextSections.Node node in groupRoot.Descendants("level"))
		{
			int no = Single(node, "no", "level group no");
			PvfTextSections.Node? values = node.Child("value");
			if (values == null || values.Rows.Count == 0)
			{
				throw Bad("level group " + no + " without values");
			}
			int[][] rows = new int[values.Rows.Count][];
			for (int i = 0; i < rows.Length; i++)
			{
				string[] row = values.Rows[i];
				int[] parsed = new int[row.Length];
				for (int k = 0; k < row.Length; k++)
				{
					parsed[k] = PvfTextSections.Int(row, k, "level group value");
				}
				rows[i] = parsed;
			}
			if (!groups.TryAdd(no, new LevelGroup(no, rows)))
			{
				throw Bad("duplicate level group " + no);
			}
		}
		if (groups.Count == 0)
		{
			throw Bad("empty level group table");
		}
		LevelGroups = groups.ToFrozenDictionary();

		PvfTextSections.Node targetRoot = First(PvfTextSections.Read(readText(Cn115Achievements.TargetObjectsPath)), "target objects");
		Dictionary<int, int[]> targets = new Dictionary<int, int[]>();
		foreach (PvfTextSections.Node node in targetRoot.Descendants("object"))
		{
			int no = Single(node, "no", "target object no");
			PvfTextSections.Node? values = node.Child("values");
			if (values == null || values.Rows.Count == 0)
			{
				throw Bad("target object " + no + " values");
			}
			// [values] 是「一个 id 一组目标」，实测 1..170 行不等（单个 object 可以挂上百个目标）。
			List<int> flattened = new List<int>();
			foreach (string[] row in values.Rows)
			{
				for (int k = 0; k < row.Length; k++)
				{
					flattened.Add(PvfTextSections.Int(row, k, "target object value"));
				}
			}
			if (!targets.TryAdd(no, flattened.ToArray()))
			{
				throw Bad("duplicate target object " + no);
			}
		}
		TargetObjects = targets.ToFrozenDictionary();

		Dictionary<int, string> levelTitles = new Dictionary<int, string>();
		PvfTextSections.Node titleNode = First(list, "category level title");
		foreach (string[] row in titleNode.Rows)
		{
			if (row.Length != 2)
			{
				throw Bad("category level title width " + row.Length);
			}
			int level = PvfTextSections.Int(row, 0, "category level");
			if (!levelTitles.TryAdd(level, row[1]))
			{
				throw Bad("duplicate category level " + level);
			}
		}
		CategoryLevelTitles = levelTitles.ToFrozenDictionary();

		Impossible = Ids(First(list, "impossible achievement"));
		UnusableProceed = Ids(First(list, "unusable proceed achievement"));
	}

	/// <summary>条件名归一化 + 存在性校验（不存在直接抛）。</summary>
	public string NormalizeCondition(string condition)
	{
		if (string.IsNullOrWhiteSpace(condition))
		{
			throw new InvalidDataException("Achievement condition must not be empty");
		}
		string key = condition.Trim().ToLowerInvariant();
		if (!Conditions.Contains(key))
		{
			throw new InvalidDataException($"Achievement condition '{condition}' is not declared in {Cn115Achievements.ClearTypePath}");
		}
		return key;
	}

	/// <summary>某条成就落在哪些分类里（按分类号排序；子分类也算命中）。</summary>
	public int[] CategoriesOf(int achievementId)
	{
		if (!Achievements.ContainsKey(achievementId))
		{
			throw new InvalidDataException($"Achievement {achievementId} is not in {Cn115Achievements.ListPath}");
		}
		List<int> hits = new List<int>();
		foreach (Category category in Categories.Values.OrderBy(category => category.No))
		{
			if (category.No == achievementId || category.SubCategories.Any(sub => sub.No == achievementId))
			{
				hits.Add(category.No);
			}
		}
		return hits.ToArray();
	}

	private static PvfTextSections.Node First(IReadOnlyList<PvfTextSections.Node> roots, string name)
	{
		// 用 DFS 而不是只看顶层：PVF 的区块可能被隐式闭合写法顶成子节点（见 PvfTextSections.Read 注释），
		// 按名字全局找才不会因为嵌套深度变化而漏读。
		foreach (PvfTextSections.Node node in PvfTextSections.FindAll(roots, name))
		{
			return node;
		}
		throw new InvalidDataException($"PVF text is missing section [{name}]");
	}

	private static int Single(PvfTextSections.Node node, string child, string what)
	{
		PvfTextSections.Node? section = node.Child(child);
		if (section == null || section.Rows.Count != 1 || section.Rows[0].Length != 1)
		{
			throw new InvalidDataException($"PVF field '{what}' is missing or not a single integer");
		}
		return PvfTextSections.Int(section.Rows[0], 0, what);
	}

	private static string Text(PvfTextSections.Node node, string child)
	{
		PvfTextSections.Node? section = node.Child(child);
		if (section == null || section.Rows.Count != 1 || section.Rows[0].Length != 1)
		{
			throw new InvalidDataException($"PVF field '{child}' is missing or not a single text cell");
		}
		return section.Rows[0][0];
	}

	private static FrozenSet<int> Ids(PvfTextSections.Node node)
	{
		HashSet<int> ids = new HashSet<int>();
		foreach (string[] row in node.Rows)
		{
			ids.Add(PvfTextSections.Int(row, 0, node.Name));
		}
		return ids.ToFrozenSet();
	}

	private static InvalidDataException Bad(string what)
	{
		return new InvalidDataException("Invalid achievement catalog: " + what);
	}
}
