#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Mission = DNF115CN.Game.Protocol.PvfBuliangrenMissionCatalog.Mission;
using StateWire = DNF115CN.Protocol.Game.BuliangrenStateNotificationCn115;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ActivityEvents
{
    public PvfBuliangrenMissionCatalog? Buliangren { get; init; }
    private const int MissionEvent = PvfBuliangrenMissionCatalog.EventId;
    private const string MissionEdition = "buliangren-login-v1:" + PvfBuliangrenMissionCatalog.RequiredRawSha256;

    // [SERVER_POLICY] A selected character proves one account login per game day.
    // Use the same timezone, reset hour and Thursday boundary as the activity service.
    // A claim request never proves a stage play or a collection.
    private static readonly JsonSerializerOptions BuliangrenJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false
    };

    internal sealed record BuliangrenProgress(
        [property: JsonRequired] DateOnly LastLogin,
        [property: JsonRequired] int WeeklyLogins,
        [property: JsonRequired] bool DailyClaimed,
        [property: JsonRequired] bool WeeklyClaimed)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extensions { get; init; }

        internal BuliangrenProgress Visit(DateOnly day)
        {
            if (LastLogin == default || LastLogin > day || WeeklyLogins is < 1 or > 7 ||
                WeeklyLogins > LastLogin.DayNumber - WeekStart(LastLogin).DayNumber + 1)
                throw new InvalidDataException("Invalid ACT2718 login history");
            if (LastLogin == day) return this;
            bool sameWeek = WeekStart(day) == WeekStart(LastLogin);
            return this with
            {
                LastLogin = day,
                WeeklyLogins = sameWeek ? WeeklyLogins + 1 : 1,
                DailyClaimed = false,
                WeeklyClaimed = sameWeek && WeeklyClaimed
            };
        }

        internal StateWire.MissionRow Row(Mission mission)
        {
            if (mission.Type != "Daily Login" || mission.Group is not (0 or 1)) return default;
            int count = Math.Min(mission.Goal, mission.Group == 0 ? 1 : WeeklyLogins);
            bool claimed = mission.Group == 0 ? DailyClaimed : WeeklyClaimed;
            // [SERVER_POLICY] Current UI consumers: CurCount, Btn_Get, Cover_Complete.
            return new(count, (byte)(!claimed && count >= mission.Goal ? 1 : 0), (byte)(claimed ? 1 : 0));
        }

        internal byte[] Project(PvfBuliangrenMissionCatalog catalog)
        {
            StateWire.MissionRow[][] rows = [new StateWire.MissionRow[2], new StateWire.MissionRow[2], new StateWire.MissionRow[10]];
            foreach (Mission mission in catalog.Missions) rows[mission.Group][mission.Id] = Row(mission);
            // [SERVER_POLICY] No stage state is asserted. The unclassified 46 bytes
            // are neutral; only the cipher dispatch adds transport padding.
            return StateWire.BuildProjected(new(new byte[46], rows[0], rows[1], rows[2]));
        }
    }

    private static BuliangrenProgress? ReadBuliangrenProgress(string state)
    {
        using var document = JsonDocument.Parse(state);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Invalid ACT2718 login history object");
        var properties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in document.RootElement.EnumerateObject())
            if (!properties.Add(property.Name))
                throw new InvalidDataException("Duplicate ACT2718 login history field");
        return JsonSerializer.Deserialize<BuliangrenProgress>(state, BuliangrenJson);
    }
    private (BuliangrenProgress State, long Revision) VisitBuliangren(long account, long now)
    {
        DateOnly day = Day(now);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            ActivityEventRecord? record = store.Find(account, MissionEvent);
            // A legacy idx receipt has no group. Never silently convert it or
            // overwrite a different edition, which could grant the same mail twice.
            if (record != null && record.Edition != MissionEdition)
                throw new InvalidDataException("ACT2718 requires explicit edition reconciliation");
            BuliangrenProgress? old = record == null ? null :
                ReadBuliangrenProgress(record.State)
                ?? throw new InvalidDataException("Missing ACT2718 login history");
            var state = old?.Visit(day) ?? new BuliangrenProgress(day, 1, false, false);
            long revision = record?.Revision ?? 0;
            if (state == old) return (state, revision);
            if (store.Save(account, MissionEvent, MissionEdition, revision, JsonSerializer.Serialize(state, Json), now))
                return (state, revision + 1);
        }
        throw new InvalidDataException("Concurrent ACT2718 login updates");
    }

    private Task SendMissionStateAsync(GameConnectionState connection, BuliangrenProgress state,
        PvfBuliangrenMissionCatalog catalog, CancellationToken ct) =>
        SendAsync(connection, StateWire.Notification, state.Project(catalog), "CN115 ACT2718 mission state", ct);

    private async Task SendBuliangrenLoginAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        if (Buliangren is not { } catalog || !IsActive(MissionEvent) ||
            connection.Session.State != SessionState.CharacterSelected ||
            connection.Session.AccountId != character.AccountId || connection.Session.SelectedCharacterId != character.Id)
            return;
        BuliangrenProgress state;
        try { (state, _) = VisitBuliangren(character.AccountId, Now); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            log.Write(ProtocolLogLevel.Warn, "ACT2718-MISSION", $"login state unavailable: {ex.GetType().Name}", connection.ConnectionId);
            return;
        }
        await SendMissionStateAsync(connection, state, catalog, ct);
    }

    private async Task HandleBuliangrenAsync(GameConnectionState connection, ActivityEventCn115.Command command, CancellationToken ct)
    {
        const ushort opcode = ActivityEventCn115.RewardCommand;
        if (Buliangren is not { } catalog || !IsActive(MissionEvent) ||
            !catalog.TryResolve(opcode, command, out Mission? mission) || mission == null ||
            connection.Session.State != SessionState.CharacterSelected ||
            connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character ||
            characters.Find(account, character) == null)
        {
            log.Write(ProtocolLogLevel.Info, "ACT2718-MISSION", "rejected: identity, session or catalog", connection.ConnectionId);
            await ReplyAsync(connection, MissionEvent, ActivityClaimStatus.Conflict, [], ct);
            return;
        }

        long now = Now;
        var (state, revision) = VisitBuliangren(account, now);
        var row = state.Row(mission);
        var status = ActivityClaimStatus.Conflict;
        if (row.Raw4 == 1)
        {
            // [SERVER_POLICY] Per-account per-period receipts include both request
            // dimensions. The store commits mail, state and receipt in one transaction.
            bool daily = mission.Group == 0;
            string period = Key(daily ? state.LastLogin : WeekStart(state.LastLogin));
            string key = FormattableString.Invariant($"mission:{mission.Group + 1}:{mission.Id}:{period}");
            ActivityRewardItem[] items = [new(mission.RewardItem, mission.RewardCount)];
            ActivityRewardMail? mail = Mail(account, MissionEvent, MissionEdition, key, "不良人", items);
            if (mail != null)
            {
                var next = daily ? state with { DailyClaimed = true } : state with { WeeklyClaimed = true };
                status = store.Claim(account, character, MissionEvent, MissionEdition, revision,
                    JsonSerializer.Serialize(next, Json), key, Fingerprint(MissionEvent, MissionEdition, key, items), mail, now);
                if (status == ActivityClaimStatus.Applied) state = next;
                if (status is ActivityClaimStatus.Stale or ActivityClaimStatus.Replayed)
                {
                    (state, _) = VisitBuliangren(account, Now);
                    status = ActivityClaimStatus.Conflict;
                }
            }
        }
        log.Write(ProtocolLogLevel.Info, "ACT2718-MISSION",
            $"group={mission.Group + 1} id={mission.Id} count={row.RawValue} goal={mission.Goal} result={status}", connection.ConnectionId);
        // [SERVER_POLICY] Echo the proven mission identity in the first two of
        // the ten callback words; never accept an item/count from the request.
        await ReplyAsync(connection, MissionEvent, status, [(uint)mission.Id, (uint)(mission.Group + 1)], ct);
        await SendMissionStateAsync(connection, state, catalog, ct);
    }
}
