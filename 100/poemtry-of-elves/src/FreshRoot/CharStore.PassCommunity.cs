#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Inbox changes never invalidate a friend's active battle-pass projection.
    // Only accepted account contacts participate; character friends and invites do not.
    private sealed record PassInbox(long Day, HashSet<string> Senders);
    private sealed partial class FileDb
    {
        public Dictionary<string,PassInbox> PassInboxes { get; set; } = new();
    }

    // Call under _gate with a rollback snapshot. SaveFile() intentionally
    // ignores errors, which is unsuitable for claims and acknowledged changes.
    private bool TrySaveAdventureFile()
    {
        if(_startedOnPostgres || PostgresUp)return false;
        string temp=_filePath+".adventure-"+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(output,_file);
                output.Flush(true);
            }
            File.Move(temp,_filePath,true);
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Write($"DIAG adventure-file-save failed {ex.GetType().Name}");
            return false;
        }
        finally
        {
            try {if(File.Exists(temp))File.Delete(temp);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {}
        }
    }

    private static PassInbox BoostInbox(PassInbox? old, long day)
    {
        if (old == null || old.Day < day) return new(day,new(StringComparer.Ordinal));
        if (old.Day > day || old.Senders == null) throw new InvalidDataException("Invalid battle pass inbox");
        return new(day,new(old.Senders,StringComparer.Ordinal));
    }

    private static PassInbox ReadBoostInbox(NpgsqlConnection db, NpgsqlTransaction? tx, string account, long day)
    {
        using var read = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-2521",db,tx);
        read.Parameters.AddWithValue("a",account);
        return BoostInbox(read.ExecuteScalar() is byte[] data
            ? JsonSerializer.Deserialize<PassInbox>(data) ?? throw new InvalidDataException("Empty battle pass inbox")
            : null, day);
    }

    internal int PassBoostCount(string account, long day)
    {
        if (!PostgresUp)
        {
            lock (_gate) return BoostInbox(_file.PassInboxes.GetValueOrDefault(account),day).Senders.Count;
        }
        using var db = new NpgsqlConnection(_cfg.ConnectionString);
        db.Open();
        return ReadBoostInbox(db,null,account,day).Senders.Count;
    }

    // Returns null on a conflicting pass update and [] if there are no friends.
    // A crash cannot leave granted experience without deliveries or the reverse.
    internal string[]? CommitPassBoost(BattlePassState pass)
    {
        string sender = pass.AccountId;
        if (_startedOnPostgres!=PostgresUp || !pass.BoostGiven || pass.BoostDay <= 0 || string.IsNullOrWhiteSpace(sender)) return null;
        var saved = CopyPass(pass);
        saved.Revision = checked(pass.Revision+1);
        if (!PostgresUp)
        {
            lock (_gate)
            {
                var previous = _file.BattlePass.GetValueOrDefault(sender);
                if ((previous?.Revision ?? 0) != pass.Revision || previous?.BoostDay == pass.BoostDay && previous.BoostGiven)
                    return null;
                var peers = _file.Characters.Where(c=>c.AccountId==sender)
                    .SelectMany(c=>AccountFriends(c).Friends).Select(f=>f.AccountId)
                    .Where(p=>p!=sender && _file.Characters.Any(c=>c.AccountId==p &&
                        AccountFriends(c).Friends.Any(f=>f.AccountId==sender)))
                    .Distinct(StringComparer.Ordinal).ToArray();
                if (peers.Length == 0) return [];
                var before = peers.ToDictionary(p => p,p => _file.PassInboxes.GetValueOrDefault(p));
                bool committed = false;
                try
                {
                    foreach (var peer in peers)
                    {
                        var inbox = BoostInbox(before[peer],pass.BoostDay);
                        inbox.Senders.Add(sender);
                        _file.PassInboxes[peer] = inbox;
                    }
                    _file.BattlePass[sender] = saved;
                    committed = TrySaveAdventureFile();
                    if (!committed) return null;
                    pass.Revision = saved.Revision;
                    return peers;
                }
                finally
                {
                    if(!committed)
                    {
                        foreach (var (peer,old) in before)
                            if (old == null) _file.PassInboxes.Remove(peer);
                            else _file.PassInboxes[peer] = old;
                        if (previous == null) _file.BattlePass.Remove(sender);
                        else _file.BattlePass[sender] = previous;
                    }
                }
            }
        }

        using var db = new NpgsqlConnection(_cfg.ConnectionString);
        db.Open();
        using var tx = db.BeginTransaction();
        // Lock accounts in one deterministic order even for simultaneous mutual boosts.
        var friends = new List<string>();
        bool found = false;
        using (var members = new NpgsqlCommand("""
            SELECT id FROM accounts WHERE id=@a OR id IN
                (SELECT peer.account_id FROM characters mine
                 CROSS JOIN LATERAL jsonb_array_elements(mine.state_json::jsonb->'menu_account_friends'->'Friends') f
                 JOIN characters peer ON peer.account_id=f->>'AccountId'
                 WHERE mine.account_id=@a AND EXISTS (
                    SELECT 1 FROM jsonb_array_elements(peer.state_json::jsonb->'menu_account_friends'->'Friends') back
                    WHERE back->>'AccountId'=@a))
            ORDER BY id FOR UPDATE
            """,db,tx))
        {
            members.Parameters.AddWithValue("a",sender);
            using var rows = members.ExecuteReader();
            while (rows.Read())
                if (rows.GetString(0) == sender) found = true;
                else friends.Add(rows.GetString(0));
        }
        if (!found) return null;
        if (friends.Count == 0) return [];
        using (var read = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-2520 FOR UPDATE",db,tx))
        {
            read.Parameters.AddWithValue("a",sender);
            var stored = read.ExecuteScalar() is byte[] bytes
                ? JsonSerializer.Deserialize<BattlePassState>(bytes) ?? throw new InvalidDataException("Invalid battle pass")
                : new BattlePassState { AccountId = sender };
            if (stored.AccountId != sender || stored.Revision != pass.Revision || stored.BoostDay == pass.BoostDay && stored.BoostGiven)
                return null;
        }
        void Write(string account,int kind,byte[] bytes)
        {
            using var upsert = new NpgsqlCommand("""
                INSERT INTO settings(account_id,kind,body) VALUES (@a,@k,@b)
                ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body
                """,db,tx);
            upsert.Parameters.AddWithValue("a",account);
            upsert.Parameters.AddWithValue("k",kind);
            upsert.Parameters.AddWithValue("b",bytes);
            if (upsert.ExecuteNonQuery()!=1) throw new InvalidDataException("Battle pass update rejected");
        }
        foreach (var account in friends)
        {
            var inbox = ReadBoostInbox(db,tx,account,pass.BoostDay);
            if (inbox.Senders.Add(sender)) Write(account,-2521,JsonSerializer.SerializeToUtf8Bytes(inbox));
        }
        Write(sender,-2520,JsonSerializer.SerializeToUtf8Bytes(saved));
        tx.Commit();
        pass.Revision = saved.Revision;
        return friends.ToArray();
    }
}
