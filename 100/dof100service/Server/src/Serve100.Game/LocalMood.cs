using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalMoodState(ushort Character,ushort Id):IModuleState;
/// <summary>Id 为空时读取角色已保存的心情。</summary>
public sealed record LocalMoodCommand(ushort? Id,ushort? Character=null,ImmutableHashSet<uint>? Imported=null):SessionCommand;
public sealed record LocalMoodOutcome(string Status,LocalMoodState? State=null,byte Error=0):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>State is null?[]:[State];
}
public static class LocalMoodRules
{
    // etc/emotionexpressiondata.etc：0 为普通，1–9 直接可选；类型 3 需要完成称号簿对应页，每页任务见 etc/titlebook.etc。
    // 15、16 对应的称号页在本版是空的，没有取得途径。
    public static ImmutableArray<uint> Page(ushort mood)=>mood switch
    {
        10=>[6532,6533,6534,6535,6536,6537,6539,6597],11=>Row(6540,5),12=>Row(6545,4),13=>Row(6549,6),14=>Row(6555,8),
        17=>Row(6565,4),18=>Row(6569,6),19=>Row(6575,5),20=>Row(6580,5),21=>Row(6585,4),22=>Row(6589,3),
        >=23 and <=31=>Row(6600u+5u*(mood-23u),5),32=>Row(6645,4),33=>Row(6592,3),39=>Row(7003,6),
        _=>[]
    };
    private static ImmutableArray<uint> Row(uint first,int count)=>[..Enumerable.Range((int)first,count).Select(i=>(uint)i)];

    public static bool Selectable(LocalCharacter character,ushort mood,ImmutableArray<LocalTitleRule> titles,
        ImmutableHashSet<uint>? imported=null)
    {
        if(mood<=9)return true;
        var page=Page(mood);
        return page.Length>0&&page.All(q=>titles.FirstOrDefault(r=>r.Quest==q) is {} rule
            ?imported?.Contains(q)==true||LocalTitleQuestRules.Remaining(character,rule)==0
            :character.Gameplay.Quests.Cleared.ContainsKey((ushort)q));
    }
}
public sealed class LocalMoodExecutor(ILocalDocumentStore store,Func<ImmutableArray<LocalTitleRule>> titles,ICommandExecutor inner):ICommandExecutor
{
    private const string Domain="s9a1_mood";
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalMoodCommand request)return await inner.ExecuteAsync(command,context,token);
        static CommandEffect Reply(string status,LocalMoodState? state=null,byte error=0)=>new("LocalMood",new LocalMoodOutcome(status,state,error));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId)
            ||request.Character is {} owner&&owner!=character.Id)return Reply("Rejected",error:3);
        bool Selectable(ushort id)=>id<=9||LocalMoodRules.Selectable(character,id,titles(),request.Imported);
        try
        {
            string? saved=await store.ReadDocumentAsync(account,false,Domain,token);
            if(request.Id is not {} mood)
                return Reply("Restored",new(character.Id,ushort.TryParse(saved,out ushort old)&&Selectable(old)?old:(ushort)0));
            if(account.Phase!=LocalEntryPhase.TownReady)return Reply("Rejected",error:3);
            if(!Selectable(mood))return Reply("Locked",error:1);
            string value=mood.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if(value!=saved)await store.SaveDocumentAsync(account,new(false,Domain,saved,value),token);
            return Reply("Saved",new(character.Id,mood));
        }
        catch(LocalEntryLeaseException){return Reply("Rejected",error:3);}
        catch(LocalEntryPersistenceException){return Reply("Rejected",error:3);}
        catch(InvalidDataException){return Reply("Rejected",error:3);}
    }
}
