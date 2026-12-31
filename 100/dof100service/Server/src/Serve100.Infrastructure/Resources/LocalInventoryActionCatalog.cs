using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalInventoryActionCatalog(PvfResourceProvider provider,LocalEmblemSocketCatalog emblems,
    ILocalQuestCatalog quests,ILocalTownRoutes? towns=null):ILocalInventoryActionCatalog
{
    public bool IsSeriaRoom(ushort town,ushort area)=>towns?.IsRoom(town,area)==true;
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly ConcurrentDictionary<uint,(LocalItemTemplate Template,ushort Story)> _items=new();
    private readonly ConcurrentDictionary<uint,LocalEquipmentEnchantDefinition> _beads=new();
    private readonly ConcurrentDictionary<uint,(string Hash,bool Creature,bool Gear,bool Title,string Type,string Rarity,bool Growth)> _equipment=new();
    private readonly Lazy<ImmutableArray<LocalTitleRule>> _titleRules=new(()=>LocalTitleBookCatalog.Load(provider));
    private readonly Lazy<LocalEpicPieceCatalog> _epic=new(()=>new(provider));
    private readonly ConcurrentDictionary<uint,LocalItemTemplate> _outputs=new();
    public (LocalEpicPieceRecipe Recipe,LocalItemTemplate Template) EpicRecipe(uint equipment)
    {
        var recipe=_epic.Value.Recipe(equipment)??throw new InvalidDataException("Unknown epic recipe");
        var template=_outputs.GetOrAdd(equipment,id=>
        {
            string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
            if(CommerceResourceTexts.Section(text,"rarity").Trim()!="4")throw new InvalidDataException("Recipe must create epic equipment");
            var tokens=LocalPvfItemTemplates.HasQualificationField(text)?_resources.WeaponRequirementTokens(path):null;
            return LocalPvfGiftItemTemplates.Parse(id,true,text,_resources.Hash(path),tokens);
        });
        return (recipe,template);
    }
    private readonly Lazy<ImmutableHashSet<ushort>> _eventCells=new(()=>EventCells(provider.ReadText("etc/titlebook.etc",1048576)));
    private readonly Lazy<ImmutableDictionary<uint,uint>> _upgrades=new(()=>BrightTable(provider.ReadText("etc/brightemblem_chn.etc",1048576)));
    private readonly ConcurrentDictionary<uint,int?> _stoneTypes=new();
    private readonly ConcurrentDictionary<uint,LocalInventoryAction?> _dungeonTickets=new();
    public LocalInventoryAction? DungeonTicket(uint item)=>_dungeonTickets.GetOrAdd(item,id=>
    {
        if(!_resources.Index("stackable").ContainsKey(id))return null;
        var script=new GiftResourceScript(_resources.Text(_resources.Resolve("stackable",id)));
        // 只认动作标签和目标副本，同标签的道具编号效果相同。
        string action=script.Section("action type");
        if(action.StartsWith("`[add crackofdaybreak dungeon enter count]`",StringComparison.Ordinal))return LocalInventoryAction.DaybreakExtra;
        if(!action.StartsWith("`[add charac and account dungeonincount",StringComparison.Ordinal)
            ||!GiftResourceScript.Numbers(action).Any(n=>n==LocalCountedDungeon.Revelation))return null;
        if(action.StartsWith("`[add charac and account dungeonincount]`",StringComparison.Ordinal))return LocalInventoryAction.RevelationExtra;
        if(action.StartsWith("`[add charac and account dungeonincount reward]`",StringComparison.Ordinal))return LocalInventoryAction.RevelationRewardExtra;
        return null;
    });
    private readonly ConcurrentDictionary<int,StoneRule> _stoneRules=new();
    public ILocalEmblemCatalog Emblems=>emblems;
    private readonly ConcurrentDictionary<uint,bool> _converters=new();
    public bool OpensConverter(uint item)=>_converters.GetOrAdd(item,id=>_resources.TryResolve("stackable",id) is {} path
        &&new GiftResourceScript(_resources.Text(path)).Tags("action type") is ["item change" or "epic converter select type"]);

    public LocalEquipmentEnchantDefinition? PetBead(uint template)
    {
        try
        {
            return _beads.GetOrAdd(template,id=>
            {
                string path=_resources.Resolve("stackable",id),bead=_resources.Text(path);
                var card=_resources.Resolve("stackable",LocalEquipmentCraftCatalog.EnchantCardIdentity(bead));
                return LocalEquipmentCraftCatalog.ParseEnchant(id,bead,_resources.Hash(path),_resources.Text(card),_resources.Hash(card),true);
            });
        }
        catch(InvalidDataException){return null;}
    }
    private (string Hash,bool Creature,bool Gear,bool Title,string Type,string Rarity,bool Growth) Equipment(uint template)=>_equipment.GetOrAdd(template,id=>
    {
        string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
        string Field(string tag)=>CommerceResourceTexts.Section(text,tag).Trim();
        string type=Field("equipment type").Split('`').ElementAtOrDefault(1)??"";
        bool pet=type=="[creature]"&&Field("sub type")=="0";
        bool gear=!text.Contains("[ban transport stone]",StringComparison.OrdinalIgnoreCase);
        bool growth=text.Contains("[growth type]",StringComparison.OrdinalIgnoreCase);
        return (_resources.Hash(path),pet,gear,type=="[title name]",type,Field("rarity"),growth);
    });
    private static ImmutableHashSet<ushort> EventCells(string text)
    {
        var section=LocalGameplayResourceText.Blocks(text,"title collection info").Single(s=>s.StartsWith("`event` ",StringComparison.Ordinal));
        var data=LocalGameplayResourceText.Integers(section[7..]);
        var cells=ImmutableHashSet.CreateBuilder<ushort>();
        for(int i=1;i<data.Length;)
        {
            int cell=data[i++],kind=data[i++];
            if(kind==-1)continue;
            if(cell<0||cell>=data[0]||kind!=1||data[i++]!=-1||data[i++]!=1||data[i++]!=-1)
                throw new InvalidDataException("Unexpected physical title slot");
            cells.Add(checked((ushort)cell));
        }
        return cells.ToImmutable();
    }
    private readonly LocalPvfItemTemplates _titleItems=new(provider);
    public LocalTitleRule? TitleRule(int category,ushort cell)
        =>category==4?null:_titleRules.Value.FirstOrDefault(r=>r.Category==category&&r.Slot==cell);
    public LocalItemTemplate TitleReward(uint item)
    {
        _titleItems.Prepare([item]);
        return _titleItems.Get(item)??throw new InvalidDataException("Missing title equipment template");
    }
    public bool TitleFits(LocalItemTemplate template,int category,ushort cell)
    {
        var data=Equipment(template.TemplateId);
        if(!data.Title||template.ResourceHash!=data.Hash)return false;
        if(category==4)return _eventCells.Value.Contains(cell);
        return TitleRule(category,cell)?.Item==template.TemplateId;
    }
    public bool IsPet(LocalSpecialTemplate template)=>template.Kind==LocalSpecialItemKind.Pet
        &&Equipment(template.TemplateId) is {Creature:true} data&&data.Hash==template.ResourceHash;
    // 跨界石只按道具脚本的动作标签识别，规则编号对应 cargotransportstone.etc。
    public int? StoneType(uint item)=>_stoneTypes.GetOrAdd(item,id=>
    {
        const string tag="`[cargo transport stone]` ";
        if(!_resources.Index("stackable").ContainsKey(id))return null;
        string action=CommerceResourceTexts.Section(_resources.Text(_resources.Resolve("stackable",id)),"action type").Trim();
        return action.StartsWith(tag,StringComparison.Ordinal)
            &&int.TryParse(action.AsSpan(tag.Length),NumberStyles.None,CultureInfo.InvariantCulture,out int type)?type:null;
    });
    public bool Transportable(uint stone,LocalItemTemplate template)
    {
        if(template.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon)||template.TemplateId==0||StoneType(stone) is not {} type)return false;
        var rule=_stoneRules.GetOrAdd(type,id=>ReadStoneRule(provider.ReadText("etc/cargotransportstone.etc",1048576),id));
        var data=Equipment(template.TemplateId);
        if(data.Hash!=template.ResourceHash)return false;
        if(rule.Forced.Contains(template.TemplateId))return true;
        return data.Gear&&!(rule.ExceptGrowth&&data.Growth)&&rule.Types.Contains(data.Type)&&rule.Rarities.Contains(data.Rarity)
            &&rule.Levels.Any(x=>template.MinimumLevel>=x.Minimum&&template.MinimumLevel<=x.Maximum)
            &&!rule.Excluded.Contains(template.TemplateId)&&(rule.Included.IsEmpty||rule.Included.Contains(template.TemplateId));
    }
    private sealed record StoneRule(ImmutableArray<(int Minimum,int Maximum)> Levels,ImmutableHashSet<string> Rarities,ImmutableHashSet<string> Types,
        ImmutableHashSet<uint> Included,ImmutableHashSet<uint> Excluded,ImmutableHashSet<uint> Forced,bool ExceptGrowth);
    private static StoneRule ReadStoneRule(string text,int type)
    {
        string block=LocalGameplayResourceText.Blocks(text,"stone type").Single(s=>s.StartsWith(type.ToString(CultureInfo.InvariantCulture)+" ",StringComparison.Ordinal));
        string Field(string tag)=>LocalGameplayResourceText.Section(block,tag);
        // 等级为“下限 上限 权重”，品级为“品级 权重”。
        var grade=LocalGameplayResourceText.Integers(Field("cargo transport stone grade"));
        var rarity=LocalGameplayResourceText.Integers(Field("cargo transport stone rarity weight"));
        string except=Field("cargo transport stone except etc");
        if(grade.Length==0||grade.Length%3!=0||rarity.Length==0||rarity.Length%2!=0
            ||except is not ("" or "`growthType` `periodEquipment`"))
            throw new InvalidDataException("Transport stone policy changed");
        ImmutableHashSet<uint> Ids(string tag)=>LocalGameplayResourceText.Integers(Field(tag)).Select(x=>checked((uint)x)).ToImmutableHashSet();
        return new([..grade.Chunk(3).Select(x=>(x[0],x[1]))],
            rarity.Chunk(2).Select(x=>x[0].ToString(CultureInfo.InvariantCulture)).ToImmutableHashSet(),
            Field("cargo transport stone enable equip type").Split('`',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).ToImmutableHashSet(),
            Ids("cargo transport stone include index"),Ids("cargo transport stone except index"),
            Ids("force cargo transport stone include index"),except!="");
    }
    public uint BrightUpgrade(uint emblem)=>_upgrades.Value.GetValueOrDefault(emblem);
    private static ImmutableDictionary<uint,uint> BrightTable(string text)
    {
        var data=LocalGameplayResourceText.Integers(CommerceResourceTexts.Section(text,"bright emblem info"));
        var map=ImmutableDictionary.CreateBuilder<uint,uint>();
        for(int i=0;i<data.Length;)
        {
            int count=data[i++];
            if(count<=0||count>=data.Length-i||data[i]<=0)throw new InvalidDataException("Invalid bright emblem group");
            uint output=(uint)data[i++];
            for(int n=0;n<count;n++,i++)
                if(data[i]<=0||!map.TryAdd((uint)data[i],output))throw new InvalidDataException("Invalid or duplicate bright emblem input");
        }
        return map.ToImmutable();
    }
    public LocalItemTemplate Item(uint id)=>_items.GetOrAdd(id,Load).Template;
    public ushort StoryQuest(uint source)=>_items.GetOrAdd(source,Load).Story;
    private (LocalItemTemplate,ushort) Load(uint id)
    {
        string path=_resources.Resolve("stackable",id),text=_resources.Text(path);
        var script=new GiftResourceScript(text);
        ushort chapter=0;
        if(LocalInventoryActionRules.GunbladerBook(id))
        {
            uint page=id switch {490023497=>2,<=10303198=>id-10303196,_=>id-490008331};
            if(script.Section("action type")!="`[gunblader story book]`"||script.Section("stackable type")!="`[waste]` 1"
                ||script.Section("action usable place")!="`[village]` `[seria room]`"||script.Section("stack limit")!="1"
                ||script.Section("usable job")!="`[all]`"||script.Section("unlimited waste")!="1"
                ||script.Section("int data")!=page.ToString(CultureInfo.InvariantCulture)+" 1091"||script.Section("string data").Length==0)
                throw new InvalidDataException("Gunblader reading book changed");
        }
        if(LocalInventoryActionRules.Volume(id))
        {
            const string prefix="`[story book]` ";
            string value=script.Section("action type");
            if(!value.StartsWith(prefix,StringComparison.Ordinal)
                ||!ushort.TryParse(value.AsSpan(prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out chapter)
                ||!quests.StoryBookIds.Contains(chapter)||quests.Get(chapter) is not {UnsupportedReason:null,Kind:LocalQuestKind.StoryBook or LocalQuestKind.MeetNpc})
                throw new InvalidDataException("Story chapter is unavailable");
        }
        string? required=id switch
        {
            LocalInventoryActionRules.Ticket=>"`[bright emblem upgrade]`",
            LocalInventoryActionRules.Converter=>"`[ozma dedicated converter]`",
            >=490021205 and <=490021207=>"`[add ozma dedicated option]` "+(id-490021205).ToString(CultureInfo.InvariantCulture),
            _=>null
        };
        if(required is not null&&script.Section("action type")!=required)throw new InvalidDataException("Inventory action changed");
        var item=LocalPvfGiftItemTemplates.Parse(id,false,text,_resources.Hash(path));
        if(chapter!=0&&item.MinimumLevel<quests.Get(chapter)!.MinimumLevel)
            item=item with {MinimumLevel=quests.Get(chapter)!.MinimumLevel};
        return (item,chapter);
    }
}
