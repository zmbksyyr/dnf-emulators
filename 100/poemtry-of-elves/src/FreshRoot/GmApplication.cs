using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GmApplication
{
	private readonly CharStore _store;

	private readonly GameServer _game;

	private readonly FileLog _log;

	public GmApplication(CharStore store, GameServer game, FileLog log)
	{
		_store = store;
		_game = game;
		_log = log;
	}

	public async Task<object?> Dispatch(string operation, JsonElement payload)
	{
		switch (operation)
		{
        case "gm-cdk-list": case "gm-cdk-preview": case "gm-cdk-activate": case "gm-cdk-revoke":
            return await ManageCodesAsync(operation,payload);
		case "workshop":
        case "guild":
            return await _game.WorkshopAsync(operation,RequireCharacterId(payload),payload);
        case "privilege-status":
        case "privilege-update":
            return _store.ManagePrivilege(payload, operation == "privilege-update", _game, _log);
        case "events-status":
            return _game.Activities.Read();
        case "events-update":
        {
            var result=ApplyActivityUpdate(_game.Activities,payload);
            _store.UnlimitedFatigue=result.UnlimitedFatigue;
            _log.Write($"GM events-update revision={result.Revision} master={result.MasterEnabled} unlimitedFatigue={result.UnlimitedFatigue} unlimitedEntries={result.UnlimitedEntries} configured={result.Events.Length}");
            return result;
        }
        case "drops-status":
            return DropControl.Status(_game.Drops.Read());
        case "drops-update":
        {
            var result=ApplyDropUpdate(_game.Drops,payload);
            _log.Write($"GM drops-update revision={result.Revision} dungeons={string.Join(",",result.Values.Keys)}");
            return DropControl.Status(result);
        }
        case "drops-reload":
        {
            var result=_game.Drops.Reload();
            _log.Write($"GM drops-reload revision={result.Revision} dungeons={string.Join(",",result.Values.Keys)}");
            return DropControl.Status(result);
        }
        case "town-robots-status": return await _game.TownRobotControl(payload,false);
        case "town-robots-update": return await _game.TownRobotControl(payload,true);
        case "status":
			return Status();
		case "characters":
			return Characters();
		case "fatigue-status":
			return FatigueStatus(payload);
		case "fatigue":
			return Fatigue(payload);
		case "gold-status":
			return GoldStatus(payload);
		case "gold":
			return Gold(payload);
		case "cera-status":
			return CeraStatus(payload);
		case "cera":
			return Cera(payload);
		case "level":
			return Level(payload);
		case "quests":
			return Quests(payload);
		case "unique-avatar-discard":
        {
            var row=RequireCharacter(RequireCharacterId(payload));
            RequireOffline(row.Id);
            int slot=payload.GetProperty("slot").GetInt32();
            long id=payload.GetProperty("item").GetInt64();
            long timestamp=payload.GetProperty("purchasedAt").GetInt64();
            if(!CharStore.GetAvatarInventory(row).Any(a=>a.Slot==slot && a.ItemId==id && a.PurchasedAt==timestamp))
                throw new InvalidDataException("装扮已变动，请刷新后重试");
            var saved=_store.DiscardAvatarRows(row,new[]{(0u,slot,id,1L)})
                ?? throw new InvalidDataException("请检查是否为背包装扮，正在被克隆的外观需先解除克隆");
            return new {saved.Name,slot,id};
        }
        case "unique-avatar-info":
        case "unique-avatar-exchange":
        {
            var row=RequireCharacter(RequireCharacterId(payload));
            RequireOffline(row.Id);
            if(operation=="unique-avatar-exchange")
            {
                row=_store.ExchangeUniqueAvatar(row,payload.GetProperty("slot").GetInt32(),payload.GetProperty("item").GetInt64())
                    ?? throw new InvalidDataException("请检查职业、永久装扮、背包槽及互换券 490710395");
            }
            var set=UniqueAvatars.Equipped(row);
            return new {row.Name,set.Pieces,set.Effect,
                tickets=CharStore.GetInventory(row).Where(i=>i.ItemId==490710395).Sum(i=>i.Count),
                bag=CharStore.GetAvatarInventory(row).Where(a=>UniqueAvatars.Parts.ContainsKey(a.ItemId)).Select(a=>{
                    var p=UniqueAvatars.Parts[a.ItemId];
                    return new {a.Slot,a.ItemId,p.Name,a.Ability,p.Other,a.PurchasedAt};
                }).ToArray()};
        }
        case "quest-complete":
			return QuestComplete(payload);
		case "quest-uncomplete":
			return QuestUncomplete(payload);
		case "mail":
			return await MailAsync(payload);
		case "inbox":
			return await InboxAsync(payload);
		case "receipt":
		case "full-prepare":
		case "full-receipt":
		case "item-options":
		case "full-mail":
			throw new InvalidDataException("操作 " + operation + " 第一期不支持：FreshRoot 没有邮箱系统，发物品是第二期。");
		default:
			throw new InvalidDataException("未知 GM 操作：" + operation + "。");
		}
	}

	private static DateTimeOffset? ReadEventDate(JsonElement e, string name, DateTimeOffset? keep)
	{
		if(!e.TryGetProperty(name, out var v)) return keep;
		if(v.ValueKind==JsonValueKind.Null) return null;
		if(v.ValueKind==JsonValueKind.String && DateTimeOffset.TryParse(v.GetString(), out var d)) return d;
		throw new InvalidDataException("活动日期 " + name + " 格式无效");
	}

	// 活动修改的统一入口，支持无限疲劳开关。
	public static ActivityControl.Snapshot ApplyActivityUpdate(ActivityControl activities, JsonElement payload)
	{
		var revision=payload.GetProperty("revision").GetInt64();
		var master=payload.GetProperty("masterEnabled").GetBoolean();
		var current=activities.Read();
		var changes=payload.GetProperty("changes").EnumerateArray().Select(e=>{
			var id=e.GetProperty("id").GetUInt16();
			var existing=current.Events.FirstOrDefault(x=>x.Id==id);
			return new ActivityControl.Entry(id,e.GetProperty("name").GetString() ?? "",e.GetProperty("enabled").GetBoolean(),
				ReadEventDate(e,"startUtc",existing?.StartUtc),ReadEventDate(e,"endUtc",existing?.EndUtc));
		}).ToArray();
		bool? unlimitedFatigue=null;
		if(payload.TryGetProperty("unlimitedFatigue", out var unlimited) && unlimited.ValueKind is JsonValueKind.True or JsonValueKind.False)
			unlimitedFatigue=unlimited.GetBoolean();
		else if(payload.TryGetProperty("UnlimitedFatigue", out var unlimitedPascal) && unlimitedPascal.ValueKind is JsonValueKind.True or JsonValueKind.False)
			unlimitedFatigue=unlimitedPascal.GetBoolean();
		bool? unlimitedEntries=null;
		if(payload.TryGetProperty("unlimitedEntries", out var entriesUnlimited) && entriesUnlimited.ValueKind is JsonValueKind.True or JsonValueKind.False)
			unlimitedEntries=entriesUnlimited.GetBoolean();
		else if(payload.TryGetProperty("UnlimitedEntries", out var entriesUnlimitedPascal) && entriesUnlimitedPascal.ValueKind is JsonValueKind.True or JsonValueKind.False)
			unlimitedEntries=entriesUnlimitedPascal.GetBoolean();
		return activities.Update(revision,master,changes,unlimitedFatigue,unlimitedEntries);
	}

	// 掉落设置修改的统一入口（GmApplication 的 drops-update 与 GmWeb 直连数据库共用）。
	public static DropControl.Snapshot ApplyDropUpdate(DropControl drops, JsonElement payload)
	{
		var revision=payload.GetProperty("revision").GetInt64();
		if(!TryGetPropertyIgnoreCase(payload,"values",out var valuesElement) || valuesElement.ValueKind!=JsonValueKind.Object)
			throw new InvalidDataException("缺少掉落设置 values");
		var changes=new Dictionary<string,Dictionary<string,int>>();
		foreach(var dungeon in valuesElement.EnumerateObject())
		{
			if(dungeon.Value.ValueKind!=JsonValueKind.Object) throw new InvalidDataException("掉落设置格式不对：" + dungeon.Name);
			var map=new Dictionary<string,int>();
			foreach(var field in dungeon.Value.EnumerateObject())
			{
				if(field.Value.ValueKind!=JsonValueKind.Number || !field.Value.TryGetInt32(out int value))
					throw new InvalidDataException($"掉落设置 {dungeon.Name}.{field.Name} 必须是整数");
				map[field.Name]=value;
			}
			changes[dungeon.Name]=map;
		}
		return drops.Update(revision,changes);
	}

	private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
	{
		foreach(var p in obj.EnumerateObject())
			if(string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase)){value=p.Value;return true;}
		value=default;return false;
	}

	private static int RequireCharacterId(JsonElement payload)
	{
		if (!payload.TryGetProperty("characterId", out var value) || !value.TryGetInt32(out var value2) || value2 <= 0)
		{
			throw new InvalidDataException("characterId 必须是正整数。");
		}
		return value2;
	}

	private CharRow RequireCharacter(int charId)
	{
		return _store.FindCharacter(charId) ?? throw new InvalidDataException($"角色不存在：cid={charId}。");
	}

	private void RequireOffline(int charId)
	{
		if (_game.IsOnline(charId))
		{
			throw new InvalidDataException("角色在线：先退到选角界面再操作，金币、点券、等级和任务完成是离线操作，改完重新登录生效。");
		}
	}

	private object Status()
	{
		var (accounts, characters) = _store.Counts();
		return new
		{
			ready = true,
			profile = "FreshRoot",
			robotManagement = true,
			online = _game?.OnlinePlayerCount ?? 0,
			backend = _store.Backend,
			accounts = accounts,
			characters = characters
		};
	}

	private object Characters()
	{
		return (from c in _store.ListAllCharacters()
			select new
			{
				characterId = c.Id,
				accountId = c.AccountId,
				name = c.Name,
				level = c.Level,
				job = c.Job,
				growType = 0,
				online = _game.IsOnline(c.Id)
			}).ToArray();
	}

	private object FatigueStatus(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		int fatigueLimit = CharStore.GetFatigueLimit(charRow);
		int fatigue = CharStore.GetFatigue(charRow);
		return new
		{
			characterId = charRow.Id,
			used = fatigueLimit - fatigue,
			maximum = fatigueLimit,
			remaining = fatigue,
			online = _game.IsOnline(charRow.Id)
		};
	}

	private object Fatigue(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		bool flag = payload.TryGetProperty("full", out var value) && value.ValueKind == JsonValueKind.True;
		int value2 = 0;
		if (!flag && (!payload.TryGetProperty("amount", out var value3) || !value3.TryGetInt32(out value2) || value2 <= 0))
		{
			throw new InvalidDataException("amount 必须是正数，或用 full=true 回满。");
		}
		if (_game.IsInDungeon(charRow.Id))
		{
			throw new InvalidDataException("角色正在副本里：回城后再恢复疲劳，副本内不改。");
		}
		int fatigueLimit = CharStore.GetFatigueLimit(charRow);
		int fatigue = CharStore.GetFatigue(charRow);
		int num = fatigueLimit - fatigue;
		if (num == 0)
		{
			return new
			{
				characterId = charRow.Id,
				beforeUsed = 0,
				beforeMaximum = fatigueLimit,
				afterUsed = 0,
				afterMaximum = fatigueLimit,
				recovered = 0,
				note = "疲劳已满，不用恢复。"
			};
		}
		int num2 = (flag ? num : Math.Min(value2, num));
		int fatigue2 = CharStore.GetFatigue(_store.SetFatigue(charRow.AccountId, charRow.Id, fatigue + num2) ?? throw new InvalidDataException("疲劳恢复没有生效，什么都没改。"));
		return new
		{
			characterId = charRow.Id,
			beforeUsed = num,
			beforeMaximum = fatigueLimit,
			afterUsed = fatigueLimit - fatigue2,
			afterMaximum = fatigueLimit,
			recovered = num2,
			note = "在线城镇显示可能要到下次进本或重登才刷新，进本时读的是新值。"
		};
	}

	private object GoldStatus(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		return new
		{
			characterId = charRow.Id,
			gold = CharStore.GetGold(charRow),
			online = _game.IsOnline(charRow.Id)
		};
	}

	private object Gold(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		bool flag = payload.TryGetProperty("set", out var value) && value.ValueKind == JsonValueKind.True;
		if (!payload.TryGetProperty("amount", out var value2) || !value2.TryGetInt32(out var value3))
		{
			throw new InvalidDataException("amount 必须是整数。");
		}
		if (flag)
		{
			if (value3 < 0)
			{
				throw new InvalidDataException("set 的 amount 不能小于 0。");
			}
		}
		else if (value3 <= 0)
		{
			throw new InvalidDataException("add 的 amount 必须是正数，或用 set=true。");
		}
		RequireOffline(charRow.Id);
		int gold = CharStore.GetGold(charRow);
		long num = (flag ? value3 : ((long)gold + (long)value3));
		if (num > int.MaxValue)
		{
			throw new InvalidDataException("金币结果会超出整数上限。");
		}
		int gold2 = CharStore.GetGold(_store.SetGold(charRow.AccountId, charRow.Id, (int)num) ?? throw new InvalidDataException("金币修改没有生效，什么都没改。"));
		if (gold2 != (int)num)
		{
			throw new InvalidDataException("金币修改没有生效，什么都没改。");
		}
		return new
		{
			characterId = charRow.Id,
			before = gold,
			after = gold2,
			changed = gold2 - gold,
			mode = (flag ? "set" : "add"),
			note = "离线修改；登录后看到新金币。"
		};
	}

	private object CeraStatus(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		return new
		{
			characterId = charRow.Id,
			accountId = charRow.AccountId,
			cera = _store.GetCera(charRow),
			online = _game.IsOnline(charRow.Id),
			note = "点券 = cera。登录后客户端点券显示新值（op63 回包 noti 53）。"
		};
	}

	private object Cera(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		bool flag = payload.TryGetProperty("set", out var value) && value.ValueKind == JsonValueKind.True;
		if (!payload.TryGetProperty("amount", out var value2) || !value2.TryGetInt32(out var value3))
		{
			throw new InvalidDataException("amount 必须是整数。");
		}
		if (flag)
		{
			if (value3 < 0)
			{
				throw new InvalidDataException("set 的 amount 不能小于 0。");
			}
		}
		else if (value3 <= 0)
		{
			throw new InvalidDataException("add 的 amount 必须是正数，或用 set=true。");
		}
		RequireOffline(charRow.Id);
		int cera = _store.GetCera(charRow);
		long num = (flag ? value3 : ((long)cera + (long)value3));
		if (num > int.MaxValue)
		{
			throw new InvalidDataException("点券结果会超出整数上限。");
		}
		int cera2 = _store.GetCera(_store.SetCera(charRow.AccountId, charRow.Id, (int)num, cera) ?? throw new InvalidDataException("点券修改没有生效，什么都没改。"));
		if (cera2 != (int)num)
		{
			throw new InvalidDataException("点券修改没有生效，什么都没改。");
		}
		return new
		{
			characterId = charRow.Id,
			beforeCera = cera,
			afterCera = cera2,
			changed = cera2 - cera,
			mode = (flag ? "set" : "add"),
			note = "离线修改；登录后客户端点券显示新值（op63 回包 noti 53）。"
		};
	}

	private object Level(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		if (!payload.TryGetProperty("level", out var value) || !value.TryGetInt32(out var value2) || value2 < 1 || value2 > 100)
		{
			throw new InvalidDataException("level 必须是 1 到 100。");
		}
		RequireOffline(charRow.Id);
		int level = charRow.Level;
		ulong exp = CharStore.GetExp(charRow);
		ulong exp2 = CharStore.GetExp(_store.SetLevel(charRow.AccountId, charRow.Id, value2) ?? throw new InvalidDataException("等级修改没有生效，什么都没改。"));
		return new
		{
			characterId = charRow.Id,
			beforeLevel = level,
			beforeExp = exp,
			afterLevel = value2,
			afterExp = exp2,
			note = "SP 按等级派生，改级后 SP 自动对上；TP 在 50 级以下本来就是 0。"
		};
	}

	private object Quests(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		List<uint> acceptedQuests = CharStore.GetAcceptedQuests(charRow);
		List<uint> list = (from q in CharStore.GetCompletedQuests(charRow)
			orderby q
			select q).ToList();
		return new
		{
			characterId = charRow.Id,
			online = _game.IsOnline(charRow.Id),
			active = acceptedQuests.Select((uint q, int i) => new
			{
				slot = i,
				questId = (int)q,
				triggerValue = 0
			}).ToArray(),
			completedCount = list.Count,
			completed = list.Select((uint q) => (int)q).ToArray()
		};
	}

	private object QuestComplete(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		List<uint> list = new List<uint>();
		JsonElement value3;
		if (payload.TryGetProperty("questIds", out var value) && value.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in value.EnumerateArray())
			{
				if (!item.TryGetUInt32(out var value2))
				{
					throw new InvalidDataException("questIds 里有非整数。");
				}
				list.Add(value2);
			}
		}
		else if (payload.TryGetProperty("questId", out value3))
		{
			if (!value3.TryGetUInt32(out var value4))
			{
				throw new InvalidDataException("questId 必须是整数。");
			}
			list.Add(value4);
		}
		list = list.Distinct().ToList();
		if (list.Count < 1 || list.Count > 100)
		{
			throw new InvalidDataException("一次最多完成 100 个任务，至少 1 个。");
		}
		foreach (uint item2 in list)
		{
			if (item2 < 1 || item2 > 65535)
			{
				throw new InvalidDataException($"任务编号超出范围：{item2}。");
			}
		}
		RequireOffline(charRow.Id);
		(List<uint> Completed, List<uint> AlreadyCompleted, CharRow? Row) tuple = _store.CompleteQuests(charRow.AccountId, charRow.Id, list);
		var (source, source2, _) = tuple;
		if ((object)tuple.Row == null)
		{
			throw new InvalidDataException("任务完成没有生效，什么都没改。");
		}
		return new
		{
			characterId = charRow.Id,
			completed = source.Select((uint q) => (int)q).ToArray(),
			alreadyCompleted = source2.Select((uint q) => (int)q).ToArray(),
			titlesDelivered = 0,
			growChanged = false,
			note = "FreshRoot 管理完成只标记完成，不发任务奖励经验/金币/物品，不处理转职/觉醒/称号，不授予副职业；完成后重新登录查看任务栏。"
		};
	}

	private object QuestUncomplete(JsonElement payload)
	{
		CharRow charRow = RequireCharacter(RequireCharacterId(payload));
		if (!payload.TryGetProperty("questId", out var value) || !value.TryGetUInt32(out var value2) || value2 < 1 || value2 > 65535)
		{
			throw new InvalidDataException("questId 必须是 1 到 65535 的整数。");
		}
		RequireOffline(charRow.Id);
		(int Deleted, CharRow? Row) tuple = _store.UncompleteQuest(charRow.AccountId, charRow.Id, value2);
		var (deleted, _) = tuple;
		if ((object)tuple.Row == null)
		{
			throw new InvalidDataException("取消完成没有生效，什么都没改。");
		}
		return new
		{
			characterId = charRow.Id,
			questId = (int)value2,
			deleted = deleted
		};
	}
	// GM mail（2026-12-03）：走满级邮件同一条发邮件路（GameServer.GmSendMailAsync ->
	// AppendAuctionMail 写 auction.json，角色在线时补 noti 99 提醒）。在线也能发，
	// 进游戏开邮箱领（op95 领取走现有领取逻辑）。不要求角色离线。
	// 强化/增幅：grant 里的 mode/level/attribute 在现有机制里没有落点——背包只存
	// (slot, itemId, count)，邮件附件只存 (itemId, count)，领取时 AddInventoryItem
	// 也只认 (itemId, count)，强化/增幅写进去也会在领取时丢掉。所以 enhance>0 /
	// mode!=None / attribute!=None 直接报错拒绝（DIAG 留痕），绝不静默发 +0 装备；
	// 要发强化/增幅装，得先有装备实例模型（另议，不在这里发明）。
	private async Task<object> MailAsync(JsonElement payload)
	{
		int charId = RequireCharacterId(payload);
		CharRow row = RequireCharacter(charId);
		string? grantAccount = null;
		if (payload.TryGetProperty("accountId", out var acc))
		{
			if (acc.ValueKind == JsonValueKind.Number && acc.TryGetInt32(out var ai)) grantAccount = ai.ToString();
			else if (acc.ValueKind == JsonValueKind.String) grantAccount = acc.GetString();
			else throw new InvalidDataException("accountId 格式不对。");
		}
		if (grantAccount != null && grantAccount != row.AccountId)
		{
			throw new InvalidDataException($"accountId 与角色不符：grant={grantAccount}，角色归属={row.AccountId}。");
		}
		if (!payload.TryGetProperty("itemId", out var itemEl) || !itemEl.TryGetInt64(out var itemId) || itemId <= 0)
		{
			throw new InvalidDataException("itemId 必须是正整数。");
		}
		if (!payload.TryGetProperty("count", out var countEl) || !countEl.TryGetInt64(out var count) || count < 1 || count > int.MaxValue)
		{
			throw new InvalidDataException("count 必须是 1 到 2147483647 的整数。");
		}
		long gold = 0;
		if (payload.TryGetProperty("gold", out var goldEl) && (!goldEl.TryGetInt64(out gold) || gold < 0))
		{
			throw new InvalidDataException("gold 不能小于 0。");
		}
		string mode = payload.TryGetProperty("mode", out var modeEl) && modeEl.ValueKind == JsonValueKind.String ? modeEl.GetString() ?? "None" : "None";
		int level = 0;
		if (payload.TryGetProperty("level", out var levelEl) && !levelEl.TryGetInt32(out level))
		{
			throw new InvalidDataException("level 必须是整数。");
		}
		string attribute = payload.TryGetProperty("attribute", out var attrEl) && attrEl.ValueKind == JsonValueKind.String ? attrEl.GetString() ?? "None" : "None";
		if (level < 0 || level > 31)
		{
			throw new InvalidDataException("level 必须是 0 到 31。");
		}
		if (mode is not ("None" or "Reinforcement" or "Amplification"))
		{
			throw new InvalidDataException($"mode 不认识：{mode}。");
		}
		if (attribute is not ("None" or "Strength" or "Intelligence" or "Vitality" or "Spirit"))
		{
			throw new InvalidDataException($"attribute 不认识：{attribute}。");
		}
		if (level != 0 || !string.Equals(mode, "None", StringComparison.OrdinalIgnoreCase) || !string.Equals(attribute, "None", StringComparison.OrdinalIgnoreCase))
		{
			_log.Write($"DIAG gm-mail-enhance-rejected char={charId} item={itemId} mode={mode} level={level} attribute={attribute}");
			throw new InvalidDataException("强化/增幅发放暂不支持：服务端背包没有装备强化/增幅实例模型（背包只存 slot/itemId/count，邮件附件只存 itemId/count），带强化/增幅的装备发到邮箱、领取后会丢属性；请先发 +0 装备（enhance=0），等装备实例模型实现后再发强化/增幅装。");
		}
		string text = payload.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String ? textEl.GetString() ?? "" : "";
		string requestId = payload.TryGetProperty("requestId", out var reqEl) && reqEl.ValueKind == JsonValueKind.String ? reqEl.GetString() ?? "" : "";
		string title = string.IsNullOrWhiteSpace(text) ? "GM发放" : text;
		string body = $"GM发放：物品 {itemId}×{count}。" + (gold > 0 ? $"金币 {gold}。" : "") + (requestId.Length > 0 ? $"（requestId={requestId}）" : "") + "请在邮箱领取。";
		ulong mailId = await _game.GmSendMailAsync(charId, row.AccountId, itemId, count, gold, title, body);
		_log.Write($"DIAG gm-mail char={charId} mail={mailId} item={itemId}x{count} gold={gold} req={requestId}");
		return new
		{
			characterId = charId,
			accountId = row.AccountId,
			mailId = mailId,
			itemId = itemId,
			count = count,
			gold = gold,
			sender = "GM",
			title = title,
			online = _game.IsOnline(charId),
			note = "已发到邮箱，进游戏开邮箱领取。"
		};
	}

	// GM inbox（2026-12-03）：读 auction.json 里该角色的全部邮件（GmListInboxAsync）。
	private async Task<object> InboxAsync(JsonElement payload)
	{
		CharRow row = RequireCharacter(RequireCharacterId(payload));
		object inbox = await _game.GmListInboxAsync(row.Id);
		return new
		{
			characterId = row.Id,
			accountId = row.AccountId,
			name = row.Name,
			level = row.Level,
			inbox = inbox
		};
	}

}
