using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    // etc/amplifyitem.etc is the global amplification book registry. Every book id
    // appears under invest (0), reinvest (1) or random upgrade (2) with the attribute
    // option the client may pick and how many books one use consumes.
    private sealed record AmplifyBookRegistration(byte Action,uint ItemId,int MaterialCount,int Option,int MaximumUpgradeLevel);

    private ImmutableDictionary<uint,AmplifyBookRegistration> _amplifyBooks=ImmutableDictionary<uint,AmplifyBookRegistration>.Empty;
    private ImmutableArray<(int Value,int Weight)> _amplifyRandomTypes=ImmutableArray<(int Value,int Weight)>.Empty;
    private int _amplifyMinimumLevel=55;
    private ImmutableDictionary<int,float> _amplifyBases=ImmutableDictionary<int,float>.Empty;
    private ImmutableDictionary<int,float> _amplifyRarityWeights=ImmutableDictionary<int,float>.Empty;
    private bool _amplifyPrepared;

    // The identified option starts with a rarity-scaled base. The upgrade
    // level affects a separate bonus and must not be added to this value.
    public ushort InitialAmplificationValue(LocalItemTemplate template,byte type)
    {
        // GM creates the item directly. Equipment level, grade and book-use
        // restrictions belong to in-game crafting. Rarity only scales the stat.
        lock(_preparationGate)
        {
            if(!_amplifyPrepared)PrepareTickets([]);
        }
        if(template.Kind==LocalItemKind.Stackable || _resources.TryResolve("equipment",template.TemplateId) is not {} path
            ||_resources.Hash(path)!=template.ResourceHash)
            throw new InvalidDataException("装备资源不匹配，请重新选择装备。");
        var rarityText=CommerceResourceTexts.Section(_resources.Text(path),"rarity").Trim();
        int rarity=rarityText.Length==0?0:CraftInt(rarityText,7);
        float value=_amplifyBases.GetValueOrDefault(type)*_amplifyRarityWeights.GetValueOrDefault(rarity);
        if(value is <1 or >ushort.MaxValue)throw new InvalidDataException("该装备没有可用的增幅属性数据。");
        return (ushort)value;
    }

    private void PrepareAmplifyBooks()
    {
        if(_amplifyPrepared)return;
        _amplifyPrepared=true;
        const string path="etc/amplifyitem.etc";
        string? text=_resources.OptionalText(path);
        if(text is null)return;

        var options=new Dictionary<string,int>(StringComparer.Ordinal);
        string[] mapping=CraftTokens(CommerceResourceTexts.Section(text,"option mapping table"));
        if(mapping.Length<2 || mapping.Length%2!=0)
            throw new InvalidDataException("Amplification option mapping requires name/number pairs");
        for(int at=0;at<mapping.Length;at+=2)
        {
            string name=OptionName(mapping[at]);
            if(!options.TryAdd(name,CraftInt(mapping[at+1],6)))
                throw new InvalidDataException("Amplification option mapping repeats "+name);
        }

        var randomTypes=ImmutableArray.CreateBuilder<(int Value,int Weight)>();
        var bases=ImmutableDictionary.CreateBuilder<int,float>();
        string[] data=CraftTokens(CommerceResourceTexts.Section(text,"option data"));
        if(data.Length==0 || data.Length%3!=0)
            throw new InvalidDataException("Amplification option weights require name/weight pairs");
        for(int at=0;at<data.Length;at+=3)
        {
            int type=Option(options,OptionName(data[at]),1,4);
            int weight=CraftInt(data[at+1],int.MaxValue);
            if(weight<=0)throw new InvalidDataException("Amplification option weight cannot be zero");
            randomTypes.Add((type,weight));
            bases[type]=CraftFloat(data[at+2]);
        }
        if(randomTypes.Count==0)throw new InvalidDataException("Amplification option weights are empty");

        string[] constants=CraftTokens(CommerceResourceTexts.Section(text,"equip level const"));
        if(constants.Length!=1)throw new InvalidDataException("Amplification equipment level constant requires one operand");
        int minimum=CraftInt(constants[0],100);
        if(minimum<=0)throw new InvalidDataException("Amplification equipment level constant is invalid");

        var registrations=new Dictionary<uint,AmplifyBookRegistration>();
        var conflicts=new HashSet<uint>();
        void Section(string tag,byte action,int stride)
        {
            string[] tokens=CraftTokens(CommerceResourceTexts.Section(text,tag));
            if(tokens.Length==0 || tokens.Length%stride!=0)
                throw new InvalidDataException("Amplification book registrations require fixed strides: "+tag);
            for(int at=0;at<tokens.Length;at+=stride)
            {
                int option=Option(options,OptionName(tokens[at]),1,6);
                uint id=checked((uint)CraftInt(tokens[at+1],int.MaxValue));
                int count=CraftInt(tokens[at+2],1000);
                if(id==0 || count<=0)throw new InvalidDataException("Amplification book registration is invalid");
                int maximum=stride==4?CraftInt(tokens[at+3],255):0;
                var row=new AmplifyBookRegistration(action,id,count,option,maximum);
                if(registrations.TryGetValue(id,out var prior))
                {
                    if(prior!=row)conflicts.Add(id);
                    continue;
                }
                registrations.Add(id,row);
            }
        }
        Section("invest option",0,3);
        Section("reinvest option",1,4);
        Section("random invest upgrade option",2,3);
        foreach(uint id in conflicts)registrations.Remove(id);

        _amplifyMinimumLevel=minimum;
        _amplifyBases=bases.ToImmutable();
        if(CommerceResourceTexts.Section(text,"rarity weight").Length!=0)
            _amplifyRarityWeights=CraftNamedFloats(CraftScript(text),"rarity weight");
        _amplifyRandomTypes=randomTypes.ToImmutable();
        _amplifyBooks=registrations.ToImmutableDictionary(row=>row.Key,row=>row.Value);
    }
    private static string OptionName(string token)
    {
        if(token.Length>=2 && token[0]=='`' && token[^1]=='`')return token[1..^1];
        throw new InvalidDataException("Amplification option name requires backticks");
    }
    private static int Option(Dictionary<string,int> options,string name,int minimum,int maximum)
        =>options.TryGetValue(name,out int option) && option>=minimum && option<=maximum
            ?option:throw new InvalidDataException("Amplification option is unsupported: "+name);

    // A book parsed from its own random-value section still needs the archive
    // registration: action and option decide how the client's selection is read.
    private LocalEquipmentTicketDefinition AttachRegistration(LocalEquipmentTicketDefinition ticket)
    {
        if(!_amplifyBooks.TryGetValue(ticket.TemplateId,out var registration))return ticket;
        return ticket with
        {
            BookAction=registration.Action,BookOption=registration.Option,BookMaterialCount=registration.MaterialCount,
            BookMaximumUpgradeLevel=registration.MaximumUpgradeLevel,BookMinimumLevel=_amplifyMinimumLevel,
            BookTypeWeights=RegistrationTypes(registration.Option)
        };
    }
    // Books without ticket/random sections (invest and reinvest) exist only as
    // registrations, so their definition comes entirely from the archive.
    private LocalEquipmentTicketDefinition? RegisteredBook(uint id,string path,string text)
    {
        if(!_amplifyBooks.TryGetValue(id,out var registration))return null;
        if(!CommerceResourceTexts.Section(text,"stackable type").Contains("[etc]",StringComparison.OrdinalIgnoreCase))
            return null;
        ImmutableArray<(int Value,int Weight)> levels=ImmutableArray<(int Value,int Weight)>.Empty;
        if(registration.Action==2)
        {
            string random=CommerceResourceTexts.Section(text,"amplification random value").Trim();
            if(random.Length==0)return null;
            var tokens=CraftTokens(random);
            if(tokens.Length<2 || tokens.Length%2!=0 || tokens.Length>64)
                throw new InvalidDataException("Amplification book random values require pairs");
            var values=ImmutableArray.CreateBuilder<(int Value,int Weight)>(tokens.Length/2);
            for(int at=0;at<tokens.Length;at+=2)
            {
                int level=CraftInt(tokens[at],31),weight=CraftInt(tokens[at+1],100000);
                if(level<1 || weight==0)throw new InvalidDataException("Amplification book random value is unsupported");
                values.Add((level,weight));
            }
            levels=values.MoveToImmutable();
        }
        return new(id,LocalEquipmentTicketKind.Book,0,levels,_resources.Hash(path))
        {
            BookAction=registration.Action,BookOption=registration.Option,BookMaterialCount=registration.MaterialCount,
            BookMaximumUpgradeLevel=registration.MaximumUpgradeLevel,BookMinimumLevel=_amplifyMinimumLevel,
            BookTypeWeights=RegistrationTypes(registration.Option)
        };
    }
    private ImmutableArray<(int Value,int Weight)> RegistrationTypes(int option)
        =>option==6?_amplifyRandomTypes
            :option is >=1 and <=4?ImmutableArray.Create((option,1))
            :ImmutableArray<(int Value,int Weight)>.Empty;
}
