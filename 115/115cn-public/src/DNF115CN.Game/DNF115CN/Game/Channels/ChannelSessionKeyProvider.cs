using System;
using System.Threading;
using DNF115CN.Protocol.Crypto;

namespace DNF115CN.Game.Channels;

public sealed class ChannelSessionKeyProvider(string keySuffix, TimeProvider? time = null)
{
	private readonly TimeProvider _time = time ?? TimeProvider.System;

	private readonly Lock _gate = new Lock();

	private ChannelSessionKey? _cached;

	private DateOnly _cachedDay;

	public string KeySuffix { get; } = keySuffix;

	public ChannelSessionKey Current()
	{
		DateOnly dateOnly = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
		using (_gate.EnterScope())
		{
			if (_cached == null || _cachedDay != dateOnly)
			{
				_cached = new ChannelSessionKey(KeySuffix, _time);
				_cachedDay = dateOnly;
			}
			return _cached;
		}
	}
}
