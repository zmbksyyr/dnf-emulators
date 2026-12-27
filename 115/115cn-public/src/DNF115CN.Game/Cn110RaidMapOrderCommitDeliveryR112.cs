using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110RaidMapOrderCommitDeliveryR112(byte[] request, byte[] response, byte[]? broadcast)
{
	public byte[] Request { get; } = request;
	private readonly byte[] response = response;
	private readonly byte[]? broadcast = broadcast;
	private readonly HashSet<long> broadcastConfirmed = new();
	private bool responseConfirmed;

	public bool Matches(ReadOnlySpan<byte> replay) => replay.SequenceEqual(Request);

	public async Task<bool> PublishAsync(
		IReadOnlyCollection<long> recipients,
		Func<long, byte[], Task<bool>> publishBroadcast,
		Func<byte[], Task<bool>> publishResponse)
	{
		if (broadcast != null)
		{
			foreach (long recipient in recipients.Distinct())
			{
				if (!broadcastConfirmed.Contains(recipient) &&
					await publishBroadcast(recipient, broadcast).ConfigureAwait(false))
				{
					broadcastConfirmed.Add(recipient);
				}
			}
			if (!recipients.All(broadcastConfirmed.Contains))
			{
				return false;
			}
		}

		if (!responseConfirmed)
		{
			responseConfirmed = await publishResponse(response).ConfigureAwait(false);
		}
		return responseConfirmed;
	}
}
