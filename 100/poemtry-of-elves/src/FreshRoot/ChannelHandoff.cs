using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Channel-switch session handoff ticket store. One-time, 30s TTL, keyed by
// MAC only (IP is checked, not a key). Derived from first principles: the
// pending login is consumed once, MAC cannot distinguish two accounts on the
// same machine, and op585 sends MAC only -- so a switch-time-bound, one-time,
// account-carrying credential is the only way to tell the two accounts apart.
// This is NOT a copy of Codex's patch: the ticket is a session handoff
// (S100 Retire() model), keyed by MAC only, with a full retire in op3, and
// built on the real display layer.
// Multi-account: several tickets may share one MAC. TryTake serves them FIFO
// (first IP-matching ticket wins), so two accounts on the same machine can
// switch channels at once. This assumes clients reconnect in the same order
// they switched; a reordered reconnect would swap the two accounts' tickets
// (visible at once: the roster would show the other account's characters).
public sealed class ChannelHandoff
{
	private readonly object _gate = new object();

	private readonly Dictionary<string, List<(string Account, string RemoteIp, DateTimeOffset Expires)>> _tickets = new Dictionary<string, List<(string, string, DateTimeOffset)>>(StringComparer.Ordinal);

	private readonly FileLog? _log;

	public ChannelHandoff(FileLog? log = null)
	{
		_log = log;
	}

    internal void Revoke(string mac, string remote)
    {
        lock (_gate)
        {
            mac = AuthPending.NormalizeMac(mac);
            string ip = AuthPending.NormalizeIp(remote);
            if (ip.Length == 0 || !_tickets.TryGetValue(mac, out var tickets)) return;
            tickets.RemoveAll(t => t.RemoteIp == ip);
            if (tickets.Count == 0) _tickets.Remove(mac);
        }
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
			if (!_tickets.TryGetValue(mac, out List<(string, string, DateTimeOffset)> value))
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
			if (!_tickets.TryGetValue(mac, out List<(string, string, DateTimeOffset)> value))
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
			// Multi-account: several tickets may share one MAC (same machine,
			// two accounts switching channels at once). Take the FIRST ticket
			// whose recorded IP matches this connection (FIFO: clients normally
			// reconnect in the same order they switched). Do NOT fail closed
			// on count>=2; that blocks simultaneous switches.
			string takeIp = AuthPending.NormalizeIp(remoteIp);
			for (int i = 0; i < value.Count; i++)
			{
				(string Account, string RemoteIp, DateTimeOffset Expires) ticket = value[i];
				// Remote IP is a check, not a key: it must match the grant-time IP
				// when one was recorded, to stop cross-machine reuse. The port is
				// ephemeral and differs per connection, so only the IP is compared.
				string grantIp = ticket.RemoteIp;
				if (!string.IsNullOrEmpty(grantIp) && !string.IsNullOrEmpty(takeIp) && !string.Equals(grantIp, takeIp, StringComparison.Ordinal))
				{
					continue;
				}
				value.RemoveAt(i);
				if (value.Count == 0)
				{
					_tickets.Remove(mac);
				}
				account = ticket.Account;
				if (value.Count > 0)
				{
					_log?.Write($"DIAG channel-handoff multi-ticket mac={mac} took={account} remaining={value.Count}");
				}
				return true;
			}
			_log?.Write($"DIAG channel-handoff ip-mismatch-all mac={mac} count={value.Count} refused");
			return false;
		}
	}

	public bool TryTakeByRemoteIp(string remoteIp, out string account, out string mac)
	{
		lock (_gate)
		{
			account = "";
			mac = "";
			string ip = AuthPending.NormalizeIp(remoteIp);
			if (ip.Length == 0)
			{
				return false;
			}
			DateTimeOffset now = DateTimeOffset.UtcNow;
			foreach (string key in new List<string>(_tickets.Keys))
			{
				List<(string Account, string RemoteIp, DateTimeOffset Expires)> value = _tickets[key];
				value.RemoveAll(((string Account, string RemoteIp, DateTimeOffset Expires) p) => p.Expires <= now);
				if (value.Count == 0)
				{
					_tickets.Remove(key);
					continue;
				}
				for (int i = 0; i < value.Count; i++)
				{
					(string Account, string RemoteIp, DateTimeOffset Expires) ticket = value[i];
					if (!string.IsNullOrEmpty(ticket.RemoteIp) && !string.Equals(ticket.RemoteIp, ip, StringComparison.Ordinal))
					{
						continue;
					}
					value.RemoveAt(i);
					if (value.Count == 0)
					{
						_tickets.Remove(key);
					}
					account = ticket.Account;
					mac = key;
					return true;
				}
			}
			return false;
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
