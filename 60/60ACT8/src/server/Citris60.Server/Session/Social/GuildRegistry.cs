namespace Citris60.Server;

/// <summary>
/// 公会在线邀请与应答状态注册表（对应 C++ session/guild_registry.h 与 session/guild_registry.cpp）。
/// </summary>
public sealed partial class GuildRegistry
{
    private sealed class Invitation
    {
        public TownPresence.Connection? Source { get; init; }
        public TownPresence.Connection? Target { get; init; }
        public TownPresenceState SourceState { get; init; } = new();
        public TownPresenceState TargetState { get; init; } = new();
        public uint Guild { get; init; }
        public long ExpiresTick { get; init; }
    }

    private readonly object _mutex = new();
    private readonly SortedDictionary<long, Invitation> _pending = new();

    private static bool ReplyCode(TownPresence town, TownPresence.Connection? player, ClientCommand command, byte error)
    {
        var packet = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)command,
            Body = error != 0 ? [0, error] : [1],
        };
        return town.Send(player, packet);
    }

    private static bool SamePlayer(TownPresence town, TownPresence.Connection? player, TownPresenceState expected)
    {
        return SocialSessionHelpers.IsAlive(player) &&
               town.Snapshot(player, out TownPresenceState current, false) &&
               current.CharacterId == expected.CharacterId &&
               current.AccountId == expected.AccountId;
    }

    public bool Invite(GameServices services, TownPresence.Connection? source, string name)
    {
        lock (_mutex)
        {
            TownPresence town = services.Town;
            long now = Environment.TickCount64;

            var staleKeys = new List<long>();
            foreach (var kv in _pending)
            {
                Invitation inv = kv.Value;
                TownPresence.Connection? invSource = SocialSessionHelpers.IsAlive(inv.Source) ? inv.Source : null;
                TownPresence.Connection? invTarget = SocialSessionHelpers.IsAlive(inv.Target) ? inv.Target : null;
                if (inv.ExpiresTick <= now ||
                    !SamePlayer(town, invSource, inv.SourceState) ||
                    !SamePlayer(town, invTarget, inv.TargetState))
                {
                    staleKeys.Add(kv.Key);
                }
            }
            foreach (long key in staleKeys)
                _pending.Remove(key);

            SocialSessionHelpers.ResolveClientName(name, 30, out string lookupName, out _);
            TownPresence.Connection? peer = SocialSessionHelpers.FindOnlineByName(town, lookupName, name);

            byte error = 3;
            uint id = 0;
            TownPresenceState sourceState = new();
            TownPresenceState targetState = new();

            if (town.Snapshot(source, out sourceState, false) &&
                peer is not null &&
                town.Snapshot(peer, out targetState, false) &&
                SocialSessionHelpers.NamesMatch(targetState.Name, lookupName, name))
            {
                if (_pending.ContainsKey(targetState.CharacterId))
                {
                    error = 35;
                }
                else
                {
                    error = services.Characters.InviteGuildMember(
                        sourceState.AccountId,
                        sourceState.CharacterId,
                        targetState.AccountId,
                        targetState.CharacterId,
                        0,
                        false,
                        out id);
                }
            }

            if (error != 0)
                return ReplyCode(town, source, ClientCommand.CALL_GUILD_INVITE, error);

            if (!services.Characters.ReadGuild(sourceState.CharacterId, out GuildState guild) ||
                guild.Id != id ||
                !ClientText.EncodeClientText(guild.Name, 49, out byte[] encodedGuildName))
            {
                return ReplyCode(town, source, ClientCommand.CALL_GUILD_INVITE, 3);
            }

            byte[] sourceNameBytes = SocialSessionHelpers.EncodeWireBytes(sourceState.Name, 30);
            var body = new ByteBuffer(8 + encodedGuildName.Length + sourceNameBytes.Length);
            body.WireString(encodedGuildName);
            body.WireString(sourceNameBytes);

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.GUILD_INVITATION,
                Body = body.Raw(),
            };

            if (!town.Send(peer, notice, targetState.CharacterId))
                return ReplyCode(town, source, ClientCommand.CALL_GUILD_INVITE, 3);

            _pending[targetState.CharacterId] = new Invitation
            {
                Source = source,
                Target = peer,
                SourceState = sourceState.Clone(),
                TargetState = targetState.Clone(),
                Guild = id,
                ExpiresTick = now + 60_000L,
            };

            return ReplyCode(town, source, ClientCommand.CALL_GUILD_INVITE, 0);
        }
    }

    public bool Reply(GameServices services, TownPresence.Connection? target, byte decision, out bool joined)
    {
        lock (_mutex)
        {
            joined = false;
            TownPresence town = services.Town;
            if (decision > 1)
                return ReplyCode(town, target, ClientCommand.REPLY_GUILD_INVITE, 103);

            if (!town.Snapshot(target, out TownPresenceState targetState, false))
                return false;

            if (!_pending.TryGetValue(targetState.CharacterId, out Invitation? pending))
                return ReplyCode(town, target, ClientCommand.REPLY_GUILD_INVITE, 103);

            TownPresence.Connection? pendingTarget = SocialSessionHelpers.IsAlive(pending.Target) ? pending.Target : null;
            if (!ReferenceEquals(pendingTarget, target) || !SamePlayer(town, target, pending.TargetState))
                return ReplyCode(town, target, ClientCommand.REPLY_GUILD_INVITE, 103);

            _pending.Remove(targetState.CharacterId);

            TownPresence.Connection? source = SocialSessionHelpers.IsAlive(pending.Source) ? pending.Source : null;
            if (pending.ExpiresTick <= Environment.TickCount64 ||
                !ReferenceEquals(pendingTarget, target) ||
                !SamePlayer(town, source, pending.SourceState) ||
                !SamePlayer(town, target, pending.TargetState))
            {
                return ReplyCode(town, target, ClientCommand.REPLY_GUILD_INVITE, 103);
            }

            byte error = decision == 1
                ? services.Characters.InviteGuildMember(
                    pending.SourceState.AccountId,
                    pending.SourceState.CharacterId,
                    targetState.AccountId,
                    targetState.CharacterId,
                    pending.Guild,
                    true,
                    out _)
                : (byte)0;

            var body = new ByteBuffer(40);
            body.U8(error != 0 ? error : decision);
            if (error == 0 && decision < 2)
                body.WireString(SocialSessionHelpers.EncodeWireBytes(targetState.Name, 30));

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.GUILD_INVITATION_RESULT,
                Body = body.Raw(),
            };
            town.Send(source, notice, pending.SourceState.CharacterId);

            if (error != 0)
                return ReplyCode(town, target, ClientCommand.REPLY_GUILD_INVITE, error);

            joined = decision == 1;
            return !joined || ReplyCode(town, target, ClientCommand.REPLY_GUILD_INVITE, 0);
        }
    }
}
