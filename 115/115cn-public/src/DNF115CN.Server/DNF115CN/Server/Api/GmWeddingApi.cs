#nullable enable
using System;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Http;

namespace DNF115CN.Server.Api;

// Only mounted on the existing loopback GM tool group, including its offline-account guard.
public static class GmWeddingApi
{
    public sealed record MarryRequest(long AccountId, string? PartnerName);

    private static string Label(byte state) => state switch
    {
        4 => "已婚",
        2 => "已预约婚礼",
        1 => "已订婚",
        _ => "未婚"
    };

    private static long Partner(MarriageRelation? pair,long id) =>
        pair == null ? 0 : pair.FirstId==id ? pair.SecondId : pair.FirstId;

    public static IResult Get(ServerComposition c,long characterId,long accountId)
    {
        if (c.Marriage == null) return Results.StatusCode(503);
        var store = new SqliteMarriageStore(c.Database);
        var self = store.FindCharacter(characterId);
        if (self == null || self.AccountId != accountId) return Results.NotFound();
        var pair = store.FindByCharacter(characterId);
        var state = c.Marriage.ActorState(self);
        long partnerId = Partner(pair,characterId);
        var others = store.ListAccountCharacters(accountId).Where(ch=>ch.Id!=characterId).Select(ch=>
        {
            var other=store.FindByCharacter(ch.Id);
            long spouse=Partner(other,ch.Id);
            return new {
                id=ch.Id, name=ch.Name, level=ch.Level, state=other?.State ?? 0,
                stateLabel=Label(other?.State ?? 0), partnerId=spouse,
                partnerName=spouse==0 ? "" : store.FindCharacter(spouse)?.Name ?? ""
            };
        }).ToArray();
        return Results.Ok(new {
            characterId, accountId, name=self.Name, state=state.State, stateLabel=Label(state.State),
            partnerId, partnerName=partnerId==0 ? "" : store.FindCharacter(partnerId)?.Name ?? "",
            lovePoints=pair?.LovePoints ?? 0, ringLevel=state.Ring, ringMax=5,
            roomPoints=state.Decoration, roomThreshold=1000, roomFull=state.Decoration>=1000,
            roomItemCount=pair==null ? 0 : store.Furniture(pair.Id).Count, marriedAt=pair?.MarriedAt ?? 0,
            sameAccountCharacters=others
        });
    }

    public static IResult Marry(ServerComposition c,long characterId,MarryRequest request)
    {
        if (c.Marriage == null) return Results.StatusCode(503);
        string name=(request.PartnerName ?? string.Empty).Trim();
        if (name.Length is 0 or > 30) return Results.BadRequest(new {error="请输入配偶角色名。"});
        var store = new SqliteMarriageStore(c.Database);
        var self = store.FindCharacter(characterId);
        if (self == null || self.AccountId != request.AccountId) return Results.NotFound();
        var other=store.ListAccountCharacters(request.AccountId).SingleOrDefault(ch=>ch.Id!=characterId && ch.Name==name);
        if (other == null) return Results.BadRequest(new {error="请选择同一账号下的另一个角色。"});
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var pair=store.CreateLocal(request.AccountId,characterId,other.Id,now);
        if (pair == null) return Results.Conflict(new {error="已有婚约或角色归属已变化，未修改原关系。"});
        return Results.Ok(new {
            success=true,message="已设为已婚。",characterId,characterName=self.Name,
            partnerId=other.Id,partnerName=other.Name,accountId=request.AccountId,
            lovePoints=pair.LovePoints,ringLevel=pair.RingLevel
        });
    }
}
