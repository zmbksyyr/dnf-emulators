using System;
using DNF115CN.Game.Protocol;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

public static class GmDropRulesApi
{
	public static void Map(RouteGroupBuilder group, ServerComposition c)
	{
		group.MapGet("/drop-rates", (Func<DropRateState>)(() => Store().Read()));
		group.MapPut("/drop-rates", (Func<DropRateState, DropRateState>)((DropRateState request) => Store().Save(request)));
		group.MapGet("/drop-catalog", (Func<PvfGmDropCatalog.Scope[]>)(() => Catalog().Scopes));
		group.MapGet("/drop-regions", (Func<object>)(() => new
		{
			scopes = Catalog().Scopes,
			pvfFingerprint = Catalog().Fingerprint
		}));
		group.MapPost("/drop-preview", (Func<PvfGmDropCatalog.PreviewRequest, object>)((PvfGmDropCatalog.PreviewRequest request) => Catalog().Preview(request)));
		PvfGmDropCatalog Catalog()
		{
			return c.GmDropCatalog ?? throw new InvalidOperationException("当前PVF尚未加载。");
		}
		Cn115GmDropRules Store()
		{
			return c.GmDrops ?? throw new InvalidOperationException("GM掉落规则尚未加载。");
		}
	}
}

