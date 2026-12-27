using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110NabelPartyCreateDeliveryR110(byte[] request)
{
	public byte[] Request { get; } = request;

	public byte Stage { get; private set; }

	public bool Matches(ReadOnlySpan<byte> replay) => replay.SequenceEqual(Request);

	public async Task<bool> PublishAsync(Func<Task<bool>> publishRoster, Action rosterConfirmed, Func<Task<bool>> publishResponse)
	{
		if (Stage == 0)
		{
			if (!await publishRoster().ConfigureAwait(false))
			{
				return false;
			}
			Stage = 1;
		}

		rosterConfirmed();
		if (Stage == 1)
		{
			if (!await publishResponse().ConfigureAwait(false))
			{
				return false;
			}
			Stage = 2;
		}

		return true;
	}
}
