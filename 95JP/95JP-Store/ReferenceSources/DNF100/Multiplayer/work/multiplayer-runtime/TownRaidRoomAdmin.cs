using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class TownMirror
{
    internal async Task<RaidRoomAdmin.Result> ControlRaidRoom(RaidRoomAdmin.Request request,CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var now=DateTimeOffset.UtcNow;
            if(request.Expires<now.ToUnixTimeSeconds())return new("expired");
            var active=raidLobbies.Values.SelectMany(lobby=>lobby.LateRooms.Select(pair=>(Lobby:lobby,Squad:pair.Key,Room:pair.Value)))
                .Where(row=>row.Lobby.Admission is {Late:{} phase} launch&&LateRaidPhaseActive(launch,phase,now)&&
                    row.Room.World is {CurrentPhase:SharedDungeonWorld.Phase.Active} world&&
                    LateRaidMembersPresent(row.Lobby,launch,row.Room)&&AcceptsLateRaidDefeat(launch,row.Room,world));
            if(request.Room is null)
                return new("listed",active.Select(row=>new RaidRoomAdmin.Room(row.Room.World!.Id,row.Lobby.Key,row.Lobby.Squads.GetValueOrDefault(row.Room.Members[0].Id),
                    row.Room.Layout.Dungeon,row.Room.Current.Map,row.Room.Members.Select(p=>RaidMember(row.Lobby,p).Name).ToArray())).ToArray());

            var match=active.SingleOrDefault(row=>row.Room.World!.Id==request.Room.Value);
            if(match.Room is not {} room)return new("room-changed");
            var world=room.World!;
            var leader=room.Members[0];
            int accepted=0,blocked=0;
            foreach(ushort original in room.RequiredActors.Order())
            {
                if(room.World!=world||world.CurrentPhase!=SharedDungeonWorld.Phase.Active)break;
                if(!world.TryPublishedActor(leader.Id,original,out ushort actor))continue;
                // An already reported actor can still need a failed settlement retry.
                bool previouslyDefeated=world.HasActiveDefeats(leader.Id,[original]);
                if(previouslyDefeated&&(!room.Current.Boss||room.RouteCleared))continue;
                if(await ApplyLateRaidDefeat(match.Lobby,match.Squad,room,world,leader,actor,original,false))
                    accepted++;
                else blocked++;
            }
            diagnostic(new{kind="gm-test-raid-room-clear",key=match.Lobby.Key,squad=match.Squad,room=world.Id,
                dungeon=room.Layout.Dungeon,map=room.Current.Map,accepted,blocked});
            return new(blocked>0?"mechanic-blocked":accepted>0?"applied":"no-targets",Accepted:accepted,Blocked:blocked);
        }
        finally{gate.Release();}
    }
}
