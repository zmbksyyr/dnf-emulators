using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Server.Configuration;
using DNF115CN.Server.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace DNF115CN.Server.Api;

public static class PlatformCompatApi
{
	public static void Map(WebApplication app, ServerConfig config, ServerLog log, string advertise, SqliteConnectionFactory database)
	{
		string[] array = new string[15]
		{
			"/serverlist", "/server-list", "/server_list", "/channelInfo", "/channel-info", "/channel_info", "/login-client-platform", "/login_client_platform", "/maple", "/maple-url",
			"/api/serverlist", "/api/channelInfo", "/api/maple", "/cgi-bin/serverlist", "/cgi-bin/channelInfo"
		};
		string[] array2 = array;
		foreach (string pattern in array2)
		{
			app.MapMethods(pattern, new string[2] { "GET", "POST" }, (Func<HttpContext, Task<IResult>>)async delegate(HttpContext http)
			{
				await LogPlatformRequestAsync(http, log).ConfigureAwait(continueOnCapturedContext: false);
				return Results.Json(BuildJson(config, advertise), ServerConfig.JsonOptions);
			});
		}
		app.MapMethods("/protobuf/serverlist", new string[2] { "GET", "POST" }, (Func<HttpContext, Task<IResult>>)async delegate(HttpContext http)
		{
			await LogPlatformRequestAsync(http, log).ConfigureAwait(continueOnCapturedContext: false);
			return Results.Bytes(BuildMapleSrvList(config, advertise), "application/octet-stream");
		});
		app.MapMethods("/{**path}", new string[2] { "GET", "POST" }, (Func<HttpContext, Task<IResult>>)async delegate(HttpContext http)
		{
			string path = http.Request.Path.ToString();
			string body = await CharacterListApi.PeekBodyAsync(http).ConfigureAwait(continueOnCapturedContext: false);
			if (CharacterListApi.IsCharacterRequest(path, body))
			{
				return await CharacterListApi.ServeAsync(http, log, database).ConfigureAwait(continueOnCapturedContext: false);
			}
			if (!LooksLikeServerListPath(path))
			{
				log.Write(LogLevel.Warn, "PLATFORM", $"未处理路径 {http.Request.Method} {path} body={(body.Length > 200 ? body.Substring(0, 200) + "..." : body)}");
				return Results.NotFound();
			}
			await LogPlatformRequestAsync(http, log).ConfigureAwait(continueOnCapturedContext: false);
			return Results.Json(BuildJson(config, advertise), ServerConfig.JsonOptions);
		}).WithOrder(1000);
	}

	internal static object BuildJson(ServerConfig config, string advertise)
	{
		int channelPort = config.ChannelPort;
		string hostPort = channelPort.ToString(CultureInfo.InvariantCulture);
		string mapleUrl = $"{advertise}:{channelPort}";
		long now = DateTimeOffset.Now.ToUnixTimeSeconds();
		Dictionary<string, object>[] value = config.Servers.SelectMany((ServerEntryConfig server) => server.Channels.Select((ChannelEntryConfig channel) => new Dictionary<string, object>
		{
			["serverGroup"] = server.ServerId,
			["serverId"] = server.ServerId,
			["server_no"] = server.ServerId,
			["serverName"] = server.DisplayName,
			["wireName"] = server.WireName,
			["channelNo"] = channel.ChannelNo,
			["channelID"] = channel.ChannelNo,
			["channel_id"] = channel.ChannelNo,
			["channel"] = ((channel.WireName.Length == 0) ? $"#ch.{channel.ChannelNo}" : channel.WireName),
			["name"] = ((channel.WireName.Length == 0) ? $"#ch.{channel.ChannelNo}" : channel.WireName),
			["host-ip"] = advertise,
			["hostIp"] = advertise,
			["ip"] = advertise,
			["host-port"] = hostPort,
			["hostPort"] = channelPort,
			["port"] = channelPort,
			["channelInfo"] = mapleUrl,
			["maple-url"] = mapleUrl,
			["mapleUrl"] = mapleUrl,
			["server_url"] = mapleUrl,
			["url"] = mapleUrl,
			["gamePort"] = channel.GamePort,
			["currentUsers"] = channel.CurrentUsers,
			["maxUsers"] = channel.MaxUsers,
			["stage"] = 0,
			["server_type"] = 0,
			["flag"] = 64,
			["updatedAt"] = now
		})).ToArray();
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		dictionary["retCode"] = 0;
		dictionary["ret"] = 0;
		dictionary["code"] = 0;
		dictionary["result"] = 0;
		dictionary["retMsg"] = "OK";
		dictionary["message"] = "OK";
		dictionary["host-ip"] = advertise;
		dictionary["hostIp"] = advertise;
		dictionary["host-port"] = hostPort;
		dictionary["hostPort"] = channelPort;
		dictionary["port"] = channelPort;
		dictionary["channelInfo"] = mapleUrl;
		dictionary["maple-url"] = mapleUrl;
		dictionary["mapleUrl"] = mapleUrl;
		dictionary["server_url"] = mapleUrl;
		dictionary["serverlist"] = value;
		dictionary["serverList"] = value;
		dictionary["recommend_srvs"] = value;
		dictionary["last_login_srvs"] = value;
		dictionary["zones"] = new Dictionary<string, object>[1]
		{
			new Dictionary<string, object>
			{
				["zoneId"] = config.Servers[0].ServerId,
				["serverGroup"] = config.Servers[0].ServerId,
				["name"] = config.Servers[0].DisplayName,
				["servers"] = value,
				["srvs"] = value
			}
		};
		dictionary["login-client-platform"] = "wegame";
		dictionary["wegame_serverlist_mode"] = 1;
		dictionary["cmd_option"] = "99";
		dictionary["firstLogin"] = 0;
		dictionary["regChannelDis"] = string.Empty;
		dictionary["serverGroup"] = config.Servers[0].ServerId;
		dictionary["channelNo"] = config.Servers[0].Channels[0].ChannelNo;
		return dictionary;
	}

	private static bool LooksLikeServerListPath(string path)
	{
		if (!path.Contains("server", StringComparison.OrdinalIgnoreCase) && !path.Contains("channel", StringComparison.OrdinalIgnoreCase) && !path.Contains("maple", StringComparison.OrdinalIgnoreCase) && !path.Contains("login-client-platform", StringComparison.OrdinalIgnoreCase))
		{
			return path.Contains("login_client_platform", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	internal static byte[] BuildMapleSrvList(ServerConfig config, string advertise)
	{
		ServerEntryConfig serverEntryConfig = config.Servers[0];
		ChannelEntryConfig channelEntryConfig = serverEntryConfig.Channels[0];
		string s = $"{advertise}:{config.ChannelPort}";
		byte[] array = new ProtobufWriter().WriteVarint(1, (ulong)channelEntryConfig.ChannelNo).WriteVarint(2, (ulong)serverEntryConfig.ServerId).WriteBytes(3, Encoding.UTF8.GetBytes((channelEntryConfig.WireName.Length == 0) ? $"#ch.{channelEntryConfig.ChannelNo}" : channelEntryConfig.WireName))
			.WriteVarint(4, 2uL)
			.WriteVarint(5, 0uL)
			.WriteVarint(6, 0uL)
			.WriteBytes(7, ReadOnlySpan<byte>.Empty)
			.WriteBytes(8, Encoding.ASCII.GetBytes(s))
			.WriteVarint(9, 64uL)
			.WriteVarint(10, 1uL)
			.WriteVarint(11, (ulong)DateTimeOffset.Now.ToUnixTimeSeconds())
			.ToArray();
		return new ProtobufWriter().WriteVarint(1, 1uL).WriteVarint(2, 0uL).WriteBytes(3, Encoding.ASCII.GetBytes("OK"))
			.WriteBytes(4, array)
			.WriteBytes(5, array)
			.WriteBytes(6, new ProtobufWriter().WriteVarint(1, (ulong)serverEntryConfig.ServerId).WriteVarint(2, 0uL).WriteBytes(3, Encoding.UTF8.GetBytes(serverEntryConfig.DisplayName))
				.WriteVarint(4, 2uL)
				.WriteVarint(5, 0uL)
				.WriteVarint(6, 0uL)
				.WriteBytes(7, ReadOnlySpan<byte>.Empty)
				.WriteBytes(8, array)
				.ToArray())
			.ToArray();
	}

	private static async Task LogPlatformRequestAsync(HttpContext http, ServerLog log)
	{
		string text = string.Empty;
		long? contentLength = http.Request.ContentLength;
		if (contentLength.HasValue && contentLength.GetValueOrDefault() > 0)
		{
			http.Request.EnableBuffering();
			using StreamReader reader = new StreamReader(http.Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, -1, leaveOpen: true);
			text = await reader.ReadToEndAsync().ConfigureAwait(continueOnCapturedContext: false);
			http.Request.Body.Position = 0L;
			if (text.Length > 512)
			{
				text = text.Substring(0, 512) + "...";
			}
		}
		Dictionary<string, string> headers = http.Request.Headers.Where<KeyValuePair<string, StringValues>>(delegate(KeyValuePair<string, StringValues> h)
		{
			switch (h.Key)
			{
			case "Host":
			case "User-Agent":
			case "Content-Type":
			case "X-Requested-With":
				return true;
			default:
				return false;
			}
		}).ToDictionary((KeyValuePair<string, StringValues> h) => h.Key, (KeyValuePair<string, StringValues> h) => h.Value.ToString());
		log.Write(LogLevel.Info, "PLATFORM", JsonSerializer.Serialize(new
		{
			method = http.Request.Method,
			path = http.Request.Path.ToString(),
			query = http.Request.QueryString.ToString(),
			remote = http.Connection.RemoteIpAddress?.ToString(),
			headers = headers,
			body = text
		}, ServerConfig.JsonOptions));
	}
}
