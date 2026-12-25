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

    private sealed record Login(string Account, DateTimeOffset Verified, LocalLaunch.ProcessInfo Launcher);
    private readonly Dictionary<(string Mac, string Ip), Login> _pending = new();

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


    private void Prune(DateTimeOffset now)
    {
        foreach (var key in _pending.Where(x => x.Value.Verified.Add(LoginLifetime) <= now).Select(x => x.Key).ToArray())
            _pending.Remove(key);
    }

    public void Set(string account, string mac) => SetVerified(account, mac, null);

    internal void SetVerified(string account, string mac, LocalLaunch.ProcessInfo bridge, string? remoteIp = null)
    {
        mac = NormalizeMac(mac);
        if (mac.Length == 0 || string.IsNullOrEmpty(account)) return;
        if (bridge != null && !string.Equals(bridge.Name, "DnfBridge.exe", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(bridge.Name, "dnf_launcher.exe", StringComparison.OrdinalIgnoreCase))
            bridge = null;
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            Prune(now);
            // A failed start leaves no game connection. A retry supersedes that verification.
            _pending[(mac, NormalizeIp(remoteIp))] = new Login(account, now, bridge);
        }
    }

    private static bool Matches(Login login, LocalLaunch.ProcessInfo game) =>
        game != null && login.Launcher != null && game.Parent == login.Launcher.Id &&
        string.Equals(game.Name, "DNF.exe", StringComparison.OrdinalIgnoreCase) &&
        game.Started >= login.Verified && game.Started <= login.Verified.AddSeconds(5);

    internal bool TryTakeLaunch(LocalLaunch.ProcessInfo game, out string account, out string mac)
    {
        lock (_gate)
        {
            account = mac = "";
            Prune(_clock.GetUtcNow());
            var hits = _pending.Where(x => Matches(x.Value, game)).Take(2).ToArray();
            if (hits.Length != 1) return false;
            var hit = hits[0];
            _pending.Remove(hit.Key);
            account = hit.Value.Account;
            mac = hit.Key.Mac;
            return true;
        }
    }

    // In-process callers without a socket must have a unique candidate.
    public bool TryTake(string mac, out string account)
    {
        lock (_gate)
        {
            account = "";
            mac = NormalizeMac(mac);
            Prune(_clock.GetUtcNow());
            var keys = _pending.Keys.Where(k => k.Mac == mac).Take(2).ToArray();
            if (keys.Length != 1) return false;
            account = _pending[keys[0]].Account;
            _pending.Remove(keys[0]);
            return true;
        }
    }

    internal bool TryTake(string mac, string remote, LocalLaunch.ProcessInfo game, out string account)
    {
        lock (_gate)
        {
            account = "";
            var key = (NormalizeMac(mac), NormalizeIp(remote));
            Prune(_clock.GetUtcNow());
            if (key.Item2.Length == 0 || !_pending.TryGetValue(key, out var login)) return false;
            if (login.Launcher != null && !Matches(login, game)) return false;
            _pending.Remove(key);
            account = login.Account;
            return true;
        }
    }
}
