using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using DNF115CN.Game.Accounts;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Channel;
using DNF115CN.Protocol.Crypto;

namespace DNF115CN.Server.Configuration;

public sealed class ServerConfig
{
	public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNameCaseInsensitive = true,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		WriteIndented = true,
		ReadCommentHandling = JsonCommentHandling.Skip,
		AllowTrailingCommas = true,
		Converters = { (JsonConverter)new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
	};

	public string ClientDirectory { get; set; } = string.Empty;

	public string PvfCacheDirectory { get; set; } = "../data/pvf-cache";

	public string AdventureProtocolPath { get; set; } = "adventure-protocol.json";

	public string WeiyangCraftPath { get; set; } = "weiyang-craft.json";

	public string BindAddress { get; set; } = "0.0.0.0";

	public string GameBindAddress { get; set; } = string.Empty;

	public string AdvertiseAddress { get; set; } = string.Empty;

	public int ChannelPort { get; set; } = 7001;

	public int HttpPort { get; set; } = 7000;

	public bool LocalEnhancedGm { get; set; }

	public string ClientProfile { get; set; } = "unspecified";

	public ChannelConfig Channel { get; set; } = new ChannelConfig();

	public GameConfig Game { get; set; } = new GameConfig();

	public LoginConfig Login { get; set; } = new LoginConfig();

	public DiagnosticsConfig Diagnostics { get; set; } = new DiagnosticsConfig();

	public List<ServerEntryConfig> Servers { get; set; }

	public string ServersFile { get; set; }

	public string DataDirectory { get; set; }

	public string DatabaseFile { get; set; }

	[JsonIgnore]
	public string BaseDirectory { get; set; }

	public IEnumerable<int> GamePorts => Servers.SelectMany((ServerEntryConfig s) => s.Channels.Select((ChannelEntryConfig c) => c.GamePort)).Distinct();

	public string RequireClientDirectory()
	{
		string text = ClientDirectory.Trim();
		if (text.Length == 0)
		{
			throw new ConfigException("必须通过 --client-directory 指定当前DOF 115 台改客户端目录（Script.pvf、DNF.exe、sk.dat）");
		}
		string text2 = ResolvePath(text);
		string[] array = new string[3] { "Script.pvf", "DNF.exe", "sk.dat" };
		foreach (string text3 in array)
		{
			string candidate = Path.Combine(text2, text3);
			bool exists = File.Exists(candidate) || (Directory.Exists(text2) &&
				Directory.EnumerateFiles(text2).Any(f => string.Equals(Path.GetFileName(f), text3, StringComparison.OrdinalIgnoreCase)));
			if (!exists)
			{
				throw new FileNotFoundException("客户端PVF源不完整：" + text3, candidate);
			}
		}
		return text2;
	}

	public string ResolvePvfCacheDirectory()
	{
		string environmentVariable = Environment.GetEnvironmentVariable("DNF115CN_PVF_CACHE");
		return ResolvePath((environmentVariable != null && environmentVariable.Length > 0) ? environmentVariable : PvfCacheDirectory);
	}

	public IPAddress ResolveGameBindAddress()
	{
		return IPAddress.Parse(string.IsNullOrWhiteSpace(GameBindAddress) ? BindAddress : GameBindAddress);
	}

	public string ResolvePath(string relative)
	{
		if (!Path.IsPathRooted(relative))
		{
			return Path.GetFullPath(Path.Combine(BaseDirectory, relative));
		}
		return relative;
	}

	public string ResolveDatabasePath()
	{
		return Path.Combine(ResolvePath(DataDirectory), DatabaseFile);
	}

	public static ServerConfig Load(string path)
	{
		string fullPath = Path.GetFullPath(path);
		if (!File.Exists(fullPath))
		{
			throw new ConfigException("找不到配置文件：" + fullPath);
		}
		ServerConfig serverConfig = JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(fullPath), JsonOptions) ?? throw new ConfigException("配置文件内容无效：" + fullPath);
		serverConfig.BaseDirectory = Path.GetDirectoryName(fullPath);
		if (!string.IsNullOrWhiteSpace(serverConfig.ServersFile))
		{
			string text = serverConfig.ResolvePath(serverConfig.ServersFile);
			serverConfig.Servers = JsonSerializer.Deserialize<List<ServerEntryConfig>>(File.ReadAllText(text), JsonOptions) ?? throw new ConfigException("频道目录内容无效：" + text);
		}
		serverConfig.Validate();
		return serverConfig;
	}

	public void Validate()
	{
		if (!IPAddress.TryParse(BindAddress, out IPAddress address))
		{
			throw new ConfigException("bindAddress 无效：" + BindAddress);
		}
		if (!string.IsNullOrWhiteSpace(GameBindAddress) && !IPAddress.TryParse(GameBindAddress, out address))
		{
			throw new ConfigException("gameBindAddress invalid: " + GameBindAddress);
		}
		int channelPort = ChannelPort;
		if ((channelPort < 1 || channelPort > 65535) ? true : false)
		{
			throw new ConfigException("channelPort 必须在 1..65535");
		}
		channelPort = HttpPort;
		if ((channelPort < 1 || channelPort > 65535) ? true : false)
		{
			throw new ConfigException("httpPort 必须在 1..65535");
		}
		if (HttpPort == ChannelPort)
		{
			throw new ConfigException("HTTP 与频道端口必须不同");
		}
		if (Servers.Count == 0)
		{
			throw new ConfigException("servers 至少要有一台服务器");
		}
		HashSet<int> hashSet = new HashSet<int> { ChannelPort, HttpPort };
		foreach (ServerEntryConfig server in Servers)
		{
			if (server.Channels.Count == 0)
			{
				throw new ConfigException("服务器 " + server.WireName + " 没有频道");
			}
			foreach (ChannelEntryConfig channel in server.Channels)
			{
				channelPort = channel.GamePort;
				if ((channelPort < 1 || channelPort > 65535) ? true : false)
				{
					throw new ConfigException($"频道 {channel.ChannelNo} 的 gamePort 无效");
				}
				if (!hashSet.Add(channel.GamePort))
				{
					throw new ConfigException($"端口 {channel.GamePort} 重复");
				}
			}
		}
		channelPort = Channel.AckMsgNoForMsg17;
		if ((channelPort < 1 || channelPort > 255) ? true : false)
		{
			throw new ConfigException("channel.ackMsgNoForMsg17 必须在 1..255");
		}
		new ChannelSessionKey(Channel.KeySuffix);
		if (Game.FirstPacket == FirstPacketMode.HexFile && string.IsNullOrWhiteSpace(Game.FirstPacketHexFile))
		{
			throw new ConfigException("game.firstPacket=hexFile 时必须指定 firstPacketHexFile");
		}
		string armorySnapshotExtensionHex = Game.Bootstrap.ArmorySnapshotExtensionHex;
		if (armorySnapshotExtensionHex == null || armorySnapshotExtensionHex.Length != 168 || !armorySnapshotExtensionHex.All(Uri.IsHexDigit))
		{
			throw new ConfigException("game.bootstrap.armorySnapshotExtensionHex 必须是 84 字节十六进制");
		}
	}

	public IPAddress ResolveAdvertiseAddress()
	{
		if (!string.IsNullOrWhiteSpace(AdvertiseAddress))
		{
			if (!IPAddress.TryParse(AdvertiseAddress, out IPAddress address) || address.AddressFamily != AddressFamily.InterNetwork)
			{
				throw new ConfigException("advertiseAddress 必须是 IPv4 字面量：" + AdvertiseAddress);
			}
			return address;
		}
		return FindPrivateIPv4() ?? IPAddress.Loopback;
	}

	public IReadOnlyList<ChannelServer> BuildDirectory(string advertiseHost)
	{
		return Servers.Select((ServerEntryConfig server) => new ChannelServer(server.ServerId, server.WireName, server.DisplayName, server.Channels.Select((ChannelEntryConfig channel) => new ChannelEndpoint(channel.ChannelNo, string.IsNullOrWhiteSpace(channel.WireName) ? $"#ch.{channel.ChannelNo}" : channel.WireName, channel.MaxUsers, channel.CurrentUsers, advertiseHost, channel.GamePort)).ToList())).ToList();
	}

	public ChannelServiceOptions BuildChannelOptions()
	{
		return new ChannelServiceOptions(Channel.ListLayoutForMsg1, Channel.ListLayoutForMsg17, Channel.ReplyDialect, Channel.ScriptVersion, Channel.AckMsgNoForMsg17, Channel.SendScriptWithMsg17);
	}

	public GameServiceOptions BuildGameOptions(string advertiseHost, byte[]? keyBlob, byte[]? hexFilePacket)
	{
		return new GameServiceOptions(Game.FirstPacket, advertiseHost, keyBlob, hexFilePacket, Game.Cn115Field5, Game.Cn115UdpPort1, Game.Cn115UdpPort2);
	}

	public AccountOptions BuildAccountOptions()
	{
		return new AccountOptions(Login.AutoRegister, Login.TokenMode, Login.FixedToken, Login.SessionTtlMinutes, Login.LoginTicketTtlSeconds);
	}

	public static IPAddress? FindPrivateIPv4()
	{
		try
		{
			NetworkInterface[] allNetworkInterfaces = NetworkInterface.GetAllNetworkInterfaces();
			foreach (NetworkInterface networkInterface in allNetworkInterfaces)
			{
				if (networkInterface.OperationalStatus != OperationalStatus.Up)
				{
					continue;
				}
				NetworkInterfaceType networkInterfaceType = networkInterface.NetworkInterfaceType;
				if ((networkInterfaceType == NetworkInterfaceType.Loopback || networkInterfaceType == NetworkInterfaceType.Tunnel) ? true : false)
				{
					continue;
				}
				string nicName = networkInterface.Name ?? string.Empty;
				if (nicName.StartsWith("docker", StringComparison.OrdinalIgnoreCase) ||
					nicName.StartsWith("veth", StringComparison.OrdinalIgnoreCase) ||
					nicName.StartsWith("br-", StringComparison.OrdinalIgnoreCase) ||
					nicName.StartsWith("virbr", StringComparison.OrdinalIgnoreCase) ||
					nicName.StartsWith("cni", StringComparison.OrdinalIgnoreCase) ||
					nicName.StartsWith("flannel", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				foreach (UnicastIPAddressInformation unicastAddress in networkInterface.GetIPProperties().UnicastAddresses)
				{
					IPAddress address = unicastAddress.Address;
					if (address.AddressFamily == AddressFamily.InterNetwork)
					{
						byte[] addressBytes = address.GetAddressBytes();
						if (addressBytes[0] == 10 || (addressBytes[0] == 172 && addressBytes[1] >= 16 && addressBytes[1] <= 31) || (addressBytes[0] == 192 && addressBytes[1] == 168))
						{
							return address;
						}
					}
				}
			}
		}
		catch (NetworkInformationException)
		{
		}
		return null;
	}

	public ServerConfig()
	{
		int num = 1;
		List<ServerEntryConfig> list = new List<ServerEntryConfig>(num);
		CollectionsMarshal.SetCount(list, num);
		CollectionsMarshal.AsSpan(list)[0] = new ServerEntryConfig();
		Servers = list;
		ServersFile = string.Empty;
		DataDirectory = "data";
		DatabaseFile = "dnf115cn.db";
		BaseDirectory = AppContext.BaseDirectory;
	}
}
