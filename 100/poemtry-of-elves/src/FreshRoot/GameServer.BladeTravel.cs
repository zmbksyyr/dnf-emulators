using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Native town / area pairs. Do not assign a region ID or override channel entry.
    private static readonly Dictionary<(uint Town,uint Area),uint> BladeWorldMaps = new()
    {
        [(130,2)] = 199, [(131,2)] = 200,
        [(132,2)] = 320, [(132,3)] = 321, [(132,4)] = 322,
        [(133,2)] = 320, [(133,3)] = 321, [(133,4)] = 322
    };

    private static (uint Area,int X,int Y) BladeExterior(uint town) => town switch
    {
        130 or 132 or 133 => (0,370,155),
        131 => (0,805,190),
        _ => throw new ArgumentOutOfRangeException(nameof(town))
    };

    private void ReconcileBladeIntro(GameSession s,List<uint> active)
    {
        var row=s.Selected;
        if(!Blade2021.Enabled || row==null || row.AccountId!=s.Account || !CharStore.IsTutorialFinished(row)
            || !IsBladeSongChar(row) || !BladeSongRestricted(s) || !BladeSongOpen()
            || _store.GetBladeSong(s.Account).CharId!=row.Id) return;
        active.RemoveAll(id=>id==3145u);
        if(!active.Any(id=>id is >=12450 and <=12461) &&
           !CharStore.GetCompletedQuests(row).Any(id=>id is >=12450 and <=12461)
           && active.Count<20 && QuestCatalog.CharacterEligible(row,12450u))
            active.Add(12450u);
    }

    private byte[] SelectedActivityPacket(GameSession s)
    {
        var row = s.Selected;
        bool showLevelup = PrimaryLevelupActivity(s) switch
        {
            LevelupActivity.BladeSong => row != null && row.AccountId == s.Account &&
                IsBladeSongChar(row) && _store.GetBladeSong(s.Account).CharId == row.Id,
            LevelupActivity.GrowthBooster => row != null && row.AccountId == s.Account &&
                _store.GetGrowthBooster(s.Account).CharId == row.Id,
            _ => false
        };
        return Activities.VisibilityPacket(row, showLevelup && BladeTownGuideEnabled(s), showLevelup);
    }

    private bool BladeTownGuideEnabled(GameSession s)
    {
        var row=s.Selected;
        return Blade2021.Enabled && row is {Level:>=17 and <=100} && s.Account==row.AccountId
            && IsBladeSongChar(row) && BladeSongRestrictions.IsBladeSongChar(row)
            && LoginChannelType(s)==22 && !IsDuelChannel(s) && SpecialPartyKind(s)==0
            && (row.Level==100 || CharStore.GetCompletedQuests(row).Contains(12461u)) && BladeSongOpen()
            && _store.GetBladeSong(s.Account).CharId==row.Id;
    }

    private bool BladeTraveller(GameSession s)
    {
        if (!Blade2021.Enabled || !CurrentPlayer(s) || !IsBladeSongChar(s.Selected) ||
            LoginChannelType(s) != 22 || SpecialPartyKind(s) != 0 || IsDuelChannel(s) ||
            IsAntonChannel(s) || IsNeoChannel(s) || ExpeditionChannel(s) || IsOculusChannel(s) ||
            _table?.Endpoints.Any(e=>e.Port==s.GamePort && e.Def.Group is 105 or 107 or 108 or 109 or 110 or 111 or 113 or 114 or 115)==true)
            return false;
        return BladeSongOpen() && _store.GetBladeSong(s.Account).CharId == s.Selected.Id;
    }

    // Match the right-hand portal to the same per-character decision as CheckBladeMove.
    private byte[] QuestSnapshot(GameSession s, CharRow row, uint town = 0, uint area = 0)
    {
        bool showNameless = row != null && row.Id == s.Selected?.Id &&
            row.AccountId == s.Account && BladeTraveller(s);
        // A daily refresh or a quest reward can republish N342 without an
        // explicit destination. Keep the same view until the player leaves.
        if (showNameless && town == 0 && area == 0 && (s.Town, s.Area) == (38, 1))
            (town, area) = (s.Town, s.Area);
        return QuestCatalog.Completed(row, town, area, showNameless);
    }

    private uint BladeDestination(GameSession s)
    {
        if (!BladeTraveller(s)) return 0;
        if (s.Selected.Level >= 100) return 133;
        var done = CharStore.GetCompletedQuests(s.Selected);
        if (done.Contains(12461u) && s.Selected.Level >= 17) return 132;
        return done.Contains(12454u) ? 131u : 130u;
    }

    private void CheckBladeMove(GameSession s,uint oldTown,uint oldArea,int oldX,int oldY,byte oldDir)
    {
        if (!Blade2021.Enabled || s.Selected==null || s.Town is not (>=130 and <=133)) return;
        uint target=BladeDestination(s);
        // The warp menu has a single Nameless Town entry. Route its landing
        // to the active character's story phase without changing previous_village.
        if ((oldTown,oldArea,s.Town,s.Area)==(38,1,133,0) && target!=0)
        {
            s.Town=target;
            (s.Area,s.X,s.Y)=BladeExterior(target);
        }
        // 133/1 shares the original 132 room map and its local exit.
        if (oldTown==133 && oldArea==1 && s.Town==132 && s.Area==0 && target==133) s.Town=133;
        // The four native icons share 132's area coordinates. Translate only those explicit clicks.
        bool guide=target==133 && s.Town==132 && (oldTown==133 || (oldTown is 38 or 132 && oldArea==1))
            && (s.Area,s.X,s.Y) is (0,370,155) or (2,672,250) or (3,427,288) or (4,630,0)
            && BladeTownGuideEnabled(s);
        if(guide)s.Town=133;
        if (oldTown==132 && oldArea==1 && target==133 && s.Town==132 && s.Area==0)
        {
            // A manual exit from the four-picture room goes to the full-level town.
            s.Town=133; (s.Area,s.X,s.Y)=BladeExterior(133); guide=true;
        }
        bool local=s.Town==oldTown;
        // Unregistered Blades can still leave their native tutorial and use its local maps.
        if (local && target==0 && oldTown is 130 or 131 && s.Area<=2 && IsBladeSongChar(s.Selected)) return;
        bool valid=target!=0 && target==s.Town && s.Area<=(target<=131?2u:4u) &&
            (local || guide || (oldTown==38 && oldArea==1 && s.Area==0));
        if (s.Phase=="Town" && valid) return;
        s.Town=oldTown;s.Area=oldArea;s.X=oldX;s.Y=oldY;s.Dir=oldDir;
    }

    private bool BladeSelectionAllowed(GameSession s,uint dungeon)
    {
        if (!Blade2021.Enabled) return true;
        if (dungeon is >=400001401 and <=400001550)
        {
            uint gate=320+(dungeon-400001401)/50;
            return s.Phase=="Town" && s.Town is 132 or 133 && s.Town==BladeDestination(s)
                && BladeWorldMaps.GetValueOrDefault((s.Town,s.Area))==gate;
        }
        if (dungeon is <100002458 or >100002468 || !BladeTraveller(s)) return true;
        uint quest=dungeon==100002458?12450u:12452u+(dungeon-100002459);
        uint world=quest<=12454?199u:200u;
        return s.Phase=="Town" && s.AcceptedQuests.Contains(quest)
            && s.Town==BladeDestination(s) && BladeWorldMaps.GetValueOrDefault((s.Town,s.Area))==world;
    }

    // These two scenario maps have an explicit [move town] on clear.
    private void BladeClearExit(GameSession s,ref uint town,ref uint area,ref int x,ref int y)
    {
        if (s.DungeonId is not (100002461 or 100002468) && s.Town!=132) return;
        if (!s.SettlementPublished || !s.SettlementStarted || !BladeTraveller(s)) return;
        bool reached(uint quest) => s.AcceptedQuests.Contains(quest) || CharStore.GetCompletedQuests(s.Selected).Contains(quest);
        if (s.DungeonId==100002461 && reached(12454u))
            (town,area,x,y)=(131u,2u,350,255);
        if (s.DungeonId==100002468 && reached(12461u))
            (town,area,x,y)=(132u,1u,450,255);
        if (s.Town==132 && s.Selected.Level>=100 && BladeSongDungeons.IsActivityDungeon(s.DungeonId))
            (town,area,x,y)=(133u,0u,370,155);
    }
}
