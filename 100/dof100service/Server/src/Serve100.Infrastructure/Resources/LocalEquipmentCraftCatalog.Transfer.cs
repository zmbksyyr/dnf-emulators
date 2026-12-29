using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog:ILocalEquipmentTransferCatalog
{
    private sealed record TransferTable(string Hash,LocalCarvingFees Carve,LocalCarvingFees Inherit,
        LocalCarvingFees Upgrade,LocalCarvingFees Legendary,LocalCarvingFees Special,HashSet<uint> SpecialIds,
        Dictionary<uint,uint> Outputs,int[] CarveLevels,int[] InheritLevels,int[] DonorRarity,int[] ReceiverRarity);
    private TransferTable? _transferTable;
    private readonly ConcurrentDictionary<uint,LocalItemTemplate> _gearOutputs=[];
    private readonly ConcurrentDictionary<(uint Ticket,uint Item),LocalGearConversion> _conversions=[];
    private readonly ConcurrentDictionary<(uint Ticket,uint Item),LocalBreathChoice> _breaths=[];
    public LocalGearConversion? Conversion(uint ticket,uint input)=>_conversions.GetValueOrDefault((ticket,input));
    public LocalBreathChoice? Breath(uint material,uint input)=>_breaths.GetValueOrDefault((material,input));
    public void PrepareTransfer(LocalEquipmentCraftCommand command)
    {
        lock(_preparationGate)
        {
            uint id=command.TemplateId;
            if(command.Method==LocalEquipmentCraftMethod.Convert)
            {
                uint ticket=command.BookItemId??0;
                _conversions.GetOrAdd((ticket,id),key=>ReadConversion(key.Ticket,key.Item));
                return;
            }
            if(command.Method==LocalEquipmentCraftMethod.ChronicleBreath)
            {
                PrepareCore([id]);
                uint material=command.BookItemId??0;
                _breaths.GetOrAdd((material,id),key=>ReadBreath(key.Ticket,key.Item));
                return;
            }
            var table=_transferTable??=ReadTransfers();
            uint output=command.InheritTargetId;
            if(command.Mode==1)
            {
                if(!table.Outputs.TryGetValue(id,out uint actual)||actual!=output)throw InvalidTransfer();
                _gearOutputs.GetOrAdd(output,TransferOutput);
            }
            PrepareCore([id,output]);
        }
    }
    private LocalItemTemplate TransferOutput(uint id)
    {
        if(_textureItems==null)throw InvalidTransfer();
        _textureItems.Prepare([id]);
        if(_textureItems.Get(id) is {} item)return item;
        _textureItems.PrepareGm(id);
        return _textureItems.GetGm(id)??throw InvalidTransfer();
    }

    public LocalGearTransfer? Transfer(LocalEquipmentCraftCommand command)
    {
        if(_transferTable is not {} table||FindEquipment(command.TemplateId) is not {} from
            ||FindEquipment(command.InheritTargetId) is not {} to)return null;
        if(command.Mode==1)
        {
            if(table.Outputs.GetValueOrDefault(from.TemplateId)!=to.TemplateId
                ||_gearOutputs.GetValueOrDefault(to.TemplateId) is not {} output)return null;
            var cost=table.SpecialIds.Contains(from.TemplateId)?table.Special:
                from.MinimumLevel==100&&from.Rarity==6?table.Legendary:table.Upgrade;
            return new(cost,output,table.Hash);
        }
        bool inherit=command.Method==LocalEquipmentCraftMethod.Inherit;
        var levels=inherit?table.InheritLevels:table.CarveLevels;
        if(from.MinimumLevel<levels[0]||from.MinimumLevel>levels[1]||to.MinimumLevel<levels[2]||to.MinimumLevel>levels[3]
            ||!table.DonorRarity.Contains(from.Rarity)||!table.ReceiverRarity.Contains(to.Rarity))return null;
        return new(inherit?table.Inherit:table.Carve,null,table.Hash);
    }
    private static InvalidDataException InvalidTransfer()=>new("No matching equipment conversion or material table");
    private static int[] GearNumbers(string text,string tag)=>CrowNumbers(CommerceResourceTexts.Section(text,tag));
    private static ImmutableArray<LocalGearCost> GearCosts(int[] values)
    {
        if(values.Length%2!=0||values.Any(x=>x<=0))throw InvalidTransfer();
        var result=ImmutableArray.CreateBuilder<LocalGearCost>();
        for(int i=0;i<values.Length;i+=2)result.Add(new((uint)values[i],(uint)values[i+1]));
        if(result.Select(x=>x.Id).Distinct().Count()!=result.Count)throw InvalidTransfer();
        return result.ToImmutable();
    }
    private TransferTable ReadTransfers()
    {
        const string path="etc/equipmentupgradesystem.etc";
        string text=_resources.Text(path);
        string carve=CommerceResourceTexts.Block(text,"equip carving");
        string inherit=CommerceResourceTexts.Block(text,"equip inherit");
        string upgrade=CommerceResourceTexts.Block(text,"equip upgrade season3");
        static LocalCarvingFees Fixed(int[] pairs)=>pairs.Length>0?new(GearCosts(pairs),0,0,0,0,0,[],[],[]):throw InvalidTransfer();
        static LocalCarvingFees WithOptions(string section)
        {
            int[] levels=GearNumbers(section,"select start"),stone=GearNumbers(section,"enchant material");
            int[] normal=GearNumbers(section,"upgrade cost"),amp=GearNumbers(section,"amplify cost"),forge=GearNumbers(section,"genuine cost");
            var costs=GearCosts(GearNumbers(section,"material"));
            if(levels.Length!=3||stone is not [>0,>0]||costs.IsEmpty||normal.Length==0||amp.Length==0||forge.Length==0
                ||GearNumbers(section,"emblem cost").Any(n=>n!=0))throw InvalidTransfer();
            return new(costs,(uint)stone[0],(uint)stone[1],levels[0],levels[1],levels[2],normal,amp,forge);
        }
        var outputs=new Dictionary<uint,uint>();
        int[] source=GearNumbers(text,"upgrade item season3 list");
        if(source.Length==0||source.Length%2!=0)throw InvalidTransfer();
        for(int i=0;i<source.Length;i+=2)
            if(source[i]<=0||source[i+1]<=0||!outputs.TryAdd((uint)source[i],(uint)source[i+1]))throw InvalidTransfer();
        var special=GearNumbers(upgrade,"100lv special legendary upgrade list").Select(x=>(uint)x).ToHashSet();
        var from=GearNumbers(carve,"material rarity list");var to=GearNumbers(carve,"result rarity list");
        var a=GearNumbers(carve,"level range");var b=GearNumbers(inherit,"level range");
        if(a.Length!=4||b.Length!=4||!from.SequenceEqual(GearNumbers(inherit,"material rarity list"))
            ||!to.SequenceEqual(GearNumbers(inherit,"result rarity list"))
            ||GearNumbers(inherit,"inherit material index") is not [var ore]||GearNumbers(inherit,"inherit cost") is not [var count])
            throw InvalidTransfer();
        return new(_resources.Hash(path),WithOptions(carve),Fixed([ore,count]),WithOptions(upgrade),
            Fixed(GearNumbers(upgrade,"100lv legendary upgrade cost")),Fixed(GearNumbers(upgrade,"100lv special legendary upgrade cost")),
            special,outputs,a,b,from,to);
    }
}
