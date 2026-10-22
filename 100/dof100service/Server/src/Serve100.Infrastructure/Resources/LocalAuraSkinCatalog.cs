using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed class LocalAuraSkinCatalog(PvfResourceProvider provider):ILocalAuraSkinCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private LocalItemTemplate? _source;
    public LocalItemTemplate? Source=>Volatile.Read(ref _source);
    public void Prepare()
    {
        if(Source is not null)return;
        string path=_resources.Resolve("stackable",LocalAuraSkinRules.Ticket);
        var source=Parse(_resources.Text(path),_resources.Hash(path));
        Interlocked.CompareExchange(ref _source,source,null);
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
