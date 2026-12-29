using System.IO;
using System.Text.Json;

namespace FreshRoot;

public sealed class AppConfig
{
	public sealed class DbConfig
	{
		public string Host { get; set; } = "127.0.0.1";

		public int Port { get; set; } = 5432;

		public string Database { get; set; } = "serve100";

		public string Username { get; set; } = "serve100";

		public string Password { get; set; } = "arad100test";
	}

	public string PublicAddress { get; set; } = "127.0.0.1";

	public int ChannelPort { get; set; } = 7001;

	public int GamePort { get; set; } = 10019;

	public int RelayPort { get; set; } = 20181;

	public int GmPort { get; set; } = 18081;

	// 注册礼包：账号第一个角色建好后发放的初始点券（点券按账号存储，见 accounts.cera）
	public int NewAccountCera { get; set; } = 0;

	public string ChannelScriptPath { get; set; } = "channel_info_s100.etc";

	// PVF 直读底座：留空时按 PVF_PATH 环境变量与部署目录自动探测；文件缺失不阻断启动。
	public bool CareerPvfOnly { get; set; }
	public string PvfPath { get; set; } = "";

	public DbConfig Database { get; set; } = new DbConfig();

	public int MaxCharacters { get; set; } = 32;

	public string ConnectionString => $"Host={Database.Host};Port={Database.Port};Database={Database.Database};Username={Database.Username};Password={Database.Password};Timeout=3";

	public static AppConfig Load(string root, FileLog log)
	{
		string text = Path.Combine(root, "config.json");
		if (!File.Exists(text))
		{
			AppConfig appConfig = new AppConfig();
			Directory.CreateDirectory(root);
			File.WriteAllText(text, JsonSerializer.Serialize(appConfig, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			log.Write("config created default " + text);
			return appConfig;
		}
		return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(text), new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? new AppConfig();
	}
}
