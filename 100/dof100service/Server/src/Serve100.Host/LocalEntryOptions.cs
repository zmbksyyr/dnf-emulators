using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

/// <summary>Explicit local account scope; isolated foundation tests omit this section.</summary>
public sealed class LocalEntryOptions
{
    public bool LocalAccountEnabled { get; set; }
    public bool GuildCargoTransfersEnabled {get;set;}=true;
    public bool ClientDelegatedCombatEnabled { get; set; }
    public int ExperienceMultiplier { get; set; } = 1;
    public uint WisdomEpicPerMillion {get;set;}=LocalWisdomEquipmentCatalog.DefaultEpic;
    public uint WisdomMythicPerMillion {get;set;}=LocalWisdomEquipmentCatalog.DefaultMythic;
    public string ChannelScript { get; set; } = "";
    public string ClientDirectory { get; set; } = "";
    public string Launcher { get; set; } = "";
    public bool NativeTownProfile140 {get;set;}
    private bool? _nativePartyNotices;
    public bool NativePartyNotices { get=>_nativePartyNotices??LocalAccountEnabled; set=>_nativePartyNotices=value; }
    public string[] GmAccounts { get; set; } = [];
    public DateTimeOffset? BattlePassStartsAt {get;set;}
    public DateTimeOffset? BattlePassEndsAt {get;set;}
    public Serve100.Game.LocalBattlePassSchedule BattlePassSchedule()
    {
        if(BattlePassStartsAt is null&&BattlePassEndsAt is null)return Serve100.Game.LocalBattlePassSchedule.Permanent;
        if(BattlePassStartsAt is null||BattlePassEndsAt is null)throw new InvalidOperationException("Both Battle Pass dates are required");
        var schedule=new Serve100.Game.LocalBattlePassSchedule(BattlePassStartsAt.Value.ToUnixTimeSeconds(),BattlePassEndsAt.Value.ToUnixTimeSeconds());
        schedule.Validate();return schedule;
    }
    public void Validate(bool testModulesEnabled,ServerOptions server)
    {
        _=BattlePassSchedule();
        if(NativePartyNotices&&!LocalAccountEnabled)
            throw new InvalidOperationException("Native party notices require the formal local account mode");
        if(LocalAccountEnabled&&!NativePartyNotices)
            throw new InvalidOperationException("Formal local entry requires native party notices and the matching current client tools");
        if(GmAccounts is null || GmAccounts.Any(a=>a!=Serve100.Game.LocalAccountSnapshot.LocalAccount&&a!="*"))
            throw new InvalidOperationException("Gameplay:GmAccounts must name only the supported local account or \"*\" for all accounts");
        if(ExperienceMultiplier is <1 or >100)
            throw new InvalidOperationException("Gameplay:ExperienceMultiplier must be an integer from 1 to 100");
        if(ClientDelegatedCombatEnabled && !LocalAccountEnabled)
            throw new InvalidOperationException("Client delegated combat requires the isolated local account mode");
        if (LocalAccountEnabled && testModulesEnabled)
            throw new InvalidOperationException("Formal local entry and synthetic test modules require separate processes/databases");
        if (LocalAccountEnabled && string.IsNullOrWhiteSpace(ChannelScript))
            throw new InvalidOperationException("Gameplay:ChannelScript must name the external readonly matching channel script");
        if(LocalAccountEnabled && !server.RemoteAccess && !System.Net.IPAddress.Loopback.Equals(System.Net.IPAddress.Parse(server.Address)))
            throw new InvalidOperationException("The matched local launcher, login and channel directory require Server:Address=127.0.0.1");
    }
}
