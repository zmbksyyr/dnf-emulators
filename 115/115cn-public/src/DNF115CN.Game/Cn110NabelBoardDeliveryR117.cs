using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Per-recipient delivery cursor for the four Artificial God board families.
/// Successful stages are retained independently so a later socket failure
/// resumes at the first unconfirmed row instead of replaying the entire board.
/// </summary>
internal sealed class Cn110NabelBoardDeliveryR117
{
	private byte[] locations = Array.Empty<byte>();
	private readonly Dictionary<int, byte[]> objects = new();
	private byte[] buffs = Array.Empty<byte>();
	private byte[] parties = Array.Empty<byte>();

	public IReadOnlyCollection<int> KnownObjectTypes => objects.Keys.ToArray();

	public async Task<bool> PublishAsync(
		byte[] nextLocations,
		IReadOnlyDictionary<int, byte[]> nextObjects,
		Func<int, byte[]> removedObject,
		byte[] nextBuffs,
		byte[] nextParties,
		Func<byte[], Task<bool>> publishLocations,
		Func<byte[], Task<bool>> publishObject,
		Func<byte[], Task<bool>> publishBuffs,
		Func<byte[], Task<bool>> publishParties)
	{
		ArgumentNullException.ThrowIfNull(nextLocations);
		ArgumentNullException.ThrowIfNull(nextObjects);
		ArgumentNullException.ThrowIfNull(removedObject);
		ArgumentNullException.ThrowIfNull(nextBuffs);
		ArgumentNullException.ThrowIfNull(nextParties);
		ArgumentNullException.ThrowIfNull(publishLocations);
		ArgumentNullException.ThrowIfNull(publishObject);
		ArgumentNullException.ThrowIfNull(publishBuffs);
		ArgumentNullException.ThrowIfNull(publishParties);

		if (!locations.AsSpan().SequenceEqual(nextLocations))
		{
			if (!await publishLocations(nextLocations).ConfigureAwait(false))
				return false;
			locations = nextLocations.ToArray();
		}

		int[] types = objects.Keys.Concat(nextObjects.Keys).Distinct().OrderBy(type => type).ToArray();
		foreach (int type in types)
		{
			byte[] row = nextObjects.TryGetValue(type, out byte[]? current)
				? current
				: removedObject(type);
			if (objects.TryGetValue(type, out byte[]? delivered) && delivered.AsSpan().SequenceEqual(row))
				continue;
			if (!await publishObject(row).ConfigureAwait(false))
				return false;
			objects[type] = row.ToArray();
		}

		if (!buffs.AsSpan().SequenceEqual(nextBuffs))
		{
			if (!await publishBuffs(nextBuffs).ConfigureAwait(false))
				return false;
			buffs = nextBuffs.ToArray();
		}

		if (!parties.AsSpan().SequenceEqual(nextParties))
		{
			if (!await publishParties(nextParties).ConfigureAwait(false))
				return false;
			parties = nextParties.ToArray();
		}
		return true;
	}

	public async Task<bool> PublishBatchedAsync<TRow>(
		byte[] nextLocations,
		IReadOnlyDictionary<int, (TRow Row, byte[] Key)> nextObjects,
		Func<int, (TRow Row, byte[] Key)> removedObject,
		Func<IReadOnlyList<TRow>, byte[]> encodeBatch,
		byte[] nextBuffs,
		byte[] nextParties,
		Func<byte[], Task<bool>> publishLocations,
		Func<byte[], Task<bool>> publishObjectsBatch,
		Func<byte[], Task<bool>> publishBuffs,
		Func<byte[], Task<bool>> publishParties)
	{
		ArgumentNullException.ThrowIfNull(nextLocations);
		ArgumentNullException.ThrowIfNull(nextObjects);
		ArgumentNullException.ThrowIfNull(removedObject);
		ArgumentNullException.ThrowIfNull(encodeBatch);
		ArgumentNullException.ThrowIfNull(nextBuffs);
		ArgumentNullException.ThrowIfNull(nextParties);
		ArgumentNullException.ThrowIfNull(publishLocations);
		ArgumentNullException.ThrowIfNull(publishObjectsBatch);
		ArgumentNullException.ThrowIfNull(publishBuffs);
		ArgumentNullException.ThrowIfNull(publishParties);

		if (!locations.AsSpan().SequenceEqual(nextLocations))
		{
			if (!await publishLocations(nextLocations).ConfigureAwait(false))
				return false;
			locations = nextLocations.ToArray();
		}

		int[] types = objects.Keys.Concat(nextObjects.Keys).Distinct().OrderBy(type => type).ToArray();
		List<(int Type, TRow Row, byte[] Key)> changed = new();
		foreach (int type in types)
		{
			(TRow row, byte[] key) = nextObjects.TryGetValue(type, out (TRow Row, byte[] Key) current)
				? current
				: removedObject(type);
			if (objects.TryGetValue(type, out byte[]? delivered) && delivered.AsSpan().SequenceEqual(key))
				continue;
			changed.Add((type, row, key));
		}

		if (changed.Count > 0)
		{
			byte[] batchPacket = encodeBatch(changed.Select(item => item.Row).ToArray());
			if (!await publishObjectsBatch(batchPacket).ConfigureAwait(false))
				return false;
			foreach ((int type, _, byte[] key) in changed)
			{
				objects[type] = key.ToArray();
			}
		}

		if (!buffs.AsSpan().SequenceEqual(nextBuffs))
		{
			if (!await publishBuffs(nextBuffs).ConfigureAwait(false))
				return false;
			buffs = nextBuffs.ToArray();
		}

		if (!parties.AsSpan().SequenceEqual(nextParties))
		{
			if (!await publishParties(nextParties).ConfigureAwait(false))
				return false;
			parties = nextParties.ToArray();
		}
		return true;
	}
}
