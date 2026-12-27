using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Dnf115;

internal sealed record AiPartyConfig(bool Enabled, string TacticsMode, bool AutoSkill, bool AutoAwaken,
    bool AutoQuestSync, bool AutoXpSync);
internal sealed record AiPartyRole(int Slot, long CharacterId, string Name, int Level, int Job,
    string JobName, bool IsBuffer, int Awakening, bool? Online = null)
{
    internal bool CanJoin => Online != true && CharacterId is > 0 and < ushort.MaxValue;
}
internal enum AiPlan { Farm, Train, Assist }
internal sealed record AiPlaybookEntry(int DungeonId, string Label, int Encounters, int Clears, int Deaths,
    int GroggyEvents, int AvgClearMs, bool WaitGroggy, bool BurstOnSight, int RetreatHp, int MasteryLevel);
internal sealed record AiPlaybook(bool Ok, long Revision, AiPlaybookEntry[] Entries);
internal sealed record AiOptimization(bool Ok, int Optimized, AiPartyState State);
internal sealed record AiPartyState(long AccountId, AiPartyConfig Config, AiPartyRole[] Characters, int[] SelectedSlots)
{
    // 接口用 -1 填满余下的槽位。保留队伍顺序，不能按角色列表顺序重新排序。
    internal int[] Selection => SelectedSlots.Where(s => s >= 0).ToArray();
    internal bool Accepts(int[] slots) => slots.Length <= 3 && slots.Distinct().Count() == slots.Length &&
        slots.All(slot => Characters.Any(c => c.Slot == slot));

    // “我玩”只是预选，实际主角由游戏内选角决定。
    internal AiPartyRole? ActiveHero =>
        Characters.Count(c => c.Online == true) == 1 ? Characters.First(c => c.Online == true) : null;

    internal (AiPartyConfig Settings, int[] Slots)? Preview(int? heroSlot, AiPlan plan)
    {
        var hero = Characters.FirstOrDefault(c => c.Slot == heroSlot);
        if (hero == null || Characters.Any(c => c.Online == null) ||
            hero.Online != true && Characters.Any(c => c.Online == true)) return null;
        var candidates = Characters.Where(c => c.CanJoin && c.Slot != hero.Slot)
            .OrderBy(c => plan == AiPlan.Train ? c.Level : -c.Level)
            .ThenByDescending(c => c.Awakening).ThenBy(c => c.Slot).ToList();
        if (candidates.Count == 0) return null;
        // 刷图时主号不是辅助就优先补一个辅助；带小号则从最低等级开始选。
        if (plan != AiPlan.Train)
        {
            var support = hero.IsBuffer ? null : candidates.FirstOrDefault(c => c.IsBuffer);
            candidates = candidates.OrderBy(c => c == support ? 0 : c.IsBuffer ? 2 : 1).ToList();
        }
        var settings = Config with {
            // 使用自修版原生角色槽，不要求额外的客户端战术组件。
            Enabled = true, TacticsMode = "native", AutoSkill = false, AutoAwaken = false,
            AutoXpSync = plan != AiPlan.Assist, AutoQuestSync = plan == AiPlan.Train
        };
        return (settings, candidates.Take(3).Select(c => c.Slot).ToArray());
    }
}

internal sealed partial class Core
{
    sealed record AiPartySaved(bool Ok, AiPartyState State);
    static readonly JsonSerializerOptions AiJson = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    internal async Task<AiPartyState> ReadAiParty(int pid, string account, string password, CancellationToken cancel) =>
        ValidateState(await PostAiParty<AiPartyState>(pid, "state/query", new { account, password }, cancel));

    async Task EnsureCurrentParty(int pid, string account, string password, AiPartyState loaded, int[] slots, CancellationToken cancel)
    {
        // 界面打开后可能在游戏内换过编队、删角或换槽。不要把旧选择写给新角色。
        var now = await ReadAiParty(pid, account, password, cancel);
        if (now.AccountId != loaded.AccountId || now.Config != loaded.Config ||
            !now.Selection.SequenceEqual(loaded.Selection) || !now.Accepts(slots) ||
            !now.Characters.Select(c => (c.Slot, c.CharacterId, c.Online))
                .SequenceEqual(loaded.Characters.Select(c => (c.Slot, c.CharacterId, c.Online))))
            throw new Trouble("未保存", "角色或编队已变化，请重新读取后再编辑。");
    }

    internal async Task<AiPartyState> SaveAiParty(int pid, string account, string password, AiPartyState loaded,
        AiPartyConfig config, int[] slots, CancellationToken cancel)
    {
        await EnsureCurrentParty(pid, account, password, loaded, slots, cancel);
        var saved = await PostAiParty<AiPartySaved>(pid, "state", new
        {
            account, password, config.Enabled, config.TacticsMode, config.AutoSkill, config.AutoAwaken,
            config.AutoQuestSync, config.AutoXpSync, selectedSlots = slots, optimizeSkillsNow = false
        }, cancel);
        var state = ValidateState(saved.Ok ? saved.State : null);
        if (state.AccountId != loaded.AccountId || state.Config != config || !state.Selection.SequenceEqual(slots))
            throw new Trouble("编队已变化", "服务端返回的编队与本次保存不一致，请重新读取。");
        return state;
    }

    internal async Task<AiOptimization> OptimizeAiParty(int pid, string account, string password,
        AiPartyState loaded, CancellationToken cancel)
    {
        await EnsureCurrentParty(pid, account, password, loaded, loaded.Selection, cancel);
        var result = await PostAiParty<AiOptimization>(pid, "optimize", new { account, password }, cancel);
        if (!result.Ok || result.Optimized < 0 || ValidateState(result.State).AccountId != loaded.AccountId)
            throw new Trouble("响应异常", "未能确认优化结果，请重新读取。");
        return result;
    }

    internal async Task<AiPlaybook> ReadAiPlaybook(int pid, string account, string password, CancellationToken cancel)
    {
        var book = await PostAiParty<AiPlaybook>(pid, "playbook/query", new { account, password }, cancel);
        if (!book.Ok || book.Entries.Any(e => e == null || e.DungeonId <= 0))
            throw new Trouble("响应异常", "未能确认学习记忆，请重新读取。");
        return book;
    }

    async Task<T> PostAiParty<T>(int pid, string path, object request, CancellationToken cancel) where T : class
    {
        // 不采用用户设置里的服务器地址。每次发送前确认是打开面板时本目录启动的那个服务。
        using var process = ServerProcess();
        if (process?.Id != pid || Running(pid) == null || !Listening(pid, ListenerOwners()) ||
            !IPAddress.TryParse(Local, out var ip) || !IPAddress.IsLoopback(ip) || process.HasExited)
            throw new Trouble("未连接", "本机服务器已停止或切换，请重新打开假人编队。");
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 * 1024
        };
        using var response = await http.PostAsJsonAsync($"http://{ip}:{LoginPort}/api/ai-party/{path}", request, cancel);
        if (!response.IsSuccessStatusCode)
            throw new Trouble("请求失败", response.StatusCode switch
            {
                HttpStatusCode.Conflict => "选图或副本中不能调整，请回城后再试。",
                HttpStatusCode.Unauthorized => "账号或密码不正确。",
                HttpStatusCode.Forbidden => "账号已停用。",
                HttpStatusCode.NotFound => "账号不存在，或本机服务器未提供此功能。",
                HttpStatusCode.BadRequest => "未接受本次设置，请重新读取。",
                _ => "服务端没有正常应答，请稍后重新读取。"
            });
        return await response.Content.ReadFromJsonAsync<T>(AiJson, cancel)
            ?? throw new Trouble("响应异常", "响应不完整，请重新读取。");
    }

    static AiPartyState ValidateState(AiPartyState? state)
    {
        if (state == null || state.AccountId <= 0 || state.Characters.Any(c => c == null || c.Slot < 0) ||
            state.Characters.DistinctBy(c => c.Slot).Count() != state.Characters.Length ||
            !state.Accepts(state.Selection) || state.Config.TacticsMode is not ("native" or "smart" or "aggressive" or "support"))
            throw new Trouble("响应异常", "编队数据不完整，请确认控制台与服务端版本一致。");
        return state;
    }
}
