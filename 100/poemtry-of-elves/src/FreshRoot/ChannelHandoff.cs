using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Only a validated session can grant a one-use switch ticket. C585 and C2
// identify the device; the source endpoint can change during a switch.
public sealed class ChannelHandoff
{
	private readonly object _gate = new object();

	private readonly Dictionary<string, List<(string Account, string RemoteIp, DateTimeOffset Expires)>> _tickets = new Dictionary<string, List<(string, string, DateTimeOffset)>>(StringComparer.Ordinal);

	private readonly FileLog? _log;

	public ChannelHandoff(FileLog? log = null)
	{
		_log = log;
	}

    // A fresh password login on a shared PC supersedes the previous user's switch,
    // even when the previous connection had a different public IP.
    internal void RevokeDevice(string normalizedMac)
    {
        lock (_gate) _tickets.Remove(normalizedMac);
    }

	public void Grant(string account, string mac, string remoteIp)
	{
		lock (_gate)
		{
			mac = AuthPending.NormalizeMac(mac);
			if (mac.Length == 0 || string.IsNullOrEmpty(account))
			{
				return;
			}
			DateTimeOffset now = DateTimeOffset.UtcNow;
			Prune(now);
			if (!_tickets.TryGetValue(mac, out var value))
			{
				value = (_tickets[mac] = new List<(string, string, DateTimeOffset)>());
			}
			value.RemoveAll(((string Account, string RemoteIp, DateTimeOffset Expires) p) => p.Account == account);
			value.Add((account, AuthPending.NormalizeIp(remoteIp), now.AddSeconds(30.0)));
		}
	}

	public bool TryTake(string mac, string remoteIp, out string account)
	{
		lock (_gate)
		{
			account = "";
			mac = AuthPending.NormalizeMac(mac);
			if (mac.Length == 0)
			{
				return false;
			}
			if (!_tickets.TryGetValue(mac, out var value))
			{
				return false;
			}
			DateTimeOffset now = DateTimeOffset.UtcNow;
			value.RemoveAll(((string Account, string RemoteIp, DateTimeOffset Expires) p) => p.Expires <= now);
			if (value.Count == 0)
			{
				_tickets.Remove(mac);
				return false;
			}
            var ip = AuthPending.NormalizeIp(remoteIp);
            if (ip.Length == 0) return false;
            int index = value.FindIndex(t => t.RemoteIp == ip);
            if (index < 0)
            {
                if (value.Count != 1 || !AuthPending.CanFollowDevice(mac, value[0].RemoteIp, ip)) return false;
                index = 0;
                _log?.Write("DIAG channel-handoff gateway changed, one matching ticket");
            }
            else if (value.Count(t => t.RemoteIp == ip) != 1) return false;
            account = value[index].Account;
            value.RemoveAt(index);
            if (value.Count == 0) _tickets.Remove(mac);
            return true;
		}
	}

	private void Prune(DateTimeOffset now)
	{
		foreach (string item in new List<string>(_tickets.Keys))
		{
			_tickets[item].RemoveAll(((string Account, string RemoteIp, DateTimeOffset Expires) p) => p.Expires <= now);
			if (_tickets[item].Count == 0)
			{
				_tickets.Remove(item);
			}
		}
	}

}
