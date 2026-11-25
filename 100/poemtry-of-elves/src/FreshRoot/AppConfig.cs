using System.Text.Json;

namespace FreshRoot;

// Original config model for the fresh server. Field names are our own;
// values (ports, addresses) are the protocol facts from M1-ITEM1-FACTS.md.
public sealed class AppConfig
{
    public string PublicAddress { get; set; } = "127.0.0.1";
    public int ChannelPort { get; set; } = 7001;
    public int GamePort { get; set; } = 10019;
    public int GmPort { get; set; } = 18081;
    public string ChannelScriptPath { get; set; } = "channel_info_s100.etc";
    public DbConfig Database { get; set; } = new();
    public int MaxCharacters { get; set; } = 32;

    public sealed class DbConfig
    {
        public string Host { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 5432;
        public string Database { get; set; } = "serve100";
        public string Username { get; set; } = "serve100";
        public string Password { get; set; } = "arad100test";
    }

    public string ConnectionString =>
        $"Host={Database.Host};Port={Database.Port};Database={Database.Database};Username={Database.Username};Password={Database.Password};Timeout=3";

    public static AppConfig Load(string root, FileLog log)
    {
        var path = Path.Combine(root, "config.json");
        if (!File.Exists(path))
        {
            var fresh = new AppConfig();
            Directory.CreateDirectory(root);
            File.WriteAllText(path, JsonSerializer.Serialize(fresh, new JsonSerializerOptions { WriteIndented = true }));
            log.Write("config created default " + path);
            return fresh;
        }
        var text = File.ReadAllText(path);
        var cfg = JsonSerializer.Deserialize<AppConfig>(text, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return cfg ?? new AppConfig();
    }
}
