using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

/// <summary>One guide-phase squad_item draw followed by one choice per booster group.</summary>
public sealed class LocalOzmaRewards
{
    public sealed record Choice(LocalItemTemplate Template,int Weight,uint Count);
    public sealed record Booster(uint Id,int Weight,ImmutableArray<ImmutableArray<Choice>> Groups,bool EpicExchange);

    public uint Dungeon {get;}
    public string ResourceHash {get;}
    public ImmutableArray<Booster> Boxes {get;}

    public LocalOzmaRewards(uint dungeon,string resourceHash,ImmutableArray<Booster> boxes)
    {
        if(dungeon is not (400001552 or 400001555)||resourceHash.Length!=64||!resourceHash.All(Uri.IsHexDigit)
            ||boxes.IsDefaultOrEmpty||boxes.Any(box=>box.Weight<=0||box.Groups.IsDefaultOrEmpty||box.Groups.Length>3
                ||box.Groups.Any(group=>group.IsDefaultOrEmpty||group.Any(item=>item.Weight<=0||item.Count==0
                    ||item.Count>item.Template.StackLimit||!LocalItemRules.ValidTemplate(item.Template)
                    ||item.Template.InitialSealed||LocalDungeonDropRules.HasLifetime(item.Template)))))
            throw new InvalidDataException("Invalid Ozma guide phase rewards");
        Dungeon=dungeon;ResourceHash=resourceHash;Boxes=boxes;
    }

    public LocalSystemMailDraft Plan(Guid runId)
    {
        if(runId==Guid.Empty)throw new InvalidDataException("Ozma guide rewards require the committed run identity");
        // A retried delivery must reproduce both its weighted choices and equipment quality.
        int draw=0;
        int Next(int upper)
        {
            ulong bound=(ulong)upper,limit=ulong.MaxValue-ulong.MaxValue%bound;
            ulong value;
            do
            {
                string seed=FormattableString.Invariant($"OzmaGuide/v1/{runId:N}/{Dungeon}/{ResourceHash}/{draw++}");
                value=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(seed)));
            }while(value>=limit);
            return (int)(value%bound);
        }
        T Pick<T>(ImmutableArray<T> rows,Func<T,int> weight)
        {
            int roll=Next(rows.Sum(weight));
            foreach(var row in rows)if((roll-=weight(row))<0)return row;
            throw new InvalidDataException("Ozma guide reward pool is empty");
        }

        var box=Pick(Boxes,row=>row.Weight);
        var attachments=ImmutableArray.CreateBuilder<LocalAssetGrant>(box.Groups.Length);
        foreach(var group in box.Groups)
        {
            var item=Pick(group,row=>row.Weight);
            bool gear=item.Template.Kind!=LocalItemKind.Stackable;
            uint quality=gear?1u+(uint)Next(999999998):0u;
            var grant=LocalGiftBoxRules.Grant(item.Template,item.Count,DateTimeOffset.UnixEpoch,quality);
            if(gear&&box.EpicExchange)grant=grant with {Attributes=grant.Attributes with {EpicExchangeInstance=true}};
            attachments.Add(grant);
        }
        string title=Dungeon==400001552?"奥兹玛引导第一阶段奖励":"奥兹玛引导第二阶段奖励";
        return new("奥兹玛攻坚战",title,title,0,attachments.MoveToImmutable());
    }
}
