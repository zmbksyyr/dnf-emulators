using System.Text.Json;

namespace FreshRoot;

// GM operation dispatch for the local named pipe (original code).
// Reply shapes mirror the old server's FormalGmApplication so the
// existing GmTool/GmWeb clients parse them unchanged: status,
// characters, fatigue-*, gold-*, cera-*, level, quests,
// quest-complete, quest-uncomplete. inbox/mail (and the full-*
// mail/receipt/item-options family) are explicitly unsupported in
// phase 1 -- FreshRoot has no mailbox system -- and return an error
// instead of fake data.
public sealed class GmApplication
{
    private readonly CharStore _store;
    private readonly GameServer _game;
    private readonly FileLog _log;

    public GmApplication(CharStore store, GameServer game, FileLog log)
    {
        _store = store; _game = game; _log = log;
    }

    public object? Dispatch(string operation, JsonElement payload)
    {
        return operation switch
        {
            "status" => Status(),
            "characters" => Characters(),
            "fatigue-status" => FatigueStatus(payload),
            "fatigue" => Fatigue(payload),
            "gold-status" => GoldStatus(payload),
            "gold" => Gold(payload),
            "cera-status" => CeraStatus(payload),
            "cera" => Cera(payload),
            "level" => Level(payload),
            "quests" => Quests(payload),
            "quest-complete" => QuestComplete(payload),
            "quest-uncomplete" => QuestUncomplete(payload),
            "inbox" or "mail" or "receipt" or "full-mail" or "full-prepare" or "full-receipt" or "item-options"
                => throw new InvalidDataException($"操作 {operation} 第一期不支持：FreshRoot 没有邮箱系统，发物品是第二期。"),
            _ => throw new InvalidDataException($"未知 GM 操作：{operation}。"),
        };
    }

    private static int RequireCharacterId(JsonElement payload)
    {
        if (!payload.TryGetProperty("characterId", out var v) || !v.TryGetInt32(out var id) || id <= 0)
            throw new InvalidDataException("characterId 必须是正整数。");
        return id;
    }

    private CharRow RequireCharacter(int charId)
        => _store.FindCharacter(charId) ?? throw new InvalidDataException($"角色不存在：cid={charId}。");

    // Gold/cera/level/quest-complete/quest-uncomplete require the
    // character to be offline (back at the select screen). The change
    // is persisted to store.json and read on the next login, so an
    // online character would not see it until relog anyway -- refusing
    // keeps the rule visible instead of silently "not working".
    private void RequireOffline(int charId)
    {
        if (_game.IsOnline(charId))
            throw new InvalidDataException("角色在线：先退到选角界面再操作，金币、点券、等级和任务完成是离线操作，改完重新登录生效。");
    }

    private object Status()
    {
        var (accounts, characters) = _store.Counts();
        return new { ready = true, profile = "FreshRoot", backend = _store.Backend, accounts, characters };
    }

    private object Characters()
    {
        return _store.ListAllCharacters().Select(c => new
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
        var row = RequireCharacter(RequireCharacterId(payload));
        int limit = CharStore.GetFatigueLimit(row);
        int remaining = CharStore.GetFatigue(row);
        // No dayId: FreshRoot does not track a fatigue day, and no
        // client reads it.
        return new { characterId = row.Id, used = limit - remaining, maximum = limit, remaining, online = _game.IsOnline(row.Id) };
    }

    private object Fatigue(JsonElement payload)
    {
        var row = RequireCharacter(RequireCharacterId(payload));
        bool full = payload.TryGetProperty("full", out var f) && f.ValueKind == JsonValueKind.True;
        int amount = 0;
        if (!full)
        {
            if (!payload.TryGetProperty("amount", out var a) || !a.TryGetInt32(out amount) || amount <= 0)
                throw new InvalidDataException("amount 必须是正数，或用 full=true 回满。");
        }
        if (_game.IsInDungeon(row.Id))
            throw new InvalidDataException("角色正在副本里：回城后再恢复疲劳，副本内不改。");
        int limit = CharStore.GetFatigueLimit(row);
        int before = CharStore.GetFatigue(row);
        int used = limit - before;
        if (used == 0)
            return new { characterId = row.Id, beforeUsed = 0, beforeMaximum = limit, afterUsed = 0, afterMaximum = limit, recovered = 0, note = "疲劳已满，不用恢复。" };
        int recovery = full ? used : Math.Min(amount, used);
        var updated = _store.SetFatigue(row.AccountId, row.Id, before + recovery)
            ?? throw new InvalidDataException("疲劳恢复没有生效，什么都没改。");
        int afterRemaining = CharStore.GetFatigue(updated);
        return new
        {
            characterId = row.Id,
            beforeUsed = used,
            beforeMaximum = limit,
            afterUsed = limit - afterRemaining,
            afterMaximum = limit,
            recovered = recovery,
            note = "在线城镇显示可能要到下次进本或重登才刷新，进本时读的是新值。"
        };
    }

    private object GoldStatus(JsonElement payload)
    {
        var row = RequireCharacter(RequireCharacterId(payload));
        return new { characterId = row.Id, gold = CharStore.GetGold(row), online = _game.IsOnline(row.Id) };
    }

    private object Gold(JsonElement payload)
    {
        var row = RequireCharacter(RequireCharacterId(payload));
        bool set = payload.TryGetProperty("set", out var s) && s.ValueKind == JsonValueKind.True;
        if (!payload.TryGetProperty("amount", out var a) || !a.TryGetInt32(out var amount))
            throw new InvalidDataException("amount 必须是整数。");
        if (set) { if (amount < 0) throw new InvalidDataException("set 的 amount 不能小于 0。"); }
        else if (amount <= 0) throw new InvalidDataException("add 的 amount 必须是正数，或用 set=true。");
        RequireOffline(row.Id);
        int before = CharStore.GetGold(row);
        long target = set ? amount : (long)before + amount;
        if (target > int.MaxValue) throw new InvalidDataException("金币结果会超出整数上限。");
        var updated = _store.SetGold(row.AccountId, row.Id, (int)target)
            ?? throw new InvalidDataException("金币修改没有生效，什么都没改。");
        int after = CharStore.GetGold(updated);
        if (after != (int)target) throw new InvalidDataException("金币修改没有生效，什么都没改。");
        return new { characterId = row.Id, before, after, changed = after - before, mode = set ? "set" : "add", note = "离线修改；登录后看到新金币。" };
    }

    private object CeraStatus(JsonElement payload)
    {
        var row = RequireCharacter(RequireCharacterId(payload));
        return new
        {
            characterId = row.Id,
            accountId = row.AccountId,
            cera = CharStore.GetCera(row),
            online = _game.IsOnline(row.Id),
            note = "点券 = cera。登录后客户端点券显示新值（op63 回包 noti 53）。"
        };
    }

    private object Cera(JsonElement payload)
    {
        var row = RequireCharacter(RequireCharacterId(payload));
        bool set = payload.TryGetProperty("set", out var s) && s.ValueKind == JsonValueKind.True;
        if (!payload.TryGetProperty("amount", out var a) || !a.TryGetInt32(out var amount))
            throw new InvalidDataException("amount 必须是整数。");
        if (set) { if (amount < 0) throw new InvalidDataException("set 的 amount 不能小于 0。"); }
        else if (amount <= 0) throw new InvalidDataException("add 的 amount 必须是正数，或用 set=true。");
        RequireOffline(row.Id);
        int before = CharStore.GetCera(row);
        long target = set ? amount : (long)before + amount;
        if (target > int.MaxValue) throw new InvalidDataException("点券结果会超出整数上限。");
        var updated = _store.SetCera(row.AccountId, row.Id, (int)target)
            ?? throw new InvalidDataException("点券修改没有生效，什么都没改。");
        int after = CharStore.GetCera(updated);
        if (after != (int)target) throw new InvalidDataException("点券修改没有生效，什么都没改。");
        return new { characterId = row.Id, beforeCera = before, afterCera = after, changed = after - before, mode = set ? "set" : "add", note = "离线修改；登录后客户端点券显示新值（op63 回包 noti 53）。" };
    }

    private object Level(JsonElement payload)
    {
        var row = RequireCharacter(RequireCharacterId(payload));
        if (!payload.TryGetProperty("level", out var l) || !l.TryGetInt32(out var target) || target < 1 || target > 100)
            throw new InvalidDataException("level 必须是 1 到 100。");
        RequireOffline(row.Id);
        int beforeLevel = row.Level;
        ulong beforeExp = CharStore.GetExp(row);
        var updated = _store.SetLevel(row.AccountId, row.Id, target)
            ?? throw new InvalidDataException("等级修改没有生效，什么都没改。");
        ulong afterExp = CharStore.GetExp(updated);
        return new
        {
            characterId = row.Id,
            beforeLevel,
            beforeExp,
            afterLevel = target,
            afterExp,
            note = "SP 按等级派生，改级后 SP 自动对上；TP 在 50 级以下本来就是 0。"
        };
    }

    private object Quests(JsonElement payload)
    {
        var row = RequireCharacter(RequireCharacterId(payload));
        var accepted = CharStore.GetAcceptedQuests(row);
        var completed = CharStore.GetCompletedQuests(row).OrderBy(q => q).ToList();
        return new
        {
            characterId = row.Id,
            online = _game.IsOnline(row.Id),
            // triggerValue is 0 for now: FreshRoot tracks only whether
            // a quest is accepted, not its per-step progress value.
            active = accepted.Select((q, i) => new { slot = i, questId = (int)q, triggerValue = 0 }).ToArray(),
            completedCount = completed.Count,
            completed = completed.Select(q => (int)q).ToArray()
        };
    }

    private object QuestComplete(JsonElement payload)
    {
        var row = RequireCharacter(RequireCharacterId(payload));
        var questIds = new List<uint>();
        if (payload.TryGetProperty("questIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                if (!el.TryGetUInt32(out var q)) throw new InvalidDataException("questIds 里有非整数。");
                questIds.Add(q);
            }
        }
        else if (payload.TryGetProperty("questId", out var one))
        {
            if (!one.TryGetUInt32(out var q)) throw new InvalidDataException("questId 必须是整数。");
            questIds.Add(q);
        }
        questIds = questIds.Distinct().ToList();
        if (questIds.Count < 1 || questIds.Count > 100)
            throw new InvalidDataException("一次最多完成 100 个任务，至少 1 个。");
        foreach (var q in questIds)
            if (q < 1 || q > 65535) throw new InvalidDataException($"任务编号超出范围：{q}。");
        RequireOffline(row.Id);
        var (completed, alreadyCompleted, updated) = _store.CompleteQuests(row.AccountId, row.Id, questIds);
        if (updated is null) throw new InvalidDataException("任务完成没有生效，什么都没改。");
        return new
        {
            characterId = row.Id,
            completed = completed.Select(q => (int)q).ToArray(),
            alreadyCompleted = alreadyCompleted.Select(q => (int)q).ToArray(),
            titlesDelivered = 0,
            growChanged = false,
            note = "FreshRoot 管理完成只标记完成，不发任务奖励经验/金币/物品，不处理转职/觉醒/称号，不授予副职业；完成后重新登录查看任务栏。"
        };
    }

    private object QuestUncomplete(JsonElement payload)
    {
        var row = RequireCharacter(RequireCharacterId(payload));
        if (!payload.TryGetProperty("questId", out var q) || !q.TryGetUInt32(out var questId) || questId < 1 || questId > 65535)
            throw new InvalidDataException("questId 必须是 1 到 65535 的整数。");
        RequireOffline(row.Id);
        var (deleted, updated) = _store.UncompleteQuest(row.AccountId, row.Id, questId);
        if (updated is null) throw new InvalidDataException("取消完成没有生效，什么都没改。");
        return new { characterId = row.Id, questId = (int)questId, deleted };
    }
}
