using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>
/// Explicit account_season_week persistence for PVF-derived weekly counters.
/// The caller supplies the source id and type.
/// </summary>
public sealed class SqliteSeasonWeekStore(SqliteConnectionFactory factory)
{
    public IReadOnlyList<SeasonWeekRecord> Find(long account, int season, string week)
    {
        Validate(account, season, week);
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT source_id,source_type,client_source,count,experience,bonus_experience FROM account_season_week WHERE account_id=$account AND season=$season AND week=$week ORDER BY source_type,source_id,client_source";
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$season", season);
        command.Parameters.AddWithValue("$week", week);
        using SqliteDataReader reader = command.ExecuteReader();
        List<SeasonWeekRecord> result = new();
        while (reader.Read())
        {
            result.Add(new SeasonWeekRecord(account, season, week, reader.GetInt64(0), checked((byte)reader.GetInt32(1)), reader.GetInt32(2) != 0, reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5)));
        }
        return result;
    }

    public bool Upsert(SeasonWeekRecord record)
    {
        Validate(record.AccountId, record.Season, record.Week);
        if (record.SourceId <= 0 || record.SourceId > uint.MaxValue || record.SourceType is < 1 or > 6 || record.Count < 0 || record.Count > uint.MaxValue || record.Experience < 0 || record.Experience > uint.MaxValue || record.BonusExperience < 0 || record.BonusExperience > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(record));
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "INSERT INTO account_season_week(account_id,season,week,source_id,source_type,client_source,count,experience,bonus_experience) VALUES($account,$season,$week,$source,$type,$client,$count,$experience,$bonus) ON CONFLICT(account_id,season,week,source_id,source_type,client_source) DO UPDATE SET count=excluded.count,experience=excluded.experience,bonus_experience=excluded.bonus_experience";
        command.Parameters.AddWithValue("$account", record.AccountId);
        command.Parameters.AddWithValue("$season", record.Season);
        command.Parameters.AddWithValue("$week", record.Week);
        command.Parameters.AddWithValue("$source", record.SourceId);
        command.Parameters.AddWithValue("$type", record.SourceType);
        command.Parameters.AddWithValue("$client", record.ClientSource ? 1 : 0);
        command.Parameters.AddWithValue("$count", record.Count);
        command.Parameters.AddWithValue("$experience", record.Experience);
        command.Parameters.AddWithValue("$bonus", record.BonusExperience);
        return command.ExecuteNonQuery() == 1;
    }

    private static void Validate(long account, int season, string week)
    {
        if (account <= 0 || season <= 0 || string.IsNullOrWhiteSpace(week) || week.Length > 128)
            throw new ArgumentException("Invalid season week identity");
    }
}
