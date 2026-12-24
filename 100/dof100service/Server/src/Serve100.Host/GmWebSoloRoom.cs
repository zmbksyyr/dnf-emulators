using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private async Task<IResult> SoloRoom(long id,HttpContext context,CancellationToken token)
    {
        if(!operators.LocalGmEnabled)return Error(AuthorizationMessage,403);
        if(id is <=0 or >=ushort.MaxValue||ReadCharacter(id)?.Account!=LocalAccountSnapshot.LocalAccount)
            return Error("仅限本机单机角色。",403);
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body
            ||!body.TryGetProperty("action",out var verb)||verb.ValueKind!=JsonValueKind.String
            ||verb.GetString() is not ("inspect" or "move" or "clear"))return Error("操作无效。");
        try
        {
            var data=await operators.SoloRoomAsync((ushort)id,verb.GetString()!,body,quests,token);
            return data is null?Error("请核对单人副本、房间和加载状态。",409):JsonResult(data);
        }
        catch(LocalEntryLeaseException){return Error("角色已切换。",409);}
    }
}

public sealed partial class LocalGmOperatorService
{
    // One explicit local GM action, fenced by selection, run and source room.
    // Loading acknowledgement must still come from the game client.
    internal async Task<object?> SoloRoomAsync(ushort character,string action,JsonElement request,
        ILocalQuestCatalog quests,CancellationToken token)
    {
        if(!LocalGmEnabled||route is null)return null;
        var candidates=_sessions.Values.Where(s=>s.Snapshot.Active&&s.Snapshot.Get<LocalAccountSnapshot>() is
            {Account:LocalAccountSnapshot.LocalAccount,Phase:LocalEntryPhase.TownReady,Selected:{} c}&&c.Id==character).ToArray();
        if(candidates.Length!=1)return null;
        var owner=candidates[0];
        if(route(owner) is not {} connection||!ReferenceEquals(connection.Session,owner))return null;
        await LocalRevivalModule.ProjectionGate(owner).WaitAsync(token);
        try
        {
            var snapshot=owner.Snapshot;
            if(snapshot.Get<LocalAccountSnapshot>() is not {Account:LocalAccountSnapshot.LocalAccount,Selected:{} selected} account
                ||selected.Id!=character||!LocalEntryRules.Owns(account,owner.Id)||!snapshot.Active
                ||snapshot.Get<LocalDungeonState>() is not {Definition:{} dungeon,Room:{} room} run
                ||run.Owner!=owner.Id||run.Epoch!=account.Epoch||run.CharacterId!=character
                ||!(connection.ChannelId==78&&run.Gate==LocalOzmaGuide.Gate&&snapshot.Get<LocalRaidState>() is {Timer.Running:true}
                    ||connection.ChannelId==LocalChannelCatalog.WeiyangId&&run.Gate==LocalWeiyangRules.Gate&&LocalWeiyangRules.IsEntrance(dungeon.Id)))return null;
            bool Number(string key,out uint value)
            {
                value=0;
                return request.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Number&&v.TryGetUInt32(out value);
            }
            if(action=="inspect")return new {run=run.RunId,dungeon=dungeon.Id,phase=run.Phase.ToString(),dead=run.Death!=null,
                run.DungeonCleared,map=room.MapId,room.X,room.Y,room.Gates,dungeon.BossX,dungeon.BossY,
                cleared=LocalDungeonCombatRules.RoomCleared(run,room),monsters=room.Monsters.Length,
                rooms=dungeon.Rooms.Select(r=>new{r.X,r.Y,r.Gates,r.MapId})};
            if(run.Phase!=LocalDungeonPhase.Ready||run.Death!=null||run.DungeonCleared
                ||!request.TryGetProperty("run",out var key)||key.ValueKind!=JsonValueKind.String||!key.TryGetGuid(out var runId)||runId!=run.RunId
                ||!Number("map",out var map)||map!=room.MapId||!Number("x",out var x)||x!=room.X||!Number("y",out var y)||y!=room.Y)return null;
            if(action=="move"&&Number("toX",out var dx)&&dx<=255&&Number("toY",out var dy)&&dy<=255)
            {
                var move=new LocalDungeonMoveCommand((byte)dx,(byte)dy){ExpectedRoom=(runId,map,room.X,room.Y)};
                var effect=await owner.SubmitAsync(move,token);
                if(effect.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.RoomStarted} moved)return null;
                await LocalDungeonFlow.SendRoomAsync(moved,connection,0,token);
                return new {action,dx,dy};
            }
            if(action!="clear"||(await owner.SubmitAsync(new LocalGmKillPlanCommand(),token)).Outcome is not
                LocalGmOutcome {Result:LocalGmStatus.KillPlanned} plan||plan.KillRunId!=runId)return null;
            int killed=0;
            foreach(var actor in plan.KillActors)
            {
                var effect=await owner.SubmitAsync(new LocalGmKillActorCommand(runId,actor),token);
                if(effect.Outcome is not LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted} combat)break;
                await LocalDungeonCombatModule.ProjectDeathAsync(combat,quests,connection,0,token);
                killed++;
                if(combat.DungeonClearCommitted)break;
            }
            return new {action,killed,planned=plan.KillActors.Length};
        }
        finally{LocalRevivalModule.ProjectionGate(owner).Release();}
    }
}
