#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    public Cn110OrdinaryTerminalStoreR270? OrdinaryTerminalStoreR270 { get; set; }

    private async Task FinalizeOrdinaryTerminalR270Async(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run, CancellationToken ct)
    {
        Cn110OrdinaryTerminalStoreR270? store = OrdinaryTerminalStoreR270;
        string? kind = OrdinaryTerminalKindR270(run);
        if (store == null || kind == null) return;

        int progress = kind switch
        {
            "boost-up" => Training?.State(character)?.Step ?? run.Visited.Count,
            "tournament" => run.Tournament?.CompletedRounds ?? 0,
            _ => run.Visited.Count
        };
        int outcome = run.Clear && run.Settled ? 0 : run.Life?.Dead == true ? 1 : 2;
        bool delivered = outcome == 0;
        var receipt = new Cn110OrdinaryTerminalStoreR270.Receipt(
            run.RunId, character.AccountId, character.Id, kind, OrdinaryTerminalRulesR270(run.Profile, kind),
            run.Profile.Id, run.Profile.Difficulty, run.Profile.Quest, outcome,
            run.Room, run.Layer, progress, Clock.GetUtcNow().ToUnixTimeMilliseconds(), delivered);
        try
        {
            store.Save(receipt);
            if (!delivered)
            {
                Cn110DungeonDeliveryStampR480 owner =
                    CaptureDungeonDeliveryR480(connection, character, receipt.RunId);
                await Send(connection, 0, 488, Cn110RaidWave3.Notice(OrdinaryTerminalNoticeR270(receipt)), ct);
                if (OwnsDungeonDeliveryR480(connection, character, owner, run))
                    store.Acknowledge(character.AccountId, character.Id, run.RunId);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "DUNGEON",
                "R270 terminal receipt retained for retry: " + ex.Message, connection.ConnectionId);
        }
    }

    private async Task ReplayPendingOrdinaryTerminalR270Async(
        GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        Cn110OrdinaryTerminalStoreR270.Receipt? receipt =
            OrdinaryTerminalStoreR270?.Pending(character.AccountId, character.Id);
        if (receipt == null) return;
        Cn110DungeonDeliveryStampR480 owner =
            CaptureDungeonDeliveryR480(connection, character, receipt.RunId);
        await Send(connection, 0, 488, Cn110RaidWave3.Notice(OrdinaryTerminalNoticeR270(receipt)), ct);
        if (OwnsDungeonDeliveryR480(connection, character, owner))
            OrdinaryTerminalStoreR270!.Acknowledge(character.AccountId, character.Id, receipt.RunId);
    }

    private static string? OrdinaryTerminalKindR270(QuestAdventureState run)
    {
        if (run.Profile.IsBoostUpTraining) return "boost-up";
        if (run.Tournament != null || run.Profile.Tournament != null) return "tournament";
        if (run.Profile.Quest != 0) return "quest";
        return null;
    }

    private static string OrdinaryTerminalRulesR270(QuestAdventureProfile profile, string kind)
    {
        string source = $"cn110-ordinary-terminal-r270/{kind}/{profile.Id}/{profile.Difficulty}/{profile.Quest}/" +
            $"{profile.IsBoostUpTraining}/{profile.InfoHex}/{profile.ResultHex}/{profile.RewardsHex}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    }

    private static string OrdinaryTerminalNoticeR270(Cn110OrdinaryTerminalStoreR270.Receipt receipt)
    {
        string content = receipt.Kind switch
        {
            "boost-up" => "成长加速训练",
            "tournament" => "挑战赛/大会",
            _ => "任务副本"
        };
        string outcome = receipt.Outcome == 1 ? "失败退出" : receipt.Outcome == 2 ? "主动退出" : "完成";
        return $"{content}{outcome}：副本 {receipt.Dungeon}，进度 {receipt.Progress}。可重新进入开始新一轮。";
    }
}
