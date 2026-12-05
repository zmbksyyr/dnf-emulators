using DfoServer.Game.Characters;
using DfoServer.Game.Inventory.Models;
using DfoServer.Game.Inventory.Services;
using DfoServer.Game.Joust;
using DfoServer.Game.Mailbox;
using DfoServer.GameWorld.Items;
using DfoServer.GameWorld.Joust;
using DfoServer.Infrastructure;
using DfoServer.Network.Builders;
using DfoServer.Network.Builders.Inventory;
using DfoServer.Network.Parsers;
using DfoServer.Network.Protocol;

namespace DfoServer.Network.Handlers;

internal sealed class JoustHandler(JoustCatalog? catalog, ItemCatalog? items = null, MailboxService? mailbox = null,
    ServerLog? log = null, TimeProvider? clock = null) : IGameCommandModule
{
    readonly TimeProvider clock = clock ?? TimeProvider.System;

    public void Register(GameCommandRegistry commands)
    {
        commands.Register(CmdPacketType.JOUST_INFO, InfoAsync, nameof(JoustHandler));
        commands.Register(CmdPacketType.JOUST_BETTING, BettingAsync, nameof(JoustHandler));
        commands.Register(CmdPacketType.JOUST_MATCH_HISTORY, HistoryAsync, nameof(JoustHandler));
    }

    async Task<CommandResult> InfoAsync(GameConnectionContext context, Packet packet)
    {
        if (catalog is null)
        {
            await context.Reply(CmdPacketType.JOUST_INFO, JoustPackets.InfoClosedAck(), "joust_info_closed");
            return CommandResult.Handled;
        }
        var now = clock.GetUtcNow();
        var timeline = JoustTimeline.At(now);
        await SettleIfDueAsync(context, timeline, now);
        // S4A21 抓包：窗口打开成功的查询不发ACK，直接推奖池+名单（先奖池后名单）。
        await PushOpeningAsync(context, now, timeline, includeState: false);
        return CommandResult.Handled;
    }

    async Task<CommandResult> BettingAsync(GameConnectionContext context, Packet packet)
    {
        if (catalog is null) return CommandResult.Handled;
        if (!JoustRequests.TryBetting(packet.Body, out byte knight, out uint slot, out uint amount))
        {
            await context.Reply(CmdPacketType.JOUST_BETTING, JoustPackets.BettingResult(false), "joust_betting_invalid");
            return CommandResult.Handled;
        }
        var character = context.Session.Selected;
        if (character is null) return CommandResult.Handled;
        var now = clock.GetUtcNow();
        var timeline = JoustTimeline.At(now);
        if (timeline.Phase != JoustPhase.Betting)
        {
            await context.Reply(CmdPacketType.JOUST_BETTING, JoustPackets.BettingResult(false), "joust_betting_closed");
            return CommandResult.Handled;
        }
        var sourceItemId = catalog.Config.Materials.Length > 0 ? catalog.Config.Materials[0] : JoustCatalog.KnightCoinId;
        var error = JoustLogic.CanBet(catalog, character.Joust, character.Level, timeline.Round, knight, amount, sourceItemId);
        if (error != JoustBetError.None)
        {
            log?.Write("joust_bet_rejected", new { Connection = context.Id, Character = character.Id, error });
            await context.Reply(CmdPacketType.JOUST_BETTING, JoustPackets.BettingResult(false), "joust_betting_rejected");
            return CommandResult.Handled;
        }
        // 先扣骑士币（库存计划在同一会话提交，材料不足在写库前拒绝），再落注单；币与注单同源同序不会出现扣币无注单。
        var beforeInventory = character.Inventory;
        var consume = context.Session.ConsumeJoustCoins(sourceItemId, amount, now);
        if (!consume.Accepted)
        {
            log?.Write("joust_bet_coin_missing", new { Connection = context.Id, Character = character.Id, item = sourceItemId, amount });
            await context.Reply(CmdPacketType.JOUST_BETTING, JoustPackets.BettingResult(false), "joust_betting_no_coin");
            return CommandResult.Handled;
        }
        var state = character.Joust.CommitBet(timeline.Round, knight, amount, sourceItemId, now.ToUnixTimeSeconds());
        try
        {
            character = context.Session.CommitJoustBet(state, now);
        }
        catch (Exception conflict) when (conflict is InvalidOperationException or InvalidDataException)
        {
            log?.Write("joust_bet_conflict", new { Connection = context.Id, Character = character.Id, reason = conflict.Message });
            await context.Reply(CmdPacketType.JOUST_BETTING, JoustPackets.BettingResult(false), "joust_betting_rejected");
            return CommandResult.Handled;
        }
        log?.Write("joust_bet", new { Connection = context.Id, Character = character.Id, knight, slot, amount, item = sourceItemId });
        await context.Reply(CmdPacketType.JOUST_BETTING, JoustPackets.BettingResult(true), "joust_bet");
        await PublishInventoryDeltaAsync(context, beforeInventory, character.Inventory);
        await PushOpeningAsync(context, now, timeline, includeState: false);
        return CommandResult.Handled;
    }

    async Task<CommandResult> HistoryAsync(GameConnectionContext context, Packet packet)
    {
        IReadOnlyList<(ushort Round, byte Champion, float Multiplier)> rounds;
        try { rounds = context.Session.ReadJoustRounds(500); }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { rounds = []; }
        await context.Reply(CmdPacketType.JOUST_MATCH_HISTORY,
            JoustPackets.HistoryResult(0, [.. rounds.Select(row => (row.Round, row.Champion, row.Multiplier))]), "joust_history");
        return CommandResult.Handled;
    }

    async Task SettleIfDueAsync(GameConnectionContext context, JoustTimeline timeline, DateTimeOffset now)
    {
        var character = context.Session.Selected;
        if (catalog is null || character is null || !character.Joust.Pending) return;
        var state = character.Joust;
        bool complete = state.Round != timeline.Round || timeline.Phase == JoustPhase.Settled;
        if (!complete) return;
        var tournament = JoustLogic.Tournament(catalog, state.Round);
        byte champion = tournament.Champion;
        try
        {
            character = context.Session.CommitJoustSettlement(champion, now);
        }
        catch (Exception conflict) when (conflict is InvalidOperationException or InvalidDataException)
        {
            log?.Write("joust_settle_deferred", new { Connection = context.Id, Character = character.Id, reason = conflict.Message });
            return;
        }
        long mailId = 0;
        uint payout = character.Joust.Payout;
        if (payout > 0) mailId = DeliverRewardMail(character, state.Round, champion, payout, now);
        log?.Write("joust_settled", new { Connection = context.Id, Character = character.Id, champion, payout, mail = mailId });
        if (mailId > 0)
        {
            context.Session.NotifyMailbox(character.Id, restoreOnTown: true);
        }
    }

    long DeliverRewardMail(Character character, ushort round, byte champion, uint payout, DateTimeOffset now)
    {
        if (items is null || mailbox is null) return 0;
        try
        {
            var template = items.Get(catalog!.Config.RewardItemId > 0 ? catalog.Config.RewardItemId : JoustCatalog.KnightCoinId);
            var prototype = InventoryRewardGrantService.Create(template, utcNow: now, upgrade: 0);
            if (prototype.IsStackable) prototype = prototype with { Value = checked((int)payout) };
            var slot = new InventorySlot(ItemSlotBoundService.List(template.Kind), ItemSlotBoundService.Range(template.Kind, 0).Start);
            var attachments = new[] { InventoryRewardGrantService.CreateItem(template, slot, prototype) };
            var recipient = mailbox.FindRecipient(character.Name);
            if (recipient is null) return 0;
            var rider = catalog.Rider(champion)?.Name ?? champion.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var delivered = mailbox.Deliver(new MailboxDelivery(
                $"event-joust:{round}:{character.Id}",
                recipient,
                "骑士马战大竞猜",
                $"第{round}期骑士马战大竞猜结算：支援的骑士[{rider}]夺冠，随信发放奖励。",
                0,
                [.. attachments],
                now.ToUnixTimeSeconds()));
            if (!delivered.Accepted)
            {
                log?.Write("joust_reward_mail_failed", new { Character = character.Id, round, payout, error = delivered.Error });
                return 0;
            }
            return delivered.MailId;
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or FileNotFoundException)
        {
            log?.Write("joust_reward_mail_failed", new { Character = character.Id, round, payout, error = error.Message });
            return 0;
        }
    }

    static async Task PublishInventoryDeltaAsync(GameConnectionContext context, InventorySnapshot before, InventorySnapshot after)
    {
        var changed = new List<InventorySlot>();
        foreach (var position in before.Items.Select(item => item.Position).Concat(after.Items.Select(item => item.Position)).Distinct())
        {
            var old = before.Find(position);
            var current = after.Find(position);
            if (old is null != current is null || !Equals(old?.Core, current?.Core)) changed.Add(position);
        }
        if (changed.Count == 0) return;
        foreach (var group in changed.GroupBy(slot => slot.List))
            await context.Notify(NotiPacketType.UPDATE_ITEM_LIST, InventoryPackets.Delta(after, group.Key, [.. group]), "joust_bet_coins");
    }

    async Task PushOpeningAsync(GameConnectionContext context, DateTimeOffset now, JoustTimeline timeline, bool includeState)
    {
        var character = context.Session.Selected;
        var ledgers = character is null ? [] : new[] { character.Joust };
        var opening = JoustLogic.Opening(catalog!, timeline.Round, ledgers);
        uint personal = character is not null && character.Joust.ActiveRound(timeline.Round) ? character.Joust.Amount : 0;
        // S4A21 抓包线序：状态 → 奖池 → 名单 → （赛程/回顾期）对阵。
        if (includeState)
            await context.Notify(NotiPacketType.JOUST_STATE, JoustPackets.State(timeline.Round, timeline.State), "joust_state");
        await context.Notify(NotiPacketType.JOUST_BETTING_INFO, JoustPackets.Pool(opening, personal), "joust_pool");
        await context.Notify(NotiPacketType.JOUST_INFO, JoustPackets.Roster(opening), "joust_roster");
        if (timeline.Racing && timeline.Stage >= 0)
        {
            var tournament = JoustLogic.Tournament(catalog!, timeline.Round);
            await context.Notify(NotiPacketType.JOUST_MATCH_RESULT, JoustPackets.Match(tournament, timeline.Stage), "joust_match");
        }
    }
}
