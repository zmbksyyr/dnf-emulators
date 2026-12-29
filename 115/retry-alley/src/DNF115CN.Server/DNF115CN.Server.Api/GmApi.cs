using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

public static class GmApi
{
	public sealed record SendRequest(long AccountId, long CharacterId, Guid RequestId, GmMailItem[] Items);

	public sealed record CancelRequest(long AccountId, long CharacterId, long MailId);

	public sealed record CancelBatchRequest(long AccountId, long CharacterId, long[]? MailIds, bool AllPending);

	public sealed record LevelRequest(long AccountId, int Level);

	public sealed record GoldRequest(long AccountId, long Gold);

	public sealed record CashRequest(int Amount, Guid RequestId);

	public sealed record MaterialRequest(uint Item, long Count);

	public sealed record QuestRequest(long AccountId);

	private const string AssetRoot = "wwwroot/gm";

	private static readonly Dictionary<string, string> AssetTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
	{
		[".html"] = "text/html; charset=utf-8",
		[".css"] = "text/css; charset=utf-8",
		[".js"] = "text/javascript; charset=utf-8",
		[".json"] = "application/json; charset=utf-8",
		[".svg"] = "image/svg+xml",
		[".png"] = "image/png",
		[".ico"] = "image/x-icon"
	};

	private const string OnlineNotice = "已写入存档，下次进入角色生效。";

	public static bool IsLocal(HttpContext context)
	{
		IPAddress remoteIpAddress = context.Connection.RemoteIpAddress;
		if (remoteIpAddress == null || !IPAddress.IsLoopback(remoteIpAddress.IsIPv4MappedToIPv6 ? remoteIpAddress.MapToIPv4() : remoteIpAddress))
		{
			return false;
		}
		if (!IPAddress.TryParse(context.Request.Host.Host, out IPAddress address) || !IPAddress.IsLoopback(address))
		{
			return false;
		}
		string text = context.Request.Headers.Origin.ToString();
		if (text.Length != 0 && text != $"{context.Request.Scheme}://{context.Request.Host}")
		{
			return false;
		}
		return true;
	}

	public static string? ResolveAsset(string baseDirectory, string relative)
	{
		if (string.IsNullOrWhiteSpace(relative) || relative.Length > 200)
		{
			return null;
		}
		if (relative.Contains("..", StringComparison.Ordinal) || relative.Contains('\\', StringComparison.Ordinal) || relative.StartsWith('/') || relative.Split('/').Any((string segment) => segment.Length == 0))
		{
			return null;
		}
		if (relative.Any(delegate(char c)
		{
			bool flag = !char.IsAsciiLetterOrDigit(c);
			bool flag2 = flag;
			if (flag2)
			{
				bool flag3;
				switch (c)
				{
				case '-':
				case '.':
				case '/':
				case '_':
					flag3 = true;
					break;
				default:
					flag3 = false;
					break;
				}
				flag2 = !flag3;
			}
			return flag2;
		}))
		{
			return null;
		}
		if (!AssetTypes.ContainsKey(Path.GetExtension(relative)))
		{
			return null;
		}
		string fullPath = Path.GetFullPath(Path.Combine(baseDirectory, "wwwroot/gm"));
		string fullPath2 = Path.GetFullPath(Path.Combine(fullPath, relative));
		if (!fullPath2.StartsWith(fullPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
		{
			return null;
		}
		if (!File.Exists(fullPath2))
		{
			return null;
		}
		return fullPath2;
	}

	public static void Map(WebApplication app, ServerComposition composition)
	{
		RouteGroupBuilder routeGroupBuilder = app.MapGroup("/gm");
		routeGroupBuilder.AddEndpointFilter(async delegate(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
		{
			if (!IsLocal(context.HttpContext))
			{
				return Results.StatusCode(403);
			}
			if (context.HttpContext.Request.Headers.TryGetValue("X-GM-Process-Id", out var value) && value != Environment.ProcessId.ToString())
			{
				return Results.Conflict(new
				{
					error = "服务进程已变化，请重新打开角色工具。"
				});
			}
			context.HttpContext.Response.Headers.CacheControl = "no-store";
			context.HttpContext.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
			try
			{
				return await next(context);
			}
			catch (Exception ex) when (((ex is ArgumentException || ex is InvalidDataException || ex is OverflowException) ? 1 : 0) != 0)
			{
				return Results.BadRequest(new
				{
					error = ex.Message
				});
			}
			catch (InvalidOperationException ex2)
			{
				return Results.Conflict(new
				{
					error = ex2.Message
				});
			}
		});
		routeGroupBuilder.AddEndpointFilter(async delegate(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
		{
			if ((HttpMethods.IsGet(context.HttpContext.Request.Method) || HttpMethods.IsHead(context.HttpContext.Request.Method)) && !context.HttpContext.Request.Path.StartsWithSegments("/gm/tool"))
			{
				return await next(context);
			}
			SemaphoreSlim gate = composition.GameDispatcher.OperationGate;
			if (gate != null)
			{
				await gate.WaitAsync(context.HttpContext.RequestAborted);
			}
			try
			{
				string text3 = context.HttpContext.Request.Path.Value ?? "";
				RouteValueDictionary routeValues = context.HttpContext.Request.RouteValues;
				long.TryParse(Convert.ToString(routeValues.GetValueOrDefault("characterId")), out var targetCharacter);
				long.TryParse(Convert.ToString(routeValues.GetValueOrDefault("accountId")), out var targetAccount);
				bool mutatesCharacter = text3.StartsWith("/gm/characters/", StringComparison.OrdinalIgnoreCase);
				bool mutatesAccount = (targetAccount > 0 && (text3.TrimEnd('/').EndsWith("/progress", StringComparison.OrdinalIgnoreCase) || text3.TrimEnd('/').EndsWith("/honor", StringComparison.OrdinalIgnoreCase))) || text3.EndsWith("/material") || text3.Contains("/cargo/");
				if (composition.Sessions.All().Any((LogicalSession s) => s.AttachedConnections > 0 && s.SelectedCharacterId.HasValue && ((mutatesCharacter && (targetCharacter == 0L || s.SelectedCharacterId == targetCharacter)) || (mutatesAccount && (targetAccount == 0L || s.AccountId == targetAccount)))))
				{
					return Results.Conflict(new
					{
						error = "请先让角色返回选角或退出游戏，再修改角色存档。"
					});
				}
				return await next(context);
			}
			finally
			{
				gate?.Release();
			}
		});
		GmToolApi.Map(routeGroupBuilder, composition);
		GmDungeonRulesApi.Map(routeGroupBuilder, composition);
		GmDropRulesApi.Map(routeGroupBuilder, composition);
		GmActivitiesApi.Map(routeGroupBuilder, composition);
		GmSocialApi.Map(routeGroupBuilder, composition);
		GmEliteTeamApi.Map(routeGroupBuilder, composition);
		GmAuraTravelApi.Map(routeGroupBuilder, composition);
		GmTownPatrolApi.Map(routeGroupBuilder, composition);
        GmAvatarPolicyApi.Map(routeGroupBuilder, composition);
		string baseDirectory = AppContext.BaseDirectory;
		IResult ConsoleHome()
		{
			string text3 = ResolveAsset(baseDirectory, "index.html");
			return (text3 != null) ? Results.File(text3, AssetTypes[".html"]) : Results.Problem("缺少管理台页面 wwwroot/gm/index.html，请重新构建或发布服务端。", null, 500);
		}
		routeGroupBuilder.MapGet("", (Func<IResult>)ConsoleHome);
		routeGroupBuilder.MapGet("/index.html", (Func<IResult>)ConsoleHome);
		routeGroupBuilder.MapGet("/ui/{**path}", (Func<string, IResult>)delegate(string path)
		{
			string text3 = ResolveAsset(baseDirectory, path);
			return (text3 != null) ? Results.File(text3, AssetTypes[Path.GetExtension(text3)]) : Results.NotFound();
		});
		routeGroupBuilder.MapGet("/capabilities", (Func<IResult>)(() => Results.Json(new
		{
			items = GmCapabilities.All.Select((GmCapability c) => new { c.Key, c.Group, c.Label, c.Method, c.Route, c.Implemented, c.Note }),
			console = (composition.Console != null),
			mail = (composition.Mail != null),
			content = (composition.Console?.HasContent ?? false),
			strings = (composition.Console?.HasStrings ?? false),
			stringEntries = (composition.Console?.StringCount ?? 0),
			index = (composition.Console?.HasIndex ?? false),
			indexItems = (composition.Console?.IndexCount ?? 0),
			icons = (composition.Console?.HasIcons ?? false),
			iconSheets = (composition.Console?.IconSheets ?? 0),
			amplification = (composition.Mail?.HasAmplification ?? false),
			amplificationMinimumLevel = (composition.Mail?.AmplificationMinimumLevel ?? 0),
			forging = (composition.Mail?.HasForging ?? false),
			forgingMaximum = (composition.Mail?.ForgingMaximum ?? 0),
			amplificationOptions = Enumerable.Select(composition.Mail?.AmplificationOptions ?? Array.Empty<(byte, string)>(), ((byte Option, string Name) o) => new
			{
				Option = o.Option,
				Name = o.Name,
				Label = (composition.Console?.AmplifyOptionName(o.Name) ?? o.Name)
			}),
			administration = (composition.Administration != null),
			experienceTable = (composition.Administration?.HasExperienceTable ?? false),
			questChain = (composition.Administration?.HasQuestChain ?? false),
			maximumLevel = (byte)150,
			sharedMaterials = SqliteAccountMaterialStore.ItemIds,
			professions = composition.Administration?.ProfessionNames(),
			pvf = composition.Content?.Source.Fingerprint,
			schema = composition.SchemaVersion,
			database = Path.GetFileName(composition.Database.DatabasePath)
		})));
        var collections = new Cn115GmCollections(composition.Database);
        static IResult CollectionView<T>(Cn115GmCollections.Result<T> result) where T : class
        {
            if (!result.Owner) return Results.NotFound(new { error="未找到归属该账号的角色。" });
            if (result.Data == null) return Results.Json(new { error="存档尚未启用该模块，未执行初始化。" },statusCode:503);
            return Results.Json(result.Data);
        }
        routeGroupBuilder.MapGet("/characters/{characterId:long}/titlebook", (long characterId, long accountId) =>
            CollectionView(collections.Titles(accountId,characterId)));
        routeGroupBuilder.MapGet("/characters/{characterId:long}/achievements", (long characterId, long accountId) =>
            CollectionView(collections.Achievements(accountId,characterId)));
		routeGroupBuilder.MapGet("/characters/{characterId:long}/progression", (Func<long, long, IResult>)delegate(long characterId, long accountId)
		{
			Cn115GmAdministration administration = composition.Administration;
			return (administration == null) ? Results.StatusCode(503) : Results.Json(administration.Progression(accountId, characterId));
		});
		routeGroupBuilder.MapGet("/characters/{characterId:long}/stats", (Func<long, long, IResult>)delegate(long characterId, long accountId)
		{
			Cn115GmAdministration administration = composition.Administration;
			return (administration == null) ? Results.StatusCode(503) : Results.Json(administration.Progression(accountId, characterId));
		});
		foreach (string accountAction in new[] { "progress", "honor" })
        {
            routeGroupBuilder.MapPost("/accounts/{accountId:long}/" + accountAction,
                (HttpRequest http, long accountId, GmProgressionRequest request) =>
                    http.HasJsonContentType() && accountId > 0 && accountId == request.AccountId && request.CharacterId > 0
                    ? Administration(composition, admin => admin.ApplyProgression(request.CharacterId, accountAction, request)) : Results.BadRequest());
        }
        string[] array = new string[12] { "name", "expertjob", "guild-honor", "oath", "growtype", "unlock-special-slots", "add-sp", "add-customization", "complete-main-quests", "complete-quest", "inventory-delete", "mail-delete" };
		foreach (string text in array)
		{
			string operation = text;
			routeGroupBuilder.MapPost("/characters/{characterId:long}/" + operation, (Func<HttpRequest, long, GmProgressionRequest, IResult>)((HttpRequest http, long characterId, GmProgressionRequest request) => http.HasJsonContentType() ? Administration(composition, (Cn115GmAdministration admin) => admin.ApplyProgression(characterId, operation, request)) : Results.BadRequest()));
		}
		routeGroupBuilder.MapGet("/accounts/{accountId:long}/cargo", (Func<long, long, IResult>)delegate(long accountId, long characterId)
		{
			Cn115GmAdministration administration = composition.Administration;
			return (administration == null) ? Results.StatusCode(503) : Results.Json(administration.StorageView(accountId, characterId));
		});
		string[] array2 = new string[4] { "capacity", "gold", "sort", "move" };
		foreach (string text2 in array2)
		{
			string operation2 = text2;
			routeGroupBuilder.MapPost("/accounts/{accountId:long}/cargo/" + operation2, (Func<HttpRequest, long, GmStorageRequest, IResult>)((HttpRequest http, long accountId, GmStorageRequest request) => http.HasJsonContentType() ? Administration(composition, (Cn115GmAdministration admin) => admin.ApplyStorage(accountId, operation2, request)) : Results.BadRequest()));
		}
		foreach (GmCapability item in GmCapabilities.Unimplemented)
		{
			GmCapability entry = item;
			routeGroupBuilder.MapMethods(entry.Route, new global::_003C_003Ez__ReadOnlySingleElementList<string>(entry.Method), (Func<IResult>)(() => Results.Json(new
			{
				Key = entry.Key,
				Label = entry.Label,
				implemented = false,
				error = "115CN 服务端尚未实现该用例：" + entry.Label,
				Note = entry.Note
			}, (JsonSerializerOptions?)null, (string?)null, (int?)501)));
		}
		routeGroupBuilder.MapGet("/accounts", (Func<IResult>)(() => Console(composition, (Cn115GmConsole console) => Results.Json(console.Accounts()))));
		routeGroupBuilder.MapGet("/characters", (Func<long?, IResult>)((long? accountId) => Console(composition, (Cn115GmConsole console) => Results.Json(console.Characters(accountId ?? (-1))))));
		routeGroupBuilder.MapGet("/characters/{characterId:long}/inventory", (Func<long, long, IResult>)((long characterId, long accountId) => Console(composition, (Cn115GmConsole console) => ((object)console.Character(accountId, characterId) != null) ? Results.Json(console.Inventory(accountId, characterId)) : Results.NotFound())));
		routeGroupBuilder.MapGet("/characters/{characterId:long}/quests", (Func<long, long, IResult>)((long characterId, long accountId) => Console(composition, (Cn115GmConsole console) => ((object)console.Character(accountId, characterId) != null) ? Results.Json(console.Quests(accountId, characterId)) : Results.NotFound())));
		routeGroupBuilder.MapGet("/items", (Func<string, IResult>)((string q) => Console(composition, (Cn115GmConsole console) => Results.Json(console.Search(q)))));
		routeGroupBuilder.MapGet("/items/categories", (Func<IResult>)(() => Console(composition, (Cn115GmConsole console) => Results.Json(console.Categories()))));
		routeGroupBuilder.MapGet("/items/browse", (Func<string, string, string, int?, int?, int?, int?, string, int?, int?, IResult>)((string? q, string? kind, string? type, int? rarity, int? minLevel, int? maxLevel, int? setIndex, string? job, int? limit, int? offset) => Console(composition, (Cn115GmConsole console) => (!console.HasIndex) ? Results.Problem("PVF物品索引尚未加载。", null, 503) : Results.Json(console.Browse(new ItemIndexFilter(q, kind, type, rarity, minLevel.GetValueOrDefault(), maxLevel.GetValueOrDefault(), setIndex, null, job), limit ?? 50, offset.GetValueOrDefault())))));
		routeGroupBuilder.MapGet("/items/{item:long}/icon", (Func<long, HttpContext, IResult>)((long item, HttpContext http) => Console(composition, delegate(Cn115GmConsole console)
		{
			if (!console.HasIcons)
			{
				return Results.Problem("图标需要图标包（iconPackPath），当前未加载。", null, 503);
			}
			if ((item > 0 && item <= uint.MaxValue) || 1 == 0)
			{
				byte[] array3 = console.Icon((uint)item);
				if (array3 != null)
				{
					http.Response.Headers.CacheControl = "private, max-age=86400";
					return Results.File(array3, "image/png");
				}
			}
			return Results.NoContent();
		})));
		routeGroupBuilder.MapGet("/items/{item:long}/preview", (Func<long, IResult>)((long item) => Console(composition, delegate(Cn115GmConsole console)
		{
			if (!console.HasIndex)
			{
				return Results.Problem("PVF物品索引尚未加载。", null, 503);
			}
			if ((item <= 0 || item > uint.MaxValue) ? true : false)
			{
				return Results.BadRequest();
			}
			GmItemPreview gmItemPreview = console.Preview((uint)item);
			return ((object)gmItemPreview == null) ? Results.NotFound() : Results.Json(gmItemPreview);
		})));
		routeGroupBuilder.MapGet("/items/{item:long}/package", (Func<long, IResult>)((long item) => Console(composition, delegate(Cn115GmConsole console)
		{
			if (!console.HasIndex)
			{
				return Results.Problem("礼包组成需要物品索引（itemIndexPath），当前未加载。", null, 503);
			}
			if ((item <= 0 || item > uint.MaxValue) ? true : false)
			{
				return Results.BadRequest();
			}
			IReadOnlyList<GmPackageGroup> readOnlyList = console.Package((uint)item);
			return (readOnlyList.Count != 0) ? Results.Json(readOnlyList) : Results.NotFound(new
			{
				error = "这件物品没有可提取的礼包组成。"
			});
		})));
		routeGroupBuilder.MapGet("/items/{item:long}/containers", (Func<long, IResult>)((long item) => Console(composition, delegate(Cn115GmConsole console)
		{
			if (!console.HasIndex)
			{
				return Results.Problem("所属礼包查询需要物品索引（itemIndexPath），当前未加载。", null, 503);
			}
			return ((item <= 0 || item > uint.MaxValue) ? true : false) ? Results.BadRequest() : Results.Json(console.Containers((uint)item));
		})));
		routeGroupBuilder.MapGet("/items/{item:long}/set", (Func<long, int?, int?, IResult>)((long item, int? limit, int? offset) => Console(composition, delegate(Cn115GmConsole console)
		{
			if (!console.HasIndex)
			{
				return Results.Problem("同组装扮查询需要物品索引（itemIndexPath），当前未加载。", null, 503);
			}
			if ((item <= 0 || item > uint.MaxValue) ? true : false)
			{
				return Results.BadRequest();
			}
			GmBrowsePage gmBrowsePage = console.Set((uint)item, limit ?? 60, offset.GetValueOrDefault());
			return (gmBrowsePage.Total != 0) ? Results.Json(gmBrowsePage) : Results.NotFound(new
			{
				error = "这件物品没有 [part set index]，没有同组装扮。"
			});
		})));
		routeGroupBuilder.MapGet("/items/{item:long}/custom-options", (Func<long, IResult>)((long item) => Mail(composition, (Cn115Mail mail) => ((item > 0 && item <= uint.MaxValue) || 1 == 0) ? Results.Json(mail.CustomOptions((uint)item)) : Results.BadRequest())));
		routeGroupBuilder.MapGet("/mail", (Func<long, long, IResult>)((long accountId, long characterId) => Mail(composition, delegate(Cn115Mail mail)
		{
			IReadOnlyList<StoredMail> source = mail.List(accountId, characterId);
			Cn115GmConsole console = composition.Console;
			IReadOnlyDictionary<uint, string> readOnlyDictionary2;
			if (console == null)
			{
				IReadOnlyDictionary<uint, string> readOnlyDictionary = new Dictionary<uint, string>();
				readOnlyDictionary2 = readOnlyDictionary;
			}
			else
			{
				readOnlyDictionary2 = console.Names(source.Select((StoredMail m) => m.Attachment.Item).ToArray());
			}
			IReadOnlyDictionary<uint, string> names = readOnlyDictionary2;
			return Results.Json(source.Select((StoredMail m) => new
			{
				Id = m.Id,
				Item = m.Attachment.Item,
				Quantity = m.Attachment.Quantity,
				Sender = m.Sender,
				CreatedAt = m.CreatedAt,
				ExpiresAt = m.ExpiresAt,
				Status = m.Status,
				Name = names.GetValueOrDefault(m.Attachment.Item, m.Attachment.Item.ToString())
			}));
		})));
		routeGroupBuilder.MapPost("/mail", (Func<HttpRequest, SendRequest, IResult>)((HttpRequest http, SendRequest request) => Mail(composition, delegate(Cn115Mail mail)
		{
			if (!http.HasJsonContentType() || request.Items == null)
			{
				return Results.BadRequest();
			}
			return (!mail.Send(request.AccountId, request.CharacterId, request.RequestId, request.Items)) ? Results.NotFound() : Results.Ok(new { request.RequestId });
		})));
		routeGroupBuilder.MapPost("/mail/cancel", (Func<HttpRequest, CancelRequest, IResult>)((HttpRequest http, CancelRequest request) => Mail(composition, delegate(Cn115Mail mail)
		{
			if (!http.HasJsonContentType())
			{
				return Results.BadRequest();
			}
			return (!mail.Cancel(request.AccountId, request.CharacterId, request.MailId)) ? Results.Conflict() : Results.Ok();
		})));
		routeGroupBuilder.MapPost("/mail/cancel-batch", (Func<HttpRequest, CancelBatchRequest, IResult>)((HttpRequest http, CancelBatchRequest request) => (!http.HasJsonContentType()) ? Results.BadRequest() : Administration(composition, (Cn115GmAdministration admin) => (!request.AllPending) ? admin.CancelMail(request.AccountId, request.CharacterId, request.MailIds ?? Array.Empty<long>()) : admin.CancelAllPendingMail(request.AccountId, request.CharacterId))));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/level", (Func<HttpRequest, long, LevelRequest, IResult>)((HttpRequest http, long characterId, LevelRequest request) => (!http.HasJsonContentType()) ? Results.BadRequest() : Administration(composition, (Cn115GmAdministration admin) => admin.SetLevel(request.AccountId, characterId, request.Level))));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/gold", (Func<HttpRequest, long, GoldRequest, IResult>)((HttpRequest http, long characterId, GoldRequest request) => (!http.HasJsonContentType()) ? Results.BadRequest() : Administration(composition, (Cn115GmAdministration admin) => admin.SetGold(request.AccountId, characterId, request.Gold))));
		routeGroupBuilder.MapPost("/accounts/{accountId:long}/cash", (Func<HttpRequest, long, CashRequest, IResult>)((HttpRequest http, long accountId, CashRequest request) => (!http.HasJsonContentType()) ? Results.BadRequest() : Administration(composition, (Cn115GmAdministration admin) => admin.CreditCash(accountId, request.Amount, request.RequestId))));
		routeGroupBuilder.MapPost("/accounts/{accountId:long}/material", (Func<HttpRequest, long, MaterialRequest, IResult>)((HttpRequest http, long accountId, MaterialRequest request) => (!http.HasJsonContentType()) ? Results.BadRequest() : Administration(composition, (Cn115GmAdministration admin) => admin.SetSharedMaterial(accountId, request.Item, request.Count))));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/quests/{quest:int}/accept", (Func<HttpRequest, long, int, QuestRequest, IResult>)delegate(HttpRequest http, long characterId, int quest, QuestRequest request)
		{
			bool flag = !http.HasJsonContentType();
			bool flag2 = flag;
			if (!flag2)
			{
				bool flag3 = ((quest <= 0 || quest >= 65535) ? true : false);
				flag2 = flag3;
			}
			return flag2 ? Results.BadRequest() : Administration(composition, (Cn115GmAdministration admin) => admin.AcceptQuest(request.AccountId, characterId, (ushort)quest));
		});
		routeGroupBuilder.MapPost("/characters/{characterId:long}/quests/{quest:int}/ready", (Func<HttpRequest, long, int, QuestRequest, IResult>)delegate(HttpRequest http, long characterId, int quest, QuestRequest request)
		{
			bool flag = !http.HasJsonContentType();
			bool flag2 = flag;
			if (!flag2)
			{
				bool flag3 = ((quest <= 0 || quest >= 65535) ? true : false);
				flag2 = flag3;
			}
			return flag2 ? Results.BadRequest() : Administration(composition, (Cn115GmAdministration admin) => admin.MarkQuestReady(request.AccountId, characterId, (ushort)quest));
		});
	}

	private static IResult Administration(ServerComposition composition, Func<Cn115GmAdministration, GmWriteResult> handler)
	{
		Cn115GmAdministration administration = composition.Administration;
		if (administration == null)
		{
			return Results.Problem("管理写入需要角色存档服务，当前配置未启用。", null, 503);
		}
		GmWriteResult gmWriteResult = handler(administration);
		if (!gmWriteResult.Ok)
		{
			return Results.BadRequest(new
			{
				ok = false,
				error = gmWriteResult.Error
			});
		}
		return Results.Json(new
		{
			ok = true,
			Detail = gmWriteResult.Detail,
			notice = "已写入存档，下次进入角色生效。"
		});
	}

	private static IResult Console(ServerComposition composition, Func<Cn115GmConsole, IResult> handler)
	{
		Cn115GmConsole console = composition.Console;
		if (console == null)
		{
			return Results.Problem("管理台只读视图需要角色存档服务，当前配置未启用。", null, 503);
		}
		return handler(console);
	}

	private static IResult Mail(ServerComposition composition, Func<Cn115Mail, IResult> handler)
	{
		Cn115Mail mail = composition.Mail;
		if (mail == null)
		{
			return Results.Problem("邮件发放需要物品运行时（itemRuntimeEnabled），当前配置未启用。", null, 503);
		}
		return handler(mail);
	}
}
