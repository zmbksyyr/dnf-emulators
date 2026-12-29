using System.Text;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 与 C++ sqlite_statement.h 1:1 对应的强类型 SQLite 预编译语句与事务/保存点 RAII 守卫。
/// 支持原生 ?1, ?2 参数索引语法、RETURNING 子句、BEGIN IMMEDIATE 与 SAVEPOINT。
/// </summary>
internal sealed class SqlStmt : IDisposable
{
    private sqlite3_stmt? _stmt;
    private readonly sqlite3? _db;

    public bool IsValid => _stmt is not null && !_stmt.IsInvalid;

    public SqlStmt(sqlite3? db, string sql)
    {
        _db = db;
        if (db is null || db.IsInvalid || string.IsNullOrEmpty(sql))
            return;

        int rc = raw.sqlite3_prepare_v2(db, sql, out _stmt);
        if (rc != raw.SQLITE_OK || _stmt is null || _stmt.IsInvalid)
        {
            string err = raw.sqlite3_errmsg(db).utf8_to_string();
            string preview = sql.Length > 160 ? sql[..160] : sql;
            DnfLog.Err("database", $"prepare failed ({err}): {preview}");
            _stmt?.Dispose();
            _stmt = null;
        }
    }

    public void BindInt(int index, int value)
    {
        if (IsValid) raw.sqlite3_bind_int(_stmt!, index, value);
    }

    public void BindInt64(int index, long value)
    {
        if (IsValid) raw.sqlite3_bind_int64(_stmt!, index, value);
    }

    public void BindUInt(int index, uint value)
    {
        if (IsValid) raw.sqlite3_bind_int64(_stmt!, index, value);
    }

    public void BindDouble(int index, double value)
    {
        if (IsValid) raw.sqlite3_bind_double(_stmt!, index, value);
    }

    public void BindText(int index, string? value)
    {
        if (!IsValid) return;
        if (value is null)
            raw.sqlite3_bind_null(_stmt!, index);
        else
            raw.sqlite3_bind_text(_stmt!, index, value);
    }

    public void BindBlob(int index, ReadOnlySpan<byte> bytes)
    {
        if (!IsValid) return;
        raw.sqlite3_bind_blob(_stmt!, index, bytes);
    }

    public void BindNull(int index)
    {
        if (IsValid) raw.sqlite3_bind_null(_stmt!, index);
    }

    public int Step() => IsValid ? raw.sqlite3_step(_stmt!) : raw.SQLITE_ERROR;
    public bool StepRow() => Step() == raw.SQLITE_ROW;
    public bool StepDone() => Step() == raw.SQLITE_DONE;

    public void Reset()
    {
        if (!IsValid) return;
        raw.sqlite3_reset(_stmt!);
        raw.sqlite3_clear_bindings(_stmt!);
    }

    public bool ColIsNull(int col) => !IsValid || raw.sqlite3_column_type(_stmt!, col) == raw.SQLITE_NULL;
    public int ColInt(int col) => IsValid ? raw.sqlite3_column_int(_stmt!, col) : 0;
    public long ColInt64(int col) => IsValid ? raw.sqlite3_column_int64(_stmt!, col) : 0L;
    public uint ColUInt(int col) => (uint)ColInt64(col);
    public ushort ColUShort(int col) => (ushort)ColInt(col);
    public byte ColByte(int col) => (byte)ColInt(col);
    public double ColDouble(int col) => IsValid ? raw.sqlite3_column_double(_stmt!, col) : 0.0;

    public string ColText(int col)
    {
        if (!IsValid || raw.sqlite3_column_type(_stmt!, col) == raw.SQLITE_NULL)
            return string.Empty;
        return raw.sqlite3_column_text(_stmt!, col).utf8_to_string() ?? string.Empty;
    }

    public byte[] ColBlob(int col)
    {
        if (!IsValid || raw.sqlite3_column_type(_stmt!, col) == raw.SQLITE_NULL)
            return [];
        return raw.sqlite3_column_blob(_stmt!, col).ToArray();
    }

    public byte[] ColAvatarSockets(int col)
    {
        var sockets = new byte[30];
        if (!IsValid || raw.sqlite3_column_type(_stmt!, col) == raw.SQLITE_NULL)
            return sockets;
        var span = raw.sqlite3_column_blob(_stmt!, col);
        if (span.Length == 30)
            span.CopyTo(sockets);
        return sockets;
    }

    public int ColBytes(int col) => IsValid ? raw.sqlite3_column_bytes(_stmt!, col) : 0;

    public void Dispose()
    {
        if (_stmt is not null)
        {
            _stmt.Dispose();
            _stmt = null;
        }
    }
}

internal static class SqlControl
{
    public static bool Exec(sqlite3? db, string sql)
    {
        if (db is null || db.IsInvalid || string.IsNullOrEmpty(sql))
            return false;
        int rc = raw.sqlite3_exec(db, sql, out string? errMsg);
        if (rc != raw.SQLITE_OK)
        {
            string err = !string.IsNullOrEmpty(errMsg) ? errMsg : raw.sqlite3_errmsg(db).utf8_to_string();
            DnfLog.Err("database", $"sql exec failed ({sql}): {err}");
            return false;
        }
        return true;
    }

    public static int Changes(sqlite3? db) => db is not null && !db.IsInvalid ? raw.sqlite3_changes(db) : 0;
    public static long LastInsertRowId(sqlite3? db) => db is not null && !db.IsInvalid ? raw.sqlite3_last_insert_rowid(db) : 0L;
    public static bool InAutocommit(sqlite3? db) => db is not null && !db.IsInvalid && raw.sqlite3_get_autocommit(db) != 0;
}

internal sealed class DbWriteTransaction : IDisposable
{
    private readonly sqlite3? _db;
    private readonly bool _enabled;
    private bool _active;

    public bool Ok { get; }

    public DbWriteTransaction(sqlite3? db, bool enabled = true)
    {
        _db = db;
        _enabled = enabled;
        if (_db is null || _db.IsInvalid) return;
        if (!enabled)
        {
            Ok = true;
            return;
        }
        if (SqlControl.Exec(_db, "BEGIN IMMEDIATE;"))
        {
            _active = true;
            Ok = true;
        }
    }

    public bool Commit()
    {
        if (!_enabled) return Ok;
        if (!_active) return false;
        if (SqlControl.Exec(_db, "COMMIT;"))
        {
            _active = false;
            return true;
        }
        Rollback();
        return false;
    }

    public void Rollback()
    {
        if (!_active) return;
        _active = false;
        SqlControl.Exec(_db, "ROLLBACK;");
    }

    public void Dispose() => Rollback();
}

internal sealed class DbReadTransaction : IDisposable
{
    private readonly sqlite3? _db;
    private bool _active;

    public bool Ok { get; }

    public DbReadTransaction(sqlite3? db, bool enabled = true)
    {
        _db = db;
        if (_db is null || _db.IsInvalid) return;
        if (!enabled || !SqlControl.InAutocommit(_db))
        {
            Ok = true;
            return;
        }
        if (SqlControl.Exec(_db, "BEGIN DEFERRED;"))
        {
            _active = true;
            Ok = true;
        }
    }

    public void Dispose()
    {
        if (_active)
        {
            _active = false;
            SqlControl.Exec(_db, "ROLLBACK;");
        }
    }
}

internal sealed class DbSavepoint : IDisposable
{
    private readonly sqlite3? _db;
    private readonly string _name;
    private bool _active;

    public bool Ok => _active;

    public DbSavepoint(sqlite3? db, string name)
    {
        _db = db;
        _name = name ?? string.Empty;
        if (_db is not null && !_db.IsInvalid && !string.IsNullOrEmpty(_name))
        {
            if (SqlControl.Exec(_db, $"SAVEPOINT {_name};"))
                _active = true;
        }
    }

    public bool Release()
    {
        if (!_active) return false;
        if (SqlControl.Exec(_db, $"RELEASE {_name};"))
        {
            _active = false;
            return true;
        }
        Rollback();
        return false;
    }

    public void Rollback()
    {
        if (!_active) return;
        _active = false;
        SqlControl.Exec(_db, $"ROLLBACK TO {_name}; RELEASE {_name};");
    }

    public void Dispose() => Rollback();
}
