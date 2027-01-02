using System.Collections.Concurrent;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalDanjinCatalog(PvfResourceProvider provider):ILocalItemTemplates
{
    private readonly CommerceResourceTexts resources=new(provider);
    private readonly ConcurrentDictionary<uint,LocalItemTemplate> items=new();
    public LocalItemTemplate? Get(uint template)=>items.GetOrAdd(template,id=>
    {
        string path=resources.Resolve("stackable",id);
        return LocalPvfGiftItemTemplates.Parse(id,false,resources.Text(path),resources.Hash(path));
    });
}
