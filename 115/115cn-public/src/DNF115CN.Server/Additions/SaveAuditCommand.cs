#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Server.Diagnostics;

public static class SaveAuditCommand
{
	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		WriteIndented = true,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase
	};

	public sealed record ItemAnomalySample(
		long InstanceId,
		long CharacterId,
		int Space,
		int Slot,
		int StateLength);

	public sealed record MainBagRegionDistribution(
		long SpecialOrQuick,
		long Equipment,
		long Consumable,
		long Material,
		long Quest,
		long ExpertMaterial,
		long Emblem,
		long OtherPositive,
		long Negative);

	public sealed record AuditReport(
		string DatabasePath,
		DateTimeOffset AuditedAt,
		bool Healthy,
		bool IntegrityOk,
		string[] IntegrityMessages,
		int? SchemaVersion,
		int TableCount,
		long AccountCount,
		long CharacterCount,
		long TotalItemCount,
		long InvalidStateLengthRows,
		long InvalidMainBagSlotRows,
		long OrphanCharacterItemRows,
		MainBagRegionDistribution MainBagRegions,
		ItemAnomalySample[] InvalidStateSamples,
		string[] Findings);

	public static int Run(string dbPath, TextWriter? output = null, TextWriter? error = null)
	{
		TextWriter stdout = output ?? Console.Out;
		TextWriter stderr = error ?? Console.Error;
		if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
		{
			stderr.WriteLine("存档数据库不存在: " + dbPath);
			return 2;
		}
		try
		{
			AuditReport report = Audit(dbPath);
			stdout.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
			return report.Healthy ? 0 : 1;
		}
		catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
		{
			stderr.WriteLine("只读审计失败: " + ex.Message);
			return 2;
		}
	}

	public static AuditReport Audit(string dbPath)
	{
		if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
		{
			throw new FileNotFoundException("Missing save database", dbPath);
		}
		string fullPath = Path.GetFullPath(dbPath);
		string connectionString = new SqliteConnectionStringBuilder
		{
			DataSource = fullPath,
			Mode = SqliteOpenMode.ReadOnly,
			Pooling = false
		}.ToString();

		using SqliteConnection connection = new SqliteConnection(connectionString);
		connection.Open();
		using (SqliteCommand queryOnly = connection.CreateCommand())
		{
			queryOnly.CommandText = "PRAGMA query_only = ON;";
			queryOnly.ExecuteNonQuery();
		}

		List<string> integrityMessages = new List<string>();
		using (SqliteCommand integrityCmd = connection.CreateCommand())
		{
			integrityCmd.CommandText = "PRAGMA integrity_check;";
			using SqliteDataReader reader = integrityCmd.ExecuteReader();
			while (reader.Read())
			{
				if (!reader.IsDBNull(0))
				{
					integrityMessages.Add(reader.GetString(0));
				}
			}
		}
		bool integrityOk = integrityMessages.Count == 1 && string.Equals(integrityMessages[0], "ok", StringComparison.OrdinalIgnoreCase);

		HashSet<string> tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		using (SqliteCommand tablesCmd = connection.CreateCommand())
		{
			tablesCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
			using SqliteDataReader reader = tablesCmd.ExecuteReader();
			while (reader.Read())
			{
				tables.Add(reader.GetString(0));
			}
		}

		int? schemaVersion = null;
		if (tables.Contains("schema_version"))
		{
			object? rawVersion = Scalar(connection, "SELECT MAX(version) FROM schema_version");
			if (rawVersion != null && rawVersion != DBNull.Value)
			{
				schemaVersion = Convert.ToInt32(rawVersion);
			}
		}

		long accountCount = tables.Contains("account") ? Count(connection, "SELECT COUNT(*) FROM account") : 0L;
		long characterCount = tables.Contains("character") ? Count(connection, "SELECT COUNT(*) FROM character") : 0L;

		long totalItems = 0L;
		long invalidStateRows = 0L;
		long invalidMainBagSlots = 0L;
		long orphanItemRows = 0L;
		MainBagRegionDistribution regions = new MainBagRegionDistribution(0, 0, 0, 0, 0, 0, 0, 0, 0);
		List<ItemAnomalySample> samples = new List<ItemAnomalySample>();

		if (tables.Contains("character_item"))
		{
			totalItems = Count(connection, "SELECT COUNT(*) FROM character_item");
			invalidStateRows = Count(connection, "SELECT COUNT(*) FROM character_item WHERE state IS NULL OR length(state) != 212");

			if (invalidStateRows > 0)
			{
				using SqliteCommand sampleCmd = connection.CreateCommand();
				sampleCmd.CommandText = "SELECT instance_id, character_id, space, slot, COALESCE(length(state), -1) FROM character_item WHERE state IS NULL OR length(state) != 212 ORDER BY instance_id LIMIT 20";
				using SqliteDataReader reader = sampleCmd.ExecuteReader();
				while (reader.Read())
				{
					samples.Add(new ItemAnomalySample(
						reader.GetInt64(0),
						reader.GetInt64(1),
						reader.GetInt32(2),
						reader.GetInt32(3),
						reader.GetInt32(4)));
				}
			}

			using (SqliteCommand regionCmd = connection.CreateCommand())
			{
				regionCmd.CommandText = """
					SELECT
					    COALESCE(SUM(CASE WHEN slot BETWEEN 0 AND 8 THEN 1 ELSE 0 END), 0),
					    COALESCE(SUM(CASE WHEN slot BETWEEN 9 AND 64 THEN 1 ELSE 0 END), 0),
					    COALESCE(SUM(CASE WHEN slot BETWEEN 65 AND 120 THEN 1 ELSE 0 END), 0),
					    COALESCE(SUM(CASE WHEN slot BETWEEN 121 AND 176 THEN 1 ELSE 0 END), 0),
					    COALESCE(SUM(CASE WHEN slot BETWEEN 177 AND 232 THEN 1 ELSE 0 END), 0),
					    COALESCE(SUM(CASE WHEN slot BETWEEN 233 AND 288 THEN 1 ELSE 0 END), 0),
					    COALESCE(SUM(CASE WHEN slot BETWEEN 289 AND 360 THEN 1 ELSE 0 END), 0),
					    COALESCE(SUM(CASE WHEN slot > 360 THEN 1 ELSE 0 END), 0),
					    COALESCE(SUM(CASE WHEN slot < 0 THEN 1 ELSE 0 END), 0)
					FROM character_item
					WHERE space = 0
					""";
				using SqliteDataReader reader = regionCmd.ExecuteReader();
				if (reader.Read())
				{
					regions = new MainBagRegionDistribution(
						reader.GetInt64(0),
						reader.GetInt64(1),
						reader.GetInt64(2),
						reader.GetInt64(3),
						reader.GetInt64(4),
						reader.GetInt64(5),
						reader.GetInt64(6),
						reader.GetInt64(7),
						reader.GetInt64(8));
				}
			}
			invalidMainBagSlots = regions.Negative;

			orphanItemRows = tables.Contains("character")
				? Count(connection, "SELECT COUNT(*) FROM character_item ci WHERE NOT EXISTS (SELECT 1 FROM character c WHERE c.character_id = ci.character_id)")
				: totalItems;
		}

		List<string> findings = new List<string>();
		if (!integrityOk)
		{
			findings.Add("SQLite integrity_check failed: " + string.Join("; ", integrityMessages.Count > 5 ? integrityMessages.GetRange(0, 5) : integrityMessages));
		}
		if (invalidStateRows > 0)
		{
			findings.Add($"Found {invalidStateRows} character_item row(s) with state length != 212.");
		}
		if (invalidMainBagSlots > 0)
		{
			findings.Add($"Found {invalidMainBagSlots} main-bag (space=0) row(s) with negative slot.");
		}
		if (orphanItemRows > 0)
		{
			findings.Add($"Found {orphanItemRows} orphan character_item row(s) referencing missing characters.");
		}

		bool healthy = integrityOk && invalidStateRows == 0 && invalidMainBagSlots == 0 && orphanItemRows == 0;
		return new AuditReport(
			fullPath,
			DateTimeOffset.UtcNow,
			healthy,
			integrityOk,
			integrityMessages.Count > 20 ? integrityMessages.GetRange(0, 20).ToArray() : integrityMessages.ToArray(),
			schemaVersion,
			tables.Count,
			accountCount,
			characterCount,
			totalItems,
			invalidStateRows,
			invalidMainBagSlots,
			orphanItemRows,
			regions,
			samples.ToArray(),
			findings.ToArray());
	}

	private static object? Scalar(SqliteConnection connection, string sql)
	{
		using SqliteCommand cmd = connection.CreateCommand();
		cmd.CommandText = sql;
		return cmd.ExecuteScalar();
	}

	private static long Count(SqliteConnection connection, string sql)
	{
		object? result = Scalar(connection, sql);
		return (result == null || result == DBNull.Value) ? 0L : Convert.ToInt64(result);
	}
}
