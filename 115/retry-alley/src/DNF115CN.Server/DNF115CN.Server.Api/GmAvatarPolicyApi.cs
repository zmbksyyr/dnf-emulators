using System;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
namespace DNF115CN.Server.Api;

/// <summary>Local conversion controls share the GM write gate and online-character guard.</summary>
public static class GmAvatarPolicyApi
{
    public sealed record ConversionRequest(long AccountId, long Instance, uint TargetItem, string Mode, string RequestId);
    public static void Map(RouteGroupBuilder group, ServerComposition c)
    {
        var characters = new SqliteCharacterStore(c.Database);
        group.MapGet("/characters/{characterId:long}/avatar-policy", (long characterId, long accountId) =>
        {
            var role = characters.Find(accountId, characterId) ?? throw new ArgumentException("账号与角色不匹配。");
            var service = c.AvatarPolicy ?? throw new InvalidOperationException("固定PVF未装载。");
            return Results.Json(new { policy = Cn115AvatarPolicy.Policy, nativeBound = false, material = Cn115AvatarPolicy.Material, avatars = service.Owned(role) });
        });
        group.MapGet("/characters/{characterId:long}/avatar-policy/candidates", (long characterId, long accountId, long instance, string mode) =>
        {
            var role = characters.Find(accountId, characterId) ?? throw new ArgumentException("账号与角色不匹配。");
            return Results.Json((c.AvatarPolicy ?? throw new InvalidOperationException("固定PVF未装载。 ")).Candidates(role, instance, mode));
        });
        group.MapPost("/characters/{characterId:long}/avatar-policy", (long characterId, ConversionRequest request) =>
        {
            var role = characters.Find(request.AccountId, characterId) ?? throw new ArgumentException("账号与角色不匹配。");
            var result = (c.AvatarPolicy ?? throw new InvalidOperationException("固定PVF未装载。")).Execute(role, request.RequestId, request.Instance, request.TargetItem, request.Mode);
            using var response = JsonDocument.Parse(result.Response);
            return Results.Json(new { ok = true, result.Replayed, result = response.RootElement.Clone() });
        });
    }
}
