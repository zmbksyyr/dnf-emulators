using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    public int GetCera(CharRow? row) => row == null ? 0 : GetAccountCera(row.AccountId);

    public int GetAccountCera(string account)
    {
        if (!PostgresUp)
            lock (_gate) return _file.AccountCera.GetValueOrDefault(account);
        using var c = new NpgsqlConnection(_cfg.ConnectionString);
        c.Open();
        using var q = new NpgsqlCommand("SELECT cera FROM accounts WHERE id=@a", c);
        q.Parameters.AddWithValue("a", account);
        return Convert.ToInt32(q.ExecuteScalar());
    }

    private void SaveWalletFile()
    {
        var tmp = _filePath + ".wallet-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var f = File.Create(tmp))
            {
                JsonSerializer.Serialize(f, _file);
                f.Flush(true);
            }
            File.Move(tmp, _filePath, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private bool SetAccountCera(string account, int value, int? expected)
    {
        if (value < 0) return false;
        if (PostgresUp)
        {
            using var c = new NpgsqlConnection(_cfg.ConnectionString);
            c.Open();
            using var q = new NpgsqlCommand("UPDATE accounts SET cera=@v WHERE id=@a" +
                (expected.HasValue ? " AND cera=@old" : ""), c);
            q.Parameters.AddWithValue("a", account);
            q.Parameters.AddWithValue("v", value);
            if (expected.HasValue) q.Parameters.AddWithValue("old", expected.Value);
            return q.ExecuteNonQuery() == 1;
        }
        lock (_gate)
        {
            int old = _file.AccountCera.GetValueOrDefault(account);
            if (expected.HasValue && old != expected.Value) return false;
            _file.AccountCera[account] = value;
            try { SaveWalletFile(); return true; }
            catch { _file.AccountCera[account] = old; throw; }
        }
    }

    public CharRow? SetCera(string account, int charId, int value, int? expected = null)
    {
        var row = FindCharacter(charId);
        return row?.AccountId == account && SetAccountCera(account, value, expected) ? row : null;
    }

    private static void DebitInTransaction(NpgsqlConnection c, DbTransaction tx, string account, int cost)
    {
        using var q = new NpgsqlCommand("UPDATE accounts SET cera=cera-@cost WHERE id=@a AND cera>=@cost", c, (NpgsqlTransaction)tx);
        q.Parameters.AddWithValue("a", account);
        q.Parameters.AddWithValue("cost", cost);
        if (cost <= 0 || q.ExecuteNonQuery() != 1) throw new InvalidOperationException("点券余额不足或账号不存在");
    }

    // Old characters can contain copies of the same balance. Import the largest once.
    public int AlignAccountCera()
    {
        if (PostgresUp)
        {
            using var c = new NpgsqlConnection(_cfg.ConnectionString);
            c.Open();
            using var tx = c.BeginTransaction();
            int Run(string sql)
            {
                using var q = new NpgsqlCommand(sql, c, tx);
                return q.ExecuteNonQuery();
            }
            Run("ALTER TABLE accounts ADD COLUMN IF NOT EXISTS cera BIGINT NOT NULL DEFAULT 0");
            Run("LOCK TABLE characters IN SHARE ROW EXCLUSIVE MODE");
            int updated = Run("""
                UPDATE accounts a SET cera=t.mx FROM
                  (SELECT account_id, MAX(COALESCE((state_json::jsonb->>'cera')::int,0)) AS mx
                   FROM characters GROUP BY account_id) t
                WHERE a.id=t.account_id AND a.cera=0 AND t.mx>0
                """);
            Run("""
                UPDATE characters c SET state_json=jsonb_set(c.state_json::jsonb,'{cera}','0'::jsonb)::text,
                    revision=revision+1
                FROM accounts a WHERE a.id=c.account_id AND a.cera>0 AND (c.state_json::jsonb->>'cera')::int>0
                """);
            tx.Commit();
            return updated;
        }
        lock (_gate)
        {
            int migrated = 0;
            var old = _file;
            var next = JsonSerializer.Deserialize<FileDb>(JsonSerializer.Serialize(old))!;
            for (int i=0; i<next.Characters.Count; i++)
            {
                var row = next.Characters[i];
                var state = JsonNode.Parse(row.StateJson)!.AsObject();
                int amount = state["cera"]?.GetValue<int>() ?? 0;
                if (amount <= 0) continue;
                if (old.AccountCera.GetValueOrDefault(row.AccountId) == 0)
                    next.AccountCera[row.AccountId] = Math.Max(amount, next.AccountCera.GetValueOrDefault(row.AccountId));
                state["cera"] = 0;
                next.Characters[i] = row with { StateJson = state.ToJsonString() };
                migrated++;
            }
            if (migrated == 0) return 0;
            string backup = _filePath + ".before-cera-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + ".bak";
            File.Copy(_filePath, backup);
            _file = next;
            try { SaveWalletFile(); }
            catch { _file = old; throw; }
            _log.Write($"DIAG account-cera migrated characters={migrated} backup={backup}");
            return migrated;
        }
    }
}
