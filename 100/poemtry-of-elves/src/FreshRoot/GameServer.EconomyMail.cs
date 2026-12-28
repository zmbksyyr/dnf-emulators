#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private const int MaxClaimRows = byte.MaxValue;
    private const byte MailBagFull = 4, MailWalletFull = 10, MailConflict = 19;

    // Existing saves can contain e.g. letter #9001 and the first attachment
    // of #9. Keep the legacy identity whenever it is unique. Only conflicting
    // summary rows receive a distinct, positive I64 wire key. Neither mail ID
    // nor durable receipt is rewritten.
    private const ulong WholeAlias = 1UL << 61, AttachmentAlias = 1UL << 62;
    private static ulong ClaimAlias(ulong key, bool whole) =>
        key < WholeAlias ? key | (whole ? WholeAlias : AttachmentAlias) : key;

    private static List<AuctionMail> VisibleMail(IEnumerable<AuctionMail> ordered)
    {
        var all = ordered.ToList();
        var letters = all.Select(m => m.Id).ToHashSet();
        var collisions = new HashSet<ulong>();
        foreach (var mail in all)
            for (int i = 1; i <= mail.Items.Count; i++)
            {
                ulong key = checked(mail.Id * 1000 + (ulong)i);
                if (letters.Contains(key)) collisions.Add(key);
            }
        // Keep the 50-letter window. On overflow, claimed mail must not
        // permanently hide earlier pending attachments. U8 limits summaries.
        IEnumerable<AuctionMail> page = all.Count <= 50 ? all : all.OrderBy(m => m.Claimed);
        var visible = new List<AuctionMail>();
        int space = MaxClaimRows;
        foreach (var source in page.Take(50))
        {
            int rows = Math.Max(1, source.Items.Count(i => !i.Claimed));
            if (rows > space) break;
            space -= rows;
            var mail = source.Copy();
            if (collisions.Contains(mail.Id)) mail.SummaryId = ClaimAlias(mail.Id, true);
            for (int i = 0; i < mail.Items.Count; i++)
            {
                ulong key = mail.Id * 1000 + (ulong)i + 1;
                mail.Items[i].SummaryId = collisions.Contains(key) ? ClaimAlias(key, false) : key;
            }
            visible.Add(mail);
        }
        return visible;
    }

    private static bool ReadClaimIds(byte[] body, out List<ulong> ids)
    {
        ids = new();
        int at = 0;
        if (!TryParseU32(body, ref at, out uint size) || size is 0 or > MaxClaimRows ||
            body.Length != 4 + size * 8) return false;
        var seen = new HashSet<ulong>();
        for (int i = 0; i < size; i++)
        {
            if (!TryParseU64(body, ref at, out ulong id) || id == 0 || !seen.Add(id)) return false;
            ids.Add(id);
        }
        return true;
    }

    private sealed record ClaimResult(ulong Mail, ulong Claim, byte Status);

    // Resolve the request once, before changing any flags. A legacy whole-letter
    // ID can collide with an attachment ID. Never credit an ambiguous destination.
    private static Dictionary<ulong, (int Letter, int Item)> ResolveClaims(AuctionState state, List<ulong> ids,
        int character, string account, long now)
    {
        var wanted = ids.ToHashSet();
        var result = new Dictionary<ulong, (int Letter, int Item)>();
        void Map(ulong key, int letter, int item)
        {
            if (wanted.Contains(key) && !result.TryAdd(key, (letter, item))) result[key] = (-1, -1);
            ulong alias = ClaimAlias(key, item < 0);
            if (alias != key && wanted.Contains(alias) && !result.TryAdd(alias, (letter, item))) result[alias] = (-1, -1);
        }
        for (int i = 0; i < state.Mails.Count; i++)
        {
            var mail = state.Mails[i];
            if (!MailFor(mail, character, account, now) || mail.Id == 0) continue;
            Map(mail.Id, i, -1);
            if (mail.Id > (ulong.MaxValue - (ulong)mail.Items.Count) / 1000) continue;
            for (int j = 0; j < mail.Items.Count; j++)
                Map(mail.Id * 1000 + (ulong)(j + 1), i, j);
        }
        return result;
    }

    private sealed class MailExtraction
    {
        internal readonly List<ClaimResult> Results = new();
        internal bool Changed, Training, Containers;
        internal CharRow? After;
    }

    private MailExtraction? ExtractMailLocked(AuctionState live, GameSession session, List<ulong> ids)
    {
        if (!MailboxAvailable() || !CurrentPlayer(session)) return null;
        int id = session.Selected!.Id;
        string account = session.Account!;
        _store.RequireGmRosterStorage();
        var before = _store.FindCharacter(id);
        if (before == null || before.AccountId != account) return null;
        var targets = ResolveClaims(live, ids, id, account, AuctionNow());
        if (targets.Values.Any(target => target.Letter < 0) || targets.Values.Distinct().Count() != targets.Count) return null;
        var batch = new MailExtraction();
        var stage = live.Fork(false);
        CharRow projected = before;
        bool dirty = false, specialBag = false, training = false;
        int cera = 0, checkpoint = 0;
        int? wallet = null;

        bool Credit(AuctionMail mail)
        {
            if (mail.GoldClaimed || mail.Gold == 0 && mail.Cera == 0) return true;
            if (mail.Gold < 0 || mail.Cera is < 0 or > int.MaxValue) return false;
            var plus = CharStore.EconomyGold(projected, mail.Gold);
            if (plus == null) return false;
            if (mail.Cera != 0)
            {
                wallet ??= _store.GetCera(before);
                if (wallet.Value < 0 || wallet.Value + (long)cera + mail.Cera > int.MaxValue) return false;
                cera += (int)mail.Cera;
            }
            projected = plus;
            mail.GoldClaimed = dirty = true;
            return true;
        }

        // Commit one projected character and mailbox per batch.
        bool Flush()
        {
            if (!dirty) return true;
            var saved = PublishEconomy(live, stage, false, new(before, projected, cera));
            if (saved == null)
            {
                for (int i = checkpoint; i < batch.Results.Count; i++)
                    if (batch.Results[i].Status == 0) batch.Results[i] = batch.Results[i] with { Status = MailConflict };
                return false;
            }
            before = projected = batch.After = saved;
            batch.Changed = true;
            batch.Training |= training;
            batch.Containers |= specialBag;
            training = dirty = specialBag = false;
            cera = 0;
            wallet = null;
            return true;
        }

        foreach (ulong cid in ids)
        {
            if (!targets.TryGetValue(cid, out var target)) continue;
            int letter = target.Letter, item = target.Item;
            var source = stage.Mails[letter];
            if (source.Claimed || item >= 0 && source.Items[item].Claimed) continue;
            var m = stage.Mails[letter] = source.Copy();
            bool withMoney = item < 0 || m.Items.FindIndex(t => !t.Claimed) == item;
            bool blocked = false;
            for (int i = item < 0 ? 0 : item; i < m.Items.Count && (item < 0 || i == item); i++)
            {
                var attachment = m.Items[i];
                if (attachment.Claimed) continue;
                if (attachment.ItemId == GrowthCapsules.TrainingItem)
                {
                    // The adventure ledger owns these balances and carries its
                    // own mail/creation/index receipt. Keep its native zero-row ACK.
                    var saved = _store.ClaimTrainingMail(account, id, attachment.Count, m.Id, i, m.CreatedAt);
                    if (saved == null) { blocked = true; break; }
                    training = true;
                }
                else
                {
                    var planned = CharStore.PlanMailItem(projected, attachment.ItemId, attachment.Count,
                        attachment.RawItem, out bool dedicated);
                    if (planned == null)
                    {
                        batch.Results.Add(new(m.Id, cid, MailBagFull));
                        blocked = true;
                        break;
                    }
                    projected = planned;
                    specialBag |= dedicated;
                }
                attachment.Claimed = dirty = true;
            }
            if (blocked) continue; // earlier attachments in this letter still commit
            bool paid = !withMoney || Credit(m);
            if (!paid && item < 0)
            {
                batch.Results.Add(new(m.Id, cid, MailWalletFull));
                continue;
            }
            // A successfully delivered item stays delivered when its currency
            // cannot fit. The next summary carries the uncredited wallet amount.
            dirty = m.Read = true;
            m.Claimed = m.Items.All(t => t.Claimed) && (m.GoldClaimed || m.Gold == 0 && m.Cera == 0);
            batch.Results.Add(new(m.Id, cid, 0));
        }
        Flush();
        return batch;
    }

    private async Task HandleMailboxExtractAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || !ReadClaimIds(body, out var ids))
        {
            await SendAsync(stream, s, 1, 95, Packets.Fail(20), "mailbox-extract-invalid");
            return;
        }
        var request = AuctionRequest.From(s);
        var state = await EnsureAuctionStateAsync();
        MailExtraction? batch;
        List<AuctionMail> visible;
        long now;
        await _auctionLock.WaitAsync();
        try
        {
            batch = request.OwnedBy(s) ? ExtractMailLocked(state, s, ids) : null;
            if (batch != null) RefreshAuctionSelected(s, batch.After);
            now = AuctionNow();
            visible = batch == null ? [] : VisibleMail(state.Mails.Where(m => MailFor(m, request.Character, request.Account, now))
                .OrderByDescending(m => m.CreatedAt));
        }
        finally { _auctionLock.Release(); }
        if (batch == null || !batch.Changed && batch.Results.Count != 0)
        {
            await SendAsync(stream, s, 1, 95, Packets.Fail(batch?.Results[0].Status ?? (byte)20), "mailbox-extract-failed");
            return;
        }
        var ack = new List<byte> { 1 };
        Wire.PutU32(ack, (uint)batch.Results.Count);
        foreach (var row in batch.Results)
        {
            PutU64(ack, row.Mail);
            PutU64(ack, row.Claim);
            Wire.PutU32(ack, row.Status);
        }
        await SendAsync(stream, s, 1, 95, ack.ToArray(), "mailbox-extract");
        await SendAsync(stream, s, 0, 97, BuildMailboxList97(visible, now), "mailbox-list97");
        await SendMailboxAlarmAsync(stream, s, visible.Count(m => !m.Read));
        if (!batch.Changed) return;
        await SendItemMain13Async(stream, s);
        await SendJadesAsync(stream, s);
        await SendCompassesAsync(stream, s);
        if (batch.Training) await RefreshTrainingBalancesAsync(stream, s);
        if (batch.Containers && batch.After!=null)
        {
            await SendAsync(stream,s,0,13,MedalInventory(batch.After),"mailbox-medals");
            await SendAsync(stream,s,0,13,TalismanInventory(batch.After),"mailbox-talismans");
        }
    }
}
