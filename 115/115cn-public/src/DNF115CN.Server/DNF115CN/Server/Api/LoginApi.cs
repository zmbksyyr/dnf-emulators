using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Accounts;
using DNF115CN.Game.Protocol;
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
		CdkApi.MapPlayer(app, composition);
		ServerConfig config = composition.Config;
		AccountService accounts = composition.Accounts;
		ServerLog log = composition.Log;
		string advertise = composition.AdvertiseAddress;
		app.MapGet("/", (Func<IResult>)(() => Results.Text("DNF115CN server. GET /api/status, POST /api/login, POST /api/register, POST /api/change-password, POST /api/launch-report", "text/plain; charset=utf-8")));
		app.MapGet("/api/status", (Func<IResult>)(() =>
		{
			return Results.Json(new
			{
				ok = true,
				name = "DNF115CN.Server",
				clientProfile = config.ClientProfile,
				startedAt = startedAt,
				uptimeSeconds = (long)(DateTimeOffset.Now - startedAt).TotalSeconds,
				channelPort = config.ChannelPort,
				advertiseAddress = advertise,
				gamePorts = config.GamePorts.ToArray(),
				firstPacket = config.Game.FirstPacket.ToString()
			}, ServerConfig.JsonOptions);
		}));
		app.MapGet("/api/status/local", (Func<HttpContext, IResult>)((HttpContext http) =>
		{
			if (!GmApi.IsLocal(http))
			{
				return Results.StatusCode(403);
			}
			return Results.Json(new
			{
				ok = true,
				name = "DNF115CN.Server",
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
			}, ServerConfig.JsonOptions);
		}));
		app.MapPost("/api/login", (Func<LoginRequest, HttpContext, IResult>)((LoginRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			LoginAttempt loginAttempt = accounts.Login(request.Account ?? string.Empty, request.Password ?? string.Empty);
			string text = http.Connection.RemoteIpAddress?.ToString() ?? "?";
			switch (loginAttempt.Outcome)
			{
			case LoginOutcome.Ok:
			case LoginOutcome.Registered:
			{
				LoginSessionRecord session = loginAttempt.Session;
				bool flag = loginAttempt.Outcome == LoginOutcome.Registered;
				log.Write(LogLevel.Info, "LOGIN", $"账号={session.AccountName} {(flag ? "自动注册并" : "")}登录成功 来自 {text}");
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
		app.MapPost("/api/change-password", (ChangePasswordRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			string account = request.Account?.Trim() ?? string.Empty;
			string currentPassword = request.Password ?? string.Empty;
			string newPassword = request.NewPassword ?? string.Empty;
			if (!string.IsNullOrEmpty(currentPassword) && string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
			{
				return Results.Json(new { ok = false, message = "新密码不能与当前密码相同" }, ServerConfig.JsonOptions, statusCode: 400);
			}
			string remote = http.Connection.RemoteIpAddress?.ToString() ?? "?";
			LoginOutcome outcome = accounts.ChangePassword(account, currentPassword, newPassword);
			switch (outcome)
			{
			case LoginOutcome.Ok:
				log.Write(LogLevel.Info, "LOGIN", $"账号={account} 修改密码成功 来自 {remote}");
				return Results.Json(new { ok = true, message = "密码修改成功" }, ServerConfig.JsonOptions);
			case LoginOutcome.BadPassword:
				log.Write(LogLevel.Warn, "LOGIN", $"账号={account} 修改密码失败（原密码错误）来自 {remote}");
				return Results.Json(new { ok = false, message = "当前密码错误" }, ServerConfig.JsonOptions, statusCode: 401);
			case LoginOutcome.UnknownAccount:
				return Results.Json(new { ok = false, message = "账号不存在" }, ServerConfig.JsonOptions, statusCode: 404);
			case LoginOutcome.Disabled:
				return Results.Json(new { ok = false, message = "账号已停用" }, ServerConfig.JsonOptions, statusCode: 403);
			default:
				return Results.Json(new { ok = false, message = "账号 3..32 位字母数字（可含 _ - .），密码 4..64 位" }, ServerConfig.JsonOptions, statusCode: 400);
			}
		});
		bool TryResolveAiPartyAccount(string? token, string? account, string? password, out long accountId, out int errorStatus)
		{
			accountId = 0;
			errorStatus = 401;
			if (!string.IsNullOrWhiteSpace(account) && !string.IsNullOrEmpty(password))
			{
				var (outcome, record) = accounts.VerifyCredentials(account.Trim(), password);
				if (outcome == LoginOutcome.Ok && record != null)
				{
					accountId = record.AccountId;
					return true;
				}
				errorStatus = outcome switch
				{
					LoginOutcome.Disabled => 403,
					LoginOutcome.UnknownAccount => 404,
					LoginOutcome.Invalid => 400,
					_ => 401
				};
				return false;
			}
			if (!string.IsNullOrWhiteSpace(token))
			{
				LoginSessionRecord? session = accounts.FindSession(token.Trim());
				if (session != null)
				{
					accountId = session.AccountId;
					return true;
				}
			}
			return false;
		}
		IResult TacticsFile(HttpContext http, long accountId)
		{
			// An invitation or a reconnect can change a transient skill page without
			// touching the saved roster revision. Only the leader gets this variant.
			byte[]? personal = composition.TryBuildVisitorTactics(accountId);
			string etag = personal == null ? composition.AiCompanions!.GetTacticsEtag()
				: $"\"visitors-{Convert.ToHexString(SHA256.HashData(personal))}\"";
			http.Response.Headers.ETag = etag;
			if (http.Request.Headers.IfNoneMatch.ToString().Contains(etag, StringComparison.Ordinal))
			{
				return Results.StatusCode(304);
			}
			return Results.Bytes(personal ?? composition.AiCompanions!.BuildTacticsLuaBytes(null), "text/plain; charset=utf-8");
		}
		app.MapGet("/api/ai-party/tactics", (HttpContext http, string? token) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiCompanions == null)
			{
				return Results.StatusCode(404);
			}
			if (!string.IsNullOrWhiteSpace(token))
			{
				LoginSessionRecord? session = accounts.FindSession(token.Trim());
				if (session == null)
				{
					return Results.StatusCode(401);
				}
				return TacticsFile(http, session.AccountId);
			}
			if (!GmApi.IsLocal(http))
			{
				return Results.StatusCode(403);
			}
			return TacticsFile(http, 0);
		});
		app.MapPost("/api/ai-party/tactics", (AiPartyAuthRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiCompanions == null)
			{
				return Results.StatusCode(404);
			}
			if (!TryResolveAiPartyAccount(request.Token, request.Account, request.Password, out long accountId, out int errStatus))
			{
				return Results.StatusCode(errStatus);
			}
			return TacticsFile(http, accountId);
		});
		app.MapGet("/api/ai-party/state", (HttpContext http, string? token) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiCompanions == null)
			{
				return Results.StatusCode(404);
			}
			if (!TryResolveAiPartyAccount(token, null, null, out long accountId, out int errStatus))
			{
				return Results.StatusCode(errStatus);
			}
			AiPartyStateView view = composition.AiCompanions.GetAccountState(accountId);
			return Results.Json(view, ServerConfig.JsonOptions);
		});
		app.MapPost("/api/ai-party/state/query", (AiPartyAuthRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiCompanions == null)
			{
				return Results.StatusCode(404);
			}
			if (!TryResolveAiPartyAccount(request.Token, request.Account, request.Password, out long accountId, out int errStatus))
			{
				return Results.StatusCode(errStatus);
			}
			AiPartyStateView view = composition.AiCompanions.GetAccountState(accountId);
			return Results.Json(view, ServerConfig.JsonOptions);
		});
		app.MapPost("/api/ai-party/state", (AiPartyUpdateRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiCompanions == null)
			{
				return Results.StatusCode(404);
			}
			if (!TryResolveAiPartyAccount(request.Token, request.Account, request.Password, out long accountId, out int errStatus))
			{
				return Results.StatusCode(errStatus);
			}
			AiCompanionConfig nextConfig = new(
				request.Enabled,
				request.TacticsMode ?? "smart",
				request.AutoSkill,
				request.AutoAwaken,
				request.AutoQuestSync,
				request.AutoXpSync);
			int[] slots = request.SelectedSlots ?? Array.Empty<int>();
			var (applied, reason, state) = composition.AiCompanions.SaveAccountState(
				accountId,
				nextConfig,
				slots,
				optimizeSkillsNow: request.OptimizeSkillsNow);
			if (!applied)
			{
				return Results.Json(new { ok = false, message = reason, state }, ServerConfig.JsonOptions, statusCode: 400);
			}
			return Results.Json(new { ok = true, message = "已保存 AI 假人编队并同步战术配置", state }, ServerConfig.JsonOptions);
		});
		app.MapPost("/api/ai-party/optimize", (AiPartyAuthRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiCompanions == null)
			{
				return Results.StatusCode(404);
			}
			if (!TryResolveAiPartyAccount(request.Token, request.Account, request.Password, out long accountId, out int errStatus))
			{
				return Results.StatusCode(errStatus);
			}
			int count = composition.AiCompanions.ForceOptimizeAllAccountCharacters(accountId);
			AiPartyStateView state = composition.AiCompanions.GetAccountState(accountId);
			return Results.Json(new { ok = true, optimized = count, message = $"已重算并优化 {count} 个角色的技能与快捷键（全71职业适配）", state }, ServerConfig.JsonOptions);
		});
		app.MapPost("/api/ai-party/playbook/query", (AiPartyAuthRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiDungeonLearning == null)
			{
				return Results.StatusCode(404);
			}
			if (!TryResolveAiPartyAccount(request.Token, request.Account, request.Password, out _, out int errStatus))
			{
				return Results.StatusCode(errStatus);
			}
			AiDungeonPlaybookEntry[] entries = composition.AiDungeonLearning.GetPlaybookEntries(150);
			return Results.Json(new
			{
				ok = true,
				revision = composition.AiDungeonLearning.PlaybookRevision,
				entries
			}, ServerConfig.JsonOptions);
		});
		app.MapPost("/api/ai-party/playbook/reset", (AiPlaybookResetRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiDungeonLearning == null)
			{
				return Results.StatusCode(404);
			}
			if (!TryResolveAiPartyAccount(request.Token, request.Account, request.Password, out long accountId, out int errStatus))
			{
				return Results.StatusCode(errStatus);
			}
			if (!GmApi.IsLocal(http))
			{
				return Results.Json(new { ok = false, message = "仅允许本机重置副本学习记忆" }, ServerConfig.JsonOptions, statusCode: 403);
			}
			composition.AiDungeonLearning.ResetPlaybook(request.DungeonId);
			composition.AiCompanions?.MarkTacticsDirty();
			AiDungeonPlaybookEntry[] entries = composition.AiDungeonLearning.GetPlaybookEntries(150);
			return Results.Json(new
			{
				ok = true,
				revision = composition.AiDungeonLearning.PlaybookRevision,
				message = request.DungeonId is int d && d > 0 ? $"已重置副本 #{d} 的学习记忆" : "已重置全部副本学习记忆（保留出厂基准）",
				entries
			}, ServerConfig.JsonOptions);
		});
		app.MapPost("/api/ai-party/telemetry", (AiTelemetryPostRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiDungeonLearning == null)
			{
				return Results.StatusCode(404);
			}
			if (!TryResolveAiPartyAccount(request.Token, request.Account, request.Password, out long accountId, out int errStatus))
			{
				return Results.StatusCode(errStatus);
			}
			// Verify the reporting account is actually online inside the reported dungeon (blocks forged global poisoning).
			if (request.DungeonId <= 0 || !composition.IsAccountInDungeon(accountId, request.DungeonId))
			{
				return Results.Json(new
				{
					ok = true,
					updated = false,
					tacticsRevision = composition.AiCompanions?.TacticsRevision ?? 0,
					playbookRevision = composition.AiDungeonLearning.PlaybookRevision
				}, ServerConfig.JsonOptions);
			}
			bool updated = composition.AiDungeonLearning.IngestClientTelemetry(new AiTelemetryIngestRequest(
				request.DungeonId,
				request.RoomX,
				request.RoomY,
				request.MobIds,
				request.BossBitmask,
				request.Notes), accountId);
			if (updated)
			{
				composition.AiCompanions?.MarkTacticsDirty();
			}
			return Results.Json(new
			{
				ok = true,
				updated,
				tacticsRevision = composition.AiCompanions?.TacticsRevision ?? 0,
				playbookRevision = composition.AiDungeonLearning.PlaybookRevision
			}, ServerConfig.JsonOptions);
		});
		app.MapPost("/api/ai-party/events/poll", (AiEventsPollRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiDungeonLearning == null)
			{
				return Results.StatusCode(404);
			}
			if (!TryResolveAiPartyAccount(request.Token, request.Account, request.Password, out long accountId, out int errStatus))
			{
				return Results.StatusCode(errStatus);
			}
			AiCombatAutoEvent[] events = composition.AiDungeonLearning.PollRecentEvents(accountId, request.SinceSequence);
			return Results.Json(new
			{
				ok = true,
				tacticsRevision = composition.AiCompanions?.TacticsRevision ?? 0,
				bridgeReady = composition.IsCompanionBridgeReady(accountId),
				events
			}, ServerConfig.JsonOptions);
		});
		app.MapPost("/api/ai-party/coldstart-rearm", async (AiColdStartRearmRequest request, HttpContext http) =>
		{
			http.Response.Headers.CacheControl = "no-store";
			if (composition.AiCompanions == null)
			{
				return Results.StatusCode(404);
			}
			if (!TryResolveAiPartyAccount(request.Token, request.Account, request.Password, out long accountId, out int errStatus))
			{
				return Results.StatusCode(errStatus);
			}
			string reason = string.IsNullOrWhiteSpace(request.Reason) ? "bridge" : request.Reason.Trim();
			bool rearmed = await composition.TryRearmAccountColdStartAsync(accountId, reason, http.RequestAborted).ConfigureAwait(false);
			return Results.Json(new { ok = true, rearmed }, ServerConfig.JsonOptions);
		});
		app.MapGet("/api/ai-party/events", async (HttpContext http, string? token) =>
		{
			if (composition.AiDungeonLearning == null)
			{
				http.Response.StatusCode = 404;
				return;
			}
			string? effectiveToken = !string.IsNullOrWhiteSpace(token)
				? token
				: http.Request.Headers["X-Auth-Token"].FirstOrDefault();
			// Never accept plaintext password in GET query strings (use POST /api/ai-party/events/poll or token).
			if (!TryResolveAiPartyAccount(effectiveToken, null, null, out long accountId, out int errStatus))
			{
				http.Response.StatusCode = errStatus;
				return;
			}
			http.Response.Headers.CacheControl = "no-store";
			http.Response.ContentType = "text/event-stream; charset=utf-8";
			var (subId, reader) = composition.AiDungeonLearning.Subscribe(accountId);
			try
			{
				await http.Response.WriteAsync(": connected\n\n", http.RequestAborted);
				await http.Response.Body.FlushAsync(http.RequestAborted);
				await foreach (AiCombatAutoEvent evt in reader.ReadAllAsync(http.RequestAborted))
				{
					string payload = JsonSerializer.Serialize(evt, ServerConfig.JsonOptions);
					await http.Response.WriteAsync($"id: {evt.Sequence}\ndata: {payload}\n\n", http.RequestAborted);
					await http.Response.Body.FlushAsync(http.RequestAborted);
				}
			}
			catch (OperationCanceledException)
			{
			}
			catch (System.IO.IOException)
			{
			}
			finally
			{
				composition.AiDungeonLearning.Unsubscribe(accountId, subId);
			}
		});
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
		string? launcherToken = Environment.GetEnvironmentVariable("DNF115CN_LAUNCHER_TOKEN");
		app.MapPost("/api/launcher/stop", (HttpContext http) =>
		{
			if (!GmApi.IsLocal(http) || string.IsNullOrEmpty(launcherToken))
			{
				return Results.StatusCode(403);
			}
			if (!http.Request.Headers.TryGetValue("X-Launcher-Token", out var supplied) ||
				!CryptographicOperations.FixedTimeEquals(
					Encoding.UTF8.GetBytes(supplied.ToString()),
					Encoding.UTF8.GetBytes(launcherToken)))
			{
				return Results.StatusCode(403);
			}
			log.Write(LogLevel.Info, "BOOT", "收到登录器安全停止请求，正在关闭…");
			app.Lifetime.StopApplication();
			return Results.Json(new
			{
				ok = true
			});
		});
	}
}

public sealed record ChangePasswordRequest(
	string? Account,
	string? Password,
	string? NewPassword);

public sealed record AiPartyAuthRequest(
	string? Token,
	string? Account = null,
	string? Password = null);

public sealed record AiPartyUpdateRequest(
	string? Token,
	bool Enabled,
	string? TacticsMode,
	bool AutoSkill,
	bool AutoAwaken,
	bool AutoQuestSync,
	bool AutoXpSync,
	int[]? SelectedSlots,
	bool OptimizeSkillsNow = true,
	string? Account = null,
	string? Password = null);

public sealed record AiPlaybookResetRequest(
	string? Token,
	int? DungeonId = null,
	string? Account = null,
	string? Password = null);

public sealed record AiTelemetryPostRequest(
	string? Token,
	int DungeonId,
	int RoomX,
	int RoomY,
	int[]? MobIds,
	uint BossBitmask,
	string[]? Notes,
	string? Account = null,
	string? Password = null);

public sealed record AiEventsPollRequest(
	string? Token,
	long SinceSequence = 0,
	string? Account = null,
	string? Password = null);

public sealed record AiColdStartRearmRequest(
	string? Token,
	string? Reason = null,
	string? Account = null,
	string? Password = null);
