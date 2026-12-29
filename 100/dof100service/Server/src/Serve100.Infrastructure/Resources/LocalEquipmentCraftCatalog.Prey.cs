using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog:ILocalPreyCraftCatalog
{
    private sealed record PreyPath(int Group,uint Product,LocalPreyFees Fees);
    private sealed record PreyTable(string Hash,Dictionary<(LocalEquipmentCraftMethod Method,uint Source,uint Input),PreyPath> Paths,
        HashSet<uint> Weapons);
    private PreyTable? _preyTable;
    private LocalDarkRevelation? _darkRules;
    private readonly ConcurrentDictionary<uint,int> _preyGrades=[];
    private readonly ConcurrentDictionary<uint,LocalDarkRevelation> _darkWeapons=[];
    public LocalDarkRevelation? DarkWeapon(uint id)=>_darkWeapons.GetValueOrDefault(id);
    public int PreyGrade(uint id)=>_preyGrades.TryGetValue(id,out int grade)?grade:throw InvalidTransfer();
    public LocalPreyRecipe? PreyRecipe(LocalEquipmentCraftCommand command)
    {
        if(_preyTable is not {} table||!table.Paths.TryGetValue((command.Method,command.TemplateId,command.InheritTargetId),out var path)
            ||!_gearOutputs.TryGetValue(path.Product,out var output))return null;
        return new(path.Group,path.Fees,output,table.Hash);
    }
    public void PreparePrey(LocalEquipmentCraftCommand command,LocalItemAsset source)
    {
        lock(_preparationGate)
        {
            var table=_preyTable??=ReadPreyTable();
            uint id=command.TemplateId,second=command.InheritTargetId;
            if(command.Method==LocalEquipmentCraftMethod.DarkRevelation)
            {
                if(!table.Weapons.Contains(id))throw InvalidTransfer();
                PrepareCore([id]);PrepareWeapon(id);
                return;
            }
            if(!table.Paths.TryGetValue((command.Method,id,second),out var path))throw InvalidTransfer();
            PrepareCore([id,second,path.Product]);
            _gearOutputs.GetOrAdd(path.Product,TransferOutput);
            if(table.Weapons.Contains(id))PrepareWeapon(id);
            if(table.Weapons.Contains(second))PrepareWeapon(second);
            if(!path.Fees.Upgrade.IsDefault)
            {
                if(command.PreySelection?.Enchant!=false)Grade(source.Attributes.Enchantment);
                if(command.PreySelection?.Emblems!=false&&source.Raw119[60] is 1 or 2)
                    for(int i=0;i<source.Raw119[60];i++)Grade(BinaryPrimitives.ReadUInt32LittleEndian(source.Raw119.AsSpan(61+i*4,4)));
            }
        }
        void Grade(uint item)
        {
            if(item is 0 or uint.MaxValue||_preyGrades.ContainsKey(item))return;
            var text=_resources.Text(_resources.Resolve("stackable",item));
            if(GearNumbers(text,"rarity") is not [var rarity])throw InvalidTransfer();
            _preyGrades[item]=rarity;
        }
        void PrepareWeapon(uint weapon)
        {
            if(_darkWeapons.ContainsKey(weapon))return;
            string text=_resources.Text(_resources.Resolve("equipment",weapon));
            if(CrowSection(text,"custom ability type")!="dark revelation"||GearNumbers(text,"custom ability count") is not [2])
                throw InvalidTransfer();
            _darkWeapons[weapon]=_darkRules??=ReadDarkRules();
        }
    }

    private PreyTable ReadPreyTable()
    {
        const string file="etc/equipmentupgradesystem.etc";
        string text=_resources.Text(file);
        var fees=new Dictionary<(int Group,bool Fusion),LocalPreyFees>();
        var paths=new Dictionary<(LocalEquipmentCraftMethod,uint,uint),PreyPath>();
        static LocalPreyFees Fixed(int[] values)
        {
            if(values is not [..,0,>0])throw InvalidTransfer();
            return new(values[^1],GearCosts(values[..^2]));
        }
        foreach(string section in CrowBlocks(text,"group"))
        {
            if(GearNumbers(section,"index") is not [var group])throw InvalidTransfer();
            if(group is <1 or >4)continue;
            int[] materials=GearNumbers(section,"need item");
            if(group==4){fees[(4,false)]=Fixed(materials);continue;}
            if(GearNumbers(section,"addition need item") is not [0,>0 and var gold]||GearNumbers(section,"min upgrade") is not [var level]
                ||GearNumbers(section,"min Separate") is not [var forge])throw InvalidTransfer();
            ImmutableArray<float> Rates(string tag,int start)
            {
                var values=CrowSection(section,tag).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if(values.Length==0||values.Length%2!=0)throw InvalidTransfer();
                var rates=ImmutableArray.CreateBuilder<float>();
                for(int i=0;i<values.Length;i+=2)
                {
                    if(!int.TryParse(values[i],out int at)||at!=start+rates.Count+1
                        ||!float.TryParse(values[i+1],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out float rate)
                        ||!float.IsFinite(rate)||rate<=0)throw InvalidTransfer();
                    rates.Add(rate);
                }
                return rates.ToImmutable();
            }
            ImmutableDictionary<int,int> Surcharge(string tag)
            {
                int[] values=GearNumbers(section,tag);
                var prices=ImmutableDictionary.CreateBuilder<int,int>();
                for(int i=0;i<values.Length;i+=3)
                {
                    if(i+2>=values.Length||values[i+1]!=0||!prices.TryAdd(values[i],values[i+2]))throw InvalidTransfer();
                }
                return prices.ToImmutable();
            }
            var rule=new LocalPreyFees(gold,GearCosts(materials),level,forge,Rates("add upgrade rate",level),Rates("add separate rate",forge),
                Surcharge("card enchant need item"),Surcharge("emblem enchant need item"));
            fees[(group,false)]=rule;
            if(group<=2)fees[(group,true)]=rule with {Materials=GearCosts(GearNumbers(section,"fusion need item"))};
        }
        foreach(bool fusion in new[]{false,true})
        {
            var op=fusion?LocalEquipmentCraftMethod.PreyFusion:LocalEquipmentCraftMethod.PreyUpgrade;
            int[] data=GearNumbers(text,fusion?"fusion item list":"upgrade item list");
            int i=0;
            int Read()=>i<data.Length?data[i++]:throw InvalidTransfer();
            while(i<data.Length)
            {
                int group=Read();uint source=(uint)Read(),fixedId=fusion?(uint)Read():0;
                int size=Read();
                if(size<1||size>data.Length-i)throw InvalidTransfer();
                // 第 5 组是光影改造，另有复制封印与融合数据的要求。
                if(group==5){i+=size;continue;}
                if(!fees.TryGetValue((group,fusion),out var cost))throw InvalidTransfer();
                for(int n=0;n<size;n++)
                {
                    uint value=(uint)Read();
                    if(!paths.TryAdd((op,source,value),new(group,fixedId==0?value:fixedId,cost)))throw InvalidTransfer();
                }
            }
        }
        var weapons=new HashSet<uint>();
        var imprint=Fixed(GearNumbers(text,"prey weapon imprint need item"));
        int[] pairs=GearNumbers(text,"prey weapon imprint item list");
        for(int i=0;i<pairs.Length;i+=2)
        {
            if(i+1>=pairs.Length)throw InvalidTransfer();
            uint from=(uint)pairs[i],to=(uint)pairs[i+1];
            if(!weapons.Add(from)||!weapons.Add(to))throw InvalidTransfer();
            paths.Add((LocalEquipmentCraftMethod.PreyImprint,from,to),new(0,to,imprint));
        }
        return new(_resources.Hash(file),paths,weapons);
    }

    private LocalDarkRevelation ReadDarkRules()
    {
        const string file="etc/customability/darkrevelation.etc";
        string text=_resources.Text(file);
        var effects=ImmutableDictionary.CreateBuilder<byte,int>();
        int index=0;
        foreach(string group in CrowBlocks(text,"group"))
        {
            foreach(int value in GearNumbers(group,"indexes"))
                if(value is <1 or >255||!effects.TryAdd((byte)value,index))throw InvalidTransfer();
            index++;
        }
        var sets=ImmutableDictionary.CreateBuilder<int,ImmutableArray<ImmutableHashSet<uint>>>();
        foreach(string condition in CrowBlocks(text,"enchant condition"))
        {
            if(GearNumbers(condition,"slot") is not [var slot]||slot is not (0 or 1))throw InvalidTransfer();
            var parts=CrowBlocks(condition,"equipment").Select(group=>GearNumbers(group,"list").Select(id=>(uint)id).ToImmutableHashSet()).ToImmutableArray();
            if(parts.Length!=3||parts.Any(s=>s.IsEmpty)||!sets.TryAdd(slot,parts))throw InvalidTransfer();
        }
        if(sets.Count!=2||effects.Count==0)throw InvalidTransfer();
        return new(effects.ToImmutable(),sets.ToImmutable(),GearCosts(GearNumbers(text,"first material")),GearCosts(GearNumbers(text,"material")),
            GearCosts(GearNumbers(text,"remove material")),_resources.Hash(file));
    }
}
