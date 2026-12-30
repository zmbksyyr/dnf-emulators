using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>One host-owned main-database guild authority. Storage must have been
/// prepared before construction. Null projection deliberately leaves final create
/// gated until the native manager/login contract is implemented and proven.</summary>
public sealed class Cn115GuildHostRuntime
{
    public byte LocalRealm { get; }
    public Cn115GuildSchema Schema { get; }
    public Cn115GuildStore Store { get; }
    public Cn115GuildService Service { get; }
    public Cn115GuildCreatePending Pending { get; }
    public Cn115GuildCreateCharacters Characters { get; }
    public Cn115GuildCreateRegistration.Dependencies Creation { get; }

    public Cn115GuildHostRuntime(SqliteConnectionFactory main, Cn115GuildSchema schema,
        byte localRealm, TimeProvider? clock = null,
        Func<GameConnectionState, long, CancellationToken, Task>? projection = null,
        Cn115Inventory? inventory = null)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(schema);
        if (!string.Equals(Path.GetFullPath(main.DatabasePath), Path.GetFullPath(schema.Path), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Host guild and wallet authority must share the main database");
        if (localRealm is 0 or > 249) throw new ArgumentOutOfRangeException(nameof(localRealm));
        clock ??= TimeProvider.System;
        LocalRealm = localRealm;
        Schema = schema;
        Store = new Cn115GuildStore(schema);
        Service = new Cn115GuildService(Store, new Cn115LiveGuildHallRules(), clock);
        if (inventory is not null)
        {
            inventory.Guilds = Store;
            Service.Training = new Cn115GuildTraining(main, inventory, clock);
            inventory.GuildTraining = Service.Training;
            Service.MemberProjection = new Cn115GuildMemberProjection(Store, localRealm,
                new SqliteCharacterStore(main), inventory);
            projection ??= Service.MemberProjection.RefreshAsync;
        }
        Characters = new Cn115GuildCreateCharacters(new Dictionary<byte, SqliteConnectionFactory> { [localRealm] = main });
        // This is a session certification expiry, not a guessed PVF economy value.
        Pending = new Cn115GuildCreatePending(Characters, clock, TimeSpan.FromMinutes(1));
        var durable = new Cn115GuildCreateDurable(main, schema, new Cn115LiveGuildCreationRules(),
            reservation => Pending.TryEndpoint(reservation.Certification, reservation.Certification.Creator, out var creator)
                && creator is not null && Pending.IsReservationCurrent(creator, reservation), localRealm, clock);
        Creation = new Cn115GuildCreateRegistration.Dependencies(Characters, Pending,
            Store.NameTaken, (realm, character) => realm == LocalRealm && Store.GuildOf(character) is not null,
            (reservation, ensure) =>
            {
                if (!Pending.TryEndpoint(reservation.Certification, reservation.Certification.Creator, out var creator) || creator is null
                    || !Pending.TryEndpoint(reservation.Certification, reservation.Certification.Target, out var target) || target is null)
                    return GuildResult.Fail(GuildStatus.Conflict);
                return Cn115GuildConnectionLifetime.Commit(creator, target, () => durable.Commit(reservation, ensure));
            }, projection);
    }
}
