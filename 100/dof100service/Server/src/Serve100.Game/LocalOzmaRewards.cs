using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

/// <summary>One guide-phase squad_item draw followed by one choice per booster group.</summary>
public class LocalRaidRewards
{
    public sealed record Choice(LocalItemTemplate Template,int Weight,uint Count);
    public sealed record Booster(uint Id,int Weight,ImmutableArray<ImmutableArray<Choice>> Groups,bool EpicExchange);

    public uint Dungeon {get;}
    public string ResourceHash {get;}
    public ImmutableArray<Booster> Boxes {get;}
    public LocalRaidTrophyPool? TrophyPool {get;init;}

    public LocalRaidRewards(uint dungeon,string resourceHash,ImmutableArray<Booster> boxes)
    {
        bool siroco=LocalSirocoRun.RewardMap(dungeon)||dungeon==LocalSirocoChallenge.Last;
        if(!LocalOzmaRun.StageReward(dungeon)&&!siroco||resourceHash.Length!=64||!resourceHash.All(Uri.IsHexDigit)
            ||boxes.IsDefaultOrEmpty||boxes.Any(box=>box.Weight<=0||box.Groups.IsDefaultOrEmpty||box.Groups.Length>(LocalSirocoRun.IsHard(dungeon)?4:3)
                ||box.Groups.Any(group=>group.IsDefaultOrEmpty||group.Any(item=>item.Weight<=0||item.Count==0
                    ||item.Count>item.Template.StackLimit||!LocalItemRules.ValidTemplate(item.Template)
                    ||LocalDungeonDropRules.HasLifetime(item.Template)&&!(dungeon==LocalSirocoChallenge.Last
                        &&item.Template is {TemplateId:490019787 or 10319561,WeeklyDeletionDay:4,DailyDeletion:false,
                            RelativeLifetimeSeconds:0,ResourceExpiration:null,FatigueTimeMonthlyDeletion:false})
                    ||item.Template.InitialSealed&&!siroco))))
            throw new InvalidDataException("Invalid raid phase rewards");
        Dungeon=dungeon;ResourceHash=resourceHash;Boxes=boxes;
    }

    public LocalSystemMailDraft Plan(Guid runId,DateTimeOffset? clearedAt=null)
    {
        if(runId==Guid.Empty)throw new InvalidDataException("raid rewards require the committed run identity");
        if(Dungeon==LocalSirocoChallenge.Last&&clearedAt is null)
            throw new InvalidDataException("Siroco challenge mail needs its clear timestamp");
        string owner=Dungeon==LocalSirocoChallenge.Last?"SirocoChallenge":LocalSirocoRun.RewardMap(Dungeon)?"Siroco":"OzmaGuide";
        var attachments=Draw(Boxes,owner,runId,Dungeon,ResourceHash,clearedAt??DateTimeOffset.UnixEpoch);
        if(Dungeon==LocalSirocoChallenge.Last)
            return new("希洛克征战模式","希洛克征战通关奖励","已通关阴影之棺，请领取征战奖励。",0,attachments);
        if(LocalSirocoRun.RewardMap(Dungeon))
        {
            string phase=LocalSirocoRun.FirstReward(Dungeon)?"第一阶段":"第二阶段";
            string label=Dungeon is 100000401 or 100000411?"希洛克引导":LocalSirocoRun.IsHard(Dungeon)?"希洛克困难":"希洛克";
            string subject=label+phase+"奖励";
            return new("希洛克攻坚战",subject,subject,0,attachments);
        }
        string title=Dungeon switch {400001552=>"奥兹玛引导第一阶段奖励",400001555=>"奥兹玛引导第二阶段奖励",
            100000601=>"奥兹玛第一阶段奖励",_=>"奥兹玛第二阶段奖励"};
        return new("奥兹玛攻坚战",title,title,0,attachments);
    }

    internal static ImmutableArray<LocalAssetGrant> Draw(ImmutableArray<Booster> boxes,string owner,Guid runId,
        uint dungeon,string resourceHash,DateTimeOffset clearedAt)
    {
        // A retried delivery must reproduce both its weighted choices and equipment quality.
        int draw=0;
        int Next(int upper)
        {
            ulong bound=(ulong)upper,limit=ulong.MaxValue-ulong.MaxValue%bound;
            ulong value;
            do
            {
                string seed=FormattableString.Invariant($"{owner}/v1/{runId:N}/{dungeon}/{resourceHash}/{draw++}");
                value=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(seed)));
            }while(value>=limit);
            return (int)(value%bound);
        }
        T Pick<T>(ImmutableArray<T> rows,Func<T,int> weight)
        {
            int roll=Next(rows.Sum(weight));
            foreach(var row in rows)if((roll-=weight(row))<0)return row;
            throw new InvalidDataException("raid reward pool is empty");
        }

        var box=Pick(boxes,row=>row.Weight);
        var attachments=ImmutableArray.CreateBuilder<LocalAssetGrant>(box.Groups.Length);
        foreach(var group in box.Groups)
        {
            var item=Pick(group,row=>row.Weight);
            bool gear=item.Template.Kind!=LocalItemKind.Stackable;
            uint quality=gear?1u+(uint)Next(999999998):0u;
            var grant=LocalGiftBoxRules.Grant(item.Template,item.Count,clearedAt,quality);
            if(gear&&box.EpicExchange)grant=grant with {Attributes=grant.Attributes with {EpicExchangeInstance=true}};
            attachments.Add(grant);
        }
        return attachments.MoveToImmutable();
    }
}

public sealed class LocalOzmaRewards(uint dungeon,string resourceHash,ImmutableArray<LocalRaidRewards.Booster> boxes)
    :LocalRaidRewards(dungeon,resourceHash,boxes);

public static partial class LocalMailboxRules
{
    // CH78 failure returns the paid unit with the original deletion time, once per raid.
    internal static LocalMailboxState ReturnGuideTicket(LocalCharacter actor,Guid instance,LocalAssetGrant ticket,DateTimeOffset now,
        LocalClassicRaidRun? classic=null)
        =>DeliverCore(actor.Id,actor.Gameplay.Mailbox,classic==null?$"ozma-guide:refund:v1:{instance:N}":$"classic-raid:refund:v1:{instance:N}",
            new(classic==null?"奥兹玛攻坚战":LocalClassicRewards.Name(classic),"攻坚门票返还","本次攻坚未完成，随信返还重入门票。",0,[ticket]),
            checked((uint)now.ToUnixTimeSeconds()),false,true).Next;

    // Siroco equipment retains its initial seal. Challenge boxes use the PVF
    // weekly deletion day from the same timestamp as the committed delivery.
    internal static (LocalMailboxState Next,long MailId,bool Created) DeliverSiroco(ushort recipient,LocalMailboxState before,
        string key,LocalRaidRewards rewards,Guid runId,DateTimeOffset now)
    {
        if(!LocalSirocoRun.RewardMap(rewards.Dungeon)&&rewards.Dungeon!=LocalSirocoChallenge.Last)
            throw new InvalidDataException("Missing Siroco reward source");
        return DeliverCore(recipient,before,key,rewards.Plan(runId,now),checked((uint)now.ToUnixTimeSeconds()),false,true);
    }
}
