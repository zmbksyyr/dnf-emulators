using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// SQLite 存储：传送道具使用的预写入。
public sealed partial class SqliteStateStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareTeleportAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalTeleportPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,teleport:plan);
}
