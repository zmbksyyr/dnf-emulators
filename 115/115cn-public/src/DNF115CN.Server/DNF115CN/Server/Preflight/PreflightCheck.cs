using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using DNF115CN.Pvf;
using DNF115CN.Server.Configuration;

namespace DNF115CN.Server.Preflight;

public static class PreflightCheck
{
	public static IReadOnlyList<PreflightFinding> Run(ServerConfig config)
	{
		List<PreflightFinding> list = new List<PreflightFinding>();
		IPAddress advertise = config.ResolveAdvertiseAddress();
		list.Add(new PreflightFinding(PreflightSeverity.Ok, "bindAddress", "监听 " + config.BindAddress));
		list.Add(new PreflightFinding(PreflightSeverity.Ok, "gameBindAddress", $"Game listeners: {config.ResolveGameBindAddress()}"));
		CheckAdvertiseAddress(config, advertise, list);
		CheckPorts(config, list);
		CheckFiles(config, list);
		try
		{
			using PvfContentSource pvfContentSource = PvfContentSource.OpenAsync(config.RequireClientDirectory(), config.ResolvePvfCacheDirectory()).GetAwaiter().GetResult();
			PvfDocuments pvfDocuments = new PvfDocuments(pvfContentSource);
			pvfDocuments.Index("equipment");
			pvfDocuments.Index("stackable");
			pvfDocuments.Index("quest");
			list.Add(new PreflightFinding(PreflightSeverity.Ok, "pvf", "当前客户端指纹 " + pvfContentSource.Fingerprint + "，缓存 " + pvfContentSource.CachePath));
		}
		catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is ConfigException || ex is CryptographicException) ? true : false)
		{
			list.Add(new PreflightFinding(PreflightSeverity.Error, "pvf", ex.Message));
		}
		return list;
	}

	private static void CheckAdvertiseAddress(ServerConfig config, IPAddress advertise, List<PreflightFinding> findings)
	{
		if (IPAddress.IsLoopback(advertise))
		{
			findings.Add(new PreflightFinding(PreflightSeverity.Warning, "advertiseAddress", advertise.Equals(IPAddress.Loopback) ? "127.0.0.1 is excluded by the 56.0.21.0 automatic channel selector. Use a different reachable game endpoint." : $"广播地址 {advertise} 是回环地址：只有本机客户端能连上，其它电脑连不过来"));
		}
		else if (!IsLocalAddress(advertise))
		{
			findings.Add(new PreflightFinding(PreflightSeverity.Warning, "advertiseAddress", $"广播地址 {advertise} 不属于本机直接网卡，建议使用本机回环地址 127.0.0.2"));
		}
		else
		{
			findings.Add(new PreflightFinding(PreflightSeverity.Ok, "advertiseAddress", $"广播 {advertise}（本机网卡地址）"));
		}
	}

	private static void CheckPorts(ServerConfig config, List<PreflightFinding> findings)
	{
		foreach (var (num, item) in EnumeratePorts(config))
		{
			if (IsPortInUse(num))
			{
				findings.Add(new PreflightFinding(PreflightSeverity.Error, item, $"端口 {num} 已被占用"));
			}
			else
			{
				findings.Add(new PreflightFinding(PreflightSeverity.Ok, item, $"端口 {num} 可用"));
			}
		}
	}

	private static IEnumerable<(int Port, string Label)> EnumeratePorts(ServerConfig config)
	{
		yield return (Port: config.ChannelPort, Label: "channelPort");
		yield return (Port: config.HttpPort, Label: "httpPort");
		foreach (int gamePort in config.GamePorts)
		{
			yield return (Port: gamePort, Label: "gamePort");
		}
	}

	private static void CheckFiles(ServerConfig config, List<PreflightFinding> findings)
	{
		string text = config.ResolvePath(config.Channel.ScriptPath);
		findings.Add(File.Exists(text) ? new PreflightFinding(PreflightSeverity.Ok, "channelScript", "频道脚本 " + text) : new PreflightFinding(PreflightSeverity.Warning, "channelScript", "频道脚本缺失 " + text + "，将使用内置最小脚本"));
		string text2 = config.ResolvePath(config.DataDirectory);
		findings.Add(new PreflightFinding(PreflightSeverity.Ok, "dataDirectory", Directory.Exists(text2) ? ("存档目录 " + text2) : ("存档目录 " + text2 + "（首次启动时创建）")));
	}

	private static bool IsLocalAddress(IPAddress address)
	{
		try
		{
			return NetworkInterface.GetAllNetworkInterfaces().SelectMany((NetworkInterface nic) => nic.GetIPProperties().UnicastAddresses).Any((UnicastIPAddressInformation unicast) => unicast.Address.Equals(address));
		}
		catch (NetworkInformationException)
		{
			return true;
		}
	}

	private static bool IsPortInUse(int port)
	{
		try
		{
			return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any((IPEndPoint endpoint) => endpoint.Port == port);
		}
		catch (NetworkInformationException)
		{
			return false;
		}
		catch (SocketException)
		{
			return false;
		}
	}
}
