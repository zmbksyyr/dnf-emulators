using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalFavorRule(uint Owner,int Close,int Ceiling,ushort Banned,byte Branch);
public sealed record LocalFavorGift(uint Cost,int Min,int Max);
public sealed record LocalFavorChallenge(ushort Id,uint Owner,uint Item);
public sealed record LocalFavorRelation(uint Npc,int Points,byte Given,string Day,ImmutableArray<byte> Colors)
{
    public byte Count(string today)=>string.CompareOrdinal(Day,today)<0?(byte)0:Given;
}
public sealed record LocalFavorLoad(ImmutableArray<LocalFavorRelation> Rows,ImmutableHashSet<ushort> Completed,LocalAssetsSnapshot? Assets);
public sealed record LocalFavorCommand(ushort Sequence,uint Npc=0,byte Action=0,ushort Slot=0,ImmutableArray<byte> Colors=default):SessionCommand;
public sealed record LocalFavorPlan(LocalFavorRelation? Previous,LocalFavorRelation Current,LocalAssetsSnapshot Assets,
    ImmutableArray<ushort> Challenges,ushort Delta,bool IsGift=true);
public interface ILocalFavorStore
{
    Task<LocalFavorLoad> ReadFavorAsync(LocalAccountSnapshot account,bool withAssets,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareFavorAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalFavorPlan plan,CancellationToken token);
}
public sealed class LocalFavorRejected(byte code,string reason):Exception(reason)
{
    public byte Code=>code;
}
public sealed class LocalFavorRules
{
    public required byte MinLevel {get;init;}
    public required byte Limit {get;init;}
    public required Dictionary<uint,LocalFavorRule> Npcs {get;init;}
    public required Dictionary<(uint Owner,uint Item),LocalFavorGift> Gifts {get;init;}
    public required ImmutableArray<LocalFavorChallenge> Challenges {get;init;}
    public required ImmutableHashSet<byte> Palette {get;init;}
    public static string Day(DateTimeOffset now)=>LocalAdventureRotation.Day(now).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
    public LocalFavorPlan Plan(LocalAccountSnapshot account,LocalFavorLoad data,LocalFavorCommand command,ILocalTownRoutes towns,
        DateTimeOffset now,Func<int,int> draw)
    {
        var actor=account.Selected!;
        var before=data.Assets!;
        LocalEquipmentCraftRules.RequireTown(account);
        if(actor.Level<MinLevel||!Npcs.TryGetValue(command.Npc,out var rule)||!towns.HasQuestNpc(actor,command.Npc)
            ||(rule.Banned&(1<<actor.Job))!=0&&(rule.Branch==0||rule.Branch==(actor.Gameplay.Progression.GrowType&15)))
            throw new InvalidDataException("当前城镇、等级或职业不符合这位 NPC 的要求。");
        var old=data.Rows.SingleOrDefault(r=>r.Npc==rule.Owner);
        string day=Day(now);
        var state=old??new LocalFavorRelation(rule.Owner,0,0,day,[0,0,0,0]);
        if(command.Action==1)
        {
            if(state.Points<rule.Close||command.Colors.IsDefaultOrEmpty||command.Colors.Length%2!=0)
                throw new InvalidDataException("达到亲密阶段后方可更换外观。");
            int mask=0;
            var colors=state.Colors.ToArray();
            for(int n=0;n<command.Colors.Length;n+=2)
            {
                int index=command.Colors[n];byte color=command.Colors[n+1];
                if(index>=colors.Length||(mask&(1<<index))!=0||!Palette.Contains(color))
                    throw new InvalidDataException("请选择有效的外观部位和颜色。");
                mask|=1<<index;
                colors[index]=color;
            }
            return new(old,state with {Colors=[..colors]},before,[],0,false);
        }
        byte sent=state.Count(day);
        if(sent>=Limit)throw new LocalFavorRejected(102,"今日赠礼次数已用完。");
        var row=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0&&r.Slot==command.Slot);
        bool cube=command.Action==0;
        if(row is null||command.Action is not (0 or 2)
            ||(cube?!LocalSharedMaterialRules.IsShared(row):!LocalItemQuickSlots.OpenInventory(row,before)||LocalSharedMaterialRules.IsShared(row))
            ||!LocalItemRules.OrdinaryNew(row)||row.Attributes.Locked||row.Attributes.ExpiresAt is {} until&&until<=now.ToUnixTimeSeconds())
            throw new LocalFavorRejected(cube?(byte)22:(byte)1,"请核对赠礼栏位、道具锁和有效期。");
        uint item=row.Template.TemplateId;
        var gift=Gifts.GetValueOrDefault((rule.Owner,item))??Gifts.GetValueOrDefault((0u,item));
        if(gift==null||row.Count<gift.Cost)
            throw new LocalFavorRejected(cube?(byte)22:(byte)1,"这位 NPC 不接受该物品或所选格数量不足。");
        var tasks=Challenges.Where(c=>c.Owner==rule.Owner&&!data.Completed.Contains(c.Id)).ToArray();
        if(state.Points>=rule.Ceiling&&!tasks.Any(c=>c.Item==item))
            throw new InvalidDataException("好感度已满。");
        int delta=Math.Min(rule.Ceiling-state.Points,gift.Min+draw(gift.Max-gift.Min+1));
        var next=state with {Points=state.Points+delta,Day=day,Given=(byte)(sent+1)};
        var completed=tasks.Where(c=>c.Item==0?next.Points>=rule.Close:c.Item==item).Select(c=>c.Id).ToImmutableArray();
        var after=LocalAssetMutations.PlanChange(account,before,[new(row.InstanceId,gift.Cost,row)],[],new());
        return new(old,next,after,completed,checked((ushort)delta));
    }
}
