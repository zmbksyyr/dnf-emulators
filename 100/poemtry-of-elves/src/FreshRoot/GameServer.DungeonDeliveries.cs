using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string DungeonOutbox = "dungeon_pending_mail";

    internal static bool HasDungeonReceipt(CharRow row, string key) =>
        JsonNode.Parse(row.StateJson)?["dungeon_reward_receipts"] is JsonObject receipts && receipts.ContainsKey(key);

    // Reserve the mail and the quota in the same character write. The mail queue
    // has its own durable DungeonReceipt, including deleted and claimed letters.
    private static void ReserveDungeonMail(JsonObject state, string key, string title,
        List<(long Item, long Count)> items)
    {
        state[DungeonOutbox] ??= new JsonObject();
        state[DungeonOutbox]!.AsObject().Add(key, JsonSerializer.SerializeToNode(new
        {
            title,
            items = items.Select(i => new[] { i.Item, i.Count })
        }));
    }

    internal CharRow SettleDungeonReward(CharRow expected, uint dungeon, ushort mode,
        DateTimeOffset entered, DateTimeOffset now, List<(long Item, long Count)> rewards,
        out bool granted)
    {
        granted = false;
        bool oculus = IsOculusDungeon(dungeon);
        if (expected == null || !(oculus || SiroccoChallengeDungeons.IsChallengeDungeon(dungeon)) ||
            rewards.Count == 0 || rewards.Any(x => x.Item <= 0 || x.Count <= 0)) return null;
        string prefix = oculus ? "oculus-settle" : "sirocco-challenge";
        string key = $"{prefix}:{entered.UtcTicks}:{dungeon}";
        for (int tries = 0; tries < 2; tries++)
        {
            if (HasDungeonReceipt(expected, key))
                return expected;
            CharRow counted;
            if (oculus)
            {
                counted = PlanOculusReward(expected, mode, now, out bool eligible);
                if (!eligible) return expected;
            }
            else if (entered != default && DungeonCountsDay(entered) != DungeonCountsDay(now))
            {
                // The entry was paid yesterday. Keep the earned roll, without
                // starting a free new conquest after today's 06:00 reset.
                counted = expected with { StateJson = NormalizeSiroccoChallengeState(expected.StateJson, now, out _) };
            }
            else
            {
                if (GetSiroccoChallengeState(expected, now).Cleared.Contains(dungeon)) return expected;
                counted = PlanSiroccoChallengeClear(expected, dungeon, now);
            }
            // This is an in-memory projection. A partial fit does not mutate
            // either inventory or quota and the entire roll goes to one letter.
            var plan = PlanDungeonLoot(counted, key, rewards);
            if (plan == null)
            {
                var state = JsonNode.Parse(counted.StateJson)!.AsObject();
                state["dungeon_reward_receipts"] ??= new JsonObject();
                state["dungeon_reward_receipts"]![key] = true;
                ReserveDungeonMail(state, key, oculus ? "洞察之眼" : "希洛克征战", rewards);
                plan = counted with { StateJson = state.ToJsonString() };
            }
            var saved = CommitCharacterState(expected, plan.StateJson);
            if (saved != null)
            {
                granted = true;
                return saved;
            }
            // Retry a concurrent state change using the original roll and receipt.
            var fresh = FindCharacter(expected.Id);
            if (fresh == null || fresh.AccountId != expected.AccountId || fresh.StateJson == expected.StateJson) break;
            expected = fresh;
        }
        return null;
    }
}

public sealed partial class GameServer
{
    private async Task RestoreDungeonDeliveriesAsync(GameSession s)
    {
        if (s.Selected == null || s.Selected.AccountId != s.Account || s.SpecialRunKind != 0) return;
        var row = _store.RecoverInterruptedRaid(s.Selected, DateTimeOffset.UtcNow);
        if (row != null) ApplyTicketRow(s, row);
        await DeliverDungeonMailAsync(s);
    }

    private async Task DeliverDungeonMailAsync(GameSession s)
    {
        if (s.Selected == null || s.Selected.AccountId != s.Account ||
            !s.Selected.StateJson.Contains(CharStore.DungeonOutbox, StringComparison.Ordinal)) return;
        int character = s.Selected.Id;
        bool delivered = false;
        try
        {
            var mailbox = await EnsureAuctionStateAsync();
            await _auctionLock.WaitAsync();
            try
            {
                var row = s.Selected;
                if (row == null || row.Id != character || row.AccountId != s.Account) return;
                var state = JsonNode.Parse(row.StateJson)!.AsObject();
                if (state[CharStore.DungeonOutbox] is not JsonObject pending) return;
                foreach (var (key, node) in pending.ToArray())
                {
                    if (node is not JsonObject entry || entry["title"] is not JsonValue label ||
                        !label.TryGetValue<string>(out var title) || string.IsNullOrEmpty(title)) continue;
                    long[][] items;
                    try { items = entry["items"]?.Deserialize<long[][]>(); }
                    catch (JsonException) { continue; }
                    if (items is not { Length: >= 1 and <= 10 } ||
                        items.Any(i => i is not { Length: 2 } || i[0] <= 0 || i[1] <= 0)) continue;
                    if (!QueueThirdMail(mailbox, row, key, title, title,
                        items.Select(i => (i[0], i[1])).ToList())) break;
                    pending.Remove(key);
                    delivered = true;
                }
                if (!delivered) return;
                if (pending.Count == 0) state.Remove(CharStore.DungeonOutbox);
                var next = row with { StateJson = state.ToJsonString() };
                if (_store.CommitPartyStates([row], [next])) ApplyTicketRow(s, next);
            }
            finally { _auctionLock.Release(); }
            await AlarmMailboxAsync(character);
        }
        catch (Exception e)
        {
            // A failed mail service must not turn a committed clear into a second roll.
            _log.Write($"DIAG dungeon-mail-retry char={character} reason={e.GetType().Name}");
        }
    }
}
