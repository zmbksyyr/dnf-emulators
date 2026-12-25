using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow SaveVillage(CharRow row, uint town)
    {
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        if (state["previous_village"]?.ToString() == town.ToString()) return row;
        state["previous_village"] = town;
        return CommitCharacterState(row,state.ToJsonString());
    }
}

public sealed partial class GameServer
{
    // PVF town gates: (room town, area) -> exterior area and walkable fallback.
    private static readonly Dictionary<(uint,uint),(uint Area,int X,int Y)> SeriaExits = new()
    {
        [(1,0)] = (1,1450,391),
        [(2,0)] = (2,1694,332),
        [(3,0)] = (1,684,180),
        [(4,0)] = (1,1884,268),
        [(5,0)] = (1,145,166),
        [(10,0)] = (1,809,413),
        [(14,3)] = (0,798,277),
        [(17,0)] = (1,1898,195),
        [(18,1)] = (3,569,284),
        [(19,0)] = (1,842,373),
        [(20,0)] = (1,842,373),
        [(21,0)] = (1,1465,339),
        [(22,0)] = (1,1136,354),
        [(30,0)] = (1,950,345),
        [(31,0)] = (1,1240,330),
        [(32,0)] = (3,782,351),
        [(38,1)] = (0,433,311),
        [(47,0)] = (1,1054,285),
        [(57,0)] = (1,734,541),
        [(59,0)] = (1,614,158),
        [(65,0)] = (1,565,380),
        [(67,0)] = (1,727,268),
        [(68,0)] = (1,714,290),
        [(70,0)] = (1,1898,195),
        [(81,0)] = (1,131,135),
        [(83,0)] = (1,148,135),
        [(93,0)] = (1,1009,293),
        [(94,0)] = (1,1009,293),
        [(119,0)] = (1,650,320),
        [(123,1)] = (0,1227,313),
        [(126,0)] = (1,666,319),
        [(129,0)] = (1,565,380),
        [(130,1)] = BladeExterior(130),
        [(131,1)] = BladeExterior(131),
        [(132,1)] = BladeExterior(132),
        [(133,1)] = BladeExterior(133),
    };

    // seriaroomwarpinfo.etc destinations with a valid non-room area, excluding
    // dedicated and [exclude user pretown info] towns.
    private static readonly HashSet<uint> VillageWarps = new() { 6, 9, 11, 14, 17, 18, 20, 22, 30, 31, 39, 40, 41, 42, 43, 46, 54, 60, 68, 70, 80, 92, 97, 155 };

    private static uint PreviousVillage(CharRow row)
    {
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        if (uint.TryParse(state["previous_village"]?.ToString(),out uint town) && VillageWarps.Contains(town))
            return town;
        // Older saves have no travel history. Respect Hendon Myre's PVF entry requirements.
        return row.Level >= 17 && CharStore.GetCompletedQuests(row).Contains(3156u) ? 39u : uint.MaxValue;
    }

    private void RememberVillage(GameSession s)
    {
        if (s.Selected == null || s.Phase != "Town" || SeriaExits.ContainsKey((s.Town,s.Area))) return;
        uint town = s.Town switch { 13 => 11u, _ => s.Town };
        if (!VillageWarps.Contains(town)) return;
        var saved = _store.SaveVillage(s.Selected,town);
        if (saved != null && !ReferenceEquals(saved,s.Selected)) ApplyTicketRow(s,saved);
    }

    private async Task PublishPreviousVillageAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        uint village = PreviousVillage(s.Selected);
        await SendAsync(stream,s,0,1367,BitConverter.GetBytes(village),"previous-village1367");
    }

    private async Task ReturnFromSeriaAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length != 0 || s.Phase != "Town" || s.Selected == null || s.Selected.AccountId != s.Account ||
            !SeriaExits.TryGetValue((s.Town,s.Area),out var exit))
        {
            await SendAsync(stream,s,1,1418,Packets.Fail(20),"invalid-seria-exit");
            return;
        }
        uint village = PreviousVillage(s.Selected);
        s.ChannelEntryAreaPending = false;
        // The shared room uses a native warp. The client supplies its landing
        // coordinates via C36; do not publish a second, competing N23 here.
        if (s.Town == 38 && village != uint.MaxValue &&
            (!BladeSongRestricted(s) || BladeSongRestrictions.TownAllowed(village)))
        {
            var ack = new byte[5];
            ack[0] = 1;
            BitConverter.GetBytes(village).CopyTo(ack,1);
            await SendAsync(stream,s,1,1418,ack,"seria-warp1418");
            _log.Write($"DIAG seria-warp char={s.Selected.Id} village={village}");
            return;
        }
        if (BladeSongRestricted(s) && !BladeSongRestrictions.TownAllowed(s.Town))
        {
            await SendAsync(stream,s,1,1418,Packets.Fail(20),"restricted-seria-exit");
            return;
        }
        if (s.Town==132 && s.Area==1 && BladeDestination(s)==133)
            s.Town=133;
        s.Area = exit.Area;
        s.X = exit.X;
        s.Y = exit.Y;
        s.Dir = 5;
        await SendTownAreaAsync(stream,s);
        if(s.Town==133 && s.Area==0 && BladeTownGuideEnabled(s))
            await SendBladeRoadArrivalAsync(stream,s);
        _log.Write($"DIAG seria-local-exit char={s.Selected.Id} town={s.Town} area={s.Area}");
    }
}
