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

	private readonly Dictionary<string, List<(string Account, DateTimeOffset Expires)>> _pending = new Dictionary<string, List<(string, DateTimeOffset)>>(StringComparer.Ordinal);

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

    internal void SetVerified(string account, string mac, LocalLaunch.ProcessInfo bridge)
    {
        lock (_gate)
        {
            Set(account, mac);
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
				_pending[item].RemoveAll(((string Account, DateTimeOffset Expires) p) => p.Expires <= now);
				if (_pending[item].Count == 0)
				{
					_pending.Remove(item);
				}
			}
			if (!_pending.TryGetValue(mac, out List<(string, DateTimeOffset)> value))
			{
				value = (_pending[mac] = new List<(string, DateTimeOffset)>());
			}
			value.RemoveAll(((string Account, DateTimeOffset Expires) p) => p.Account == account);
			value.Add((account, now.Add(LoginLifetime)));
		}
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
			if (!_pending.TryGetValue(mac, out List<(string, DateTimeOffset)> value))
			{
				return false;
			}
			value.RemoveAll(((string Account, DateTimeOffset Expires) p) => p.Expires <= _clock.GetUtcNow());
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
}
