namespace Serve100.Host;

/// <summary>Explicit local account scope; isolated foundation tests omit this section.</summary>
public sealed class LocalEntryOptions
{
    public bool LocalAccountEnabled { get; set; }
    public bool ClientDelegatedCombatEnabled { get; set; }
    public string ChannelScript { get; set; } = "";
    public string ClientDirectory { get; set; } = "";
    public string Launcher { get; set; } = "";
    public void Validate(bool testModulesEnabled,ServerOptions server)
    {
        if(ClientDelegatedCombatEnabled && !LocalAccountEnabled)
            throw new InvalidOperationException("Client delegated combat requires the isolated local account mode");
        if (LocalAccountEnabled && testModulesEnabled)
            throw new InvalidOperationException("Formal local entry and synthetic test modules require separate processes/databases");
        if (LocalAccountEnabled && string.IsNullOrWhiteSpace(ChannelScript))
            throw new InvalidOperationException("Gameplay:ChannelScript must name the external readonly matching channel script");
        if(LocalAccountEnabled && !System.Net.IPAddress.Loopback.Equals(System.Net.IPAddress.Parse(server.Address)))
            throw new InvalidOperationException("The matched local launcher, login and channel directory require Server:Address=127.0.0.1");
    }
}
