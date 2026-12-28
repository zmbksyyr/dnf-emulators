#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed record GmMailContent(string Title,long ItemId,long Count,long Gold)
{
    internal bool Valid() => !string.IsNullOrWhiteSpace(Title) && Title.Length<=24 && !Title.Any(char.IsControl)
        && Gold is >=0 and <=int.MaxValue && (ItemId==0 ? Count==0 && Gold>0 :
            ItemId is >0 and <=int.MaxValue && Count is >0 and <=int.MaxValue &&
            (Count==1 || !(CharStore.IsKnownEquipment(ItemId) || MiangAuction.Handles(ItemId))));
}

public sealed partial class GmApplication
{
    private async Task<object?> ManageCodesAsync(string op, JsonElement payload)
    {
        if (op == "gm-cdk-list") return await _game.ListCodeBatchesAsync();
        if (op == "gm-cdk-preview")
        {
            if (!payload.TryGetProperty("limit", out var limit) || !limit.TryGetInt32(out int total) ||
                total is < 1 or > 1000 || !payload.TryGetProperty("unique", out var unique) ||
                unique.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !payload.TryGetProperty("days", out var days) || !days.TryGetInt32(out int duration) ||
                duration is < 1 or > 365)
                throw new InvalidDataException("请指定共享码或独立码、1–1000 份和 1–365 天有效期。");
            long Number(string key,long fallback)
            {
                if(!payload.TryGetProperty(key,out var value))return fallback;
                if(value.ValueKind!=JsonValueKind.Number || !value.TryGetInt64(out long n))
                    throw new InvalidDataException("请输入整数。");
                return n;
            }
            var item=Number("itemId",0);
            var title=payload.TryGetProperty("title",out var name) && name.ValueKind==JsonValueKind.String
                ? name.GetString() : "兑换码奖励";
            var content=new GmMailContent(title??"",item,Number("count",item>0?1:0),Number("gold",0));
            if(!content.Valid())throw new InvalidDataException("请核对物品、数量、金币和邮件标题，装备每份限一件。");
            return _game.PreviewCodes(content, unique.GetBoolean(), total, duration);
        }
        if (!payload.TryGetProperty("confirm", out var ok) || ok.ValueKind != JsonValueKind.True ||
            !payload.TryGetProperty("requestId", out var key) || !Guid.TryParseExact(key.GetString(), "N", out var id))
            throw new InvalidDataException("请先核对批次再确认。");
        return await _game.UpdateCodesAsync(id.ToString("N"), op == "gm-cdk-revoke");
    }
}

public sealed partial class GameServer
{
    // One code per account per batch. A shared code has one digest and a global
    // allowance. Individual codes have one digest per grant and cannot be reused.
    private sealed record CodeBatch(string Id, GmMailContent Content, bool Unique, int Limit,
        long ExpiresAt, HashSet<string> Digests, bool Revoked = false);
    private readonly Dictionary<string, (CodeBatch Batch, long Until)> _codePlans = new();
    private readonly Dictionary<string, (long Since, int Count)> _codeAttempts = new();
    private string CodePath => Path.Combine(_store.StateDir, "cdk-batches.json");
    private List<CodeBatch>? _codeCache;
    private static string CodeDigest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(value)));

    internal object PreviewCodes(GmMailContent content, bool unique, int total, int days)
    {
        var id = Guid.NewGuid().ToString("N");
        long now = AuctionNow();
        var codes = new HashSet<string>();
        while (codes.Count < (unique ? total : 1))
            codes.Add(Convert.ToHexString(RandomNumberGenerator.GetBytes(12)));
        var batch = new CodeBatch(id, content, unique, total, now + days * 86400L, codes.Select(CodeDigest).ToHashSet());
        lock (_codePlans)
        {
            foreach (var expired in _codePlans.Where(x => x.Value.Until <= now).Select(x => x.Key).ToArray())
                _codePlans.Remove(expired);
            if (_codePlans.Count >= 32) throw new InvalidDataException("待确认的兑换批次过多，请稍后重试。");
            _codePlans[id] = (batch, now + 300);
        }
        // Only the preview returns plaintext. Save the list before confirming activation.
        return new { requestId = id, codes, unique, total, batch.ExpiresAt, content.Title, content.ItemId, content.Count, content.Gold };
    }

    // Access under the mailbox lock. The catalog never stores a second copy of mutable usage counters.
    private List<CodeBatch> CodeBatches(AuctionState state)
    {
        if (_codeCache != null)
        {
            if (_codeCache.Count != 0 && !File.Exists(CodePath))
                throw new InvalidDataException("兑换码批次文件已丢失，请恢复后重新加载。");
        }
        List<CodeBatch>? list;
        try { list = JsonSerializer.Deserialize<List<CodeBatch>>(File.ReadAllBytes(CodePath)); }
        catch (FileNotFoundException) { list = []; }
        catch (JsonException ex) { throw new InvalidDataException("兑换码批次文件损坏。", ex); }
        var digests = new HashSet<string>(StringComparer.Ordinal);
        if (list == null || list.Any(x => x == null || x.Content == null || !x.Content.Valid() || !Guid.TryParseExact(x.Id, "N", out _) ||
            x.ExpiresAt <= 0 || x.Limit is < 1 or > 1000 || x.Digests?.Count != (x.Unique ? x.Limit : 1) ||
            x.Digests.Any(d => d is not {Length:64} || !d.All(char.IsAsciiHexDigit) || !digests.Add(d))) ||
            list.Select(x => x.Id).Distinct().Count() != list.Count)
            throw new InvalidDataException("兑换码批次文件异常，已暂停兑换。");
        // An older catalog must not silently replace the batches referenced by durable receipts.
        var batches = list.ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var mail in state.Mails)
        {
            string? key = mail.DungeonReceipt;
            if (key == null || !key.StartsWith("cdk.", StringComparison.Ordinal)) continue;
            var parts = key.Split('.');
            if (parts.Length != 3 || !batches.TryGetValue(parts[1], out var batch) || !batch.Digests.Contains(parts[2]))
                throw new InvalidDataException("兑换码批次与发放记录不匹配，请核对同一份备份。");
        }
        return _codeCache = list;
    }

    internal async Task<object> UpdateCodesAsync(string id, bool revoke)
    {
        var st = await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try
        {
            if(!MailboxAvailable())throw new InvalidDataException("邮箱状态异常，已暂停兑换。");
            var next = new List<CodeBatch>(CodeBatches(st));
            int at = next.FindIndex(b => b.Id == id);
            if (at >= 0 && next[at].Revoked == revoke) return new { requestId = id, replayed = true };
            if (revoke)
            {
                if (at < 0) throw new InvalidDataException("找不到指定批次。");
                next[at] = next[at] with { Revoked = true };
            }
            else
            {
                if (at >= 0) throw new InvalidDataException("已撤销批次不可重新启用。");
                lock (_codePlans)
                {
                    if (!_codePlans.TryGetValue(id, out var plan) || plan.Until <= AuctionNow())
                        throw new InvalidDataException("预览已过期，请重新生成。");
                    if (next.Any(b => b.Digests.Overlaps(plan.Batch.Digests)))
                        throw new InvalidDataException("兑换码重复，请重新生成。");
                    next.Add(plan.Batch);
                }
            }
            string temp = CodePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(file, next);
                    file.Flush(true);
                }
                File.Move(temp, CodePath, true);
                _codeCache = next;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            lock (_codePlans) _codePlans.Remove(id);
            return new { requestId = id, revoked = revoke, replayed = false };
        }
        finally { _auctionLock.Release(); }
    }

    private static string CodePrefix(CodeBatch b) => "cdk." + b.Id + ".";

    internal async Task<object> ListCodeBatchesAsync()
    {
        var st = await EnsureAuctionStateAsync();
        if(!MailboxAvailable())throw new InvalidDataException("邮箱状态异常，已暂停兑换。");
        await _auctionLock.WaitAsync();
        try
        {
            long now = AuctionNow();
            var counts = st.Mails.Where(m => m.DungeonReceipt?.StartsWith("cdk.", StringComparison.Ordinal) == true)
                .ToLookup(m => m.DungeonReceipt!.Split('.')[1]);
            return new { rows = CodeBatches(st).AsEnumerable().Reverse().Select(b => new
            {
                requestId = b.Id, b.Content.Title, b.Content.ItemId, b.Content.Count, b.Content.Gold,
                b.Unique, b.Limit, b.ExpiresAt, b.Revoked, expired = now >= b.ExpiresAt, used = counts[b.Id].Count()
            }).ToArray() };
        }
        finally { _auctionLock.Release(); }
    }

    private bool AllowCodeAttempt(string account)
    {
        lock (_codeAttempts)
        {
            long now = AuctionNow();
            if (_codeAttempts.Count >= 512)
                foreach (var key in _codeAttempts.Where(x => now - x.Value.Since >= 60).Select(x => x.Key).ToArray())
                    _codeAttempts.Remove(key);
            var entry = _codeAttempts.GetValueOrDefault(account);
            if (now - entry.Since >= 60) entry = (now, 0);
            if (entry.Count >= 8) return false;
            _codeAttempts[account] = (entry.Since, entry.Count + 1);
            return true;
        }
    }

    private async Task<string> RedeemCodeAsync(GameSession s, string raw)
    {
        var row = s.Selected;
        if (row == null || !CurrentPlayer(s) || s.Phase != "Town" || IsDuelChannel(s) || s.Account != row.AccountId)
            return "请在普通频道城镇兑换。";
        if (!AllowCodeAttempt(row.AccountId)) return "兑换过于频繁，请稍后重试。";
        if (raw.Length != 24 || !raw.All(char.IsAsciiHexDigit)) return "请使用 /cdk 加空格和 24 位兑换码。";
        string digest = CodeDigest(raw.ToUpperInvariant());
        var st = await EnsureAuctionStateAsync();
        if(!MailboxAvailable())throw new InvalidDataException("邮箱状态异常，已暂停兑换。");
        await _auctionLock.WaitAsync();
        try
        {
            if (!CurrentPlayer(s) || s.Selected?.Id != row.Id || s.Account != row.AccountId ||
                s.Phase != "Town" || IsDuelChannel(s)) return "角色已变更。";
            _store.RequireGmRosterStorage();
            long now = AuctionNow();
            var b = CodeBatches(st).SingleOrDefault(x => x.Digests.Contains(digest));
            if (b == null || b.Revoked || now >= b.ExpiresAt) return "兑换码无效、已过期或已撤销。";
            string prefix = CodePrefix(b);
            var done = st.Mails.Where(m => m.DungeonReceipt?.StartsWith(prefix, StringComparison.Ordinal) == true).ToArray();
            if (done.Any(m => m.ToAccount == row.AccountId)) return "该账号已领取本批奖励，请查收原角色邮件。";
            if (done.Length >= b.Limit || (b.Unique && done.Any(m => m.DungeonReceipt! == prefix + digest)))
                return "兑换码已使用或本批已领完。";
            var current = _store.FindCharacter(row.Id);
            _store.RequireGmRosterStorage();
            if (current == null || current.AccountId != row.AccountId) return "角色已变更。";
            row = current;
            var next=st.Fork(false);
            var gift=b.Content;
            var receipt=CreateAuctionMail(next,row.Id,row.AccountId,"兑换码",gift.Title,
                "兑换成功，请查收附件。",gift.Gold,0,gift.ItemId>0?[(gift.ItemId,gift.Count)]:null);
            receipt.DungeonReceipt=prefix+digest;
            SaveMailboxState(next,true);
            st.Mails=next.Mails;
            st.NextId=next.NextId;
        }
        finally { _auctionLock.Release(); }
        try { await AlarmMailboxAsync(row.Id); }
        catch (Exception ex) { _log.Write("DIAG cdk-notify " + ex.GetType().Name); }
        return "兑换成功，奖励已发到当前角色邮箱。";
    }

    private async Task HandleCodeChatAsync(Stream stream, GameSession s, string input, bool local)
    {
        await SendAsync(stream, s, 1, 17, [1], "redemption-command");
        string message;
        try { message = local ? await RedeemCodeAsync(s, input) : "请在普通聊天频道输入兑换命令。"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException)
        {
            _log.Write("DIAG cdk-error " + ex.GetType().Name);
            message = "本次兑换未能确认，请检查邮箱或稍后重试。";
        }
        await ActivityFeedbackAsync(stream, s, message);
    }
}
