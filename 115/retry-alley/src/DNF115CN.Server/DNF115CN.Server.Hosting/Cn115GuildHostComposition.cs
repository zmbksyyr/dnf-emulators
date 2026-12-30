using System;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using DNF115CN.Game.Channels;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Server.Configuration;

namespace DNF115CN.Server.Hosting;

/// <summary>Called after the normal main bootstrap migration, before dispatcher
/// construction. Never infers remote realm ownership or opens a writable legacy DB.</summary>
public static class Cn115GuildHostComposition
{
    public static Cn115GuildHostRuntime? Prepare(ServerConfig config, ChannelCatalog catalog,
        SqliteConnectionFactory main, Cn115Inventory? inventory = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(main);
        if (!string.Equals(Path.GetFullPath(config.ResolveDatabasePath()), Path.GetFullPath(main.DatabasePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Guild host binding requires the configured main database");
        // A channel directory is not an explicit database-to-realm grant. A valid
        // shared multi-realm host may boot, but cannot invent guild authority.
        // Return before schema or legacy access; dispatcher must not open a fallback DB.
        byte realm;
        if (config.Game.GuildRealm is int requested)
        {
            if (requested is < 1 or > 249)
                throw new InvalidOperationException("game.guildRealm must be 1..249");
            var owner = catalog.Servers.FirstOrDefault(s => s.ServerId == requested)
                ?? throw new InvalidOperationException("game.guildRealm is absent from the effective channel directory");
            if (!owner.Channels.Any(ch => config.GamePorts.Contains(ch.Port)))
                throw new InvalidOperationException("game.guildRealm owns no hosted game listener");
            realm = (byte)requested;
        }
        else if (!Cn115GuildRealmAuthority.TryResolveSingle(catalog.Servers, config.GamePorts, out realm))
        {
            return null;
        }
        string? configuredLegacy = Environment.GetEnvironmentVariable("DFO_GUILD_DB");
        string legacy = string.IsNullOrWhiteSpace(configuredLegacy)
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(main.DatabasePath))!, "guild.db")
            : config.ResolvePath(configuredLegacy);
        var schema = Cn115GuildStorage.Prepare(main, legacy);
        return new Cn115GuildHostRuntime(main, schema, realm, inventory: inventory);
    }
}
