using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed class AuthPending
{
	// Cold starts may take longer than 90 seconds. The game must still
    // start within five seconds of verification and consume the login once.
    private static readonly TimeSpan LoginLifetime = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _clock;

    public AuthPending() : this(TimeProvider.System) { }
    internal AuthPending(TimeProvider clock) => _clock = clock;

    private readonly object _gate = new object();

	private readonly Dictionary<string, List<(string Account, DateTimeOffset Expires, string RemoteIp)>> _pending = new Dictionary<string, List<(string, DateTimeOffset, string)>>(StringComparer.Ordinal);

	/// <summary>把远端地址统一成可比对的 IP 文本（去端口、去方括号、去 IPv4-mapped 前缀）。</summary>
	public static string NormalizeIp(string? remote)
	{
		if (string.IsNullOrWhiteSpace(remote))
		{
			return "";
		}
		string text = remote.Trim();
		if (text.StartsWith("["))
		{
			int end = text.IndexOf(']');
			if (end > 0)
			{
				text = text.Substring(1, end - 1);
			}
		}
		else
		{
			int first = text.IndexOf(':');
			int last = text.LastIndexOf(':');
			if (first > 0 && first == last)
			{
				text = text.Substring(0, last);
			}
		}
		if (text.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase))
		{
			text = text.Substring(7);
		}
		return text.ToLowerInvariant();
	}

	public static string NormalizeMac(string? mac)
	{
		if (string.IsNullOrEmpty(mac))
		{
			return "";
		}
		string text = mac.Trim().ToLowerInvariant().Replace(":", "")
			.Replace("-", "")
			.Replace(".", "");
		if (text.Length != 12 || !text.All((char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
		{
			return "";
		}
		return text;
	}


    private readonly Dictionary<string,(LocalLaunch.ProcessInfo Bridge, DateTimeOffset Verified, string Account)> _launches = new();

    internal void SetVerified(string account, string mac, LocalLaunch.ProcessInfo bridge, string? remoteIp = null)
    {
        lock (_gate)
        {
            SetInternal(account, mac, remoteIp);
            mac = NormalizeMac(mac);
            if (mac.Length != 0 && bridge != null && bridge.Name.Equals("DnfBridge.exe", StringComparison.OrdinalIgnoreCase))
                _launches[mac] = (bridge, _clock.GetUtcNow(), account);
        }
    }

    internal bool TryTakeLaunch(LocalLaunch.ProcessInfo game, out string account, out string mac)
    {
        account = mac = "";
        if (game == null || !game.Name.Equals("DNF.exe", StringComparison.OrdinalIgnoreCase)) return false;
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var matches = _launches.Where(pair =>
                pair.Value.Bridge.Id == game.Parent && game.Started >= pair.Value.Verified &&
                game.Started <= pair.Value.Verified.AddSeconds(5) && now < pair.Value.Verified.Add(LoginLifetime)).ToArray();
            if (matches.Length != 1) return false;
            var candidate = matches[0];
            if (!_pending.TryGetValue(candidate.Key, out var queue) || queue.Count != 1 ||
                queue[0].Account != candidate.Value.Account || queue[0].Expires <= now) return false;
            mac = candidate.Key;
            return TryTake(mac, out account);
        }
    }

	public void Set(string account, string mac)
	{
		lock (_gate)
		{
			SetInternal(account, mac, null);
		}
	}

	private void SetInternal(string account, string mac, string? remoteIp)
	{
		mac = NormalizeMac(mac);
		if (mac.Length == 0)
		{
			return;
		}
		_launches.Remove(mac);
		foreach (var old in _launches.Where(p=>p.Value.Verified.Add(LoginLifetime)<=_clock.GetUtcNow()).Select(p=>p.Key).ToArray())
			_launches.Remove(old);
		DateTimeOffset now = _clock.GetUtcNow();
		foreach (string item in new List<string>(_pending.Keys))
		{
			_pending[item].RemoveAll(((string Account, DateTimeOffset Expires, string RemoteIp) p) => p.Expires <= now);
			if (_pending[item].Count == 0)
			{
				_pending.Remove(item);
			}
		}
		if (!_pending.TryGetValue(mac, out List<(string, DateTimeOffset, string)> value))
		{
			value = (_pending[mac] = new List<(string, DateTimeOffset, string)>());
		}
		string ip = NormalizeIp(remoteIp);
		value.RemoveAll(((string Account, DateTimeOffset Expires, string RemoteIp) p) => p.Account == account);
		value.Add((account, now.Add(LoginLifetime), ip));
	}

	public bool TryTake(string mac, out string account)
	{
		lock (_gate)
		{
			account = "";
			mac = NormalizeMac(mac);
			if (mac.Length == 0)
			{
				return false;
			}
			if (!_pending.TryGetValue(mac, out List<(string, DateTimeOffset, string)> value))
			{
				return false;
			}
			value.RemoveAll(((string Account, DateTimeOffset Expires, string RemoteIp) p) => p.Expires <= _clock.GetUtcNow());
			if (value.Count == 0)
			{
				_pending.Remove(mac);
				return false;
			}
			_launches.Remove(mac);
			account = value[0].Item1;
			value.RemoveAt(0);
			if (value.Count == 0)
			{
				_pending.Remove(mac);
			}
			return true;
		}
	}

	/// <summary>
	/// 客户端未发送 opcode 585（缺少 MAC 认证包）时的兜底：按游戏连接来源 IP
	/// 取回同一来源刚通过 HTTP 登录器验证、尚未消费的待登录记录。
	/// 同一 IP 只有一条时直接消费；存在多条（同一公网出口多账号）时取最近验证的一条。
	/// </summary>
	public bool TryTakeByRemoteIp(string remoteIp, out string account, out string mac)
	{
		lock (_gate)
		{
			account = "";
			mac = "";
			string ip = NormalizeIp(remoteIp);
			if (ip.Length == 0)
			{
				return false;
			}
			DateTimeOffset now = _clock.GetUtcNow();
			(string Mac, string Account, DateTimeOffset Expires) best = ("", "", DateTimeOffset.MinValue);
			foreach (string key in new List<string>(_pending.Keys))
			{
				List<(string Account, DateTimeOffset Expires, string RemoteIp)> list = _pending[key];
				list.RemoveAll(((string Account, DateTimeOffset Expires, string RemoteIp) p) => p.Expires <= now);
				if (list.Count == 0)
				{
					_pending.Remove(key);
					continue;
				}
				foreach ((string Account, DateTimeOffset Expires, string RemoteIp) entry in list)
				{
					if (entry.RemoteIp.Length == 0 || !string.Equals(entry.RemoteIp, ip, StringComparison.Ordinal))
					{
						continue;
					}
					if (entry.Expires > best.Expires)
					{
						best = (key, entry.Account, entry.Expires);
					}
				}
			}
			if (best.Account.Length == 0)
			{
				return false;
			}
			if (!_pending.TryGetValue(best.Mac, out List<(string, DateTimeOffset, string)> queue))
			{
				return false;
			}
			int index = queue.FindIndex(((string Account, DateTimeOffset Expires, string RemoteIp) p) => p.Account == best.Account && p.Expires == best.Expires);
			if (index < 0)
			{
				return false;
			}
			queue.RemoveAt(index);
			if (queue.Count == 0)
			{
				_pending.Remove(best.Mac);
			}
			_launches.Remove(best.Mac);
			account = best.Account;
			mac = best.Mac;
			return true;
		}
	}
}
