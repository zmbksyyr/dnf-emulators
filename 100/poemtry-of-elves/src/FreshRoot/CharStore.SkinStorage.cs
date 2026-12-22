#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

// 110CN 皮肤仓库持久化：
// - 角色级状态：写在角色 StateJson["skin_storage"]（Postgres characters.state_json 或 store.json）
// - 账号级状态：Postgres 走 settings 表 kind=AccountSkinSettingsKind；文件模式写 FileDb.AccountSkinStorage[account]
// 同时修改角色与账号状态时在同一事务 / 同一次原子文件写入中提交。
public sealed partial class CharStore
{
    private const string SkinStorageStateKey = "skin_storage";
    public const int AccountSkinSettingsKind = -1107;

    public static CharacterSkinState GetSkinState(CharRow row)
    {
        CharacterSkinState? raw = null;
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty(SkinStorageStateKey, out var el) && el.ValueKind == JsonValueKind.Object)
                raw = JsonSerializer.Deserialize<CharacterSkinState>(el.GetRawText());
        }
        catch { }
        return SkinStorageRules.NormalizeCharacter(raw, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), pruneExpired: false);
    }

    public static string WithInventoryState(string stateJson, List<(int Slot, long ItemId, long Count)> items)
        => WithInventory(stateJson, items);

    public static string WithCharSkinState(string stateJson, CharacterSkinState state)
    {
        var root = JsonNode.Parse(stateJson)!.AsObject();
        root[SkinStorageStateKey] = JsonSerializer.SerializeToNode(state);
        return root.ToJsonString();
    }

    internal static string ConsumeSkinWeapon(CharRow row, List<(int Slot, long ItemId, long Count)> bag, int slot)
    {
        var state = WithoutChangeAbility(WithoutDurability(WithoutUnsealed(row.StateJson, slot), slot), slot);
        var craft = GetCraftState(row);
        if (craft.Remove(slot)) state = WithCraftState(state, craft);
        return WithInventory(state, bag);
    }

    public AccountSkinState GetAccountSkinState(string accountId)
    {
        try
        {
            byte[]? original = null;
            if (PostgresUp)
            {
                using var connection = new NpgsqlConnection(_cfg.ConnectionString);
                connection.Open();
                using var query = new NpgsqlCommand(
                    "SELECT body FROM settings WHERE account_id=@a AND kind=" + AccountSkinSettingsKind, connection);
                query.Parameters.AddWithValue("a", accountId);
                original = (byte[]?)query.ExecuteScalar();
            }
            else
            {
                lock (_gate)
                    if (_file.AccountSkinStorage.TryGetValue(accountId, out var raw))
                        original = System.Text.Encoding.UTF8.GetBytes(raw);
            }
            var rawState = original == null ? new AccountSkinState() :
                JsonSerializer.Deserialize<AccountSkinState>(original) ?? throw new InvalidDataException("empty skin data");
            var state = SkinStorageRules.NormalizeAccount(rawState, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            state.LoadedFor = accountId;
            state.Original = original;
            return state;
        }
        catch (Exception ex)
        {
            _log.Write("DIAG skin-account-load failed: " + ex.Message);
            return new AccountSkinState(); // no write permission after a failed read
        }
    }

    private static bool SaveSkinSnapshot(NpgsqlConnection connection, NpgsqlTransaction? tx,
        string accountId, AccountSkinState state)
    {
        if (state.LoadedFor != accountId) return false;
        using var save = new NpgsqlCommand(state.Original == null
            ? "INSERT INTO settings(account_id,kind,body) VALUES(@a,@k,@b) ON CONFLICT(account_id,kind) DO NOTHING"
            : "UPDATE settings SET body=@b WHERE account_id=@a AND kind=@k AND body=@old", connection, tx);
        save.Parameters.AddWithValue("a", accountId);
        save.Parameters.AddWithValue("k", AccountSkinSettingsKind);
        save.Parameters.AddWithValue("b", JsonSerializer.SerializeToUtf8Bytes(state));
        if (state.Original != null) save.Parameters.AddWithValue("old", state.Original);
        return save.ExecuteNonQuery() == 1;
    }

    private static bool MatchesSkinSnapshot(string accountId, AccountSkinState state, string? old)
        => state.LoadedFor == accountId && (state.Original == null ? old == null :
            old != null && System.Text.Encoding.UTF8.GetString(state.Original) == old);

    private bool WriteStoreFileAtomicLocked()
    {
        string temporary = _filePath + ".skin-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, _file);
                output.Flush(true);
            }
            File.Move(temporary, _filePath, true);
            return true;
        }
        catch (Exception ex)
        {
            _log.Write("DIAG skin-store persistence failed: " + ex.Message);
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch { }
            return false;
        }
    }

    // 一次提交角色 StateJson（可能同时包含背包与 skin_storage）与可选账号级皮肤状态。
    public CharRow? CommitSkinChange(CharRow expected, string nextState, string? accountId = null, AccountSkinState? accountState = null)
    {
        if ((accountId == null) != (accountState == null) ||
            (accountId != null && accountId != expected.AccountId)) return null;
        if (PostgresUp)
        {
            try
            {
                using var connection = new NpgsqlConnection(_cfg.ConnectionString);
                ((DbConnection)connection).Open();
                using var tx = connection.BeginTransaction();
                using (var command = new NpgsqlCommand(
                    "UPDATE characters SET state_json=@next, revision=revision+1 WHERE id=@id AND account_id=@account AND state_json=@previous",
                    connection, tx))
                {
                    command.Parameters.AddWithValue("next", nextState);
                    command.Parameters.AddWithValue("previous", expected.StateJson);
                    command.Parameters.AddWithValue("id", expected.Id);
                    command.Parameters.AddWithValue("account", expected.AccountId);
                    if (command.ExecuteNonQuery() != 1)
                    {
                        tx.Rollback();
                        return null;
                    }
                }
                if (accountId != null && accountState != null)
                {
                    if (!SaveSkinSnapshot(connection, tx, accountId, accountState)) return null;
                }
                tx.Commit();
                return expected with { StateJson = nextState };
            }
            catch (Exception ex)
            {
                _log.Write("DIAG skin-store database commit failed: " + ex.Message);
                return null;
            }
        }
        lock (_gate)
        {
            int index = _file.Characters.FindIndex(c => c.Id == expected.Id && c.AccountId == expected.AccountId && c.StateJson == expected.StateJson);
            if (index < 0) return null;
            bool accountTouched = accountId != null && accountState != null;
            bool hadAccount = false;
            string? oldAccount = null;
            if (accountTouched)
            {
                hadAccount = _file.AccountSkinStorage.TryGetValue(accountId!, out oldAccount);
                if (!MatchesSkinSnapshot(accountId!, accountState!, oldAccount)) return null;
                _file.AccountSkinStorage[accountId!] = JsonSerializer.Serialize(accountState);
            }
            var updated = expected with { StateJson = nextState };
            _file.Characters[index] = updated;
            if (!WriteStoreFileAtomicLocked())
            {
                _file.Characters[index] = expected;
                if (accountTouched)
                {
                    if (hadAccount) _file.AccountSkinStorage[accountId!] = oldAccount!;
                    else _file.AccountSkinStorage.Remove(accountId!);
                }
                return null;
            }
            return updated;
        }
    }

    public CharRow? CommitSkinState(CharRow expected, string nextState)
        => CommitCharacterState(expected, nextState);

    public bool SaveAccountSkinState(string accountId, AccountSkinState state)
    {
        if (PostgresUp)
        {
            try
            {
                using var connection = new NpgsqlConnection(_cfg.ConnectionString);
                ((DbConnection)connection).Open();
                return SaveSkinSnapshot(connection, null, accountId, state);
            }
            catch (Exception ex)
            {
                _log.Write("DIAG skin-account-save failed: " + ex.Message);
                return false;
            }
        }
        lock (_gate)
        {
            bool had = _file.AccountSkinStorage.TryGetValue(accountId, out var old);
            if (!MatchesSkinSnapshot(accountId, state, old)) return false;
            _file.AccountSkinStorage[accountId] = JsonSerializer.Serialize(state);
            if (!WriteStoreFileAtomicLocked())
            {
                if (had) _file.AccountSkinStorage[accountId] = old!;
                else _file.AccountSkinStorage.Remove(accountId);
                return false;
            }
            return true;
        }
    }
}
