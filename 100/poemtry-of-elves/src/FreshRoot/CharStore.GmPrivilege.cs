using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal object ManagePrivilege(JsonElement request, bool update, GameServer game, FileLog log)
    {
        string account = request.GetProperty("accountId").GetString() ?? "";
        if (string.IsNullOrWhiteSpace(account) || account.Any(char.IsControl) || account != account.Trim())
            throw new InvalidDataException("请先选择账号。");

        lock (_gate)
        {
            var roster = ListCharacters(account);
            if (_startedOnPostgres != PostgresUp) throw new InvalidOperationException("存储状态变化，请重试。");
            if (roster.Count == 0) throw new InvalidDataException("找不到该账号下的角色，请核对账号。");
            bool online = roster.Any(c => game.IsOnline(c.Id));
            string before = AdventureRead(account);
            // Validate the ledger, but never save the auto-refreshed weekly/monthly counters here.
            var pass = Ledger(before).Privilege;
            if (pass != null && pass.Season != 8) throw new InvalidDataException("该账号已有其他赛季合约。");
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            bool active = pass?.Active(now) == true;
            if (update)
            {
                if (online) throw new InvalidOperationException("账号有角色在线，请先退到选角界面再操作。");
                if (request.GetProperty("revision").GetString() != (pass?.GmRevision ?? "") ||
                    request.GetProperty("expectedActive").GetBoolean() != active)
                    throw new InvalidOperationException("合约状态已变化，请重新查询。");

                var action = request.GetProperty("action").GetString();
                if (action != (active ? "change" : "grant") && !(active && action == "cancel"))
                    throw new InvalidDataException("操作与当前合约状态不符。");

                var mode = action == "cancel" ? "cancel" : request.GetProperty("mode").GetString();
                long until = mode switch
                {
                    "forever" => int.MaxValue,
                    "days" => now + request.GetProperty("days").GetInt32() * 86400L,
                    "date" => request.GetProperty("until").GetInt64(),
                    "cancel" when action == "cancel" => 0,
                    _ => throw new InvalidDataException("请选择有效期限。")
                };
                if (action != "cancel" && mode != "forever" && (until <= now || until > int.MaxValue))
                    throw new InvalidDataException("到期时间必须晚于当前时间，且不超过北京时间 2038-01-19 11:14:07。");
                if (active && pass!.Until == until && pass.Forever == (mode == "forever"))
                    throw new InvalidDataException("有效期没有变化。");

                // Cancellation keeps the season history, including today's claims and rental slots.
                var next = (pass ?? new PrivilegePass(now, 0, 8)) with
                {
                    Start = active ? pass!.Start : now, Until = until, Forever = mode == "forever",
                    GmRevision = Guid.NewGuid().ToString("N")
                };
                var ledger = JsonNode.Parse(before ?? "{}")!.AsObject();
                var contract = ledger["Privilege"]?.AsObject() ?? new JsonObject();
                if (ledger["Privilege"] == null) ledger["Privilege"] = contract;
                contract["Start"] = next.Start;
                contract["Until"] = next.Until;
                contract["Season"] = next.Season;
                contract["Forever"] = next.Forever;
                contract["GmRevision"] = next.GmRevision;
                SavePrivilegeLedger(account, before, ledger.ToJsonString());
                pass = next;
                log.Write($"GM privilege account={account} action={action} mode={mode} until={until}");
            }
            return new
            {
                accountId = account, online, active = pass?.Active(now) == true,
                revision = pass?.GmRevision ?? "", forever = pass?.Forever == true,
                start = pass?.Start, until = pass?.Until, days = pass?.Days ?? 0,
                enabled = game.Activities.Active(2484), rentals = game.Activities.Active(2483)
            };
        }
    }

    // The caller holds _gate. Do not use AdventureSave, which also rewrites a character.
    private void SavePrivilegeLedger(string account, string before, string after)
    {
        if (_startedOnPostgres)
        {
            using var db = new NpgsqlConnection(_cfg.ConnectionString);
            db.Open();
            using var cmd = new NpgsqlCommand(before == null
                ? "INSERT INTO settings(account_id,kind,body) VALUES(@a,-18830,@b) ON CONFLICT DO NOTHING"
                : "UPDATE settings SET body=@b WHERE account_id=@a AND kind=-18830 AND body=@old", db);
            cmd.Parameters.AddWithValue("a", account);
            cmd.Parameters.AddWithValue("b", Encoding.UTF8.GetBytes(after));
            if (before != null) cmd.Parameters.AddWithValue("old", Encoding.UTF8.GetBytes(before));
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("账号记录已变化，请重新查询。");
            return;
        }

        var root = JsonNode.Parse(File.ReadAllText(_filePath))!.AsObject();
        var ledgers = root["AdventureLedgers"]?.AsObject() ?? new JsonObject();
        if (ledgers[account]?.GetValue<string>() != before)
            throw new InvalidOperationException("磁盘上的账号记录已变化，请重新读取。");
        if (root["AdventureLedgers"] == null) root["AdventureLedgers"] = ledgers;
        ledgers[account] = after;
        string temp = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, root.ToJsonString());
            File.Replace(temp, _filePath, null);
            _file.AdventureLedgers[account] = after;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
