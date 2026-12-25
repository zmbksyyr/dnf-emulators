namespace Serve100.Game;

/// <summary>角色社交关系种类：好友与黑名单共用一张按角色保存的关系表。</summary>
public enum LocalSocialKind : byte { Friend=0, Blacklist=1 }

/// <summary>社交名单中一名角色的持久事实（跨账号，按全局角色编号）。</summary>
public sealed record LocalSocialCharacter(ushort Id,string Name,byte Level,byte Job,byte GrowType);

/// <summary>黑名单一行。屏蔽按账号生效；冒险团名是客户端显示和移除时用的标识。</summary>
public sealed record LocalBlockedAccount(LocalSocialCharacter Character,string Account,string Group,string Note,long Created)
{
    public const int Maximum=300;
}
/// <summary>Row 为空表示没有改动，Status 是原因。</summary>
public sealed record LocalBlacklistResult(string Status,LocalBlockedAccount? Row=null);

public enum LocalSocialAddOutcome { Added, AlreadyPresent, Full, Unavailable }

/// <summary>
/// 好友/黑名单持久化。关系是单向的：A 加 B 只进入 A 的名单（同 A21 UnitedFriendSystem
/// 与 act4 FriendService 语义），在线状态不入库，由在线世界实时判定。
/// </summary>
public interface ILocalSocialStore
{
    // 100 客户端 sub_1440250A0 在 64 个角色好友时停止发送 C290。
    public const int MaximumFriends=64;
    Task<LocalSocialCharacter?> FindCharacterByNameAsync(string name,CancellationToken token);
    Task<LocalSocialCharacter?> FindCharacterAsync(ushort id,CancellationToken token);
    Task<IReadOnlyList<LocalSocialCharacter>> ListAsync(ushort owner,LocalSocialKind kind,CancellationToken token);
    Task<LocalSocialAddOutcome> AddAsync(ushort owner,LocalSocialKind kind,ushort target,int maximum,CancellationToken token);
    Task<bool> RemoveAsync(ushort owner,LocalSocialKind kind,ushort target,CancellationToken token);
    /// <summary>把 <paramref name="target"/> 加入了名单的角色（用于上下线通知）。</summary>
    Task<IReadOnlyList<ushort>> OwnersOfAsync(ushort target,LocalSocialKind kind,CancellationToken token);
    Task<IReadOnlyList<LocalBlockedAccount>> ListBlockedAsync(ushort owner,CancellationToken token);
    Task<LocalBlacklistResult> BlockAsync(ushort owner,string name,string group,CancellationToken token);
    Task<LocalBlacklistResult> UnblockAsync(ushort owner,string name,string group,CancellationToken token);
    Task<LocalBlacklistResult> NoteBlockedAsync(ushort owner,string group,string note,CancellationToken token);
    /// <summary>屏蔽了 <paramref name="speaker"/> 所在账号的全部角色：这些角色不接收他的聊天和邀请。</summary>
    Task<IReadOnlyList<ushort>> BlockedByAsync(ushort speaker,CancellationToken token);
    Task<LocalAccountFriendView?> ReadAccountFriendsAsync(ushort actor,bool leaving,CancellationToken token);
    Task<LocalAccountFriendResult> EditAccountFriendsAsync(LocalAccountSnapshot owner,LocalAccountFriendEdit edit,CancellationToken token);
}
