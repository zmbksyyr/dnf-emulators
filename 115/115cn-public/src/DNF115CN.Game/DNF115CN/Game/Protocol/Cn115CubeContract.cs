using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115CubeContract(SqliteCubeContractStore selections, SqlitePremiumStore premiums, SqliteInventoryStore items, PvfCubeContractCatalog catalog, Cn115BootstrapOptions options, TimeProvider? time = null)
{
	private sealed class Sent
	{
		public long Character;

		public byte Selection;

		public bool Initialized;
	}

	private readonly TimeProvider clock = time ?? TimeProvider.System;

	private readonly ConditionalWeakTable<GameConnectionState, Sent> sent = new ConditionalWeakTable<GameConnectionState, Sent>();

	public byte Current(long account, long character)
	{
		long now = clock.GetUtcNow().ToUnixTimeSeconds();
		if (!premiums.List(account).Any((PremiumState p) => p.Type == 97 && p.UntilSeconds > now))
		{
			return byte.MaxValue;
		}
		byte b = selections.Read(account, character);
		if (b >= catalog.Choices.Count)
		{
			return byte.MaxValue;
		}
		return b;
	}

	public InventoryUseResult? Select(CharacterRecord character, CubeContractCn115.Request request, string run, string key)
	{
		if (request.Selection != byte.MaxValue && request.Selection >= catalog.Choices.Count)
		{
			return null;
		}
		return selections.Select(character.AccountId, character.Id, 97, request.Selection, clock.GetUtcNow().ToUnixTimeMilliseconds(), catalog.SelectionCooldownMilliseconds, run, catalog.DungeonChanges, key, new byte[2] { request.Opaque, request.Selection }, CubeContractCn115.Reply(request));
	}

	public bool Consume(CharacterRecord character, SkillMaterialRequestCn115 request, (ushort Sequence, byte[] Identity)? cast = null)
	{
		if (request.List != 0 || request.Entries.Count != 1)
		{
			return false;
		}
		SkillMaterialEntryCn115 skillMaterialEntryCn = request.Entries[0];
		byte b = selections.Read(character.AccountId, character.Id);
		uint reason = skillMaterialEntryCn.Reason;
		bool flag = ((reason == 3 || reason == 5) ? true : false);
		if (!flag || b >= catalog.Choices.Count)
		{
			return false;
		}
		PvfCubeContractCatalog.Choice choice = catalog.Choices[b];
		if (skillMaterialEntryCn.Item != choice.Material || skillMaterialEntryCn.Count != choice.Count || skillMaterialEntryCn.Slot < 363 || skillMaterialEntryCn.Slot - 363 >= SqliteAccountMaterialStore.ItemIds.Count || SqliteAccountMaterialStore.ItemIds[skillMaterialEntryCn.Slot - 363] != skillMaterialEntryCn.Item)
		{
			return false;
		}
		return items.ConsumeSharedMaterials(character.AccountId, character.Id, new Dictionary<uint, uint> { [skillMaterialEntryCn.Item] = skillMaterialEntryCn.Count }, new CubeContractConsumption(97, b, clock.GetUtcNow().ToUnixTimeSeconds()), cast);
	}

	public async Task SendSnapshotAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
	{
		if (connection.Session.AccountId != account || connection.Session.SelectedCharacterId != character)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
		{
			byte selection = Current(account, character);
			Sent previous = sent.GetOrCreateValue(connection);
			if (!previous.Initialized || previous.Character != character || previous.Selection != selection)
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 889, Cn115PacketCipher.Transform(cn115KeyMaterial, 889, CubeContractCn115.Snapshot(options.CubeContractSnapshotOpaqueByte, selection), encrypt: true)), "CN115 saved cube contract selection", ct);
				previous.Character = character;
				previous.Selection = selection;
				previous.Initialized = true;
			}
		}
	}

	public void Acknowledged(GameConnectionState connection, long character, byte selection)
	{
		Sent orCreateValue = sent.GetOrCreateValue(connection);
		orCreateValue.Character = character;
		orCreateValue.Selection = selection;
		orCreateValue.Initialized = true;
	}
}
