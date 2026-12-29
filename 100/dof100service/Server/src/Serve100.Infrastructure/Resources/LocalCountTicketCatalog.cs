using System.Collections.Concurrent;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>按 [action type] 识别次数券，同一标签的所有道具编号效果相同。</summary>
public sealed class LocalCountTicketCatalog(PvfResourceProvider provider):ILocalCountTicketCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly ConcurrentDictionary<uint,LocalCountTicket?> _tickets=new();
    public LocalCountTicket? Get(uint item)=>_tickets.GetOrAdd(item,id=>
        _resources.TryResolve("stackable",id) is {} path?Parse(_resources.Text(path)):null);

    public static LocalCountTicket? Parse(string text)
    {
        if(!text.Contains("[action type]",StringComparison.Ordinal))return null;
        var script=new GiftResourceScript(text);
        if(script.Tags("action type") is not [var tag])return null;
        var values=GiftResourceScript.Numbers(script.Section("action type"));
        LocalCountTicket? ticket=(tag,values) switch
        {
            ("add dungeon special reward count",[>0 and var dungeon,>0 and <=32 and var count])=>
                LocalOculusRewardRules.Supported((uint)dungeon)?new(LocalCountTicketKind.OculusReward,(uint)dungeon)
                :LocalDungeonSpecialRewardRules.Supported((uint)dungeon)?new(LocalCountTicketKind.SpecialReward,(uint)dungeon,(byte)count):null,
            ("oculus retry",_)=>new(LocalCountTicketKind.OculusEntry),
            ("add dungeon incount item limit count",[LocalOperationHope.Dungeon,..])=>new(LocalCountTicketKind.Hope,LocalOperationHope.Dungeon),
            ("add charac and account dungeonincount",[..,LocalCountedDungeon.Revelation])=>new(LocalCountTicketKind.Revelation,LocalCountedDungeon.Revelation),
            ("add charac and account dungeonincount reward",[..,LocalCountedDungeon.Revelation])=>
                new(LocalCountTicketKind.RevelationReward,LocalCountedDungeon.Revelation),
            ("add abaddon for the imprisioned enter count",_)=>new(LocalCountTicketKind.Abaddon),
            _=>null
        };
        return ticket is null?null:ticket with {DailyUses=(byte)script.Scalar("total usable count",0,byte.MaxValue)};
    }
}
