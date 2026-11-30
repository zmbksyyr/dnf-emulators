using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed class AuthPending
{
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

	public void Set(string account, string mac)
	{
		lock (_gate)
		{
			mac = NormalizeMac(mac);
			if (mac.Length == 0)
			{
				return;
			}
			DateTimeOffset now = DateTimeOffset.UtcNow;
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
			value.Add((account, now.AddMinutes(5.0)));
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
			value.RemoveAll(((string Account, DateTimeOffset Expires) p) => p.Expires <= DateTimeOffset.UtcNow);
			if (value.Count == 0)
			{
				_pending.Remove(mac);
				return false;
			}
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
