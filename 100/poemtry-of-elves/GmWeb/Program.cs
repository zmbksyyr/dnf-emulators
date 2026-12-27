using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.Data.Sqlite;
using PvfLib;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

// DNF100 网页版 GM 工具 v2（A21 网页控制台的样子，代码全部自己写，不抄 A21）。
// v2 新增：文件夹浏览选数据源、PVF 物品按名字搜索（见下面“网页版新增”一节）。
// 本地网页 http://localhost:5051/，只走 GM 管道，不直接改存档文件。
// 运行中的服务器自己管存档，所以在线改数据不会覆盖坏；金币、点券、等级、任务完成改完要
// 角色离线（退到选角界面）才生效，服务器在线时会拒绝，这是服务器的保护，不是 bug。
// FreshRoot 自带 GM 管道（GmPipeHost + GmApplication），不用装任何补丁：
// 状态、角色、疲劳、金币、点券、等级、任务 GM 第一期都能用。邮箱、发放物品是第二期，
// 现在点会返回服务器错误，网页上会原样显示出来。
//
// 管道协议（和 GmTool.exe 完全一致）：
//   管道名 = "DNF100-GM-" + SHA256(UTF8(store.json 完整路径转大写)) 前 24 个十六进制字符
//   每条消息 = 4 字节小端长度 + UTF-8 JSON
//   请求  = {"operation": "...", "payload": {...}}
//   回复  = {"success": bool, "data": ..., "error": "..."}  （注意是 data，不是 result）

const string ConfigFile = "gm-config.txt";
const string IndexFile = "index.html";

object indexLock = new object();
bool indexBuilding = false;
object growthSwitchLock = new object();
int indexProcessed = 0;
int indexTotal = 0;
string indexError = "";
List<ItemEntry>? cachedItems = null;
DateTime cachedItemsTime = DateTime.MinValue;
List<QuestEntry>? cachedQuests = null;
DateTime cachedQuestsTime = DateTime.MinValue;
Dictionary<string, string>? cachedStrings = null;
DateTime cachedStringsTime = DateTime.MinValue;
bool stringDumping = false;


var listener = new HttpListener();
// 密码验证要给局域网/云上的登录器用，所以除了 localhost 也监听所有网卡。
// http://+:5051/ 需要管理员权限（URL 保留）；没权限就退回只听 localhost，
// 那样只有本机能验密码，局域网朋友验不了。
listener.Prefixes.Add("http://+:5051/");
try { listener.Start(); }
catch (HttpListenerException)
{
    // Start() 失败后原 listener 已被释放，不能复用，必须新建一个
    // （否则 Prefixes.Add 会抛 ObjectDisposedException）。
    listener = new HttpListener();
    listener.Prefixes.Add("http://localhost:5051/");
    listener.Start();
    Console.WriteLine("注意：没拿到管理员权限，GM 只听 localhost:5051，局域网登录器验不了密码。请以管理员身份运行本程序。");
}
Console.WriteLine("GM 网页控制台已启动：打开浏览器访问 http://localhost:5051/");
Console.WriteLine("关掉这个窗口就停了。第一次用先在网页的“数据源”里填 store.json 路径。");

while (true)
{
    HttpListenerContext ctx;
    try
    {
        ctx = await listener.GetContextAsync();
    }
    catch (Exception ex)
    {
        Console.WriteLine("监听出错: " + ex.Message);
        break;
    }
    _ = HandleAsync(ctx);
}

async Task HandleAsync(HttpListenerContext ctx)
{
    try
    {
        string path = ctx.Request.Url?.AbsolutePath ?? "/";
        if (ctx.Request.HttpMethod == "GET" && (path == "/" || path == "/index.html"))
        {
            string htmlPath = Path.Combine(AppContext.BaseDirectory, IndexFile);
            if (!File.Exists(htmlPath))
            {
                await WriteTextAsync(ctx, 500, "text/plain; charset=utf-8",
                    "找不到 index.html：它必须和 GmWeb.exe 在同一个文件夹（bin\\Release\\net10.0）。");
                return;
            }
            byte[] bytes = await File.ReadAllBytesAsync(htmlPath);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
            return;
        }
        if (ctx.Request.HttpMethod == "GET" && path == "/api/config")
        {
            string saved = ReadDbPath();
            await WriteJsonAsync(ctx, 200,
                $"{{\"configured\":{(string.IsNullOrWhiteSpace(saved) ? "false" : "true")}," +
                $"\"dbPath\":{JsonSerializer.Serialize(saved ?? "")}}}");
            return;
        }
        if (ctx.Request.HttpMethod == "POST" && path == "/api/config")
        {
            string body = await ReadBodyAsync(ctx);
            string dbPath = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("dbPath", out var p)) dbPath = p.GetString() ?? "";
            }
            catch { }
            dbPath = dbPath.Trim();
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"store.json 路径不能为空。\"}");
                return;
            }
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, ConfigFile), dbPath);
            await WriteJsonAsync(ctx, 200,
                $"{{\"success\":true,\"configured\":true,\"dbPath\":{JsonSerializer.Serialize(dbPath)}}}");
            return;
        }
        if (ctx.Request.HttpMethod == "POST" && path == "/api/call")
        {
            string body = await ReadBodyAsync(ctx);
            string operation = "";
            string payloadJson = "{}";
            try
            {
                using var doc = JsonDocument.Parse(body);
                operation = doc.RootElement.GetProperty("operation").GetString() ?? "";
                if (doc.RootElement.TryGetProperty("payload", out var p)) payloadJson = p.GetRawText();
            }
            catch
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"请求格式不对。\"}");
                return;
            }
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在“数据源”里填 store.json 路径并保存。\"}");
                return;
            }
            string reply;
            try
            {
                if (operation == "mail")
                {
                    reply = await CallMailAsync(dbPath, payloadJson);
                }
                else
                {
                    reply = await CallPipeAsync(dbPath, operation, payloadJson);
                }
            }
            catch (Exception ex)
            {
                reply = $"{{\"success\":false,\"error\":{JsonSerializer.Serialize(ex.Message)}}}";
            }
            await WriteJsonAsync(ctx, 200, reply);
            return;
        }
        if (ctx.Request.HttpMethod == "GET" && path == "/api/web-config")
        {
            string db = ReadDbPath();
            string pvf = ReadWebConfigPvf();
            string derived = DerivePvfPath(db);
            await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new
            {
                pvfPath = pvf ?? "",
                derivedPvfPath = derived ?? "",
                pvfExists = !string.IsNullOrWhiteSpace(pvf) && File.Exists(pvf),
                derivedExists = !string.IsNullOrWhiteSpace(derived) && File.Exists(derived)
            }));
            return;
        }
        if (ctx.Request.HttpMethod == "POST" && path == "/api/web-config")
        {
            string body = await ReadBodyAsync(ctx);
            string pvf = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("pvfPath", out var p)) pvf = p.GetString() ?? "";
            }
            catch { }
            pvf = pvf.Trim();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "gm-web-config.json"),
                JsonSerializer.Serialize(new { pvfPath = pvf }));
            await WriteJsonAsync(ctx, 200, "{\"success\":true}");
            return;
        }
        if (ctx.Request.HttpMethod == "GET" && path == "/api/browse")
        {
            string browsePath = ctx.Request.QueryString["path"] ?? "";
            await WriteJsonAsync(ctx, 200, BrowseJson(browsePath));
            return;
        }
        if (ctx.Request.HttpMethod == "GET" && path == "/api/item-index-status")
        {
            await WriteJsonAsync(ctx, 200, ItemIndexStatusJson());
            return;
        }
        if (ctx.Request.HttpMethod == "POST" && path == "/api/build-item-index")
        {
            string pvf = ReadWebConfigPvf();
            if (string.IsNullOrWhiteSpace(pvf)) pvf = DerivePvfPath(ReadDbPath());
            if (string.IsNullOrWhiteSpace(pvf) || !File.Exists(pvf))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在数据源里选好 Script.pvf（或确认服务器 Data\\\\Pvf\\\\Script.pvf 存在）。\"}");
                return;
            }
            bool alreadyBuilding;
            lock (indexLock)
            {
                alreadyBuilding = indexBuilding;
                if (!alreadyBuilding)
                {
                    indexBuilding = true;
                    indexError = "";
                    indexProcessed = 0;
                    indexTotal = 0;
                }
            }
            if (alreadyBuilding)
            {
                await WriteJsonAsync(ctx, 200, "{\"success\":true,\"building\":true}");
                return;
            }
            _ = Task.Run(() => BuildItemIndex(pvf));
            await WriteJsonAsync(ctx, 200, "{\"success\":true,\"building\":true}");
            return;
        }
        if (ctx.Request.HttpMethod == "POST" && path == "/api/dump-strings")
        {
            string pvf = ReadWebConfigPvf();
            if (string.IsNullOrWhiteSpace(pvf)) pvf = DerivePvfPath(ReadDbPath());
            if (string.IsNullOrWhiteSpace(pvf) || !File.Exists(pvf))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在数据源里选好 Script.pvf（或确认服务器 Data\\\\Pvf\\\\Script.pvf 存在）。\"}");
                return;
            }
            bool alreadyDumping;
            lock (indexLock)
            {
                alreadyDumping = stringDumping;
                if (!alreadyDumping) stringDumping = true;
            }
            if (alreadyDumping)
            {
                await WriteJsonAsync(ctx, 200, "{\"success\":true,\"dumping\":true}");
                return;
            }
            string result;
            try { result = await Task.Run(() => DumpStringTable(pvf)); }
            finally { lock (indexLock) { stringDumping = false; } }
            await WriteJsonAsync(ctx, 200, result);
            return;
        }
        if (ctx.Request.HttpMethod == "GET" && path == "/api/items")
        {
            // 浏览模式（2026-11-06）：空关键词也允许。空关键词 + 无分类 = 全部物品（分页）；
            // 空关键词 + 有分类 = 该分类（分页）；有关键词时保持原有搜索行为，分类在服务端过滤。
            string q = NormalizeItemQuery(ctx.Request.QueryString["q"] ?? "");
            string kind = (ctx.Request.QueryString["kind"] ?? "").Trim();
            int limit = 50;
            int.TryParse(ctx.Request.QueryString["limit"] ?? "50", out limit);
            if (limit < 1) limit = 50;
            if (limit > 200) limit = 200;
            int offset = 0;
            int.TryParse(ctx.Request.QueryString["offset"] ?? "0", out offset);
            if (offset < 0) offset = 0;
            var items = LoadItemIndex();
            if (items == null)
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"还没有物品索引：先在发放物品页点“生成物品索引”。\"}");
                return;
            }
            IEnumerable<ItemEntry> query = items;
            if (!string.IsNullOrWhiteSpace(kind))
                query = query.Where(it => string.Equals(it.Kind, kind, StringComparison.OrdinalIgnoreCase));
            bool isId = int.TryParse(q, out int qid);
            if (isId && ctx.Request.QueryString["exact"] == "1")
                query = query.Where(it => it.Id == qid).OrderBy(it => it.Kind is "skin" or "creature" ? 1 : 0);
            else if (!string.IsNullOrWhiteSpace(q))
                query = query.Where(it => (isId && it.Id == qid) || it.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            var matches = query.OrderBy(it => it.Id).ToList();
            var page = matches.Skip(offset).Take(limit).ToArray();
            var icons = ctx.Request.QueryString["icons"] == "1" ? ItemIcons(page) : null;
            var pageItems = page.Select((it,i) => new { id = it.Id, name = it.Name, kind = it.Kind, icon = icons?[i] }).ToArray();
            await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, total = matches.Count, offset, limit, items = pageItems }));
            return;
        }
        if (ctx.Request.HttpMethod == "GET" && path == "/api/quests")
        {
            string q = (ctx.Request.QueryString["q"] ?? "").Trim();
            int limit = 50;
            int.TryParse(ctx.Request.QueryString["limit"] ?? "50", out limit);
            if (limit < 1) limit = 50;
            if (limit > 200) limit = 200;
            var quests = LoadQuestIndex();
            if (quests == null)
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"还没有任务索引：先在发放物品页点“生成物品+任务索引”。\"}");
                return;
            }
            if (string.IsNullOrWhiteSpace(q))
            {
                await WriteJsonAsync(ctx, 200, "{\"success\":true,\"total\":0,\"quests\":[]}");
                return;
            }
            bool isId = int.TryParse(q, out int qid);
            var matches = quests
                .Where(it => (isId && it.Id == qid) || it.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(it => it.Id)
                .ToList();
            var pageQuests = matches.Take(limit).Select(it => new { id = it.Id, name = it.Name, type = it.Type, grade = it.Grade }).ToArray();
            await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, total = matches.Count, quests = pageQuests }));
            return;
        }
        if (ctx.Request.HttpMethod == "GET" && path == "/api/quest-name")
        {
            int qid = 0;
            int.TryParse(ctx.Request.QueryString["id"] ?? "0", out qid);
            var quests = LoadQuestIndex();
            var found = quests?.FirstOrDefault(it => it.Id == qid);
            if (found == null)
            {
                await WriteJsonAsync(ctx, 200, "{\"success\":true,\"found\":false}");
                return;
            }
            await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, found = true, id = found.Id, name = found.Name, type = found.Type }));
            return;
        }
        // ---- 一键完成全部主线/支线：先统计（2026-11-06 新增）----
        // 只计数，不改动。主线/支线界定与前端 questCategory() 一致。
        // 要调 GM 管道查该角色已完成列表，所以服务器必须在运行；角色在线也能统计，
        // 但执行时会失败，统计结果里会带 online 标记，前端据此提醒先下线。
        if (ctx.Request.HttpMethod == "GET" && path == "/api/quest-complete-all-count")
        {
            int characterId = 0;
            int.TryParse(ctx.Request.QueryString["characterId"] ?? "0", out characterId);
            string category = (ctx.Request.QueryString["category"] ?? "").Trim();
            string categoryLabel = category == "main" ? "主线" : category == "side" ? "支线" : "";
            if (characterId <= 0 || categoryLabel == "")
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"参数不对：先选角色，分类只能是主线或支线。\"}");
                return;
            }
            var quests = LoadQuestIndex();
            if (quests == null)
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"还没有任务索引：先在发放物品页点“生成物品+任务索引”。\"}");
                return;
            }
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在“数据源”里填 store.json 路径并保存。\"}");
                return;
            }
            var categoryIds = quests.Where(q => GmQuestCategory(q) == categoryLabel).Select(q => q.Id).Distinct().OrderBy(id => id).ToList();
            try
            {
                string reply = await CallPipeAsync(dbPath, "quests", JsonSerializer.Serialize(new { characterId }));
                using var doc = JsonDocument.Parse(reply);
                if (!GmReplyOk(doc.RootElement, out JsonElement data, out string gmError))
                {
                    await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = gmError }));
                    return;
                }
                var completedSet = new HashSet<int>(GmIntArray(data, "completed"));
                bool online = false;
                if (data.TryGetProperty("online", out var onEl) && onEl.ValueKind == JsonValueKind.True) online = true;
                int already = categoryIds.Count(id => completedSet.Contains(id));
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new
                {
                    success = true, category, categoryLabel, characterId, online,
                    total = categoryIds.Count, alreadyCompleted = already, toComplete = categoryIds.Count - already
                }));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = ex.Message }));
            }
            return;
        }
        // ---- 一键完成全部主线/支线：执行（2026-11-06 新增）----
        // 复用服务端已有的 quest-complete GM 操作（v3），按 100 个一批分批提交；
        // 只走 GM 管道，不直接写库。角色必须离线，在线时第一批就会被服务器拒绝。
        // 返回只给汇总与失败清单，不回逐条任务编号；中途失败可以再点一次，会跳过已完成的。
        if (ctx.Request.HttpMethod == "POST" && path == "/api/quests-complete-all")
        {
            string body = await ReadBodyAsync(ctx);
            int characterId = 0;
            string category = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                characterId = doc.RootElement.GetProperty("characterId").GetInt32();
                category = doc.RootElement.GetProperty("category").GetString() ?? "";
            }
            catch
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"请求格式不对。\"}");
                return;
            }
            string categoryLabel = category == "main" ? "主线" : category == "side" ? "支线" : "";
            if (characterId <= 0 || categoryLabel == "")
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"参数不对：先选角色，分类只能是主线或支线。\"}");
                return;
            }
            var quests = LoadQuestIndex();
            if (quests == null)
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"还没有任务索引：先在发放物品页点“生成物品+任务索引”。\"}");
                return;
            }
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在“数据源”里填 store.json 路径并保存。\"}");
                return;
            }
            var categoryIds = quests.Where(q => GmQuestCategory(q) == categoryLabel).Select(q => q.Id).Distinct().OrderBy(id => id).ToList();
            try
            {
                string questsReply = await CallPipeAsync(dbPath, "quests", JsonSerializer.Serialize(new { characterId }));
                using var questsDoc = JsonDocument.Parse(questsReply);
                if (!GmReplyOk(questsDoc.RootElement, out JsonElement questsData, out string questsError))
                {
                    await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = questsError }));
                    return;
                }
                var completedSet = new HashSet<int>(GmIntArray(questsData, "completed"));
                var toComplete = categoryIds.Where(id => !completedSet.Contains(id)).ToList();
                int alreadyCompleted = categoryIds.Count - toComplete.Count;
                int completed = 0;
                int failed = 0;
                int titlesDelivered = 0;
                bool growChanged = false;
                var errors = new List<string>();
                for (int i = 0; i < toComplete.Count; i += 100)
                {
                    var batch = toComplete.Skip(i).Take(100).ToList();
                    string payload = JsonSerializer.Serialize(new { characterId, questIds = batch });
                    string reply = await CallPipeAsync(dbPath, "quest-complete", payload);
                    using var doc = JsonDocument.Parse(reply);
                    if (!GmReplyOk(doc.RootElement, out JsonElement data, out string gmError))
                    {
                        failed += batch.Count;
                        errors.Add($"第 {i / 100 + 1} 批（{batch.Count} 个）失败：{gmError}");
                        break;
                    }
                    completed += GmIntArray(data, "completed").Count;
                    titlesDelivered += GmIntValue(data, "titlesDelivered");
                    if (GmBoolValue(data, "growChanged")) growChanged = true;
                }
                bool ok = errors.Count == 0;
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new
                {
                    success = ok,
                    error = ok ? "" : errors[0],
                    category, categoryLabel, characterId,
                    total = categoryIds.Count, alreadyCompleted, toComplete = toComplete.Count,
                    completed, failed, errors, titlesDelivered, growChanged,
                    note = "管理完成只标记完成、处理转职/觉醒和称号，不发任务奖励经验/金币/物品，也不授予副职业；完成后重新登录查看任务栏。"
                }));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = ex.Message }));
            }
            return;
        }
        // 任务分类，与 index.html 里 questCategory() 同款判定顺序（名字优先于等级）：
        // 名字带“觉醒”→觉醒；名字带副职业名→副职业；grade 是 epic→主线；
        // grade 非空非 epic→支线；其余→其他。一键完成只取主线/支线两类。
        string GmQuestCategory(QuestEntry q)
        {
            string name = q.Name ?? "";
            string grade = q.Grade ?? "";
            if (name.Contains("觉醒")) return "觉醒";
            if (name.Contains("分解师") || name.Contains("附魔师") || name.Contains("炼金术师") || name.Contains("控偶师") || name.Contains("副职业")) return "副职业";
            if (grade == "epic") return "主线";
            if (grade != "") return "支线";
            return "其他";
        }
        // 解析 GM 管道回复（FormalGmReply）：兼容 data/Data/result/Result 与 error/Error 两种大小写。
        bool GmReplyOk(JsonElement root, out JsonElement data, out string error)
        {
            data = default;
            error = "";
            bool ok = false;
            if (root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True) ok = true;
            else if (root.TryGetProperty("Success", out var s2) && s2.ValueKind == JsonValueKind.True) ok = true;
            if (!ok)
            {
                if (root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String) error = e.GetString() ?? "";
                else if (root.TryGetProperty("Error", out var e2) && e2.ValueKind == JsonValueKind.String) error = e2.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(error)) error = "GM 操作失败。";
                return false;
            }
            if (root.TryGetProperty("data", out var d)) data = d;
            else if (root.TryGetProperty("Data", out var d2)) data = d2;
            else if (root.TryGetProperty("result", out var d3)) data = d3;
            else if (root.TryGetProperty("Result", out var d4)) data = d4;
            return true;
        }
        List<int> GmIntArray(JsonElement data, string name)
        {
            var list = new List<int>();
            if (data.ValueKind != JsonValueKind.Object) return list;
            JsonElement arr;
            if (!data.TryGetProperty(name, out arr))
            {
                string alt = char.ToUpperInvariant(name[0]) + name.Substring(1);
                if (!data.TryGetProperty(alt, out arr)) return list;
            }
            if (arr.ValueKind != JsonValueKind.Array) return list;
            foreach (var el in arr.EnumerateArray())
                if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v)) list.Add(v);
            return list;
        }
        int GmIntValue(JsonElement data, string name)
        {
            if (data.ValueKind != JsonValueKind.Object) return 0;
            JsonElement v;
            if (!data.TryGetProperty(name, out v))
            {
                string alt = char.ToUpperInvariant(name[0]) + name.Substring(1);
                if (!data.TryGetProperty(alt, out v)) return 0;
            }
            return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
        }
        bool GmBoolValue(JsonElement data, string name)
        {
            if (data.ValueKind != JsonValueKind.Object) return false;
            JsonElement v;
            if (!data.TryGetProperty(name, out v))
            {
                string alt = char.ToUpperInvariant(name[0]) + name.Substring(1);
                if (!data.TryGetProperty(alt, out v)) return false;
            }
            return v.ValueKind == JsonValueKind.True;
        }
        // ---- 账号/角色选择器（2026-11-06 新增，只读 GET，不写库）----
        // 直接读 inventory.db，不走 GM 管道，所以服务器没启动时也能列账号/角色。
        // 只 SELECT，不 INSERT/UPDATE/DELETE；读不到就报 400，前端退回手动填 cid。
        // 账号/角色选择器：走 GM 管道拿 characters（FreshRoot 用 JSON 存档 store.json，
        // 不是旧服的 SQLite 库，直读 SQLite 在这里读不到东西）。
        if (ctx.Request.HttpMethod == "GET" && path == "/api/accounts")
        {
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在“数据源”里填 store.json 路径并保存。\"}");
                return;
            }
            try
            {
                string raw = await CallPipeAsync(dbPath, "characters", "{}");
                using var doc = JsonDocument.Parse(raw);
                if (!doc.RootElement.TryGetProperty("success", out var ok) || !ok.GetBoolean())
                {
                    string err = doc.RootElement.TryGetProperty("error", out var e) ? (e.GetString() ?? "GM 管道返回失败。") : "GM 管道返回失败。";
                    await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = err }));
                    return;
                }
                var seen = new HashSet<string>();
                var accounts = new List<object>();
                foreach (var c in doc.RootElement.GetProperty("data").EnumerateArray())
                {
                    string aid = c.TryGetProperty("accountId", out var a) ? (a.ValueKind == JsonValueKind.String ? (a.GetString() ?? "") : a.GetRawText()) : "";
                    if (string.IsNullOrEmpty(aid) || !seen.Add(aid)) continue;
                    accounts.Add(new { accountId = aid, mId = aid });
                }
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, accounts }));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "读账号失败：" + ex.Message }));
            }
            return;
        }
        if (ctx.Request.HttpMethod == "GET" && path == "/api/account-characters")
        {
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在“数据源”里填 store.json 路径并保存。\"}");
                return;
            }
            // FreshRoot 的账号是字符串（如 local），不是旧服的数字 id。
            string accountId = (ctx.Request.QueryString["accountId"] ?? "").Trim();
            if (string.IsNullOrWhiteSpace(accountId))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"accountId 不对。\"}");
                return;
            }
            try
            {
                string raw = await CallPipeAsync(dbPath, "characters", "{}");
                using var doc = JsonDocument.Parse(raw);
                if (!doc.RootElement.TryGetProperty("success", out var ok) || !ok.GetBoolean())
                {
                    string err = doc.RootElement.TryGetProperty("error", out var e) ? (e.GetString() ?? "GM 管道返回失败。") : "GM 管道返回失败。";
                    await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = err }));
                    return;
                }
                var characters = new List<object>();
                foreach (var c in doc.RootElement.GetProperty("data").EnumerateArray())
                {
                    string aid = c.TryGetProperty("accountId", out var a) ? (a.ValueKind == JsonValueKind.String ? (a.GetString() ?? "") : a.GetRawText()) : "";
                    if (aid != accountId) continue;
                    characters.Add(new
                    {
                        characterId = c.TryGetProperty("characterId", out var cid) ? cid.GetInt32() : 0,
                        accountId = aid,
                        name = c.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "",
                        level = c.TryGetProperty("level", out var lv) ? lv.GetInt32() : 0,
                        job = c.TryGetProperty("job", out var j) ? j.GetInt32() : 0,
                        growType = c.TryGetProperty("growType", out var g) ? g.GetInt32() : 0,
                        online = c.TryGetProperty("online", out var on) && on.GetBoolean()
                    });
                }
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, characters }));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "读角色表失败：" + ex.Message }));
            }
            return;
        }
        // ---- 副本入场次数：查看（2026-11-07 新增）----
        // 直读 inventory.db：dungeon_limit_config（已启用的本）LEFT JOIN dungeon_limit_records（该角色）。
        // 只读，不写库；角色在线也能看，重置才要求离线。
        if (ctx.Request.HttpMethod == "GET" && path == "/api/dungeon-limits")
        {
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在\u201c数据源\u201d里填 store.json 路径并保存。\"}");
                return;
            }
            int characterId = 0;
            if (!int.TryParse(ctx.Request.QueryString["characterId"] ?? "0", out characterId) || characterId <= 0)
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先选角色。\"}");
                return;
            }
            try
            {
                var rows = ReadDungeonLimitsFromDb(dbPath, characterId);
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, characterId, limits = rows }));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "读副本次数失败：" + ex.Message }));
            }
            return;
        }
        // ---- 副本入场次数：重置（2026-11-07 新增）----
        // 直接删 dungeon_limit_records 里该角色该本的行（快照里缺行即已用 0，等于次数回满）。
        // 角色必须离线：在先用 GM 管道查在线状态，在线就拒绝，避免服务端缓存把旧次数写回去。
        if (ctx.Request.HttpMethod == "POST" && path == "/api/dungeon-limit-reset")
        {
            string body = await ReadBodyAsync(ctx);
            int characterId = 0;
            int dgnId = 0;
            try
            {
                using var doc = JsonDocument.Parse(body);
                characterId = doc.RootElement.GetProperty("characterId").GetInt32();
                dgnId = doc.RootElement.GetProperty("dgnId").GetInt32();
            }
            catch
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"请求格式不对。\"}");
                return;
            }
            if (characterId <= 0 || dgnId <= 0)
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"参数不对。\"}");
                return;
            }
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在\u201c数据源\u201d里填 store.json 路径并保存。\"}");
                return;
            }
            try
            {
                string reply = await CallPipeAsync(dbPath, "quests", JsonSerializer.Serialize(new { characterId }));
                using var doc = JsonDocument.Parse(reply);
                if (GmReplyOk(doc.RootElement, out JsonElement data, out string gmError))
                {
                    if (data.TryGetProperty("online", out var onEl) && onEl.ValueKind == JsonValueKind.True)
                    {
                        await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "角色在线：先退到选角界面再重置，重置后重新登录生效。" }));
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "查在线状态失败：" + ex.Message }));
                return;
            }
            try
            {
                int deleted = ResetDungeonLimitInDb(dbPath, characterId, dgnId);
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, characterId, dgnId, deleted, message = deleted > 0 ? "已重置：该本次数回满，重新登录生效。" : "该角色该本本来就没有使用记录，次数已是满的。" }));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "重置失败：" + ex.Message }));
            }
            return;
        }
        // ---- 副本入场次数：发放（2026-11-07 新增）----
        // 给该角色该本加 extra_count（在上限之外多给几次），今天生效。
        // 角色必须离线；发放后重新登录生效。
        if (ctx.Request.HttpMethod == "POST" && path == "/api/dungeon-limit-grant")
        {
            string body = await ReadBodyAsync(ctx);
            int characterId = 0;
            int dgnId = 0;
            int count = 0;
            try
            {
                using var doc = JsonDocument.Parse(body);
                characterId = doc.RootElement.GetProperty("characterId").GetInt32();
                dgnId = doc.RootElement.GetProperty("dgnId").GetInt32();
                count = doc.RootElement.GetProperty("count").GetInt32();
            }
            catch
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"请求格式不对。\"}");
                return;
            }
            if (characterId <= 0 || dgnId <= 0 || count <= 0 || count > 99)
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"参数不对：次数填 1-99。\"}");
                return;
            }
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在\u201c数据源\u201d里填 store.json 路径并保存。\"}");
                return;
            }
            try
            {
                string reply = await CallPipeAsync(dbPath, "quests", JsonSerializer.Serialize(new { characterId }));
                using var doc = JsonDocument.Parse(reply);
                if (GmReplyOk(doc.RootElement, out JsonElement data, out string gmError))
                {
                    if (data.TryGetProperty("online", out var onEl) && onEl.ValueKind == JsonValueKind.True)
                    {
                        await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "角色在线：先退到选角界面再发放，发放后重新登录生效。" }));
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "查在线状态失败：" + ex.Message }));
                return;
            }
            try
            {
                int todayId = TodayIdUtcPlus2();
                int extra = GrantDungeonLimitInDb(dbPath, characterId, dgnId, count, todayId);
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, characterId, dgnId, granted = count, extra, message = "已发放 " + count + " 次（今天生效），重新登录后剩余次数会多出 " + count + " 次。" }));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "发放失败：" + ex.Message }));
            }
            return;
        }
        // ---- 账号密码：登录验证（登录器用，2026-11-09 新增）----
        // 登录器把账号（Mid）+ 密码发过来，这里验加盐密文。
        // 验过就记一笔 login_sessions（Mid + 来访 IP + 10 分钟有效），游戏服只放行刚验过的。
        // 密码绝不在游戏登录包里走，游戏包（op1554/op1/op8）本来就没有密码字段。
        if (ctx.Request.HttpMethod == "POST" && path == "/api/auth/login")
        {
            string body = await ReadBodyAsync(ctx);
            string mid = "";
            string password = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                mid = doc.RootElement.GetProperty("mid").GetString() ?? "";
                password = doc.RootElement.GetProperty("password").GetString() ?? "";
            }
            catch
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"请求格式不对。\"}");
                return;
            }
            if (string.IsNullOrWhiteSpace(mid) || string.IsNullOrEmpty(password))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"账号密码都要填。\"}");
                return;
            }
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在“数据源”里填 store.json 路径并保存。\"}");
                return;
            }
            string ip = ctx.Request.RemoteEndPoint?.Address?.ToString() ?? "";
            try
            {
                VerifyLoginInDb(dbPath, mid.Trim(), password, ip, 10);
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, mid = mid.Trim(), message = "验证通过，10 分钟内有效。" }));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 401, JsonSerializer.Serialize(new { success = false, error = ex.Message }));
            }
            return;
        }
        // ---- 账号密码：设密码（GM 网页用，2026-11-09 新增）----
        // 给一个 Mid 设密码，存的是 PBKDF2 加盐密文，不是明文。账号必须已存在。
        if (ctx.Request.HttpMethod == "POST" && path == "/api/auth/set-password")
        {
            string body = await ReadBodyAsync(ctx);
            string mid = "";
            string newPassword = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                mid = doc.RootElement.GetProperty("mid").GetString() ?? "";
                newPassword = doc.RootElement.GetProperty("newPassword").GetString() ?? "";
            }
            catch
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"请求格式不对。\"}");
                return;
            }
            if (string.IsNullOrWhiteSpace(mid) || string.IsNullOrEmpty(newPassword) || newPassword.Length < 4)
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"账号和新密码都要填，密码至少 4 位。\"}");
                return;
            }
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在“数据源”里填 store.json 路径并保存。\"}");
                return;
            }
            try
            {
                SetAccountPasswordInDb(dbPath, mid.Trim(), newPassword);
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, mid = mid.Trim(), message = "密码已设置（存的是加盐密文）。" }));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "设密码失败：" + ex.Message }));
            }
            return;
        }
        // ---- 任务：取消完成（2026-11-09 新增；2026-11-26 改走管道）----
        // 把一个已完成的任务改回未完成（删掉完成记录），可以重新接。
        // 走管道 quest-uncomplete 操作（不再直接写库），角色必须离线。
        // 只删该角色自己的完成记录，不加回已接列表（op21 可接表是固定的）。
        if (ctx.Request.HttpMethod == "POST" && path == "/api/quest-uncomplete")
        {
            string body = await ReadBodyAsync(ctx);
            int characterId = 0;
            int questId = 0;
            try
            {
                using var doc = JsonDocument.Parse(body);
                characterId = doc.RootElement.GetProperty("characterId").GetInt32();
                questId = doc.RootElement.GetProperty("questId").GetInt32();
            }
            catch
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"请求格式不对。\"}");
                return;
            }
            if (characterId <= 0 || questId <= 0 || questId > 65535)
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"参数不对：角色编号和任务编号（1-65535）都要填。\"}");
                return;
            }
            string dbPath = ReadDbPath();
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"先在“数据源”里填 store.json 路径并保存。\"}");
                return;
            }
            try
            {
                string reply = await CallPipeAsync(dbPath, "quests", JsonSerializer.Serialize(new { characterId }));
                using var doc = JsonDocument.Parse(reply);
                if (GmReplyOk(doc.RootElement, out JsonElement data, out string gmError))
                {
                    if (data.TryGetProperty("online", out var onEl) && onEl.ValueKind == JsonValueKind.True)
                    {
                        await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "角色在线：先退到选角界面再取消，取消后重新登录生效。" }));
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "查在线状态失败：" + ex.Message }));
                return;
            }
            try
            {
                string reply = await CallPipeAsync(dbPath, "quest-uncomplete", JsonSerializer.Serialize(new { characterId, questId }));
                using var doc = JsonDocument.Parse(reply);
                if (!GmReplyOk(doc.RootElement, out JsonElement data, out string gmError))
                {
                    await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "取消失败：" + gmError }));
                    return;
                }
                int deleted = data.TryGetProperty("deleted", out var delEl) && delEl.ValueKind == JsonValueKind.Number ? delEl.GetInt32() : 0;
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new { success = true, characterId, questId, deleted, message = deleted > 0 ? "已取消完成：该任务可以重新接了，重新登录生效。" : "该任务本来就没有完成记录，不用取消。" }));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = "取消失败：" + ex.Message }));
            }
            return;
        }
        if (ctx.Request.HttpMethod == "GET" && path == "/api/growth-mode/status")
        {
            var status = await Task.Run(() => GetGrowthModeStatus());
            await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(status));
            return;
        }
        if (ctx.Request.HttpMethod == "POST" && path == "/api/growth-mode/switch")
        {
            string body = await ReadBodyAsync(ctx);
            string mode = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                mode = doc.RootElement.GetProperty("mode").GetString() ?? "";
            }
            catch
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"请求格式不对。\"}");
                return;
            }
            if (mode != "blade" && mode != "speed")
            {
                await WriteJsonAsync(ctx, 400, "{\"success\":false,\"error\":\"模式只能是 blade（刃影之歌）或 speed（加速成长）。\"}");
                return;
            }
            try
            {
                var result = await Task.Run(() => SwitchGrowthMode(mode));
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(result));
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(ctx, 400, JsonSerializer.Serialize(new { success = false, error = ex.Message }));
            }
            return;
        }
        await WriteTextAsync(ctx, 404, "text/plain; charset=utf-8", "没有这个地址。");
    }
    catch (Exception ex)
    {
        try { await WriteTextAsync(ctx, 500, "text/plain; charset=utf-8", "服务器出错: " + ex.Message); } catch { }
    }
}


// ---- 网页版新增：文件夹浏览、PVF 物品索引（v2，2026-11-03）----
// 秘钥说明：PVF 解密用的 rsaPem/masterKey 只从服务器 Data 目录下的
// Client100Profile.json 里临时读出来，传给 PvfArchive.OpenWithKeyProfile，
// 绝不写进任何文件、日志和 API 回复；sk.dat 必须是 PVF 旁边的那个文件。
// 物品索引只存编号、名字、种类（装备/材料/宠物/皮肤），不存任何秘钥。

string ReadWebConfigPvf()
{
    string cfg = Path.Combine(AppContext.BaseDirectory, "gm-web-config.json");
    if (!File.Exists(cfg)) return "";
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
        if (doc.RootElement.TryGetProperty("pvfPath", out var p)) return p.GetString() ?? "";
    }
    catch { }
    return "";
}

string DerivePvfPath(string dbPath)
{
    if (string.IsNullOrWhiteSpace(dbPath)) return "";
    try
    {
        string dataDir = Path.GetDirectoryName(Path.GetFullPath(dbPath)) ?? "";
        return Path.Combine(dataDir, "Pvf", "Script.pvf");
    }
    catch { return ""; }
}

string BrowseJson(string browsePath)
{
    if (string.IsNullOrWhiteSpace(browsePath))
    {
        var drives = DriveInfo.GetDrives().Where(d => d.IsReady)
            .Select(d => d.RootDirectory.FullName).ToArray();
        return JsonSerializer.Serialize(new { current = "", parent = (string?)null, directories = drives, files = Array.Empty<string>() });
    }
    if (!Directory.Exists(browsePath))
    {
        return JsonSerializer.Serialize(new { error = "文件夹不存在：" + browsePath });
    }
    string full = Path.GetFullPath(browsePath);
    string? parent = Directory.GetParent(full)?.FullName;
    var dirs = Directory.GetDirectories(full).Select(p => Path.GetFileName(p)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
    var files = Directory.GetFiles(full)
        .Where(f => f.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
            || f.EndsWith(".pvf", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileName(f), "sk.dat", StringComparison.OrdinalIgnoreCase)
            || f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        .Select(p => Path.GetFileName(p)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
    return JsonSerializer.Serialize(new { current = full, parent = parent, directories = dirs, files = files });
}

string ItemIndexStatusJson()
{
    string idx = Path.Combine(AppContext.BaseDirectory, "items.json");
    bool exists = File.Exists(idx);
    int count = 0;
    int itemSkipped = 0;
    int itemTotal = 0;
    string pvf = "";
    string generated = "";
    if (exists)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(idx));
            if (doc.RootElement.TryGetProperty("count", out var c)) count = c.GetInt32();
            if (doc.RootElement.TryGetProperty("skipped", out var sk)) itemSkipped = sk.GetInt32();
            if (doc.RootElement.TryGetProperty("total", out var tot)) itemTotal = tot.GetInt32();
            if (doc.RootElement.TryGetProperty("pvfPath", out var p)) pvf = p.GetString() ?? "";
            if (doc.RootElement.TryGetProperty("generatedAtUtc", out var g)) generated = g.GetString() ?? "";
        }
        catch { }
    }
    string qidx = Path.Combine(AppContext.BaseDirectory, "quests.json");
    bool qexists = File.Exists(qidx);
    int qcount = 0;
    int questSkipped = 0;
    int questTotal = 0;
    if (qexists)
    {
        try
        {
            using var qdoc = JsonDocument.Parse(File.ReadAllText(qidx));
            if (qdoc.RootElement.TryGetProperty("count", out var qc)) qcount = qc.GetInt32();
            if (qdoc.RootElement.TryGetProperty("skipped", out var qsk)) questSkipped = qsk.GetInt32();
            if (qdoc.RootElement.TryGetProperty("total", out var qtot)) questTotal = qtot.GetInt32();
        }
        catch { }
    }
    // 字符串表比索引新：说明用户在建完索引后又导过字符串表，索引里的中文名可能是旧的
    // （建索引时按当时的 strings.json 解析了一次，之后不再解析）。只提示，不自动重建。
    string sidx = Path.Combine(AppContext.BaseDirectory, "strings.json");
    bool stringsNewerThanIndex = exists && File.Exists(sidx) && File.GetLastWriteTimeUtc(sidx) > File.GetLastWriteTimeUtc(idx);
    lock (indexLock)
    {
        return JsonSerializer.Serialize(new
        {
            exists = exists,
            building = indexBuilding,
            processed = indexProcessed,
            total = indexTotal,
            count = count,
            itemSkipped = itemSkipped,
            itemTotal = itemTotal,
            questExists = qexists,
            questCount = qcount,
            questSkipped = questSkipped,
            questTotal = questTotal,
            error = indexError ?? "",
            pvfPath = pvf,
            generatedAtUtc = generated,
            stringsNewerThanIndex = stringsNewerThanIndex
        });
    }
}

// 搜索框容错：接受 "itemId=3051" / "itemid:3051" / "id 3051" / 纯数字 / 中文名。
// 只在前缀后紧跟 = : 空格或数字时才剥离，避免把名字里以 id 开头的词（如 idea）误剥。
string NormalizeItemQuery(string raw)
{
    string t = (raw ?? "").Trim();
    if (t.Length == 0) return t;
    string lower = t.ToLowerInvariant();
    int prefixLen = 0;
    if (lower.StartsWith("itemid")) prefixLen = 6;
    else if (lower.StartsWith("id")) prefixLen = 2;
    if (prefixLen > 0 && t.Length > prefixLen)
    {
        char next = t[prefixLen];
        if (next == '=' || next == ':' || char.IsWhiteSpace(next) || char.IsDigit(next))
        {
            string rest = t.Substring(prefixLen).TrimStart('=', ':', ' ', '\t');
            if (rest.Length > 0) return rest;
        }
    }
    return t;
}

// Read only the requested page from the manager's existing AIC1 cache.
// A missing or stale thumbnail must never prevent manual delivery by ID.
static string?[] ItemIcons(ItemEntry[] items)
{
    var result = new string?[items.Length];
    if (items.Length == 0) return result;
    var path = Path.GetFullPath("../../../../ServerManager/WindowsApp/item-icons.bin", AppContext.BaseDirectory);
    try
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new BinaryReader(file);
        const int header = 16, entry = 20;
        if (reader.ReadInt32() != 0x31434941) return result;
        int count = reader.ReadInt32();
        long index = reader.ReadInt64();
        if (count is <= 0 or > 2000000 || index < header || index != file.Length - (long)count * entry) return result;
        int remaining = 4 * 1024 * 1024;
        for (int i = 0; i < items.Length; i++)
        {
            long family = items[i].Kind switch { "equipment" => 1, "creature" => 2, "skin" => 3, _ => 0 };
            long key = (family << 32) | (uint)items[i].Id;
            int low = 0, high = count - 1;
            while (low <= high)
            {
                int mid = (low + high) / 2;
                file.Position = index + mid * entry;
                long found = reader.ReadInt64();
                if (found < key) { low = mid + 1; continue; }
                if (found > key) { high = mid - 1; continue; }
                long offset = reader.ReadInt64();
                int size = reader.ReadInt32();
                if (size is < 24 or > 1048576 || size > remaining || offset < header || offset > index - size) break;
                file.Position = offset;
                var png = new byte[size];
                file.ReadExactly(png);
                remaining -= size;
                if (BinaryPrimitives.ReadUInt64BigEndian(png) == 0x89504e470d0a1a0aUL &&
                    BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)) is > 0 and <= 1024 &&
                    BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20)) is > 0 and <= 1024)
                    result[i] = Convert.ToBase64String(png);
                break;
            }
        }
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    return result;
}

List<ItemEntry>? LoadItemIndex()
{
    string idx = Path.Combine(AppContext.BaseDirectory, "items.json");
    if (!File.Exists(idx)) return null;
    DateTime mtime = File.GetLastWriteTimeUtc(idx);
    if (cachedItems != null && cachedItemsTime == mtime) return cachedItems;
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(idx));
        var list = new List<ItemEntry>();
        foreach (var it in doc.RootElement.GetProperty("items").EnumerateArray())
        {
            list.Add(new ItemEntry
            {
                Id = it.GetProperty("id").GetInt32(),
                Name = it.GetProperty("name").GetString() ?? "",
                Kind = it.TryGetProperty("kind", out var k) ? (k.GetString() ?? "") : ""
            });
        }
        cachedItems = list;
        cachedItemsTime = mtime;
        return list;
    }
    catch { return null; }
}

Dictionary<string, string> LoadStringMap()
{
    string idx = Path.Combine(AppContext.BaseDirectory, "strings.json");
    if (!File.Exists(idx)) return new Dictionary<string, string>(StringComparer.Ordinal);
    DateTime mtime = File.GetLastWriteTimeUtc(idx);
    if (cachedStrings != null && cachedStringsTime == mtime) return cachedStrings;
    try
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(File.ReadAllText(idx));
        if (doc.RootElement.TryGetProperty("strings", out var strs) && strs.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in strs.EnumerateObject())
            {
                if (!string.IsNullOrWhiteSpace(prop.Value.GetString()))
                    map[prop.Name] = prop.Value.GetString()!;
            }
        }
        cachedStrings = map;
        cachedStringsTime = mtime;
        return map;
    }
    catch { return new Dictionary<string, string>(StringComparer.Ordinal); }
}

string ResolveStringRef(string name)
{
    if (string.IsNullOrWhiteSpace(name)) return name;
    string t = name.Trim();
    if (!t.StartsWith("<", StringComparison.Ordinal) || !t.EndsWith(">", StringComparison.Ordinal)) return name;
    int sep = t.IndexOf("::", StringComparison.Ordinal);
    if (sep < 0) return name;
    string key = t.Substring(sep + 2, t.Length - sep - 3).Trim();
    if (string.IsNullOrWhiteSpace(key)) return name;
    var map = LoadStringMap();
    if (map.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)) return value.Trim();
    return name;
}

string DumpStringTable(string pvfPath)
{
    try
    {
        string pvfDir = Path.GetDirectoryName(Path.GetFullPath(pvfPath)) ?? "";
        string skPath = Path.Combine(pvfDir, "sk.dat");
        string profilePath = "";
        string? dataDir = Directory.GetParent(pvfDir)?.FullName;
        if (!string.IsNullOrWhiteSpace(dataDir))
        {
            string candidate = Path.Combine(dataDir, "Client100Profile.json");
            if (File.Exists(candidate)) profilePath = candidate;
        }
        if (string.IsNullOrWhiteSpace(profilePath))
        {
            string db = ReadDbPath();
            if (!string.IsNullOrWhiteSpace(db))
            {
                string candidate = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(db)) ?? "", "Client100Profile.json");
                if (File.Exists(candidate)) profilePath = candidate;
            }
        }
        if (!File.Exists(skPath)) throw new FileNotFoundException("PVF 旁边找不到 sk.dat。", skPath);
        if (string.IsNullOrWhiteSpace(profilePath) || !File.Exists(profilePath))
            throw new FileNotFoundException("找不到 Client100Profile.json（应在服务器 Data 目录下），PVF 打不开。", profilePath);
        string rsaPem;
        string masterKey;
        using (var doc = JsonDocument.Parse(File.ReadAllText(profilePath)))
        {
            rsaPem = doc.RootElement.GetProperty("rsaPem").GetString() ?? "";
            masterKey = doc.RootElement.GetProperty("masterKey").GetString() ?? "";
        }
        if (string.IsNullOrWhiteSpace(rsaPem) || string.IsNullOrWhiteSpace(masterKey))
            throw new InvalidDataException("Client100Profile.json 里没有 rsaPem 或 masterKey。");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var fileCounts = new List<object>();
        int duplicateKeys = 0;
        using (var archive = PvfArchive.OpenWithKeyProfile(pvfPath, rsaPem.Trim(), masterKey.Trim(), skPath))
        {
            // PVF 文件表里 Path 存的是目录（如 string），文件名（如 etc.chn.str）存在 Name 里；
            // 所以必须按 Name 筛选，再用“目录 + 文件名”拼完整路径去读。之前按 Path 筛选永远匹配不到，这就是导出 0 条的原因。
            var strFiles = archive.Files
                .Where(f => (f.Name ?? "").EndsWith(".chn.str", StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var f in strFiles)
            {
                string fullPath = string.IsNullOrEmpty(f.Path) ? (f.Name ?? "") : (f.Path + "/" + (f.Name ?? ""));
                string content = "";
                try { content = archive.GetFileContent(fullPath); } catch { content = ""; }
                if (string.IsNullOrWhiteSpace(content))
                {
                    try { content = archive.GetFileContent(fullPath.Replace('/', '\\')); } catch { content = ""; }
                }
                if (string.IsNullOrWhiteSpace(content)) continue;
                int fileCount = 0;
                foreach (string rawLine in content.Split('\n'))
                {
                    string line = rawLine.Trim('\r', '\0', ' ', '\t');
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    int gt = line.IndexOf('>');
                    if (gt <= 0) continue;
                    string key = line.Substring(0, gt).Trim();
                    string value = line.Substring(gt + 1).Trim();
                    if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value)) continue;
                    if (map.TryGetValue(key, out string? oldValue))
                    {
                        if (!string.Equals(oldValue, value, StringComparison.Ordinal)) duplicateKeys++;
                        continue;
                    }
                    map[key] = value;
                    fileCount++;
                }
                if (fileCount > 0) fileCounts.Add(new { path = fullPath, count = fileCount });
            }
        }
        string tmp = Path.Combine(AppContext.BaseDirectory, "strings.json.tmp");
        string final = Path.Combine(AppContext.BaseDirectory, "strings.json");
        var payload = new
        {
            pvfPath = Path.GetFullPath(pvfPath),
            generatedAtUtc = DateTime.UtcNow.ToString("o"),
            count = map.Count,
            files = fileCounts,
            duplicateKeys = duplicateKeys,
            sampleName2600474 = map.TryGetValue("name_2600474", out string? s1) ? s1 : "",
            sampleChnName1 = map.TryGetValue("chn_name_1", out string? s2) ? s2 : "",
            strings = map
        };
        File.WriteAllText(tmp, JsonSerializer.Serialize(payload));
        File.Move(tmp, final, true);
        lock (indexLock) { cachedStrings = null; }
        return JsonSerializer.Serialize(new
        {
            success = true,
            count = map.Count,
            files = fileCounts,
            duplicateKeys = duplicateKeys,
            sampleName2600474 = payload.sampleName2600474,
            sampleChnName1 = payload.sampleChnName1
        });
    }
    catch (Exception ex)
    {
        return JsonSerializer.Serialize(new { success = false, error = ex.Message });
    }
}

List<QuestEntry>? LoadQuestIndex()
{
    string idx = Path.Combine(AppContext.BaseDirectory, "quests.json");
    if (!File.Exists(idx)) return null;
    DateTime mtime = File.GetLastWriteTimeUtc(idx);
    if (cachedQuests != null && cachedQuestsTime == mtime) return cachedQuests;
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(idx));
        var list = new List<QuestEntry>();
        foreach (var it in doc.RootElement.GetProperty("quests").EnumerateArray())
        {
            list.Add(new QuestEntry
            {
                Id = it.GetProperty("id").GetInt32(),
                Name = it.GetProperty("name").GetString() ?? "",
                Type = it.TryGetProperty("type", out var t) ? (t.GetString() ?? "") : "",
                Grade = it.TryGetProperty("grade", out var g) ? (g.GetString() ?? "") : ""
            });
        }
        cachedQuests = list;
        cachedQuestsTime = mtime;
        return list;
    }
    catch { return null; }
}

void BuildItemIndex(string pvfPath)
{
    try
    {
        string pvfDir = Path.GetDirectoryName(Path.GetFullPath(pvfPath)) ?? "";
        string skPath = Path.Combine(pvfDir, "sk.dat");
        string profilePath = "";
        string? dataDir = Directory.GetParent(pvfDir)?.FullName;
        if (!string.IsNullOrWhiteSpace(dataDir))
        {
            string candidate = Path.Combine(dataDir, "Client100Profile.json");
            if (File.Exists(candidate)) profilePath = candidate;
        }
        if (string.IsNullOrWhiteSpace(profilePath))
        {
            string db = ReadDbPath();
            if (!string.IsNullOrWhiteSpace(db))
            {
                string candidate = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(db)) ?? "", "Client100Profile.json");
                if (File.Exists(candidate)) profilePath = candidate;
            }
        }
        if (string.IsNullOrWhiteSpace(profilePath) || !File.Exists(profilePath))
        {
            LocalPvfIndex.Build(pvfPath, (done,total) => {
                lock(indexLock){indexProcessed=done; indexTotal=total;}
            });
            lock(indexLock){cachedItems=null; cachedQuests=null;}
            return;
        }
        if (!File.Exists(skPath)) throw new FileNotFoundException("PVF 旁边找不到 sk.dat。", skPath);
        string rsaPem;
        string masterKey;
        using (var doc = JsonDocument.Parse(File.ReadAllText(profilePath)))
        {
            rsaPem = doc.RootElement.GetProperty("rsaPem").GetString() ?? "";
            masterKey = doc.RootElement.GetProperty("masterKey").GetString() ?? "";
        }
        if (string.IsNullOrWhiteSpace(rsaPem) || string.IsNullOrWhiteSpace(masterKey))
            throw new InvalidDataException("Client100Profile.json 里没有 rsaPem 或 masterKey。");
        // 顺序坑根治：名字引用（<13::name_3051> 这类）只在生成索引时靠 strings.json 解析一次。
        // 若 strings.json 还没导出就建索引，中文名全是未解析的原始串，搜中文名永远搜不到。
        // 宁可在这里直接报错，也不要静默生成一个“名字是坏的”索引。
        // 不做加载时自动重建：GET 里跑几分钟的后台重建不合适；下面状态接口会提示字符串表比索引新。
        string stringsPath = Path.Combine(AppContext.BaseDirectory, "strings.json");
        if (!File.Exists(stringsPath))
            throw new InvalidDataException("还没有字符串表：先点“导出字符串表”，再点“生成物品+任务索引”，否则物品的中文名解析不出来。");
        var entries = new List<(int Id, string Path, string Kind)>();
        using (var archive = PvfArchive.OpenWithKeyProfile(pvfPath, rsaPem.Trim(), masterKey.Trim(), skPath))
        {
            foreach (var lst in new[] { ("list/equipment.lst", "equipment"), ("list/stackable.lst", "stackable") })
            {
                var tokens = archive.ReadScriptTokens(lst.Item1);
                if (tokens.Count % 2 != 0) throw new InvalidDataException("物品目录文件格式不对：" + lst.Item1);
                for (int i = 0; i + 1 < tokens.Count; i += 2)
                {
                    if (tokens[i].Type != 0 || tokens[i + 1].Type != 6) continue;
                    string p = (tokens[i + 1].StringValue ?? "").Replace('\\', '/').ToLowerInvariant();
                    entries.Add((tokens[i].Value, p, lst.Item2));
                }
            }
            // 宠物/生物、皮肤：同样是“编号 → 文件路径”的目录，和上面两类一样读。
            // 宠物目录优先 list/creature.lst，没有再用 creature/creature.lst（和服务端取法一致）。
            // 这两个目录缺了只跳过这一类，不让整个索引生成失败。
            string creatureLst = archive.FindFileIndex("list/creature.lst") >= 0 ? "list/creature.lst" : "creature/creature.lst";
            foreach (var lst in new[] { (creatureLst, "creature"), ("list/skin.lst", "skin") })
            {
                if (archive.FindFileIndex(lst.Item1) < 0) continue;
                var tokens = archive.ReadScriptTokens(lst.Item1);
                if (tokens.Count % 2 != 0) throw new InvalidDataException("物品目录文件格式不对：" + lst.Item1);
                for (int i = 0; i + 1 < tokens.Count; i += 2)
                {
                    if (tokens[i].Type != 0 || tokens[i + 1].Type != 6) continue;
                    string p = (tokens[i + 1].StringValue ?? "").Replace('\\', '/').ToLowerInvariant();
                    entries.Add((tokens[i].Value, p, lst.Item2));
                }
            }
            lock (indexLock) { indexTotal = entries.Count; indexProcessed = 0; }
            var items = new List<ItemEntry>();
            int skipped = 0;
            int entryTotal = entries.Count;
            foreach (var e in entries)
            {
                string name = "";
                // 关键修法：GetFileContent 在只读模式下，碰到 0/2/3/5/6/7 以外
                // 的令牌类型会直接抛异常（“cannot be projected as legacy text”）。
                // 以前这个异常直接跳到外层 catch，令牌扫描和原文正则兜底根本
                // 没机会跑，所以 292895 项里只成了 708 项。改成每一步各自
                // try/catch，一步失败不影响下一步。
                string content = "";
                try { content = archive.GetFileContent(e.Path); } catch { content = ""; }
                if (!string.IsNullOrWhiteSpace(content))
                {
                    try { name = EquipmentFile.Parse(content).Name ?? ""; } catch { name = ""; }
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        try { name = StackableItemFile.Parse(content).Name ?? ""; } catch { }
                    }
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        // 宠物/生物文件：CreatureFile.Parse 读 [name]；皮肤没有专用解析器，
                        // 走下面已有的令牌扫描 / 正则兜底（同样找 [name]）。
                        try { name = CreatureFile.Parse(content).Name ?? ""; } catch { }
                    }
                }
                if (string.IsNullOrWhiteSpace(name))
                {
                    try
                    {
                        var toks = archive.ReadScriptTokens(e.Path);
                        for (int i = 0; i + 1 < toks.Count; i++)
                        {
                            string sv = (toks[i].StringValue ?? "").Trim().Trim('`', '[', ']');
                            if (string.Equals(sv, "name", StringComparison.OrdinalIgnoreCase))
                            {
                                name = (toks[i + 1].StringValue ?? "").Trim().Trim('`');
                                break;
                            }
                        }
                    }
                    catch { }
                }
                if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(content))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(content, @"\[name\]\s*`([^`]+)`", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (!m.Success)
                        m = System.Text.RegularExpressions.Regex.Match(content, @"\bname\s+`([^`]+)`", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success) name = m.Groups[1].Value;
                }
                name = (name ?? "").Trim().Trim('`');
                name = ResolveStringRef(name);
                if (string.IsNullOrWhiteSpace(name)) { skipped++; continue; }
                items.Add(new ItemEntry { Id = e.Id, Name = name, Kind = e.Kind == "stackable" ? LocalPvfIndex.Kind(content) : e.Kind });
                lock (indexLock) { indexProcessed++; }
            }
            items = items.OrderBy(it => it.Id).ToList();
            string tmp = Path.Combine(AppContext.BaseDirectory, "items.json.tmp");
            string final = Path.Combine(AppContext.BaseDirectory, "items.json");
            var payload = new
            {
                pvfPath = Path.GetFullPath(pvfPath),
                generatedAtUtc = DateTime.UtcNow.ToString("o"),
                count = items.Count,
                skipped = skipped,
                total = entryTotal,
                items = items.Select(it => new { id = it.Id, name = it.Name, kind = it.Kind }).ToArray()
            };
            File.WriteAllText(tmp, JsonSerializer.Serialize(payload));
            File.Move(tmp, final, true);
            lock (indexLock) { cachedItems = null; }
            // 任务索引：同一份 PVF，list/quest.lst -> 每个任务文件 -> QuestFile.Name/Type/Grade。
            // 主线、支线不分开建表：同一个操作能完成任意编号的任务，类型字段原样
            // 从 PVF 里读出来，网页上按类型显示，不由我猜主线/支线。
            string questLst = archive.GetFileContent("list/quest.lst");
            var questEntries = LstFile.Parse(questLst).Entries;
            if (questEntries.Count == 0)
            {
                // LstFile 是按 “编号 `路径`” 的行格式解析的；如果这个 PVF 的
                // quest.lst 不是这个格式，就按装备/材料目录那种（编号，路径）
                // 令牌对再试一次，两种格式都覆盖，不直接给 0 个任务。
                var qtoks = archive.ReadScriptTokens("list/quest.lst");
                for (int i = 0; i + 1 < qtoks.Count; i += 2)
                {
                    if (qtoks[i].Type != 0 || qtoks[i + 1].Type != 6) continue;
                    string qp = (qtoks[i + 1].StringValue ?? "").Replace('\\', '/');
                    questEntries.Add(new LstEntry { Id = qtoks[i].Value, FilePath = qp });
                }
            }
            int questTotal = questEntries.Count;
            lock (indexLock) { indexTotal += questEntries.Count; }
            var quests = new List<QuestEntry>();
            int qskipped = 0;
            foreach (var qe in questEntries)
            {
                string qname = "";
                string qtype = "";
                string qgrade = "";
                string content = "";
                try { content = archive.GetFileContent(qe.FilePath); } catch { content = ""; }
                if (!string.IsNullOrWhiteSpace(content))
                {
                    try
                    {
                        var parsed = QuestFile.Parse(content);
                        qname = (parsed.Name ?? "").Trim().Trim('`');
                        qtype = (parsed.Type ?? "").Trim().Trim('`');
                        qgrade = (parsed.Grade ?? "").Trim().Trim('`');
                    }
                    catch { }
                }
                if (string.IsNullOrWhiteSpace(qname))
                {
                    try
                    {
                        var toks = archive.ReadScriptTokens(qe.FilePath);
                        for (int i = 0; i + 1 < toks.Count; i++)
                        {
                            string sv = (toks[i].StringValue ?? "").Trim().Trim('`', '[', ']');
                            if (string.Equals(sv, "name", StringComparison.OrdinalIgnoreCase))
                            {
                                qname = (toks[i + 1].StringValue ?? "").Trim().Trim('`');
                                break;
                            }
                        }
                    }
                    catch { }
                }
                if (string.IsNullOrWhiteSpace(qname) && !string.IsNullOrWhiteSpace(content))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(content, @"\[name\]\s*`([^`]+)`", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (!m.Success)
                        m = System.Text.RegularExpressions.Regex.Match(content, @"\bname\s+`([^`]+)`", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success) qname = m.Groups[1].Value;
                }
                if (string.IsNullOrWhiteSpace(qname)) { qskipped++; continue; }
                qname = ResolveStringRef(qname);
                if (string.IsNullOrWhiteSpace(qname)) { qskipped++; continue; }
                quests.Add(new QuestEntry { Id = qe.Id, Name = qname, Type = qtype, Grade = qgrade });
                lock (indexLock) { indexProcessed++; }
            }
            quests = quests.OrderBy(it => it.Id).ToList();
            string qtmp = Path.Combine(AppContext.BaseDirectory, "quests.json.tmp");
            string qfinal = Path.Combine(AppContext.BaseDirectory, "quests.json");
            var qpayload = new
            {
                pvfPath = Path.GetFullPath(pvfPath),
                generatedAtUtc = DateTime.UtcNow.ToString("o"),
                count = quests.Count,
                skipped = qskipped,
                total = questTotal,
                quests = quests.Select(it => new { id = it.Id, name = it.Name, type = it.Type, grade = it.Grade }).ToArray()
            };
            File.WriteAllText(qtmp, JsonSerializer.Serialize(qpayload));
            File.Move(qtmp, qfinal, true);
            lock (indexLock) { cachedQuests = null; }
        }
    }
    catch (Exception ex)
    {
        lock (indexLock) { indexError = ex.Message; }
    }
    finally
    {
        lock (indexLock) { indexBuilding = false; }
    }
}

string ReadDbPath()
{
    string cfg = Path.Combine(AppContext.BaseDirectory, ConfigFile);
    if (!File.Exists(cfg)) return "";
    return File.ReadAllText(cfg).Trim();
}

// ---- 账号/角色选择器用的直读（2026-11-06 新增，只 SELECT，不写库）----
// 表结构以服务端为准：accounts(account_id, m_id)，characters(character_id,
// account_id, slot_index, name, level, job, grow_type, delete_flag)。
// name 列存的是字节（客户端 GBK 编码，服务端 ClientTextEncoding.GetString 同款
// 解法：GBK 解码 + 去尾部 \0；CodePages 在 net10.0 自带，不用另加包）。
// 连接用默认模式（不用 Mode=ReadOnly）：服务器在跑、WAL 没 checkpoint 时，
// 只读模式可能打不开 -wal，只 SELECT 的默认连接能读。
List<object> ReadAccountsFromDb(string dbPath)
{
    var list = new List<object>();
    using var conn = new SqliteConnection("Data Source=" + dbPath);
    conn.Open();
    using var cmd = conn.CreateCommand();
    cmd.CommandText = "SELECT account_id, m_id FROM accounts ORDER BY account_id";
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
        list.Add(new { accountId = reader.GetInt32(0), mId = reader.IsDBNull(1) ? "" : reader.GetString(1) });
    }
    return list;
}

// ---- 副本入场次数（2026-11-07 新增）----
// 5428 是魔界大战；其余本按编号显示，名字以后按需再补。
string DungeonLimitName(int dgnId)
{
    if (dgnId == 5428) return "魔界大战";
    return "副本" + dgnId;
}

List<object> ReadDungeonLimitsFromDb(string dbPath, int characterId)
{
    var list = new List<object>();
    using var conn = new SqliteConnection("Data Source=" + dbPath);
    conn.Open();
    int accountId = 0;
    using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT account_id FROM characters WHERE character_id=@cid AND delete_flag=0";
        cmd.Parameters.AddWithValue("@cid", characterId);
        object? v = cmd.ExecuteScalar();
        if (v == null || v == DBNull.Value) throw new Exception("找不到这个角色。");
        accountId = Convert.ToInt32(v);
    }
    using var cmd2 = conn.CreateCommand();
    cmd2.CommandText = "SELECT c.dgn_id, c.limit_count, COALESCE(r.used_count, 0), COALESCE(r.extra_count, 0) FROM dungeon_limit_config c LEFT JOIN dungeon_limit_records r ON r.dgn_id = c.dgn_id AND r.character_id = @cid AND r.account_id = @aid WHERE c.enabled = 1 ORDER BY c.sort_order, c.dgn_id";
    cmd2.Parameters.AddWithValue("@cid", characterId);
    cmd2.Parameters.AddWithValue("@aid", accountId);
    using var reader = cmd2.ExecuteReader();
    while (reader.Read())
    {
        int dgnId = reader.GetInt32(0);
        int limit = reader.GetInt32(1);
        int used = reader.GetInt32(2);
        int extra = reader.GetInt32(3);
        int remaining = Math.Max(0, limit + extra - used);
        list.Add(new { dgnId, name = DungeonLimitName(dgnId), limit, used, extra, remaining });
    }
    return list;
}

// 当天 day_id：服务端 DailyResetService.TodayId 的算法（UTC+2 的 YYYYMMDD）。
int TodayIdUtcPlus2()
{
    DateTime dt = DateTime.UtcNow.AddHours(2.0);
    return dt.Year * 10000 + dt.Month * 100 + dt.Day;
}

// 发放次数：extra_count 累加。行是今天的就直接累加；行是过期那天的，先按今天清零再加；没行就新建。
// ---- 账号密码（登录器验证用，2026-11-09 新增）----
// 密码存在 accounts.password_hash，格式 iterations:salt:hash（base64），PBKDF2-SHA256。
// 验过之后记 login_sessions（mid + 来访 IP + 过期时间），游戏服只放行刚验过的 Mid+IP。
string HashPassword(string password)
{
    byte[] salt = new byte[16];
    RandomNumberGenerator.Fill(salt);
    using var kdf = new Rfc2898DeriveBytes(password, salt, 100000, HashAlgorithmName.SHA256);
    byte[] hash = kdf.GetBytes(32);
    return 100000 + ":" + Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(hash);
}

bool VerifyPassword(string password, string stored)
{
    if (string.IsNullOrEmpty(stored)) return false;
    string[] parts = stored.Split(':');
    if (parts.Length != 3) return false;
    if (!int.TryParse(parts[0], out int iterations) || iterations <= 0) return false;
    byte[] salt;
    byte[] expected;
    try
    {
        salt = Convert.FromBase64String(parts[1]);
        expected = Convert.FromBase64String(parts[2]);
    }
    catch { return false; }
    using var kdf = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256);
    byte[] actual = kdf.GetBytes(expected.Length);
    return CryptographicOperations.FixedTimeEquals(actual, expected);
}

void EnsureLoginSessionsTable(string dbPath)
{
    using var conn = new SqliteConnection("Data Source=" + dbPath);
    conn.Open();
    using var cmd = conn.CreateCommand();
    cmd.CommandText = "CREATE TABLE IF NOT EXISTS login_sessions (mid TEXT PRIMARY KEY, ip TEXT NOT NULL, verified_at INTEGER NOT NULL, expires_at INTEGER NOT NULL)";
    cmd.ExecuteNonQuery();
}

void SetAccountPasswordInDb(string dbPath, string mid, string newPassword)
{
    using var conn = new SqliteConnection("Data Source=" + dbPath);
    conn.Open();
    using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT account_id FROM accounts WHERE m_id=@mid";
        cmd.Parameters.AddWithValue("@mid", mid);
        object? v = cmd.ExecuteScalar();
        if (v == null || v == DBNull.Value) throw new Exception("找不到这个账号（Mid）。");
    }
    using var upd = conn.CreateCommand();
    upd.CommandText = "UPDATE accounts SET password_hash=@pwd WHERE m_id=@mid";
    upd.Parameters.AddWithValue("@pwd", HashPassword(newPassword));
    upd.Parameters.AddWithValue("@mid", mid);
    upd.ExecuteNonQuery();
}

void VerifyLoginInDb(string dbPath, string mid, string password, string ip, int validMinutes)
{
    EnsureLoginSessionsTable(dbPath);
    using var conn = new SqliteConnection("Data Source=" + dbPath);
    conn.Open();
    string? stored = null;
    using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT password_hash FROM accounts WHERE m_id=@mid";
        cmd.Parameters.AddWithValue("@mid", mid);
        object? v = cmd.ExecuteScalar();
        if (v == null || v == DBNull.Value) throw new Exception("账号或密码不对。");
        stored = v as string;
    }
    if (string.IsNullOrEmpty(stored) || !VerifyPassword(password, stored))
        throw new Exception("账号或密码不对。");
    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    long exp = now + validMinutes * 60L;
    using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "INSERT INTO login_sessions (mid, ip, verified_at, expires_at) VALUES (@mid, @ip, @now, @exp) ON CONFLICT(mid) DO UPDATE SET ip=excluded.ip, verified_at=excluded.verified_at, expires_at=excluded.expires_at";
        cmd.Parameters.AddWithValue("@mid", mid);
        cmd.Parameters.AddWithValue("@ip", ip);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@exp", exp);
        cmd.ExecuteNonQuery();
    }
}

int GrantDungeonLimitInDb(string dbPath, int characterId, int dgnId, int count, int todayId)
{
    using var conn = new SqliteConnection("Data Source=" + dbPath);
    conn.Open();
    int accountId = 0;
    using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT account_id FROM characters WHERE character_id=@cid AND delete_flag=0";
        cmd.Parameters.AddWithValue("@cid", characterId);
        object? v = cmd.ExecuteScalar();
        if (v == null || v == DBNull.Value) throw new Exception("找不到这个角色。");
        accountId = Convert.ToInt32(v);
    }
    int existingExtra = 0;
    int existingDay = -1;
    bool hasRow = false;
    using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT day_id, extra_count FROM dungeon_limit_records WHERE account_id=@aid AND character_id=@cid AND dgn_id=@dgn";
        cmd.Parameters.AddWithValue("@aid", accountId);
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@dgn", dgnId);
        using var reader = cmd.ExecuteReader();
        if (reader.Read()) { hasRow = true; existingDay = reader.GetInt32(0); existingExtra = reader.GetInt32(1); }
    }
    if (hasRow && existingDay == todayId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE dungeon_limit_records SET extra_count = extra_count + @c, updated_at = CURRENT_TIMESTAMP WHERE account_id=@aid AND character_id=@cid AND dgn_id=@dgn";
        cmd.Parameters.AddWithValue("@c", count);
        cmd.Parameters.AddWithValue("@aid", accountId);
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@dgn", dgnId);
        cmd.ExecuteNonQuery();
        return existingExtra + count;
    }
    if (hasRow)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE dungeon_limit_records SET day_id=@today, current_count=0, extra_count=@c, used_count=0, updated_at=CURRENT_TIMESTAMP WHERE account_id=@aid AND character_id=@cid AND dgn_id=@dgn";
        cmd.Parameters.AddWithValue("@today", todayId);
        cmd.Parameters.AddWithValue("@c", count);
        cmd.Parameters.AddWithValue("@aid", accountId);
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@dgn", dgnId);
        cmd.ExecuteNonQuery();
        return count;
    }
    using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "INSERT INTO dungeon_limit_records (account_id, character_id, dgn_id, day_id, current_count, extra_count, used_count) VALUES (@aid, @cid, @dgn, @today, 0, @c, 0)";
        cmd.Parameters.AddWithValue("@aid", accountId);
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@dgn", dgnId);
        cmd.Parameters.AddWithValue("@today", todayId);
        cmd.Parameters.AddWithValue("@c", count);
        cmd.ExecuteNonQuery();
    }
    return count;
}

int UncompleteQuestInDb(string dbPath, int characterId, int questId)
{
    using var conn = new SqliteConnection("Data Source=" + dbPath);
    conn.Open();
    int accountId = 0;
    using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT account_id FROM characters WHERE character_id=@cid AND delete_flag=0";
        cmd.Parameters.AddWithValue("@cid", characterId);
        object? v = cmd.ExecuteScalar();
        if (v == null || v == DBNull.Value) throw new Exception("找不到这个角色。");
        accountId = Convert.ToInt32(v);
    }
    int deleted = 0;
    using (var cmd = conn.CreateCommand())
    {
        // 完成记录存在两张表：账号表（账号共享任务）和角色表。
        // 只删本角色 + 本账号的这一条，不动同账号其他角色的角色表记录。
        cmd.CommandText = "DELETE FROM account_quest_completions WHERE account_id=@aid AND quest_id=@qid; DELETE FROM character_quest_completions WHERE character_id=@cid AND quest_id=@qid";
        cmd.Parameters.AddWithValue("@aid", accountId);
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@qid", questId);
        deleted = cmd.ExecuteNonQuery();
    }
    return deleted;
}

int ResetDungeonLimitInDb(string dbPath, int characterId, int dgnId)
{
    using var conn = new SqliteConnection("Data Source=" + dbPath);
    conn.Open();
    using var cmd = conn.CreateCommand();
    cmd.CommandText = "DELETE FROM dungeon_limit_records WHERE character_id=@cid AND dgn_id=@dgn";
    cmd.Parameters.AddWithValue("@cid", characterId);
    cmd.Parameters.AddWithValue("@dgn", dgnId);
    return cmd.ExecuteNonQuery();
}

List<object> ReadCharactersFromDb(string dbPath, int accountId)
{
    var list = new List<object>();
    using var conn = new SqliteConnection("Data Source=" + dbPath);
    conn.Open();
    // slot_index 列若不存在（旧库）就退回按 character_id 排，不直接报错。
    string orderBy = "slot_index, character_id";
    try
    {
        using (var probe = conn.CreateCommand())
        {
            probe.CommandText = "SELECT slot_index FROM characters LIMIT 1";
            probe.ExecuteReader().Dispose();
        }
    }
    catch (SqliteException)
    {
        orderBy = "character_id";
    }
    using var cmd = conn.CreateCommand();
    cmd.CommandText = "SELECT character_id, name, level, job, grow_type FROM characters WHERE account_id=@aid AND delete_flag=0 ORDER BY " + orderBy;
    cmd.Parameters.AddWithValue("@aid", accountId);
    using var reader = cmd.ExecuteReader();
    while (reader.Read())
    {
        string name;
        object raw = reader.GetValue(1);
        if (raw is byte[] bytes) name = DecodeCharacterName(bytes);
        else if (raw is string s) name = s;
        else name = "";
        list.Add(new { characterId = reader.GetInt32(0), name, level = reader.GetInt32(2), job = reader.GetInt32(3), growType = reader.GetInt32(4) });
    }
    return list;
}

string DecodeCharacterName(byte[] bytes)
{
    if (bytes == null || bytes.Length == 0) return "";
    try
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936).GetString(bytes).TrimEnd('\0');
    }
    catch
    {
        return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
    }
}

async Task<string> ReadBodyAsync(HttpListenerContext ctx)
{
    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
    return await reader.ReadToEndAsync();
}

async Task WriteTextAsync(HttpListenerContext ctx, int status, string contentType, string text)
{
    byte[] bytes = Encoding.UTF8.GetBytes(text);
    ctx.Response.StatusCode = status;
    ctx.Response.ContentType = contentType;
    ctx.Response.ContentLength64 = bytes.Length;
    await ctx.Response.OutputStream.WriteAsync(bytes);
    ctx.Response.Close();
}

async Task WriteJsonAsync(HttpListenerContext ctx, int status, string json)
{
    await WriteTextAsync(ctx, status, "application/json; charset=utf-8", json);
}

string PipeName(string path)
{
    string full = Path.GetFullPath(path).ToUpperInvariant();
    string hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)));
    return "DNF100-GM-" + hex.Substring(0, 24);
}

async Task<string> CallPipeAsync(string dbPath, string operation, string payloadJson)
{
    string pipeName = PipeName(dbPath);
    string requestJson = $"{{\"operation\":\"{operation}\",\"payload\":{payloadJson}}}";
    using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    try
    {
        await client.ConnectAsync(timeout.Token);
    }
    catch (Exception)
    {
        throw new InvalidOperationException("找不到 GM 管道：服务器没在运行，或数据源里的 store.json 路径和服务器根目录下的 state\\store.json 不一致。");
    }
    byte[] body = Encoding.UTF8.GetBytes(requestJson);
    byte[] header = new byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
    await client.WriteAsync(header);
    await client.WriteAsync(body);
    await client.FlushAsync();
    byte[] respHeader = new byte[4];
    await client.ReadExactlyAsync(respHeader);
    int len = BinaryPrimitives.ReadInt32LittleEndian(respHeader);
    if (len <= 0 || len > 8 * 1024 * 1024) throw new InvalidDataException("GM 回复长度异常。");
    byte[] respBody = new byte[len];
    await client.ReadExactlyAsync(respBody);
    return Encoding.UTF8.GetString(respBody);
}

async Task<string> FindAccountIdAsync(string dbPath, int characterId)
{
    string raw = await CallPipeAsync(dbPath, "characters", "{}");
    using var doc = JsonDocument.Parse(raw);
    // 服务器回复字段是 Data，不是 Result（FormalGmReply: Success/Data/Error）。
    // 兼容两种写法，先 Data 后 Result。
    var result = doc.RootElement.TryGetProperty("data", out var d) ? d : doc.RootElement.GetProperty("result");
    foreach (var ch in result.EnumerateArray())
    {
        if (!ch.TryGetProperty("characterId", out var id) || id.GetInt32() != characterId) continue;
        var account = ch.GetProperty("accountId");
        string? value = account.ValueKind switch
        {
            JsonValueKind.String => account.GetString(),
            JsonValueKind.Number when account.TryGetInt32(out var number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("角色所属账号无效，无法发放物品。");
        return value;
    }
    throw new InvalidOperationException($"角色列表里找不到 cid={characterId}，先在“角色”页确认编号。");
}

async Task<string> CallMailAsync(string dbPath, string payloadJson)
{
    int characterId;
    int itemId;
    int count;
    int enhance = 0;
    string amp = "None";
    try
    {
        using var doc = JsonDocument.Parse(payloadJson);
        var root = doc.RootElement;
        characterId = root.GetProperty("characterId").GetInt32();
        itemId = root.GetProperty("itemId").GetInt32();
        count = root.GetProperty("count").GetInt32();
        if (root.TryGetProperty("enhance", out var e)) enhance = e.GetInt32();
        if (root.TryGetProperty("amp", out var a)) amp = a.GetString() ?? "None";
    }
    catch
    {
        throw new ArgumentException("发放参数不对：需要角色编号、物品编号、数量。");
    }
    if (enhance < 0 || enhance > 31) throw new ArgumentException("强化/增幅等级须为 0 到 31。");
    string mode = "None";
    string attribute = "None";
    if (enhance > 0)
    {
        mode = "Reinforcement";
        if (!string.Equals(amp, "None", StringComparison.OrdinalIgnoreCase))
        {
            mode = "Amplification";
            attribute = amp;
            if (attribute is not ("Strength" or "Intelligence" or "Vitality" or "Spirit"))
                throw new ArgumentException("增幅属性只能是 Strength / Intelligence / Vitality / Spirit。");
        }
    }
    string accountId = await FindAccountIdAsync(dbPath, characterId);
    string grant = JsonSerializer.Serialize(new
    {
        requestId = Guid.NewGuid(), characterId, accountId, itemId, count, gold = 0,
        text = "GM发放", mode, level = enhance, attribute, reason = "GM tool item grant"
    });
    return await CallPipeAsync(dbPath, "mail", grant);
}

// ---- 成长活动保留：刃影之歌 / 加速成长 一键切换 ----
string? FindGrowthPackRoot()
{
    foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
    {
        if (string.IsNullOrWhiteSpace(start)) continue;
        DirectoryInfo? dir = new DirectoryInfo(start);
        for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "成长活动保留", "profiles.json")) &&
                (Directory.Exists(Path.Combine(dir.FullName, "FreshRoot")) || Directory.Exists(Path.Combine(dir.FullName,"src","FreshRoot"))))
                return dir.FullName;
        }
    }
    return null;
}

string GrowthServerRoot(string root) => Directory.Exists(Path.Combine(root,"src","FreshRoot")) ? root : Path.Combine(root,"FreshRoot");

string Sha256FileHex(string filePath)
{
    using var fs = File.OpenRead(filePath);
    return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
}

string Sha256BytesHex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

List<string> RunningGameOrServerProcs()
{
    var found = new List<string>();
    foreach (string name in new[] { "DNF", "FreshRoot" })
    {
        try
        {
            if (Process.GetProcessesByName(name).Length > 0) found.Add(name + ".exe");
        }
        catch { }
    }
    var root=FindGrowthPackRoot();
    if(root!=null){
        var pidPath=Path.Combine(GrowthServerRoot(root),"state","server.pid");
        try{if(File.Exists(pidPath)&&int.TryParse(File.ReadAllText(pidPath).Trim(),out int pid)){
            using var process=Process.GetProcessById(pid);
            if(!process.HasExited&&(process.ProcessName.Equals("dotnet",StringComparison.OrdinalIgnoreCase)||process.ProcessName.Equals("FreshRoot",StringComparison.OrdinalIgnoreCase)))
                found.Add(process.ProcessName+" (server.pid="+pid+")");
        }}catch(ArgumentException){}catch(InvalidOperationException){}
    }
    return found;
}

List<string> ExistingGrowthPvfs(string root)
{
    var list = new List<string>();
    string srvPvf = Path.Combine(GrowthServerRoot(root), "Script.pvf");
    if(File.Exists(srvPvf))list.Add(srvPvf);
    DirectoryInfo? parent=new DirectoryInfo(root);
    for(int depth=0;depth<4 && parent!=null;depth++,parent=parent.Parent){
        string cliPvf=Path.Combine(parent.FullName,"DNF_SEASON4_OB_V34.1.6.0","Script.pvf");
        if(File.Exists(cliPvf)){list.Add(cliPvf);break;}
    }
    return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

object GetGrowthModeStatus()
{
    string? root = FindGrowthPackRoot();
    if (root == null)
        return new { success = false, error = "未找到“成长活动保留”目录（GmWeb 需位于联机测试版目录下）。" };

    string packDir = Path.Combine(root, "成长活动保留");
    string cfgPath = Path.Combine(GrowthServerRoot(root), "state", "activities.json");
    var pvfs = ExistingGrowthPvfs(root);
    if (pvfs.Count == 0)
        return new { success = false, error = "找不到客户端或服务端 Script.pvf。" };

    var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(packDir, "profiles.json")))!.AsObject();
    string bladeHash = manifest["blade"]!["hash"]!.GetValue<string>().ToLowerInvariant();
    string speedHash = manifest["speed"]!["hash"]!.GetValue<string>().ToLowerInvariant();

    var hashes = pvfs.Select(Sha256FileHex).ToList();
    bool pvfSynced = hashes.Distinct().Count() == 1;
    string primaryHash = hashes[0];
    string pvfMode = !pvfSynced ? "mismatch" : primaryHash == bladeHash ? "blade" : primaryHash == speedHash ? "speed" : "unknown";

    bool masterEnabled = false, ev2107 = false, ev368 = false, ev851 = false;
    if (File.Exists(cfgPath))
    {
        var act = JsonNode.Parse(File.ReadAllText(cfgPath))!.AsObject();
        masterEnabled = act["MasterEnabled"]?.GetValue<bool>() ?? false;
        if (act["Events"] is JsonArray arr)
        {
            foreach (var node in arr)
            {
                int id = node?["Id"]?.GetValue<int>() ?? 0;
                bool en = node?["Enabled"]?.GetValue<bool>() ?? false;
                if (id == 2107) ev2107 = en;
                else if (id == 368) ev368 = en;
                else if (id == 851) ev851 = en;
            }
        }
    }

    var running = RunningGameOrServerProcs();
    return new
    {
        success = true,
        pvfMode,
        pvfSynced,
        pvfCount = pvfs.Count,
        masterEnabled,
        events = new { ev2107, ev368, ev851 },
        running,
        canSwitch = running.Count == 0 && pvfSynced && (pvfMode == "blade" || pvfMode == "speed")
    };
}

object SwitchGrowthMode(string mode)
{
    lock (growthSwitchLock)
    {
        var running = RunningGameOrServerProcs();
        if (running.Count > 0)
            throw new InvalidOperationException("请先停止游戏和服务端再切换，检测到正在运行：" + string.Join("、", running));

        string? root = FindGrowthPackRoot();
        if (root == null)
            throw new InvalidOperationException("未找到“成长活动保留”目录。");

        string packDir = Path.Combine(root, "成长活动保留");
        string cfgPath = Path.Combine(GrowthServerRoot(root), "state", "activities.json");
        var pvfs = ExistingGrowthPvfs(root);

        if (!File.Exists(cfgPath)) throw new InvalidOperationException("找不到 activities.json：" + cfgPath);
        if (pvfs.Count == 0) throw new InvalidOperationException("找不到客户端或服务端 Script.pvf。");

        byte[] cfgBytes = File.ReadAllBytes(cfgPath);
        var cfgObj = JsonNode.Parse(cfgBytes)!.AsObject();
        if (cfgObj["MasterEnabled"]?.GetValue<bool>() != true)
            throw new InvalidOperationException("活动总开关已关闭，未修改。请先在活动管理中开启总开关。");

        var evMap = new Dictionary<int, JsonObject>();
        foreach (var node in cfgObj["Events"]!.AsArray())
        {
            if (node is JsonObject eo && eo["Id"] != null)
                evMap[eo["Id"]!.GetValue<int>()] = eo;
        }
        foreach (int k in new[] { 368, 851, 2107 })
        {
            if (evMap.TryGetValue(k, out var eo))
                eo["Enabled"] = (k == 2107) == (mode == "blade");
        }

        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(packDir, "profiles.json")))!.AsObject();
        var target = manifest[mode]!.AsObject();
        string targetHash = target["hash"]!.GetValue<string>().ToLowerInvariant();
        string partPath = Path.Combine(packDir, target["part"]!.GetValue<string>());
        int[] offsets = target["offsets"]!.AsArray().Select(n => n!.GetValue<int>()).ToArray();

        byte[] pvfBytes = File.ReadAllBytes(pvfs[0]);
        string primaryHash = Sha256BytesHex(pvfBytes);
        for (int i = 1; i < pvfs.Count; i++)
        {
            if (Sha256FileHex(pvfs[i]) != primaryHash)
                throw new InvalidOperationException("服务端与客户端 Script.pvf 不一致，已拒绝修改。");
        }

        string bladeHash = manifest["blade"]!["hash"]!.GetValue<string>().ToLowerInvariant();
        string speedHash = manifest["speed"]!["hash"]!.GetValue<string>().ToLowerInvariant();
        if (primaryHash != bladeHash && primaryHash != speedHash)
            throw new InvalidOperationException("当前 Script.pvf 版本已变化（非预设版本），为防止覆盖新修改已拒绝切换。");

        byte[] chunk = File.ReadAllBytes(partPath);
        byte[] patched = (byte[])pvfBytes.Clone();
        for (int n = 0; n < offsets.Length; n++)
            Buffer.BlockCopy(chunk, n * 4096, patched, offsets[n], 4096);

        if (Sha256BytesHex(patched) != targetHash)
            throw new InvalidOperationException("补丁后 PVF 哈希校验失败，未写入任何文件。");

        int oldRev = cfgObj["Revision"]?.GetValue<int>() ?? 0;
        cfgObj["Revision"] = oldRev + 1;
        byte[] newCfgBytes = Encoding.UTF8.GetBytes(cfgObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        string backupDir = Path.Combine(packDir, "backups", "backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(backupDir);
        File.WriteAllBytes(Path.Combine(backupDir, "activities.json"), cfgBytes);
        File.WriteAllBytes(Path.Combine(backupDir, "Script.pvf"), pvfBytes);

        var targets = new List<(string dest, byte[] content, string bakName)>();
        foreach (var p in pvfs) targets.Add((p, patched, "Script.pvf"));
        targets.Add((cfgPath, newCfgBytes, "activities.json"));

        var staged = new List<(string dest, string tmp, string bakName)>();
        var replaced = new List<(string dest, string bakName)>();
        try
        {
            foreach (var t in targets)
            {
                string tmp = Path.Combine(Path.GetDirectoryName(t.dest)!, ".growth-tmp-" + Guid.NewGuid().ToString("N"));
                File.WriteAllBytes(tmp, t.content);
                staged.Add((t.dest, tmp, t.bakName));
            }
            if (!File.ReadAllBytes(cfgPath).SequenceEqual(cfgBytes))
                throw new InvalidOperationException("activities.json 在切换期间发生变化，已取消。");

            try
            {
                foreach (var s in staged)
                {
                    File.Move(s.tmp, s.dest, overwrite: true);
                    replaced.Add((s.dest, s.bakName));
                }
            }
            catch
            {
                foreach (var r in replaced)
                {
                    try { File.Copy(Path.Combine(backupDir, r.bakName), r.dest, overwrite: true); } catch { }
                }
                throw;
            }
        }
        finally
        {
            foreach (var s in staged)
            {
                try { if (File.Exists(s.tmp)) File.Delete(s.tmp); } catch { }
            }
        }

        string label = mode == "blade" ? "刃影之歌" : "加速成长";
        return new
        {
            success = true,
            mode,
            backupDir,
            message = $"已一键切换到【{label}】模式（已更新 {pvfs.Count} 处 Script.pvf 与活动开关，备份已保存）。重新启动服务端并登录游戏即可生效。",
            status = GetGrowthModeStatus()
        };
    }
}

// 类型声明必须放在所有顶级语句和局部函数之后（C# 顶级程序规则），
// 所以物品/任务索引用的两个小类型放在文件末尾。
sealed class ItemEntry
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
}

sealed class QuestEntry
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Grade { get; set; } = "";
}
