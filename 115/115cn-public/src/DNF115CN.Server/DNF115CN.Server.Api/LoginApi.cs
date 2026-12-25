using System;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Accounts;
using DNF115CN.Persistence.Model;
using DNF115CN.Server.Configuration;
using DNF115CN.Server.Diagnostics;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DNF115CN.Server.Api;

public static class LoginApi
{
	public static void Map(WebApplication app, ServerComposition composition, DateTimeOffset startedAt)
	{
		ServerConfig config = composition.Config;
		AccountService accounts = composition.Accounts;
		ServerLog log = composition.Log;
		string advertise = composition.AdvertiseAddress;
		app.MapGet("/", (Func<IResult>)(() => Results.Text("DOF 115 台改 server. GET /api/status, POST /api/login, POST /api/register, POST /api/launch-report", "text/plain; charset=utf-8")));
		app.MapGet("/api/status", (Func<IResult>)(() => Results.Json(new
		{
			ok = true,
			name = "DOF 115 台改 服务端",
			clientProfile = config.ClientProfile,
			captureRunId = log.Capture?.RunId,
			startedAt = startedAt,
			uptimeSeconds = (long)(DateTimeOffset.Now - startedAt).TotalSeconds,
			channelPort = config.ChannelPort,
			advertiseAddress = advertise,
			keySuffix = config.Channel.KeySuffix,
			gamePorts = config.GamePorts.ToArray(),
			firstPacket = config.Game.FirstPacket.ToString(),
			database = composition.Database.DatabasePath,
			accounts = accounts.AccountCount,
			logicalSessions = composition.Sessions.Count,
			sessions = (from s in accounts.ActiveSessions()
				select new
				{
					Account = s.AccountName,
					IssuedAt = s.IssuedAt,
					ProcessId = s.ProcessId,
					ChannelSeenAt = s.ChannelSeenAt
				}).ToArray(),
			recent = log.Recent.TakeLast(40).ToArray()
		}, ServerConfig.JsonOptions)));
		app.MapPost("/api/login", (Func<LoginRequest, HttpContext, IResult>)((LoginRequest request, HttpContext http) =>
		{
			LoginAttempt loginAttempt = accounts.Login(request.Account ?? string.Empty, request.Password ?? string.Empty);
			string text = http.Connection.RemoteIpAddress?.ToString() ?? "?";
			switch (loginAttempt.Outcome)
			{
			case LoginOutcome.Ok:
			case LoginOutcome.Registered:
			{
				LoginSessionRecord session = loginAttempt.Session;
				bool flag = loginAttempt.Outcome == LoginOutcome.Registered;
				log.Write(LogLevel.Info, "LOGIN", $"账号={session.AccountName} {(flag ? "自动注册并" : "")}登录成功 token={session.Token} 来自 {text}");
				return Results.Json(new LoginResponse(Ok: true, flag ? "已自动注册并登录" : "登录成功", session.Token, session.AccountName, config.ChannelPort, advertise, flag), ServerConfig.JsonOptions);
			}
			case LoginOutcome.BadPassword:
				log.Write(LogLevel.Warn, "LOGIN", "账号=" + request.Account + " 密码错误 来自 " + text);
				return Results.Json(new LoginResponse(Ok: false, "密码错误", null, null, config.ChannelPort, advertise, Registered: false), ServerConfig.JsonOptions, null, 401);
			case LoginOutcome.UnknownAccount:
				return Results.Json(new LoginResponse(Ok: false, "账号不存在（autoRegister 已关闭）", null, null, config.ChannelPort, advertise, Registered: false), ServerConfig.JsonOptions, null, 404);
			case LoginOutcome.Disabled:
				return Results.Json(new LoginResponse(Ok: false, "账号已停用", null, null, config.ChannelPort, advertise, Registered: false), ServerConfig.JsonOptions, null, 403);
			default:
				return Results.Json(new LoginResponse(Ok: false, "账号 3..32 位字母数字（可含 _ - .），密码 4..64 位", null, null, config.ChannelPort, advertise, Registered: false), ServerConfig.JsonOptions, null, 400);
			}
		}));
		app.MapPost("/api/register", (Func<LoginRequest, IResult>)((LoginRequest request) => accounts.Register(request.Account ?? string.Empty, request.Password ?? string.Empty) switch
		{
			LoginOutcome.Registered => Results.Json(new
			{
				ok = true,
				message = "注册成功"
			}),
			LoginOutcome.BadPassword => Results.Json(new
			{
				ok = false,
				message = "账号已存在"
			}, (JsonSerializerOptions?)null, (string?)null, (int?)409),
			_ => Results.Json(new
			{
				ok = false,
				message = "账号或密码格式无效"
			}, (JsonSerializerOptions?)null, (string?)null, (int?)400),
		}));
		app.MapPost("/api/change-password", (Func<ChangePasswordRequest, IResult>)((ChangePasswordRequest request) => accounts.ChangePassword(request.Account ?? string.Empty, request.Password ?? string.Empty, request.NewPassword ?? string.Empty) switch
		{
			LoginOutcome.Ok => Results.Json(new
			{
				ok = true,
				message = "密码已修改"
			}),
			LoginOutcome.BadPassword => Results.Json(new
			{
				ok = false,
				message = "原密码错误"
			}, (JsonSerializerOptions?)null, (string?)null, (int?)403),
			LoginOutcome.UnknownAccount => Results.Json(new
			{
				ok = false,
				message = "账号不存在"
			}, (JsonSerializerOptions?)null, (string?)null, (int?)404),
			LoginOutcome.Disabled => Results.Json(new
			{
				ok = false,
				message = "账号已停用"
			}, (JsonSerializerOptions?)null, (string?)null, (int?)403),
			_ => Results.Json(new
			{
				ok = false,
				message = "账号或密码格式无效，密码 4 到 64 位"
			}, (JsonSerializerOptions?)null, (string?)null, (int?)400),
		}));
		app.MapPost("/api/launch-report", (Func<LaunchReport, IResult>)((LaunchReport report) =>
		{
			LoginSessionRecord loginSessionRecord = ((report.Token == null) ? null : accounts.FindSession(report.Token));
			if ((object)loginSessionRecord != null && report.Pid.HasValue)
			{
				accounts.AttachProcess(loginSessionRecord.Token, report.Pid.Value);
			}
			accounts.RecordLaunch(loginSessionRecord?.AccountId, report.Token, report.Event, report.Pid, report.ExitCode, report.Detail);
			log.Write(LogLevel.Info, "LAUNCHER", $"事件={report.Event} 账号={report.Account ?? loginSessionRecord?.AccountName ?? "-"} pid={report.Pid?.ToString() ?? "-"} exit={report.ExitCode?.ToString() ?? "-"} {report.Detail}");
			return Results.Json(new
			{
				ok = true
			});
		}));
	}
}
