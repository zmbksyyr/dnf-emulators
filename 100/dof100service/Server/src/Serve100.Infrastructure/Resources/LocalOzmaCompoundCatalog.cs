using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalOzmaCompoundCatalog(LocalPvfItemTemplates items):ILocalOzmaCompoundCatalog
{
    public LocalItemTemplate Get(uint id)
    {
        if(!LocalOzmaCompound.Pool.Contains(id))throw new InvalidDataException("Unknown Ozma item");
        items.PrepareGm(id);
        return items.GetGm(id) is {Kind:LocalItemKind.Equipment,MinimumLevel:100} item
            ? item:throw new InvalidDataException("Missing Ozma equipment template");
    }
}
