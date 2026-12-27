using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalInventoryActionCatalog(PvfResourceProvider provider,LocalEmblemSocketCatalog emblems,
    ILocalQuestCatalog quests):ILocalInventoryActionCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly ConcurrentDictionary<uint,(LocalItemTemplate Template,ushort Story)> _items=new();
    private readonly ConcurrentDictionary<uint,LocalEquipmentEnchantDefinition> _beads=new();
    private readonly ConcurrentDictionary<uint,(string Hash,bool Creature,bool Gear,bool Title)> _equipment=new();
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
    private readonly Lazy<string> _allowed=new(()=>StoneTypes(provider.ReadText("etc/cargotransportstone.etc",1048576)));
    public ILocalEmblemCatalog Emblems=>emblems;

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
    private (string Hash,bool Creature,bool Gear,bool Title) Equipment(uint template)=>_equipment.GetOrAdd(template,id=>
    {
        string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
        string Field(string tag)=>CommerceResourceTexts.Section(text,tag).Trim();
        string type=Field("equipment type").Split('`').ElementAtOrDefault(1)??"";
        bool pet=type=="[creature]"&&Field("sub type")=="0";
        bool gear=Field("minimum level")=="100"&&Field("rarity")=="4"
            &&type.Length>0&&_allowed.Value.Contains("`"+type+"`",StringComparison.Ordinal)
            &&!text.Contains("[growth type]",StringComparison.OrdinalIgnoreCase)
            &&!text.Contains("[ban transport stone]",StringComparison.OrdinalIgnoreCase);
        return (_resources.Hash(path),pet,gear,type=="[title name]");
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
    public bool TitleFits(LocalItemTemplate template,int category,ushort cell,LocalCharacter actor,bool depositing)
    {
        var data=Equipment(template.TemplateId);
        if(!data.Title||template.ResourceHash!=data.Hash)return false;
        if(category==4)return _eventCells.Value.Contains(cell);
        var rule=_titleRules.Value.FirstOrDefault(r=>r.Category==category&&r.Slot==cell);
        return rule?.Item==template.TemplateId&&(!depositing||LocalTitleQuestRules.Remaining(actor,rule)!=0);
    }
    public bool IsPet(LocalSpecialTemplate template)=>template.Kind==LocalSpecialItemKind.Pet
        &&Equipment(template.TemplateId) is {Creature:true} data&&data.Hash==template.ResourceHash;
    public bool Transportable(LocalItemTemplate template)=>template.Kind is LocalItemKind.Equipment or LocalItemKind.Weapon
        &&template.MinimumLevel==100&&Equipment(template.TemplateId) is {Gear:true} data&&data.Hash==template.ResourceHash;
    private static string StoneTypes(string text)
    {
        var defs=LocalGameplayResourceText.Blocks(text,"stone type").Where(s=>s.StartsWith("4047 ",StringComparison.Ordinal)).ToArray();
        if(defs.Length!=1)throw new InvalidDataException("Transport stone policy is absent");
        string Field(string tag)=>LocalGameplayResourceText.Section(defs[0],"cargo transport stone "+tag);
        if(Field("grade")!="100 100 1"||Field("rarity weight")!="4 1"||Field("except index")!=""||Field("include index")!=""
            ||Field("except etc")!="`growthType` `periodEquipment`")
            throw new InvalidDataException("Transport stone policy changed");
        return Field("enable equip type");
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
            10306646=>"`[add crackofdaybreak dungeon enter count]` 1",
            LocalInventoryActionRules.Ticket=>"`[bright emblem upgrade]`",
            LocalInventoryActionRules.Stone=>"`[cargo transport stone]` 4047",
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
