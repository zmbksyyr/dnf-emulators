using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110NabelAuctionDepartureDeliveryR109(byte[] body)
{
	public byte[] Body { get; } = body;

	public bool Confirmed { get; private set; }

	public bool Matches(ReadOnlySpan<byte> replay) => replay.SequenceEqual(Body);

	public async Task<bool> PublishAsync(Func<Task<bool>> publishResponse)
	{
		if (!Confirmed)
		{
			Confirmed = await publishResponse().ConfigureAwait(false);
		}

		return Confirmed;
	}
}
