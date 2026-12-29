using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;



















































public sealed class Cn115BoostUpPass
{
	/// <summary>档 A 的标记值（PVF 三份实测恒 0）。</summary>
	public const int SlotA = 0;

	/// <summary>档 B 的标记值（PVF 三份实测恒 1）。</summary>
	public const int SlotB = 1;

	private readonly PvfBoostUpPassCatalog catalog;

	private readonly Cn115BoostUpPassSchema schema;

	private readonly IProtocolLog? log;

	public Cn115BoostUpPass(PvfBoostUpPassCatalog catalog, Cn115BoostUpPassSchema schema, IProtocolLog? log = null)
	{
		this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
		this.schema = schema ?? throw new ArgumentNullException(nameof(schema));
		this.log = log;
	}

	public PvfBoostUpPassCatalog Catalog => catalog;

	public Cn115BoostUpPassSchema Schema => schema;

	/// <summary>读一个账号在**当前活动**下的状态；活动期外返回 null（不是空状态）。</summary>
	public PassState? Read(long account, DateTimeOffset now)
	{
		PvfBoostUpPassEdition? edition = catalog.Active(now);
		if (edition == null)
		{
			return null;
		}
		using SqliteConnection connection = schema.Open();
		PassRow row = Row(connection, account, edition.Key);
		int level = edition.LevelOf(row.Experience);
		HashSet<(int Level, int Slot)> claims = Claims(connection, account, edition.Key);
		List<ClaimOption> options = new List<ClaimOption>();
		foreach (PvfBoostUpPassEdition.LevelReward reward in edition.LevelRewards)
		{
			foreach (PvfBoostUpPassEdition.RewardSlot slot in reward.Slots)
			{
				options.Add(new ClaimOption(
					reward.Level,
					slot.Flag,
					slot.Item,
					slot.Count,
					reward.Level <= level && !claims.Contains((reward.Level, slot.Flag))));
			}
		}
		return new PassState(edition.Key, row.Experience, level, edition.LevelCap, row.CertificateUsed, options, claims.Select(key => (key.Level, key.Slot)).OrderBy(pair => pair.Level).ThenBy(pair => pair.Slot).ToArray());
	}

	/// <summary>
	/// 加成长经验（任务/通关结算调用）。活动期外抛异常；换活动会把经验归零（不同活动的经验不通用）。
	/// 经验上限 = 升到满级所需的总量（<see cref="PvfBoostUpPassEdition.MaximumExperience"/>）。
	/// </summary>
	public PassState Award(long account, DateTimeOffset now, int points)
	{
		if (account <= 0)
		{
			throw new InvalidDataException("Boost up pass award requires a positive account");
		}
		if (points <= 0)
		{
			throw new InvalidDataException($"Boost up pass award must be positive, got {points}");
		}
		PvfBoostUpPassEdition edition = catalog.Active(now) ?? throw new InvalidDataException("No boost up pass edition is active");
		using SqliteConnection connection = schema.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		PassRow row = Row(connection, account, edition.Key, transaction);
		int experience = (int)Math.Min((long)row.Experience + points, edition.MaximumExperience);
		int revision = row.Revision + 1;
		using (SqliteCommand write = connection.CreateCommand())
		{
			write.Transaction = transaction;
			write.CommandText = """
				INSERT INTO account_boostup_pass(account_id, edition, experience, certificate_used, revision)
				VALUES($a, $e, $x, $c, $r)
				ON CONFLICT(account_id) DO UPDATE SET
					edition = excluded.edition, experience = excluded.experience, revision = excluded.revision;
				""";
			write.Parameters.AddWithValue("$a", account);
			write.Parameters.AddWithValue("$e", edition.Key);
			write.Parameters.AddWithValue("$x", experience);
			write.Parameters.AddWithValue("$c", row.CertificateUsed);
			write.Parameters.AddWithValue("$r", revision);
			write.ExecuteNonQuery();
		}
		transaction.Commit();
		log?.Write(ProtocolLogLevel.Info, "BOOSTUPPASS", $"account={account} edition={edition.Key} +{points} => {experience} level={edition.LevelOf(experience)}");
		return Read(account, now) ?? throw new InvalidOperationException("Boost up pass state vanished after award");
	}

	/// <summary>
	/// 标记「已持有通行证证书」。证书道具本身的扣除由宿主背包做（<paramref name="certificateItem"/>
	/// 必须等于 PVF 的 <c>[certificate index]</c>，对不上就抛，避免记错道具）。
	/// </summary>
	public void MarkCertificate(long account, DateTimeOffset now, int certificateItem)
	{
		PvfBoostUpPassEdition edition = catalog.Active(now) ?? throw new InvalidDataException("No boost up pass edition is active");
		if (certificateItem != edition.CertificateItem)
		{
			throw new InvalidDataException($"Certificate item {certificateItem} is not the PVF certificate {edition.CertificateItem} for {edition.Key}");
		}
		using SqliteConnection connection = schema.Open();
		PassRow row = Row(connection, account, edition.Key);
		using SqliteCommand write = connection.CreateCommand();
		write.CommandText = """
			INSERT INTO account_boostup_pass(account_id, edition, experience, certificate_used, revision)
			VALUES($a, $e, $x, 1, $r)
			ON CONFLICT(account_id) DO UPDATE SET certificate_used = 1, revision = account_boostup_pass.revision + 1;
			""";
		write.Parameters.AddWithValue("$a", account);
		write.Parameters.AddWithValue("$e", edition.Key);
		write.Parameters.AddWithValue("$x", row.Experience);
		write.Parameters.AddWithValue("$r", row.Revision + 1);
		write.ExecuteNonQuery();
		log?.Write(ProtocolLogLevel.Info, "BOOSTUPPASS", $"account={account} edition={edition.Key} certificate={certificateItem} marked");
	}

	/// <summary>
	/// 领一级的某一档奖励。校验链：活动期内 → 该级存在该档 → 已到该级 → 未领过。
	/// 返回要投递的 (item, count)，投递本身走宿主。
	/// </summary>
	public ClaimReceipt Claim(long account, DateTimeOffset now, int level, int slot)
	{
		PvfBoostUpPassEdition edition = catalog.Active(now) ?? throw new InvalidDataException("No boost up pass edition is active");
		PvfBoostUpPassEdition.LevelReward reward = edition.LevelRewards.SingleOrDefault(entry => entry.Level == level)
			?? throw new InvalidDataException($"Boost up pass {edition.Key} has no level {level}");
		PvfBoostUpPassEdition.RewardSlot picked = reward.Slots.SingleOrDefault(entry => entry.Flag == slot)
			?? throw new InvalidDataException($"Boost up pass level {level} has no slot {slot}");
		if (picked.Item == 0 || picked.Count == 0)
		{
			throw new InvalidDataException($"Boost up pass level {level} slot {slot} is empty in PVF");
		}
		using SqliteConnection connection = schema.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		PassRow row = Row(connection, account, edition.Key, transaction);
		int reached = edition.LevelOf(row.Experience);
		if (level > reached)
		{
			throw new InvalidDataException($"Boost up pass level {level} is not reached (current {reached})");
		}
		using (SqliteCommand probe = connection.CreateCommand())
		{
			probe.Transaction = transaction;
			probe.CommandText = """
				SELECT COUNT(*) FROM account_boostup_pass_claim
				WHERE account_id = $a AND edition = $e AND level = $l AND slot = $s;
				""";
			probe.Parameters.AddWithValue("$a", account);
			probe.Parameters.AddWithValue("$e", edition.Key);
			probe.Parameters.AddWithValue("$l", level);
			probe.Parameters.AddWithValue("$s", slot);
			if (Convert.ToInt64(probe.ExecuteScalar(), CultureInfo.InvariantCulture) != 0L)
			{
				throw new InvalidDataException($"Boost up pass level {level} slot {slot} is already claimed");
			}
		}
		using (SqliteCommand insert = connection.CreateCommand())
		{
			insert.Transaction = transaction;
			insert.CommandText = """
				INSERT INTO account_boostup_pass_claim(account_id, edition, level, slot, claimed_at)
				VALUES($a, $e, $l, $s, $at);
				""";
			insert.Parameters.AddWithValue("$a", account);
			insert.Parameters.AddWithValue("$e", edition.Key);
			insert.Parameters.AddWithValue("$l", level);
			insert.Parameters.AddWithValue("$s", slot);
			insert.Parameters.AddWithValue("$at", now.ToUnixTimeSeconds());
			insert.ExecuteNonQuery();
		}
		transaction.Commit();
		log?.Write(ProtocolLogLevel.Info, "BOOSTUPPASS", $"account={account} edition={edition.Key} claim level={level} slot={slot} item={picked.Item} x{picked.Count}");
		return new ClaimReceipt(edition.Key, level, slot, picked.Item, picked.Count);
	}

	private static PassRow Row(SqliteConnection connection, long account, string edition, SqliteTransaction? transaction = null)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT edition, experience, certificate_used, revision FROM account_boostup_pass WHERE account_id = $a;";
		command.Parameters.AddWithValue("$a", account);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return new PassRow(edition, 0, false, 0);
		}
		string stored = reader.GetString(0);
		// 活动换了就把经验清零：不同活动的经验在 PVF 里没有可比性（各自一套 exp table）。
		bool sameEdition = string.Equals(stored, edition, StringComparison.Ordinal);
		return new PassRow(edition, sameEdition ? reader.GetInt32(1) : 0, sameEdition && reader.GetInt32(2) != 0, sameEdition ? reader.GetInt32(3) : 0);
	}

	private static HashSet<(int Level, int Slot)> Claims(SqliteConnection connection, long account, string edition)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT level, slot FROM account_boostup_pass_claim WHERE account_id = $a AND edition = $e;";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$e", edition);
		HashSet<(int, int)> rows = new HashSet<(int, int)>();
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add((reader.GetInt32(0), reader.GetInt32(1)));
		}
		return rows;
	}

	private readonly record struct PassRow(string Edition, int Experience, bool CertificateUsed, int Revision);

	/// <summary>一档可领/已领的奖励。</summary>
	public sealed record ClaimOption(int Level, int Slot, int Item, int Count, bool Available);

	/// <summary>一个账号在当前活动下的完整投影。</summary>
	public sealed record PassState(
		string Edition,
		int Experience,
		int Level,
		int LevelCap,
		bool CertificateUsed,
		IReadOnlyList<ClaimOption> Options,
		(int Level, int Slot)[] Claimed);

	public sealed record ClaimReceipt(string Edition, int Level, int Slot, int Item, int Count);
}


public sealed class Cn115BoostUpPassSchema(string path)
{
	public const string ModuleName = "boostup_pass";

	public const int ModuleVersion = 1;

	public static readonly string[] Tables = { "account_boostup_pass", "account_boostup_pass_claim" };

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
			throw new InvalidDataException("Boost up pass schema is missing tables: " + string.Join(", ", missing));
		}
	}

	/// <summary>一个账号同时只挂一个活动（<c>edition</c> 是 PK 之外的单列），换活动即整行改写。</summary>
	private const string Ddl = """
		CREATE TABLE IF NOT EXISTS origin_migration(module TEXT PRIMARY KEY, version INTEGER NOT NULL, applied_at TEXT NOT NULL);

		CREATE TABLE IF NOT EXISTS account_boostup_pass(
		    account_id INTEGER PRIMARY KEY,
		    edition TEXT NOT NULL CHECK(length(edition) BETWEEN 1 AND 128),
		    experience INTEGER NOT NULL CHECK(experience >= 0),
		    certificate_used INTEGER NOT NULL DEFAULT 0 CHECK(certificate_used IN (0,1)),
		    revision INTEGER NOT NULL CHECK(revision >= 0));

		CREATE TABLE IF NOT EXISTS account_boostup_pass_claim(
		    account_id INTEGER NOT NULL,
		    edition TEXT NOT NULL,
		    level INTEGER NOT NULL CHECK(level BETWEEN 1 AND 255),
		    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 31),
		    claimed_at INTEGER NOT NULL CHECK(claimed_at >= 0),
		    PRIMARY KEY(account_id, edition, level, slot));
		""";
}

/// <summary>一份 <c>boostuppass.etc</c>（一个活动期）。</summary>
public sealed class PvfBoostUpPassEdition
{
	/// <summary>一档奖励：<see cref="Flag"/> 是 PVF 里那一列标记（实测恒 0 或 1）。</summary>
	public sealed record RewardSlot(int Flag, int Item, int Count);

	/// <summary>一级的两档奖励；<see cref="Slots"/> 恒为 2 项（PVF 每行 7 格）。</summary>
	public sealed record LevelReward(int Level, RewardSlot[] Slots);

	/// <summary>一条任务：名字、成长经验、目标 id（数量与 PVF 第三列逐行对齐）。</summary>
	public sealed record Mission(string Name, int Points, int[] Targets);

	/// <summary>raid 额外奖励（6 格一组）：副本、难度、物品、数量、两个邮件码。</summary>
	public sealed record RaidExtraReward(int Dungeon, int Difficulty, int Item, int Count, string FirstMail, string SecondMail);

	/// <summary>半 raid 额外奖励（5 格一组）：副本、物品、数量、两个邮件码。</summary>
	public sealed record SemiRaidExtraReward(int Dungeon, int Item, int Count, string FirstMail, string SecondMail);

	/// <summary>活动标识：取路径里 <c>_boostuppass</c> 的父目录名（如 <c>0910_boostuppass</c>），落库用它做 key。</summary>
	public string Key { get; }

	public string Path { get; }

	public DateTimeOffset Start { get; }

	public DateTimeOffset End { get; }

	public string MainXui { get; }

	public string InstantGuideXui { get; }

	public string SplashXui { get; }

	public int CertificateItem { get; }

	public int CertificateIpg { get; }

	public int? VariousBuffIndex { get; }

	public (int Item, int Count) PurchaseReward { get; }

	public string[] PurchaseMail { get; }

	public string[] LevelRewardMail { get; }

	public (int Flag, int Item, int Count, string FirstMail, string SecondMail)[] LoginRewards { get; }

	public Mission[] Missions { get; }

	public IReadOnlyList<LevelReward> LevelRewards { get; }

	public RaidExtraReward[] RaidExtraRewards { get; }

	public SemiRaidExtraReward[] SemiRaidExtraRewards { get; }

	/// <summary>等级 → 升到下一级所需经验的行（按等级升序，末项经验恒 0）。</summary>
	public IReadOnlyList<(int Level, int Experience)> ExperienceTable { get; }

	public int LevelCap => ExperienceTable[^1].Level;

	/// <summary>升到满级所需的经验总量（= 除末项外所有阈值之和）。</summary>
	public int MaximumExperience { get; }

	public PvfBoostUpPassEdition(string path, string text)
	{
		Path = path;
		Key = KeyOf(path);
		IReadOnlyList<PvfTextSections.Node> roots = PvfTextSections.Read(text);

		string[] period = Row(roots, "event period", 2);
		Start = PvfTextSections.Date(period, 0, "event period start");
		End = PvfTextSections.Date(period, 1, "event period end");
		if (End <= Start)
		{
			throw Bad("event period is not a positive window");
		}

		MainXui = Cell(roots, "main xui path");
		InstantGuideXui = Cell(roots, "instant guide xui path");
		SplashXui = Cell(roots, "splash xui path");
		CertificateItem = Number(roots, "certificate index");
		CertificateIpg = Number(roots, "certificate ipg num");
		string? buff = OptionalNumber(roots, "various buff index");
		VariousBuffIndex = buff == null ? null : int.Parse(buff, CultureInfo.InvariantCulture);
		if (CertificateItem <= 0 || CertificateIpg <= 0)
		{
			throw Bad("certificate index/ipg");
		}

		string[] purchase = Row(roots, "purchase reward", 2);
		PurchaseReward = (PvfTextSections.Int(purchase, 0, "purchase reward item"), PvfTextSections.Int(purchase, 1, "purchase reward count"));
		if (PurchaseReward.Item <= 0 || PurchaseReward.Count <= 0)
		{
			throw Bad("purchase reward");
		}
		PurchaseMail = Cells(roots, "purchase reward postal info");
		LevelRewardMail = Cells(roots, "level reward postal info");

		string[] login = Row(roots, "login reward", 10);
		LoginRewards = new (int, int, int, string, string)[2];
		for (int i = 0; i < 2; i++)
		{
			int at = i * 5;
			int flag = PvfTextSections.Int(login, at, "login reward flag");
			int item = PvfTextSections.Int(login, at + 1, "login reward item");
			int count = PvfTextSections.Int(login, at + 2, "login reward count");
			if (item <= 0 || count <= 0)
			{
				throw Bad("login reward item/count");
			}
			LoginRewards[i] = (flag, item, count, login[at + 3], login[at + 4]);
		}

		List<Mission> missions = new List<Mission>();
		foreach (PvfTextSections.Node node in PvfTextSections.FindAll(roots, "mission"))
		{
			foreach (string[] row in node.Rows)
			{
				if (row.Length < 3)
				{
					throw Bad("mission row width " + row.Length);
				}
				string name = row[0];
				int points = PvfTextSections.Int(row, 1, "mission points");
				int targetCount = PvfTextSections.Int(row, 2, "mission target count");
				if (name.Length == 0 || points <= 0 || targetCount < 0)
				{
					throw Bad("mission name/points/count");
				}
				// 硬不变量：第三列就是后续 id 的个数（0108/0611/0910 全部行实测成立）。
				if (row.Length - 3 != targetCount)
				{
					throw Bad($"mission '{name}' declares {targetCount} targets but carries {row.Length - 3}");
				}
				int[] targets = new int[targetCount];
				for (int i = 0; i < targetCount; i++)
				{
					targets[i] = PvfTextSections.Int(row, 3 + i, "mission target");
				}
				missions.Add(new Mission(name, points, targets));
			}
		}
		if (missions.Count == 0)
		{
			throw Bad("no mission");
		}
		Missions = missions.ToArray();

		List<LevelReward> rewards = new List<LevelReward>();
		foreach (PvfTextSections.Node node in PvfTextSections.FindAll(roots, "level reward"))
		{
			foreach (string[] row in node.Rows)
			{
				if (row.Length != 7)
				{
					throw Bad("level reward width " + row.Length);
				}
				int level = PvfTextSections.Int(row, 0, "level reward level");
				int flagA = PvfTextSections.Int(row, 1, "level reward flag A");
				int itemA = PvfTextSections.Int(row, 2, "level reward item A");
				int countA = PvfTextSections.Int(row, 3, "level reward count A");
				int flagB = PvfTextSections.Int(row, 4, "level reward flag B");
				int itemB = PvfTextSections.Int(row, 5, "level reward item B");
				int countB = PvfTextSections.Int(row, 6, "level reward count B");
				if (level <= 0 || flagA != Cn115BoostUpPass.SlotA || flagB != Cn115BoostUpPass.SlotB || itemA <= 0 || itemB <= 0 || countA <= 0 || countB <= 0)
				{
					throw Bad("level reward row " + level);
				}
				rewards.Add(new LevelReward(level, new[]
				{
					new RewardSlot(flagA, itemA, countA),
					new RewardSlot(flagB, itemB, countB),
				}));
			}
		}
		LevelRewards = rewards.OrderBy(reward => reward.Level).ToArray();

		string[] exp = Row(roots, "exp table", 40);
		List<(int Level, int Experience)> table = new List<(int, int)>();
		for (int i = 0; i < 20; i++)
		{
			int level = PvfTextSections.Int(exp, i * 2, "exp table level");
			int experience = PvfTextSections.Int(exp, i * 2 + 1, "exp table value");
			if (level != i + 1 || experience < 0)
			{
				throw Bad("exp table is not 1..20 in order");
			}
			if (i == 19 && experience != 0)
			{
				throw Bad("exp table does not terminate at level 20 with 0");
			}
			table.Add((level, experience));
		}
		ExperienceTable = table;
		MaximumExperience = table.Take(19).Sum(entry => entry.Experience);
		if (LevelRewards.Count != table.Count)
		{
			throw Bad($"level rewards {LevelRewards.Count} do not match level cap {table.Count}");
		}
		for (int i = 0; i < table.Count; i++)
		{
			if (LevelRewards[i].Level != table[i].Level)
			{
				throw Bad("level rewards are not 1..N contiguous");
			}
		}

		RaidExtraRewards = Groups(roots, "raid extra reward", 6, (row, at) => new RaidExtraReward(
			PvfTextSections.Int(row, at, "raid extra dungeon"),
			PvfTextSections.Int(row, at + 1, "raid extra difficulty"),
			PvfTextSections.Int(row, at + 2, "raid extra item"),
			PvfTextSections.Int(row, at + 3, "raid extra count"),
			row[at + 4],
			row[at + 5]));
		SemiRaidExtraRewards = Groups(roots, "semi raid extra reward", 5, (row, at) => new SemiRaidExtraReward(
			PvfTextSections.Int(row, at, "semi raid extra dungeon"),
			PvfTextSections.Int(row, at + 1, "semi raid extra item"),
			PvfTextSections.Int(row, at + 2, "semi raid extra count"),
			row[at + 3],
			row[at + 4]));
	}

	/// <summary>活动期是否覆盖 <paramref name="now"/>（闭区间，两端都按东八区解释）。</summary>
	public bool Covers(DateTimeOffset now)
	{
		return now >= Start && now <= End;
	}

	/// <summary>经验 → 等级：从 1 级开始逐级扣阈值，到 20 级封顶。</summary>
	public int LevelOf(int experience)
	{
		if (experience < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(experience), "Experience must not be negative");
		}
		int level = 1;
		int remaining = experience;
		for (int i = 0; i < ExperienceTable.Count - 1; i++)
		{
			if (remaining < ExperienceTable[i].Experience)
			{
				break;
			}
			remaining -= ExperienceTable[i].Experience;
			level++;
		}
		return level;
	}

	private static T[] Groups<T>(IReadOnlyList<PvfTextSections.Node> roots, string name, int width, Func<string[], int, T> build)
	{
		List<T> items = new List<T>();
		foreach (PvfTextSections.Node node in PvfTextSections.FindAll(roots, name))
		{
			foreach (string[] row in node.Rows)
			{
				if (row.Length % width != 0)
				{
					throw Bad($"[{name}] row of {row.Length} cells is not a multiple of {width}");
				}
				for (int at = 0; at < row.Length; at += width)
				{
					items.Add(build(row, at));
				}
			}
		}
		return items.ToArray();
	}

	private static string KeyOf(string path)
	{
		string? directory = System.IO.Path.GetDirectoryName(path);
		string name = (directory == null ? path : System.IO.Path.GetFileName(directory)) ?? "boostuppass";
		return name.ToLowerInvariant();
	}

	private static string[] Row(IReadOnlyList<PvfTextSections.Node> roots, string name, int width)
	{
		PvfTextSections.Node? node = PvfTextSections.FindAll(roots, name).FirstOrDefault();
		if (node == null || node.Rows.Count != 1)
		{
			throw Bad($"[{name}] must appear exactly once with one row");
		}
		string[] row = node.Rows[0];
		if (row.Length != width)
		{
			throw Bad($"[{name}] width {row.Length} != {width}");
		}
		return row;
	}

	private static string Cell(IReadOnlyList<PvfTextSections.Node> roots, string name)
	{
		string[] row = Row(roots, name, 1);
		if (row[0].Length == 0)
		{
			throw Bad($"[{name}] is empty");
		}
		return row[0];
	}

	private static string[] Cells(IReadOnlyList<PvfTextSections.Node> roots, string name)
	{
		PvfTextSections.Node? node = PvfTextSections.FindAll(roots, name).FirstOrDefault();
		if (node == null || node.Rows.Count != 1)
		{
			throw Bad($"[{name}] must appear exactly once with one row");
		}
		return node.Rows[0];
	}

	private static int Number(IReadOnlyList<PvfTextSections.Node> roots, string name)
	{
		return PvfTextSections.Int(Row(roots, name, 1), 0, name);
	}

	private static string? OptionalNumber(IReadOnlyList<PvfTextSections.Node> roots, string name)
	{
		PvfTextSections.Node? node = PvfTextSections.FindAll(roots, name).FirstOrDefault();
		if (node == null)
		{
			return null;
		}
		if (node.Rows.Count != 1 || node.Rows[0].Length != 1)
		{
			throw Bad($"[{name}] is not a single integer");
		}
		return node.Rows[0][0];
	}

	private static InvalidDataException Bad(string what)
	{
		return new InvalidDataException("Invalid boost up pass edition: " + what);
	}
}

/// <summary>多个活动期的目录：按路径载入，按 <c>[event period]</c> 选当前活动。</summary>
public sealed class PvfBoostUpPassCatalog
{
	public FrozenDictionary<string, PvfBoostUpPassEdition> Editions { get; }

	public PvfBoostUpPassCatalog(IEnumerable<string> editionPaths, Func<string, string> readText)
	{
		ArgumentNullException.ThrowIfNull(editionPaths);
		ArgumentNullException.ThrowIfNull(readText);
		Dictionary<string, PvfBoostUpPassEdition> editions = new Dictionary<string, PvfBoostUpPassEdition>(StringComparer.Ordinal);
		foreach (string path in editionPaths)
		{
			PvfBoostUpPassEdition edition = new PvfBoostUpPassEdition(path, readText(path));
			if (!editions.TryAdd(edition.Key, edition))
			{
				throw new InvalidDataException($"Duplicate boost up pass edition key {edition.Key}");
			}
		}
		if (editions.Count == 0)
		{
			throw new InvalidDataException("No boost up pass edition was loaded");
		}
		Editions = editions.ToFrozenDictionary(StringComparer.Ordinal);
	}

	/// <summary>
	/// 当前活动：活动期覆盖 <paramref name="now"/> 的那份；都没有覆盖就返回 null（不回落、不报错）。
	/// <b>实测重叠</b>：0108 段 <c>2026-04-23 06:00:00 .. 2026-06-11 05:59:59</c> 与 0611 段
	/// <c>2026-04-23 06:00:00 .. 2026-08-06 05:59:59</c> 是**重叠**的（同一起点），0910 段
	/// <c>2026-08-11 .. 2026-11-12</c> 与前两者不重叠。PVF 把历史版本一起留在 <c>live/else</c> 下，
	/// 所以重叠是数据常态而不是损坏 ⇒ 口径定为「start 最晚者胜，start 相同则 end 最晚者胜」（本地规则）。
	/// </summary>
	public PvfBoostUpPassEdition? Active(DateTimeOffset now)
	{
		return Editions.Values
			.Where(edition => edition.Covers(now))
			.OrderBy(edition => edition.Start)
			.ThenBy(edition => edition.End)
			.LastOrDefault();
	}

	/// <summary>指定 key 的活动（GM/回溯用）。</summary>
	public PvfBoostUpPassEdition? Find(string key)
	{
		return Editions.TryGetValue(key, out PvfBoostUpPassEdition? edition) ? edition : null;
	}
}
