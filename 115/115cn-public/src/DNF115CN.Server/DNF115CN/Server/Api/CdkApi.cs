using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Accounts;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Server.Api;

internal static class CdkApi
{
	private sealed record Batch(long ItemId, long Count, int Quantity);
	private sealed record Player(string? Account, string? Password, long CharacterId = 0, string? Code = null);

	private static IResult Error(int status, string message) =>
		Results.Json(new { ok = false, message }, statusCode: status);

	private static IReadOnlyList<MailAttachment> Plan(Cn115Mail mail, uint item, uint count)
	{
		if (item == 1)
			return [MailAttachment.Gold(count)];
		var attachments = mail.BuildGmAttachments([new GmMailItem(item, count)]);
		if (attachments.Count is < 1 or > 100)
			throw new InvalidDataException("Invalid CDK attachment count");
		return attachments;
	}

	// Register ONLY on the loopback GM host with its existing Host/Origin checks.
	internal static void MapAdmin(WebApplication app, ServerComposition c)
	{
		app.MapPost("/api/cdk/generate", (Batch request) =>
		{
			if (request.Quantity is < 1 or > 500)
				return Error(400, "每批可生成 1～500 个兑换码。");
			if (request.ItemId is <= 0 or >= uint.MaxValue || request.Count < 1 ||
				request.Count > (request.ItemId == 1 ? 100000000 : 1000000))
				return Error(400, "请检查物品编号和每码数量。");
			if (c.Mail == null)
				return Error(503, "邮件服务尚未就绪。");
			try
			{
				uint item = (uint)request.ItemId, count = (uint)request.Count;
				Plan(c.Mail, item, count);
				var codes = new SqliteCdkStore(c.Database).Issue(item, count, request.Quantity);
				return Results.Json(new { ok = true, codes, message = "生成成功。兑换码仅显示一次，请及时保存。" });
			}
			catch (Exception e) when (e is InvalidDataException or ArgumentException or OverflowException)
			{
				return Error(400, "请检查当前 PVF 物品、数量及邮件附件上限。");
			}
			catch (SqliteException)
			{
				return Error(503, "生成失败，请稍后再试。");
			}
		});
	}

	internal static void MapPlayer(WebApplication app, ServerComposition c)
	{
		app.MapPost("/api/cdk/characters", (HttpContext http, Player request) =>
			WithAccount(http, request, account =>
			{
				var characters = new SqliteCharacterStore(c.Database).List(account)
					.Select(ch => new { characterId = ch.Id, ch.Name, ch.Level, ch.Slot }).ToArray();
				return Results.Json(new { ok = true, characters });
			}));

		app.MapPost("/api/cdk/redeem", (HttpContext http, Player request) =>
			WithAccount(http, request, account =>
			{
				if (c.Mail == null)
					return Error(503, "邮件服务尚未就绪。");
				if (!new SqliteCdkStore(c.Database).Redeem(account, request.CharacterId, request.Code,
					(item, count) => Plan(c.Mail, item, count), Cn115Mail.DeliveryLifetimeSeconds))
					return Error(400, "无法兑换，请检查角色和兑换码是否有效、是否已使用。");
				return Results.Json(new { ok = true, message = "兑换成功，请在 30 天内到该角色的游戏邮箱领取奖励。" });
			}));

		IResult WithAccount(HttpContext http, Player request, Func<long, IResult> action)
		{
			http.Response.Headers.CacheControl = "no-store";
			try
			{
				// Unlike Login, this never registers an account or replaces its active session.
				var (outcome, owner) = c.Accounts.VerifyCredentials(request.Account?.Trim() ?? "", request.Password ?? "");
				if (outcome != LoginOutcome.Ok || owner == null)
					return Error(401, "账号验证失败。");
				return action(owner.AccountId);
			}
			catch (Exception e) when (e is InvalidDataException or ArgumentException or OverflowException)
			{
				return Error(400, "奖励未发放，请检查邮箱容量或联系管理员。");
			}
			catch (SqliteException)
			{
				return Error(503, "服务繁忙，请稍后再试。");
			}
		}
	}
}
