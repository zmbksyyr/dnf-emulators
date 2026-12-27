using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110InaePartyRosterDeliveryR111
{
	private byte[] body = Array.Empty<byte>();
	private readonly HashSet<long> confirmed = new();

	public async Task<bool> PublishAsync(
		IReadOnlyCollection<long> recipients,
		byte[] nextBody,
		Func<long, byte[], Task<bool>> publish)
	{
		if (!body.AsSpan().SequenceEqual(nextBody))
		{
			body = (byte[])nextBody.Clone();
			confirmed.Clear();
		}

		bool complete = true;
		foreach (long recipient in recipients.Distinct())
		{
			if (confirmed.Contains(recipient))
			{
				continue;
			}
			if (await publish(recipient, body).ConfigureAwait(false))
			{
				confirmed.Add(recipient);
			}
			else
			{
				complete = false;
			}
		}

		return complete && recipients.All(confirmed.Contains);
	}
}
