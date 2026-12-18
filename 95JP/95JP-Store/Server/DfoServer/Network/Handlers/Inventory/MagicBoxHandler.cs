using DfoServer.Game.Inventory.Models;
using DfoServer.Game.Inventory.Services;
using DfoServer.Game.Session;
using DfoServer.GameWorld.Items;
using DfoServer.Infrastructure;
using DfoServer.Network.Builders.Inventory;
using DfoServer.Network.Parsers.Inventory;
using DfoServer.Network.Projection.Inventory;
using DfoServer.Network.Protocol;

namespace DfoServer.Network.Handlers.Inventory;

internal sealed class MagicBoxHandler(InventoryMagicBoxService magicBox, InventoryProjection projection,
    ItemCatalog items, OnlineSessionDirectory? online = null, ServerLog? log = null) : IGameCommandModule
{
    public void Register(GameCommandRegistry commands)
    {
        commands.Register(CmdPacketType.USE_RANDOMBOX_ITEM, HandleSingle, nameof(MagicBoxHandler));
        commands.Register(CmdPacketType.USE_RANDOMBOX_ITEM_EXPAND, HandleExpand, nameof(MagicBoxHandler));
    }

    async Task<CommandResult> HandleSingle(GameConnectionContext context, Packet packet) =>
        await Handle(context, packet, false);

    async Task<CommandResult> HandleExpand(GameConnectionContext context, Packet packet) =>
        await Handle(context, packet, true);

    async Task<CommandResult> Handle(GameConnectionContext context, Packet packet, bool expand)
    {
        MagicBoxOpenRequest request;
        try
        {
            request = expand ? MagicBoxRequests.Expand(packet.Body) : MagicBoxRequests.Single(packet.Body);
        }
        catch (InvalidDataException)
        {
            await context.Reply(CmdPacketType.USE_RANDOMBOX_ITEM, MagicBoxPackets.Failure(), "magic_box_malformed");
            return CommandResult.Handled;
        }
        MagicBoxReceipt? receipt = null;
        var selected = context.Owner.Execute(() => context.Session.Selected);
        int sourceId = selected?.Inventory.Find(request.BoxSlot)?.Core.ItemId ?? 0;
        var result = context.Activity?.BlocksTownActions == true || context.Session.Strongway2019BlocksTownActions ? InventoryResult.Reject(19) :
            context.Session.PlanAndCommitBooster(character => ReferenceEquals(character, selected)
                ? magicBox.Open(character, request, out receipt) : InventoryResult.Reject(19), magicBox.UsePlaces(sourceId), sourceId);
        bool seriaBatch = expand && receipt?.BoxItemId == 2682272;
        CmdPacketType responseOpcode = seriaBatch ? CmdPacketType.USE_RANDOMBOX_ITEM_EXPAND : CmdPacketType.USE_RANDOMBOX_ITEM;
        byte[] response = !result.Accepted || receipt is null ? MagicBoxPackets.Failure() :
            seriaBatch ? MagicBoxPackets.OpenedSeriaExpand(receipt) : MagicBoxPackets.OpenedSingle(receipt);
        await context.Reply(responseOpcode, response, result.Accepted ? "magic_box_opened" : "magic_box_rejected");
        await projection.RefreshAsync(context, result);
        PublishAnnouncements(context, result, receipt);
        return CommandResult.Handled;
    }

    internal void PublishAnnouncements(GameConnectionContext context, InventoryResult result, MagicBoxReceipt? receipt)
    {
        if (!result.Accepted || result.Receipt is not { } committed || receipt is not { BroadcastRewards.Count: > 0 } ||
            online is null || string.IsNullOrWhiteSpace(committed.Character.Name))
            return;
        byte server = context.Channel.ServerIndex;
        if (context.Session.CaptureServerBroadcastGuard(server, committed) is not { } current) return;
        string boxName = NoticeName(receipt.BoxItemId) ?? "礼盒";
        foreach (int itemId in receipt.BroadcastRewards)
        {
            if (NoticeName(itemId) is not { } rewardName)
            {
                log?.Write("magic_box_announcement_skipped", new { receipt.BoxItemId, ItemId = itemId });
                continue;
            }
            byte[] body = MagicBoxPackets.Announcement(committed.Character.Name, boxName, rewardName);
            int recipients = online.PostServerGroup(server, (ushort)NotiPacketType.SERVER_NOTICE_MESSAGE, body,
                "magic_box_announcement", current);
            log?.Write("magic_box_announcement", new { Connection = context.Id, Character = committed.Character.Id,
                Server = server, receipt.BoxItemId, ItemId = itemId, Recipients = recipients,
                Revision = committed.Character.Revision });
        }
    }

    // 发奖已经提交。单个资源缺失、无有效名称或无法编码时，后面的公告继续发送。
    string? NoticeName(int id)
    {
        try
        {
            if (!items.TryGet(id, out var template)) return null;
            string? name = template.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Equals("NONE", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("[NONE]", StringComparison.OrdinalIgnoreCase) || name.Any(char.IsControl)) return null;
            _ = DfoServer.Game.Characters.CharacterName.Encoding.GetByteCount(name);
            return name;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or KeyNotFoundException or
            ArgumentException or FormatException or OverflowException or InvalidOperationException)
        {
            log?.Write("magic_box_notice_name_failed", new { ItemId = id, Reason = error.GetType().Name });
            return null;
        }
    }
}
