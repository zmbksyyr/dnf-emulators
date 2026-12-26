using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110LegacyRaidTownRestoreDeliveryR108
{
	private bool userStateRestored;

	public async Task PublishAsync(
		bool restoreRequired,
		Func<Task> restoreUserState,
		Func<Task> moveTown)
	{
		if (restoreRequired && !userStateRestored)
		{
			await restoreUserState().ConfigureAwait(false);
			userStateRestored = true;
		}

		await moveTown().ConfigureAwait(false);
	}
}
