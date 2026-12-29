using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Server.Diagnostics;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace DNF115CN.Server.Api;

public static class GmV18Host
{
	public const int DefaultPort = 7002;

	private static readonly string[] JobKeys = new string[18]
	{
		"[swordman]", "[fighter]", "[gunner]", "[mage]", "[priest]", "[at gunner]", "[thief]", "[at fighter]", "[at mage]", "[demonic swordman]",
		"[creator mage]", "[at swordman]", "[knight]", "[demonic lancer]", "[at priest]", "[gun blader]", "[archer]", "[imperial knight]"
	};

	private static readonly Dictionary<string, string> StackableTypeLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
	{
		["[booster]"] = "礼盒 / 礼包",
		["[booster selection]"] = "自选礼盒",
		["[booster random]"] = "随机礼盒",
		["[waste]"] = "消耗品",
		["[material]"] = "材料",
		["[material expert job]"] = "副职业材料",
		["[enchant waste]"] = "附魔宝珠 / 卡片",
		["[avatar emblem]"] = "装扮徽章",
		["[rune]"] = "护石 / 符文",
		["[recipe]"] = "设计图 / 配方",
		["[etc]"] = "杂物 / 其他",
		["[usable cera package]"] = "点券礼包",
		["[cera package]"] = "商城礼包",
		["[cera booster]"] = "商城礼盒",
		["[upgradable legacy]"] = "强化 / 增幅券",
		["[town and dungeon]"] = "城镇与副本消耗品",
		["[quest]"] = "任务物品",
		["[expert town potion]"] = "副职业药水",
		["[auto enchant]"] = "自动附魔宝珠",
		["[compass]"] = "未央司南",
		["[contract]"] = "契约道具",
		["[dye]"] = "染色剂",
		["[coupon]"] = "兑换券",
		["[feed]"] = "宠物饲料",
		["[creature]"] = "宠物道具",
		["[gold kaleido]"] = "品级调整箱",
		["[teleport potion]"] = "瞬移药剂"
	};

	private static readonly JsonSerializerOptions WebJson = new JsonSerializerOptions(JsonSerializerDefaults.Web)
	{
		PropertyNameCaseInsensitive = true
	};

	private static bool _quickRoomEnabled = true;

	public static WebApplication Build(ServerComposition c, int port = 7002)
	{
		string text = Path.Combine(AppContext.BaseDirectory, "wwwroot", "gm-v18");
		Directory.CreateDirectory(text);
		WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder(new WebApplicationOptions
		{
			ContentRootPath = AppContext.BaseDirectory,
			WebRootPath = text
		});
		webApplicationBuilder.Logging.ClearProviders();
		webApplicationBuilder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning);
		webApplicationBuilder.WebHost.ConfigureKestrel((KestrelServerOptions kestrel) =>
		{
			kestrel.Limits.MaxRequestBodySize = 4 * 1024 * 1024;
			kestrel.Listen(IPAddress.Loopback, port);
		});
		GmPlayerAccess.Configure(webApplicationBuilder.Services);
		WebApplication webApplication = webApplicationBuilder.Build();
		webApplication.Use(async (HttpContext ctx, Func<Task> next) =>
		{
			IPAddress remoteIpAddress = ctx.Connection.RemoteIpAddress;
			if (remoteIpAddress == null || !IPAddress.IsLoopback(remoteIpAddress.IsIPv4MappedToIPv6 ? remoteIpAddress.MapToIPv4() : remoteIpAddress))
			{
				ctx.Response.StatusCode = 403;
			}
			else
			{
				string host = ctx.Request.Host.Host;
				if (!string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) && (!IPAddress.TryParse(host, out IPAddress address) || !IPAddress.IsLoopback(address)))
				{
					ctx.Response.StatusCode = 403;
				}
				else
				{
					string text2 = ctx.Request.Headers.Origin.ToString();
					if (text2.Length != 0 && !string.Equals(text2, $"{ctx.Request.Scheme}://{ctx.Request.Host}", StringComparison.OrdinalIgnoreCase))
					{
						ctx.Response.StatusCode = 403;
					}
					else
					{
						ctx.Response.Headers.CacheControl = "no-store";
						ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
						ctx.Response.Headers["X-Frame-Options"] = "DENY";
						await next();
					}
				}
			}
		});
		FileExtensionContentTypeProvider fileExtensionContentTypeProvider = new FileExtensionContentTypeProvider();
		fileExtensionContentTypeProvider.Mappings[".gz"] = "application/gzip";
		PhysicalFileProvider fileProvider = new PhysicalFileProvider(text);
		GmPlayerAccess.Map(webApplication, c, text);
		webApplication.UseStaticFiles(new StaticFileOptions
		{
			RequestPath = "/gm/ui/v2",
			FileProvider = fileProvider,
			ContentTypeProvider = fileExtensionContentTypeProvider
		});
		MapCoreRoutes(webApplication, c);
		MapCharacterRoutes(webApplication, c);
		MapItemRoutes(webApplication, c);
		MapRulesAndActivitiesRoutes(webApplication, c);
		MapWardrobeRoutes(webApplication, c);
		GmV18Graduation.Map(webApplication, c);
		CdkApi.MapAdmin(webApplication, c);
		return webApplication;
	}

	private static void MapCoreRoutes(WebApplication app, ServerComposition c)
	{
		app.MapGet("/api/status", (Func<IResult>)(() => Results.Json(StatusPayload())));
		app.MapGet("/api/reconnect", (Func<IResult>)(() => Results.Json(StatusPayload())));
		app.MapGet("/api/setup", (Func<IResult>)(() => Results.Json(new
		{
			configured = true,
			launcherManaged = true,
			clientDirectory = (c.Config.ClientDirectory ?? ""),
			serverAddress = $"http://127.0.0.1:{c.Config.HttpPort}",
			serverRoot = c.Config.BaseDirectory,
			databasePath = c.Database.DatabasePath
		})));
		app.MapPost("/api/setup", (Func<IResult>)(() => Results.Json(new
		{
			ok = true,
			configured = true
		})));
		app.MapGet("/api/connection/diagnose", (Func<IResult>)(() =>
		{
			string[] failed = Array.Empty<string>();
			object[] array = new object[4]
			{
				new
				{
					name = "本机服务端进程",
					status = "ok",
					detail = $"PID {Environment.ProcessId} 运行中"
				},
				new
				{
					name = "角色存档数据库",
					status = "ok",
					detail = c.Database.DatabasePath
				},
				null,
				null
			};
			Cn115GmConsole? console = c.Console;
			array[2] = new
			{
				name = "PVF 物品索引",
				status = ((console != null && console.HasIndex) ? "ok" : "warn"),
				detail = $"{c.Console?.IndexCount ?? 0} 条物品"
			};
			Cn115GmConsole? console2 = c.Console;
			array[3] = new
			{
				name = "图标渲染引擎",
				status = ((console2 != null && console2.HasIcons) ? "ok" : "warn"),
				detail = $"{c.Console?.IconSheets ?? 0} 张图标表"
			};
			return Results.Json(new
			{
				summary = "内置 GM 连接正常",
				time = 2,
				failed = failed,
				steps = array
			});
		}));
		app.MapGet("/api/resource-progress", (Func<IResult>)(() => Results.Json(new
		{
			state = "complete",
			stage = "就绪",
			completed = (c.Console?.IndexCount ?? 1),
			total = (c.Console?.IndexCount ?? 1)
		})));
		app.MapPost("/api/resource-progress/retry", (Func<IResult>)(() => Results.Json(new
		{
			ok = true,
			state = "complete"
		})));
		app.MapGet("/api/quick-room/status", (Func<IResult>)(() => Results.Json(QuickRoomStatusPayload())));
		app.MapPost("/api/quick-room/toggle", (Func<HttpRequest, CancellationToken, Task<IResult>>)(async (HttpRequest req, CancellationToken ct) =>
		{
			var (jsonObject, text) = await ReadOptionalStrictJsonObjectAsync(req, ct);
			if (text != null)
			{
				return Results.BadRequest(new
				{
					ok = false,
					error = text
				});
			}
			if (jsonObject != null && jsonObject.TryGetPropertyValue("enabled", out JsonNode jsonNode) && jsonNode != null)
			{
				if (!(jsonNode is JsonValue jsonValue) || !jsonValue.TryGetValue<bool>(out var value))
				{
					return Results.BadRequest(new
					{
						ok = false,
						error = "enabled 字段必须为布尔值。"
					});
				}
				_quickRoomEnabled = value;
			}
			else
			{
				_quickRoomEnabled = !_quickRoomEnabled;
			}
			return Results.Json(new
			{
				ok = true,
				enabled = _quickRoomEnabled,
				status = QuickRoomStatusPayload(),
				message = (_quickRoomEnabled ? "快速换房开关已开启。" : "快速换房开关已关闭。")
			});
		}));
		object QuickRoomStatusPayload()
		{
			return new
			{
				enabled = _quickRoomEnabled,
				serverReady = (c.GmQuickRoom != null),
				available = (c.GmQuickRoom != null),
				message = ((c.GmQuickRoom != null) ? "快速换房服务已就绪" : "服务端未启用快速换房")
			};
		}
		object StatusPayload()
		{
			return new
			{
				configured = true,
				needsServerSetup = false,
				serverRunning = true,
				databaseAvailable = true,
				onlineMailReady = (c.Mail != null),
				onlineAdminReady = (c.Administration != null),
				launcherManaged = true,
				clientDirectory = (c.Config.ClientDirectory ?? ""),
				serverAddress = $"http://127.0.0.1:{c.Config.HttpPort}",
				databasePath = c.Database.DatabasePath
			};
		}
	}

	private static void MapCharacterRoutes(WebApplication app, ServerComposition c)
	{
		app.MapGet("/api/characters", (Func<HttpContext, IResult>)((HttpContext http) =>
		{
			Cn115GmConsole console = c.Console;
			Cn115GmAdministration admin = c.Administration;
			if (console == null || admin == null)
			{
				return Results.StatusCode(503);
			}
			Dictionary<long, GmAccountSummary> accMap = console.Accounts().ToDictionary((GmAccountSummary a) => a.AccountId, (GmAccountSummary a) => a);
			var data = console.Characters(GmPlayerAccess.AccountId(http)).Select((GmCharacterSummary row) =>
			{
				accMap.TryGetValue(row.AccountId, out var value);
				string revision = "";
				try
				{
					revision = admin.ToolSnapshot(row.AccountId, row.CharacterId).Revision;
				}
				catch
				{
				}
				return new
				{
					id = row.CharacterId,
					accountId = row.AccountId,
					accountName = (value?.AccountName ?? row.AccountId.ToString()),
					name = row.Name,
					classId = row.Job,
					level = row.Level,
					gold = row.Gold,
					cera = (value?.CashBalance ?? 0),
					growth = row.Growth,
					tutorialCompleted = row.TutorialCompleted,
					needsTutorialRepair = row.Level > 2 && !row.TutorialCompleted,
					revision = revision
				};
			}).ToArray();
			return Results.Json(data);
		}));
		app.MapGet("/api/accounts/list", (Func<HttpContext, IResult>)((HttpContext http) =>
		{
			Cn115GmConsole console = c.Console;
			if (console == null)
			{
				return Results.StatusCode(503);
			}
			Dictionary<long, string[]> charsByAcc = (from ch in console.Characters(GmPlayerAccess.AccountId(http))
				group ch by ch.AccountId).ToDictionary((IGrouping<long, GmCharacterSummary> g) => g.Key, (IGrouping<long, GmCharacterSummary> g) => g.Select((GmCharacterSummary ch) => ch.Name).ToArray());
			long owner = GmPlayerAccess.AccountId(http);
			var accounts = (from a in console.Accounts()
				where a.AccountId == owner
				select new
				{
					accountId = a.AccountId,
					accountName = a.AccountName,
					characterCount = a.Characters,
					characters = charsByAcc.GetValueOrDefault(a.AccountId, Array.Empty<string>()),
					cashBalance = a.CashBalance
				}).ToArray();
			return Results.Json(new
			{
				ok = true,
				accounts = accounts
			});
		}));
		app.MapPost("/api/accounts/{accountId:long}/delete", (Func<long, CancellationToken, Task<IResult>>)(async (long accountId, CancellationToken ct) =>
		{
			Cn115GmAdministration admin = c.Administration;
			Cn115GmConsole console = c.Console;
			if (admin == null || console == null)
			{
				return Results.StatusCode(503);
			}
			return IsAccountInGame(c, accountId) ? Results.Conflict(new
			{
				ok = false,
				error = "该账号下有角色在线，请先退回选角界面。"
			}) : (await WithGateAsync(c, ct, () =>
			{
				if (IsAccountInGame(c, accountId))
				{
					return Results.Conflict(new
					{
						ok = false,
						error = "该账号下有角色在线，请先退回选角界面。"
					});
				}
				IReadOnlyList<GmCharacterSummary> readOnlyList = console.Characters(accountId);
				string backup = GmV18Graduation.BackupDatabase(c.Database.DatabasePath);
				foreach (GmCharacterSummary item6 in readOnlyList)
				{
					if (!admin.ToolDeleteCharacter(accountId, item6.CharacterId, item6.Name))
					{
						return Results.Conflict(new
						{
							ok = false,
							error = "角色「" + item6.Name + "」仍在未结束副本中，暂不能删除账号。"
						});
					}
				}
				SqliteConnection val = c.Database.Open();
				try
				{
					SqliteTransaction val2 = val.BeginTransaction(false);
					try
					{
						SqliteCommand val3 = val.CreateCommand();
						try
						{
							val3.Transaction = val2;
							((DbCommand)(object)val3).CommandText = "DELETE FROM account WHERE account_id=$aid";
							val3.Parameters.AddWithValue("$aid", (object)accountId);
							int num = ((DbCommand)(object)val3).ExecuteNonQuery();
							((DbTransaction)(object)val2).Commit();
							return (num > 0) ? Results.Json(new
							{
								ok = true,
								message = $"已删除账号 {accountId} 及其 {readOnlyList.Count} 个角色。",
								backup = backup
							}) : Results.NotFound(new
							{
								ok = false,
								error = "账号不存在。"
							});
						}
						finally
						{
							((IDisposable)val3)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val2)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val)?.Dispose();
				}
			}));
		}));
		app.MapGet("/api/characters/{characterId:long}/online-state", (Func<long, IResult>)((long characterId) =>
		{
			long num = ResolveAccountId(c, characterId);
			bool online = num > 0 && IsCharacterInGame(c, num, characterId);
			return Results.Json(new
			{
				online = online,
				characterId = characterId,
				accountId = num
			});
		}));
		app.MapGet("/api/characters/{characterId:long}/progress", (Func<long, IResult>)((long characterId) =>
		{
			Cn115GmAdministration administration = c.Administration;
			if (administration == null)
			{
				return Results.StatusCode(503);
			}
			long num = ResolveAccountId(c, characterId);
			if (num <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			bool online = IsAccountInGame(c, num);
			return Results.Json(administration.ToolProgress(num, characterId, online));
		}));
		app.MapGet("/api/characters/{characterId:long}/career", (Func<long, IResult>)((long characterId) =>
		{
			Cn115GmConsole console = c.Console;
			long num = ResolveAccountId(c, characterId);
			if (console == null || num <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			GmCharacterSummary gmCharacterSummary = console.Character(num, characterId);
			return (gmCharacterSummary == null) ? Results.NotFound(new
			{
				error = "未找到该角色。"
			}) : Results.Json(new
			{
				id = gmCharacterSummary.CharacterId,
				job = gmCharacterSummary.Job,
				growth = gmCharacterSummary.Growth,
				level = gmCharacterSummary.Level,
				name = gmCharacterSummary.Name
			});
		}));
		app.MapGet("/api/characters/{characterId:long}/inventory", (Func<long, IResult>)((long characterId) =>
		{
			Cn115GmConsole console = c.Console;
			Cn115GmAdministration administration = c.Administration;
			if (console == null || administration == null)
			{
				return Results.StatusCode(503);
			}
			long num = ResolveAccountId(c, characterId);
			if (num <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			GmInventoryView gmInventoryView = console.Inventory(num, characterId);
			GmSnapshot gmSnapshot = administration.ToolSnapshot(num, characterId);
			Dictionary<long, GmStoredItem> dictionary = gmSnapshot.Items.ToDictionary((GmStoredItem i) => i.Instance, (GmStoredItem i) => i);
			Dictionary<long, byte[]> dictionary2 = new Dictionary<long, byte[]>();
			try
			{
				SqliteConnection val = c.Database.Open();
				try
				{
					SqliteCommand val2 = val.CreateCommand();
					try
					{
						((DbCommand)(object)val2).CommandText = "SELECT instance_id, state FROM character_item WHERE character_id=$cid";
						val2.Parameters.AddWithValue("$cid", (object)characterId);
						SqliteDataReader val3 = val2.ExecuteReader();
						try
						{
							while (((DbDataReader)(object)val3).Read())
							{
								if (!((DbDataReader)(object)val3).IsDBNull(1))
								{
									dictionary2[((DbDataReader)(object)val3).GetInt64(0)] = (byte[])((DbDataReader)(object)val3)[1];
								}
							}
						}
						finally
						{
							((IDisposable)val3)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val2)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val)?.Dispose();
				}
			}
			catch
			{
			}
			Dictionary<long, (EquipmentEnhancementCn115.State, byte, ushort[])> dictionary3 = new Dictionary<long, (EquipmentEnhancementCn115.State, byte, ushort[])>();
			HashSet<uint> hashSet = new HashSet<uint>();
			foreach (GmInventoryRow row in gmInventoryView.Rows)
			{
				if (!(row.Kind == "stackable") && dictionary2.TryGetValue(row.Instance, out var value) && value.Length == 212)
				{
					try
					{
						EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(value);
						byte item = EquipmentForgingCn115.Read(value);
						ushort[] array = null;
						if (PvfEquipmentOptions.Default.IsCustom(row.Item))
						{
							array = new ushort[4];
							for (int num2 = 0; num2 < 4; num2++)
							{
								array[num2] = BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(154 + num2 * 2));
							}
						}
						dictionary3[row.Instance] = (state, item, array);
						if (state.Card != 0)
						{
							hashSet.Add(state.Card);
						}
					}
					catch
					{
					}
				}
			}
			IReadOnlyDictionary<uint, string> readOnlyDictionary2;
			if (hashSet.Count <= 0)
			{
				IReadOnlyDictionary<uint, string> readOnlyDictionary = new Dictionary<uint, string>();
				readOnlyDictionary2 = readOnlyDictionary;
			}
			else
			{
				readOnlyDictionary2 = console.Names(hashSet.ToArray());
			}
			IReadOnlyDictionary<uint, string> dictionary4 = readOnlyDictionary2;
			List<object> list = new List<object>
			{
				new
				{
					listType = 0,
					slot = 0,
					itemId = 0,
					count = gmInventoryView.Gold,
					durability = 0,
					revision = gmSnapshot.Revision
				}
			};
			foreach (GmInventoryRow row2 in gmInventoryView.Rows)
			{
				dictionary.TryGetValue(row2.Instance, out var value2);
				bool flag = dictionary3.TryGetValue(row2.Instance, out var value3);
				uint num3 = (flag ? value3.Item1.Card : 0u);
				list.Add(new
				{
					listType = row2.Space,
					slot = row2.Slot,
					itemId = row2.Item,
					count = ((!(row2.Kind == "stackable")) ? 1u : row2.Quantity),
					durability = ((!(row2.Kind == "stackable")) ? (value2?.Durability ?? 0) : 0),
					revision = gmSnapshot.Revision,
					instance = row2.Instance,
					category = row2.Category,
					name = row2.Name,
					display = new
					{
						name = row2.Name,
						rarity = row2.Quality
					},
					quality = row2.Quality,
					reinforce = row2.Reinforce,
					upgradeLevel = (int)(flag ? value3.Item1.Reinforcement : row2.Reinforce),
					amplifyType = (flag ? value3.Item1.AmplifyType : 0),
					amplifyAttr = (flag ? value3.Item1.AmplifyType : 0),
					amplifyValue = (flag ? value3.Item1.AmplifyValue : 0),
					forgingLevel = (flag ? value3.Item2 : 0),
					enchantCardId = num3,
					enchantTier = (flag ? value3.Item1.CardLevel : 0),
					enchantCardName = ((num3 != 0) ? dictionary4.GetValueOrDefault(num3, $"#{num3}") : ""),
					customOptionIds = (flag ? value3.Item3 : null),
					appearanceItem = row2.AppearanceItem
				});
			}
			return Results.Json(list);
		}));
		app.MapGet("/api/characters/{characterId:long}/cubes", (Func<long, IResult>)((long characterId) =>
		{
			Cn115GmConsole console = c.Console;
			Cn115GmAdministration administration = c.Administration;
			if (console == null || administration == null)
			{
				return Results.StatusCode(503);
			}
			long num = ResolveAccountId(c, characterId);
			if (num <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			GmInventoryView gmInventoryView = console.Inventory(num, characterId);
			GmSnapshot gmSnapshot = administration.ToolSnapshot(num, characterId);
			return Results.Json(new
			{
				revision = gmSnapshot.Revision,
				enabled = true,
				online = IsAccountInGame(c, num),
				items = gmInventoryView.Shared.Select((GmSharedMaterial s) => new
				{
					itemId = s.Item,
					name = s.Name,
					count = s.Amount
				}).ToArray()
			});
		}));
		app.MapGet("/api/characters/{characterId:long}/mail", (Func<long, IResult>)((long characterId) =>
		{
			Cn115Mail mail = c.Mail;
			if (mail == null)
			{
				return Results.StatusCode(503);
			}
			long num = ResolveAccountId(c, characterId);
			if (num <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			IReadOnlyDictionary<uint, string> names = c.Console?.Names((from m in mail.List(num, characterId)
				select m.Attachment.Item).ToArray()) ?? new Dictionary<uint, string>();
			var data = (from m in mail.List(num, characterId)
				select new
				{
					id = m.Id,
					mailId = m.Id,
					itemId = m.Attachment.Item,
					count = m.Attachment.Quantity,
					listType = 0,
					createdAt = m.CreatedAt,
					claimed = (m.Status == 1),
					cancelled = (m.Status == 2),
					display = new
					{
						name = names.GetValueOrDefault(m.Attachment.Item, $"物品 #{m.Attachment.Item}")
					}
				}).ToArray();
			return Results.Json(data);
		}));
		app.MapGet("/api/characters/{characterId:long}/quests", (Func<long, IResult>)((long characterId) =>
		{
			Cn115GmAdministration administration = c.Administration;
			if (administration == null)
			{
				return Results.StatusCode(503);
			}
			long num = ResolveAccountId(c, characterId);
			return (num <= 0) ? Results.NotFound(new
			{
				error = "未找到该角色。"
			}) : Results.Json(administration.ToolQuests(num, characterId, IsAccountInGame(c, num)));
		}));
		app.MapPost("/api/characters/{characterId:long}/quests", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			Cn115GmAdministration admin = c.Administration;
			if (admin == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			if (IsAccountInGame(c, accId))
			{
				return Results.Conflict(new
				{
					error = "该账号下有角色在线，请先退回选角界面再修改任务。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "请求体无效。")
				});
			}
			if (!TryReadStrictOptionalString(jsonObject, "action", out string value, out string error) || !TryReadStrictOptionalString(jsonObject, "revision", out string rawRev, out error) || !TryReadStrictOptionalString(jsonObject, "requestId", out string value2, out error) || !TryReadStrictOptionalIntArray(jsonObject, "questIds", out int[] value3, out error) || !TryReadStrictOptionalBool(jsonObject, "cascade", out bool? value4, out error))
			{
				return Results.BadRequest(new { error });
			}
			string action = value ?? "";
			Guid reqId = TryGuid(value2);
			int[] ids = value3 ?? Array.Empty<int>();
			bool cascade = value4 == true;
			return await WithGateAsync(c, ct, () =>
			{
				if (IsAccountInGame(c, accId))
				{
					return Results.Conflict(new
					{
						error = "该账号下有角色在线，请先退回选角界面再修改任务。"
					});
				}
				try
				{
					string revision = (string.IsNullOrWhiteSpace(rawRev) ? admin.ToolSnapshot(accId, characterId).Revision : rawRev);
					GmReceipt gmReceipt = admin.ToolEditQuests(characterId, new GmToolQuestEdit(accId, reqId, revision, action, ids, cascade));
					return Results.Json(new
					{
						success = true,
						message = action switch
						{
							"accept" => "任务已接取，重新进入角色生效。", 
							"uncomplete" => cascade ? "任务及相关冲突/后续依赖已取消完成，重新进入角色生效。" : "任务已取消完成，重新进入角色生效。", 
							"give-up" => "已放弃所选进行中任务。", 
							"ready" => "已将所选任务设为可提交。", 
							_ => "任务状态已更新。", 
						},
						revision = admin.ToolSnapshot(accId, characterId).Revision,
						detail = gmReceipt.Detail
					});
				}
				catch (Exception ex) when ((ex is ArgumentException || ex is InvalidDataException) ? true : false)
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
		}));
		app.MapGet("/api/characters/{characterId:long}/arbitrator", (Func<long, IResult>)((long characterId) =>
		{
			Cn115ArbitratorQualifications arbitratorQualifications = c.ArbitratorQualifications;
			if (arbitratorQualifications == null)
			{
				return Results.StatusCode(503);
			}
			long num = ResolveAccountId(c, characterId);
			return (num <= 0) ? Results.NotFound(new
			{
				error = "未找到该角色。"
			}) : Results.Json(arbitratorQualifications.Read(num, DateTimeOffset.UtcNow));
		}));
		app.MapPost("/api/characters/{characterId:long}/arbitrator", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			Cn115ArbitratorQualifications arb = c.ArbitratorQualifications;
			if (arb == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			if (IsAccountInGame(c, accId))
			{
				return Results.Conflict(new
				{
					error = "该账号下有角色在线，请先退回选角界面再修改仲裁者资格。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "参数无效。")
				});
			}
			JsonNode node = ((jsonObject.TryGetPropertyValue("value", out JsonNode jsonNode) && jsonNode != null) ? jsonNode : jsonObject);
			ArbitratorEntitlements val;
			try
			{
				val = node.Deserialize<ArbitratorEntitlements>(WebJson);
			}
			catch (JsonException)
			{
				return Results.BadRequest(new
				{
					error = "深渊权益格式无效。"
				});
			}
			return (val == null) ? Results.BadRequest(new
			{
				error = "深渊权益格式无效。"
			}) : (await WithGateAsync(c, ct, () =>
			{
				if (IsAccountInGame(c, accId))
				{
					return Results.Conflict(new
					{
						error = "该账号下有角色在线，请先退回选角界面再修改仲裁者资格。"
					});
				}
				ArbitratorEntitlements value = arb.Save(accId, val);
				return Results.Json(new
				{
					ok = true,
					value = value,
					message = "仲裁者深渊权益已保存。"
				});
			}));
		}));
		app.MapGet("/api/characters/{characterId:long}/fog-oath", (Func<long, IResult>)((long characterId) =>
		{
			long num = ResolveAccountId(c, characterId);
			if (num <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			Cn115Season seasonLevel = c.SeasonLevel;
			if (seasonLevel != null)
			{
				SeasonLevelState seasonLevelState = seasonLevel.Store.Read(num, seasonLevel.Catalog.SeasonId);
				uint num2 = seasonLevelState?.Experience ?? 0;
				int level = checked((int)seasonLevel.Catalog.Level(num2));
				return Results.Json(new
				{
					level = level,
					total = (long)num2,
					maxLevel = seasonLevel.Catalog.MaximumLevel,
					revision = (seasonLevelState?.Revision ?? 0),
					supported = true
				});
			}
			long num3 = 0L;
			try
			{
				SqliteConnection val = c.Database.Open();
				try
				{
					SqliteCommand val2 = val.CreateCommand();
					try
					{
						((DbCommand)(object)val2).CommandText = "SELECT total FROM cn110_mist_r30 WHERE account_id=$a";
						val2.Parameters.AddWithValue("$a", (object)num);
						object obj = ((DbCommand)(object)val2).ExecuteScalar();
						if (obj != null && obj != DBNull.Value)
						{
							num3 = Convert.ToInt64(obj, CultureInfo.InvariantCulture);
						}
					}
					finally
					{
						((IDisposable)val2)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val)?.Dispose();
				}
			}
			catch
			{
			}
			int level2 = (int)((num3 <= 0) ? 1 : Math.Clamp(num3 / 100000, 1L, 100L));
			return Results.Json(new
			{
				level = level2,
				total = num3,
				maxLevel = 100,
				supported = true
			});
		}));
		app.MapPost("/api/characters/{characterId:long}/fog-oath", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			if (IsAccountInGame(c, accId))
			{
				return Results.Conflict(new
				{
					error = "该账号下有角色在线，请先退回选角界面再修改迷雾誓约等级。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "请求体必须为有效的 JSON 对象。")
				});
			}
			Cn115Season season = c.SeasonLevel;
			if (season != null)
			{
				int maxLevel = Math.Max(1, season.Catalog.MaximumLevel);
				if (!TryParseFogOathRequest(jsonObject, maxLevel, out int targetLv, out bool confirmDowngrade, out string error))
				{
					return Results.BadRequest(new { error });
				}
				uint targetExp = season.Catalog.ExperienceForLevel(checked((uint)targetLv));
				return await WithGateAsync(c, ct, () =>
				{
					if (IsAccountInGame(c, accId))
					{
						return Results.Conflict(new
						{
							error = "该账号下有角色在线，请先退回选角界面再修改迷雾誓约等级。"
						});
					}
					try
					{
						SeasonLevelSetResult seasonLevelSetResult = season.Store.SetLevelExperience(accId, season.Catalog.SeasonId, checked((uint)targetLv), targetExp, season.Catalog.Level, confirmDowngrade);
						if (seasonLevelSetResult.Status == SeasonLevelSetStatus.Unchanged)
						{
							return Results.Json(new
							{
								ok = true,
								unchanged = true,
								level = targetLv,
								experience = seasonLevelSetResult.State.Experience,
								revision = seasonLevelSetResult.State.Revision,
								message = $"迷雾誓约等级已是 Lv.{targetLv}，未修改经验。"
							});
						}
						if (seasonLevelSetResult.Status == SeasonLevelSetStatus.DowngradeRequired)
						{
							return Results.Json(new
							{
								ok = false,
								requiresConfirmation = true,
								currentLevel = seasonLevelSetResult.CurrentLevel,
								targetLevel = targetLv,
								experience = seasonLevelSetResult.State.Experience,
								revision = seasonLevelSetResult.State.Revision,
								error = $"当前为 Lv.{seasonLevelSetResult.CurrentLevel}，降级至 Lv.{targetLv} 会将经验重置为 Lv.{targetLv} 最低值，请二次确认。"
							}, (JsonSerializerOptions?)null, (string?)null, (int?)409);
						}
						return Results.Json(new
						{
							ok = true,
							level = targetLv,
							experience = seasonLevelSetResult.State.Experience,
							revision = seasonLevelSetResult.State.Revision,
							message = $"迷雾誓约等级已保存为 Lv.{targetLv}（重新进入角色生效）。"
						});
					}
					catch (Exception ex)
					{
						return Results.BadRequest(new
						{
							error = "保存迷雾誓约等级失败：" + ex.Message
						});
					}
				});
			}
			if (!TryParseFogOathRequest(jsonObject, 100, out int lv, out bool confirmFallbackDowngrade, out string error2))
			{
				return Results.BadRequest(new
				{
					error = error2
				});
			}
			long total = (long)lv * 100000L;
			long week = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 604800;
			return await WithGateAsync(c, ct, () =>
			{
				if (IsAccountInGame(c, accId))
				{
					return Results.Conflict(new
					{
						error = "该账号下有角色在线，请先退回选角界面再修改迷雾誓约等级。"
					});
				}
				try
				{
					SqliteConnection val = c.Database.Open();
					try
					{
						SqliteTransaction val2 = val.BeginTransaction(false);
						try
						{
							long num = 0L;
							SqliteCommand val3 = val.CreateCommand();
							try
							{
								val3.Transaction = val2;
								((DbCommand)(object)val3).CommandText = "SELECT total FROM cn110_mist_r30 WHERE account_id=$a";
								val3.Parameters.AddWithValue("$a", (object)accId);
								object obj = ((DbCommand)(object)val3).ExecuteScalar();
								if (obj != null && obj != DBNull.Value)
								{
									num = Convert.ToInt64(obj, CultureInfo.InvariantCulture);
								}
							}
							finally
							{
								((IDisposable)val3)?.Dispose();
							}
							int num2 = (int)((num <= 0) ? 1 : Math.Clamp(num / 100000, 1L, 100L));
							if (lv == num2)
							{
								return Results.Json(new
								{
									ok = true,
									unchanged = true,
									level = num2,
									total = num,
									message = $"迷雾誓约等级已是 Lv.{num2}，未修改经验。"
								});
							}
							if (lv >= num2 || confirmFallbackDowngrade)
							{
								SqliteCommand val4 = val.CreateCommand();
								try
								{
									val4.Transaction = val2;
									((DbCommand)(object)val4).CommandText = "INSERT INTO cn110_mist_r30(account_id, total, week, claims) VALUES($a, $t, $w, 0) ON CONFLICT(account_id) DO UPDATE SET total=$t";
									val4.Parameters.AddWithValue("$a", (object)accId);
									val4.Parameters.AddWithValue("$t", (object)total);
									val4.Parameters.AddWithValue("$w", (object)week);
									((DbCommand)(object)val4).ExecuteNonQuery();
									((DbTransaction)(object)val2).Commit();
									return Results.Json(new
									{
										ok = true,
										level = lv,
										total = total,
										message = $"迷雾誓约等级已保存为 Lv.{lv}（重新进入角色生效）。"
									});
								}
								finally
								{
									((IDisposable)val4)?.Dispose();
								}
							}
							return Results.Json(new
							{
								ok = false,
								requiresConfirmation = true,
								currentLevel = num2,
								targetLevel = lv,
								total = num,
								error = $"当前为 Lv.{num2}，降级至 Lv.{lv} 会将经验重置为 Lv.{lv} 最低值，请二次确认。"
							}, (JsonSerializerOptions?)null, (string?)null, (int?)409);
						}
						finally
						{
							((IDisposable)val2)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val)?.Dispose();
					}
				}
				catch (Exception ex)
				{
					return Results.BadRequest(new
					{
						error = "保存迷雾誓约等级失败：" + ex.Message
					});
				}
			});
		}));
		app.MapGet("/api/characters/{characterId:long}/adventure-name", (Func<long, IResult>)((long characterId) =>
		{
			long num = ResolveAccountId(c, characterId);
			if (num <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			string text = "";
			try
			{
				SqliteConnection val = c.Database.Open();
				try
				{
					SqliteCommand val2 = val.CreateCommand();
					try
					{
						((DbCommand)(object)val2).CommandText = "SELECT name FROM account_explorer WHERE account_id=$a";
						val2.Parameters.AddWithValue("$a", (object)num);
						object obj = ((DbCommand)(object)val2).ExecuteScalar();
						if (obj is byte[] array && array.Length != 0)
						{
							text = DecodeNameBytes(array);
						}
						else if (obj is string text2 && !string.IsNullOrEmpty(text2))
						{
							text = text2;
						}
					}
					finally
					{
						((IDisposable)val2)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val)?.Dispose();
				}
			}
			catch
			{
			}
			if (string.IsNullOrEmpty(text))
			{
				text = QuerySingleString(c.Database, "SELECT account_name FROM account WHERE account_id=$a", "$a", num) ?? "";
			}
			return Results.Json(new
			{
				name = text
			});
		}));
		app.MapPost("/api/characters/{characterId:long}/adventure-name", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			if (IsAccountInGame(c, accId))
			{
				return Results.Conflict(new
				{
					error = "该账号下有角色在线，请先退回选角界面再修改冒险团名称。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "请求体必须为有效的 JSON 对象。")
				});
			}
			if (!TryReadStrictRequiredString(jsonObject, "name", out string value, out string error))
			{
				return Results.BadRequest(new { error });
			}
			string name = value.Trim();
			if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
			{
				return Results.BadRequest(new
				{
					error = "冒险团名称不能为空或包含控制字符。"
				});
			}
			byte[] nameBytes;
			try
			{
				nameBytes = EncodeGbkName(name);
			}
			catch (EncoderFallbackException)
			{
				return Results.BadRequest(new
				{
					error = "冒险团名称包含客户端不支持的字符。"
				});
			}
			return (nameBytes.Length < 1 || nameBytes.Length > 16) ? Results.BadRequest(new
			{
				error = "冒险团名称长度须为 1–16 字节（最多 8 个汉字或 16 个英文）。"
			}) : (await WithGateAsync(c, ct, () =>
			{
				if (IsAccountInGame(c, accId))
				{
					return Results.Conflict(new
					{
						error = "该账号下有角色在线，请先退回选角界面再修改冒险团名称。"
					});
				}
				try
				{
					SqliteConnection val = c.Database.Open();
					try
					{
						SqliteCommand val2 = val.CreateCommand();
						try
						{
							((DbCommand)(object)val2).CommandText = "INSERT INTO account_explorer(account_id, name) VALUES($a, $n) ON CONFLICT(account_id) DO UPDATE SET name=$n";
							val2.Parameters.AddWithValue("$n", (object)nameBytes);
							val2.Parameters.AddWithValue("$a", (object)accId);
							((DbCommand)(object)val2).ExecuteNonQuery();
							return Results.Json(new
							{
								ok = true,
								message = "冒险团名称已改为「" + name + "」（重新进角色生效）。"
							});
						}
						finally
						{
							((IDisposable)val2)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val)?.Dispose();
					}
				}
				catch (Exception ex2)
				{
					return Results.BadRequest(new
					{
						error = ex2.Message
					});
				}
			}));
		}));
		app.MapGet("/api/characters/{characterId:long}/adventure-max", (Func<long, IResult>)((long characterId) =>
		{
			long num = ResolveAccountId(c, characterId);
			if (num <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			string value = "";
			long num2 = 0L;
			try
			{
				SqliteConnection val = c.Database.Open();
				try
				{
					SqliteCommand val2 = val.CreateCommand();
					try
					{
						((DbCommand)(object)val2).CommandText = "SELECT name, earned_experience FROM account_explorer WHERE account_id=$a";
						val2.Parameters.AddWithValue("$a", (object)num);
						SqliteDataReader val3 = val2.ExecuteReader();
						try
						{
							if (((DbDataReader)(object)val3).Read())
							{
								if (((DbDataReader)(object)val3)[0] is byte[] array && array.Length != 0)
								{
									value = DecodeNameBytes(array);
								}
								else if (((DbDataReader)(object)val3)[0] is string text)
								{
									value = text;
								}
								if (!((DbDataReader)(object)val3).IsDBNull(1))
								{
									num2 = ((DbDataReader)(object)val3).GetInt64(1);
								}
							}
						}
						finally
						{
							((IDisposable)val3)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val2)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val)?.Dispose();
				}
			}
			catch
			{
			}
			if (string.IsNullOrEmpty(value))
			{
				value = QuerySingleString(c.Database, "SELECT account_name FROM account WHERE account_id=$a", "$a", num) ?? $"账号 {num}";
			}
			int num3 = ((num2 >= 500000000000L) ? 50 : ((num2 <= 0) ? 1 : Math.Clamp((int)(num2 / 10000000000L) + 1, 1, 50)));
			return Results.Json(new
			{
				name = $"{value}（Lv.{num3} · 经验 {num2:N0}）",
				level = num3,
				experience = num2
			});
		}));
		app.MapPost("/api/characters/{characterId:long}/adventure-max", (Func<long, CancellationToken, Task<IResult>>)(async (long characterId, CancellationToken ct) =>
		{
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			return IsAccountInGame(c, accId) ? Results.Conflict(new
			{
				error = "该账号下有角色在线，请先退回选角界面再设置冒险团满级。"
			}) : (await WithGateAsync(c, ct, () =>
			{
				if (IsAccountInGame(c, accId))
				{
					return Results.Conflict(new
					{
						error = "该账号下有角色在线，请先退回选角界面再设置冒险团满级。"
					});
				}
				try
				{
					SqliteConnection val = c.Database.Open();
					try
					{
						SqliteTransaction val2 = val.BeginTransaction(false);
						try
						{
							SqliteCommand val3 = val.CreateCommand();
							try
							{
								val3.Transaction = val2;
								((DbCommand)(object)val3).CommandText = "INSERT INTO account_explorer(account_id, name, earned_experience) VALUES($a, X'', $e) ON CONFLICT(account_id) DO UPDATE SET earned_experience=max(earned_experience, $e)";
								val3.Parameters.AddWithValue("$a", (object)accId);
								val3.Parameters.AddWithValue("$e", (object)500000000000L);
								((DbCommand)(object)val3).ExecuteNonQuery();
							}
							finally
							{
								((IDisposable)val3)?.Dispose();
							}
							SqliteCommand val4 = val.CreateCommand();
							try
							{
								val4.Transaction = val2;
								((DbCommand)(object)val4).CommandText = "INSERT INTO account_explorer_contribution(account_id, character_id, experience) VALUES($a, $cid, $e) ON CONFLICT(account_id, character_id) DO UPDATE SET experience=max(experience, $e)";
								val4.Parameters.AddWithValue("$a", (object)accId);
								val4.Parameters.AddWithValue("$cid", (object)characterId);
								val4.Parameters.AddWithValue("$e", (object)500000000000L);
								((DbCommand)(object)val4).ExecuteNonQuery();
							}
							finally
							{
								((IDisposable)val4)?.Dispose();
							}
							((DbTransaction)(object)val2).Commit();
							return Results.Json(new
							{
								ok = true,
								message = "冒险团已一键拉满至 50 级，重新进入角色生效。"
							});
						}
						finally
						{
							((IDisposable)val2)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val)?.Dispose();
					}
				}
				catch (Exception ex)
				{
					return Results.BadRequest(new
					{
						error = "设置冒险团满级失败：" + ex.Message
					});
				}
			}));
		}));
		app.MapGet("/api/characters/{characterId:long}/expert-job", (Func<long, IResult>)checked((long characterId) =>
		{
			Dictionary<string, string> dictionary = new Dictionary<string, string>
			{
				["1"] = "附魔师",
				["2"] = "炼金术师",
				["3"] = "分解师",
				["4"] = "控偶师"
			};
			int job = 0;
			int grade = 0;
			try
			{
				SqliteConnection val = c.Database.Open();
				try
				{
					SqliteCommand val2 = val.CreateCommand();
					try
					{
						((DbCommand)(object)val2).CommandText = "SELECT e.job, e.experience, e.machine_level, e.endurance, c.level FROM character_expert_job e JOIN character c USING(character_id) WHERE e.character_id=$id";
						val2.Parameters.AddWithValue("$id", (object)characterId);
						SqliteDataReader val3 = val2.ExecuteReader();
						try
						{
							if (((DbDataReader)(object)val3).Read())
							{
								byte b = (byte)((DbDataReader)(object)val3).GetInt64(0);
								uint num = (uint)((DbDataReader)(object)val3).GetInt64(1);
								uint machineLevel = (uint)((DbDataReader)(object)val3).GetInt64(2);
								uint endurance = (uint)((DbDataReader)(object)val3).GetInt64(3);
								byte characterLevel = (byte)((DbDataReader)(object)val3).GetInt64(4);
								job = b;
								grade = ((c.ExpertJobs == null) ? ((num == 0) ? 1 : 11) : c.ExpertJobs.Catalog.Level(new Cn110ExpertJobState(b, num, machineLevel, endurance), characterLevel));
							}
						}
						finally
						{
							((IDisposable)val3)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val2)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val)?.Dispose();
				}
			}
			catch
			{
			}
			return Results.Json(new
			{
				ok = true,
				job = job,
				jobName = dictionary.GetValueOrDefault(job.ToString(), "未选择"),
				grade = grade,
				maxGrade = 11,
				jobs = dictionary
			});
		}));
		app.MapPost("/api/characters/{characterId:long}/expert-job", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			if (IsCharacterInGame(c, accId, characterId))
			{
				return Results.Conflict(new
				{
					error = "请先将角色退回选角界面再修改副职业。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "请求体必须为有效的 JSON 对象。")
				});
			}
			if (!TryReadStrictInt(jsonObject, "job", out var job) && !TryReadStrictInt(jsonObject, "value", out job))
			{
				return Results.BadRequest(new
				{
					error = "副职业编号必须为整数（1–4）。"
				});
			}
			return (job < 1 || job > 4) ? Results.BadRequest(new
			{
				error = "副职业编号无效（1–4）。"
			}) : (await WithGateAsync(c, ct, () =>
			{
				if (IsCharacterInGame(c, accId, characterId))
				{
					return Results.Conflict(new
					{
						error = "请先将角色退回选角界面再修改副职业。"
					});
				}
				try
				{
					uint num = 100000u;
					int num2 = job;
					bool flag = ((num2 == 1 || num2 == 3) ? true : false);
					uint num3 = (flag ? 1u : 0u);
					num2 = job;
					flag = ((num2 == 1 || num2 == 3) ? true : false);
					uint num4 = (flag ? 100u : 0u);
					if (c.ExpertJobs != null)
					{
						Cn110ExpertJobCatalog catalog = c.ExpertJobs.Catalog;
						if (catalog.Jobs.TryGetValue((byte)job, out Cn110ExpertJobCatalog.Definition value) && value.Thresholds.Length != 0)
						{
							num = checked((uint)value.Thresholds[^1]);
						}
						Cn110ExpertJobGrant cn110ExpertJobGrant = catalog.Initial((byte)job);
						if (cn110ExpertJobGrant != null)
						{
							num3 = cn110ExpertJobGrant.MachineLevel;
							num4 = cn110ExpertJobGrant.Endurance;
						}
					}
					SqliteConnection val = c.Database.Open();
					try
					{
						SqliteCommand val2 = val.CreateCommand();
						try
						{
							((DbCommand)(object)val2).CommandText = "INSERT INTO character_expert_job(character_id, job, experience, machine_level, endurance) VALUES($id, $j, $exp, $ml, $end) ON CONFLICT(character_id) DO UPDATE SET job=$j, experience=$exp, machine_level=$ml, endurance=$end";
							val2.Parameters.AddWithValue("$id", (object)characterId);
							val2.Parameters.AddWithValue("$j", (object)job);
							val2.Parameters.AddWithValue("$exp", (object)num);
							val2.Parameters.AddWithValue("$ml", (object)num3);
							val2.Parameters.AddWithValue("$end", (object)num4);
							((DbCommand)(object)val2).ExecuteNonQuery();
							return Results.Json(new
							{
								ok = true,
								message = "副职业已更新为满级，重新进入角色生效。"
							});
						}
						finally
						{
							((IDisposable)val2)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val)?.Dispose();
					}
				}
				catch (Exception ex)
				{
					return Results.BadRequest(new
					{
						error = "修改副职业失败：" + ex.Message
					});
				}
			}));
		}));
		app.MapPost("/api/characters/{characterId:long}/rename", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					message = "✗ 未找到该角色。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					message = "✗ " + (text ?? "请求体必须为有效的 JSON 对象。")
				});
			}
			if (!jsonObject.TryGetPropertyValue("name", out JsonNode jsonNode) || !(jsonNode is JsonValue jsonValue) || !jsonValue.TryGetValue<string>(out string value))
			{
				return Results.BadRequest(new
				{
					message = "✗ name 字段必须为字符串。"
				});
			}
			bool force = false;
			if (jsonObject.TryGetPropertyValue("force", out JsonNode jsonNode2) && jsonNode2 != null && (!(jsonNode2 is JsonValue jsonValue2) || !jsonValue2.TryGetValue<bool>(out force)))
			{
				return Results.BadRequest(new
				{
					message = "✗ force 字段必须为布尔值。"
				});
			}
			string name = (value ?? "").Trim();
			if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
			{
				return Results.BadRequest(new
				{
					message = "✗ 角色名不能为空或包含控制字符。"
				});
			}
			byte[] nameBytes;
			try
			{
				nameBytes = EncodeGbkName(name);
			}
			catch (EncoderFallbackException)
			{
				return Results.BadRequest(new
				{
					message = "✗ 角色名包含客户端不支持的字符（须符合 GBK 编码）。"
				});
			}
			if (nameBytes.Length < 1 || nameBytes.Length > 12)
			{
				return Results.BadRequest(new
				{
					message = "✗ 角色名长度须为 1–12 字节（最多 6 个汉字或 12 个英文）。"
				});
			}
			return (!force && IsCharacterInGame(c, accId, characterId)) ? Results.Conflict(new
			{
				message = "✗ 角色当前在线，请先退回选角界面或勾选强制修改。"
			}) : (await WithGateAsync(c, ct, () =>
			{
				if (!force && IsCharacterInGame(c, accId, characterId))
				{
					return Results.Conflict(new
					{
						message = "✗ 角色当前在线，请先退回选角界面或勾选强制修改。"
					});
				}
				try
				{
					long num = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
					SqliteConnection val = c.Database.Open();
					try
					{
						SqliteTransaction val2 = val.BeginTransaction(false);
						try
						{
							string text2 = null;
							SqliteCommand val3 = val.CreateCommand();
							try
							{
								val3.Transaction = val2;
								((DbCommand)(object)val3).CommandText = "SELECT name FROM character WHERE character_id=$id AND account_id=$a";
								val3.Parameters.AddWithValue("$id", (object)characterId);
								val3.Parameters.AddWithValue("$a", (object)accId);
								object obj = ((DbCommand)(object)val3).ExecuteScalar();
								if (obj == null || obj == DBNull.Value)
								{
									return Results.NotFound(new
									{
										message = "✗ 未找到该角色。"
									});
								}
								text2 = Convert.ToString(obj, CultureInfo.InvariantCulture);
							}
							finally
							{
								((IDisposable)val3)?.Dispose();
							}
							if (!force)
							{
								SqliteCommand val4 = val.CreateCommand();
								try
								{
									val4.Transaction = val2;
									((DbCommand)(object)val4).CommandText = "SELECT reusable_at FROM released_character_name WHERE name=$n COLLATE NOCASE AND reusable_at>$now";
									val4.Parameters.AddWithValue("$n", (object)name);
									val4.Parameters.AddWithValue("$now", (object)num);
									object obj2 = ((DbCommand)(object)val4).ExecuteScalar();
									if (obj2 != null && obj2 != DBNull.Value && !string.Equals(text2, name, StringComparison.OrdinalIgnoreCase))
									{
										long seconds = Convert.ToInt64(obj2, CultureInfo.InvariantCulture);
										string value2 = DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
										return Results.Conflict(new
										{
											message = $"✗ 角色名「{name}」处于释放冷却期内（至 {value2}），可勾选强制改名忽略冷却。"
										});
									}
								}
								finally
								{
									((IDisposable)val4)?.Dispose();
								}
							}
							SqliteCommand val5 = val.CreateCommand();
							try
							{
								val5.Transaction = val2;
								((DbCommand)(object)val5).CommandText = "UPDATE character SET name=$n, name_bytes=$b, renamed_at=$now WHERE character_id=$id AND account_id=$a";
								val5.Parameters.AddWithValue("$n", (object)name);
								val5.Parameters.AddWithValue("$b", (object)nameBytes);
								val5.Parameters.AddWithValue("$now", (object)num);
								val5.Parameters.AddWithValue("$id", (object)characterId);
								val5.Parameters.AddWithValue("$a", (object)accId);
								int num2 = ((DbCommand)(object)val5).ExecuteNonQuery();
								if (num2 <= 0)
								{
									return Results.NotFound(new
									{
										message = "✗ 未找到该角色。"
									});
								}
							}
							finally
							{
								((IDisposable)val5)?.Dispose();
							}
							if (!string.IsNullOrEmpty(text2) && !string.Equals(text2, name, StringComparison.OrdinalIgnoreCase))
							{
								SqliteCommand val6 = val.CreateCommand();
								try
								{
									val6.Transaction = val2;
									((DbCommand)(object)val6).CommandText = "INSERT INTO released_character_name(name, reusable_at) VALUES($old, $until) ON CONFLICT(name) DO UPDATE SET reusable_at=$until";
									val6.Parameters.AddWithValue("$old", (object)text2);
									val6.Parameters.AddWithValue("$until", (object)(num + 604800));
									((DbCommand)(object)val6).ExecuteNonQuery();
								}
								finally
								{
									((IDisposable)val6)?.Dispose();
								}
							}
							SqliteCommand val7 = val.CreateCommand();
							try
							{
								val7.Transaction = val2;
								((DbCommand)(object)val7).CommandText = "DELETE FROM released_character_name WHERE name=$n COLLATE NOCASE";
								val7.Parameters.AddWithValue("$n", (object)name);
								((DbCommand)(object)val7).ExecuteNonQuery();
							}
							finally
							{
								((IDisposable)val7)?.Dispose();
							}
							((DbTransaction)(object)val2).Commit();
							return Results.Json(new
							{
								ok = true,
								message = "✓ 角色名已修改为「" + name + "」（旧名保留 7 天冷却），重新进选角界面生效。"
							});
						}
						finally
						{
							((IDisposable)val2)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val)?.Dispose();
					}
				}
				catch (Exception ex2)
				{
					return Results.BadRequest(new
					{
						message = "✗ 改名失败（可能重名）：" + ex2.Message
					});
				}
			}));
		}));
		app.MapPost("/api/characters/{characterId:long}/duplicate", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					ok = false,
					message = "✗ 未找到源角色。"
				});
			}
			if (IsCharacterInGame(c, accId, characterId))
			{
				return Results.Conflict(new
				{
					ok = false,
					message = "✗ 源角色当前在线，请先退回选角界面再复制角色。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					ok = false,
					message = "✗ " + (text ?? "请求体必须为有效的 JSON 对象。")
				});
			}
			if (!TryReadStrictRequiredString(jsonObject, "name", out string value, out string error))
			{
				return Results.BadRequest(new
				{
					ok = false,
					message = "✗ " + error
				});
			}
			string name = value.Trim();
			if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
			{
				return Results.BadRequest(new
				{
					ok = false,
					message = "✗ 新角色名不能为空或包含控制字符。"
				});
			}
			byte[] nameBytes;
			try
			{
				nameBytes = EncodeGbkName(name);
			}
			catch (EncoderFallbackException)
			{
				return Results.BadRequest(new
				{
					ok = false,
					message = "✗ 新角色名包含客户端不支持的字符（须符合 GBK 编码）。"
				});
			}
			return (nameBytes.Length < 1 || nameBytes.Length > 12) ? Results.BadRequest(new
			{
				ok = false,
				message = "✗ 新角色名长度须为 1–12 字节（最多 6 个汉字或 12 个英文）。"
			}) : (await WithGateAsync(c, ct, () =>
			{
				if (IsCharacterInGame(c, accId, characterId))
				{
					return Results.Conflict(new
					{
						ok = false,
						message = "✗ 源角色当前在线，请先退回选角界面再复制角色。"
					});
				}
				string backup = GmV18Graduation.BackupDatabase(c.Database.DatabasePath);
				try
				{
					SqliteConnection val = c.Database.Open();
					try
					{
						SqliteTransaction val2 = val.BeginTransaction(false);
						try
						{
							SqliteCommand val3 = val.CreateCommand();
							try
							{
								val3.Transaction = val2;
								((DbCommand)(object)val3).CommandText = "SELECT 1 FROM character WHERE name=$n";
								val3.Parameters.AddWithValue("$n", (object)name);
								if (((DbCommand)(object)val3).ExecuteScalar() != null)
								{
									return Results.Conflict(new
									{
										ok = false,
										message = "✗ 角色名「" + name + "」已存在，请换一个名字。"
									});
								}
							}
							finally
							{
								((IDisposable)val3)?.Dispose();
							}
							int num = 105;
							if (!string.IsNullOrWhiteSpace(c.Config.Game.Bootstrap.RosterHeaderHex))
							{
								try
								{
									byte[] array = Convert.FromHexString(c.Config.Game.Bootstrap.RosterHeaderHex);
									if (array.Length >= 5)
									{
										ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(3));
										if (num2 >= 1 && num2 <= 1024)
										{
											num = num2;
										}
									}
								}
								catch
								{
								}
							}
							HashSet<int> hashSet = new HashSet<int>();
							SqliteCommand val4 = val.CreateCommand();
							try
							{
								val4.Transaction = val2;
								((DbCommand)(object)val4).CommandText = "SELECT slot FROM character WHERE account_id=$a";
								val4.Parameters.AddWithValue("$a", (object)accId);
								SqliteDataReader val5 = val4.ExecuteReader();
								try
								{
									while (((DbDataReader)(object)val5).Read())
									{
										hashSet.Add(((DbDataReader)(object)val5).GetInt32(0));
									}
								}
								finally
								{
									((IDisposable)val5)?.Dispose();
								}
							}
							finally
							{
								((IDisposable)val4)?.Dispose();
							}
							int num3 = -1;
							for (int i = 0; i < num; i++)
							{
								if (!hashSet.Contains(i))
								{
									num3 = i;
									break;
								}
							}
							if (num3 < 0)
							{
								return Results.Conflict(new
								{
									ok = false,
									message = $"✗ 该账号角色栏位已满（上限 {num} 个），请先删除多余角色。"
								});
							}
							SqliteCommand val6 = val.CreateCommand();
							long num4;
							try
							{
								val6.Transaction = val2;
								((DbCommand)(object)val6).CommandText = "INSERT INTO character(\r\n                            account_id, slot, name, name_bytes, job, growth, level, created_at, experience,\r\n                            tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state,\r\n                            equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot, renamed_at)\r\n                            SELECT account_id, $slot, $name, $nb, job, growth, level, $now, experience,\r\n                            tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state,\r\n                            equipment_slot_flags, 0, 0, creation_options, fixed_slot, NULL\r\n                            FROM character WHERE character_id=$src AND account_id=$a;\r\n                            SELECT last_insert_rowid();";
								val6.Parameters.AddWithValue("$slot", (object)num3);
								val6.Parameters.AddWithValue("$name", (object)name);
								val6.Parameters.AddWithValue("$nb", (object)nameBytes);
								val6.Parameters.AddWithValue("$now", (object)DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
								val6.Parameters.AddWithValue("$src", (object)characterId);
								val6.Parameters.AddWithValue("$a", (object)accId);
								num4 = Convert.ToInt64(((DbCommand)(object)val6).ExecuteScalar(), CultureInfo.InvariantCulture);
							}
							finally
							{
								((IDisposable)val6)?.Dispose();
							}
							Dictionary<long, long> dictionary = new Dictionary<long, long>();
							List<(long, object, long, int, int, byte[], byte[], byte[], object, object)> list = new List<(long, object, long, int, int, byte[], byte[], byte[], object, object)>();
							SqliteCommand val7 = val.CreateCommand();
							try
							{
								val7.Transaction = val2;
								((DbCommand)(object)val7).CommandText = "SELECT instance_id, grant_key, item_id, space, slot, state, sockets, auxiliary, fusion, avatar_suffix FROM character_item WHERE character_id=$src ORDER BY instance_id";
								val7.Parameters.AddWithValue("$src", (object)characterId);
								SqliteDataReader val8 = val7.ExecuteReader();
								try
								{
									while (((DbDataReader)(object)val8).Read())
									{
										list.Add((((DbDataReader)(object)val8).GetInt64(0), ((DbDataReader)(object)val8).IsDBNull(1) ? DBNull.Value : ((DbDataReader)(object)val8).GetValue(1), ((DbDataReader)(object)val8).GetInt64(2), ((DbDataReader)(object)val8).GetInt32(3), ((DbDataReader)(object)val8).GetInt32(4), (byte[])((DbDataReader)(object)val8)[5], (byte[])((DbDataReader)(object)val8)[6], (byte[])((DbDataReader)(object)val8)[7], ((DbDataReader)(object)val8).IsDBNull(8) ? DBNull.Value : ((DbDataReader)(object)val8).GetValue(8), ((DbDataReader)(object)val8).IsDBNull(9) ? DBNull.Value : ((DbDataReader)(object)val8).GetValue(9)));
									}
								}
								finally
								{
									((IDisposable)val8)?.Dispose();
								}
							}
							finally
							{
								((IDisposable)val7)?.Dispose();
							}
							SqliteCommand val9 = val.CreateCommand();
							try
							{
								val9.Transaction = val2;
								((DbCommand)(object)val9).CommandText = "INSERT INTO character_item(character_id, grant_key, item_id, space, slot, state, sockets, auxiliary, fusion, avatar_suffix)\r\n                            VALUES($dst, $gk, $iid, $sp, $sl, $st, $sk, $ax, $fu, $as);\r\n                            SELECT last_insert_rowid();";
								val9.Parameters.AddWithValue("$dst", (object)num4);
								val9.Parameters.AddWithValue("$gk", (object)DBNull.Value);
								val9.Parameters.AddWithValue("$iid", (object)0L);
								val9.Parameters.AddWithValue("$sp", (object)0);
								val9.Parameters.AddWithValue("$sl", (object)0);
								val9.Parameters.AddWithValue("$st", (object)Array.Empty<byte>());
								val9.Parameters.AddWithValue("$sk", (object)Array.Empty<byte>());
								val9.Parameters.AddWithValue("$ax", (object)Array.Empty<byte>());
								val9.Parameters.AddWithValue("$fu", (object)DBNull.Value);
								val9.Parameters.AddWithValue("$as", (object)DBNull.Value);
								foreach (var item7 in list)
								{
									((DbParameter)(object)val9.Parameters["$gk"]).Value = item7.Item2;
									((DbParameter)(object)val9.Parameters["$iid"]).Value = item7.Item3;
									((DbParameter)(object)val9.Parameters["$sp"]).Value = item7.Item4;
									((DbParameter)(object)val9.Parameters["$sl"]).Value = item7.Item5;
									((DbParameter)(object)val9.Parameters["$st"]).Value = item7.Item6;
									((DbParameter)(object)val9.Parameters["$sk"]).Value = item7.Item7;
									((DbParameter)(object)val9.Parameters["$ax"]).Value = item7.Item8;
									((DbParameter)(object)val9.Parameters["$fu"]).Value = item7.Item9;
									((DbParameter)(object)val9.Parameters["$as"]).Value = item7.Item10;
									long value2 = Convert.ToInt64(((DbCommand)(object)val9).ExecuteScalar(), CultureInfo.InvariantCulture);
									dictionary[item7.Item1] = value2;
								}
							}
							finally
							{
								((IDisposable)val9)?.Dispose();
							}
							if (dictionary.Count > 0)
							{
								List<(long, long)> list2 = new List<(long, long)>();
								SqliteCommand val10 = val.CreateCommand();
								try
								{
									val10.Transaction = val2;
									((DbCommand)(object)val10).CommandText = "SELECT base_instance, look_instance FROM character_item_appearance WHERE base_instance IN (SELECT instance_id FROM character_item WHERE character_id=$src)";
									val10.Parameters.AddWithValue("$src", (object)characterId);
									SqliteDataReader val11 = val10.ExecuteReader();
									try
									{
										while (((DbDataReader)(object)val11).Read())
										{
											list2.Add((((DbDataReader)(object)val11).GetInt64(0), ((DbDataReader)(object)val11).GetInt64(1)));
										}
									}
									finally
									{
										((IDisposable)val11)?.Dispose();
									}
								}
								finally
								{
									((IDisposable)val10)?.Dispose();
								}
								SqliteCommand val12 = val.CreateCommand();
								try
								{
									val12.Transaction = val2;
									((DbCommand)(object)val12).CommandText = "INSERT OR IGNORE INTO character_item_appearance(base_instance, look_instance) VALUES($b, $l)";
									val12.Parameters.AddWithValue("$b", (object)0L);
									val12.Parameters.AddWithValue("$l", (object)0L);
									foreach (var (key, key2) in list2)
									{
										if (dictionary.TryGetValue(key, out var value3) && dictionary.TryGetValue(key2, out var value4) && value3 != value4)
										{
											((DbParameter)(object)val12.Parameters["$b"]).Value = value3;
											((DbParameter)(object)val12.Parameters["$l"]).Value = value4;
											((DbCommand)(object)val12).ExecuteNonQuery();
										}
									}
								}
								finally
								{
									((IDisposable)val12)?.Dispose();
								}
							}
							string[] array2 = new string[12]
							{
								"character_item", "character_item_appearance", "character_mail", "character_adventure_state", "character_dungeon_run", "character_dungeon_run_time", "character_item_use", "character_item_cooldown", "character_creature_clock", "character_odyssey_completed",
								"character_odyssey_reward", "character_odyssey_gm_uncompleted"
							};
							List<string> list3 = new List<string>();
							SqliteCommand val13 = val.CreateCommand();
							try
							{
								val13.Transaction = val2;
								((DbCommand)(object)val13).CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name LIKE 'character_%'";
								SqliteDataReader val14 = val13.ExecuteReader();
								try
								{
									while (((DbDataReader)(object)val14).Read())
									{
										string text2 = ((DbDataReader)(object)val14).GetString(0);
										if (!array2.Contains(text2, StringComparer.OrdinalIgnoreCase) && !text2.Contains("receipt", StringComparison.OrdinalIgnoreCase))
										{
											list3.Add(text2);
										}
									}
								}
								finally
								{
									((IDisposable)val14)?.Dispose();
								}
							}
							finally
							{
								((IDisposable)val13)?.Dispose();
							}
							foreach (string item8 in list3)
							{
								List<string> list4 = new List<string>();
								bool flag = false;
								bool flag2 = false;
								SqliteCommand val15 = val.CreateCommand();
								try
								{
									val15.Transaction = val2;
									((DbCommand)(object)val15).CommandText = "PRAGMA table_info(\"" + item8 + "\")";
									SqliteDataReader val16 = val15.ExecuteReader();
									try
									{
										while (((DbDataReader)(object)val16).Read())
										{
											string text3 = ((DbDataReader)(object)val16).GetString(1);
											if (text3.Equals("character_id", StringComparison.OrdinalIgnoreCase))
											{
												flag = true;
											}
											if (text3.Equals("instance_id", StringComparison.OrdinalIgnoreCase) || text3.Equals("id", StringComparison.OrdinalIgnoreCase))
											{
												flag2 = true;
											}
											else
											{
												list4.Add(text3);
											}
										}
									}
									finally
									{
										((IDisposable)val16)?.Dispose();
									}
								}
								finally
								{
									((IDisposable)val15)?.Dispose();
								}
								if (flag && list4.Count != 0 && (!flag2 || list4.Contains("character_id")))
								{
									string value5 = string.Join(", ", list4.Select((string x) => "\"" + x + "\""));
									string value6 = string.Join(", ", list4.Select((string x) => (!x.Equals("character_id", StringComparison.OrdinalIgnoreCase)) ? ("\"" + x + "\"") : "$dst"));
									try
									{
										SqliteCommand val17 = val.CreateCommand();
										try
										{
											val17.Transaction = val2;
											((DbCommand)(object)val17).CommandText = $"INSERT OR IGNORE INTO \"{item8}\" ({value5}) SELECT {value6} FROM \"{item8}\" WHERE character_id=$src";
											val17.Parameters.AddWithValue("$dst", (object)num4);
											val17.Parameters.AddWithValue("$src", (object)characterId);
											((DbCommand)(object)val17).ExecuteNonQuery();
										}
										finally
										{
											((IDisposable)val17)?.Dispose();
										}
									}
									catch
									{
									}
								}
							}
							((DbTransaction)(object)val2).Commit();
							return Results.Json(new
							{
								ok = true,
								characterId = num4,
								message = $"✓ 已复制生成新角色「{name}」（ID {num4}），自动备份完成，重新进选角界面即可游玩。",
								backup = backup
							});
						}
						finally
						{
							((IDisposable)val2)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val)?.Dispose();
					}
				}
				catch (Exception ex2)
				{
					return Results.BadRequest(new
					{
						ok = false,
						message = "✗ 复制角色失败：" + ex2.Message
					});
				}
			}));
		}));
		PvfGuildCatalog gmGuildCatalog = c.GuildCatalog ?? PvfGuildCatalog.Load(null);
		app.MapGet("/api/characters/{characterId:long}/guild-hall", (Func<long, IResult>)((long characterId) =>
		{
			object obj = BuildGuildHallView(characterId);
			return (obj == null) ? Results.NotFound(new
			{
				error = "当前角色尚未加入公会，可在下方输入公会名直接创建。"
			}) : Results.Json(obj);
		}));
		app.MapPost("/api/characters/{characterId:long}/guild/create", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			long num = ResolveAccountId(c, characterId);
			if (num <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "请求体必须为有效的 JSON 对象。")
				});
			}
			if (!TryReadStrictRequiredString(jsonObject, "name", out string value, out string error))
			{
				return Results.BadRequest(new { error });
			}
			string gname = value.Trim();
			return (string.IsNullOrWhiteSpace(gname) || gname.Length > 30) ? Results.BadRequest(new
			{
				error = "公会名长度须为 1–30 个字符。"
			}) : (await WithGateAsync(c, ct, async () =>
			{
				try
				{
					SqliteConnection val = c.Database.Open();
					try
					{
						Cn110GuildR28.EnsureTables(val);
						SqliteTransaction val2 = val.BeginTransaction(false);
						try
						{
							SqliteCommand val3 = val.CreateCommand();
							try
							{
								val3.Transaction = val2;
								((DbCommand)(object)val3).CommandText = "SELECT 1 FROM cn110_guild_member_r28 WHERE character_id=$cid";
								val3.Parameters.AddWithValue("$cid", (object)characterId);
								if (((DbCommand)(object)val3).ExecuteScalar() != null)
								{
									return Results.Conflict(new
									{
										error = "该角色已加入公会，无需重复创建。"
									});
								}
							}
							finally
							{
								((IDisposable)val3)?.Dispose();
							}
							long num2 = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
							SqliteCommand val4 = val.CreateCommand();
							long num3;
							try
							{
								val4.Transaction = val2;
								((DbCommand)(object)val4).CommandText = "INSERT INTO cn110_guild_r28(leader, name, created_at) VALUES($cid, $n, $now); SELECT last_insert_rowid();";
								val4.Parameters.AddWithValue("$cid", (object)characterId);
								val4.Parameters.AddWithValue("$n", (object)gname);
								val4.Parameters.AddWithValue("$now", (object)num2);
								num3 = Convert.ToInt64(((DbCommand)(object)val4).ExecuteScalar(), CultureInfo.InvariantCulture);
							}
							finally
							{
								((IDisposable)val4)?.Dispose();
							}
							SqliteCommand val5 = val.CreateCommand();
							try
							{
								val5.Transaction = val2;
								((DbCommand)(object)val5).CommandText = "INSERT INTO cn110_guild_member_r28(character_id, guild_id, deputy, representative, sign_day, rank, last_login) VALUES($cid, $g, 0, 1, '', 1, $now)";
								val5.Parameters.AddWithValue("$cid", (object)characterId);
								val5.Parameters.AddWithValue("$g", (object)num3);
								val5.Parameters.AddWithValue("$now", (object)num2);
								((DbCommand)(object)val5).ExecuteNonQuery();
							}
							finally
							{
								((IDisposable)val5)?.Dispose();
							}
							SqliteCommand val6 = val.CreateCommand();
							try
							{
								val6.Transaction = val2;
								((DbCommand)(object)val6).CommandText = "INSERT OR IGNORE INTO cn110_guild_hall_r30(guild_id, exp, funds, crystal) VALUES($g, 0, 0, 0)";
								val6.Parameters.AddWithValue("$g", (object)num3);
								((DbCommand)(object)val6).ExecuteNonQuery();
							}
							finally
							{
								((IDisposable)val6)?.Dispose();
							}
							SqliteCommand val7 = val.CreateCommand();
							try
							{
								val7.Transaction = val2;
								((DbCommand)(object)val7).CommandText = "INSERT OR IGNORE INTO cn110_guild_buff_r30(guild_id) VALUES($g)";
								val7.Parameters.AddWithValue("$g", (object)num3);
								((DbCommand)(object)val7).ExecuteNonQuery();
							}
							finally
							{
								((IDisposable)val7)?.Dispose();
							}
							SqliteCommand val8 = val.CreateCommand();
							try
							{
								val8.Transaction = val2;
								((DbCommand)(object)val8).CommandText = "INSERT OR IGNORE INTO cn110_guild_rank_r300(guild_id,rank,mask,name)\r\nSELECT $g, v.rank, v.mask, v.name FROM (\r\n    SELECT 1 rank, 4294967295 mask, '会长' name\r\n    UNION ALL SELECT 2, 2097151, '副会长'\r\n    UNION ALL SELECT 3, 0, '优秀成员'\r\n    UNION ALL SELECT 4, 0, '一般成员'\r\n    UNION ALL SELECT 5, 0, '新成员') v";
								val8.Parameters.AddWithValue("$g", (object)num3);
								((DbCommand)(object)val8).ExecuteNonQuery();
							}
							finally
							{
								((IDisposable)val8)?.Dispose();
							}
							string[] array = new string[5] { "stone", "coach", "alch", "mage", "engineer" };
							foreach (string text2 in array)
							{
								SqliteCommand val9 = val.CreateCommand();
								try
								{
									val9.Transaction = val2;
									((DbCommand)(object)val9).CommandText = "INSERT OR IGNORE INTO cn110_guild_npc_r30(guild_id, npc, level, finish, contract) VALUES($g, $npc, 1, 0, 0)";
									val9.Parameters.AddWithValue("$g", (object)num3);
									val9.Parameters.AddWithValue("$npc", (object)text2);
									((DbCommand)(object)val9).ExecuteNonQuery();
								}
								finally
								{
									((IDisposable)val9)?.Dispose();
								}
							}
							for (int j = 400001060; j <= 400001067; j++)
							{
								SqliteCommand val10 = val.CreateCommand();
								try
								{
									val10.Transaction = val2;
									((DbCommand)(object)val10).CommandText = "INSERT OR IGNORE INTO cn110_guild_npc_ext_r30(guild_id, npc_id, level, finish, contract) VALUES($g, $id, 1, 0, 0)";
									val10.Parameters.AddWithValue("$g", (object)num3);
									val10.Parameters.AddWithValue("$id", (object)j);
									((DbCommand)(object)val10).ExecuteNonQuery();
								}
								finally
								{
									((IDisposable)val10)?.Dispose();
								}
							}
							((DbTransaction)(object)val2).Commit();
						}
						finally
						{
							((IDisposable)val2)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val)?.Dispose();
					}
					if (c.NativeGuild != null)
					{
						await c.NativeGuild.SyncOnlineCharacterAsync(characterId, ct);
					}
					return Results.Json(BuildGuildHallView(characterId));
				}
				catch (Exception ex)
				{
					return Results.BadRequest(new
					{
						error = "创建公会失败（可能公会名已存在）：" + ex.Message
					});
				}
			}));
		}));
		app.MapPost("/api/characters/{characterId:long}/guild-hall", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "请求体必须为有效的 JSON 对象。")
				});
			}
			long exp;
			long fund;
			long crystal;
			(long Exp, long Fund, long Crystal)? expected;
			string error;
			return (!TryParseGuildHallEdit(jsonObject, out exp, out fund, out crystal, out expected, out error)) ? Results.BadRequest(new { error }) : (await WithGateAsync(c, ct, async () =>
			{
				long num = 0L;
				SqliteConnection val = c.Database.Open();
				try
				{
					SqliteTransaction val2 = val.BeginTransaction(false);
					try
					{
						SqliteCommand val3 = val.CreateCommand();
						try
						{
							val3.Transaction = val2;
							((DbCommand)(object)val3).CommandText = "SELECT guild_id FROM cn110_guild_member_r28 WHERE character_id=$cid";
							val3.Parameters.AddWithValue("$cid", (object)characterId);
							object obj = ((DbCommand)(object)val3).ExecuteScalar();
							if (obj == null || obj == DBNull.Value)
							{
								return Results.NotFound(new
								{
									error = "该角色尚未加入公会。"
								});
							}
							num = Convert.ToInt64(obj, CultureInfo.InvariantCulture);
						}
						finally
						{
							((IDisposable)val3)?.Dispose();
						}
						if (expected.HasValue)
						{
							long num2 = 0L;
							long num3 = 0L;
							long num4 = 0L;
							SqliteCommand val4 = val.CreateCommand();
							try
							{
								val4.Transaction = val2;
								((DbCommand)(object)val4).CommandText = "SELECT exp, funds, crystal FROM cn110_guild_hall_r30 WHERE guild_id=$g";
								val4.Parameters.AddWithValue("$g", (object)num);
								SqliteDataReader val5 = val4.ExecuteReader();
								try
								{
									if (((DbDataReader)(object)val5).Read())
									{
										num2 = ((DbDataReader)(object)val5).GetInt64(0);
										num3 = ((DbDataReader)(object)val5).GetInt64(1);
										num4 = ((DbDataReader)(object)val5).GetInt64(2);
									}
								}
								finally
								{
									((IDisposable)val5)?.Dispose();
								}
							}
							finally
							{
								((IDisposable)val4)?.Dispose();
							}
							if (num2 != expected.Value.Exp || num3 != expected.Value.Fund || num4 != expected.Value.Crystal)
							{
								return Results.Conflict(new
								{
									error = "公会资源已被其他操作修改，请刷新后再保存。"
								});
							}
						}
						SqliteCommand val6 = val.CreateCommand();
						try
						{
							val6.Transaction = val2;
							((DbCommand)(object)val6).CommandText = "INSERT INTO cn110_guild_hall_r30(guild_id, exp, funds, crystal) VALUES($g, $e, $f, $c) ON CONFLICT(guild_id) DO UPDATE SET exp=$e, funds=$f, crystal=$c";
							val6.Parameters.AddWithValue("$g", (object)num);
							val6.Parameters.AddWithValue("$e", (object)exp);
							val6.Parameters.AddWithValue("$f", (object)fund);
							val6.Parameters.AddWithValue("$c", (object)crystal);
							((DbCommand)(object)val6).ExecuteNonQuery();
						}
						finally
						{
							((IDisposable)val6)?.Dispose();
						}
						((DbTransaction)(object)val2).Commit();
					}
					finally
					{
						((IDisposable)val2)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val)?.Dispose();
				}
				if (c.NativeGuild != null)
				{
					await c.NativeGuild.SyncOnlineGuildAsync(num, ct);
				}
				return Results.Json(BuildGuildHallView(characterId));
			}));
		}));
		app.MapPost("/api/characters/{characterId:long}/guild-hall/max", (Func<long, CancellationToken, Task<IResult>>)(async (long characterId, CancellationToken ct) => await WithGateAsync(c, ct, async () =>
		{
			long num = 0L;
			SqliteConnection val = c.Database.Open();
			try
			{
				Cn110GuildR28.EnsureTables(val);
				SqliteTransaction val2 = val.BeginTransaction(false);
				try
				{
					SqliteCommand val3 = val.CreateCommand();
					try
					{
						val3.Transaction = val2;
						((DbCommand)(object)val3).CommandText = "SELECT guild_id FROM cn110_guild_member_r28 WHERE character_id=$cid";
						val3.Parameters.AddWithValue("$cid", (object)characterId);
						object obj = ((DbCommand)(object)val3).ExecuteScalar();
						if (obj == null || obj == DBNull.Value)
						{
							return Results.NotFound(new
							{
								error = "该角色尚未加入公会。"
							});
						}
						num = Convert.ToInt64(obj, CultureInfo.InvariantCulture);
					}
					finally
					{
						((IDisposable)val3)?.Dispose();
					}
					SqliteCommand val4 = val.CreateCommand();
					try
					{
						val4.Transaction = val2;
						((DbCommand)(object)val4).CommandText = "INSERT INTO cn110_guild_hall_r30(guild_id, exp, funds, crystal) VALUES($g, 10000000, 1000000, 5000) ON CONFLICT(guild_id) DO UPDATE SET exp=10000000, funds=1000000, crystal=5000";
						val4.Parameters.AddWithValue("$g", (object)num);
						((DbCommand)(object)val4).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val4)?.Dispose();
					}
					long num2 = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 31536000;
					(string, int, bool)[] array = new (string, int, bool)[5]
					{
						("stone", 5, false),
						("coach", 4, true),
						("alch", 4, true),
						("mage", 4, true),
						("engineer", 4, true)
					};
					for (int i = 0; i < array.Length; i++)
					{
						(string, int, bool) tuple = array[i];
						string item = tuple.Item1;
						int item2 = tuple.Item2;
						bool item3 = tuple.Item3;
						SqliteCommand val5 = val.CreateCommand();
						try
						{
							val5.Transaction = val2;
							((DbCommand)(object)val5).CommandText = "INSERT INTO cn110_guild_npc_r30(guild_id, npc, level, finish, contract) VALUES($g, $npc, $lv, 0, $ct) ON CONFLICT(guild_id, npc) DO UPDATE SET level=$lv, finish=0, contract=$ct";
							val5.Parameters.AddWithValue("$g", (object)num);
							val5.Parameters.AddWithValue("$npc", (object)item);
							val5.Parameters.AddWithValue("$lv", (object)item2);
							val5.Parameters.AddWithValue("$ct", (object)(item3 ? num2 : 0));
							((DbCommand)(object)val5).ExecuteNonQuery();
						}
						finally
						{
							((IDisposable)val5)?.Dispose();
						}
					}
					for (int j = 400001060; j <= 400001067; j++)
					{
						bool flag = j >= 400001064;
						int num3 = (flag ? 4 : 5);
						SqliteCommand val6 = val.CreateCommand();
						try
						{
							val6.Transaction = val2;
							((DbCommand)(object)val6).CommandText = "INSERT INTO cn110_guild_npc_ext_r30(guild_id, npc_id, level, finish, contract) VALUES($g, $id, $lv, 0, $ct) ON CONFLICT(guild_id, npc_id) DO UPDATE SET level=$lv, finish=0, contract=$ct";
							val6.Parameters.AddWithValue("$g", (object)num);
							val6.Parameters.AddWithValue("$id", (object)j);
							val6.Parameters.AddWithValue("$lv", (object)num3);
							val6.Parameters.AddWithValue("$ct", (object)(flag ? num2 : 0));
							((DbCommand)(object)val6).ExecuteNonQuery();
						}
						finally
						{
							((IDisposable)val6)?.Dispose();
						}
					}
					((DbTransaction)(object)val2).Commit();
				}
				finally
				{
					((IDisposable)val2)?.Dispose();
				}
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
			if (c.NativeGuild != null)
			{
				await c.NativeGuild.SyncOnlineGuildAsync(num, ct);
			}
			return Results.Json(BuildGuildHallView(characterId));
		})));
		app.MapPost("/api/characters/{characterId:long}/guild-hall/finish-upgrade", (Func<long, CancellationToken, Task<IResult>>)(async (long characterId, CancellationToken ct) => await WithGateAsync(c, ct, async () =>
		{
			long num = 0L;
			SqliteConnection val = c.Database.Open();
			try
			{
				Cn110GuildR28.EnsureTables(val);
				SqliteTransaction val2 = val.BeginTransaction(false);
				try
				{
					SqliteCommand val3 = val.CreateCommand();
					try
					{
						val3.Transaction = val2;
						((DbCommand)(object)val3).CommandText = "SELECT guild_id FROM cn110_guild_member_r28 WHERE character_id=$cid";
						val3.Parameters.AddWithValue("$cid", (object)characterId);
						object obj = ((DbCommand)(object)val3).ExecuteScalar();
						if (obj == null || obj == DBNull.Value)
						{
							return Results.NotFound(new
							{
								error = "该角色尚未加入公会。"
							});
						}
						num = Convert.ToInt64(obj, CultureInfo.InvariantCulture);
					}
					finally
					{
						((IDisposable)val3)?.Dispose();
					}
					SqliteCommand val4 = val.CreateCommand();
					try
					{
						val4.Transaction = val2;
						((DbCommand)(object)val4).CommandText = "UPDATE cn110_guild_npc_r30 SET level=CASE WHEN npc='stone' THEN MIN(level+1, 5) ELSE MIN(level+1, 4) END, finish=0 WHERE guild_id=$g AND finish>0";
						val4.Parameters.AddWithValue("$g", (object)num);
						((DbCommand)(object)val4).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val4)?.Dispose();
					}
					SqliteCommand val5 = val.CreateCommand();
					try
					{
						val5.Transaction = val2;
						((DbCommand)(object)val5).CommandText = "UPDATE cn110_guild_npc_ext_r30 SET level=CASE WHEN npc_id<=400001063 THEN MIN(level+1, 5) ELSE MIN(level+1, 4) END, finish=0 WHERE guild_id=$g AND finish>0";
						val5.Parameters.AddWithValue("$g", (object)num);
						((DbCommand)(object)val5).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val5)?.Dispose();
					}
					((DbTransaction)(object)val2).Commit();
				}
				finally
				{
					((IDisposable)val2)?.Dispose();
				}
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
			if (c.NativeGuild != null)
			{
				await c.NativeGuild.SyncOnlineGuildAsync(num, ct);
			}
			return Results.Json(BuildGuildHallView(characterId));
		})));
		app.MapPost("/api/characters/{characterId:long}/delete-item", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			Cn115GmAdministration admin = c.Administration;
			if (admin == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					ok = false,
					error = "未找到该角色。"
				});
			}
			if (IsCharacterInGame(c, accId, characterId))
			{
				return Results.Conflict(new
				{
					ok = false,
					online = true,
					error = "当前角色在线，请先退回选角界面再删除物品。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					ok = false,
					error = (text ?? "请求体必须为有效的 JSON 对象。")
				});
			}
			long? optInst;
			string error;
			int? optDelSpace;
			int? optDelSlot;
			uint? optExpectedItem;
			string expectedRevision;
			return (!TryReadStrictOptionalLong(jsonObject, "instance", out optInst, out error) || !TryReadStrictOptionalInt(jsonObject, "listType", out optDelSpace, out error) || !TryReadStrictOptionalInt(jsonObject, "slot", out optDelSlot, out error) || !TryReadStrictOptionalUInt(jsonObject, "expectedItemId", out optExpectedItem, out error) || !TryReadStrictOptionalString(jsonObject, "expectedRevision", out expectedRevision, out error)) ? Results.BadRequest(new
			{
				ok = false,
				error = error
			}) : (await WithGateAsync(c, ct, () =>
			{
				if (IsCharacterInGame(c, accId, characterId))
				{
					return Results.Conflict(new
					{
						ok = false,
						online = true,
						error = "当前角色在线，请先退回选角界面再删除物品。"
					});
				}
				GmSnapshot gmSnapshot = admin.ToolSnapshot(accId, characterId);
				if (!string.IsNullOrWhiteSpace(expectedRevision) && !string.Equals(expectedRevision, gmSnapshot.Revision, StringComparison.Ordinal))
				{
					return Results.Conflict(new
					{
						ok = false,
						error = "背包快照已变化，请刷新背包后重试。"
					});
				}
				GmStoredItem gmStoredItem = null;
				long reqInst = optInst.GetValueOrDefault();
				if (reqInst > 0)
				{
					gmStoredItem = gmSnapshot.Items.FirstOrDefault((GmStoredItem i) => i.Instance == reqInst);
				}
				else if (optDelSpace.HasValue && optDelSlot.HasValue)
				{
					gmStoredItem = gmSnapshot.Items.FirstOrDefault((GmStoredItem i) => i.Space == optDelSpace.Value && i.Slot == optDelSlot.Value);
				}
				if (gmStoredItem == null)
				{
					return Results.NotFound(new
					{
						ok = false,
						error = "未找到该物品实例，请刷新背包重试。"
					});
				}
				if (optExpectedItem.HasValue && optExpectedItem.Value != 0 && gmStoredItem.Item != optExpectedItem.Value)
				{
					return Results.Conflict(new
					{
						ok = false,
						error = "槽位物品已变化，请刷新背包后重试。"
					});
				}
				GmWriteResult gmWriteResult = admin.ApplyProgression(characterId, "inventory-delete", new GmProgressionRequest(accId, Guid.NewGuid(), gmSnapshot.Revision, 0, 0, new long[1] { gmStoredItem.Instance }));
				return (!gmWriteResult.Ok) ? Results.BadRequest(new
				{
					ok = false,
					error = gmWriteResult.Error,
					message = gmWriteResult.Error
				}) : Results.Json(new
				{
					ok = true,
					message = "已通过服务端事务安全删除该格物品。"
				});
			}));
		}));
		app.MapPost("/api/characters/{characterId:long}/delete-items", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			Cn115GmAdministration admin = c.Administration;
			if (admin == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					ok = false,
					error = "未找到该角色。"
				});
			}
			if (IsCharacterInGame(c, accId, characterId))
			{
				return Results.Conflict(new
				{
					ok = false,
					online = true,
					error = "当前角色在线，请先退回选角界面再批量删除物品。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					ok = false,
					error = (text ?? "请求体必须为有效的 JSON 对象。")
				});
			}
			if (jsonObject.TryGetPropertyValue("items", out JsonNode jsonNode))
			{
				JsonArray itemsArr = jsonNode as JsonArray;
				if (itemsArr != null && itemsArr.Count != 0)
				{
					return await WithGateAsync(c, ct, () =>
					{
						if (IsCharacterInGame(c, accId, characterId))
						{
							return Results.Conflict(new
							{
								ok = false,
								online = true,
								error = "当前角色在线，请先退回选角界面再批量删除物品。"
							});
						}
						GmSnapshot gmSnapshot = admin.ToolSnapshot(accId, characterId);
						List<long> list = new List<long>();
						List<string> list2 = new List<string>();
						foreach (JsonNode item9 in itemsArr)
						{
							long? value;
							string error;
							int? optSp;
							int? optSl;
							uint? value2;
							if (!(item9 is JsonObject obj))
							{
								list2.Add("无效的物品条目");
							}
							else if (!TryReadStrictOptionalLong(obj, "instance", out value, out error) || !TryReadStrictOptionalInt(obj, "listType", out optSp, out error) || !TryReadStrictOptionalInt(obj, "slot", out optSl, out error) || !TryReadStrictOptionalUInt(obj, "itemId", out value2, out error))
							{
								list2.Add(error);
							}
							else
							{
								GmStoredItem gmStoredItem = null;
								long reqInst = value.GetValueOrDefault();
								if (reqInst > 0)
								{
									gmStoredItem = gmSnapshot.Items.FirstOrDefault((GmStoredItem i) => i.Instance == reqInst);
								}
								else if (optSp.HasValue && optSl.HasValue)
								{
									gmStoredItem = gmSnapshot.Items.FirstOrDefault((GmStoredItem i) => i.Space == optSp.Value && i.Slot == optSl.Value);
								}
								if (gmStoredItem == null)
								{
									list2.Add($"槽位 {optSp ?? (-1)}:{optSl ?? (-1)} 不存在");
								}
								else if (value2.HasValue && value2.Value != 0 && gmStoredItem.Item != value2.Value)
								{
									list2.Add($"槽位 {gmStoredItem.Space}:{gmStoredItem.Slot} 物品已变化");
								}
								else
								{
									byte space = gmStoredItem.Space;
									bool flag = (((uint)space <= 1u || space == 3 || space == 7) ? true : false);
									if (!flag || SqliteAccountMaterialStore.Contains(gmStoredItem.Item))
									{
										list2.Add($"#{gmStoredItem.Item}（空间 {gmStoredItem.Space}）不可直接删除");
									}
									else if (!list.Contains(gmStoredItem.Instance))
									{
										list.Add(gmStoredItem.Instance);
									}
								}
							}
						}
						if (list.Count == 0)
						{
							return Results.Json(new
							{
								ok = false,
								done = 0,
								failed = list2.Count,
								failedItems = list2,
								message = "没有可删除的有效物品。"
							});
						}
						int num = 0;
						string revision = gmSnapshot.Revision;
						for (int num2 = 0; num2 < list.Count; num2 += 1024)
						{
							long[] array = list.Skip(num2).Take(1024).ToArray();
							GmWriteResult gmWriteResult = admin.ApplyProgression(characterId, "inventory-delete", new GmProgressionRequest(accId, Guid.NewGuid(), revision, 0, 0, array));
							if (!gmWriteResult.Ok)
							{
								list2.Add(gmWriteResult.Error ?? "删除事务失败");
								break;
							}
							num += array.Length;
							revision = admin.ToolSnapshot(accId, characterId).Revision;
						}
						return Results.Json(new
						{
							ok = (num > 0),
							done = num,
							failed = list2.Count,
							failedItems = list2,
							message = ((list2.Count > 0) ? $"已删除 {num} 件物品，跳过/失败 {list2.Count} 项：{string.Join("；", list2.Take(3))}" : $"已批量删除 {num} 件物品。")
						});
					});
				}
			}
			return Results.BadRequest(new
			{
				ok = false,
				error = "请至少选择 1 件物品。"
			});
		}));
		app.MapPost("/api/characters/{characterId:long}/update-equipment", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			if (IsCharacterInGame(c, accId, characterId))
			{
				return Results.Conflict(new
				{
					error = "请先将角色退回选角界面再修改装备属性。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "参数无效。")
				});
			}
			JsonObject jsonObject2 = null;
			if (jsonObject.TryGetPropertyValue("attributes", out JsonNode jsonNode) && jsonNode != null)
			{
				if (!(jsonNode is JsonObject jsonObject3))
				{
					return Results.BadRequest(new
					{
						error = "attributes 字段必须为 JSON 对象。"
					});
				}
				jsonObject2 = jsonObject3;
			}
			if (!TryReadStrictOptionalLong(jsonObject, "instance", out long? value, out string error) || !TryReadStrictOptionalInt(jsonObject, "listType", out int? listType, out error) || !TryReadStrictOptionalInt(jsonObject, "slot", out int? slot, out error) || !TryReadStrictOptionalUInt(jsonObject, "expectedItemId", out uint? value2, out error))
			{
				return Results.BadRequest(new { error });
			}
			long instance = value.GetValueOrDefault();
			uint expectedItemId = value2.GetValueOrDefault();
			if (instance <= 0 && (!listType.HasValue || !slot.HasValue))
			{
				return Results.BadRequest(new
				{
					error = "缺少装备实例或槽位信息。"
				});
			}
			JsonObject obj = jsonObject2 ?? jsonObject;
			if (!TryReadStrictOptionalInt(obj, "upgradeLevel", out int? reqUpgrade, out error) || !TryReadStrictOptionalInt(obj, "amplifyAttr", out int? value3, out error) || !TryReadStrictOptionalInt(obj, "amplifyType", out int? value4, out error) || !TryReadStrictOptionalInt(obj, "forgingLevel", out int? reqForging, out error) || !TryReadStrictOptionalUInt(obj, "enchantCardId", out uint? reqCardId, out error) || !TryReadStrictOptionalInt(obj, "enchantTier", out int? reqCardTier, out error) || !TryReadStrictOptionalUShortArray(obj, "customOptionIds", out ushort[] value5, out error))
			{
				return Results.BadRequest(new { error });
			}
			int? reqAmplify = value3 ?? value4;
			ushort[] customOpts = ((value5 != null && value5.Length == 4) ? value5 : null);
			return await WithGateAsync(c, ct, () =>
			{
				if (IsCharacterInGame(c, accId, characterId))
				{
					return Results.Conflict(new
					{
						error = "请先将角色退回选角界面再修改装备属性。"
					});
				}
				try
				{
					SqliteConnection val = c.Database.Open();
					try
					{
						SqliteTransaction val2 = val.BeginTransaction(false);
						try
						{
							SqliteCommand val3 = val.CreateCommand();
							try
							{
								val3.Transaction = val2;
								if (instance > 0)
								{
									((DbCommand)(object)val3).CommandText = "SELECT instance_id, item_id, state FROM character_item WHERE instance_id=$inst AND character_id=$cid";
									val3.Parameters.AddWithValue("$inst", (object)instance);
									val3.Parameters.AddWithValue("$cid", (object)characterId);
								}
								else
								{
									((DbCommand)(object)val3).CommandText = "SELECT instance_id, item_id, state FROM character_item WHERE character_id=$cid AND space=$sp AND slot=$sl";
									val3.Parameters.AddWithValue("$cid", (object)characterId);
									val3.Parameters.AddWithValue("$sp", (object)listType.Value);
									val3.Parameters.AddWithValue("$sl", (object)slot.Value);
								}
								long num = 0L;
								uint num2 = 0u;
								byte[] array = null;
								SqliteDataReader val4 = val3.ExecuteReader();
								try
								{
									if (((DbDataReader)(object)val4).Read())
									{
										num = ((DbDataReader)(object)val4).GetInt64(0);
										num2 = checked((uint)((DbDataReader)(object)val4).GetInt64(1));
										array = (byte[])((DbDataReader)(object)val4)[2];
									}
								}
								finally
								{
									((IDisposable)val4)?.Dispose();
								}
								if (num <= 0 || array == null)
								{
									return Results.NotFound(new
									{
										error = "未找到该装备实例，请刷新背包重试。"
									});
								}
								if (expectedItemId != 0 && expectedItemId != num2)
								{
									return Results.Conflict(new
									{
										error = "槽位物品已变化，请刷新背包后重试。"
									});
								}
								if (array.Length != 212)
								{
									return Results.BadRequest(new
									{
										error = "非标准装备状态块，无法修改属性。"
									});
								}
								EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(array);
								byte b = (reqUpgrade.HasValue ? ((byte)Math.Clamp(reqUpgrade.Value, 0, 31)) : state.Reinforcement);
								byte b2 = (reqAmplify.HasValue ? ((byte)Math.Clamp(reqAmplify.Value, 0, 4)) : state.AmplifyType);
								ushort num3 = state.AmplifyValue;
								if (b2 == 0)
								{
									num3 = 0;
								}
								else if (num3 == 0)
								{
									ushort num4 = 0;
									if (c.Amplification != null)
									{
										PvfContentRecord pvfContentRecord = c.Administration?.Content?.FindEquipment(num2);
										if ((object)pvfContentRecord != null)
										{
											try
											{
												string rarity = c.Amplification.RequireAmplifiable(pvfContentRecord, b2);
												num4 = c.Amplification.InitialValue(b2, rarity);
											}
											catch
											{
											}
										}
									}
									num3 = (ushort)((num4 > 0) ? num4 : 50);
								}
								uint num5 = state.Card;
								byte cardLevel = state.CardLevel;
								if (reqCardId.HasValue)
								{
									if (reqCardId.Value == 0)
									{
										num5 = 0u;
										cardLevel = 0;
									}
									else
									{
										uint num6 = reqCardId.Value;
										PvfContentStore pvfContentStore = c.Administration?.Content;
										PvfContentRecord pvfContentRecord2 = pvfContentStore?.FindStackable(num6);
										if (pvfContentRecord2 != null)
										{
											string text2 = "";
											try
											{
												text2 = PvfStackableInventoryRules.Read(pvfContentRecord2).Type;
											}
											catch
											{
											}
											if (text2 == "[enchant waste]")
											{
												JsonElement[] array2 = PvfEnchantmentRules.Values(pvfContentRecord2.Sections, "[monster card id]");
												if (array2.Length != 1 || !array2[0].TryGetUInt32(out var value6) || value6 == 0)
												{
													return Results.BadRequest(new
													{
														error = $"宝珠 #{reqCardId.Value} 未绑定有效的怪物卡片 ID，无法直接写入附魔。"
													});
												}
												num6 = value6;
												pvfContentRecord2 = pvfContentStore?.FindStackable(num6);
											}
										}
										byte resolvedTier = (byte)Math.Clamp(reqCardTier.GetValueOrDefault(), 0, 255);
										if (pvfContentRecord2 != null)
										{
											try
											{
												PvfEnchantmentRules.Card card = PvfEnchantmentRules.ReadCard(pvfContentRecord2);
												PvfContentRecord pvfContentRecord3 = pvfContentStore?.FindEquipment(num2);
												if ((object)pvfContentRecord3 != null)
												{
													JsonElement[] array3 = PvfEnchantmentRules.Values(pvfContentRecord3.Sections, "[equipment type]");
													string value7 = ((array3.Length != 0) ? array3[0].GetString() : null);
													if (!string.IsNullOrEmpty(value7) && !card.EquipmentTypes.Contains(value7))
													{
														return Results.BadRequest(new
														{
															error = $"附魔卡片 #{num6} 不适用于该装备部位（{value7}）。"
														});
													}
												}
												if (!reqCardTier.HasValue || !card.Tiers.Any((PvfEnchantmentRules.Tier t) => t.Index == resolvedTier))
												{
													resolvedTier = card.Tiers.Max((PvfEnchantmentRules.Tier t) => t.Index);
												}
											}
											catch (InvalidDataException ex)
											{
												return Results.BadRequest(new
												{
													error = $"附魔卡片 #{num6} 校验失败：{ex.Message}"
												});
											}
										}
										num5 = num6;
										cardLevel = resolvedTier;
									}
								}
								byte[] array4 = EquipmentEnhancementCn115.Apply(array, new EquipmentEnhancementCn115.State(b, num5, cardLevel, b2, num3));
								if (num5 != 0)
								{
									PvfContentRecord pvfContentRecord4 = c.Administration?.Content?.FindEquipment(num2);
									if ((object)pvfContentRecord4 != null && PvfEquipmentRules.Read(pvfContentRecord4)?.Type == "[title name]")
									{
										array4.AsSpan(97, 4).Clear();
									}
								}
								if (reqForging.HasValue)
								{
									array4 = EquipmentForgingCn115.Apply(array4, (byte)Math.Clamp(reqForging.Value, 0, 8));
								}
								if (customOpts != null)
								{
									array4 = PvfEquipmentOptions.Default.Select(num2, array4, customOpts);
								}
								((DbParameterCollection)(object)val3.Parameters).Clear();
								((DbCommand)(object)val3).CommandText = "UPDATE character_item SET state=$st WHERE instance_id=$inst AND character_id=$cid";
								val3.Parameters.AddWithValue("$st", (object)array4);
								val3.Parameters.AddWithValue("$inst", (object)num);
								val3.Parameters.AddWithValue("$cid", (object)characterId);
								int num7 = ((DbCommand)(object)val3).ExecuteNonQuery();
								((DbTransaction)(object)val2).Commit();
								int value8 = reqForging ?? EquipmentForgingCn115.Read(array4);
								return (num7 > 0) ? Results.Json(new
								{
									ok = true,
									message = $"装备打造属性已保存（强化/增幅 +{b}，锻造 +{value8}），重新进入角色生效。"
								}) : Results.NotFound(new
								{
									error = "未找到该装备实例，请刷新背包重试。"
								});
							}
							finally
							{
								((IDisposable)val3)?.Dispose();
							}
						}
						finally
						{
							((IDisposable)val2)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val)?.Dispose();
					}
				}
				catch (Exception ex2)
				{
					return Results.BadRequest(new
					{
						error = "修改装备属性失败：" + ex2.Message
					});
				}
			});
		}));
		app.MapPost("/api/characters/{characterId:long}/equipment-mail", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			Cn115Mail mail = c.Mail;
			if (mail == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "参数无效。")
				});
			}
			if (!TryReadStrictOptionalUInt(jsonObject, "itemId", out uint? value, out string error) || !TryReadStrictOptionalInt(jsonObject, "count", out int? value2, out error) || !TryReadStrictOptionalString(jsonObject, "requestId", out string value3, out error))
			{
				return Results.BadRequest(new { error });
			}
			uint itemId = value.GetValueOrDefault();
			int num = Math.Clamp(value2 ?? 1, 1, 9);
			Guid requestId = TryGuid(value3);
			JsonObject jsonObject2 = null;
			if (jsonObject.TryGetPropertyValue("equipment", out JsonNode jsonNode) && jsonNode != null)
			{
				if (!(jsonNode is JsonObject jsonObject3))
				{
					return Results.BadRequest(new
					{
						error = "equipment 字段必须为 JSON 对象。"
					});
				}
				jsonObject2 = jsonObject3;
			}
			byte upg = 0;
			byte amp = 0;
			byte frg = 0;
			ushort[] customOpts = null;
			if (jsonObject2 != null)
			{
				if (!TryReadStrictOptionalInt(jsonObject2, "upgradeLevel", out int? value4, out error) || !TryReadStrictOptionalInt(jsonObject2, "amplifyType", out int? value5, out error) || !TryReadStrictOptionalInt(jsonObject2, "forgingLevel", out int? value6, out error) || !TryReadStrictOptionalUShortArray(jsonObject2, "customOptionIds", out customOpts, out error))
				{
					return Results.BadRequest(new { error });
				}
				upg = (byte)Math.Clamp(value4.GetValueOrDefault(), 0, 31);
				amp = (byte)Math.Clamp(value5.GetValueOrDefault(), 0, 4);
				frg = (byte)Math.Clamp(value6.GetValueOrDefault(), 0, 8);
			}
			if (itemId == 0)
			{
				return Results.BadRequest(new
				{
					error = "装备 ID 无效。"
				});
			}
			GmMailItem[] items = (from _ in Enumerable.Range(0, num)
				select new GmMailItem(itemId, 1u, null, upg, amp, frg, customOpts, 999999998u)).ToArray();
			try
			{
				return mail.Send(accId, characterId, requestId, items) ? Results.Json(new
				{
					success = true,
					message = $"已发送 {num} 封装备邮件至游戏邮箱。"
				}) : Results.Conflict(new
				{
					error = "邮件发送失败，请检查角色状态或邮箱容量。"
				});
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is KeyNotFoundException) ? true : false)
			{
				return Results.BadRequest(new
				{
					error = FormatMailError(ex)
				});
			}
		}));
		app.MapPost("/api/characters/{characterId:long}/stackable-mail", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			Cn115Mail mail = c.Mail;
			if (mail == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "参数无效。")
				});
			}
			if (!TryReadStrictOptionalUInt(jsonObject, "itemId", out uint? value, out string error) || !TryReadStrictOptionalUInt(jsonObject, "count", out uint? value2, out error) || !TryReadStrictOptionalString(jsonObject, "requestId", out string value3, out error))
			{
				return Results.BadRequest(new { error });
			}
			uint valueOrDefault = value.GetValueOrDefault();
			if (valueOrDefault == 0)
			{
				return Results.BadRequest(new
				{
					error = "物品 ID 无效。"
				});
			}
			uint count = Math.Max(1u, value2 ?? 1);
			Guid requestId = TryGuid(value3);
			try
			{
				return mail.Send(accId, characterId, requestId, new _003C_003Ez__ReadOnlySingleElementList<GmMailItem>(new GmMailItem(valueOrDefault, count, null, 0, 0, 0))) ? Results.Json(new
				{
					success = true,
					message = "物品邮件已发送。"
				}) : Results.Conflict(new
				{
					error = "邮件发送失败，请检查角色状态或邮箱容量。"
				});
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is KeyNotFoundException) ? true : false)
			{
				return Results.BadRequest(new
				{
					error = FormatMailError(ex)
				});
			}
		}));
		app.MapPost("/api/characters/{characterId:long}/weapon-mail", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			Cn115Mail mail = c.Mail;
			if (mail == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			var (jsonObject, text) = await ReadOptionalStrictJsonObjectAsync(req, ct);
			if (text != null)
			{
				return Results.BadRequest(new
				{
					error = text
				});
			}
			string value = null;
			if (jsonObject != null && !TryReadStrictOptionalString(jsonObject, "requestId", out value, out string error))
			{
				return Results.BadRequest(new { error });
			}
			Guid requestId = TryGuid(value);
			try
			{
				return mail.Send(accId, characterId, requestId, new _003C_003Ez__ReadOnlySingleElementList<GmMailItem>(new GmMailItem(100000001u, 1u, null, 0, 0, 0, null, 999999998u))) ? Results.Json(new
				{
					success = true,
					message = "测试武器邮件已发送。"
				}) : Results.Conflict(new
				{
					error = "邮件发送失败，请检查角色状态或邮箱容量。"
				});
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is KeyNotFoundException) ? true : false)
			{
				return Results.BadRequest(new
				{
					error = FormatMailError(ex)
				});
			}
		}));
		app.MapPost("/api/characters/{characterId:long}/weiyang-mail", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			Lazy<Cn115GmWeiyang> wy = c.Mail?.Weiyang;
			if (wy == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "未央物品参数无效。")
				});
			}
			if (!TryReadStrictOptionalString(jsonObject, "requestId", out string value, out string error))
			{
				return Results.BadRequest(new { error });
			}
			GmWeiyangItem gmWeiyangItem = null;
			if (jsonObject.TryGetPropertyValue("item", out JsonNode jsonNode) && jsonNode != null)
			{
				try
				{
					gmWeiyangItem = jsonNode.Deserialize<GmWeiyangItem>(WebJson);
				}
				catch (JsonException)
				{
					return Results.BadRequest(new
					{
						error = "未央物品参数格式无效。"
					});
				}
			}
			if (gmWeiyangItem == null)
			{
				return Results.BadRequest(new
				{
					error = "未央物品参数无效。"
				});
			}
			Guid requestId = TryGuid(value);
			try
			{
				return wy.Value.Send(accId, characterId, requestId, gmWeiyangItem) ? Results.Json(new
				{
					success = true,
					message = "已发送至游戏邮箱。"
				}) : Results.Conflict(new
				{
					error = "发送失败，请核对未央物品参数或邮箱容量。"
				});
			}
			catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is KeyNotFoundException) ? true : false)
			{
				return Results.BadRequest(new
				{
					error = FormatMailError(ex2)
				});
			}
		}));
		app.MapPost("/api/characters/{characterId:long}/avatar-mail", (Func<long, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, HttpRequest req, CancellationToken ct) =>
		{
			Cn115Mail mail = c.Mail;
			if (mail == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "参数无效。")
				});
			}
			List<uint> list = new List<uint>();
			if (jsonObject.TryGetPropertyValue("itemIds", out JsonNode jsonNode) && jsonNode != null)
			{
				if (!(jsonNode is JsonArray jsonArray))
				{
					return Results.BadRequest(new
					{
						error = "itemIds 字段必须为数组。"
					});
				}
				foreach (JsonNode item10 in jsonArray)
				{
					if (!TryNodeToUInt(item10, out var value))
					{
						return Results.BadRequest(new
						{
							error = "itemIds 元素必须为非负整数。"
						});
					}
					list.Add(value);
				}
			}
			if (jsonObject.TryGetPropertyValue("items", out JsonNode jsonNode2) && jsonNode2 != null)
			{
				if (!(jsonNode2 is JsonArray jsonArray2))
				{
					return Results.BadRequest(new
					{
						error = "items 字段必须为数组。"
					});
				}
				foreach (JsonNode item11 in jsonArray2)
				{
					if (!(item11 is JsonObject obj))
					{
						return Results.BadRequest(new
						{
							error = "items 元素必须为 JSON 对象。"
						});
					}
					if (!TryReadStrictOptionalUInt(obj, "item_id", out uint? value2, out string error) || !TryReadStrictOptionalUInt(obj, "itemId", out uint? value3, out error) || !TryReadStrictOptionalUInt(obj, "id", out uint? value4, out error))
					{
						return Results.BadRequest(new { error });
					}
					uint num = value2 ?? value3 ?? value4.GetValueOrDefault();
					if (num != 0)
					{
						list.Add(num);
					}
				}
			}
			if (!TryReadStrictOptionalUInt(jsonObject, "itemId", out uint? value5, out string error2))
			{
				return Results.BadRequest(new
				{
					error = error2
				});
			}
			if (value5.HasValue)
			{
				list.Add(value5.Value);
			}
			list = list.Where((uint x) => x != 0).Distinct().ToList();
			if (list.Count == 0)
			{
				return Results.BadRequest(new
				{
					error = "请选择要发送的装扮。"
				});
			}
			int num2 = 0;
			List<string> list2 = new List<string>();
			foreach (uint item12 in list)
			{
				try
				{
					if (mail.Send(accId, characterId, Guid.NewGuid(), new _003C_003Ez__ReadOnlySingleElementList<GmMailItem>(new GmMailItem(item12, 1u, null, 0, 0, 0))))
					{
						num2++;
					}
					else
					{
						list2.Add($"#{item12}：发送失败（请检查邮箱容量）");
					}
				}
				catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is KeyNotFoundException) ? true : false)
				{
					list2.Add($"#{item12}：{FormatMailError(ex)}");
				}
			}
			if (num2 == 0 && list2.Count > 0)
			{
				return Results.BadRequest(new
				{
					error = list2[0],
					skipped = list2
				});
			}
			string message = ((list2.Count > 0) ? $"已发送 {num2} 件装扮至游戏邮箱，跳过 {list2.Count} 件（{list2[0]}）。" : $"已发送 {num2} 件装扮至游戏邮箱。");
			return Results.Json(new
			{
				success = (num2 > 0),
				sent = num2,
				skipped = list2,
				message = message
			});
		}));
		app.MapPost("/api/inventory/send-multi", (Func<HttpRequest, CancellationToken, Task<IResult>>)(async (HttpRequest req, CancellationToken ct) =>
		{
			Cn115Mail mail = c.Mail;
			if (mail == null)
			{
				return Results.StatusCode(503);
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "参数无效。")
				});
			}
			if (!TryReadStrictOptionalLong(jsonObject, "targetCharacterId", out long? value, out string error) || !TryReadStrictOptionalLong(jsonObject, "characterId", out long? value2, out error) || !TryReadStrictOptionalLong(jsonObject, "sourceCharacterId", out long? value3, out error))
			{
				return Results.BadRequest(new { error });
			}
			long num = value ?? value2.GetValueOrDefault();
			long valueOrDefault = value3.GetValueOrDefault();
			long num2 = ResolveAccountId(c, num);
			long owner = GmPlayerAccess.AccountId(req.HttpContext);
			if (num2 != owner || valueOrDefault > 0 && ResolveAccountId(c, valueOrDefault) != owner)
				return Results.StatusCode(403);
			if (num2 <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到目标角色。"
				});
			}
			if (!jsonObject.TryGetPropertyValue("items", out JsonNode jsonNode) || !(jsonNode is JsonArray { Count: not 0 } jsonArray))
			{
				return Results.BadRequest(new
				{
					error = "未选择物品。"
				});
			}
			Dictionary<long, (uint, int, int, byte[], byte[], byte[])> dictionary = new Dictionary<long, (uint, int, int, byte[], byte[], byte[])>();
			Dictionary<(int, int), (uint, int, int, byte[], byte[], byte[])> dictionary2 = new Dictionary<(int, int), (uint, int, int, byte[], byte[], byte[])>();
			Dictionary<(int, int), GmInventoryRow> dictionary3 = null;
			if (valueOrDefault > 0)
			{
				long num3 = ResolveAccountId(c, valueOrDefault);
				if (num3 > 0)
				{
					if (c.Console != null)
					{
						dictionary3 = (from r in c.Console.Inventory(num3, valueOrDefault).Rows
							group r by ((int, int))(r.Space, r.Slot)).ToDictionary((IGrouping<(int, int), GmInventoryRow> g) => g.Key, (IGrouping<(int, int), GmInventoryRow> g) => g.First());
					}
					try
					{
						SqliteConnection val = c.Database.Open();
						try
						{
							SqliteCommand val2 = val.CreateCommand();
							try
							{
								((DbCommand)(object)val2).CommandText = "SELECT instance_id, item_id, space, slot, state, sockets, auxiliary FROM character_item WHERE character_id=$src";
								val2.Parameters.AddWithValue("$src", (object)valueOrDefault);
								SqliteDataReader val3 = val2.ExecuteReader();
								try
								{
									while (((DbDataReader)(object)val3).Read())
									{
										long @int = ((DbDataReader)(object)val3).GetInt64(0);
										uint item = checked((uint)((DbDataReader)(object)val3).GetInt64(1));
										int int2 = ((DbDataReader)(object)val3).GetInt32(2);
										int int3 = ((DbDataReader)(object)val3).GetInt32(3);
										byte[] item2 = (byte[])((DbDataReader)(object)val3)[4];
										byte[] item3 = (byte[])((DbDataReader)(object)val3)[5];
										byte[] item4 = (byte[])((DbDataReader)(object)val3)[6];
										dictionary2.TryAdd(value: dictionary[@int] = (item, int2, int3, item2, item3, item4), key: (int2, int3));
									}
								}
								finally
								{
									((IDisposable)val3)?.Dispose();
								}
							}
							finally
							{
								((IDisposable)val2)?.Dispose();
							}
						}
						finally
						{
							((IDisposable)val)?.Dispose();
						}
					}
					catch
					{
					}
				}
			}
			int num4 = 0;
			int num5 = 0;
			List<string> list = new List<string>();
			foreach (JsonNode item13 in jsonArray)
			{
				if (!(item13 is JsonObject obj2))
				{
					return Results.BadRequest(new
					{
						error = "items 元素必须为 JSON 对象。"
					});
				}
				if (!TryReadStrictOptionalLong(obj2, "instance", out long? value4, out error) || !TryReadStrictOptionalUInt(obj2, "itemId", out uint? value5, out error) || !TryReadStrictOptionalUInt(obj2, "count", out uint? value6, out error) || !TryReadStrictOptionalInt(obj2, "listType", out int? value7, out error) || !TryReadStrictOptionalInt(obj2, "slot", out int? value8, out error))
				{
					return Results.BadRequest(new { error });
				}
				uint num6 = value5.GetValueOrDefault();
				uint num7 = Math.Max(1u, value6 ?? 1);
				int num8 = value7 ?? (-1);
				int num9 = value8 ?? (-1);
				bool flag = false;
				(uint, int, int, byte[], byte[], byte[]) value9 = default;
				if (value4.HasValue && value4.Value > 0 && dictionary.TryGetValue(value4.Value, out value9))
				{
					flag = true;
				}
				else if (num8 >= 0 && num9 >= 0 && dictionary2.TryGetValue((num8, num9), out value9))
				{
					flag = true;
				}
				bool flag2 = false;
				if (dictionary3 != null && dictionary3.TryGetValue((num8, num9), out var value10))
				{
					if (num6 == 0)
					{
						num6 = value10.Item;
					}
					flag2 = value10.Kind == "stackable";
					num7 = ((!flag2) ? 1u : Math.Min(num7, Math.Max(1u, value10.Quantity)));
				}
				else if (flag)
				{
					if (num6 == 0)
					{
						(num6, _, _, _, _, _) = value9;
					}
					flag2 = c.Console?.Find(num6)?.Kind == "stackable";
				}
				if (num6 != 0)
				{
					try
					{
						if (flag && (!flag2 || value9.Item2 == 48) && value9.Item1 == num6 && value9.Item4.Length == 212)
						{
							MailAttachment item5 = new MailAttachment(num6, 1u, value9.Item4.ToArray(), value9.Item5.ToArray(), value9.Item6.ToArray());
							if (mail.SendAttachments(num2, num, Guid.NewGuid(), new _003C_003Ez__ReadOnlySingleElementList<MailAttachment>(item5)))
							{
								num4++;
								num5++;
							}
							else
							{
								list.Add($"#{num6}：发送失败（请检查邮箱容量）");
							}
						}
						else if (mail.Send(num2, num, Guid.NewGuid(), new _003C_003Ez__ReadOnlySingleElementList<GmMailItem>(new GmMailItem(num6, num7, null, 0, 0, 0))))
						{
							num4++;
						}
						else
						{
							list.Add($"#{num6}：发送失败（请检查邮箱容量）");
						}
					}
					catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is KeyNotFoundException) ? true : false)
					{
						list.Add($"#{num6}：{FormatMailError(ex)}");
					}
				}
			}
			if (num4 == 0 && list.Count > 0)
			{
				return Results.BadRequest(new
				{
					error = list[0],
					skipped = list
				});
			}
			string text2 = ((num5 > 0) ? $"已批量发送 {num4} 封物品邮件（其中 {num5} 件装备/装扮/司南完整保留原属性）。" : $"已批量发送 {num4} 封物品邮件。");
			if (list.Count > 0)
			{
				text2 += $" 跳过 {list.Count} 项（{list[0]}）。";
			}
			return Results.Json(new
			{
				ok = (num4 > 0),
				sent = num4,
				preserved = num5,
				skipped = list,
				message = text2
			});
		}));
		app.MapPost("/api/characters/{characterId:long}/titles/fill", (Func<long, CancellationToken, Task<IResult>>)(async (long characterId, CancellationToken ct) =>
		{
			Cn115GmAdministration admin = c.Administration;
			if (admin == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			if (IsCharacterInGame(c, accId, characterId))
			{
				return Results.Conflict(new
				{
					error = "请先将角色退回选角界面再填满称号簿。"
				});
			}
			Cn115TitleAchievementStore titleStore = c.TitleAchievementStore ?? new Cn115TitleAchievementStore(c.Database);
			return await WithGateAsync(c, ct, () =>
			{
				if (IsCharacterInGame(c, accId, characterId))
				{
					return Results.Conflict(new
					{
						error = "请先将角色退回选角界面再填满称号簿。"
					});
				}
				Cn115TitleAchievementCatalog titleAchievementCatalog = c.TitleAchievementCatalog;
				IReadOnlyList<int> readOnlyList2;
				if (titleAchievementCatalog == null || titleAchievementCatalog.Count <= 0)
				{
					IReadOnlyList<int> readOnlyList = admin.Content?.QuestRecords().Where((PvfContentRecord q) => q.Id > 0 && q.Id < 65535 && IsTitleQuest(q.Sections)).Select((PvfContentRecord q) => (int)q.Id)
						.Distinct()
						.Order()
						.ToArray() ?? Array.Empty<int>();
					readOnlyList2 = readOnlyList;
				}
				else
				{
					readOnlyList2 = titleAchievementCatalog.QuestIds;
				}
				IReadOnlyList<int> readOnlyList3 = readOnlyList2;
				if (readOnlyList3.Count == 0)
				{
					return Results.StatusCode(503);
				}
				string backup = GmV18Graduation.BackupDatabase(c.Database.DatabasePath);
				long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
				int num = titleStore.CompleteAll(accId, characterId, readOnlyList3, now);
				return (num == 0) ? Results.Json(new
				{
					ok = true,
					completed = 0,
					total = readOnlyList3.Count,
					backup = backup,
					message = $"称号簿成就已全部完成（共 {readOnlyList3.Count} 项），无需重复写入。"
				}) : Results.Json(new
				{
					ok = true,
					completed = num,
					total = readOnlyList3.Count,
					backup = backup,
					message = $"称号簿已填满：新增完成 {num} 项称号成就（总计 {readOnlyList3.Count} 项），已自动备份数据库，重新进入角色生效。"
				});
			});
		}));
		app.MapPost("/api/characters/{characterId:long}/{action}", (Func<long, string, HttpRequest, CancellationToken, Task<IResult>>)(async (long characterId, string action, HttpRequest req, CancellationToken ct) =>
		{
			Cn115GmAdministration admin = c.Administration;
			if (admin == null)
			{
				return Results.StatusCode(503);
			}
			long accId = ResolveAccountId(c, characterId);
			if (accId <= 0)
			{
				return Results.NotFound(new
				{
					error = "未找到该角色。"
				});
			}
			var (jsonObject, text) = await ReadOptionalStrictJsonObjectAsync(req, ct);
			if (text != null)
			{
				return Results.BadRequest(new
				{
					error = text
				});
			}
			JsonObject obj = jsonObject ?? new JsonObject();
			if (!TryReadStrictOptionalString(obj, "revision", out string value, out string error) || !TryReadStrictOptionalString(obj, "expectedRevision", out string value2, out error) || !TryReadStrictOptionalString(obj, "requestId", out string value3, out error))
			{
				return Results.BadRequest(new { error });
			}
			string rev = value ?? value2 ?? admin.ToolSnapshot(accId, characterId).Revision;
			Guid reqId = TryGuid(value3);
			if (action is "set-sp" or "set-tp" or "repair-tutorial")
			{
				if (string.IsNullOrWhiteSpace(value ?? value2) || !Guid.TryParse(value3, out Guid id) || id == Guid.Empty)
					return Results.BadRequest(new { error = "请刷新角色后重新提交。" });
				if (action != "repair-tutorial" && !TryReadStrictLongRange(obj, "value", 0, int.MaxValue, out _, out error))
					return Results.BadRequest(new { error });
			}
			if (action == "paradox-main-tickets")
			{
				if (!TryReadStrictLongRange(obj, "value", 1L, 65535L, out long ticketAdd, out string error2))
				{
					return Results.BadRequest(new
					{
						error = error2
					});
				}
				if (IsAccountInGame(c, accId))
				{
					return Results.Conflict(new
					{
						error = "请先将账号下所有角色退回选角界面再增加迷宫中心次数。"
					});
				}
				return await WithGateAsync(c, ct, () =>
				{
					if (IsAccountInGame(c, accId))
					{
						return Results.Conflict(new
						{
							error = "请先将账号下所有角色退回选角界面再增加迷宫中心次数。"
						});
					}
					Cn110ParadoxTicketGrantResult cn110ParadoxTicketGrantResult = new Cn110ParadoxStoreR25(c.Database).GrantMainTickets(accId, characterId, reqId, (int)ticketAdd);
					switch (cn110ParadoxTicketGrantResult.Status)
					{
					case Cn110ParadoxTicketGrantStatus.Applied:
					case Cn110ParadoxTicketGrantStatus.Replayed:
						return Results.Json(new
						{
							success = true,
							centerTickets = cn110ParadoxTicketGrantResult.CenterTickets,
							replay = (cn110ParadoxTicketGrantResult.Status == Cn110ParadoxTicketGrantStatus.Replayed),
							message = $"已为账号增加 {ticketAdd} 次迷宫中心系统次数，当前共 {cn110ParadoxTicketGrantResult.CenterTickets} 次。"
						});
					case Cn110ParadoxTicketGrantStatus.NotOwned:
						return Results.NotFound(new
						{
							error = "角色不属于该账号。"
						});
					case Cn110ParadoxTicketGrantStatus.NotOpened:
						return Results.Conflict(new
						{
							error = "请先在游戏中打开迷宫，再返回选角后操作。"
						});
					case Cn110ParadoxTicketGrantStatus.Overflow:
						return Results.Conflict(new
						{
							error = "中心系统次数已接近上限，无法继续增加。"
						});
					default:
						return Results.Conflict(new
						{
							error = "迷宫状态更新失败。"
						});
					}
				});
			}
			bool flag;
			switch (action)
			{
			case "band-energy":
			case "pass-exp":
			case "egs-seals":
			case "egs-box":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				if (!TryReadStrictOptionalLong(obj, "value", out long? optSpecVal, out error))
				{
					return Results.BadRequest(new { error });
				}
				switch (action)
				{
				case "pass-exp":
				case "egs-seals":
				case "egs-box":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				bool isAccountAct = flag;
				if (isAccountAct ? IsAccountInGame(c, accId) : IsCharacterInGame(c, accId, characterId))
				{
					return Results.Conflict(new
					{
						error = "请先退回选角界面再修改活动数据。"
					});
				}
				return await WithGateAsync(c, ct, () => (isAccountAct ? IsAccountInGame(c, accId) : IsCharacterInGame(c, accId, characterId)) ? Results.Conflict(new
				{
					error = "请先退回选角界面再修改活动数据。"
				}) : HandleSpecialActivityEdit(c, accId, characterId, action, reqId, optSpecVal.GetValueOrDefault()));
			}
			if (action == "grow")
			{
				if (IsCharacterInGame(c, accId, characterId))
				{
					return Results.Conflict(new
					{
						error = "请先将角色退回选角界面再转职/觉醒。"
					});
				}
				if (!TryReadStrictOptionalInt(obj, "growType", out int? value4, out error) || !TryReadStrictOptionalInt(obj, "value", out int? value5, out error) || !TryReadStrictOptionalInt(obj, "subGrowType", out int? value6, out error) || !TryReadStrictOptionalInt(obj, "awakening", out int? value7, out error) || !TryReadStrictOptionalInt(obj, "slot", out int? value8, out error))
				{
					return Results.BadRequest(new { error });
				}
				int growth = value4 ?? value5.GetValueOrDefault();
				int awaken = value6 ?? value7 ?? value8.GetValueOrDefault();
				return await WithGateAsync(c, ct, () =>
				{
					if (IsCharacterInGame(c, accId, characterId))
					{
						return Results.Conflict(new
						{
							error = "请先将角色退回选角界面再转职/觉醒。"
						});
					}
					GmWriteResult gmWriteResult = admin.ApplyProgression(characterId, "growtype", new GmProgressionRequest(accId, reqId, rev, growth, awaken));
					return (!gmWriteResult.Ok) ? Results.BadRequest(new
					{
						error = gmWriteResult.Error
					}) : Results.Json(new
					{
						success = true,
						message = "转职/觉醒已保存，重新进入角色生效。"
					});
				});
			}
			string text2 = action;
			if ((text2 == "complete-quests" || text2 == "unlock-special-slots") ? true : false)
			{
				if (IsCharacterInGame(c, accId, characterId))
				{
					return Results.Conflict(new
					{
						error = "请先将角色退回选角界面再执行此操作。"
					});
				}
				string mapped = ((action == "complete-quests") ? "complete-main-quests" : "unlock-special-slots");
				return await WithGateAsync(c, ct, () =>
				{
					if (IsCharacterInGame(c, accId, characterId))
					{
						return Results.Conflict(new
						{
							error = "请先将角色退回选角界面再执行此操作。"
						});
					}
					GmWriteResult gmWriteResult = admin.ApplyProgression(characterId, mapped, new GmProgressionRequest(accId, reqId, rev));
					return (!gmWriteResult.Ok) ? Results.BadRequest(new
					{
						error = gmWriteResult.Error
					}) : Results.Json(new
					{
						success = true,
						message = ((action == "complete-quests") ? "历史主线任务已一键完成。" : "左槽 / 右槽 / 耳环已全部开启。")
					});
				});
			}
			if (action == "delete-mail")
			{
				if (IsCharacterInGame(c, accId, characterId))
				{
					return Results.Conflict(new
					{
						error = "请先将角色退回选角界面再删除邮件。"
					});
				}
				if (!TryReadStrictOptionalLongArray(obj, "mailIds", out long[] value9, out error))
				{
					return Results.BadRequest(new { error });
				}
				long[] mailIds = value9 ?? Array.Empty<long>();
				return await WithGateAsync(c, ct, () =>
				{
					if (IsCharacterInGame(c, accId, characterId))
					{
						return Results.Conflict(new
						{
							error = "请先将角色退回选角界面再删除邮件。"
						});
					}
					GmWriteResult gmWriteResult = admin.ApplyProgression(characterId, "mail-delete", new GmProgressionRequest(accId, reqId, rev, 0, 0, null, mailIds));
					return (!gmWriteResult.Ok) ? Results.BadRequest(new
					{
						error = gmWriteResult.Error
					}) : Results.Json(new
					{
						success = true,
						message = $"已删除 {mailIds.Length} 封邮件。"
					});
				});
			}
			bool isAccountSharedAction = action == "cube";
			if (isAccountSharedAction && IsAccountInGame(c, accId))
			{
				return Results.Conflict(new
				{
					error = "该账号下有角色在线，请先全部退回选角界面再修改共享晶体仓库。"
				});
			}
			if (!isAccountSharedAction && IsCharacterInGame(c, accId, characterId) && action != "cera" && action != "black-diamond")
			{
				return Results.Conflict(new
				{
					error = "请先将角色退回选角界面再修改此项。"
				});
			}
			if (!TryReadStrictOptionalLong(obj, "value", out long? value10, out error) || !TryReadStrictOptionalInt(obj, "listType", out int? explicitListType, out error) || !TryReadStrictOptionalString(obj, "mode", out string spMode, out error) || !TryReadStrictOptionalInt(obj, "slot", out int? value11, out error) || !TryReadStrictOptionalUInt(obj, "expectedItemId", out uint? value12, out error) || !TryReadStrictOptionalLongArray(obj, "mailIds", out long[] mailIdsArr, out error))
			{
				return Results.BadRequest(new { error });
			}
			long value13 = value10.GetValueOrDefault();
			int listType = explicitListType.GetValueOrDefault();
			int slot = value11.GetValueOrDefault();
			uint expectedItemId = value12.GetValueOrDefault();
			return await WithGateAsync(c, ct, () =>
			{
				if (isAccountSharedAction && IsAccountInGame(c, accId))
				{
					return Results.Conflict(new
					{
						error = "该账号下有角色在线，请先全部退回选角界面再修改共享晶体仓库。"
					});
				}
				if (!isAccountSharedAction && IsCharacterInGame(c, accId, characterId) && action != "cera" && action != "black-diamond")
				{
					return Results.Conflict(new
					{
						error = "请先将角色退回选角界面再修改此项。"
					});
				}
				try
				{
					long value14 = value13;
					int listType2 = listType;
					string text3 = action;
					bool flag2 = ((text3 == "add-sp" || text3 == "add-tp") ? true : false);
					if (flag2 && !explicitListType.HasValue && value13 >= 0)
					{
						if (string.Equals(spMode, "sub", StringComparison.OrdinalIgnoreCase))
						{
							JsonElement jsonElement = JsonSerializer.SerializeToElement(admin.ToolProgress(accId, characterId, online: false));
							long num = ((action == "add-sp") ? jsonElement.GetProperty("remainingSp").GetInt64() : jsonElement.GetProperty("bonusTp").GetInt64());
							long num2 = num - value13;
							value14 = -1 - num2;
							listType2 = 17;
						}
						else
						{
							listType2 = 0;
						}
					}
					admin.ToolApply(characterId, action, new GmToolEdit(accId, reqId, rev, value14, listType2, slot, expectedItemId, rev, mailIdsArr));
					if (string.Equals(action, "level", StringComparison.OrdinalIgnoreCase))
					{
						new SqliteStoryDigestStore(c.Database).Accept(accId, characterId);
					}
					return Results.Json(new
					{
						success = true,
						message = "服务端已确认保存，重新进入角色生效。",
						revision = admin.ToolSnapshot(accId, characterId).Revision
					});
				}
				catch (Exception ex)
				{
					return Results.BadRequest(new
					{
						error = ex.Message
					});
				}
			});
		}));
		object? BuildGuildHallView(long characterId)
		{
			SqliteConnection val = c.Database.Open();
			try
			{
				Cn110GuildR28.EnsureTables(val);
				long num = 0L;
				string guild = "";
				string name = "";
				int rank = 5;
				long weeklyContrib = 0L;
				long totalContrib = 0L;
				SqliteCommand val2 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val2).CommandText = "SELECT g.guild_id, g.name, m.rank, ch.name, COALESCE(m.weekly_contrib, 0), COALESCE(m.total_contrib, 0)\r\n                    FROM cn110_guild_member_r28 m\r\n                    JOIN cn110_guild_r28 g ON g.guild_id = m.guild_id\r\n                    JOIN character ch ON ch.character_id = m.character_id\r\n                    WHERE m.character_id=$cid";
					val2.Parameters.AddWithValue("$cid", (object)characterId);
					SqliteDataReader val3 = val2.ExecuteReader();
					try
					{
						if (!((DbDataReader)(object)val3).Read())
						{
							return null;
						}
						num = ((DbDataReader)(object)val3).GetInt64(0);
						guild = ((DbDataReader)(object)val3).GetString(1);
						rank = ((DbDataReader)(object)val3).GetInt32(2);
						name = ((DbDataReader)(object)val3).GetString(3);
						weeklyContrib = ((DbDataReader)(object)val3).GetInt64(4);
						totalContrib = ((DbDataReader)(object)val3).GetInt64(5);
					}
					finally
					{
						((IDisposable)val3)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val2)?.Dispose();
				}
				long num2 = 0L;
				long fund = 0L;
				long crystal = 0L;
				long todayExperience = 0L;
				long mileage = 0L;
				SqliteCommand val4 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val4).CommandText = "SELECT h.exp, h.funds, h.crystal, COALESCE(he.today_exp, 0), COALESCE(he.mileage, 0)\r\n                    FROM cn110_guild_hall_r30 h\r\n                    LEFT JOIN cn110_guild_hall_ext_r30 he ON he.guild_id = h.guild_id\r\n                    WHERE h.guild_id=$g";
					val4.Parameters.AddWithValue("$g", (object)num);
					SqliteDataReader val5 = val4.ExecuteReader();
					try
					{
						if (((DbDataReader)(object)val5).Read())
						{
							num2 = ((DbDataReader)(object)val5).GetInt64(0);
							fund = ((DbDataReader)(object)val5).GetInt64(1);
							crystal = ((DbDataReader)(object)val5).GetInt64(2);
							todayExperience = ((DbDataReader)(object)val5).GetInt64(3);
							mileage = ((DbDataReader)(object)val5).GetInt64(4);
						}
					}
					finally
					{
						((IDisposable)val5)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
				(string, int, int, bool)[] source = new (string, int, int, bool)[8]
				{
					("stone", 400001060, 5, false),
					(null, 400001061, 5, false),
					(null, 400001062, 5, false),
					(null, 400001063, 5, false),
					("coach", 400001064, 4, true),
					("alch", 400001065, 4, true),
					("mage", 400001066, 4, true),
					("engineer", 400001067, 4, true)
				};
				Dictionary<string, (int Level, long Finish, long Contract)> npcLegacyRows = new Dictionary<string, (int, long, long)>(StringComparer.OrdinalIgnoreCase);
				SqliteCommand val6 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val6).CommandText = "SELECT npc, level, finish, contract FROM cn110_guild_npc_r30 WHERE guild_id=$g";
					val6.Parameters.AddWithValue("$g", (object)num);
					SqliteDataReader val7 = val6.ExecuteReader();
					try
					{
						while (((DbDataReader)(object)val7).Read())
						{
							npcLegacyRows[((DbDataReader)(object)val7).GetString(0)] = (((DbDataReader)(object)val7).GetInt32(1), ((DbDataReader)(object)val7).GetInt64(2), ((DbDataReader)(object)val7).GetInt64(3));
						}
					}
					finally
					{
						((IDisposable)val7)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val6)?.Dispose();
				}
				Dictionary<int, (int Level, long Finish, long Contract)> npcExtRows = new Dictionary<int, (int, long, long)>();
				SqliteCommand val8 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val8).CommandText = "SELECT npc_id, level, finish, contract FROM cn110_guild_npc_ext_r30 WHERE guild_id=$g";
					val8.Parameters.AddWithValue("$g", (object)num);
					SqliteDataReader val9 = val8.ExecuteReader();
					try
					{
						while (((DbDataReader)(object)val9).Read())
						{
							npcExtRows[((DbDataReader)(object)val9).GetInt32(0)] = (((DbDataReader)(object)val9).GetInt32(1), ((DbDataReader)(object)val9).GetInt64(2), ((DbDataReader)(object)val9).GetInt64(3));
						}
					}
					finally
					{
						((IDisposable)val9)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val8)?.Dispose();
				}
				int num3 = ((!npcLegacyRows.TryGetValue("stone", out (int, long, long) value)) ? 1 : Math.Clamp(value.Item1, 1, 5));
				int grade = Math.Clamp(num3 - 1, 0, 4);
				int level = gmGuildCatalog.ResolveGuildLevel(num3, num2);
				long gradeFullExperience = gmGuildCatalog.GradeFullExp(num3);
				long maxGuildExp = gmGuildCatalog.MaxGuildExp;
				long maximumFund = gmGuildCatalog.MaxFundsForStoneLevel(num3);
				long crystalLimit = gmGuildCatalog.MaxCrystal;
				long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
				var npcs = source.Select(((string LegacyKey, int Id, int MaxLv, bool Contract) s) =>
				{
					(int, long, long) tuple = ((s.LegacyKey != null && npcLegacyRows.TryGetValue(s.LegacyKey, out (int, long, long) value2)) ? value2 : ((!npcExtRows.TryGetValue(s.Id, out (int, long, long) value3)) ? (1, 0L, 0L) : value3));
					return new
					{
						npc = s.Id,
						level = Math.Clamp(tuple.Item1, 1, s.MaxLv),
						maximumLevel = s.MaxLv,
						upgradeEnd = tuple.Item2,
						contract = s.Contract,
						contractEnd = tuple.Item3
					};
				}).ToArray();
				return new
				{
					guild = guild,
					guildId = num,
					name = name,
					rank = rank,
					grade = grade,
					level = level,
					experience = num2,
					todayExperience = todayExperience,
					gradeFullExperience = gradeFullExperience,
					maximumExperience = maxGuildExp,
					fund = fund,
					maximumFund = maximumFund,
					crystal = crystal,
					crystalLimit = crystalLimit,
					mileage = mileage,
					weeklyContrib = weeklyContrib,
					totalContrib = totalContrib,
					weeklyContribAim = gmGuildCatalog.WeeklyContribAim,
					now = now,
					npcs = npcs
				};
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
		}
	}

	private static void MapItemRoutes(WebApplication app, ServerComposition c)
	{
		app.MapGet("/api/equipment", (Func<HttpRequest, IResult>)((HttpRequest req) =>
		{
			Cn115GmConsole console = c.Console;
			if (console == null || !console.HasIndex)
			{
				return Results.Json(new
				{
					items = Array.Empty<object>(),
					total = 0
				});
			}
			string query = req.Query["q"].FirstOrDefault();
			string text = req.Query["type"].FirstOrDefault();
			string type = (string.IsNullOrWhiteSpace(text) ? null : (text.StartsWith('[') ? text : ("[" + text + "]")));
			int? num = TryInt(req.Query["rarity"].FirstOrDefault());
			int? rarity = ((num.HasValue && num.Value >= 0) ? num : ((int?)null));
			int minLevel = Math.Max(0, TryInt(req.Query["minLevel"].FirstOrDefault()).GetValueOrDefault());
			int maxLevel = Math.Max(0, TryInt(req.Query["maxLevel"].FirstOrDefault()) ?? 150);
			int offset = Math.Max(0, TryInt(req.Query["offset"].FirstOrDefault()).GetValueOrDefault());
			int limit = Math.Clamp(TryInt(req.Query["limit"].FirstOrDefault()) ?? 35, 1, 200);
			string text2 = req.Query["job"].FirstOrDefault();
			int? num2 = TryInt(text2);
			string job = ((!num2.HasValue) ? (string.IsNullOrWhiteSpace(text2) ? null : (text2.StartsWith('[') ? text2 : ("[" + text2.Trim() + "]"))) : ((num2.Value >= 0 && num2.Value < JobKeys.Length) ? JobKeys[num2.Value] : null));
			GmBrowsePage gmBrowsePage = console.Browse(new ItemIndexFilter(query, "equipment", type, rarity, minLevel, maxLevel, null, null, job), limit, offset);
			var items = gmBrowsePage.Rows.Select((GmBrowseRow r) => new
			{
				id = r.Id,
				name = r.Name,
				level = r.Level,
				rarity = r.Rarity.GetValueOrDefault(),
				type = (r.Type ?? "").Trim(new char[2] { '[', ']' }),
				durability = 35
			}).ToArray();
			return Results.Json(new
			{
				items = items,
				total = gmBrowsePage.Total,
				offset = gmBrowsePage.Offset,
				limit = gmBrowsePage.Limit
			});
		}));
		app.MapGet("/gmfull", (Func<HttpRequest, IResult>)((HttpRequest req) => Results.Json(new
		{
			items = Array.Empty<object>()
		})));
		app.MapGet("/api/equipment/{item:long}/custom-options", (Func<long, IResult>)((long item) =>
		{
			if (c.Mail == null)
			{
				return Results.StatusCode(503);
			}
			return (item <= 0 || item > uint.MaxValue) ? Results.BadRequest(new
			{
				error = "物品 ID 无效。"
			}) : Results.Json(c.Mail.CustomOptions((uint)item));
		}));
		app.MapGet("/api/stackable-types", (Func<IResult>)(() =>
		{
			Cn115GmConsole console = c.Console;
			if (console == null || !console.HasIndex)
			{
				return Results.Json(Array.Empty<object>());
			}
			var data = (from x in console.Categories().Categories
				where x.Kind == "stackable" && x.Count > 0
				orderby x.Count descending
				select new
				{
					type = x.Type,
					label = StackableTypeLabels.GetValueOrDefault(x.Type, x.Type.Trim(new char[2] { '[', ']' })),
					count = x.Count
				}).ToArray();
			return Results.Json(data);
		}));
		app.MapGet("/api/stackables", (Func<HttpRequest, IResult>)((HttpRequest req) =>
		{
			Cn115GmConsole console = c.Console;
			if (console == null || !console.HasIndex)
			{
				return Results.Json(new
				{
					items = Array.Empty<object>(),
					total = 0
				});
			}
			string query = req.Query["q"].FirstOrDefault();
			string text = req.Query["type"].FirstOrDefault();
			string type = (string.IsNullOrWhiteSpace(text) ? null : (text.StartsWith('[') ? text : ("[" + text + "]")));
			int offset = Math.Max(0, TryInt(req.Query["offset"].FirstOrDefault()).GetValueOrDefault());
			int limit = Math.Clamp(TryInt(req.Query["limit"].FirstOrDefault()) ?? 35, 1, 200);
			GmBrowsePage gmBrowsePage = console.Browse(new ItemIndexFilter(query, "stackable", type, null, 0, 0, null), limit, offset);
			Cn115GmWeiyang wy = ((!gmBrowsePage.Rows.Any((GmBrowseRow r) => string.Equals(r.Type, "[compass]", StringComparison.OrdinalIgnoreCase))) ? null : c.Mail?.Weiyang?.Value);
			Cn115BootstrapOptions boot = c.Config.Game.Bootstrap;
			var items = gmBrowsePage.Rows.Select((GmBrowseRow r) => new
			{
				id = r.Id,
				name = r.Name,
				level = r.Level,
				rarity = r.Rarity.GetValueOrDefault(),
				type = (r.Type ?? "").Trim(new char[2] { '[', ']' }),
				stackLimit = ComputeStackableMaxSend(r.Id, r.Type, r.StackLimit, boot),
				description = DescribeStackableRestriction(r.Id, r.Type, wy)
			}).ToArray();
			return Results.Json(new
			{
				items = items,
				total = gmBrowsePage.Total,
				offset = gmBrowsePage.Offset,
				limit = gmBrowsePage.Limit
			});
		}));
		app.MapGet("/api/enchant/cards", (Func<HttpRequest, IResult>)((HttpRequest req) =>
		{
			Cn115GmConsole console = c.Console;
			if (console == null || !console.HasIndex)
			{
				return Results.Json(new
				{
					part = "",
					cards = Array.Empty<object>(),
					hint = "物品索引未加载"
				});
			}
			uint num = (uint.TryParse(req.Query["itemId"].FirstOrDefault(), out var result) ? result : 0u);
			string text = (((num != 0) ? console.Find(num) : null)?.Type ?? "").Trim(new char[2] { '[', ']' }) switch
			{
				"weapon" => "武器", 
				"coat" => "上衣", 
				"pants" => "下装", 
				"shoulder" => "头肩", 
				"waist" => "腰带", 
				"shoes" => "鞋", 
				"amulet" => "项链", 
				"wrist" => "手镯", 
				"ring" => "戒指", 
				"support" => "辅助装备", 
				"magic stone" => "魔法石", 
				"earring" => "耳环", 
				"title name" => "称号", 
				"creature" => "宠物", 
				_ => "通用装备", 
			};
			PvfContentStore pvfContentStore = c.Administration?.Content;
			PvfContentRecord pvfContentRecord = ((num == 0) ? null : pvfContentStore?.FindEquipment(num));
			string value = null;
			if (pvfContentRecord != null)
			{
				try
				{
					JsonElement[] array = PvfEnchantmentRules.Values(pvfContentRecord.Sections, "[equipment type]");
					if (array.Length != 0)
					{
						value = array[0].GetString();
					}
				}
				catch
				{
				}
			}
			Dictionary<uint, (uint, string, byte, int, string, string)> dictionary = new Dictionary<uint, (uint, string, byte, int, string, string)>();
			if (pvfContentStore != null)
			{
				GmBrowsePage gmBrowsePage = console.Browse(new ItemIndexFilter(null, "stackable", "[material expert job]", null, 0, 0, null), 1000, 0);
				foreach (GmBrowseRow item4 in from r in gmBrowsePage.Rows
					orderby r.Rarity.GetValueOrDefault() descending, r.Id descending
					select r)
				{
					PvfContentRecord pvfContentRecord2 = pvfContentStore.FindStackable(item4.Id);
					if (!(pvfContentRecord2 == null))
					{
						PvfEnchantmentRules.Card card;
						try
						{
							card = PvfEnchantmentRules.ReadCard(pvfContentRecord2);
						}
						catch
						{
							continue;
						}
						if (string.IsNullOrEmpty(value) || card.EquipmentTypes.Contains(value))
						{
							byte b = card.Tiers.Max((PvfEnchantmentRules.Tier t) => t.Index);
							string item = FormatEnchantCardDesc(card, b, item4.Name);
							dictionary.TryAdd(card.Item, (card.Item, item4.Name, b, item4.Rarity.GetValueOrDefault(), item, "card"));
						}
					}
				}
				GmBrowsePage gmBrowsePage2 = console.Browse(new ItemIndexFilter(null, "stackable", "[enchant waste]", null, 0, 0, null), 1000, 0);
				foreach (GmBrowseRow item5 in from r in gmBrowsePage2.Rows
					orderby r.Rarity.GetValueOrDefault() descending, r.Id descending
					select r)
				{
					PvfContentRecord pvfContentRecord3 = pvfContentStore.FindStackable(item5.Id);
					if (!(pvfContentRecord3 == null))
					{
						JsonElement[] array2;
						try
						{
							array2 = PvfEnchantmentRules.Values(pvfContentRecord3.Sections, "[monster card id]");
						}
						catch
						{
							continue;
						}
						if (array2.Length == 1 && array2[0].TryGetUInt32(out var value2) && value2 != 0)
						{
							PvfContentRecord pvfContentRecord4 = pvfContentStore.FindStackable(value2);
							if (!(pvfContentRecord4 == null))
							{
								PvfEnchantmentRules.Card card2;
								try
								{
									card2 = PvfEnchantmentRules.ReadCard(pvfContentRecord4);
								}
								catch
								{
									continue;
								}
								if (pvfContentRecord != null)
								{
									try
									{
										if (!PvfEnchantmentRules.Allows(pvfContentRecord3, card2, pvfContentRecord))
										{
											continue;
										}
									}
									catch
									{
										continue;
									}
								}
								byte b2 = card2.Tiers.Max((PvfEnchantmentRules.Tier t) => t.Index);
								string item2 = console.Names(new _003C_003Ez__ReadOnlySingleElementList<uint>(value2)).GetValueOrDefault(value2) ?? item5.Name;
								string item3 = FormatEnchantCardDesc(card2, b2, item5.Name);
								if (!dictionary.ContainsKey(card2.Item))
								{
									dictionary[card2.Item] = (card2.Item, item2, b2, item5.Rarity.GetValueOrDefault(), item3, "bead");
								}
							}
						}
					}
				}
			}
			var array3 = dictionary.Values.OrderByDescending(((uint CardId, string Name, byte Tier, int Rarity, string Desc, string Group) x) => x.Rarity).ThenByDescending(((uint CardId, string Name, byte Tier, int Rarity, string Desc, string Group) x) => x.Tier).ThenByDescending(((uint CardId, string Name, byte Tier, int Rarity, string Desc, string Group) x) => x.CardId)
				.Take(150)
				.Select(((uint CardId, string Name, byte Tier, int Rarity, string Desc, string Group) x) => new
				{
					cardId = x.CardId,
					name = x.Name,
					tier = x.Tier,
					desc = x.Desc,
					group = x.Group
				})
				.ToArray();
			string hint = ((array3.Length != 0) ? $"已按「{text}」部位匹配 {array3.Length} 张真实附魔卡片（默认写入满阶属性）。" : ("当前未匹配到适用于「" + text + "」部位的附魔卡片。"));
			return Results.Json(new
			{
				part = text,
				cards = array3,
				hint = hint
			});
		}));
		app.MapGet("/api/equipment/{item:long}/icon", new Func<long, IResult>(ServeIcon));
		app.MapGet("/api/stackables/{item:long}/icon", new Func<long, IResult>(ServeIcon));
		app.MapGet("/api/items/{item:long}/icon", new Func<long, IResult>(ServeIcon));
		app.MapGet("/api/avatar-sets/{item:long}/icon", new Func<long, IResult>(ServeIcon));
		app.MapGet("/api/resources/{item:long}", (Func<long, IResult>)((long item) =>
		{
			Cn115GmConsole console = c.Console;
			if (console == null || item <= 0 || item > uint.MaxValue)
			{
				return Results.Json(new
				{
					kind = "unknown",
					detail = (object)null
				});
			}
			GmBrowseRow gmBrowseRow = console.Find((uint)item);
			if (gmBrowseRow == null)
			{
				return Results.Json(new
				{
					kind = "unknown",
					detail = (object)null
				});
			}
			string kind = ((gmBrowseRow.Kind == "equipment") ? "equipment" : "stackables");
			object preview = null;
			try
			{
				preview = console.Preview((uint)item);
			}
			catch
			{
			}
			int defaultStackLimit = c.Config.Game.Bootstrap.ShopDefaultStackLimit > 0 && c.Config.Game.Bootstrap.ShopDefaultStackLimit <= int.MaxValue
				? (int)c.Config.Game.Bootstrap.ShopDefaultStackLimit
				: 1_000_000;
			int resolvedStackLimit = gmBrowseRow.Kind == "equipment"
				? 1
				: (gmBrowseRow.StackLimit is > 0 ? gmBrowseRow.StackLimit.Value : defaultStackLimit);
			return Results.Json(new
			{
				kind = kind,
				detail = new
				{
					item = new
					{
						id = gmBrowseRow.Id,
						name = gmBrowseRow.Name,
						rarity = gmBrowseRow.Rarity.GetValueOrDefault(),
						type = (gmBrowseRow.Type ?? "").Trim(new char[2] { '[', ']' }),
						level = gmBrowseRow.Level,
						durability = 35,
						stackLimit = resolvedStackLimit
					},
					equipment_type = (gmBrowseRow.Type ?? "").Trim(new char[2] { '[', ']' }),
					minimum_level = gmBrowseRow.Level,
					explain = "",
					preview = preview,
					fields = new Dictionary<string, object>()
				}
			});
		}));
		app.MapGet("/api/weiyang/catalog", (Func<IResult>)(() =>
		{
			Lazy<Cn115GmWeiyang> lazy = c.Mail?.Weiyang;
			return (lazy != null) ? Results.Json(lazy.Value.Catalog) : Results.StatusCode(503);
		}));
		IResult ServeIcon(long item)
		{
			if (c.Console == null || !c.Console.HasIcons || item <= 0 || item > uint.MaxValue)
			{
				return Results.NotFound();
			}
			byte[] array = c.Console.Icon((uint)item);
			if (array == null)
			{
				return Results.NotFound();
			}
			return Results.Bytes(array, "image/png");
		}
	}

	private static void MapRulesAndActivitiesRoutes(WebApplication app, ServerComposition c)
	{
		app.MapGet("/api/dungeon-rules/catalog", (Func<IResult>)(() =>
		{
			PvfGmDungeonCatalog pvfGmDungeonCatalog = c.GmDungeonCatalog?.Value;
			return (pvfGmDungeonCatalog != null) ? Results.Json(new
			{
				catalogVersion = pvfGmDungeonCatalog.Fingerprint,
				dungeons = pvfGmDungeonCatalog.Dungeons
			}) : Results.StatusCode(503);
		}));
		app.MapGet("/api/dungeon-rules/details", (Func<IResult>)(() =>
		{
			PvfGmDungeonCatalog pvfGmDungeonCatalog = c.GmDungeonCatalog?.Value;
			return (pvfGmDungeonCatalog != null) ? Results.Json(pvfGmDungeonCatalog.Details) : Results.StatusCode(503);
		}));
		app.MapGet("/api/dungeon-rules/names", (Func<IResult>)(() =>
		{
			PvfGmDungeonCatalog pvfGmDungeonCatalog = c.GmDungeonCatalog?.Value;
			if (pvfGmDungeonCatalog == null)
			{
				return Results.Json(new Dictionary<string, object>());
			}
			Dictionary<string, object> dictionary = new Dictionary<string, object>();
			Cn115GmDungeonRules.Dungeon[] dungeons = pvfGmDungeonCatalog.Dungeons;
			foreach (Cn115GmDungeonRules.Dungeon dungeon in dungeons)
			{
				string name = Path.GetFileNameWithoutExtension(dungeon.Path ?? "") ?? $"副本 {dungeon.Id}";
				dictionary[dungeon.Id.ToString()] = new
				{
					name = name,
					category = dungeon.Category
				};
			}
			return Results.Json(dictionary);
		}));
		app.MapGet("/api/dungeon-rules/state", (Func<IResult>)(() =>
		{
			Cn115GmDungeonRules cn115GmDungeonRules = c.GmDungeonRules?.Value;
			return (cn115GmDungeonRules != null) ? Results.Json(DungeonRulesStatePayload(cn115GmDungeonRules.Read())) : Results.StatusCode(503);
		}));
		app.MapPost("/api/dungeon-rules/state", (Func<HttpRequest, CancellationToken, Task<IResult>>)(async (HttpRequest req, CancellationToken ct) =>
		{
			Cn115GmDungeonRules store = c.GmDungeonRules?.Value;
			if (store == null)
			{
				return Results.StatusCode(503);
			}
			var (saveRequest, text) = await ReadStrictJsonAsync<Cn115GmDungeonRules.SaveRequest>(req, ct);
			if (saveRequest == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "规则请求体无效。")
				});
			}
			try
			{
				return Results.Json(DungeonRulesStatePayload(store.Save(saveRequest)));
			}
			catch (RevisionConflictException ex)
			{
				return Results.Conflict(new
				{
					error = ex.Message
				});
			}
			catch (Exception ex2)
			{
				return Results.BadRequest(new
				{
					error = ex2.Message
				});
			}
		}));
		app.MapPost("/api/dungeon-rules/preview", (Func<HttpRequest, CancellationToken, Task<IResult>>)(async (HttpRequest req, CancellationToken ct) =>
		{
			Cn115GmDungeonRules store = c.GmDungeonRules?.Value;
			PvfGmDungeonCatalog cat = c.GmDungeonCatalog?.Value;
			if (store == null || cat == null)
			{
				return Results.StatusCode(503);
			}
			var (body, text) = await ReadStrictJsonAsync<Cn115GmDungeonRules.SaveRequest>(req, ct);
			if (body == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "规则请求体无效。")
				});
			}
			try
			{
				store.Validate(body.Rules);
				Cn115GmDungeonRules.Match[] matches = (from d in cat.Dungeons
					select Cn115GmDungeonRules.Evaluate(d, body.Rules) into m
					where m.RuleId.HasValue
					select m).ToArray();
				return Results.Json(new
				{
					runtimeConnected = GmNativeRuntime.Read(c.Config).Connected,
					matches = matches
				});
			}
			catch (Exception ex)
			{
				return Results.BadRequest(new
				{
					error = ex.Message
				});
			}
		}));
		app.MapGet("/api/dungeon-rules/drop-rates", (Func<IResult>)(() => (c.GmDrops != null) ? Results.Json(c.GmDrops.Read()) : Results.StatusCode(503)));
		app.MapPost("/api/dungeon-rules/drop-rates", (Func<HttpRequest, CancellationToken, Task<IResult>>)(async (HttpRequest req, CancellationToken ct) =>
		{
			if (c.GmDrops == null)
			{
				return Results.StatusCode(503);
			}
			var (dropRateState, text) = await ReadStrictJsonAsync<DropRateState>(req, ct);
			if (dropRateState == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "掉落配置无效。")
				});
			}
			try
			{
				DropRateState dropRateState2 = c.GmDrops.Read();
				DropRateState request = dropRateState with
				{
					EarlySkillCustomization = dropRateState2.EarlySkillCustomization,
					Access = (dropRateState.Access ?? dropRateState2.Access)
				};
				DropRateState saved = c.GmDrops.Save(request);
				c.Log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "GM", $"更新全局规则: freeEntryMaterials={saved.Access.FreeEntryMaterials}, infiniteFatigue={saved.Access.InfiniteFatigue}, ignoreDaily={saved.Access.IgnoreDailyEntryLimits}, ignoreWeekly={saved.Access.IgnoreWeeklyEntryLimits}, ignoreReward={saved.Access.IgnoreRewardLimits}, ignoreOdyssey={saved.Access.IgnoreOdysseyMonthlyCreationLimits}, ignoreItemPeriodLimits={saved.Access.IgnoreItemPeriodLimits}");
				if (dropRateState2.Access.IgnoreOdysseyMonthlyCreationLimits != saved.Access.IgnoreOdysseyMonthlyCreationLimits)
				{
					await c.NotifyOdysseyCreationLimitsChangedAsync(ct);
				}
				return Results.Json(saved);
			}
			catch (RevisionConflictException ex)
			{
				return Results.Conflict(new
				{
					error = ex.Message
				});
			}
			catch (Exception ex2)
			{
				return Results.BadRequest(new
				{
					error = ex2.Message
				});
			}
		}));
		app.MapGet("/api/dungeon-rules/drop-regions", (Func<IResult>)(() => (c.GmDropCatalog == null) ? Results.StatusCode(503) : Results.Json(new
		{
			scopes = c.GmDropCatalog.Scopes,
			pvfFingerprint = c.GmDropCatalog.Fingerprint
		})));
		app.MapPost("/api/dungeon-rules/drop-preview", (Func<HttpRequest, CancellationToken, Task<IResult>>)(async (HttpRequest req, CancellationToken ct) =>
		{
			if (c.GmDropCatalog == null)
			{
				return Results.StatusCode(503);
			}
			var (previewRequest, text) = await ReadStrictJsonAsync<PvfGmDropCatalog.PreviewRequest>(req, ct);
			return (previewRequest == null) ? Results.BadRequest(new
			{
				error = (text ?? "预览参数无效。")
			}) : Results.Json(c.GmDropCatalog.Preview(previewRequest));
		}));
		app.MapGet("/api/dungeon-rules/early-skill-customization", (Func<IResult>)(() =>
		{
			if (c.GmDrops == null)
			{
				return Results.StatusCode(503);
			}
			DropRateState dropRateState = c.GmDrops.Read();
			return Results.Json(new
			{
				Revision = dropRateState.Revision,
				enabled = dropRateState.EarlySkillCustomization
			});
		}));
		app.MapPost("/api/dungeon-rules/early-skill-customization", (Func<HttpRequest, CancellationToken, Task<IResult>>)(async (HttpRequest req, CancellationToken ct) =>
		{
			if (c.GmDrops == null)
			{
				return Results.StatusCode(503);
			}
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "请求体必须为有效的 JSON 对象。")
				});
			}
			if (!TryParseEarlySkillCustomizationRequest(jsonObject, out bool enabled, out Guid? revision, out string error))
			{
				return Results.BadRequest(new { error });
			}
			DropRateState dropRateState = c.GmDrops.Read();
			if (revision.HasValue && revision.Value != dropRateState.Revision)
			{
				return Results.Conflict(new
				{
					error = "配置已被修改，请重新读取后保存。"
				});
			}
			try
			{
				DropRateState dropRateState2 = c.GmDrops.Save(dropRateState with
				{
					EarlySkillCustomization = enabled
				});
				return Results.Json(new
				{
					Revision = dropRateState2.Revision,
					enabled = dropRateState2.EarlySkillCustomization
				});
			}
			catch (RevisionConflictException ex)
			{
				return Results.Conflict(new
				{
					error = ex.Message
				});
			}
		}));
		app.MapGet("/api/activities", (Func<IResult>)(() => (c.Activities != null) ? Results.Json(c.Activities.View()) : Results.StatusCode(503)));
		app.MapPost("/api/activities", (Func<HttpRequest, CancellationToken, Task<IResult>>)(async (HttpRequest req, CancellationToken ct) =>
		{
			if (c.Activities == null)
			{
				return Results.StatusCode(503);
			}
			var (activityChangeRequest, text) = await ReadStrictJsonAsync<ActivityChangeRequest>(req, ct);
			if (activityChangeRequest == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "活动请求体无效。")
				});
			}
			try
			{
				c.Activities.Apply(activityChangeRequest);
				return Results.Json(c.Activities.View());
			}
			catch (Exception ex)
			{
				return Results.BadRequest(new
				{
					error = ex.Message
				});
			}
		}));
		object DungeonRulesStatePayload(Cn115GmDungeonRules.State st)
		{
			GmNativeRuntime.Status status = GmNativeRuntime.Read(c.Config);
			return new
			{
				state = st,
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
				runtimeNote = status.Note,
				runtime = status
			};
		}
	}

	private static void MapWardrobeRoutes(WebApplication app, ServerComposition c)
	{
		app.MapGet("/api/items/page", (Func<HttpRequest, IResult>)((HttpRequest req) =>
		{
			Cn115GmConsole console = c.Console;
			if (console == null || !console.HasIndex)
			{
				return Results.Json(new
				{
					configured = false,
					items = Array.Empty<object>(),
					total = 0
				});
			}
			string query = req.Query["q"].FirstOrDefault();
			string text = req.Query["kind"].FirstOrDefault();
			if (string.IsNullOrWhiteSpace(text))
			{
				text = "equipment";
			}
			string text2 = req.Query["tag"].FirstOrDefault() ?? req.Query["slot"].FirstOrDefault() ?? req.Query["type"].FirstOrDefault();
			string type = (string.IsNullOrWhiteSpace(text2) ? null : (text2.StartsWith('[') ? text2 : ("[" + text2.Trim() + "]")));
			int? num = TryInt(req.Query["rarity"].FirstOrDefault());
			int? rarity = ((num.HasValue && num.Value >= 0) ? num : ((int?)null));
			string job = NormalizeJobFilter(req.Query["job"].FirstOrDefault());
			int offset = Math.Max(0, TryInt(req.Query["offset"].FirstOrDefault()).GetValueOrDefault());
			int limit = Math.Clamp(TryInt(req.Query["limit"].FirstOrDefault()) ?? 18, 1, 200);
			GmBrowsePage gmBrowsePage = console.Browse(new ItemIndexFilter(query, text, type, rarity, 0, 0, null, null, job), limit, offset);
			var items = gmBrowsePage.Rows.Select((GmBrowseRow r) => new
			{
				item_id = r.Id,
				id = r.Id,
				name = r.Name,
				rarity = r.Rarity.GetValueOrDefault(),
				level = r.Level,
				type = (r.Type ?? "").Trim(new char[2] { '[', ']' }),
				tag = (r.Type ?? "").Trim(new char[2] { '[', ']' }),
				slot = MapAvatarSlotKey(r.Type),
				set_index = r.SetIndex
			}).ToArray();
			return Results.Json(new
			{
				configured = true,
				items = items,
				total = gmBrowsePage.Total,
				offset = gmBrowsePage.Offset,
				limit = gmBrowsePage.Limit
			});
		}));
		app.MapGet("/api/avatars", (Func<HttpRequest, IResult>)((HttpRequest req) =>
		{
			Cn115GmConsole console = c.Console;
			if (console == null || !console.HasIndex)
			{
				return Results.Json(new
				{
					configured = false,
					items = Array.Empty<object>(),
					total = 0
				});
			}
			string query = req.Query["q"].FirstOrDefault();
			string text = req.Query["slot"].FirstOrDefault();
			string type = (string.IsNullOrWhiteSpace(text) ? "[coat avatar]" : (text.StartsWith('[') ? text : ("[" + text.Trim() + "]")));
			string job = NormalizeJobFilter(req.Query["job"].FirstOrDefault());
			int offset = Math.Max(0, TryInt(req.Query["offset"].FirstOrDefault()).GetValueOrDefault());
			int limit = Math.Clamp(TryInt(req.Query["limit"].FirstOrDefault()) ?? 40, 1, 200);
			GmBrowsePage gmBrowsePage = console.Browse(new ItemIndexFilter(query, "equipment", type, null, 0, 0, null, null, job), limit, offset);
			var items = gmBrowsePage.Rows.Select((GmBrowseRow r) => new
			{
				item_id = r.Id,
				name = r.Name,
				rarity = r.Rarity.GetValueOrDefault(),
				slot = MapAvatarSlotKey(r.Type),
				set_index = r.SetIndex
			}).ToArray();
			return Results.Json(new
			{
				configured = true,
				items = items,
				total = gmBrowsePage.Total
			});
		}));
		app.MapGet("/api/avatar-sets", (Func<HttpRequest, IResult>)((HttpRequest req) =>
		{
			Cn115GmConsole console = c.Console;
			if (console == null || !console.HasIndex)
			{
				return Results.Json(new
				{
					configured = false,
					sets = Array.Empty<object>(),
					items = Array.Empty<object>(),
					total = 0
				});
			}
			string query = req.Query["q"].FirstOrDefault();
			string job = NormalizeJobFilter(req.Query["job"].FirstOrDefault());
			int offset = Math.Max(0, TryInt(req.Query["offset"].FirstOrDefault()).GetValueOrDefault());
			int limit = Math.Clamp(TryInt(req.Query["limit"].FirstOrDefault()) ?? 18, 1, 100);
			GmBrowsePage gmBrowsePage = console.Browse(new ItemIndexFilter(query, "equipment", "[coat avatar]", null, 0, 0, null, null, job), limit, offset);
			List<object> list = new List<object>(gmBrowsePage.Rows.Count);
			foreach (GmBrowseRow row in gmBrowsePage.Rows)
			{
				var items = (row.SetIndex.HasValue ? (from m in console.Set(row.Id, 16, 0).Rows.Where((GmBrowseRow m) =>
					{
						switch (MapAvatarSlotKey(m.Type))
						{
						case "hair":
						case "skin":
						case "coat":
						case "face":
						case "aurora":
						case "breast":
						case "weapon":
						case "pants":
						case "shoes":
						case "waist":
						case "hat":
							return true;
						default:
							return false;
						}
					})
					group m by MapAvatarSlotKey(m.Type) into g
					select g.First() into m
					select new
					{
						slot = MapAvatarSlotKey(m.Type),
						item = new
						{
							item_id = m.Id,
							name = m.Name,
							rarity = m.Rarity.GetValueOrDefault()
						}
					}).ToArray() : new[]
				{
					new
					{
						slot = "coat",
						item = new
						{
							item_id = row.Id,
							name = row.Name,
							rarity = row.Rarity.GetValueOrDefault()
						}
					}
				});
				list.Add(new
				{
					package = new
					{
						item_id = row.Id,
						name = row.Name,
						rarity = row.Rarity.GetValueOrDefault(),
						extra = new
						{
							source = "market",
							reference = (row.SetIndex.HasValue ? $"套装 #{row.SetIndex.Value}" : "单件上衣")
						}
					},
					items = items
				});
			}
			return Results.Json(new
			{
				configured = true,
				sets = list,
				total = gmBrowsePage.Total,
				offset = gmBrowsePage.Offset,
				limit = gmBrowsePage.Limit
			});
		}));
		app.MapGet("/api/items/{item:long}/detail", (Func<long, IResult>)((long item) =>
		{
			Cn115GmConsole console = c.Console;
			if (console == null || item <= 0 || item > uint.MaxValue)
			{
				return Results.NotFound();
			}
			GmBrowseRow gmBrowseRow = console.Find((uint)item);
			if (gmBrowseRow == null)
			{
				return Results.NotFound();
			}
			object[] array;
			if (!gmBrowseRow.SetIndex.HasValue)
			{
				array = Array.Empty<object>();
			}
			else
			{
				object[] array2 = console.Set((uint)item, 20, 0).Rows.Select((GmBrowseRow r) => new
				{
					item_id = r.Id,
					name = r.Name,
					slot = (r.Type ?? "").Trim(new char[2] { '[', ']' })
				}).ToArray();
				array = array2;
			}
			object[] set_items = array;
			return Results.Json(new
			{
				item_id = gmBrowseRow.Id,
				name = gmBrowseRow.Name,
				rarity = gmBrowseRow.Rarity.GetValueOrDefault(),
				slot = (gmBrowseRow.Type ?? "").Trim(new char[2] { '[', ']' }),
				set_items = set_items
			});
		}));
		app.MapGet("/api/avatar/base", (Func<IResult>)(() => Results.Json(new
		{
			ok = false,
			layers = Array.Empty<object>(),
			message = "装扮浏览与直接发件已就绪；实时纸娃娃贴图渲染需独立客户端 NPK 解析器。"
		})));
		app.MapGet("/api/avatar/frame", (Func<IResult>)(() => Results.NotFound()));
		app.MapGet("/api/avatar/aura-frame", (Func<IResult>)(() => Results.NotFound()));
		app.MapGet("/api/avatar/aura-comp", (Func<IResult>)(() => Results.NotFound()));
		app.MapGet("/api/wardrobe-drafts/{**rest}", (Func<IResult>)(() => Results.Json(new
		{
			drafts = Array.Empty<object>()
		})));
		app.MapPost("/api/wardrobe-drafts/{**rest}", (Func<IResult>)(() => Results.Json(new
		{
			ok = true
		})));
		app.MapPost("/api/wardrobe/share/encode", (Func<HttpRequest, CancellationToken, Task<IResult>>)(async (HttpRequest req, CancellationToken ct) =>
		{
			string s = await new StreamReader(req.Body).ReadToEndAsync(ct);
			return Results.Json(new
			{
				code = Convert.ToBase64String(Encoding.UTF8.GetBytes(s))
			});
		}));
		app.MapPost("/api/wardrobe/share/decode", (Func<HttpRequest, CancellationToken, Task<IResult>>)(async (HttpRequest req, CancellationToken ct) =>
		{
			var (jsonObject, text) = await ReadStrictJsonObjectAsync(req, ct);
			if (jsonObject == null)
			{
				return Results.BadRequest(new
				{
					error = (text ?? "分享码请求体无效。")
				});
			}
			if (!TryReadStrictRequiredString(jsonObject, "code", out string value, out string error))
			{
				return Results.BadRequest(new { error });
			}
			try
			{
				string text2 = Encoding.UTF8.GetString(Convert.FromBase64String(value));
				using (JsonDocument.Parse(text2))
				{
					return Results.Content(text2, "application/json");
				}
			}
			catch
			{
				return Results.BadRequest(new
				{
					error = "分享码无效。"
				});
			}
		}));
		static string MapAvatarSlotKey(string? rawType)
		{
			string text = (rawType ?? "").Trim(new char[2] { '[', ']' }).ToLowerInvariant();
			return text switch
			{
				"hair avatar" => "hair", 
				"hat avatar" => "hat", 
				"face avatar" => "face", 
				"breast avatar" => "breast", 
				"coat avatar" => "coat", 
				"waist avatar" => "waist", 
				"pants avatar" => "pants", 
				"shoes avatar" => "shoes", 
				"skin avatar" => "skin", 
				"aurora avatar" => "aurora", 
				"weapon avatar" => "weapon", 
				_ => text, 
			};
		}
		static string? NormalizeJobFilter(string? rawJob)
		{
			if (string.IsNullOrWhiteSpace(rawJob))
			{
				return null;
			}
			int? num = TryInt(rawJob);
			if (num.HasValue)
			{
				if (num.Value < 0 || num.Value >= JobKeys.Length)
				{
					return null;
				}
				return JobKeys[num.Value];
			}
			string text = rawJob.Trim();
			if (!text.StartsWith('['))
			{
				return "[" + text + "]";
			}
			return text;
		}
	}

	private static IResult HandleSpecialActivityEdit(ServerComposition c, long accId, long charId, string action, Guid reqId, long value)
	{
		switch (action)
		{
		case "band-energy":
		{
			(ActivityClaimStatus, long)? tuple2 = c.SpecEvents?.GrantTownEnergy(accId, charId, reqId, (int)Math.Clamp(value, 1L, 100000L));
			if (!tuple2.HasValue)
			{
				return Results.Conflict(new
				{
					error = "流浪乐团活动未开启。"
				});
			}
			return Results.Json(new
			{
				success = true,
				message = $"已增加流浪乐团能量，当前 {tuple2.Value.Item2} 点。"
			});
		}
		case "pass-exp":
		{
			(ActivityClaimStatus, int, long)? tuple4 = c.Passes?.GrantExp(accId, charId, reqId, (int)Math.Clamp(value, 1L, 100000L));
			if (!tuple4.HasValue)
			{
				return Results.Conflict(new
				{
					error = "通行券活动未开启（请在活动管理中开启 2762 与 2763）。"
				});
			}
			return Results.Json(new
			{
				success = true,
				message = $"已增加通行券经验，当前 {tuple4.Value.Item2} 级。"
			});
		}
		case "egs-seals":
		{
			(ActivityClaimStatus, long)? tuple3 = c.Simulator?.GrantSeals(accId, charId, reqId, (int)Math.Clamp(value, 1L, 1000000L));
			if (!tuple3.HasValue)
			{
				return Results.Conflict(new
				{
					error = "模拟机活动未开启（请在活动管理中开启 2662）。"
				});
			}
			return Results.Json(new
			{
				success = true,
				message = $"已增加巡礼之印，当前 {tuple3.Value.Item2} 个。"
			});
		}
		case "egs-box":
		{
			(ActivityClaimStatus, long)? tuple = c.Simulator?.GrantBoxes(accId, charId, reqId, (int)Math.Clamp(value, 1L, 20L));
			if (!tuple.HasValue)
			{
				return Results.Conflict(new
				{
					error = "模拟机活动未开启（请在活动管理中开启 2662）。"
				});
			}
			return Results.Json(new
			{
				success = true,
				message = $"已增加宝箱，当前 {tuple.Value.Item2} 个。"
			});
		}
		default:
			return Results.BadRequest(new
			{
				error = "未知的活动测试操作。"
			});
		}
	}

	internal static long ResolveAccountId(ServerComposition c, long characterId)
	{
		if (characterId <= 0)
		{
			return 0L;
		}
		return (c.Console?.Characters(-1L).FirstOrDefault((GmCharacterSummary x) => x.CharacterId == characterId))?.AccountId ?? 0;
	}

	internal static bool IsCharacterInGame(ServerComposition c, long accountId, long characterId)
	{
		return c.Sessions.All().Any((LogicalSession s) => s.AttachedConnections > 0 && s.AccountId == accountId && s.SelectedCharacterId == characterId);
	}

	internal static bool IsAccountInGame(ServerComposition c, long accountId)
	{
		return c.Sessions.All().Any((LogicalSession s) => s.AttachedConnections > 0 && s.AccountId == accountId && s.SelectedCharacterId.HasValue);
	}

	private static byte[] EncodeGbkName(string name)
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(name);
	}

	private static string DecodeNameBytes(byte[] bytes)
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		try
		{
			return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes);
		}
		catch
		{
			return Encoding.UTF8.GetString(bytes);
		}
	}

	private static bool IsTitleQuest(JsonElement sections)
	{
		if (!sections.TryGetProperty("[grade]", out var value))
		{
			return false;
		}
		string text = string.Join("\n", from v in value.EnumerateArray().SelectMany((JsonElement r) => r.EnumerateArray())
			where v.ValueKind == JsonValueKind.String
			select v.GetString());
		string a = text.Split('\n')[0].Trim(new char[4] { '[', ']', '\r', ' ' });
		return string.Equals(a, "title", StringComparison.OrdinalIgnoreCase);
	}

	private static async Task<IResult> WithGateAsync(ServerComposition c, CancellationToken ct, Func<IResult> work)
	{
		SemaphoreSlim gate = c.GameDispatcher.OperationGate;
		if (gate != null)
		{
			await gate.WaitAsync(ct);
		}
		try
		{
			return work();
		}
		finally
		{
			gate?.Release();
		}
	}

	private static async Task<IResult> WithGateAsync(ServerComposition c, CancellationToken ct, Func<Task<IResult>> work)
	{
		SemaphoreSlim gate = c.GameDispatcher.OperationGate;
		if (gate != null)
		{
			await gate.WaitAsync(ct);
		}
		try
		{
			return await work();
		}
		finally
		{
			gate?.Release();
		}
	}

	private static async Task<(JsonObject? Body, string? Error)> ReadOptionalStrictJsonObjectAsync(HttpRequest req, CancellationToken ct)
	{
		try
		{
			using StreamReader reader = new StreamReader(req.Body);
			string text = await reader.ReadToEndAsync(ct);
			if (string.IsNullOrWhiteSpace(text))
			{
				return (Body: null, Error: null);
			}
			JsonNode jsonNode = JsonNode.Parse(text);
			if (!(jsonNode is JsonObject item))
			{
				return (Body: null, Error: "请求体必须为 JSON 对象。");
			}
			return (Body: item, Error: null);
		}
		catch (JsonException)
		{
			return (Body: null, Error: "请求体不是有效的 JSON。");
		}
	}

	private static async Task<(JsonObject? Body, string? Error)> ReadStrictJsonObjectAsync(HttpRequest req, CancellationToken ct)
	{
		try
		{
			using StreamReader reader = new StreamReader(req.Body);
			string text = await reader.ReadToEndAsync(ct);
			if (string.IsNullOrWhiteSpace(text))
			{
				return (Body: null, Error: "请求体不能为空。");
			}
			JsonNode jsonNode = JsonNode.Parse(text);
			if (!(jsonNode is JsonObject item))
			{
				return (Body: null, Error: "请求体必须为 JSON 对象。");
			}
			return (Body: item, Error: null);
		}
		catch (JsonException)
		{
			return (Body: null, Error: "请求体不是有效的 JSON。");
		}
	}

	internal static bool TryNodeToUInt(JsonNode? node, out uint value)
	{
		value = 0u;
		if (!(node is JsonValue jsonValue) || !jsonValue.TryGetValue<long>(out var value2) || value2 < 0 || value2 > uint.MaxValue)
		{
			return false;
		}
		value = (uint)value2;
		return true;
	}

	internal static bool TryReadStrictRequiredString(JsonObject obj, string key, out string value, out string error)
	{
		value = "";
		error = "";
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || jsonNode == null)
		{
			error = "缺少必填字段 " + key + "。";
			return false;
		}
		if (!(jsonNode is JsonValue jsonValue) || !jsonValue.TryGetValue<string>(out string value2) || value2 == null)
		{
			error = "字段 " + key + " 必须为字符串。";
			return false;
		}
		value = value2;
		return true;
	}

	internal static bool TryReadStrictOptionalString(JsonObject obj, string key, out string? value, out string error)
	{
		value = null;
		error = "";
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || jsonNode == null)
		{
			return true;
		}
		if (!(jsonNode is JsonValue jsonValue) || !jsonValue.TryGetValue<string>(out string value2))
		{
			error = "字段 " + key + " 必须为字符串。";
			return false;
		}
		value = value2;
		return true;
	}

	internal static bool TryReadStrictOptionalBool(JsonObject obj, string key, out bool? value, out string error)
	{
		value = null;
		error = "";
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || jsonNode == null)
		{
			return true;
		}
		if (!(jsonNode is JsonValue jsonValue) || !jsonValue.TryGetValue<bool>(out var value2))
		{
			error = "字段 " + key + " 必须为布尔值。";
			return false;
		}
		value = value2;
		return true;
	}

	private static string FormatEnchantCardDesc(PvfEnchantmentRules.Card card, byte tierIndex, string fallbackName)
	{
		PvfEnchantmentRules.Tier tier = card.Tiers.FirstOrDefault((PvfEnchantmentRules.Tier t) => t.Index == tierIndex);
		if ((object)tier == null)
		{
			IReadOnlyList<PvfEnchantmentRules.Tier> tiers = card.Tiers;
			tier = tiers[tiers.Count - 1];
		}
		PvfEnchantmentRules.Tier tier2 = tier;
		if (tier2.Attributes.Count == 0)
		{
			return fallbackName;
		}
		List<string> list = new List<string>();
		foreach (var (text2, source) in tier2.Attributes.Take(4))
		{
			string text3 = text2.Trim(new char[2] { '[', ']' });
			string text4 = string.Join("/", from v in source.Take(3)
				select (v.ValueKind != JsonValueKind.Number) ? v.ToString() : v.GetRawText());
			list.Add(text3 + ":" + text4);
		}
		if (list.Count <= 0)
		{
			return fallbackName;
		}
		return $"{fallbackName}（阶位 {tier2.Index} · {string.Join("，", list)}）";
	}

	internal static bool TryReadStrictOptionalInt(JsonObject obj, string key, out int? value, out string error)
	{
		value = null;
		error = "";
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || jsonNode == null)
		{
			return true;
		}
		if (!(jsonNode is JsonValue jsonValue) || !jsonValue.TryGetValue<long>(out var value2) || value2 < int.MinValue || value2 > int.MaxValue)
		{
			error = "字段 " + key + " 必须为整数。";
			return false;
		}
		value = (int)value2;
		return true;
	}

	internal static bool TryReadStrictOptionalLong(JsonObject obj, string key, out long? value, out string error)
	{
		value = null;
		error = "";
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || jsonNode == null)
		{
			return true;
		}
		if (!(jsonNode is JsonValue jsonValue) || !jsonValue.TryGetValue<long>(out var value2))
		{
			error = "字段 " + key + " 必须为整数。";
			return false;
		}
		value = value2;
		return true;
	}

	internal static bool TryReadStrictOptionalUInt(JsonObject obj, string key, out uint? value, out string error)
	{
		value = null;
		error = "";
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || jsonNode == null)
		{
			return true;
		}
		if (!TryNodeToUInt(jsonNode, out var value2))
		{
			error = "字段 " + key + " 必须为非负整数。";
			return false;
		}
		value = value2;
		return true;
	}

	internal static bool TryReadStrictOptionalIntArray(JsonObject obj, string key, out int[]? value, out string error)
	{
		value = null;
		error = "";
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || jsonNode == null)
		{
			return true;
		}
		if (!(jsonNode is JsonArray jsonArray))
		{
			error = "字段 " + key + " 必须为整数数组。";
			return false;
		}
		int[] array = new int[jsonArray.Count];
		for (int i = 0; i < jsonArray.Count; i++)
		{
			if (!(jsonArray[i] is JsonValue jsonValue) || !jsonValue.TryGetValue<long>(out var value2) || value2 < int.MinValue || value2 > int.MaxValue)
			{
				error = "字段 " + key + " 的元素必须为整数。";
				return false;
			}
			array[i] = (int)value2;
		}
		value = array;
		return true;
	}

	internal static bool TryReadStrictOptionalLongArray(JsonObject obj, string key, out long[]? value, out string error)
	{
		value = null;
		error = "";
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || jsonNode == null)
		{
			return true;
		}
		if (!(jsonNode is JsonArray jsonArray))
		{
			error = "字段 " + key + " 必须为整数数组。";
			return false;
		}
		long[] array = new long[jsonArray.Count];
		for (int i = 0; i < jsonArray.Count; i++)
		{
			if (!(jsonArray[i] is JsonValue jsonValue) || !jsonValue.TryGetValue<long>(out var value2))
			{
				error = "字段 " + key + " 的元素必须为整数。";
				return false;
			}
			array[i] = value2;
		}
		value = array;
		return true;
	}

	internal static bool TryReadStrictOptionalUShortArray(JsonObject obj, string key, out ushort[]? value, out string error)
	{
		value = null;
		error = "";
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || jsonNode == null)
		{
			return true;
		}
		if (!(jsonNode is JsonArray jsonArray))
		{
			error = "字段 " + key + " 必须为整数数组。";
			return false;
		}
		ushort[] array = new ushort[jsonArray.Count];
		for (int i = 0; i < jsonArray.Count; i++)
		{
			if (!(jsonArray[i] is JsonValue jsonValue) || !jsonValue.TryGetValue<long>(out var value2) || value2 < 0 || value2 > 65535)
			{
				error = "字段 " + key + " 的元素必须为 0–65535 的整数。";
				return false;
			}
			array[i] = (ushort)value2;
		}
		value = array;
		return true;
	}

	private static bool TryReadStrictInt(JsonObject obj, string key, out int value)
	{
		value = 0;
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || !(jsonNode is JsonValue jsonValue))
		{
			return false;
		}
		if (jsonValue.TryGetValue<long>(out var value2) && value2 >= int.MinValue && value2 <= int.MaxValue)
		{
			value = (int)value2;
			return true;
		}
		return false;
	}

	private static bool TryReadStrictLongRange(JsonObject obj, string key, long min, long max, out long value, out string error)
	{
		value = 0L;
		error = "";
		if (!obj.TryGetPropertyValue(key, out JsonNode jsonNode) || jsonNode == null)
		{
			error = "缺少必填字段 " + key + "。";
			return false;
		}
		if (!(jsonNode is JsonValue jsonValue) || !jsonValue.TryGetValue<long>(out var value2))
		{
			error = "字段 " + key + " 必须为整数。";
			return false;
		}
		if (value2 < min || value2 > max)
		{
			error = $"字段 {key} 必须在 {min} 到 {max} 之间。";
			return false;
		}
		value = value2;
		return true;
	}

	internal static bool TryParseGuildHallEdit(JsonObject? body, out long experience, out long fund, out long crystal, out (long Exp, long Fund, long Crystal)? expected, out string error)
	{
		experience = (fund = (crystal = 0L));
		expected = null;
		error = "";
		if (body == null)
		{
			error = "请求体不能为空。";
			return false;
		}
		JsonObject obj = body;
		if (body.TryGetPropertyValue("value", out JsonNode jsonNode))
		{
			if (!(jsonNode is JsonObject jsonObject))
			{
				error = "value 字段必须为 JSON 对象。";
				return false;
			}
			obj = jsonObject;
		}
		if (!TryReadStrictLongRange(obj, "experience", 0L, 2000000000L, out experience, out error) || !TryReadStrictLongRange(obj, "fund", 0L, 2000000000L, out fund, out error) || !TryReadStrictLongRange(obj, "crystal", 0L, 1000000L, out crystal, out error))
		{
			return false;
		}
		if (body.TryGetPropertyValue("expected", out JsonNode jsonNode2) && jsonNode2 != null)
		{
			if (!(jsonNode2 is JsonObject obj2))
			{
				error = "expected 字段必须为 JSON 对象。";
				return false;
			}
			if (!TryReadStrictLongRange(obj2, "experience", 0L, 2000000000L, out var value, out error) || !TryReadStrictLongRange(obj2, "fund", 0L, 2000000000L, out var value2, out error) || !TryReadStrictLongRange(obj2, "crystal", 0L, 1000000L, out var value3, out error))
			{
				return false;
			}
			expected = (value, value2, value3);
		}
		return true;
	}

	internal static bool TryParseEarlySkillCustomizationRequest(JsonObject? body, out bool enabled, out Guid? revision, out string error)
	{
		enabled = false;
		revision = null;
		error = "";
		if (body == null)
		{
			error = "请求体必须为有效的 JSON 对象。";
			return false;
		}
		if (!body.TryGetPropertyValue("enabled", out JsonNode jsonNode) || !(jsonNode is JsonValue jsonValue) || !jsonValue.TryGetValue<bool>(out enabled))
		{
			error = "enabled 字段必须为布尔值。";
			return false;
		}
		if (body.TryGetPropertyValue("revision", out JsonNode jsonNode2) && jsonNode2 != null)
		{
			if (!(jsonNode2 is JsonValue jsonValue2) || !jsonValue2.TryGetValue<string>(out string value) || !Guid.TryParse(value, out var result))
			{
				error = "revision 字段必须为有效的 GUID。";
				return false;
			}
			revision = result;
		}
		return true;
	}

	private static async Task<(T? Body, string? Error)> ReadStrictJsonAsync<T>(HttpRequest req, CancellationToken ct)
	{
		try
		{
			using StreamReader reader = new StreamReader(req.Body);
			string text = await reader.ReadToEndAsync(ct);
			if (string.IsNullOrWhiteSpace(text))
			{
				return (Body: default, Error: "请求体不能为空。");
			}
			T val = JsonSerializer.Deserialize<T>(text, WebJson);
			if (val == null)
			{
				return (Body: default, Error: "请求体不能为 null。");
			}
			return (Body: val, Error: null);
		}
		catch (JsonException)
		{
			return (Body: default, Error: "请求体不是有效的 JSON。");
		}
	}

	internal static bool TryParseFogOathRequest(JsonObject? body, int maxLevel, out int targetLevel, out bool confirmDowngrade, out string error)
	{
		targetLevel = 0;
		confirmDowngrade = false;
		error = "";
		if (body == null)
		{
			error = "请求体不能为空。";
			return false;
		}
		bool flag = body.TryGetPropertyValue("value", out JsonNode jsonNode);
		bool flag2 = body.TryGetPropertyValue("level", out JsonNode jsonNode2);
		if (!flag && !flag2)
		{
			error = "缺少等级参数 value 或 level。";
			return false;
		}
		int? num = null;
		int? num2 = null;
		if (flag)
		{
			if (!TryReadStrictInt32(jsonNode, out var value))
			{
				error = "等级参数 value 必须是整数。";
				return false;
			}
			num = value;
		}
		if (flag2)
		{
			if (!TryReadStrictInt32(jsonNode2, out var value2))
			{
				error = "等级参数 level 必须是整数。";
				return false;
			}
			num2 = value2;
		}
		if (num.HasValue && num2.HasValue && num.Value != num2.Value)
		{
			error = "参数 value 与 level 不一致。";
			return false;
		}
		int num3 = num ?? num2.Value;
		if (num3 < 1 || num3 > maxLevel)
		{
			error = $"迷雾誓约等级超出允许范围（1–{maxLevel}）。";
			return false;
		}
		if (body.TryGetPropertyValue("confirmDowngrade", out JsonNode jsonNode3))
		{
			if (!(jsonNode3 is JsonValue jsonValue) || !jsonValue.TryGetValue<bool>(out var value3))
			{
				error = "参数 confirmDowngrade 必须是布尔值。";
				return false;
			}
			confirmDowngrade = value3;
		}
		targetLevel = num3;
		return true;
	}

	private static bool TryReadStrictInt32(JsonNode? node, out int value)
	{
		value = 0;
		if (!(node is JsonValue jsonValue))
		{
			return false;
		}
		if (jsonValue.TryGetValue<JsonElement>(out var value2))
		{
			if (value2.ValueKind == JsonValueKind.Number)
			{
				return value2.TryGetInt32(out value);
			}
			return false;
		}
		try
		{
			object value3 = jsonValue.GetValue<object>();
			object obj = value3;
			if (!(obj is int num))
			{
				if (!(obj is long num2))
				{
					if (obj is byte b)
					{
						value = b;
						return true;
					}
					if (obj is sbyte b2)
					{
						value = b2;
						return true;
					}
					if (obj is short num3)
					{
						value = num3;
						return true;
					}
					if (obj is ushort num4)
					{
						value = num4;
						return true;
					}
					if (obj is uint num5 && num5 <= int.MaxValue)
					{
						value = (int)num5;
						return true;
					}
				}
				else if (num2 >= int.MinValue && num2 <= int.MaxValue)
				{
					value = (int)num2;
					return true;
				}
				return false;
			}
			value = num;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static int? TryInt(string? s)
	{
		if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
		{
			return null;
		}
		return result;
	}

	private static Guid TryGuid(string? s)
	{
		if (!Guid.TryParse(s, out var result))
		{
			return Guid.NewGuid();
		}
		return result;
	}

	internal static string FormatMailError(Exception ex)
	{
		string text = ex.Message ?? string.Empty;
		if (text.Contains("Unresolved compass route", StringComparison.OrdinalIgnoreCase))
		{
			return "该物品属于未绑定楼层路由的占位/测试未央司南，无法直接发放；如需发放可用组队司南，请前往左侧「未央幻境 → 定制司南」选择阶数与「普通 · 组队」。";
		}
		if (text.Contains("Delivery exceeds per-item capacity", StringComparison.OrdinalIgnoreCase))
		{
			return "单次发放数量超过该类物品的背包单页容量上限，请调小数量后重试（不可堆叠礼盒/道具单次最多 56 个，未央司南最多 100 个）。";
		}
		if (text.Contains("Non-inventory purchase type", StringComparison.OrdinalIgnoreCase))
		{
			return "该物品属于非背包道具类型（如扩展券/特权类），不支持直接通过邮件发放。";
		}
		if (text.Contains("gold is not an inventory attachment", StringComparison.OrdinalIgnoreCase))
		{
			return "请填写 1～1000000 之间的有效数量（金币请前往角色页直接修改，不支持作为物品附件发放）。";
		}
		if (text.Contains("Only current-PVF custom equipment accepts selected options", StringComparison.OrdinalIgnoreCase))
		{
			return "该装备不是当前版本自定义装备，不能附带自定义词条。";
		}
		if (text.Contains("Forging granting requires", StringComparison.OrdinalIgnoreCase) || text.Contains("forging", StringComparison.OrdinalIgnoreCase))
		{
			return "只有支持锻造的武器才能附带锻造等级。";
		}
		if (text.Contains("Amplification", StringComparison.OrdinalIgnoreCase) || text.Contains("amplifiable", StringComparison.OrdinalIgnoreCase))
		{
			return "该装备（或当前等级/稀有度）不支持红字增幅，请将增幅类型改为无。";
		}
		if (text.Contains("Missing item", StringComparison.OrdinalIgnoreCase) || text.Contains("Missing equipment", StringComparison.OrdinalIgnoreCase))
		{
			return "当前 PVF 中缺少该物品的有效定义，无法发放。";
		}
		if (text.Contains("Invalid avatar option", StringComparison.OrdinalIgnoreCase) || text.Contains("Invalid avatar ability", StringComparison.OrdinalIgnoreCase))
		{
			return "该装扮在当前 PVF 中缺少可用的可选属性配置，无法发放。";
		}
		if (text.Any((char ch) => ch >= '一' && ch <= '鿿'))
		{
			return text;
		}
		if (!string.IsNullOrWhiteSpace(text))
		{
			return "发放失败：" + text;
		}
		return "邮件发放失败，请核对物品参数后重试。";
	}

	private static long ComputeStackableMaxSend(uint id, string? type, int? stackLimit, Cn115BootstrapOptions boot)
	{
		if (string.Equals(type, "[compass]", StringComparison.OrdinalIgnoreCase))
		{
			return 100L;
		}
		long defaultLimit = boot.ShopDefaultStackLimit > 0 ? boot.ShopDefaultStackLimit : 1000000L;
		if (SqliteAccountMaterialStore.Contains(id) || !stackLimit.HasValue || stackLimit.Value <= 0)
		{
			return defaultLimit;
		}
		int num;
		switch (type ?? string.Empty)
		{
		case "[avatar emblem]":
			num = Math.Max(1, boot.ShopEmblemLastSlot - 289 + 1);
			break;
		case "[material]":
			num = Math.Max(1, boot.ShopMaterialLastSlot - boot.ShopMaterialFirstSlot + 1);
			break;
		case "[material expert job]":
			num = 56;
			break;
		case "[quest]":
			num = 56;
			break;
		case "[feed]":
		case "[creature]":
			num = 56;
			break;
		default:
			num = Math.Max(1, boot.ShopConsumableLastSlot - boot.ShopConsumableFirstSlot + 1);
			break;
		}
		long num2 = num;
		long value = num2 * stackLimit.Value;
		return Math.Clamp(value, 1L, 1000000L);
	}

	private static string DescribeStackableRestriction(uint id, string? type, Cn115GmWeiyang? wy)
	{
		bool flag;
		switch (id)
		{
		case 1u:
			return "金币请前往「角色总览」直接修改，不支持作为物品附件发放。";
		case 2660296u:
		case 2660297u:
		case 2660298u:
		case 2683675u:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			return "物品栏扩展券属于非背包购买类型，不支持直接发邮件；扩容请使用「一键毕业」。";
		}
		if (string.Equals(type, "[compass]", StringComparison.OrdinalIgnoreCase))
		{
			if (wy != null && !wy.HasCompassRoute(id))
			{
				return "占位/未绑定楼层路由的司南，无法直接发放；发可用组队司南请前往左侧「未央幻境 → 定制司南」。";
			}
			return "如需定制词条或发放组队司南，推荐前往左侧「未央幻境 → 定制司南」。";
		}
		return string.Empty;
	}

	private static string? QuerySingleString(SqliteConnectionFactory factory, string sql, string paramName, long paramVal)
	{
		try
		{
			SqliteConnection val = factory.Open();
			try
			{
				SqliteCommand val2 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val2).CommandText = sql;
					val2.Parameters.AddWithValue(paramName, (object)paramVal);
					return ((DbCommand)(object)val2).ExecuteScalar() as string;
				}
				finally
				{
					((IDisposable)val2)?.Dispose();
				}
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
		}
		catch
		{
			return null;
		}
	}
}
