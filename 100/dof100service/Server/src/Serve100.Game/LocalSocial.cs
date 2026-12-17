namespace Serve100.Game;

/// <summary>角色社交关系种类：好友与黑名单共用一张按角色保存的关系表。</summary>
public enum LocalSocialKind : byte { Friend=0, Blacklist=1 }

/// <summary>社交名单中一名角色的持久事实（跨账号，按全局角色编号）。</summary>
public sealed record LocalSocialCharacter(ushort Id,string Name,byte Level,byte Job,byte GrowType);

public enum LocalSocialAddOutcome { Added, AlreadyPresent, Full }

/// <summary>
/// 好友/黑名单持久化。关系是单向的：A 加 B 只进入 A 的名单（同 A21 UnitedFriendSystem
/// 与 act4 FriendService 语义），在线状态不入库，由在线世界实时判定。
/// </summary>
public interface ILocalSocialStore
{
    public const int MaximumFriends=50;
    Task<LocalSocialCharacter?> FindCharacterByNameAsync(string name,CancellationToken token);
    Task<LocalSocialCharacter?> FindCharacterAsync(ushort id,CancellationToken token);
    Task<IReadOnlyList<LocalSocialCharacter>> ListAsync(ushort owner,LocalSocialKind kind,CancellationToken token);
    Task<LocalSocialAddOutcome> AddAsync(ushort owner,LocalSocialKind kind,ushort target,int maximum,CancellationToken token);
    Task<bool> RemoveAsync(ushort owner,LocalSocialKind kind,ushort target,CancellationToken token);
    /// <summary>把 <paramref name="target"/> 加入了名单的角色（用于上下线通知）。</summary>
    Task<IReadOnlyList<ushort>> OwnersOfAsync(ushort target,LocalSocialKind kind,CancellationToken token);
}
