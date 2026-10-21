using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed class LocalAvatarConversionCatalog(PvfResourceProvider provider):ILocalAvatarConversionCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly object _gate=new();
    private readonly Dictionary<uint,LocalAvatarConversionDefinition> _sources=[];
    private readonly Dictionary<uint,LocalAvatarConversionTarget> _targets=[];
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _cases;
    public LocalAvatarConversionDefinition? GetConversion(uint id){lock(_gate)return _sources.GetValueOrDefault(id);}
    public LocalAvatarConversionTarget? GetTarget(uint id){lock(_gate)return _targets.GetValueOrDefault(id);}
    public void Prepare(uint source,uint input)
    {
        lock(_gate)
        {
            if(!_sources.TryGetValue(source,out var definition))
            {
                if(_sources.Count>=4096)throw new InvalidDataException("Conversion source catalog exceeds its bound");
                string path=_resources.Resolve("stackable",source),text=_resources.Text(path);
                definition=ParseSource(source,text,_resources.Hash(path));
                _sources.Add(source,definition);
            }
            if(!definition.Replacements.TryGetValue(input,out uint output))
                throw new InvalidDataException("This ticket does not list the selected avatar");
            foreach(uint id in new[]{input,output})
            {
                if(_targets.ContainsKey(id))continue;
                if(_targets.Count>=32768)throw new InvalidDataException("Conversion target catalog exceeds its bound");
                _cases??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
                string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
                var product=LocalPvfGiftSpecialResources.Parse(id,text,_resources.Hash(path),4,cases:_cases);
                byte grade=byte.Parse(new GiftResourceScript(text).Section("grade"),System.Globalization.CultureInfo.InvariantCulture);
                _targets.Add(id,new(product.Template,grade));
            }
        }
    }
    public static LocalAvatarConversionDefinition ParseSource(uint id,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        if(script.Section("name") is not ("`稀有克隆装扮升级券`" or "`神器克隆装扮升级券`"))
            throw new InvalidDataException("Conversion ticket family is unavailable");
        // Validate the complete action/acquisition grammar, including duplicated
        // blocks and action-limit indexes. No item-ID allowlist is shared across variants.
        if(!LocalPvfActionSourceAcquisition.RequireMetadata(script))
            throw new InvalidDataException("Conversion action metadata is unavailable");
        string action=script.Section("action type");
        const string prefix="`[change avatar]`";
        if(!action.StartsWith(prefix,StringComparison.Ordinal))throw new InvalidDataException("Conversion action differs");
        var values=Regex.Matches(action[prefix.Length..],@"[+-]?\d+").Select(m=>uint.Parse(m.Value,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var mappings=ImmutableDictionary.CreateBuilder<uint,uint>();
        var limitText=script.Section("stackable action limit indexes");
        var limits=limitText.Length==0?null:GiftResourceScript.Integers(limitText).ToHashSet();
        for(int i=0;i<values.Length;i+=4)
            if(limits is null||limits.Contains(values[i]))mappings.Add(values[i],values[i+1]);
        var source=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        if(source.Kind!=LocalItemKind.Stackable||source.FirstBagSlot!=65)
            throw new InvalidDataException("Conversion source acquisition differs");
        return new(source,mappings.ToImmutable());
    }
}
