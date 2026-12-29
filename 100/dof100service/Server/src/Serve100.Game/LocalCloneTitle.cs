using System.Collections.Immutable;

namespace Serve100.Game;

// 展示选择独立于穿戴栏 13。只有实物称号绑定具体实例，防止取出、换格或到期后沿用旧外观。
public sealed record LocalCloneTitle(uint Item,int Cell,Guid Instance)
{
    public uint Visible(IReadOnlyDictionary<int,LocalItemAsset> stored,long now)
    {
        if(Item is 0 or >int.MaxValue||Cell is <0 or >=1280)return 0;
        if(Instance==Guid.Empty)return stored.ContainsKey(Cell)?0:Item;
        return stored.TryGetValue(Cell,out var row)&&row.InstanceId==Instance&&row.Template.TemplateId==Item
            &&row.Template is {Kind:LocalItemKind.Equipment,WornSlot:13,WornSlotIsNative:true}
            &&row.Count==1&&!(row.Attributes.ExpiresAt<=now)?Item:0;
    }
}

// Imported 是本角色旧档称号簿在服务端的只读投影，网络请求只带 Item。
public sealed record LocalCloneTitleCommand(ushort Character,long Revision,uint Item,ImmutableDictionary<int,uint> Imported):SessionCommand;

public sealed partial class LocalTitleQuestExecutor
{
    private async ValueTask<CommandEffect> CloneAsync(LocalCloneTitleCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalGameplayStatus status)=>new("LocalCloneTitle",new LocalTitleQuestOutcome(status,account));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGameplayStatus.LeaseLost);
        if(account.Selected is not {Gameplay.Initialized:true} hero||command.Character!=hero.Id||command.Revision!=hero.Revision
            ||command.Item>int.MaxValue||account.Phase!=LocalEntryPhase.TownReady
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalDungeonState>() is {} dungeon&&dungeon.Current(account)
                &&dungeon.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting))
            return Result(LocalGameplayStatus.Rejected);

        var stored=hero.Gameplay.StoredTitles;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        LocalCloneTitle? Find()
        {
            // 与 N344 相同，旧档实物覆盖保管页，保管页覆盖任务预览。
            foreach(var (key,id) in command.Imported)
                if(id==command.Item)return new(id,key,Guid.Empty);
            foreach(var (key,row) in stored)
            {
                if(command.Imported.ContainsKey(key)||row.Template.TemplateId!=command.Item)continue;
                var physical=new LocalCloneTitle(command.Item,key,row.InstanceId);
                if(physical.Visible(stored,now)!=0)return physical;
            }
            foreach(var rule in LocalTitleQuestRules.Catalog)
            {
                int key=rule.Category*256+rule.Slot;
                if(rule.Item==command.Item&&!command.Imported.ContainsKey(key)&&!stored.ContainsKey(key)
                    &&LocalTitleQuestRules.Remaining(hero,rule)==0)return new(rule.Item,key,Guid.Empty);
            }
            return null;
        }
        var display=command.Item==0?null:Find();
        if(command.Item!=0&&(display==null||display.Visible(stored,now)!=command.Item))
            return Result(LocalGameplayStatus.Rejected);
        if(display==hero.Gameplay.CloneTitle)return Result(LocalGameplayStatus.Unchanged);
        var next=hero with {Gameplay=hero.Gameplay with {CloneTitle=display}};
        return await SaveAsync(account,next,LocalGameplayStatus.Completed,null,token);
    }
}
