using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

// Adapted from servers5a9 b113652 Network/Projection/RaidCombatProjection.Fiendwar.cs.
// One object belongs to one recipient connection and one admitted battle. It
// publishes board data only: admission, tickets, travel and rewards belong to
// their authoritative owners. The caller must initialize the 100 board before
// publication and bind toClientSeconds to the connection's synchronized clock.
internal sealed class FiendwarBoardProjection(Guid instance, FiendwarScript definition,
    Func<DateTimeOffset,uint> toClientSeconds,FiendwarFieldState? eventBaseline=null)
{
    internal sealed record Member(byte Area,uint RecoveryEnd=0);
    internal sealed record View(long Revision,FiendwarFieldState Field,
        ImmutableDictionary<ushort,Member> Members,
        ImmutableDictionary<int,FiendwarTimer> DungeonTimers)
    {
        internal ImmutableDictionary<int,FiendwarUnit> FacilityUnits {get;init;}=ImmutableDictionary<int,FiendwarUnit>.Empty;
    }
    internal readonly record struct Frame(ushort Opcode,byte[] Body);
    private readonly SemaphoreSlim gate=new(1,1);
    private ImmutableDictionary<ushort,Member> users=ImmutableDictionary<ushort,Member>.Empty;
    private ImmutableDictionary<int,FiendwarUnit> enemies=ImmutableDictionary<int,FiendwarUnit>.Empty,
        monsters=ImmutableDictionary<int,FiendwarUnit>.Empty;
    private ImmutableDictionary<(byte Area,byte Kind),FiendwarClient100Packets.Timer> timers=
        ImmutableDictionary<(byte,byte),FiendwarClient100Packets.Timer>.Empty;
    private readonly Dictionary<int,long> warnings=eventBaseline?.WarningEvents.ToDictionary()??[],
        movies=eventBaseline?.MovieEvents.ToDictionary()??[];
    private readonly Dictionary<int,int> facilities=[];
    private uint? remaining;
    private long observedRevision=-1;
    private bool poisoned,terminal;

    // All cache mutations follow a completed write. A newer canonical revision
    // can invalidate the remainder of a partially sent batch; its next batch
    // then computes removals against exactly the rows already written.
    internal async Task<bool> Publish(View view,Func<DateTimeOffset> clock,
        Func<View,bool> current,Func<Frame,Task> write)
    {
        await gate.WaitAsync();
        try
        {
            if(poisoned)throw new IOException("Fiendwar recipient write failed; reconnect before publishing");
            if(instance==Guid.Empty||view.Field.Instance!=instance||view.Revision<observedRevision||!current(view))return false;
            Validate(view);
            var nextMonsters=Units(view,false);var nextEnemies=Units(view,true);
            var nextTimers=Timers(view);
            observedRevision=view.Revision;
            if(terminal)return false;
            if(view.Field.Cleared||view.Field.Failed){terminal=true;return false;}
            var now=clock();
            if(now>=view.Field.Deadline)return false;
            bool Guard()=>!terminal&&current(view)&&clock()<view.Field.Deadline;
            async Task<bool> Send(ushort opcode,byte[] body,Action committed)
            {
                if(!Guard())return false;
                try{await write(new(opcode,body));}
                catch{poisoned=true;throw;}
                committed();return true;
            }
            var seconds=checked((uint)Math.Ceiling((view.Field.Deadline-now).TotalSeconds));
            if(remaining!=seconds&&!await Send(FiendwarClient100Packets.RemainingOpcode,
                FiendwarClient100Packets.Remaining(seconds),()=>remaining=seconds))return false;

            var userRows=users.Where(row=>!view.Members.TryGetValue(row.Key,out var after)||after.Area!=row.Value.Area)
                .OrderBy(row=>row.Key).Select(row=>new FiendwarClient100Packets.User(2,row.Value.Area,row.Key,0))
                .Concat(view.Members.OrderBy(row=>row.Key).Select(row=>new FiendwarClient100Packets.User(1,row.Value.Area,row.Key,row.Value.RecoveryEnd))).ToArray();
            if(!await Send(FiendwarClient100Packets.UsersOpcode,FiendwarClient100Packets.Users(userRows),()=>users=view.Members))return false;

            // CN100 188B770 only consumes the first byte of each two-byte row;
            // the second byte is NOT a clear flag. Never emit false warnings.
            var warningRows=view.Field.WarningEvents.Where(row=>view.Field.Areas[row.Key].Warning&&warnings.GetValueOrDefault(row.Key)!=row.Value)
                .OrderBy(row=>row.Value).ThenBy(row=>row.Key).ToArray();
            if(warningRows.Length>0&&!await Send(FiendwarClient100Packets.WarningsOpcode,
                FiendwarClient100Packets.Warnings(warningRows.Select(row=>(checked((byte)row.Key),(byte)1)).ToArray()),
                ()=>{foreach(var row in warningRows)warnings[row.Key]=row.Value;}))return false;

            foreach(bool enemy in new[]{false,true})
            {
                var units=enemy?nextEnemies:nextMonsters;var old=enemy?enemies:monsters;
                var removed=old.Where(row=>!units.TryGetValue(row.Key,out var after)||after.Serial!=row.Value.Serial||after.Kind!=row.Value.Kind)
                    .OrderBy(row=>row.Key).Select(row=>new FiendwarClient100Packets.Unit(checked((byte)row.Key),checked((uint)row.Value.Serial),checked((byte)row.Value.Kind),2)).ToArray();
                var rows=removed.Concat(units.OrderBy(row=>row.Key).Select(row=>new FiendwarClient100Packets.Unit(
                    checked((byte)row.Key),checked((uint)row.Value.Serial),checked((byte)row.Value.Kind),1,checked((uint)row.Value.Grade+1)))).ToArray();
                if(!await Send(enemy?FiendwarClient100Packets.EnemiesOpcode:FiendwarClient100Packets.MonstersOpcode,
                    enemy?FiendwarClient100Packets.Enemies(rows):FiendwarClient100Packets.Monsters(rows),()=>
                    {
                        if(enemy){enemies=units;timers=timers.RemoveRange(removed.Select(row=>(row.Area,(byte)0)));}
                        else monsters=units;
                    }))return false;
            }
            var timerRows=timers.Keys.Where(key=>!nextTimers.ContainsKey(key)).OrderBy(key=>key.Area).ThenBy(key=>key.Kind)
                .Select(key=>new FiendwarClient100Packets.Timer(key.Area,key.Kind,0,0))
                .Concat(nextTimers.OrderBy(row=>row.Key.Area).ThenBy(row=>row.Key.Kind)
                    .Where(row=>!timers.TryGetValue(row.Key,out var old)||old!=row.Value).Select(row=>row.Value)).ToArray();
            if(timerRows.Length>0&&!await Send(FiendwarClient100Packets.TimersOpcode,
                FiendwarClient100Packets.Timers(timerRows),()=>timers=nextTimers))return false;
            now=clock();
            var merchant=view.Field.Merchant;
            if(!await Send(FiendwarClient100Packets.MerchantOpcode,
                FiendwarClient100Packets.Merchant(checked((byte)(merchant?.Area??0)),
                    checked((uint)Math.Max(0,Math.Ceiling((merchant?.End-now)?.TotalSeconds??0)))),()=>{}))return false;
            var symbols=view.Field.Symbols.Select(row=>(Id:definition.Script.Symbols[row.Key],Value:row.Value)).ToArray();
            var symbolRows=symbols.Where(row=>row.Id is <121 or >125)
                .Where(row=>row.Id is <81 or >88||!facilities.TryGetValue(row.Id,out var old)||old!=row.Value).OrderBy(row=>row.Id)
                .Concat(symbols.Where(row=>row.Id is >=121 and <=125&&view.Field.MovieEvents.TryGetValue(row.Id,out var sequence)&&movies.GetValueOrDefault(row.Id)!=sequence)
                    .OrderBy(row=>view.Field.MovieEvents[row.Id])).ToArray();
            if(symbolRows.Length>0&&!await Send(FiendwarClient100Packets.SymbolsOpcode,
                FiendwarClient100Packets.Symbols(symbolRows.Select(row=>(checked((uint)row.Id),unchecked((uint)row.Value))).ToArray()),()=>
                {
                    foreach(var row in symbolRows)
                    {
                        if(row.Id is >=81 and <=88)facilities[row.Id]=row.Value;
                        if(row.Id is >=121 and <=125)movies[row.Id]=view.Field.MovieEvents[row.Id];
                    }
                }))return false;
            return true;
        }
        finally{gate.Release();}
    }

    private ImmutableDictionary<int,FiendwarUnit> Units(View view,bool enemy)
    {
        bool reveal=definition.Guide||view.Field.Symbols.GetValueOrDefault("[radar state]")==1;
        var result=view.Field.Areas.Where(row=>(enemy?row.Value.Enemy:row.Value.Monster) is not null)
            .ToImmutableDictionary(row=>row.Key,row=>
            {var unit=(enemy?row.Value.Enemy:row.Value.Monster)!.Value;return unit with{Kind=reveal?unit.Kind:0};});
        if(enemy)foreach(var row in view.FacilityUnits)result=result.Add(row.Key,row.Value with{Kind=reveal?row.Value.Kind:0});
        return result;
    }
    private ImmutableDictionary<(byte Area,byte Kind),FiendwarClient100Packets.Timer> Timers(View view)
    {
        var rows=ImmutableDictionary.CreateBuilder<(byte,byte),FiendwarClient100Packets.Timer>();
        foreach(var row in view.Field.Timers.OrderBy(row=>row.Key.Kind,StringComparer.Ordinal))
        {
            if(row.Value.FrozenRemaining is not null)continue;
            byte? kind=row.Key.Kind switch
            {
                "move_enemy"=>0,
                "top_create_enemy" or "mid_create_enemy" or "bot_create_enemy" or
                "top_restore_center" or "mid_restore_center" or "bot_restore_center"=>2,
                _=>null
            };
            if(kind is {} k)Add(row.Key.Area,k,row.Value);
        }
        foreach(var row in view.DungeonTimers)Add(row.Key,12,row.Value);
        return rows.ToImmutable();
        void Add(int area,byte kind,FiendwarTimer timer)
        {
            byte id=checked((byte)area);uint duration=checked((uint)Math.Ceiling((timer.End-timer.Started).TotalSeconds));
            var result=new FiendwarClient100Packets.Timer(id,kind,toClientSeconds(timer.End),duration);
            // Both create and restore use the same facility slot. An invalid
            // owner snapshot must not silently choose one deadline by ordering.
            if(rows.TryGetValue((id,kind),out var prior)&&prior!=result)throw new InvalidDataException("Conflicting Fiendwar display timer slot");
            rows[(id,kind)]=result;
        }
    }
    private void Validate(View view)
    {
        if(eventBaseline is not null&&eventBaseline.Instance!=instance||view.Revision<0||view.Field.Revision<0||view.Members.Count>definition.MemberMax||
            view.Field.Deadline<=view.Field.Started||view.Field.Cleared&&view.Field.Failed||
            view.Field.Areas.Count>127||view.Field.Areas.Keys.Any(area=>area is <0 or >127)||
            view.Members.Any(row=>row.Key==0||!view.Field.Areas.ContainsKey(row.Value.Area))||
            view.Field.Symbols.Count>255||view.Field.Symbols.Keys.Any(key=>!definition.Script.Symbols.TryGetValue(key,out var id)||id<0)||
            view.Field.WarningEvents.Any(row=>row.Value<=0||!view.Field.Areas.ContainsKey(row.Key))||
            view.Field.MovieEvents.Any(row=>row.Value<=0||row.Key is <121 or >125)||
            view.DungeonTimers.Keys.Any(area=>!view.Field.Areas.ContainsKey(area))||
            view.FacilityUnits.Any(row=>!view.Field.Areas.ContainsKey(row.Key)||view.Field.Areas[row.Key].Enemy is not null)||
            view.Field.Areas.Values.SelectMany(area=>new[]{area.Enemy,area.Monster}).Where(unit=>unit.HasValue)
                .Select(unit=>unit!.Value).Concat(view.FacilityUnits.Values).Any(unit=>unit.Serial is <=0 or >uint.MaxValue||unit.Kind is <0 or >127||unit.Grade is <1 or >3)||
            view.Field.Merchant is {} merchant&&!view.Field.Areas.ContainsKey(merchant.Area))
            throw new InvalidDataException("Invalid Fiendwar publication snapshot");
    }
}
