using System.Text.Json;

namespace Serve100.Game;

/// <summary>账号的两页快捷聊天和两个游戏开关。</summary>
public sealed record LocalQuickPhrases(byte[] First,byte[] Second,uint Flags)
{
    public const string Domain="s9a1_quick_phrases";
    public static LocalQuickPhrases? Read(string? document)=>document is null?null:JsonSerializer.Deserialize<LocalQuickPhrases>(document);

    public static async Task SaveAsync(ILocalDocumentStore store,LocalAccountSnapshot account,Func<LocalQuickPhrases,LocalQuickPhrases> change,CancellationToken token)
    {
        string? saved=await store.ReadDocumentAsync(account,true,Domain,token);
        string next=JsonSerializer.Serialize(change(Read(saved)??new([],[],0)));
        if(next!=saved)await store.SaveDocumentAsync(account,new(true,Domain,saved,next),token);
    }
}
