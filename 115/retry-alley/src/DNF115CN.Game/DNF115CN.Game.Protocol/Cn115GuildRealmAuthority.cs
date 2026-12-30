using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Protocol.Channel;

namespace DNF115CN.Game.Protocol;

/// <summary>Resolve the single main-database realm from the EFFECTIVE channel
/// directory and the host's actual listener ports, not a dropdown/channel index.
/// Call with ChannelCatalog.Servers and ServerConfig.GamePorts.</summary>
public static class Cn115GuildRealmAuthority
{
    public static byte Resolve(IReadOnlyList<ChannelServer> effectiveDirectory, IEnumerable<int> listenerPorts)
    {
        if (!TryResolveSingle(effectiveDirectory, listenerPorts, out byte realm))
            throw new InvalidOperationException("One main character database cannot imply authority over multiple realms");
        return realm;
    }

    /// <summary>Validate every hosted listener before deciding whether one realm
    /// can be inferred. Valid multi-realm hosts return false, not guessed authority;
    /// malformed or ambiguous identities still throw.</summary>
    public static bool TryResolveSingle(IReadOnlyList<ChannelServer> effectiveDirectory,
        IEnumerable<int> listenerPorts, out byte realm)
    {
        realm = 0;
        ArgumentNullException.ThrowIfNull(effectiveDirectory);
        ArgumentNullException.ThrowIfNull(listenerPorts);
        int[] ports = listenerPorts.ToArray();
        if (ports.Length == 0 || ports.Any(p => p is < 1 or > 65535)
            || ports.Distinct().Count() != ports.Length)
            throw new InvalidOperationException("Guild realm requires unique valid game listener ports");
        var realms = new HashSet<int>();
        foreach (int port in ports)
        {
            var owners = effectiveDirectory.SelectMany(server => server.Channels
                .Where(channel => channel.Port == port).Select(_ => server.ServerId)).ToArray();
            if (owners.Length != 1 || owners[0] is < 1 or > 249)
                throw new InvalidOperationException("Guild listener has absent, ambiguous or unsupported realm identity");
            realms.Add(owners[0]);
        }
        if (realms.Count != 1)
            return false;
        realm = checked((byte)realms.Single());
        return true;
    }
}
