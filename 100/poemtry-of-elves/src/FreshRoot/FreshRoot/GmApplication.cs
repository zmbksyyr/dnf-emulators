using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public sealed class GmApplication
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

	public object? Dispatch(string operation, JsonElement payload)
	{
		switch (operation)
		{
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
		case "quest-complete":
			return QuestComplete(payload);
		case "quest-uncomplete":
			return QuestUncomplete(payload);
		case "receipt":
		case "mail":
		case "inbox":
		case "full-prepare":
		case "full-receipt":
		case "item-options":
		case "full-mail":
			throw new InvalidDataException("操作 " + operation + " 第一期不支持：FreshRoot 没有邮箱系统，发物品是第二期。");
		default:
			throw new InvalidDataException("未知 GM 操作：" + operation + "。");
		}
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
			cera = CharStore.GetCera(charRow),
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
		int cera = CharStore.GetCera(charRow);
		long num = (flag ? value3 : ((long)cera + (long)value3));
		if (num > int.MaxValue)
		{
			throw new InvalidDataException("点券结果会超出整数上限。");
		}
		int cera2 = CharStore.GetCera(_store.SetCera(charRow.AccountId, charRow.Id, (int)num) ?? throw new InvalidDataException("点券修改没有生效，什么都没改。"));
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
}
