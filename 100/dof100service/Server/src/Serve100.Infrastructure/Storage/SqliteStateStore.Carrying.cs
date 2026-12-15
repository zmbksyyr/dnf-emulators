using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// SQLite 存储：为资产快照绑定当前负重上限。
public sealed partial class SqliteStateStore
{
    private LocalAssetsSnapshot BindCarrySnapshot(LocalAccountSnapshot account,LocalAssetsSnapshot snapshot)
        =>_currentCarryPolicy is null?snapshot:snapshot with
        {CarryLimits=new(_currentCarryPolicy,LocalAssetCarryingRules.MaximumWeight(account.Selected??throw new LocalEntryLeaseException(),snapshot))};
}
