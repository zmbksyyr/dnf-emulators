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
    public Cn110AdventureTerminalStoreR278? AdventureTerminalStoreR278 { get; set; }

    private async Task FinalizeAdventureTerminalR278Async(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run, CancellationToken ct)
    {
        Cn110AdventureTerminalStoreR278? store = AdventureTerminalStoreR278;
        (string Kind, int Disposition)? classification = AdventureTerminalClassR278(run);
        if (store == null || classification == null || run.Clear || run.Settled) return;

        int outcome = run.Life?.Dead == true ? 1 : 2;
        var receipt = new Cn110AdventureTerminalStoreR278.Receipt(
            run.RunId, character.AccountId, character.Id, classification.Value.Kind,
            AdventureTerminalRulesR278(run.Profile, classification.Value.Kind),
            run.Profile.Id, run.Profile.Difficulty, outcome, classification.Value.Disposition,
            run.Room, run.Layer, Clock.GetUtcNow().ToUnixTimeMilliseconds(), false);
        try
        {
            store.Save(receipt);
            Cn110DungeonDeliveryStampR480 owner =
                CaptureDungeonDeliveryR480(connection, character, receipt.RunId);
            await Send(connection, 0, 488, Cn110RaidWave3.Notice(AdventureTerminalNoticeR278(receipt)), ct);
            if (OwnsDungeonDeliveryR480(connection, character, owner, run))
                store.Acknowledge(character.AccountId, character.Id, run.RunId);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "DUNGEON",
                "R278 terminal receipt retained for retry: " + ex.Message, connection.ConnectionId);
        }
    }

    private async Task ReplayPendingAdventureTerminalR278Async(
        GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        Cn110AdventureTerminalStoreR278.Receipt? receipt =
            AdventureTerminalStoreR278?.Pending(character.AccountId, character.Id);
        if (receipt == null) return;
        Cn110DungeonDeliveryStampR480 owner =
            CaptureDungeonDeliveryR480(connection, character, receipt.RunId);
        await Send(connection, 0, 488, Cn110RaidWave3.Notice(AdventureTerminalNoticeR278(receipt)), ct);
        if (OwnsDungeonDeliveryR480(connection, character, owner))
            AdventureTerminalStoreR278!.Acknowledge(character.AccountId, character.Id, receipt.RunId);
    }

    private static (string Kind, int Disposition)? AdventureTerminalClassR278(QuestAdventureState run)
    {
        // R270 owns quests, BoostUp and tournament; R262 owns the three special-rule contents.
        if (run.Profile.Quest != 0 || run.Profile.IsBoostUpTraining || run.Tournament != null ||
            run.Profile.Tournament != null || Cn110SpecialSharedRunsR118.TryGetValue(run, out _))
            return null;
        if (run.Profile.IsWeiyang || run.Profile.IsTrainingRoom) return null;

        bool paid = Cn110PaidOrdinaryEntriesR104.TryGetValue(run, out _) ||
            Cn110PaidDungeonPersistenceR159.TryGetValue(run, out _) ||
            run.LegacyHell != null || run.Wisdom != null || run.ParadoxBattle != null || run.Subjugation != null;
        if (paid) return ("paid", 1); // admission was already committed; existing rules do not refund on op 42
        return Cn110OrdinaryEntriesR98.TryGetValue(run, out _) ? ("ordinary", 0) : null;
    }

    private static string AdventureTerminalRulesR278(QuestAdventureProfile profile, string kind)
    {
        string source = $"cn110-adventure-terminal-r278/{kind}/{profile.Id}/{profile.Difficulty}/" +
            $"{profile.InfoHex}/{profile.ResultHex}/{profile.RewardsHex}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    }

    private static string AdventureTerminalNoticeR278(Cn110AdventureTerminalStoreR278.Receipt receipt)
    {
        string result = receipt.Outcome == 1 ? "未通关死亡" : "主动放弃";
        string resources = receipt.Disposition == 1
            ? "入场资源已按原规则提交，不重复扣除，也不额外退还。"
            : "本次没有付费入场资源，不涉及退还。";
        return $"副本 {receipt.Dungeon} {result}。{resources}";
    }
}
