namespace Citris60.Server;

/// <summary>
/// 网页 GM「MOD 开关」持久化（dnf_mod_switch）：由 WebGM 写入，服务端按需实时读取，默认关闭。
/// </summary>
public sealed partial class CharacterStore
{
    internal bool EnsureModSwitchSchemaLocked()
    {
        if (_schemasReady)
            return _db is not null;

        return _db is not null && Exec(
            "CREATE TABLE IF NOT EXISTS dnf_mod_switch(" +
            "switch_key TEXT PRIMARY KEY," +
            "enabled INTEGER NOT NULL DEFAULT 0 CHECK(enabled IN(0,1))," +
            "updated_at INTEGER NOT NULL DEFAULT 0); ");
    }

    /// <summary>读取指定 MOD 开关；无记录或读取失败一律按关闭处理（保持 ACT8 原版行为）。</summary>
    public bool ReadModSwitch(string key)
    {
        if (Edition.Vanilla)
            return false;
        if (string.IsNullOrEmpty(key))
            return false;

        lock (_mutex)
        {
            if (!EnsureModSwitchSchemaLocked())
                return false;

            using var rows = Prepare("SELECT enabled FROM dnf_mod_switch WHERE switch_key=?1 LIMIT 1;");
            if (!rows.IsValid)
                return false;
            rows.BindText(1, key);
            return rows.StepRow() && rows.ColInt(0) != 0;
        }
    }
}
