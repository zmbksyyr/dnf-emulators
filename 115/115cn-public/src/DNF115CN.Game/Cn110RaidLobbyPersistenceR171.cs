#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidRecruitment
{
    private readonly Dictionary<(long Account, long Character), ApplicationActor> lobbyActorsR171 = new();
    private readonly HashSet<(Guid Lobby, long Applicant, long Leader, long Connection, long Expires)>
        replayedApplicationsR171 = new();
    private bool lobbyPersistenceConfiguredR171;

    private async Task EnsureRaidLobbyR171Async(GameConnectionState connection, CancellationToken ct)
    {
        if (storage is null || connection.Session.AccountId is null ||
            connection.Session.SelectedCharacterId is null || connection.Disconnected.IsCancellationRequested)
            return;
        if (!lobbyPersistenceConfiguredR171)
        {
            raids.DurableMutationR171 = PersistRaidLobbyR171;
            lobbyPersistenceConfiguredR171 = true;
        }

        ApplicationActor actor = Actor(connection);
        lobbyActorsR171[(actor.Account, actor.Character)] = actor;
        Cn115RaidDirectory.Snapshot? snapshot = raids.Find(connection);
        if (snapshot is null)
        {
            byte[]? payload = storage.FindRaidLobbyR171(actor.Account, actor.Character);
            if (payload is not null)
            {
                try
                {
                    Cn110RaidLobbyR171? saved = JsonSerializer.Deserialize<Cn110RaidLobbyR171>(payload);
                    if (saved is not null)
                        snapshot = raids.RestoreLobbyR171(saved, connection, Clock.GetUtcNow(), TimeSpan.FromMinutes(5));
                }
                catch (JsonException)
                {
                    snapshot = null;
                }
                if (snapshot is null)
                    storage.CloseStaleRaidLobbiesR1737(actor.Account, actor.Character);
            }
        }
        if (snapshot is { RunId: null })
            await RestoreApplicationsR171Async(snapshot, ct);

        foreach (((long Account, long Character) key, ApplicationActor cached) in lobbyActorsR171.ToArray())
            if (!Current(cached)) lobbyActorsR171.Remove(key);
    }

    private void PersistRaidLobbyR171(uint key, Cn115RaidDirectory.Snapshot? snapshot)
    {
        if (storage is null)
            return;
        if (snapshot is null)
        {
            storage.CloseRaidLobbyKeyR171(key);
            return;
        }
        if (snapshot.RunId is not null)
        {
            storage.CloseRaidLobbyR171(snapshot.LobbyR171);
            return;
        }
        Cn115RaidDirectory.Snapshot? current = raids.Find(key);
        if (current is null || current.LobbyR171 != snapshot.LobbyR171 || current.RunId is not null)
        {
            storage.CloseRaidLobbyR171(snapshot.LobbyR171);
            return;
        }
        Cn110RaidLobbyR171 durable = raids.DurableLobbyR171(snapshot);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(durable);
        if (!storage.SaveRaidLobbyR171(durable.Lobby, payload,
                durable.Members.Select(member => (member.Account, member.Character)).ToArray()))
        {
            log.Write(DNF115CN.Game.Diagnostics.ProtocolLogLevel.Warn, "RAID",
                $"Raid lobby persistence skipped stale or conflicting roster key={key} lobby={durable.Lobby:N} members={durable.Members.Length}");
            storage.CloseRaidLobbyR171(durable.Lobby);
        }
    }

    private void PersistApplicationR171(Application application, byte[] identity)
    {
        if (storage is null) return;
        Cn115RaidDirectory.Snapshot? lobby = raids.Find(application.Raid);
        if (lobby is null || lobby.RunId is not null) return;
        var saved = new Cn110RaidApplicationR171(
            application.Applicant.Account, application.Applicant.Character,
            application.Leader.Account, application.Leader.Character,
            application.Profile.ToArray(), application.Expires.ToUnixTimeMilliseconds(), identity.ToArray());
        if (!storage.SaveRaidApplicationR171(lobby.LobbyR171, saved))
        {
            PersistRaidLobbyR171(lobby.Key, lobby);
            if (!storage.SaveRaidApplicationR171(lobby.LobbyR171, saved))
                throw new InvalidDataException("Raid application persistence rejected stale lobby");
        }
    }

    private void RemoveApplicationR171(Application application)
    {
        if (storage is null) return;
        Cn115RaidDirectory.Snapshot? lobby = raids.Find(application.Raid);
        if (lobby is not null)
            storage.RemoveRaidApplicationR171(lobby.LobbyR171, application.Applicant.Character);
        replayedApplicationsR171.RemoveWhere(key =>
            key.Lobby == lobby?.LobbyR171 && key.Applicant == application.Applicant.Character);
    }

    private async Task RestoreApplicationsR171Async(Cn115RaidDirectory.Snapshot lobby, CancellationToken ct)
    {
        if (storage is null) return;
        foreach (Cn110RaidApplicationR171 saved in storage.RaidApplicationsR171(lobby.LobbyR171))
        {
            DateTimeOffset expires = DateTimeOffset.FromUnixTimeMilliseconds(saved.ExpiresUnixMilliseconds);
            if (expires <= Clock.GetUtcNow())
            {
                storage.RemoveRaidApplicationR171(lobby.LobbyR171, saved.ApplicantCharacter);
                continue;
            }
            if (applications.TryGetValue((lobby.Key, saved.ApplicantCharacter), out Application? existing) &&
                Current(existing.Leader) && Current(existing.Applicant))
                continue;
            if (!lobbyActorsR171.TryGetValue((saved.ApplicantAccount, saved.ApplicantCharacter), out ApplicationActor? applicant) ||
                !lobbyActorsR171.TryGetValue((saved.LeaderAccount, saved.LeaderCharacter), out ApplicationActor? leader) ||
                !Current(applicant) || !Current(leader) || lobby.Leader != saved.LeaderCharacter ||
                raids.Find(leader.Connection)?.LobbyR171 != lobby.LobbyR171 ||
                raids.Contains(saved.ApplicantAccount, saved.ApplicantCharacter))
                continue;

            var restored = new Application(applicant, leader, lobby.Key, saved.Profile.ToArray(), expires);
            applications[(lobby.Key, saved.ApplicantCharacter)] = restored;
            var replay = (lobby.LobbyR171, saved.ApplicantCharacter, saved.LeaderCharacter,
                leader.Connection.ConnectionId, saved.ExpiresUnixMilliseconds);
            if (replayedApplicationsR171.Add(replay))
            {
                try
                {
                    await Send(leader.Connection, 0, 745, saved.Profile, ct);
                }
                catch (Exception ex) when (ex is IOException ||
                    ex is OperationCanceledException && !ct.IsCancellationRequested)
                {
                    replayedApplicationsR171.Remove(replay);
                }
            }
        }
    }
}
