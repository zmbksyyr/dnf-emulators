using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

public static class GmDropRulesApi
{
	public sealed record EarlySkillRequest(Guid Revision, bool? Enabled);

	public static void Map(RouteGroupBuilder group, ServerComposition c)
	{
		group.MapGet("/early-skill-customization", () => {
            var current = Store().Read();
            return new { current.Revision, Enabled = current.EarlySkillCustomization };
        });
        group.MapPut("/early-skill-customization", (EarlySkillRequest request) => {
            if (!request.Enabled.HasValue) throw new ArgumentException("请指定技能进化开关。");
            var current = Store().Read();
            if (request.Revision != current.Revision) throw new RevisionConflictException("配置已更新，请重新读取。");
            var saved = Store().Save(current with { EarlySkillCustomization = request.Enabled.Value });
            return Results.Ok(new { saved.Revision, Enabled = saved.EarlySkillCustomization });
        });
		group.MapGet("/drop-rates", (Func<DropRateState>)(() => Store().Read()));
		group.MapPut("/drop-rates", async (DropRateState request, CancellationToken ct) =>
		{
			var current = Store().Read();
			var saved = Store().Save(request with
			{
				EarlySkillCustomization = current.EarlySkillCustomization,
				Access = request.Access ?? current.Access
			});
			c.Log.Write(Diagnostics.LogLevel.Info, "GM",
				$"更新全局规则: freeEntryMaterials={saved.Access.FreeEntryMaterials}, infiniteFatigue={saved.Access.InfiniteFatigue}, ignoreDaily={saved.Access.IgnoreDailyEntryLimits}, ignoreWeekly={saved.Access.IgnoreWeeklyEntryLimits}, ignoreReward={saved.Access.IgnoreRewardLimits}, ignoreOdyssey={saved.Access.IgnoreOdysseyMonthlyCreationLimits}, ignoreItemPeriodLimits={saved.Access.IgnoreItemPeriodLimits}");
			if (current.Access.IgnoreOdysseyMonthlyCreationLimits != saved.Access.IgnoreOdysseyMonthlyCreationLimits)
			{
				await c.NotifyOdysseyCreationLimitsChangedAsync(ct, holdOperationGate: false);
			}
			return Results.Ok(saved);
		});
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
