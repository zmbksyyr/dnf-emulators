#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task RecordSpecialSettlementR262Async(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run, CancellationToken ct)
    {
        await PersistSpecialTerminalR262Async(connection, character, run, delivered: true, notify: false, ct);
    }

    private async Task FinalizeSpecialExitR262Async(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run, CancellationToken ct)
    {
        if (Cn110SpecialRuleRunsR143.TryGetValue(run, out Cn110SpecialRuleStateR143? state) &&
            state.ChannelType == 101 &&
            !run.Settled && !run.Clear && !state.Failed &&
            Clock.GetLocalNow() < state.Deadline)
        {
            // Moon Lake retreat keeps the R151 checkpoint open within the 300s resume window
            // so the party/player can re-enter from the waiting area without re-paying fatigue.
            PersistSpecialRulesR151(run);
            return;
        }
        FreezeSpecialRulesR143(run);
        await PersistSpecialTerminalR262Async(connection, character, run,
            delivered: run.Settled, notify: !run.Settled, ct);
        CloseSpecialRulesR151(run);
    }

    private async Task PersistSpecialTerminalR262Async(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run,
        bool delivered, bool notify, CancellationToken ct)
    {
        SqliteSpecialDungeonStore? store = SpecialRuleStoreR151;
        if (store == null ||
            !Cn110SpecialRulePersistenceR151.TryGetValue(run, out Cn110SpecialRulePersistenceBindingR151? binding) ||
            !TrySpecialRuleSnapshotR143(run, out Cn110SpecialRuleSnapshotR143? snapshot) || snapshot == null)
            return;

        int outcome = snapshot.Clear && snapshot.Settled && !snapshot.Failed && !snapshot.TimedOut
            ? 0 : snapshot.TimedOut ? 1 : snapshot.Failed ? 2 : 3;
        var receipt = new SqliteSpecialDungeonStore.SpecialTerminalR262(
            run.RunId, character.AccountId, character.Id, binding.Content["cn110-rule:".Length..],
            binding.RulesHash, run.Profile.Id, run.Profile.Difficulty, run.Profile.IsPractice,
            outcome, run.Room, run.Layer, snapshot.Stage, snapshot.Revives,
            snapshot.Deadline.ToUnixTimeMilliseconds(), snapshot.FrozenAt.ToUnixTimeMilliseconds(), delivered);
        try
        {
            store.SaveSpecialTerminalR262(receipt);
            if (notify)
            {
                Cn110DungeonDeliveryStampR480 owner =
                    CaptureDungeonDeliveryR480(connection, character, receipt.RunId);
                await Send(connection, 0, 488, Cn110RaidWave3.Notice(SpecialTerminalNoticeR262(receipt)), ct);
                if (OwnsDungeonDeliveryR480(connection, character, owner, run))
                    store.AcknowledgeSpecialTerminalR262(character.AccountId, character.Id, run.RunId);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "SPECIAL",
                "R262 terminal receipt retained for retry: " + ex.Message, connection.ConnectionId);
        }
    }

    private async Task ReplayPendingSpecialTerminalR262Async(
        GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        SqliteSpecialDungeonStore.SpecialTerminalR262? receipt =
            SpecialRuleStoreR151?.PendingSpecialTerminalR262(character.AccountId, character.Id);
        if (receipt == null) return;
        Cn110DungeonDeliveryStampR480 owner =
            CaptureDungeonDeliveryR480(connection, character, receipt.RunId);
        await Send(connection, 0, 488, Cn110RaidWave3.Notice(SpecialTerminalNoticeR262(receipt)), ct);
        if (OwnsDungeonDeliveryR480(connection, character, owner))
            SpecialRuleStoreR151!.AcknowledgeSpecialTerminalR262(
                character.AccountId, character.Id, receipt.RunId);
    }

    private static string SpecialTerminalNoticeR262(SqliteSpecialDungeonStore.SpecialTerminalR262 receipt)
    {
        string content = receipt.Content switch
        {
            "moon-lake" => "沉月湖",
            "final-trial" => "最后的试炼",
            "ember-resistance" => "余烬之抵抗",
            _ => "世界领主感染地"
        };
        string outcome = receipt.Outcome switch
        {
            0 => "完成",
            1 => "超时退出",
            2 => "失败退出",
            _ => "主动退出"
        };
        return $"{content}{outcome}：阶段 {receipt.Stage}，复活 {receipt.Revives} 次。可重新进入开始新一轮。";
    }
}
