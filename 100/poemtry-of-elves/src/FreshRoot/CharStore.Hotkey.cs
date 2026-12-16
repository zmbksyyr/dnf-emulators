using System;
using System.Collections.Generic;
using System.Text;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    // settings 表 kind=10004 存账号快捷键快照（1..1399 字节原样保存）
    private const int HotkeySettingsKind = 10004;
    private const int HotkeyMaxLength = 1399;

    // 100 级客户端 C198：U32(length) + 原始热点字节；兼容个别客户端附带尾部 2 字节标记的 110 布局。
    public static bool TryReadHotkeySave(byte[] body, out byte[] keys)
    {
        keys = Array.Empty<byte>();
        if (body.Length < 5 || body.Length > 4 + HotkeyMaxLength) return false;
        uint length = BitConverter.ToUInt32(body, 0);
        if (length is 0 or > HotkeyMaxLength) return false;
        int offset;
        if (length == (uint)(body.Length - 4)) offset = 4;
        else if (body.Length >= 7 && length == (uint)(body.Length - 6)
            && body[4 + (int)length] <= 1) offset = 4;
        else return false;
        keys = new byte[length];
        Buffer.BlockCopy(body, offset, keys, 0, (int)length);
        return keys.Length is >= 1 and <= HotkeyMaxLength;
    }

    // N440 恢复快捷键：U8(0) + U32(length) + 原始热点字节；无存档时保持旧的 5 字节空包。
    public static byte[] HotkeyNoticeBody(byte[]? keys)
    {
        if (keys == null || keys.Length == 0)
            return new byte[] { 0, 0, 0, 0, 0 };
        if (keys.Length > HotkeyMaxLength)
            throw new InvalidOperationException("快捷键快照长度超出上限");
        byte[] body = new byte[5 + keys.Length];
        body[0] = 0;
        BitConverter.GetBytes((uint)keys.Length).CopyTo(body, 1);
        Buffer.BlockCopy(keys, 0, body, 5, keys.Length);
        return body;
    }

    public byte[]? GetAccountHotkeys(string accountId)
    {
        if (PostgresUp)
        {
            try
            {
                using var conn = new NpgsqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=@k", conn);
                cmd.Parameters.AddWithValue("a", accountId);
                cmd.Parameters.AddWithValue("k", HotkeySettingsKind);
                if (cmd.ExecuteScalar() is byte[] bytes && bytes.Length is >= 1 and <= HotkeyMaxLength)
                    return bytes;
                return null;
            }
            catch (Exception ex)
            {
                _log.Write("postgres get-hotkeys failed, using file fallback: " + ex.Message);
                PostgresUp = false;
            }
        }
        lock (_gate)
        {
            if (_file.AccountHotkeys.TryGetValue(accountId, out string? encoded))
            {
                try
                {
                    byte[] bytes = Convert.FromBase64String(encoded);
                    if (bytes.Length is >= 1 and <= HotkeyMaxLength) return bytes;
                }
                catch
                {
                }
            }
            return null;
        }
    }

    public bool SetAccountHotkeys(string accountId, byte[] keys)
    {
        if (keys.Length is < 1 or > HotkeyMaxLength) return false;
        if (PostgresUp)
        {
            try
            {
                using var conn = new NpgsqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd = new NpgsqlCommand(
                    "INSERT INTO settings(account_id,kind,body) VALUES(@a,@k,@b) ON CONFLICT (account_id,kind) DO UPDATE SET body=excluded.body",
                    conn);
                cmd.Parameters.AddWithValue("a", accountId);
                cmd.Parameters.AddWithValue("k", HotkeySettingsKind);
                cmd.Parameters.AddWithValue("b", keys);
                cmd.ExecuteNonQuery();
                return true;
            }
            catch (Exception ex)
            {
                _log.Write("postgres set-hotkeys failed, using file fallback: " + ex.Message);
                PostgresUp = false;
            }
        }
        lock (_gate)
        {
            _file.AccountHotkeys[accountId] = Convert.ToBase64String(keys);
            SaveFile();
            return true;
        }
    }
}