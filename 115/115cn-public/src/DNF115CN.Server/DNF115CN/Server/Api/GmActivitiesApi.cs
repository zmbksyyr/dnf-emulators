using System;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Server.Diagnostics;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

public static class GmActivitiesApi
{
	public static void Map(RouteGroupBuilder group, ServerComposition c)
	{
		group.MapGet("/activities", (Func<ActivitiesView>)(() => Store().View()));
		group.MapPut("/activities", (Func<ActivityChangeRequest, ActivitiesView>)((ActivityChangeRequest request) =>
		{
			Cn115Activities cn115Activities = Store();
			string text = (string.IsNullOrWhiteSpace(request.Reason) ? "未填写" : request.Reason.Trim().Substring(0, Math.Min(request.Reason.Trim().Length, 60)));
			cn115Activities.Apply(request);
			c.Log.Write(LogLevel.Info, "GM", "活动管理（" + text + "）：" + string.Join("，", from change in request.Changes.Take(12)
				select $"{change.Id} {change.Action}") + ((request.Changes.Length > 12) ? $" 等 {request.Changes.Length} 项" : ""));
			return cn115Activities.View();
		}));
		Cn115Activities Store()
		{
			return c.Activities ?? throw new InvalidOperationException("服务端未启用活动下发（需要 DOF 115 台改 游戏协议与客户端 PVF）。");
		}
	}
}
