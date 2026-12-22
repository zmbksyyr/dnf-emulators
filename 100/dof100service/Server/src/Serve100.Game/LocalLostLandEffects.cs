using System.Collections.Immutable;

namespace Serve100.Game;

// These are session effects, not permanent boosts. Reset them on character
// selection. A write publishes its charge/cooldown only after commit.
public sealed record LocalLostLandEffects : IModuleState
{
    public static readonly LocalLostLandEffects Empty=new();
    private Guid Owner {get;init;}
    private long Epoch {get;init;}
    private ushort Character {get;init;}
    private ImmutableDictionary<uint,DateTimeOffset> Timers {get;init;}=ImmutableDictionary<uint,DateTimeOffset>.Empty;
    public uint Potion {get;private init;}
    public int Remaining {get;private init;}
    public static bool Experience(uint item)=>item is >=10092885 and <=10092896;
    public bool Current(LocalAccountSnapshot account)=>account.OwnerGuid==Owner&&account.Epoch==Epoch
        &&account.Selected?.Id==Character&&Owner!=Guid.Empty;

    public LocalLostLandEffects Use(LocalAccountSnapshot account,uint item,DateTimeOffset now)
    {
        if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} c||c.Level<25
            ||!LocalLostLandItems.Ticket(item)&&!Experience(item)||!LocalLostLandShop.WithinLevel(item,c.Level))
            throw new InvalidDataException("Lost Land town item outside its character range");
        var active=Current(account)?this:Empty with {Owner=account.OwnerGuid,Epoch=account.Epoch,Character=c.Id};
        uint group=Experience(item)?0:item;
        if(active.Timers.GetValueOrDefault(group)>now)throw new InvalidDataException("Lost Land town item is cooling down");
        if(Experience(item))
        {
            if(active.Remaining>0&&LocalLostLandShop.WithinLevel(active.Potion,c.Level))
                throw new InvalidDataException("Joann clear experience is already active");
            active=active with {Potion=item,Remaining=5};
        }
        return active with {Timers=active.Timers.SetItem(group,now.AddSeconds(10))};
    }

    public bool Applies(LocalAccountSnapshot account,LocalDungeonDefinition definition)=>Current(account)
        &&Remaining>0&&Experience(Potion)&&LocalDungeonClearExperienceRules.Eligible(definition)
        &&LocalLostLandShop.WithinLevel(Potion,definition.BasisLevel);

    internal LocalLostLandEffects Spend()=>Remaining is >0 and <=5?this with {Remaining=Remaining-1}:
        throw new InvalidDataException("Joann experience is exhausted");
}
