using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Projects an already committed title move from the authoritative inventory.</summary>
public sealed class Cn115TitleInventoryProjection(
	Cn115Inventory inventory,
	ICharacterStore characters,
	IProtocolLog log)
{
	public async Task SendAsync(GameConnectionState connection, long accountId, long characterId, bool refreshEquipment, CancellationToken ct, Cn115TitleOperationSelection? operation = null)
	{
		operation ??= Cn115TitleOperationSelection.Capture(connection, accountId, characterId);
		using CancellationTokenSource selection = CancellationTokenSource.CreateLinkedTokenSource(ct, connection.Disconnected, operation.Selection.Cancellation);
		ct = selection.Token;
		try
		{
			operation.EnsureCurrent(ct);
			CharacterRecord character = characters.Find(accountId, characterId)
				?? throw new InvalidDataException("Committed title character is no longer available for inventory projection");
			// BuildBags reads the persisted 212-byte item states. Its first packet is space0.
			// SendBagsAsync's Ensure operations can migrate unrelated inventory rows.
			byte[][] bags = inventory.BuildBags(connection, character, inventory.Items(character));
			if (bags.Length == 0)
			{
				throw new InvalidDataException("Committed title inventory projection has no space-0 snapshot");
			}
			// The first equipment projection can populate lazy PVF catalogs. Build from
			// the established refresh pipeline before starting the transport budget.
			byte[][] refresh = refreshEquipment ? inventory.BuildRefresh(connection, character) : Array.Empty<byte[]>();
			using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct, connection.Disconnected);
			budget.CancelAfter(TimeSpan.FromSeconds(2));
			operation.EnsureCurrent(ct);
			await operation.SendAsync(bags[0], "CN115 title committed inventory projection space=0", budget.Token).ConfigureAwait(false);
			operation.EnsureCurrent(ct);
			if (refreshEquipment)
			{
				operation.EnsureCurrent(ct);
				await operation.SendAsync(refresh[0], "CN115 saved equipment appearance", budget.Token).ConfigureAwait(false);
				operation.EnsureCurrent(ct);
				await operation.SendAsync(refresh[1], "CN115 saved equipment stats", budget.Token).ConfigureAwait(false);
				operation.EnsureCurrent(ct);
				if (refresh.Length == 3)
				{
					operation.EnsureCurrent(ct);
					await operation.SendAsync(refresh[2], "CN115 restore scene state after equipment refresh", budget.Token).ConfigureAwait(false);
					operation.EnsureCurrent(ct);
				}
			}
			log.Write(ProtocolLogLevel.Info, "TITLE-INVENTORY",
				$"character={characterId} committed=1 bag=0 projected=1 equipmentRefresh={(refreshEquipment ? 1 : 0)}", connection.ConnectionId);
		}
		catch (OperationCanceledException) when (!operation.IsCurrent())
		{
			log.Write(ProtocolLogLevel.Info, "TITLE-INVENTORY",
				$"character={characterId} committed=1 projection=stopped reason=stale-selection", connection.ConnectionId);
			throw;
		}
		catch (Exception ex)
		{
			// Never imply a rollback or write again after this projection fails.
			log.Write(ProtocolLogLevel.Warn, "TITLE-INVENTORY",
				$"character={characterId} committed=1 projection=failed {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			throw;
		}
	}
}
