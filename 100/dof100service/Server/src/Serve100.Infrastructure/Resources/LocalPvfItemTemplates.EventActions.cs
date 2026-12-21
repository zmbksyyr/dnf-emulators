using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfItemTemplates : ILocalEventItemCatalog
{
    private ImmutableDictionary<uint,LocalEventItemAction> _eventActions=ImmutableDictionary<uint,LocalEventItemAction>.Empty;
    public LocalEventItemAction? EventAction(uint template)=>_eventActions.GetValueOrDefault(template);

    // The use packet carries a slot and the common event action code. The
    // event, operation and amount belong to the prepared stackable script.
    private void PrepareEventAction(LocalItemTemplate template,string text)
    {
        const string tag="`[event action]`";
        if(template.Kind!=LocalItemKind.Stackable || !text.Contains(tag,StringComparison.Ordinal))return;
        try
        {
            var script=new GiftResourceScript(text);
            string action=script.Section("action type");
            if(!action.StartsWith(tag+" ",StringComparison.Ordinal))return;
            var args=GiftResourceScript.Integers(action[tag.Length..].Trim());
            if(args.Length<2)return;
            var place=script.Section("action usable place");
            bool usable=script.Section("use action packet")=="1" && script.Section("stackable type")=="`[waste]` 0"
                && place.Contains("`[village]`",StringComparison.Ordinal) && place.Contains("`[seria room]`",StringComparison.Ordinal);
            var definition=new LocalEventItemAction(args[0],args[1],args.Length==3?args[2]:0,template.ResourceHash,usable);
            ImmutableInterlocked.AddOrUpdate(ref _eventActions,template.TemplateId,definition,(_,_)=>definition);
        }
        catch(InvalidDataException){/* An unknown use grammar does not prevent granting the intact item. */}
    }
}
