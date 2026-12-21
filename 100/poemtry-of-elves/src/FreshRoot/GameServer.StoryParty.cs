using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// Scoped to one ordinary dungeon entry, never keyed just by the reusable party ID.
// DispatchAsync serializes entry, kill and pickup, including the peer dispatches.
internal sealed class StoryPartyRun(uint party, int[] roster)
{
    internal readonly uint Party = party;
    internal readonly HashSet<int> Pending = new(roster);
    internal readonly HashSet<uint> GoldKeys = new();
    internal readonly Dictionary<(uint Map,ushort Actor), DungeonGroundDrop?> Coins = new();
    internal readonly Dictionary<uint,ushort> Winners = new();
    private int scene = 2000;
    internal ushort NextScene() => checked((ushort)scene++);
}

public sealed partial class GameServer
{
    private int partyDropSequence = 1_000_000;

    // DispatchAsync already serializes player commands. Replay only a validated
    // ordinary route, leaving special runs and their entry costs to their handler.
    private async Task<bool> RouteStoryEntryAsync(Stream stream,GameSession s,string remote,byte[] body)
    {
        if (_specialDispatch.Value==s || s.PartyId==0 || s.SpecialRunPartyId!=0 ||
            s.Phase!="Town" || s.Selected==null || body.Length<5 || _parties.Members(s.PartyId).Count<2)
            return false;
        var dungeon=StorySelector.Resolve(s,body).Dungeon;
        if (!StoryDungeonIds.Value.Contains(dungeon) || SpecialDungeons.Find(dungeon)!=null ||
            TutorialCatalog.IsTutorial(dungeon) || dungeon == 100000151u || Packets.IsStorm(dungeon)) return false;
        var party=SpecialMembers(s);
        if (party.Length<2 || party[0]!=s || body[4]>4 ||
            party.Any(p=>p.Phase!="Town" || p.SpecialRunPartyId!=0 || p.Area!=s.Area || p.Town!=s.Town ||
                StorySelector.Resolve(p,body).Dungeon!=dungeon))
        {
            await SendAsync(stream,s,1,16,Packets.Fail(20),"party-story-invalid16");
            return true;
        }
        foreach(var p in party)
        {
            await SpecialDispatchAsync(p,remote,16,(byte[])body.Clone());
            if(p.Phase=="Town")break;
        }
        return true;
    }

    private void EnterStoryParty(GameSession s)
    {
        s.StoryParty = null;
        if (s.PartyId == 0 || !CurrentPlayer(s) || !IsStoryDropRoom(s)) return;
        var members = _parties.Members(s.PartyId).Select(m=>(int)m.Item2).ToArray();
        int id = s.Selected.Id;
        if (members.Length < 2 || !members.Contains(id)) return;
        StoryPartyRun? run = null;
        foreach (int member in members)
        {
            if (member == id || !_online.TryGetValue(member,out var p) || !CurrentPlayer(p)
                || p.Phase is not ("DungeonSelect" or "Dungeon") || !SameStoryRoute(s,p)
                || p.StoryParty is not {} candidate || !candidate.Pending.Contains(id)
                || candidate.Party != s.PartyId || candidate.Coins.Count != 0) continue;
            run = candidate;
            break;
        }
        run ??= new StoryPartyRun(s.PartyId,members);
        run.Pending.Remove(id);
        s.StoryParty = run;
    }

    private static bool SameStoryRoute(GameSession a,GameSession b) =>
        a.PartyId == b.PartyId && a.GamePort == b.GamePort && a.DungeonId == b.DungeonId
        && a.DungeonDifficulty == b.DungeonDifficulty && a.SirocoChainQuest == b.SirocoChainQuest
        && a.MapId == b.MapId && IsStoryDropRoom(b);

    private IEnumerable<GameSession> StoryPeers(GameSession s,StoryPartyRun run)
    {
        if (run.Party != s.PartyId || !CurrentPlayer(s)) yield break;
        foreach (var (_,id) in _parties.Members(run.Party))
            if (_online.TryGetValue((int)id,out var p) && p != s && p.StoryParty == run
                && p.Stream != null && p.Phase == "Dungeon" && CurrentPlayer(p) && SameStoryRoute(s,p))
                yield return p;
    }

    // Only mirror a validated combat death, never a raw client report or a cinematic.
    private async Task MirrorStoryDeathAsync(GameSession s,StoryPartyRun run,ushort actor,string remote,byte[] body)
    {
        if (!run.Coins.ContainsKey((s.MapId,actor)) ||
            !s.KilledByMap.TryGetValue(s.MapId,out var dead) || !dead.Contains(actor)) return;
        foreach (var p in StoryPeers(s,run))
        {
            if (p.SettlementStarted || (p.KilledByMap.TryGetValue(p.MapId,out var prior) && prior.Contains(actor))
                || !TryGetRoomMonsterFor(p,actor,out _,out _,out _)) continue;
            try { await DispatchCoreAsync(p.Stream,p,remote,39,(byte[])body.Clone()); }
            catch(Exception ex) when(ex is IOException or ObjectDisposedException)
            {
                _log.Write($"DIAG story-peer-death disconnected char={p.Selected?.Id} actor={actor}");
            }
        }
    }

    private async Task PublishStoryGoldAsync(GameSession s,StoryPartyRun run,DungeonGroundDrop drop)
    {
        ushort winner=(ushort)s.Selected.Id;
        run.Winners.Add(drop.Key,winner);
        foreach (var p in StoryPeers(s,run))
        {
            if (!p.GroundDrops.TryGetValue(drop.Key,out var copy) || copy.Map!=drop.Map || copy.Item!=0) continue;
            p.GroundDrops[drop.Key]=copy with {Picked=true};
            await SendToSessionAsync(p,0,39,Packets.PickupGoldResult39(drop.Key,winner,0),"party-gold-remove39");
        }
        _log.Write($"DIAG story-party-gold party={run.Party} map={drop.Map} key={drop.Key} amount={drop.Count} picker={winner}");
    }
}
