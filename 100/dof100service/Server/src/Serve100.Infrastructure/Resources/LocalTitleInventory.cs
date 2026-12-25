using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>按本版称号任务的部位名和物品条件检查已提交或待提交的角色快照。</summary>
public sealed class LocalTitleInventory
{
    private readonly CommerceResourceTexts _resources;
    private readonly ConcurrentDictionary<uint,Part> _parts=new();
    private readonly record struct Part(string Name,int Rarity,bool IsClone,bool Hatched);
    public LocalTitleInventory(PvfResourceProvider resources):this(new CommerceResourceTexts(resources)){}
    internal LocalTitleInventory(CommerceResourceTexts resources)=>_resources=resources;

    private Part Read(uint id)
    {
        if(_resources.TryResolve("equipment",id) is not {} path)return default;
        string text=_resources.Text(path);
        string Field(string name)=>CommerceResourceTexts.Section(text,name).Trim();
        int Number(string name)=>int.TryParse(Field(name),out int n)?n:-1;
        try
        {
            string type=Field("equipment type");
            int end=type.IndexOf(']');
            if(end<3||!type.StartsWith("`[",StringComparison.Ordinal))return default;
            string name=type[2..end];
            if(name=="creature")
            {
                bool hatched=Number("sub type")==0&&_resources.TryResolve("creature",Number("creature species")) is {} species
                    &&int.TryParse(CommerceResourceTexts.Section(_resources.Text(species),"max level"),out int max)&&max>0;
                return new(name,-1,false,hatched);
            }
            bool clone=name.EndsWith(" avatar",StringComparison.Ordinal)&&Number("grade") is 3 or 4
                &&Field("item category").Contains("`clear avatar`",StringComparison.Ordinal);
            return new(name,Number("rarity"),clone,false);
        }
        catch(InvalidDataException){return default;} // 不明确的元数据不能授予称号。
    }

    private Part Get(uint id)=>_parts.GetOrAdd(id,static (key,catalog)=>catalog.Read(key),this);
    public bool IsWhite(uint item)=>Get(item) is {Rarity:0,Name:"weapon" or "coat" or "shoulder" or
        "pants" or "shoes" or "waist" or "amulet" or "wrist" or "ring" or "support" or "magic stone" or "earring"};

    public void Prepare(LocalCharacter character,LocalAssetsSnapshot assets)
    {
        foreach(var row in assets.Worn)if(row.Slot is 12 or >=14 and <=23)Get(row.Template.TemplateId);
        foreach(var row in character.Gameplay.SpecialAssets.Items)
            if(row.Pet!=null||row.Avatar!=null&&row.Location==3&&row.Slot<8)Get(row.Template.TemplateId);
    }

    public LocalCharacter Apply(LocalCharacter character,LocalAssetsSnapshot assets,ImmutableArray<LocalTitleRule> rules,long now)
    {
        var special=character.Gameplay.SpecialAssets.Items;
        var worn=assets.Worn;
        bool Live(LocalItemAttributes a)=>a.ExpiresAt is not {} until||until>now;
        bool Equipped(LocalTitleRule rule)
        {
            if(rule.Tags.IsEmpty||rule.Data.Length!=2*rule.Tags.Length)return false;
            for(int i=0;i<rule.Tags.Length;i++)
            {
                string tag=rule.Tags[i];
                if(!worn.Any(row=>row.Slot is 12 or >=14 and <=23&&row.Slot==row.Template.WornSlot&&LocalItemRules.WearSlot(row)&&Live(row.Attributes)
                    &&row.Template.MinimumLevel>=rule.Data[2*i+1]&&Get(row.Template.TemplateId) is {Rarity:>=2 and <=7 and not 5} part
                    &&part.Name==tag&&part.Rarity>=rule.Data[2*i]))return false;
            }
            return true;
        }
        bool Held(ImmutableArray<int> data)
        {
            if(data.IsEmpty||data.Length%2!=0)return false;
            for(int i=0;i<data.Length;i+=2)
            {
                long needed=data[i+1];
                foreach(var row in assets.Items)
                    if(row.Location==0&&row.Template.TemplateId==data[i]&&Live(row.Attributes))needed-=row.Count;
                if(needed>0)return false;
            }
            return true;
        }
        bool Avatar(LocalSpecialAsset row)=>row.Avatar!=null&&Live(row.Attributes)
            &&(row.Location==1||row.Location==3&&LocalSpecialAssetsRules.FitsWornSlot(row.Template,row.Slot));
        bool Clones(LocalTitleRule rule)=>rule.Tags.Length==8&&Enumerable.Range(0,8).All(slot=>
            special.Any(row=>row.Location==3&&row.Slot==slot&&Avatar(row)
                &&Get(row.Template.TemplateId) is {IsClone:true} part&&part.Name==rule.Tags[slot]));

        foreach(var rule in rules)
        {
            if(rule.Quest is not (>=6565 and <=6568 or >=6580 and <=6583 or >=6585 and <=6588)
                ||rule.Disabled||character.Level<rule.MinimumLevel||LocalTitleQuestRules.Remaining(character,rule)==0)continue;
            bool earned=rule.Quest switch
            {
                >=6565 and <=6568=>Equipped(rule),
                6581=>rule.Data is [-7,var count]&&special.Count(Avatar)>=count,
                6582=>Clones(rule),
                6583=>rule.Data is [-7,var count]&&special.Where(row=>row.Pet is {NativeSerial:>0}
                    &&(row.Location==7&&row.Slot<160||row.Location==3&&row.Slot is 26 or 33)
                    &&Live(row.Attributes)&&Get(row.Template.TemplateId).Hatched)
                    .Select(row=>row.Pet!.NativeSerial).Distinct().Count()>=count,
                _=>Held(rule.Data)
            };
            if(earned)character=LocalTitleQuestRules.Credit(character,rule);
        }
        return character;
    }
}
