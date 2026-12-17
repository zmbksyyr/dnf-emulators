using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

// Failure of optional recruitment resources must not prevent login or account overview.
internal sealed class AdventureResources
{
    public LocalMercenaryRules? Rules {get;}
    public AdventureResources(PvfResourceProvider resources,ILogger<AdventureResources> logger)
    {
        try{Rules=LocalMercenaryCatalog.Load(resources);}
        catch(Exception ex) when(ex is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
        {
            logger.LogWarning(ex,"Mercenary catalog unavailable. Recruitment and adventure token purchases are disabled.");
        }
    }
}
