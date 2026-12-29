using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DNF115CN.Server.Api;

public static class GmToolApi
{
	public sealed record Upgrade(byte UpgradeLevel = 0, byte AmplifyType = 0, byte ForgingLevel = 0, ushort[]? CustomOptionIds = null);

	public sealed record Send(long AccountId, long CharacterId, Guid RequestId, uint[] ItemIds, Upgrade? Equipment);

	public sealed record StackableSend(long AccountId, long CharacterId, Guid RequestId, uint ItemId, uint Count);

	public sealed record WeiyangSend(long AccountId, long CharacterId, Guid RequestId, GmWeiyangItem Item);

	public sealed record Delete(long AccountId, string Name);

	public sealed record EntitlementEdit(long AccountId, ArbitratorEntitlements Value);

	public sealed record QuickRoom(string Account, string Direction);

	public static void Map(RouteGroupBuilder parent, ServerComposition c)
	{
		RouteGroupBuilder routeGroupBuilder = parent.MapGroup("/tool");
		Cn115GmAdministration admin = c.Administration;
		routeGroupBuilder.AddEndpointFilter(async (EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
		{
			if (context.HttpContext.Request.Headers.TryGetValue("X-GM-Process-Id", out var value) && value != Environment.ProcessId.ToString())
			{
				return Results.Conflict(new
				{
					error = "服务进程已变化，请重新打开角色工具。"
				});
			}
			if (admin == null || c.Console == null || c.Mail == null)
			{
				return Results.StatusCode(503);
			}
			if (!HttpMethods.IsGet(context.HttpContext.Request.Method) && !context.HttpContext.Request.HasJsonContentType())
			{
				return Results.BadRequest();
			}
			if (HttpMethods.IsPost(context.HttpContext.Request.Method) && context.HttpContext.Request.RouteValues.TryGetValue("characterId", out object value2) && long.TryParse(Convert.ToString(value2), out var character))
			{
				GmCharacterSummary gmCharacterSummary = c.Console.Characters(-1L).SingleOrDefault((GmCharacterSummary row) => row.CharacterId == character);
				if ((object)gmCharacterSummary == null)
				{
					return Results.NotFound(new
					{
						error = "角色不存在。"
					});
				}
				if (Online(gmCharacterSummary.AccountId, 0L))
				{
					return Results.Conflict(new
					{
						error = "请先让此账号的角色返回选角或退出游戏。"
					});
				}
			}
			return await next(context);
		});
		routeGroupBuilder.MapGet("/health", (Func<object>)(() => new
		{
			database = c.Database.DatabasePath,
			processId = Environment.ProcessId,
			readApiVersion = 1,
			authentication = "loopback",
			onlineMail = (c.Mail != null),
			adminManagement = (admin != null),
			clientFingerprint = c.Content?.Source.Fingerprint
		}));
		routeGroupBuilder.MapGet("/characters/{characterId:long}/wedding",
			(Func<long, long, IResult>)((long characterId, long accountId) => GmWeddingApi.Get(c, characterId, accountId)));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/wedding-marry",
			(Func<long, GmWeddingApi.MarryRequest, IResult>)((long characterId, GmWeddingApi.MarryRequest request) =>
				GmWeddingApi.Marry(c, characterId, request)));
		routeGroupBuilder.MapGet("/weiyang/catalog", (Func<IResult>)(() =>
		{
			Lazy<Cn115GmWeiyang> lazy = c.Mail?.Weiyang;
			return (lazy == null) ? Results.StatusCode(503) : Results.Ok(lazy.Value.Catalog);
		}));
		routeGroupBuilder.MapPost("/weiyang-mail", (Func<WeiyangSend, IResult>)((WeiyangSend r) =>
		{
			if ((object)r.Item != null)
			{
				Lazy<Cn115GmWeiyang> lazy = c.Mail?.Weiyang;
				if (lazy != null)
				{
					if (!lazy.Value.Send(r.AccountId, r.CharacterId, r.RequestId, r.Item))
					{
						return Results.Conflict(new
						{
							error = "角色归属、邮箱容量或请求内容已变化，请核对后重试。"
						});
					}
					return Results.Ok(new
					{
						success = true,
						message = "已发送至游戏邮箱。"
					});
				}
				return Results.StatusCode(503);
			}
			return Results.BadRequest();
		}));
		routeGroupBuilder.MapPost("/test/room", (Func<QuickRoom, CancellationToken, Task<IResult>>)(async (QuickRoom r, CancellationToken ct) =>
		{
			Cn115GmQuickRoom gmQuickRoom = c.GmQuickRoom;
			return (gmQuickRoom == null) ? Results.StatusCode(503) : Results.Json(await gmQuickRoom.Move(r.Account, r.Direction, ct));
		}));
		routeGroupBuilder.MapGet("/accounts/{accountId:long}/arbitrator", (Func<long, IResult>)((long accountId) =>
		{
			Cn115ArbitratorQualifications arbitratorQualifications = c.ArbitratorQualifications;
			return (arbitratorQualifications == null) ? Results.StatusCode(503) : Results.Json(arbitratorQualifications.Read(accountId, DateTimeOffset.UtcNow));
		}));
		routeGroupBuilder.MapPut("/accounts/{accountId:long}/arbitrator", (Func<long, EntitlementEdit, IResult>)((long accountId, EntitlementEdit r) =>
		{
			if (accountId != r.AccountId || (object)r.Value == null)
			{
				return Results.BadRequest();
			}
			Cn115ArbitratorQualifications arbitratorQualifications = c.ArbitratorQualifications;
			return (arbitratorQualifications == null) ? Results.StatusCode(503) : Results.Json(arbitratorQualifications.Save(accountId, r.Value));
		}));
		routeGroupBuilder.MapGet("/characters", (Func<object>)(() =>
		{
			Dictionary<long, long> balances = c.Console.Accounts().ToDictionary((GmAccountSummary a) => a.AccountId, (GmAccountSummary a) => a.CashBalance);
			return (from row in c.Console.Characters(-1L)
				select new
				{
					id = row.CharacterId,
					AccountId = row.AccountId,
					Name = row.Name,
					classId = row.Job,
					Level = row.Level,
					Gold = row.Gold,
					cera = balances.GetValueOrDefault(row.AccountId),
					Growth = row.Growth,
					revision = admin.ToolSnapshot(row.AccountId, row.CharacterId).Revision
				}).ToArray();
		}));
		routeGroupBuilder.MapGet("/characters/{characterId:long}/progress", (Func<long, long, object>)((long characterId, long accountId) => admin.ToolProgress(accountId, characterId, Online(accountId, 0L))));
		routeGroupBuilder.MapGet("/characters/{characterId:long}/inventory", (Func<long, long, List<object>>)((long characterId, long accountId) =>
		{
			GmInventoryView gmInventoryView = c.Console.Inventory(accountId, characterId);
			GmSnapshot snapshot = admin.ToolSnapshot(accountId, characterId);
			List<object> list = ((IEnumerable<GmInventoryRow>)gmInventoryView.Rows).Select((Func<GmInventoryRow, object>)((GmInventoryRow row) => new
			{
				listType = row.Space,
				Slot = row.Slot,
				itemId = row.Item,
				count = ((!(row.Kind == "stackable")) ? 1u : row.Quantity),
				durability = ((!(row.Kind == "stackable")) ? snapshot.Items.Single((GmStoredItem i) => i.Instance == row.Instance).Durability : 0),
				revision = snapshot.Revision,
				Instance = row.Instance,
				Category = row.Category,
				Name = row.Name,
				Quality = row.Quality,
				Reinforce = row.Reinforce,
				AppearanceItem = row.AppearanceItem
			})).ToList();
			list.Insert(0, new
			{
				listType = 0,
				slot = 0,
				itemId = 0,
				count = gmInventoryView.Gold,
				durability = 0,
				revision = snapshot.Revision
			});
			return list;
		}));
		routeGroupBuilder.MapGet("/characters/{characterId:long}/cubes", (Func<long, long, object>)((long characterId, long accountId) =>
		{
			GmInventoryView gmInventoryView = c.Console.Inventory(accountId, characterId);
			GmSnapshot gmSnapshot = admin.ToolSnapshot(accountId, characterId);
			return new
			{
				Revision = gmSnapshot.Revision,
				enabled = !Online(accountId, 0L),
				items = gmInventoryView.Shared.Select((GmSharedMaterial row) => new
				{
					itemId = row.Item,
					Name = row.Name,
					count = row.Amount
				})
			};
		}));
		routeGroupBuilder.MapGet("/characters/{characterId:long}/mail", (Func<long, long, object>)((long characterId, long accountId) =>
		{
			admin.ToolSnapshot(accountId, characterId);
			return (from row in c.Mail.List(accountId, characterId)
				select new
				{
					mailId = row.Id,
					CreatedAt = row.CreatedAt,
					claimed = (row.Status == 1),
					cancelled = (row.Status == 2),
					attachment = new
					{
						itemId = row.Attachment.Item,
						listType = 0,
						count = row.Attachment.Quantity
					}
				}).ToArray();
		}));
		routeGroupBuilder.MapGet("/characters/{characterId:long}/quests", (Func<long, long, object>)((long characterId, long accountId) => admin.ToolQuests(accountId, characterId, Online(accountId, 0L))));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/quests", (Func<long, GmToolQuestEdit, IResult>)((long characterId, GmToolQuestEdit r) => Reply(admin.ToolEditQuests(characterId, r))));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/delete", (Func<long, Delete, IResult>)((long characterId, Delete r) => (!admin.ToolDeleteCharacter(r.AccountId, characterId, r.Name)) ? Results.Conflict(new
		{
			error = "角色仍在未结束的副本中，暂不能删除。"
		}) : Results.Ok(new
		{
			success = true,
			message = "角色已删除，账号共享数据保留。"
		})));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/band-energy", (Func<long, GmToolEdit, IResult>)((long characterId, GmToolEdit r) =>
		{
			long value = r.Value;
			if ((value < 1 || value > 100000) ? true : false)
			{
				return Results.BadRequest(new
				{
					error = "能量须为1至100000。"
				});
			}
			(ActivityClaimStatus, long)? tuple = c.SpecEvents?.GrantTownEnergy(r.AccountId, characterId, r.RequestId, (int)r.Value);
			if (!tuple.HasValue)
			{
				return Results.Conflict(new
				{
					error = "当前客户端没有流浪乐团小镇活动脚本。"
				});
			}
			(ActivityClaimStatus, long) valueOrDefault = tuple.GetValueOrDefault();
			switch (valueOrDefault.Item1)
			{
			case ActivityClaimStatus.Applied:
			case ActivityClaimStatus.Replayed:
				return Results.Ok(new
				{
					success = true,
					message = $"已为账号增加{r.Value}点流浪乐团能量，当前{valueOrDefault.Item2}点；进入城镇或打开小镇面板后显示。",
					replay = (valueOrDefault.Item1 == ActivityClaimStatus.Replayed),
					energy = valueOrDefault.Item2
				});
			case ActivityClaimStatus.NotOwned:
				return Results.NotFound(new
				{
					error = "角色不属于该账号。"
				});
			default:
				return Results.Conflict(new
				{
					error = "能量状态已变化，请刷新后重试。"
				});
			}
		}));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/pass-exp", (Func<long, GmToolEdit, IResult>)((long characterId, GmToolEdit r) =>
		{
			long value = r.Value;
			if ((value < 1 || value > 100000) ? true : false)
			{
				return Results.BadRequest(new
				{
					error = "经验须为1至100000。"
				});
			}
			(ActivityClaimStatus, int, long)? tuple = c.Passes?.GrantExp(r.AccountId, characterId, r.RequestId, (int)r.Value);
			if (!tuple.HasValue)
			{
				return Results.Conflict(new
				{
					error = "通行券未开启：请在活动管理中同时开启2762与2763。"
				});
			}
			(ActivityClaimStatus, int, long) valueOrDefault = tuple.GetValueOrDefault();
			switch (valueOrDefault.Item1)
			{
			case ActivityClaimStatus.Applied:
			case ActivityClaimStatus.Replayed:
				return Results.Ok(new
				{
					success = true,
					message = $"已为账号增加{r.Value}点通行券经验，当前{valueOrDefault.Item2}级（本级{valueOrDefault.Item3}点）；重新进入城镇后显示。",
					replay = (valueOrDefault.Item1 == ActivityClaimStatus.Replayed),
					level = valueOrDefault.Item2
				});
			case ActivityClaimStatus.NotOwned:
				return Results.NotFound(new
				{
					error = "角色不属于该账号。"
				});
			default:
				return Results.Conflict(new
				{
					error = "通行券状态已变化，请刷新后重试。"
				});
			}
		}));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/egs-seals", (Func<long, GmToolEdit, IResult>)((long characterId, GmToolEdit r) =>
		{
			long value = r.Value;
			if ((value < 1 || value > 1000000) ? true : false)
			{
				return Results.BadRequest(new
				{
					error = "巡礼之印须为1至1000000。"
				});
			}
			(ActivityClaimStatus, long)? tuple = c.Simulator?.GrantSeals(r.AccountId, characterId, r.RequestId, (int)r.Value);
			if (!tuple.HasValue)
			{
				return Results.Conflict(new
				{
					error = "星蕴石养成模拟机未开启：请在活动管理中开启2662。"
				});
			}
			(ActivityClaimStatus, long) valueOrDefault = tuple.GetValueOrDefault();
			return Simulator(valueOrDefault.Item1, $"已为账号增加{r.Value}个黯淡的巡礼之印，当前{valueOrDefault.Item2}个；换频道或重新进入城镇后显示。", valueOrDefault.Item2);
		}));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/egs-box", (Func<long, GmToolEdit, IResult>)((long characterId, GmToolEdit r) =>
		{
			long value = r.Value;
			if ((value < 1 || value > 20) ? true : false)
			{
				return Results.BadRequest(new
				{
					error = "宝箱须为1至20个。"
				});
			}
			(ActivityClaimStatus, long)? tuple = c.Simulator?.GrantBoxes(r.AccountId, characterId, r.RequestId, (int)r.Value);
			if (!tuple.HasValue)
			{
				return Results.Conflict(new
				{
					error = "星蕴石养成模拟机未开启：请在活动管理中开启2662。"
				});
			}
			(ActivityClaimStatus, long) valueOrDefault = tuple.GetValueOrDefault();
			return Simulator(valueOrDefault.Item1, $"已为账号增加宝箱，当前{valueOrDefault.Item2}个（最多20个）；换频道或重新进入城镇后显示。", valueOrDefault.Item2);
		}));
		routeGroupBuilder.MapPost("/characters/{characterId:long}/{action}", (Func<long, string, GmToolEdit, IResult>)((long characterId, string action, GmToolEdit r) => r.ListType == 17 && (action is "add-sp" or "add-tp") && Online(r.AccountId, characterId)
            ? Results.Conflict(new { error = "请先返回选择角色页面。" }) : Reply(admin.ToolApply(characterId, action, r))));
		routeGroupBuilder.MapGet("/equipment/{item:long}/custom-options", (Func<long, IResult>)((long item) => ((item > 0 && item <= uint.MaxValue) || 1 == 0) ? Results.Json(c.Mail.CustomOptions((uint)item)) : Results.BadRequest()));
		routeGroupBuilder.MapPost("/mail", (Func<Send, IResult>)((Send r) =>
		{
			uint[] itemIds = r.ItemIds;
			if (itemIds != null)
			{
				int num = itemIds.Length;
				if (num > 0 && num <= 9)
				{
					Upgrade e = r.Equipment ?? new Upgrade(0, 0, 0);
					if (!c.Mail.Send(r.AccountId, r.CharacterId, r.RequestId, r.ItemIds.Select((uint id) =>
					{
						byte upgradeLevel = e.UpgradeLevel;
						byte amplifyType = e.AmplifyType;
						byte forgingLevel = e.ForgingLevel;
						ushort[] customOptionIds = e.CustomOptionIds;
						return new GmMailItem(id, 1u, null, upgradeLevel, amplifyType, forgingLevel, customOptionIds, GmMailItem.MaxSuperiorQuality);
					}).ToArray()))
					{
						return Results.NotFound();
					}
					return Results.Ok(new
					{
						success = true,
						message = "邮件已发送。",
						RequestId = r.RequestId
					});
				}
			}
			return Results.BadRequest();
		}));
		routeGroupBuilder.MapPost("/stackable-mail", (Func<StackableSend, IResult>)((StackableSend r) => (!c.Mail.Send(r.AccountId, r.CharacterId, r.RequestId, new _003C_003Ez__ReadOnlySingleElementList<GmMailItem>(new GmMailItem(r.ItemId, r.Count, null, 0, 0, 0)))) ? Results.NotFound() : Results.Ok(new
		{
			success = true,
			message = "邮件已发送。",
			RequestId = r.RequestId
		})));
		bool Online(long account, long character = 0L)
		{
			return c.Sessions.All().Any((LogicalSession s) =>
			{
				if (s.AttachedConnections > 0 && s.AccountId == account)
				{
					long? selectedCharacterId = s.SelectedCharacterId;
					if (selectedCharacterId.HasValue)
					{
						long valueOrDefault = selectedCharacterId.GetValueOrDefault();
						if (character != 0L)
						{
							return valueOrDefault == character;
						}
						return true;
					}
				}
				return false;
			});
		}
		static IResult Simulator(ActivityClaimStatus status, string message, long value)
		{
			switch (status)
			{
			case ActivityClaimStatus.Applied:
			case ActivityClaimStatus.Replayed:
				return Results.Ok(new
				{
					success = true,
					message = message,
					replay = (status == ActivityClaimStatus.Replayed),
					value = value
				});
			case ActivityClaimStatus.NotOwned:
				return Results.NotFound(new
				{
					error = "角色不属于该账号。"
				});
			default:
				return Results.Conflict(new
				{
					error = "模拟机状态已变化，请刷新后重试。"
				});
			}
		}
	}

	private static IResult Reply(GmReceipt result)
	{
		return Results.Ok(new
		{
			success = true,
			message = "修改已保存，重新进入角色后生效。",
			replay = result.Replayed,
			Detail = result.Detail
		});
	}
}
