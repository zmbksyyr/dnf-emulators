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
public sealed class ChannelHandoff
{
	private readonly object _gate = new object();

	private readonly Dictionary<string, List<(string Account, string RemoteIp, DateTimeOffset Expires)>> _tickets = new Dictionary<string, List<(string, string, DateTimeOffset)>>(StringComparer.Ordinal);

	private readonly FileLog? _log;

	public ChannelHandoff(FileLog? log = null)
	{
		_log = log;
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
			value.Add((account, IpOf(remoteIp), now.AddSeconds(30.0)));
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
			if (value.Count >= 2)
			{
				// Ambiguous: two accounts on the same MAC both switching.
				// Fail closed: refuse, switch one account at a time.
				_log?.Write($"DIAG channel-handoff ambiguous mac={mac} count={value.Count} refused");
				return false;
			}
			(string Account, string RemoteIp, DateTimeOffset Expires) ticket = value[0];
			// Remote IP is a check, not a key: it must match the grant-time IP
			// when one was recorded, to stop cross-machine reuse. The port is
			// ephemeral and differs per connection, so only the IP is compared.
			string grantIp = ticket.RemoteIp;
			string takeIp = IpOf(remoteIp);
			if (!string.IsNullOrEmpty(grantIp) && !string.IsNullOrEmpty(takeIp) && !string.Equals(grantIp, takeIp, StringComparison.Ordinal))
			{
				_log?.Write($"DIAG channel-handoff ip-mismatch mac={mac} account={ticket.Account} grantIp={grantIp} takeIp={takeIp}");
				return false;
			}
			value.RemoveAt(0);
			if (value.Count == 0)
			{
				_tickets.Remove(mac);
			}
			account = ticket.Account;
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

	private static string IpOf(string? remote)
	{
		if (string.IsNullOrEmpty(remote))
		{
			return "";
		}
		int idx = remote.LastIndexOf(':');
		if (idx > 0)
		{
			return remote.Substring(0, idx);
		}
		return remote;
	}
}
