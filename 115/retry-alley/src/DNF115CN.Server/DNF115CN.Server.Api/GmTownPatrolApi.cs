#nullable enable
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

/// <summary>Offline controls for the built-in atlas only. Uses the inherited GM filters.</summary>
public static class GmTownPatrolApi
{
    public sealed record Edit(long AccountId,string Action,long Duty);
    public static void Map(RouteGroupBuilder group,ServerComposition composition)
    {
        if(composition.TownPatrol is not { } service)return;
        const string path="/characters/{characterId:long}/town-patrol";
        group.MapGet(path,(long characterId,long accountId)=> service.Inspect(accountId,characterId) is { } view ? Results.Json(view) : Results.NotFound());
        group.MapPut(path+"/module",(long characterId,Edit edit)=>Reply(edit.Duty==0 ? service.Configure(edit.AccountId,characterId,edit.Action):"InvalidDuty"));
        group.MapPut(path+"/scouts/{slot:int}",(long characterId,int slot,Edit edit)=>Reply(service.Assign(edit.AccountId,characterId,slot,edit.Action,edit.Duty)));
    }
    private static IResult Reply(string status)=>status is "Installed" or "Configured" or "Registered" or "Deployed" or "Recalled" or "Unchanged"
        ? Results.Json(new {ok=true,status}):Results.BadRequest(new {ok=false,status});
}
