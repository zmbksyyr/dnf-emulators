namespace Dnf100.Multiplayer;

// One immutable admission roster and one authoritative actor ledger per run.
// Native connections retain their private storage/loot identities. This owner
// is not enabled in production until its carrier adapter and settlement pass.
internal sealed class SharedDungeonWorld
{
    internal sealed record Member(Guid Session,ushort Actor,byte Slot);
    internal enum Phase { Preparing, Loading, Active, Settling, Retired }
    internal sealed record DeathFact(Guid Id,long Revision,ushort WorldActor,ushort Reporter,byte PendingConsumers);
    private readonly object gate=new();
    private readonly Dictionary<Guid,Member> members;
    private readonly Dictionary<Guid,NativeDungeonRoom> prepared=[];
    private readonly Dictionary<Guid,Dictionary<ushort,ushort>> nativeToWorld=[];
    private readonly Dictionary<Guid,Dictionary<ushort,ushort>> worldToNative=[];
    private readonly Dictionary<ushort,DeathFact> deaths=[];
    private readonly HashSet<Guid> loaded=[];
    private readonly HashSet<Guid> cleared=[];
    private readonly Dictionary<Guid,byte> claimed=[];
    private long revision;
    private Phase phase;
    private readonly SceneKeySpace keys;
    private readonly bool bindAllPartyMembers;
    internal readonly Guid Id=Guid.NewGuid();
    internal Phase CurrentPhase {get{lock(gate)return phase;}}
    internal bool HasRecordedDeath {get{lock(gate)return deaths.Count!=0;}}
    internal Member[] Roster {get{lock(gate)return members.Values.OrderBy(m=>m.Slot).ToArray();}}

    internal SharedDungeonWorld(IEnumerable<Member> roster,SceneKeySpace? keySpace=null,bool allowSolo=false,bool bindAllPartyMembers=false)
    {
        var rows=roster.ToArray();
        if(rows.Length<(allowSolo?1:2)||rows.Length>4||rows.Any(m=>m.Session==Guid.Empty||m.Actor is 0 or ushort.MaxValue||m.Slot>=4)||rows.Select(m=>m.Session).Distinct().Count()!=rows.Length||rows.Select(m=>m.Actor).Distinct().Count()!=rows.Length||rows.Select(m=>m.Slot).Distinct().Count()!=rows.Length)throw new ArgumentException("Invalid shared-run admission roster");
        members=rows.ToDictionary(m=>m.Session);
        this.bindAllPartyMembers=bindAllPartyMembers;
        keys=keySpace??new(rows.Select(m=>(uint)m.Actor));keys.Reserve(rows.Select(m=>(uint)m.Actor));
    }
    internal bool Prepare(Guid session,NativeDungeonRoom room)
    {
        lock(gate){
            if(phase!=Phase.Preparing||!members.ContainsKey(session)||prepared.ContainsKey(session))throw new InvalidOperationException("Shared run preparation is stale");
            if(prepared.Values.Any(r=>!r.SameWorld(room)))throw new InvalidDataException("Native members selected different dungeon worlds");
            prepared.Add(session,room);if(prepared.Count!=members.Count)return false;
            var canonical=prepared.Values.First();
            keys.Reserve(prepared.Values.SelectMany(r=>r.PrivateObjectKeys));
            var ids=new ushort[canonical.Actors.Length];try{for(int i=0;i<ids.Length;i++)ids[i]=keys.Allocate();}catch{Retire();throw;}
            // Allocate all maps before publication. Nothing becomes observable
            // while a later member's map is incomplete.
            foreach(var member in members.Values){
                var map=new Dictionary<ushort,ushort>();var reverse=new Dictionary<ushort,ushort>();var own=prepared[member.Session];
                for(int index=0;index<canonical.Actors.Length;index++){
                    ushort world=ids[index];
                    map.Add(own.Actors[index].NativeId,world);reverse.Add(world,own.Actors[index].NativeId);
                }
                nativeToWorld.Add(member.Session,map);worldToNative.Add(member.Session,reverse);
            }
            phase=Phase.Loading;return true;
        }
    }
    internal byte[] Projection(Guid session)
    {
        lock(gate){if(phase is Phase.Preparing or Phase.Retired||!members.TryGetValue(session,out var member))throw new InvalidOperationException("Shared room is not publishable");return prepared[session].Project(prepared.Values.First().Seed,bindAllPartyMembers?NativeDungeonRoom.AllPartyMembers:member.Slot,nativeToWorld[session]);}
    }
    internal byte[] CachedProjection(Guid session)
    {
        lock(gate)
        {
            if(phase!=Phase.Loading||!members.TryGetValue(session,out var member))throw new InvalidOperationException("Shared cached room is not loading");
            return NativeRevisitProjection.Build(prepared[session],prepared.Values.First().Seed,bindAllPartyMembers?NativeDungeonRoom.AllPartyMembers:member.Slot);
        }
    }
    internal byte[] RestoredProjection(Guid session)
    {
        lock(gate)
        {
            if(phase!=Phase.Loading||!members.TryGetValue(session,out var member))
                throw new InvalidOperationException("Shared return room is not loading");
            return prepared[session].ProjectRemaining(prepared.Values.First().Seed,
                bindAllPartyMembers?NativeDungeonRoom.AllPartyMembers:member.Slot,nativeToWorld[session],deaths.Keys.ToHashSet());
        }
    }
    // With individual map movement the native client tracks each remote party
    // slot separately. The cached N29 only moves that actor in the common grid.
    internal byte[] MemberLocation(Guid viewer,Guid subject)
    {
        lock(gate)
        {
            if(phase!=Phase.Active||viewer==subject||!members.ContainsKey(viewer)||!members.TryGetValue(subject,out var actor))
                throw new InvalidOperationException("Remote party slot does not belong to this loaded room");
            return NativeRevisitProjection.Build(prepared[subject],prepared.Values.First().Seed,actor.Slot);
        }
    }
    internal bool Loaded(Guid session)
    {
        lock(gate){if(!members.ContainsKey(session)||phase is not (Phase.Loading or Phase.Active))throw new InvalidOperationException("Shared loading receipt is stale");if(!loaded.Add(session))return false;if(loaded.Count!=members.Count)return false;phase=Phase.Active;return true;}
    }
    internal void RemoveMember(Guid session)
    {
        lock(gate)
        {
            if(!members.Remove(session,out var member))return;
            nativeToWorld.Remove(session);worldToNative.Remove(session);loaded.Remove(session);cleared.Remove(session);
            byte bit=(byte)(1<<member.Slot);
            foreach(var (actor,fact) in deaths.ToArray())
                if((fact.PendingConsumers&bit)!=0)deaths[actor]=fact with{PendingConsumers=(byte)(fact.PendingConsumers&~bit)};
        }
    }
    internal bool FinishLoadingAfterDeparture()
    {
        lock(gate)
        {
            if(phase!=Phase.Loading||members.Count==0||loaded.Count!=members.Count)return false;
            phase=Phase.Active;
            return true;
        }
    }
    internal void BeginReload(){lock(gate){if(phase!=Phase.Active||deaths.Values.Any(f=>f.PendingConsumers!=0))throw new InvalidOperationException("Cached room cannot reload with pending native effects");loaded.Clear();phase=Phase.Loading;}}
    internal DeathFact? Defeat(Guid session,ushort worldActor)
    {
        lock(gate){
            if(phase!=Phase.Active||!members.TryGetValue(session,out var reporter)||!worldToNative[session].ContainsKey(worldActor))throw new InvalidDataException("Death report has no current shared actor owner");
            if(deaths.ContainsKey(worldActor))return null;
            byte consumers=0;foreach(var m in members.Values)consumers|=(byte)(1<<m.Slot);
            var fact=new DeathFact(Guid.NewGuid(),++revision,worldActor,reporter.Actor,consumers);deaths.Add(worldActor,fact);return fact;
        }
    }
    internal ushort NativeActor(Guid session,ushort worldActor){lock(gate){if(phase==Phase.Retired||!worldToNative.TryGetValue(session,out var map)||!map.TryGetValue(worldActor,out var id))throw new InvalidDataException("Shared actor route is stale");return id;}}
    internal bool TryNativeActor(Guid session,ushort worldActor,out ushort nativeActor)
    {
        lock(gate)
        {
            nativeActor=0;
            return phase==Phase.Active&&worldToNative.TryGetValue(session,out var map)&&map.TryGetValue(worldActor,out nativeActor);
        }
    }
    internal bool TryPublishedActor(Guid session,ushort nativeActor,out ushort worldActor)
    {
        lock(gate)
        {
            worldActor=0;
            return phase==Phase.Active&&nativeToWorld.TryGetValue(session,out var map)&&map.TryGetValue(nativeActor,out worldActor);
        }
    }
    internal bool Claim(Guid session,Guid deathId)
    {
        lock(gate){if(phase!=Phase.Active||!members.TryGetValue(session,out var member))throw new InvalidOperationException("Shared effect consumer is stale");var fact=deaths.Values.FirstOrDefault(d=>d.Id==deathId)??throw new InvalidDataException("Unknown shared death fact");byte bit=(byte)(1<<member.Slot);byte previous=claimed.GetValueOrDefault(deathId);if((fact.PendingConsumers&bit)==0||(previous&bit)!=0)return false;claimed[deathId]=(byte)(previous|bit);return true;}
    }
    internal bool Applied(Guid session,Guid deathId)
    {
        lock(gate){if(phase!=Phase.Active||!members.TryGetValue(session,out var member))throw new InvalidOperationException("Shared effect consumer is stale");var entry=deaths.FirstOrDefault(r=>r.Value.Id==deathId);if(entry.Value is null)throw new InvalidDataException("Unknown shared death fact");byte bit=(byte)(1<<member.Slot);if((claimed.GetValueOrDefault(deathId)&bit)==0)throw new InvalidOperationException("Unclaimed native effect cannot be acknowledged");if((entry.Value.PendingConsumers&bit)==0)return false;deaths[entry.Key]=entry.Value with{PendingConsumers=(byte)(entry.Value.PendingConsumers&~bit)};return true;}
    }
    // Called only after a native carrier's authoritative clear notification,
    // never after a client claims that the boss is dead.
    internal void NativeCleared(Guid session){lock(gate){if(phase!=Phase.Active||!members.ContainsKey(session))throw new InvalidOperationException("Native clear receipt is stale");cleared.Add(session);}}
    internal void BeginSettlement(){lock(gate){if(phase!=Phase.Active||cleared.Count!=members.Count||deaths.Values.Any(f=>f.PendingConsumers!=0))throw new InvalidOperationException("Shared native clear and private effects are incomplete");phase=Phase.Settling;}}
    internal bool HasSettledDefeats(Guid session,IReadOnlyCollection<ushort> canonicalActors)
    {
        lock(gate)
            return phase==Phase.Settling&&HasCompletedDefeats(session,canonicalActors);
    }
    internal bool HasActiveDefeats(Guid session,IReadOnlyCollection<ushort> canonicalActors)
    {
        lock(gate)return phase==Phase.Active&&HasCompletedDefeats(session,canonicalActors);
    }
    private bool HasCompletedDefeats(Guid session,IReadOnlyCollection<ushort> canonicalActors)=>
        nativeToWorld.TryGetValue(session,out var routes)&&canonicalActors.All(actor=>routes.TryGetValue(actor,out ushort worldActor)&&
            deaths.TryGetValue(worldActor,out var fact)&&fact.PendingConsumers==0);
    internal void Retire(){lock(gate){phase=Phase.Retired;prepared.Clear();nativeToWorld.Clear();worldToNative.Clear();deaths.Clear();loaded.Clear();cleared.Clear();claimed.Clear();}}
}
