using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class RepairToolResourceTests
{
    internal static Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        LocalCommerceCatalog catalog;
        LocalItemTemplate ordinary,restricted;
        using(var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath))
        {
            catalog=new LocalCommerceCatalog(provider);
            bool strict=ResourcePins.Strict;
            try
            {
                ResourcePins.Strict=!string.Equals(effective.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
                catalog.Prepare();
                var items=new LocalPvfItemTemplates(provider);
                items.PrepareGm(10162253);
                items.PrepareGm(10093456);
                ordinary=items.GetGm(10162253)??throw new InvalidDataException("Missing repair tool");
                restricted=items.GetGm(10093456)??throw new InvalidDataException("Missing Lost Land repair tool");
                Check.True(ordinary.FirstBagSlot==65 && ordinary.LastBagSlot==120);
                Check.True(restricted.FirstBagSlot==65 && restricted.LastBagSlot==120 && restricted.StackLimit==100);
                Check.True(!catalog.IsRepairTool(ordinary with {ResourceHash=restricted.ResourceHash}));
                Check.True(catalog.IsRepairTool(ordinary));
                Check.True(catalog.IsRepairTool(restricted));
            }
            finally{ResourcePins.Strict=strict;}
        }
        // A writer must be able to revalidate both previously planned tools
        // without resolving the PVF or re-reading the item definitions.
        Check.True(catalog.IsRepairTool(ordinary with {PvfGiftItem=false}));
        Check.True(catalog.IsRepairTool(restricted));
        Check.True(!catalog.IsRepairTool(restricted with {StackLimit=101}));
        Check.True(!catalog.IsRepairTool(ordinary with {TemplateId=3340}));
        return Task.CompletedTask;
    }
}
