using System;
using System.IO;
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
		app.MapGet("/", (Func<IResult>)(() => Results.Text("DNF115CN server. GET /api/status, POST /api/login, POST /api/register, POST /api/launch-report", "text/plain; charset=utf-8")));
		app.MapGet("/api/status", (Func<IResult>)(() => Results.Json(new
		{
			ok = true,
			name = "DNF115CN.Server",
			clientProfile = config.ClientProfile,
            nativeLogin = new { enabled = OperatingSystem.IsWindows() && accounts.SupportsNativeLogin && config.Game.FirstPacket == DNF115CN.Game.Protocol.FirstPacketMode.Cn115, mode = "loopback-owner-pid-v1" },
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
		app.MapGet("/api/handlers", (Func<IResult>)(() =>
		{
			var observationOnly = composition.GameDispatcher.RegisteredObservationOnlyHandlers;
			var handlerTypes = composition.GameDispatcher.RegisteredHandlerTypes;
			var keys = composition.GameDispatcher.RegisteredOpCodes
				.OrderBy(k => k.Category).ThenBy(k => k.OpCode)
				.Select(k => new
				{
					category = k.Category,
					opcode = k.OpCode,
					handler = handlerTypes[k],
					observationOnly = observationOnly[k]
				})
				.ToArray();
			return Results.Json(new
			{
				ok = true,
				count = keys.Length,
				observationOnlyCount = keys.Count(k => k.observationOnly),
				nonObservationCount = keys.Count(k => !k.observationOnly),
				handlers = keys
			}, ServerConfig.JsonOptions);
		}));
		log.Write(LogLevel.Info, "HANDLERMAP",
			"game=" + composition.GameDispatcher.RegisteredOpCodes.Count + " keys=" +
			string.Join(",", composition.GameDispatcher.RegisteredOpCodes.OrderBy(k => k.Category).ThenBy(k => k.OpCode).Select(k => k.Category + ":" + k.OpCode)));
		// [api 2026-11-25] PVF 数据层联调口：/api/pvf 列全系统，/api/pvf?system=X 列表，
		// /api/pvf?system=X&name=Y 取单表结构。只读，不触发装载以外的副作用。
		app.MapGet("/api/pvf", (Func<HttpRequest, Microsoft.AspNetCore.Http.IResult>)delegate (HttpRequest req)
		{
			DNF115CN.Game.Protocol.PvfGameContent? content = DNF115CN.Game.Protocol.PvfGameContent.Current;
			if (content == null)
			{
				return Results.Json(new { ok = false, error = "pvf-not-loaded" }, ServerConfig.JsonOptions);
			}
			string? system = req.Query["system"].FirstOrDefault();
			string? name = req.Query["name"].FirstOrDefault();
			string? prefix = req.Query["prefix"].FirstOrDefault();
			if (!string.IsNullOrWhiteSpace(prefix) && string.IsNullOrWhiteSpace(system))
			{
				string pfx = prefix.EndsWith("/", StringComparison.Ordinal) ? prefix : prefix + "/";
				string? pf = req.Query["grep"].FirstOrDefault();
				int plim = 200;
				if (int.TryParse(req.Query["limit"].FirstOrDefault(), out int pl) && pl > 0 && pl <= 2000)
				{
					plim = pl;
				}
				var under = content.Source.Paths(pfx, ".etc")
					.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
					.Where(x => string.IsNullOrWhiteSpace(pf) || x.Contains(pf, StringComparison.OrdinalIgnoreCase))
					.ToArray();
				return Results.Json(new { ok = true, prefix = pfx, tables = under.Length, list = under.Take(plim).ToArray() }, ServerConfig.JsonOptions);
			}
			if (string.IsNullOrWhiteSpace(system))
			{
				var all = DNF115CN.Game.Protocol.PvfSystemRegistry.SystemsOf(content)
					.Select(s => new { system = s.Name, tables = s.TableCount, prefix = s.Prefix })
					.ToArray();
				return Results.Json(new { ok = true, systems = all.Length, tables = all.Sum(x => x.tables), list = all }, ServerConfig.JsonOptions);
			}
			if (string.IsNullOrWhiteSpace(name))
			{
				string? filter = req.Query["grep"].FirstOrDefault();
				int listLimit = 20;
				if (int.TryParse(req.Query["limit"].FirstOrDefault(), out int parsedList) && parsedList > 0 && parsedList <= 2000)
				{
					listLimit = parsedList;
				}
				var names = DNF115CN.Game.Protocol.PvfSystemRegistry.NamesOf(content, system).Keys
					.Where(k => string.IsNullOrWhiteSpace(filter) || k.Contains(filter, StringComparison.OrdinalIgnoreCase))
					.OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
					.ToArray();
				return Results.Json(new { ok = true, system, tables = names.Length, sample = names.Take(listLimit).ToArray() }, ServerConfig.JsonOptions);
			}
			DNF115CN.Game.Protocol.PvfSystemRegistry.TableEntry? entry = DNF115CN.Game.Protocol.PvfSystemRegistry.TryGet(content, system, name, null);
			if (entry == null)
			{
				return Results.Json(new { ok = false, system, name, error = "table-not-found" }, ServerConfig.JsonOptions);
			}
			return Results.Json(new
			{
				ok = true,
				system = entry.System,
				name = entry.Name,
				path = entry.Path,
				sections = entry.SectionCount,
				leaves = entry.LeafCount,
				top = entry.TopLabels
			}, ServerConfig.JsonOptions);
		});
		// [api 2026-11-25] 叶子值读取口：/api/pvf/values?system=X&name=Y[&limit=N][&grep=S]
		// 只读，用来核对某张表里到底写了什么，便于按真实字段做业务。
		app.MapGet("/api/pvf/values", (Func<HttpRequest, IResult>)delegate (HttpRequest req)
		{
			DNF115CN.Game.Protocol.PvfGameContent? content = DNF115CN.Game.Protocol.PvfGameContent.Current;
			if (content == null)
			{
				return Results.Json(new { ok = false, error = "pvf-not-loaded" }, ServerConfig.JsonOptions);
			}
			string? system = req.Query["system"].FirstOrDefault();
			string? name = req.Query["name"].FirstOrDefault();
			if (string.IsNullOrWhiteSpace(system) || string.IsNullOrWhiteSpace(name))
			{
				return Results.Json(new { ok = false, error = "system-and-name-required" }, ServerConfig.JsonOptions);
			}
			int limit = 80;
			if (int.TryParse(req.Query["limit"].FirstOrDefault(), out int parsed) && parsed > 0 && parsed <= 2000)
			{
				limit = parsed;
			}
			string? grep = req.Query["grep"].FirstOrDefault();
			DNF115CN.Game.Protocol.PvfSystemRegistry.TableEntry? entry = DNF115CN.Game.Protocol.PvfSystemRegistry.TryGet(content, system, name, null);
			if (entry == null)
			{
				return Results.Json(new { ok = false, system, name, error = "table-not-found" }, ServerConfig.JsonOptions);
			}
			var leaves = DNF115CN.Game.Protocol.PvfSectionTree.Leaves(entry.Root)
				.Select(l => new { path = l.Path, values = l.Values })
				.Where(l => string.IsNullOrWhiteSpace(grep) || l.path.Contains(grep, StringComparison.OrdinalIgnoreCase))
				.ToArray();
			var shown = leaves.Take(limit).Select(l => new { path = l.path, value = string.Join("|", l.values) }).ToArray();
			return Results.Json(new
			{
				ok = true,
				system = entry.System,
				name = entry.Name,
				leaves = leaves.Length,
				shown = shown.Length,
				items = shown
			}, ServerConfig.JsonOptions);
		});
		// [api 2026-11-25] 任意前缀浏览口：/api/pvf/tree?prefix=contents/  (etc/ 之外的表也在 PVF 里)
		app.MapGet("/api/pvf/tree", (Func<HttpRequest, IResult>)delegate (HttpRequest req)
		{
			DNF115CN.Game.Protocol.PvfGameContent? content = DNF115CN.Game.Protocol.PvfGameContent.Current;
			if (content == null)
			{
				return Results.Json(new { ok = false, error = "pvf-not-loaded" }, ServerConfig.JsonOptions);
			}
			string prefix = req.Query["prefix"].FirstOrDefault() ?? "contents/";
			string suffix = req.Query["suffix"].FirstOrDefault() ?? ".etc";
			if (!prefix.EndsWith("/", StringComparison.Ordinal))
			{
				prefix += "/";
			}
			string[] paths;
			try
			{
				paths = content.Source.Paths(prefix, suffix).ToArray();
			}
			catch (Exception exPaths) when (exPaths is System.IO.InvalidDataException)
			{
				// 目录在本版 PVF 里不存在：按空结果返回，不当成接口错误
				return Results.Json(new { ok = true, prefix, suffix, tables = 0, dirs = 0, list = Array.Empty<object>(), note = "prefix-absent" }, ServerConfig.JsonOptions);
			}
			catch (Exception exPaths)
			{
				return Results.Json(new { ok = false, prefix, suffix, error = exPaths.GetType().Name + ": " + exPaths.Message }, ServerConfig.JsonOptions);
			}
			var groups = paths
				.Select(p =>
				{
					string rel = p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? p.Substring(prefix.Length) : p;
					int slash = rel.IndexOf('/');
					return slash > 0 ? rel.Substring(0, slash) : "(root)";
				})
				.GroupBy(x => x)
				.OrderByDescending(g => g.Count())
				.Select(g => new { dir = g.Key, tables = g.Count() })
				.ToArray();
			return Results.Json(new
			{
				ok = true,
				prefix,
				tables = paths.Length,
				dirs = groups.Length,
				list = groups.Take(40).ToArray()
			}, ServerConfig.JsonOptions);
		});
		// [api 2026-11-25] 文本表读取口：/api/pvf/text?path=list/event.lst[&limit=200000]
		app.MapGet("/api/pvf/text", (Func<HttpRequest, IResult>)delegate (HttpRequest req)
		{
			DNF115CN.Game.Protocol.PvfGameContent? content = DNF115CN.Game.Protocol.PvfGameContent.Current;
			if (content == null)
			{
				return Results.Json(new { ok = false, error = "pvf-not-loaded" }, ServerConfig.JsonOptions);
			}
			string? path = req.Query["path"].FirstOrDefault();
			if (string.IsNullOrWhiteSpace(path))
			{
				return Results.Json(new { ok = false, error = "path-required" }, ServerConfig.JsonOptions);
			}
			int limit = 200000;
			if (int.TryParse(req.Query["limit"].FirstOrDefault(), out int parsedText) && parsedText > 0 && parsedText <= 4000000)
			{
				limit = parsedText;
			}
			if (!content.Source.Contains(path))
			{
				return Results.Json(new { ok = false, path, error = "not-found" }, ServerConfig.JsonOptions);
			}
			string text;
			try
			{
				text = content.Source.ReadText(path);
			}
			catch (Exception ex)
			{
				return Results.Json(new { ok = false, path, error = ex.GetType().Name + ": " + ex.Message }, ServerConfig.JsonOptions);
			}
			bool truncated = text.Length > limit;
			return Results.Json(new
			{
				ok = true,
				path,
				length = text.Length,
				truncated,
				content = truncated ? text.Substring(0, limit) : text
			}, ServerConfig.JsonOptions);
		});
		// [api 2026-11-25] token 流导出：/api/pvf/tokens?path=list/event.lst&limit=200000
		// 用途：编译表（.lst/.evt）只有 token 层能读，ReadText 是乱码。
		app.MapGet("/api/pvf/tokens", (Func<HttpRequest, IResult>)delegate (HttpRequest req)
		{
			DNF115CN.Game.Protocol.PvfGameContent? content = DNF115CN.Game.Protocol.PvfGameContent.Current;
			if (content == null)
			{
				return Results.Json(new { ok = false, error = "pvf-not-loaded" }, ServerConfig.JsonOptions);
			}
			string? path = req.Query["path"].FirstOrDefault();
			if (string.IsNullOrWhiteSpace(path))
			{
				return Results.Json(new { ok = false, error = "path-required" }, ServerConfig.JsonOptions);
			}
			int limit = 20000;
			if (int.TryParse(req.Query["limit"].FirstOrDefault(), out int parsedTok) && parsedTok > 0 && parsedTok <= 500000)
			{
				limit = parsedTok;
			}
			if (!content.Source.Contains(path))
			{
				return Results.Json(new { ok = false, path, error = "not-found" }, ServerConfig.JsonOptions);
			}
			System.Collections.Generic.IReadOnlyList<DNF115CN.Pvf.PvfToken> tokens;
			try
			{
				tokens = content.Source.Read(path);
			}
			catch (Exception ex)
			{
				return Results.Json(new { ok = false, path, error = ex.GetType().Name + ": " + ex.Message }, ServerConfig.JsonOptions);
			}
			var list = new System.Collections.Generic.List<object>(Math.Min(limit, tokens.Count));
			for (int i = 0; i < tokens.Count && i < limit; i++)
			{
				DNF115CN.Pvf.PvfToken t = tokens[i];
				list.Add(new { k = t.Kind, v = t.Text ?? t.Bits.ToString() });
			}
			return Results.Json(new
			{
				ok = true,
				path,
				count = tokens.Count,
				truncated = tokens.Count > limit,
				tokens = list
			}, ServerConfig.JsonOptions);
		});
		// [api 2026-11-25] 活动奖励装载核对口：/api/activity/rewards
		app.MapGet("/api/activity/rewards", (Func<IResult>)delegate
		{
			int count = DNF115CN.Server.Hosting.ServerComposition.GenericRewardsCount;
			return Results.Json(new
			{
				ok = true,
				loaded = count >= 0,
				count
			}, ServerConfig.JsonOptions);
		});
		// [api 2026-11-25] .ctp 解析口：/api/pvf/ctp?path=...&limit=200
		// .ctp 走 PvfCtpTable(byte[]) 解析（token 通道不支持 type 4）。
        app.MapGet("/api/pvf/fatigue-use-reward", (Func<IResult>)delegate
        {
            var content = DNF115CN.Game.Protocol.PvfGameContent.Current;
            if (content is null)
                return Results.Json(new { ok = false, error = "pvf-not-loaded" }, ServerConfig.JsonOptions);
            try
            {
                var rule = content.FatigueUseReward;
                return Results.Json(new
                {
                    ok = true,
                    fingerprint = content.Source.Fingerprint,
                    script = DNF115CN.Game.Protocol.PvfFatigueUseRewardCatalog.ScriptPath,
                    rule,
                    settlementProven = false
                }, ServerConfig.JsonOptions);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException
                or DNF115CN.Pvf.PvfFormatException or ArgumentException)
            {
                return Results.Json(new { ok = false, error = ex.GetType().Name }, ServerConfig.JsonOptions);
            }
        });
        // Current authored base rules are independently inspectable before C228 settlement is proven.
        app.MapGet("/api/pvf/guild-base", (Func<IResult>)delegate
        {
            var content = DNF115CN.Game.Protocol.PvfGameContent.Current;
            if (content is null)
                return Results.Json(new { ok = false, error = "pvf-not-loaded" }, ServerConfig.JsonOptions);
            try
            {
                var rules = content.GuildBase;
                return Results.Json(new
                {
                    ok = true,
                    fingerprint = content.Source.Fingerprint,
                    script = DNF115CN.Game.Protocol.PvfGuildBaseCatalog.ScriptPath,
                    ticketItemId = DNF115CN.Game.Protocol.PvfGuildBaseCatalog.WarTicketItemId,
                    levels = rules.Levels,
                    creation = rules.Creation,
                    settlementProven = false
                }, ServerConfig.JsonOptions);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException
                or DNF115CN.Pvf.PvfFormatException or ArgumentException)
            {
                return Results.Json(new { ok = false, error = ex.GetType().Name }, ServerConfig.JsonOptions);
            }
        });
		app.MapGet("/api/pvf/ctp", (Func<HttpRequest, IResult>)delegate (HttpRequest req)
		{
			DNF115CN.Game.Protocol.PvfGameContent? content = DNF115CN.Game.Protocol.PvfGameContent.Current;
			if (content == null)
			{
				return Results.Json(new { ok = false, error = "pvf-not-loaded" }, ServerConfig.JsonOptions);
			}
			string? path = req.Query["path"].FirstOrDefault();
			if (string.IsNullOrWhiteSpace(path))
			{
				return Results.Json(new { ok = false, error = "path-required" }, ServerConfig.JsonOptions);
			}
			int limit = 200;
			if (int.TryParse(req.Query["limit"].FirstOrDefault(), out int pl) && pl > 0 && pl <= 20000)
			{
				limit = pl;
			}
			if (!content.Source.Contains(path))
			{
				return Results.Json(new { ok = false, path, error = "not-found" }, ServerConfig.JsonOptions);
			}
			DNF115CN.Pvf.PvfCtpTable table;
			try
			{
				table = new DNF115CN.Pvf.PvfCtpTable(content.Source.ReadRaw(path));
			}
			catch (Exception ex)
			{
				return Results.Json(new { ok = false, path, error = ex.GetType().Name + ": " + ex.Message }, ServerConfig.JsonOptions);
			}
			var roots = table.Roots.Select(r => new { key = r.Key, records = r.Records.Length }).ToArray();
			var recs = new System.Collections.Generic.List<object>();
			foreach (DNF115CN.Pvf.PvfCtpTable.Record rec in table.Records)
			{
				if (recs.Count >= limit)
				{
					break;
				}
				recs.Add(new
				{
					i = rec.Index,
					key = rec.Key,
					parent = rec.Parent,
					values = rec.Values.Select(v => v.Text ?? (v.Number?.ToString() ?? "")).ToArray()
				});
			}
			return Results.Json(new
			{
				ok = true,
				path,
				records = table.Records.Count,
				roots,
				items = recs
			}, ServerConfig.JsonOptions);
		});
		app.MapPost("/api/login", (Func<LoginRequest, HttpContext, IResult>)delegate(LoginRequest request, HttpContext http)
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
		});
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
		app.MapPost("/api/launch-report", (Func<LaunchReport, HttpContext, IResult>)delegate(LaunchReport report, HttpContext http)
		{
            if (report.Event == "started")
            {
                var remote = http.Connection.RemoteIpAddress;
                var local = http.Connection.LocalIpAddress;
                if (remote == null || local == null || !report.Pid.HasValue || report.Token == null || report.Account == null ||
                    !composition.NativeLogins.TryBind(accounts, report.Account, report.Token, report.Pid.Value,
                        new System.Net.IPEndPoint(remote, http.Connection.RemotePort), new System.Net.IPEndPoint(local, http.Connection.LocalPort)))
                    return Results.Json(new { ok = false, nativeLoginBound = false }, statusCode: 403);
                return Results.Json(new { ok = true, nativeLoginBound = true, pid = report.Pid.Value });
            }
			LoginSessionRecord loginSessionRecord = ((report.Token == null) ? null : accounts.FindSession(report.Token));
			if ((object)loginSessionRecord != null && report.Pid.HasValue)
			{
				// Non-start lifecycle reports do not establish authentication bindings.
			}
			accounts.RecordLaunch(loginSessionRecord?.AccountId, report.Token, report.Event, report.Pid, report.ExitCode, report.Detail);
			log.Write(LogLevel.Info, "LAUNCHER", $"事件={report.Event} 账号={report.Account ?? loginSessionRecord?.AccountName ?? "-"} pid={report.Pid?.ToString() ?? "-"} exit={report.ExitCode?.ToString() ?? "-"} {report.Detail}");
			return Results.Json(new
			{
				ok = true
			});
		});
	}
}
