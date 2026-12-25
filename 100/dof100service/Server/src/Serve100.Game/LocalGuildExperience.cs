using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>公会经验来源：每日签到、通关地下城、经验书。</summary>
public static class LocalGuildExperienceRules
{
    public const uint Maximum=371740446;
    /// <summary>每个成员每天（北京时间 06:00 换日）首次上线。</summary>
    public const uint Attendance=100_000;
    /// <summary>通关一次按等级的立方计，100 级 1,000,000；高等级角色打低等级地下城按地下城等级算。</summary>
    public static uint Clear(byte character,byte dungeon)
    {
        uint level=dungeon==0?character:Math.Min(character,dungeon);
        return level*level*level;
    }
    /// <summary>PVF 说明文字和 [increase guild exp fund] 1 的数值。</summary>
    public static uint Book(uint template)=>template switch
    {
        1200 or 10006240 or 490000175=>500,
        1201=>1000,
        1202 or 10006242 or 490000177=>2000,
        _=>0
    };
}

public sealed record LocalGuildBookCommand(ushort Sequence,ushort Slot) : SessionCommand;
public sealed record LocalGuildBookOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,uint Amount=0) : IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Amount!=0?[Account,Assets!]:[];
}
/// <summary>只负责扣掉一本经验书；公会经验由公会服务在扣除成功后增加。</summary>
public sealed class LocalGuildBookExecutor(ILocalAssetsStore store,Func<ushort,bool> canUse,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalGuildBookCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string status)=>new("LocalGuildBook",new LocalGuildBookOutcome(status,account,before));
        if(account.Selected is not {} character||before is null||!canUse(character.Id))return Reject("Rejected");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==use.Slot);
        if(source is null||source.Attributes.Locked||LocalGuildExperienceRules.Book(source.Template.TemplateId) is 0)return Reject("Rejected");
        uint amount=LocalGuildExperienceRules.Book(source.Template.TemplateId);
        var planned=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:character);
        var write=await store.PrepareGameplayChangeAsync(account,before,character,planned,token);
        return new("LocalGuildBook",Prepared:new LocalDungeonPreparedEffect(write,
            new("LocalGuildBook",new LocalGuildBookOutcome("Used",write.ProposedAccount,write.ProposedAssets,amount)),Reject("PersistenceFailure")));
    }
}
