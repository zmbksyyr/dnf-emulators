using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Server.Diagnostics;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

public static class GmDungeonRulesApi
{
	public static void Map(RouteGroupBuilder parent, ServerComposition c)
	{
		Lazy<PvfGmDungeonCatalog> catalog = c.GmDungeonCatalog ?? new Lazy<PvfGmDungeonCatalog>(() =>
		{
			throw new InvalidOperationException("PVF尚未加载。");
		});
		Lazy<Cn115GmDungeonRules> store = c.GmDungeonRules ?? new Lazy<Cn115GmDungeonRules>(() =>
		{
			throw new InvalidOperationException("PVF尚未加载。");
		});
		RouteGroupBuilder endpoints = parent.MapGroup("/dungeon-difficulty/rules");
		endpoints.MapGet("/catalog", (Func<object>)(() => new
		{
			catalogVersion = catalog.Value.Fingerprint,
			dungeons = catalog.Value.Dungeons
		}));
		endpoints.MapGet("/details", (Func<object>)(() => catalog.Value.Details));
		endpoints.MapGet("/state", (Func<object>)(() => State(store.Value.Read())));
		endpoints.MapPut("/state", (Func<Cn115GmDungeonRules.SaveRequest, object>)((Cn115GmDungeonRules.SaveRequest request) => State(store.Value.Save(request))));
		endpoints.MapPost("/preview", (Func<Cn115GmDungeonRules.SaveRequest, object>)((Cn115GmDungeonRules.SaveRequest request) =>
		{
			store.Value.Validate(request.Rules);
			if (request.CatalogVersion != catalog.Value.Fingerprint)
			{
				throw new InvalidOperationException("目录已变化，请重新读取。");
			}
			return new
			{
				runtimeConnected = GmNativeRuntime.Read(c.Config).Connected,
				matches = from d in catalog.Value.Dungeons
					select Cn115GmDungeonRules.Evaluate(d, request.Rules) into m
					where m.RuleId.HasValue
					select m
			};
		}));
		endpoints.MapGet("/policies", (Func<HttpContext, IResult>)(ctx => Results.Bytes(store.Value.PolicyBundle(store.Value.Read(), ctx.Request.Query["version"] == "10" ? 10 : 9), "application/octet-stream")));
		object State(Cn115GmDungeonRules.State state)
		{
			GmNativeRuntime.Status status = GmNativeRuntime.Read(c.Config);
			return new
			{
				state = state,
				runtimeConnected = status.Connected,
				separateMonsterStatsSupported = true,
				bossHpBarSupported = true,
				extendedHpOptionsSupported = true,
				combatMultipliersSupported = true,
				usageLimitsSupported = true,
				hitstunOptionsSupported = true,
				bossAiOptionsSupported = true,
				monsterAiExtraOptionsSupported = true,
				monsterAiOptionsSupported = true,
				runtimeNote = status.Note + " 复活与恢复药额度随挑战保存；恢复药次数显示仅向已加载匹配模块的本机游戏连接同步。",
				runtime = status
			};
		}
	}
}
