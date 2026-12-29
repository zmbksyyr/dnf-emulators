using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>账号（Shared）或当前角色名下的一份小文档。写入时核对旧值，避免两次请求互相覆盖。</summary>
public sealed record LocalDocumentChange(bool Shared,string Domain,string? Before,string After);

public interface ILocalDocumentStore
{
    Task<string?> ReadDocumentAsync(LocalAccountSnapshot account,bool shared,string domain,CancellationToken token);
    Task SaveDocumentAsync(LocalAccountSnapshot account,LocalDocumentChange change,CancellationToken token);
    /// <summary>道具、货币变动和文档在同一次提交里写入。</summary>
    ValueTask<IPreparedLocalAssetsWrite> PrepareDocumentsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,ImmutableArray<LocalDocumentChange> changes,CancellationToken token);
}
