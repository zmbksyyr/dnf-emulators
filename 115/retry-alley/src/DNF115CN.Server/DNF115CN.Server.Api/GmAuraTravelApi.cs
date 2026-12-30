using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

/// <summary>Local offline destination choice. Both operations inherit the existing GM filters.</summary>
public static class GmAuraTravelApi
{
    public sealed record Choice(long AccountId,uint Town,uint Area,bool Cancel);

    public static void Map(RouteGroupBuilder group,ServerComposition composition)
    {
        if (composition.AuraTravel is not { } travel) return;
        const string path="/characters/{characterId:long}/aura-travel";
        group.MapGet(path,(long characterId,long accountId)=>
            travel.Inspect(accountId,characterId) is { } v ? Results.Json(v) : Results.NotFound());
        group.MapPut(path,(long characterId,Choice request)=>
        {
            string status=travel.Choose(request.AccountId,characterId,request.Town,request.Area,request.Cancel);
            return status is "Reserved" or "Unchanged" or "Cancelled" ?
                Results.Json(new {ok=true,status}) : Results.BadRequest(new {ok=false,status});
        });
    }
}
