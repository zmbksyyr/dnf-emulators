using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private async Task<IResult> SoloRoom(long id,HttpContext context,CancellationToken token)
    {
        if(id is <=0 or >=ushort.MaxValue||ReadCharacter(id) is not {} row)
            return Error("角色不存在，请刷新角色列表。",404);
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} body
            ||!body.TryGetProperty("action",out var verb)||verb.ValueKind!=JsonValueKind.String
            ||verb.GetString() is not ("inspect" or "move" or "clear"))return Error("操作无效。");
        try
        {
            var data=await operators.SoloRoomAsync(row.Account,(ushort)id,verb.GetString()!,body,quests,token);
            return data is null?Error("请核对单人副本、房间和加载状态。",409):JsonResult(data);
        }
        catch(LocalEntryLeaseException){return Error("角色已切换。",409);}
    }
}

public sealed partial class LocalGmOperatorService
{
    // One explicit local GM action, fenced by selection, run and source room.
    // Loading acknowledgement must still come from the game client.
    internal async Task<object?> SoloRoomAsync(string accountKey,ushort character,string action,JsonElement request,
        ILocalQuestCatalog quests,CancellationToken token)
    {
        if(FindSceneTarget(accountKey,character) is not {} scene)return null;
        var (owner,connection,_,target)=scene;
        await LocalRevivalModule.ProjectionGate(owner).WaitAsync(token);
        try
        {
            var snapshot=owner.Snapshot;
            if(!target.Matches(owner.Id,snapshot)||snapshot.Get<LocalAccountSnapshot>() is not {} account
                ||snapshot.Get<LocalDungeonState>() is not {Definition:{} dungeon,Room:{} room} run
                ||run.Owner!=owner.Id||run.Epoch!=account.Epoch||run.CharacterId!=character
                ||!(accountKey==LocalAccountSnapshot.LocalAccount&&connection.ChannelId==78&&run.Gate==LocalOzmaGuide.Gate&&snapshot.Get<LocalRaidState>() is {Timer.Running:true}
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
            if(action!="clear"||(await SubmitWebAsync(owner,new LocalGmKillPlanCommand(),token)).Outcome is not
                LocalGmOutcome {Result:LocalGmStatus.KillPlanned} plan||plan.KillRunId!=runId)return null;
            int killed=0;
            foreach(var actor in plan.KillActors)
            {
                var effect=await SubmitWebAsync(owner,new LocalGmKillActorCommand(runId,actor),token);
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
