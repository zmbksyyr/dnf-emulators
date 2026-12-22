using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed partial class SoulTournament
{
    // CN100 Dungeon/ShonanTournament and Map/Tournament. The blue bracket
    // differs from the awakening pool, including two separate quest targets.
    private static readonly Event Public120 = new(120, 17100, 72, 3329, [],
    [
        new(56048,900), new(56047,300), new(56461,900),
        new(56043,900), new(59022,600), new(56463,600),
        new(59024,300), new(56046,300), new(59021,900),
        new(59020,600), new(56458,600), new(56041,300),
        new(56040,300), new(56465,300), new(59027,300),
    ]);
    private static readonly Event Public121 = new(121, 17101, 80, 3323, [],
    [
        new(56156,900), new(56045,600), new(56044,900),
        new(56157,900), new(56728,600), new(56462,600),
        new(59023,300), new(56042,600), new(56155,900),
        new(56727,600), new(56460,300), new(56459,300),
        new(56464,300), new(56729,600), new(59026,300),
    ]);
    internal static Event PublicEvent(uint dungeon) => dungeon switch
    {
        120 => Public120, 121 => Public121, _ => null
    };

    internal bool PublicMatch => Rules.Dungeon is 120 or 121;
    internal int CoinsUsed { get; set; }
    internal uint CurrentCode => opponents[Wins].Code;
    internal uint PrizeExp { get; private set; }
    internal uint PrizeCount { get; private set; }
    internal const int RoundFatigue = 2;
    private static int Ticket(Event e) => e.Dungeon == 120 ? 4726 : 4727;
    // Town/Shonan.twn requires level 75 even though 120.dgn alone would admit level 69.
    private static int RequiredLevel(Event e) => e.Dungeon == 120 ? 75 : 77;

    internal static bool CanCompete(GameSession s, Event e, byte difficulty)
    {
        var row=s.Selected;
        if (row == null || row.Level < RequiredLevel(e) || s.Town != 11 || s.Area != 2 ||
            s.SpecialRunKind != 0 || s.SpecialRunPartyId != 0 || s.Tournament != null ||
            difficulty is not (0 or 2) || CharStore.GetFatigue(row) < RoundFatigue ||
            QuestCollectionDrops.Held(row,Ticket(e)) < 1) return false;
        var done=QuestCatalog.EffectiveCompleted(row);
        return done.Contains(3616u) && done.Contains(e.Dungeon == 120 ? 5760u : 5759u);
    }

    // The ordinary C16 transaction saves the pass and the first round together.
    internal uint ExperienceForWin()
    {
        ReadOnlySpan<uint> yellow=[30000, 50000, 100000, 200000];
        ReadOnlySpan<uint> blue=[100000, 200000, 300000, 500000];
        return Rules.Dungeon == 120 ? yellow[Wins] : blue[Wins];
    }

    internal static uint DrawJades() => Random.Shared.Next(100) switch
    {
        <60 => 1, <95 => 2, _ => 3
    };

    internal void Score(uint actor,uint xp,uint jades)
    {
        if (!Defeat(actor)) throw new InvalidOperationException("Invalid Shonan opponent.");
        PrizeExp=xp;
        PrizeCount=jades;
    }
}
