using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    // C271 的 [need material] 为购买价。实际转换读取 EQU 的 emancipate
    // 或 STK 内含原件的那一组，不把其余备选装备一并扣除。
    private LocalGearConversion ReadConversion(uint ticket,uint source)
    {
        string bookPath=_resources.Resolve("stackable",ticket),path=_resources.Resolve("equipment",source);
        string book=_resources.Text(bookPath),item=_resources.Text(path);
        if(GearNumbers(book,"emancipate ticket") is not [var kind]||GearNumbers(book,"minimum level") is not [>0 and var level])
            throw InvalidTransfer();
        int rate=10000;
        int[] target;
        ImmutableArray<LocalGearCost> costs;
        if(kind is 21 or 24)
        {
            if(!book.Contains("[maintain socket stat]",StringComparison.Ordinal))throw InvalidTransfer();
            string? found=null;
            var fees=new List<int>();
            foreach(string group in CrowBlocks(book,"emancipate group"))
            {
                int[] lines=GearNumbers(group,"input item");
                if(lines.Length%3!=0)throw InvalidTransfer();
                bool eligible=false;
                for(int i=0;i<lines.Length;i+=3)
                    if(lines[i+2]==0&&lines[i]==source&&lines[i+1]==1)eligible=true;
                if(!eligible)continue;
                if(found!=null)throw InvalidTransfer();
                found=group;
                int position=1;
                for(int i=0;i<lines.Length;i+=3)
                {
                    if(lines[i+2]==0)continue;
                    if(lines[i+2]!=position++)throw InvalidTransfer();
                    fees.Add(lines[i]);fees.Add(lines[i+1]);
                }
            }
            if(found==null)throw InvalidTransfer();
            target=GearNumbers(found,"output item");
            costs=GearCosts([..fees]);
            if(kind==24)
            {
                if(CrowSection(book,"maintain ability")!="grade enchant"||GearNumbers(book,"success rate") is not [>0 and <=10000 and var chance]
                    ||costs.IsEmpty||GearNumbers(item,"rarity") is not [6]||GearNumbers(item,"minimum level") is not [100])throw InvalidTransfer();
                rate=chance;
            }
            else if(GearNumbers(book,"success rate").Length!=0)throw InvalidTransfer();
        }
        else
        {
            string recipe=CommerceResourceTexts.Block(item,"emancipate");
            if(kind is 0 or 1)
            {
                if(GearNumbers(item,"rarity") is not [5]||GearNumbers(recipe,"emancipate type").Length!=0
                    ||GearNumbers(recipe,"input") is not [3290,>0])throw InvalidTransfer();
            }
            else if(kind is not (>=8 and <=20 or 22 or 23)||GearNumbers(recipe,"emancipate type") is not [var type]||type!=kind)
                throw InvalidTransfer();
            if(kind==18&&(GearNumbers(book,"emancipate grade max") is not [10]||GearNumbers(book,"emancipate amplify max") is not [10]
                ||GearNumbers(book,"emancipate genuineGrade max") is not [4]))throw InvalidTransfer();
            target=GearNumbers(recipe,"output");
            costs=GearCosts(GearNumbers(recipe,"input"));
            if(costs.IsEmpty)throw InvalidTransfer();
        }
        if(target is not [>0 and var product,1]||product==source)throw InvalidTransfer();
        uint id=(uint)product;
        var output=_gearOutputs.GetOrAdd(id,TransferOutput);
        if(output.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon)
            ||kind is 19 or 23&&output.Kind!=LocalItemKind.Weapon)throw InvalidTransfer();
        if(kind==24)
        {
            string result=_resources.Text(_resources.Resolve("equipment",id));
            if(output.MinimumLevel!=100||GearNumbers(result,"rarity") is not [4]||GearNumbers(result,"remodel group") is not [1])
                throw InvalidTransfer();
        }
        return new(kind,level,_resources.Hash(bookPath),_resources.Hash(path),output,costs,rate);
    }

    private readonly Dictionary<string,Dictionary<(byte,byte,string),uint>> _forceOptions=new();
    private LocalBreathChoice ReadBreath(uint material,uint input)
    {
        string path=_resources.Resolve("stackable",material);
        string book=_resources.Text(path);
        string script=CrowSection(book,"import script").ToLowerInvariant();
        string item=_resources.Text(_resources.Resolve("equipment",input));
        if(GearNumbers(book,"type") is not [>=0 and <=2 and var color]||script!=$"dimensionforce_{"rbg"[color]}.stk"
            ||GearNumbers(book,"probability") is not [100,11 or 100]||GearNumbers(item,"rarity") is not [5]
            ||FindEquipment(input) is not {} gear)throw InvalidTransfer();
        if(!_forceOptions.TryGetValue(script,out var masks))
        {
            masks=[];
            foreach(string check in CrowBlocks(_resources.Text("stackable/"+script),"check"))
            {
                var match=Regex.Match(check,"^(\\d+)\\s+(\\d+)\\s+`([^`]+)`");
                if(!match.Success)continue;
                uint mask=0;
                foreach(Match m in Regex.Matches(check,@"(?m)^\[skill\]\s+(\d+)\s"))
                    if(byte.TryParse(m.Groups[1].Value,out byte option)&&option<32)mask|=1u<<option;
                foreach(int hidden in GearNumbers(check,"hide skill"))if(hidden<32)mask&=~(1u<<hidden);
                masks[(byte.Parse(match.Groups[1].Value),byte.Parse(match.Groups[2].Value),match.Groups[3].Value)]=mask;
            }
            _forceOptions.Add(script,masks);
        }
        var options=ImmutableDictionary.CreateBuilder<(byte,byte),uint>();
        foreach(Match m in Regex.Matches(CommerceResourceTexts.Section(item,"character item check"),"(\\d+)\\s+(\\d+)\\s+`([^`]+)`"))
        {
            byte job=byte.Parse(m.Groups[1].Value),grow=byte.Parse(m.Groups[2].Value);
            string part=m.Groups[3].Value;
            if(gear.EquipmentType=="["+part+"]"&&masks.TryGetValue((job,grow,part),out uint bits))
                options[(job,grow)]=bits;
        }
        if(options.Count==0)throw InvalidTransfer();
        return new(_resources.Hash(path),color,GearNumbers(book,"probability")[1],options.ToImmutable());
    }
}
