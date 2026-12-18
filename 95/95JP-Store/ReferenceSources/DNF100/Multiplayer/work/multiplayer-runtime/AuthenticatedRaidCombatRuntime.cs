using System.Net;
using System.Text.Json;
using Dnf100.ClientNetwork;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed record AuthenticatedRaidCombatConfig(string HostStackConfigPath,string PvfDirectory,int? OzmaAuctionFeeBasisPoints=null);

internal static class AuthenticatedRaidCombatRuntime
{
    internal static ShadowConfig Configure(ShadowConfig recruitment,AuthenticatedRaidCombatConfig storage,string advertisedHost)
    {
        var raid=RaidClient100Definition.ForPort(recruitment.BackendPort);
        var transport=AuthenticatedChannel11Network.CombatTransport(recruitment.BackendPort);
        if(raid?.StagingArea is not {} staging||transport is null)
            throw new ArgumentException("Expected a raid with a configured combat transport");
        var config=recruitment with{
            PublicAreas=[$"{raid.Town}/{raid.Area}",$"{raid.Town}/{staging}"],
            EnablePeerState=true,EnablePeerMenu=true,EnableInvitations=true,EnableParties=true,
            RelayBindHost=recruitment.ListenHost,RelayAdvertisedHost=advertisedHost,EnablePartyTransport=true,EnableUdpProbe=true,
            RelayPortBase=transport.RelayBase,RelayPortCount=AuthenticatedChannel11Network.RelayPortCount,
            ProbeFirstPort=transport.ProbeFirst,ProbeSecondPort=transport.ProbeSecond,AuthenticatedRaidCombat=storage};
        Validate(config,IPAddress.Parse(config.ListenHost));
        return config;
    }

    // Produce a separate candidate from the installed recruitment configuration.
    // The operator activates it through the normal --observe service command.
    internal static void Prepare(string[] args)
    {
        if(args.Length is not (6 or 7))throw new ArgumentException(
            "--prepare-raid-combat <recruitment.json> <candidate.json> <native-stack.json> <pvf-directory> <advertised-ip> [ozma-fee-basis-points]");
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true};
        var current=JsonSerializer.Deserialize<ShadowConfig>(File.ReadAllText(args[1]),json)??throw new InvalidDataException("Missing recruitment configuration");
        var output=Path.GetFullPath(args[2]);
        int? fee=args.Length==7?int.Parse(args[6],System.Globalization.CultureInfo.InvariantCulture):null;
        var storage=new AuthenticatedRaidCombatConfig(Path.GetFullPath(args[3]),Path.GetFullPath(args[4]),fee);
        if(!File.Exists(storage.HostStackConfigPath)||!Directory.Exists(storage.PvfDirectory))
            throw new FileNotFoundException("The supplied native database settings and PVF directory must be installed");
        var config=Configure(current with{LogPath=output+".jsonl"},storage,args[5]);
        var data=JsonSerializer.SerializeToUtf8Bytes(config,json);
        using var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(data);
    }

    internal static void Validate(ShadowConfig config,IPAddress listen)
    {
        var settings=config.AuthenticatedRaidCombat??throw new ArgumentException("Raid combat settings are missing");
        var ports=AuthenticatedChannel11Network.CombatTransport(config.BackendPort)??
            throw new ArgumentException("Authenticated raid combat requires a dedicated transport");
        bool local=listen.Equals(IPAddress.Loopback);
        ShadowGateway.ValidateRaidRoute(config,listen,AuthenticatedChannel11Network.RaidPort(config.BackendPort),local,allowRelay:true,allowParties:true);
        ShadowGateway.ValidateRaidPartyTransport(config,listen,ports);
        if(!config.EnableAuthenticatedRaidRecruitment||config.EnableAuthenticatedRaidPilot||
           string.IsNullOrWhiteSpace(settings.HostStackConfigPath)||!Path.IsPathFullyQualified(settings.HostStackConfigPath)||
           string.IsNullOrWhiteSpace(settings.PvfDirectory)||!Path.IsPathFullyQualified(settings.PvfDirectory))
            throw new ArgumentException("Raid combat requires its authenticated channel, native data and dedicated transport");
        if(config.BackendPort==10076?settings.OzmaAuctionFeeBasisPoints is null or <0 or >=10_000:settings.OzmaAuctionFeeBasisPoints is not null)
            throw new ArgumentException("Only Ozma requires an explicit auction fee in basis points");
    }

    internal static async Task Run(ShadowConfig config,CancellationToken token,NativeTradeItemCatalog? sharedCatalog=null,Action? ready=null,
        string? raidAdminDirectory=null,NativeTownDirectory? directory=null,NativeNamedChat? namedChat=null)
    {
        Validate(config,IPAddress.Parse(config.ListenHost));
        var settings=config.AuthenticatedRaidCombat!;
        var raid=RaidClient100Definition.ForPort(config.BackendPort)!;
        var database=new NativePostgres(settings.HostStackConfigPath);
        using var ownedCatalog=sharedCatalog is null?new NativeTradeItemCatalog(settings.PvfDirectory):null;
        var catalog=sharedCatalog??ownedCatalog!;
        var owners=new NativeGoldTradeStore(database.Execute,allowAuthenticatedOrdinaryAccounts:true);
        var entries=new NativeRaidEntryStore(database.Execute,owners,catalog);
        NativeOzmaBattleLedger? ledger=null;
        NativeOzmaBidding? bidding=null;
        if(raid==RaidClient100Definition.Ozma)
        {
            ledger=new(database.Execute,catalog.ReadOzmaRaid());
            var rules=catalog.ReadOzmaBiddingRules();
            bidding=new(new(database.Execute,owners,catalog,rules),rules,settings.OzmaAuctionFeeBasisPoints!.Value,catalog.ReadGoldCarryLimits());
        }
        var handoff=new NativeRaidStartHandoff(owners,raid,catalog.ReadTeamRaidCamp(raid),entries,catalog,ledger,bidding,
            enableSiroccoHard:raid==RaidClient100Definition.Sirocco);
        directory??=new NativeTownDirectory();
        namedChat??=new NativeNamedChat(database,directory);
        bool trade=raid.Channel is 67 or 76&&config.EnableInvitations;
        using var gateway=new ShadowGateway(config,raidStartHandoff:handoff,townDirectory:directory,raidChat:namedChat,
            nativeTradeStore:trade?owners:null,nativeItemCatalog:trade?catalog:null);
        await entries.Initialize(token);
        if(ledger is not null)await ledger.Initialize(token);
        await gateway.Run(token,ready,raidAdminDirectory:raidAdminDirectory);
    }
}
