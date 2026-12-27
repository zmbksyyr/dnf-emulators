#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol
{

public sealed record Cn110PartyModerationCommandR123(string Verb, long Target)
{
    public static Cn110PartyModerationCommandR123? Parse(byte[] title)
    {
        if (!title.AsSpan().StartsWith("#party "u8) || title.Length > 48 ||
            title.Any(b => b < 32 || b > 126)) return null;
        string[] fields = Encoding.ASCII.GetString(title).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 3 || fields[0] != "#party" ||
            (fields[1] != "leader" && fields[1] != "kick") ||
            !long.TryParse(fields[2], out long target) || target <= 0) return null;
        return new(fields[1], target);
    }
}

public sealed partial class Cn115PartyDirectory
{
    public sealed record ModerationR123(Snapshot Before, Snapshot After, Member? Removed, string Notice);
    private sealed record ModerationReceiptR123(byte[] Identity, Cn110PartyModerationCommandR123 Command,
        ushort Party, Member? Removed, string Notice);
    private readonly Dictionary<(long Connection, long Character, ushort Sequence), ModerationReceiptR123>
        moderationReceiptsR123 = new();

    internal ModerationR123 ModerateR123(GameConnectionState actor,
        Cn110PartyModerationCommandR123 command, ushort sequence, byte[] identity)
    {
        using (gate.EnterScope())
        {
            RequireIdentity(actor, out _, out long actorCharacter);
            var key = (actor.ConnectionId, actorCharacter, sequence);
            if (moderationReceiptsR123.TryGetValue(key, out ModerationReceiptR123? replay))
            {
                if (!replay.Identity.AsSpan().SequenceEqual(identity) || replay.Command != command)
                    throw new InvalidDataException("Party moderation request key reused");
                Party current = Required(actor);
                if (current.Id != replay.Party || current.RunId != null || current.Closing)
                    throw new InvalidDataException("Party moderation belongs to a departed roster");
                Snapshot now = current.Capture();
                return new(now, now, replay.Removed, replay.Notice);
            }

            Party party = Required(actor);
            RequireLeader(party, actor);
            if (party.Options.Mode != 0 || party.RunId != null || party.Closing ||
                party.Members.Any(m => m.Connection != null &&
                    (!Owns(m, m.Connection) || m.Connection.QuestAdventure != null || m.Connection.QuestDungeonMenu ||
                     m.Connection.Cn115ServerNo != party.Server || m.Connection.Cn115ChannelNo != party.Channel)))
                throw new InvalidDataException("Ordinary town party required");

            Member target = party.Members.SingleOrDefault(m => m.Character == command.Target)
                ?? throw new InvalidDataException("Party target is not a current member");
            if (target.Character == actorCharacter)
                throw new InvalidDataException("Party leader cannot target itself");

            Snapshot before = party.Capture();
            Member? removed = null;
            string notice;
            if (command.Verb == "leader")
            {
                if (!Owns(target, target.Connection))
                    throw new InvalidDataException("New leader must own a live town connection");
                party.Leader = target.Character;
                party.Invitations.Clear();
                notice = $"队长已转交给角色 {target.Character}。";
            }
            else if (command.Verb == "kick")
            {
                removed = target;
                party.Members.Remove(target);
                if (companionOwnersR121.ContainsKey(target.Character)) companionOwnersR121.Remove(target.Character);
                party.Invitations.Clear();
                notice = $"已将角色 {target.Character} 移出队伍。";
            }
            else throw new InvalidDataException("Unknown party moderation command");
            party.SettingsRevision++;
            Snapshot after = party.Capture();
            moderationReceiptsR123.Add(key, new(identity.ToArray(), command, party.Id, removed, notice));
            return new(before, after, removed, notice);
        }
    }

    private void PruneModerationReceiptsR123(IReadOnlySet<long> activeConnections)
    {
        foreach (var key in moderationReceiptsR123.Keys
                     .Where(k => !activeConnections.Contains(k.Connection)).ToArray())
            moderationReceiptsR123.Remove(key);
    }
}

}

namespace DNF115CN.Game.Protocol.Handlers
{

public sealed partial class Cn115PartyCreateHandler
{
    private sealed class RemovalDeliveryR123(Cn115PartyDirectory.Member member,
        Cn115PartyDirectory.Snapshot before)
    {
        public Cn115PartyDirectory.Member Member { get; } = member;
        public Cn115PartyDirectory.Snapshot Before { get; } = before;
    }

    private readonly Dictionary<long, RemovalDeliveryR123> moderationRemovalR123 = new();

    private async Task DeliverModerationRemovalR123Async(Cn115PartyDirectory.Member member,
        Cn115PartyDirectory.Snapshot before, CancellationToken ct)
    {
        if (member.Connection == null) return;
        moderationRemovalR123[member.Connection.ConnectionId] = new(member, before);
        await ReconcileModerationR123Async(ct);
    }

    private async Task ReconcileModerationR123Async(CancellationToken ct)
    {
        foreach (var pair in moderationRemovalR123.ToArray())
        {
            var pending = pair.Value;
            GameConnectionState c = pending.Member.Connection!;
            if (c.Disconnected.IsCancellationRequested || c.StreamBroken ||
                pending.Member.Identity is not { } identity || !c.Session.Owns(identity) ||
                c.Session.AccountId != pending.Member.Account ||
                c.Session.SelectedCharacterId != pending.Member.Character || parties.Find(c) != null)
            {
                moderationRemovalR123.Remove(pair.Key);
                continue;
            }
            try
            {
                byte[] body = new byte[16];
                PartyCn115.EncodeDisband(pending.Before.Id, pending.Before.Server, pending.Before.Channel)
                    .CopyTo(body, 0);
                await c.Sink.SendAsync(GamePacketCn115.Seal(0, 9,
                    Cn115PacketCipher.Transform(c.Cn115KeyMaterial!, 9, body, true)),
                    "CN115 ordinary party moderation removal N9", ct);
                if (moderationRemovalR123.TryGetValue(pair.Key, out var deliveredRemovalR1600) &&
                    ReferenceEquals(deliveredRemovalR1600, pending) && pending.Member.Identity is { } deliveredIdentityR1600 &&
                    c.Session.Owns(deliveredIdentityR1600) && c.Session.AccountId == pending.Member.Account &&
                    c.Session.SelectedCharacterId == pending.Member.Character && parties.Find(c) == null)
                    moderationRemovalR123.Remove(pair.Key);
            }
            catch (Exception ex) when (ex is IOException ||
                (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                log.Write(Diagnostics.ProtocolLogLevel.Warn, "PARTY",
                    "Moderation removal retained for retry: " + ex.Message, c.ConnectionId);
            }
        }
    }
}

}
