#nullable enable
using System;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// [SERVER_POLICY] Local opt-in to one solo-aura trip; not a new client opcode. Offline selection
/// only reserves a destination. Normal town rules still apply and only arrival incurs the cooldown.
/// </summary>
public sealed class Cn115AuraTravel
{
    private readonly SqliteCharacterStore characters;
    private readonly SqliteInventoryStore inventory;
    private readonly PvfGameContent content;
    private readonly Lazy<PvfTownCatalog> towns;
    private readonly Func<long,long,DateTimeOffset?>? fixture;
    public Cn115AuraTravel(SqliteConnectionFactory database,PvfGameContent content,Func<long,long,DateTimeOffset?>? fixture)
    {
        this.content=content;this.fixture=fixture;
        towns=new Lazy<PvfTownCatalog>(()=>new PvfTownCatalog(content.Towns));
        characters=new SqliteCharacterStore(database);inventory=new SqliteInventoryStore(database);
        new Cn115AuraTeleportStore(database).EnsureSchema();
        characters.EnsureAuraTripSchema();
    }

    private long Now(long owner,long id) => (fixture?.Invoke(owner,id) ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
    public sealed record View(long Now,AuraTrip? Route,bool Reserved,long Remaining);
    public View? Inspect(long owner,long id)
    {
        if (owner<=0 || id<=0 || characters.Find(owner,id) is null) return null;
        var row=characters.ReadAuraTrip(owner,id);var now=Now(owner,id);
        return new View(now,row,row?.Active(now)==true,Math.Max(0,(row?.ReadyAt??0)-now));
    }

    internal long PartyNow(long owner,long id)=>Now(owner,id);
    internal (long Instance,uint Item,int Seconds)? PartyGear(long owner,long id)=>Equipped(owner,id,party:true);
    private (long Instance,uint Item,int Seconds)? Equipped(long owner,long id,bool party=false)
    {
        var item=inventory.List(owner,id).SingleOrDefault(i=>i.Address.Space==3 && i.Address.Slot==9);
        if (item is null || item.Instance<=0 || item.State.Length!=212) return null;
        var entry=content.Items.FindEquipment(item.Item);
        if (entry is null || PvfEquipmentRules.Read(entry)?.Type!="[aurora avatar]") return null;
        var tokens=content.Source.Read(entry.Path).ToArray();
        int n=Array.FindIndex(tokens,t=>t.Text=="[aura ability]");
        if (n<0 || n+3>=tokens.Length || Array.FindLastIndex(tokens,t=>t.Text=="[aura ability]")!=n ||
            (party ? tokens[n+1].Text!="[party teleport]" || tokens[n+2].Bits!=600 : tokens[n+1].Text is not ("[solo teleport]" or "[upgrade solo teleport]")) ||
            !tokens[n+2].IsInteger || tokens[n+2].Bits is not (300 or 420 or 600) || tokens[n+3].Text!="[/aura ability]") return null;
        return (item.Instance,item.Item,checked((int)tokens[n+2].Bits));
    }

    public string Choose(long owner,long id,uint town,uint area,bool cancel)
    {
        var hero=owner>0 && id>0 ? characters.Find(owner,id) : null;
        if (hero is null) return "WrongOwner";
        var old=characters.ReadAuraTrip(owner,id);long now=Now(owner,id);
        if (cancel)
        {
            if (town!=0 || area!=0) return "InvalidCancel";
            if (old is null || !old.Active(now)) return "NotReserved";
            return characters.CancelAuraTrip(owner,id,old.Revision) ? "Cancelled" : "Changed";
        }
        if (old is not null && old.ReadyAt>now) return "Cooldown";
        if (hero.IsOdyssey || !hero.TutorialCompleted || town==0 || town>0x7fffff || area>255 ||
            towns.Value.DisablesSavePoint(town) || !towns.Value.CanEnter(town,area,hero,
                characters.CompletedQuests(owner,id).Where(q=>q<=ushort.MaxValue).Select(q=>(ushort)q).ToHashSet()))
            return "InvalidDestination";
        if (Equipped(owner,id) is not { } gear) return "NoSoloAbility";
        if (old?.Active(now)==true)
            return old.Town==town && old.Area==area && old.Instance==gear.Instance && old.Item==gear.Item ? "Unchanged" : "AlreadyReserved";
        var trip=new AuraTrip(id,gear.Instance,gear.Item,town,area,gear.Seconds,now,checked(now+120),0,0);
        return characters.ReserveAuraTrip(owner,trip) ? "Reserved" : "Changed";
    }

    public AuraTrip? Departure(long owner,long id)
    {
        var trip=characters.ReadAuraTrip(owner,id);
        return trip is not null && trip.Active(Now(owner,id)) ? trip : null;
    }

    public bool Arrive(CharacterRecord hero,AuraTrip trip,CharacterLocation destination,CharacterLocation? previous)
    {
        if (hero.Id!=trip.Character || hero.IsOdyssey || !hero.TutorialCompleted || destination.TownId!=trip.Town ||
            destination.AreaId!=trip.Area || Equipped(hero.AccountId,hero.Id)!=(trip.Instance,trip.Item,trip.Seconds)) return false;
        return characters.TryLandAuraTrip(hero.AccountId,trip,destination,previous,Now(hero.AccountId,hero.Id));
    }
}
