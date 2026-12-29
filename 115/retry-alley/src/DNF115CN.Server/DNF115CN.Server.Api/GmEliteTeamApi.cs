using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

/// <summary>Local roster management, not a native APC command or a combat simulation.</summary>
public static class GmEliteTeamApi
{
    private const int ContentKey = 2;
    private const int SlotCount = 3;
    public sealed record Edit(long AccountId, int? CompanionId, bool Clear = false);

    public static void Map(RouteGroupBuilder group, ServerComposition c)
    {
        var characters = new SqliteCharacterStore(c.Database);
        var store = new Cn115EliteCompanionStore(c.Database);
        var gate = new object();
        var runs = new SqliteSpecialDungeonStore(c.Database);
        var catalog = new Lazy<int[]>(() => Cn115EliteDeployment.ReadCatalog(c.Content ?? throw new InvalidOperationException("PVF not ready.")));
        Cn115EliteCompanions Team(long accountId, long characterId, out int[] available)
        {
            if (accountId <= 0 || characterId <= 0 || characters.Find(accountId, characterId) is null)
                throw new ArgumentException("账号与角色不匹配。");
            available = characters.List(accountId).Where(x => x.AccountId == accountId && x.Id != characterId && x.Id > 0 && x.Id <= int.MaxValue)
                .Select(x => checked((int)x.Id)).Distinct().Order().ToArray();
            return new Cn115EliteCompanions(store, c.Log) { MaxSlots = SlotCount, Companions = available };
        }
        group.MapGet("/elite-team/catalog", () => Results.Json(new {
            policy = "[SERVER_POLICY] 同账号其他角色可编入三格，范围由当前主包指定。编队与副本准入、实际参战分别判定。",
            contentKey = ContentKey, slots = SlotCount, dungeons = catalog.Value, nativeBound = false, combatBound = false
        }));
        group.MapGet("/characters/{characterId:long}/elite-team", (long characterId, long accountId, int? dungeonId) =>
        {
            lock (gate)
            {
                var team = Team(accountId, characterId, out int[] available);
                bool inCatalog = dungeonId.HasValue && Array.BinarySearch(catalog.Value, dungeonId.Value) >= 0;
                var roster = team.Roster(characterId).Select(x => new { x.Slot, x.Companion, x.AppointedAt,
                    eligible = inCatalog && x.Slot >= 0 && x.Slot < SlotCount && Array.BinarySearch(available, x.Companion) >= 0 }).ToArray();
                var deployed = inCatalog ? Cn115EliteDeployment.Active(runs, accountId, characterId, dungeonId.GetValueOrDefault()) : null;
                return Results.Json(new { accountId, characterId, available, roster, dungeonId, inCatalog,
                    combatBound = deployed != null, deployed });
            }
        });
        group.MapPut("/characters/{characterId:long}/elite-team/{slot:int}", (long characterId, int slot, Edit request) =>
        {
            lock (gate)
            {
                var team = Team(request.AccountId, characterId, out int[] available);
                if (slot < 0 || slot >= SlotCount) return Error("SlotOutOfRange");
                if (request.Clear == request.CompanionId.HasValue) return Error("InvalidEdit");
                var current = team.Roster(characterId).SingleOrDefault(x => x.Slot == slot);
                if (request.Clear)
                {
                    if (current is null) return Success("AlreadyEmpty");
                    return Reply(team.Remove(characterId, slot));
                }
                int id = request.CompanionId.GetValueOrDefault();
                if (id == characterId) return Error("Self");
                if (Array.BinarySearch(available, id) < 0) return Error("UnknownCompanion");
                if (catalog.Value.Length == 0) return Error("CatalogUnavailable");
                if (current?.Companion == id) return Success("Unchanged");
                return Reply(team.Appoint(characterId, slot, id));
            }
        });
        static IResult Error(string status) => Results.BadRequest(new { ok = false, status });
        static IResult Success(string status) => Results.Json(new { ok = true, status });
        static IResult Reply(EliteCompanionOutcome outcome) => outcome.Ok ? Success(outcome.Status.ToString()) : Error(outcome.Status.ToString());
    }
}
