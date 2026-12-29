using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed class LocalAuraSkinCatalog(PvfResourceProvider provider):ILocalAuraSkinCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private LocalItemTemplate? _source;
    private readonly object _gate=new();
    private ImmutableDictionary<uint,LocalItemTemplate> _pets=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,LocalAuraSkinCoupon> _aura=ImmutableDictionary<uint,LocalAuraSkinCoupon>.Empty;
    public LocalItemTemplate? Source=>Volatile.Read(ref _source);
    public LocalAuraSkinCoupon? AuraSource(uint id)=>Volatile.Read(ref _aura).GetValueOrDefault(id);
    public LocalItemTemplate? PetSource(uint id)=>Volatile.Read(ref _pets).GetValueOrDefault(id);
    public void Prepare()
    {
        lock(_gate)
        {
        if(Source is not null)return;
        string path=_resources.Resolve("stackable",LocalAuraSkinRules.Ticket);
        var source=Parse(_resources.Text(path),_resources.Hash(path));
        Interlocked.CompareExchange(ref _source,source,null);
        }
    }
    public void PrepareAura(uint id)
    {
        lock(_gate)
        {
            if(_aura.ContainsKey(id))return;
            if(!_resources.NativeStackables().TryGetValue(id,out var path))
                throw new InvalidDataException("Aura coupon is absent from the active PVF");
            string text=_resources.Text(path);
            var script=new GiftResourceScript(text);
            var places=script.Places();
            if(script.Section("stackable type")!="`[etc]` 1"||script.Section("action type")!="`[open aura skin slot]`"
                ||script.Section("use action packet")!="0"||!places.Contains("village"))
                throw new InvalidDataException("Aura coupon requires its native unlock action and town permission");
            var template=LocalPvfGiftItemTemplates.Parse(id,false,text,_resources.Hash(path));
            Volatile.Write(ref _aura,_aura.Add(id,new(template,places.Contains("seria room"))));
        }
    }
    public void PreparePet(uint id)
    {
        lock(_gate)
        {
        if(_pets.ContainsKey(id))return;
        if(!LocalAuraSkinRules.IsPetTicket(id))throw new InvalidDataException("Not a supported pet skin unlock ticket");
            string petPath=_resources.Resolve("stackable",id),text=_resources.Text(petPath);
            var script=new GiftResourceScript(text);
            if(script.Section("stackable type")!="`[etc]` 1"||script.Section("action type")!="`[open creature skin slot]`"
                ||script.Section("use action packet")!="0")
                throw new InvalidDataException("Pet skin ticket requires its complete native unlock action");
        var template=LocalPvfGiftItemTemplates.Parse(id,false,text,_resources.Hash(petPath));
        Volatile.Write(ref _pets,_pets.Add(id,template));
        }
    }
    public static LocalItemTemplate Parse(string text,string hash)
    {
        var script=new GiftResourceScript(text);
        if(script.Section("stackable type")!="`[material]` 0"||script.Section("stack limit")!="1"
            ||script.Fields.Any(f=>f.Name is "action type" or "use action packet"))
            throw new InvalidDataException("Aura skin ticket requires its intact native material source");
        var source=LocalPvfGiftItemTemplates.Parse(LocalAuraSkinRules.Ticket,false,text,hash);
        if(source.Kind!=LocalItemKind.Stackable||source.FirstBagSlot!=121||source.LastBagSlot!=176||source.StackLimit!=1)
            throw new InvalidDataException("Aura skin ticket resource container is unsupported");
        return source;
    }
}
