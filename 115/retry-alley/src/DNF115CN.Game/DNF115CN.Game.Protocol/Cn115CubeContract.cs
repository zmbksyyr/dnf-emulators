using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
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

        public long Epoch = -1;
	}

	private readonly TimeProvider clock = time ?? TimeProvider.System;

	private readonly ConditionalWeakTable<GameConnectionState, Sent> sent = new ConditionalWeakTable<GameConnectionState, Sent>();

	public Cn115PassActivities? PassActivities { get; set; }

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

	public InventoryUseResult? Select(CharacterRecord character, CubeContractCn115.Request request, string run, string key, Action? ensureCurrentSelection = null)
	{
		if (request.Selection != byte.MaxValue && request.Selection >= catalog.Choices.Count)
		{
			return null;
		}
		return selections.Select(character.AccountId, character.Id, 97, request.Selection, clock.GetUtcNow().ToUnixTimeMilliseconds(), catalog.SelectionCooldownMilliseconds, run, catalog.DungeonChanges, key, new byte[2] { request.Opaque, request.Selection }, CubeContractCn115.Reply(request), ensureCurrentSelection);
	}

	public bool Consume(CharacterRecord character, SkillMaterialRequestCn115 request, string operationKey, Action? ensureCurrentSelection = null)
	{
		if (request.List != 0 || request.Entries.Count != 1)
		{
			return false;
		}
		SkillMaterialEntryCn115 skillMaterialEntryCn = request.Entries[0];
		byte[] identity = new byte[15];
        BinaryPrimitives.WriteUInt32LittleEndian(identity, skillMaterialEntryCn.Reason);
        BinaryPrimitives.WriteUInt16LittleEndian(identity.AsSpan(4), skillMaterialEntryCn.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(identity.AsSpan(6), skillMaterialEntryCn.Item);
        BinaryPrimitives.WriteUInt32LittleEndian(identity.AsSpan(10), skillMaterialEntryCn.Count);
        identity[14] = request.List;
        ensureCurrentSelection?.Invoke();
        if (items.FindUse(character.AccountId, character.Id, operationKey, identity) is { } committed)
            return committed.Response.AsSpan().SequenceEqual(new byte[] { 1 });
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
		IReadOnlyList<ActivityStateGrant> grants = Array.Empty<ActivityStateGrant>();
		if (PassActivities != null)
		{
			string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"item={skillMaterialEntryCn.Item}|count={skillMaterialEntryCn.Count}|selection={b}"))).ToLowerInvariant();
			grants = PassActivities.ProgressGrants(character, "UseSkill_Cube", operationKey, 1, fingerprint);
		}
		long now = clock.GetUtcNow().ToUnixTimeSeconds();
        return items.ConsumeSharedMaterials(character.AccountId, character.Id,
            new Dictionary<uint, uint> { [skillMaterialEntryCn.Item] = skillMaterialEntryCn.Count },
            new CubeContractConsumption(97, b, now), grants, now, operationKey, identity, ensureCurrentSelection);
	}

	public async Task SendSnapshotAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
	{
		if (connection.Session.AccountId != account || connection.Session.SelectedCharacterId != character)
		{
			return;
		}
        Cn115TitleSync.SelectionToken selectionToken = Cn115TitleSync.CaptureSelection(connection);
        using var selectedRequest = CancellationTokenSource.CreateLinkedTokenSource(ct, selectionToken.Cancellation);
        ct = selectedRequest.Token;
        string? sessionToken = connection.Session.Token;
        byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
        bool IsSelected() => !ct.IsCancellationRequested
            && Cn115TitleSync.IsCurrentSelection(connection, account, character, selectionToken)
            && ReferenceEquals(connection.Session.Token, sessionToken)
            && ReferenceEquals(connection.Cn115KeyMaterial, cn115KeyMaterial);
        if (!IsSelected()) return;
		if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
		{
			byte selection = Current(account, character);
			Sent previous = sent.GetOrCreateValue(connection);
			if (!previous.Initialized || previous.Epoch != selectionToken.Epoch || previous.Character != character || previous.Selection != selection)
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 889, Cn115PacketCipher.Transform(cn115KeyMaterial, 889, CubeContractCn115.Snapshot(options.CubeContractSnapshotOpaqueByte, selection), encrypt: true)), "CN115 saved cube contract selection", ct);
                if (!IsSelected()) return;
                previous.Epoch = selectionToken.Epoch;
				previous.Character = character;
				previous.Selection = selection;
				previous.Initialized = true;
			}
		}
	}

	public void Acknowledged(GameConnectionState connection, long character, byte selection)
	{
		Sent orCreateValue = sent.GetOrCreateValue(connection);
        orCreateValue.Epoch = Cn115TitleSync.CaptureSelection(connection).Epoch;
		orCreateValue.Character = character;
		orCreateValue.Selection = selection;
		orCreateValue.Initialized = true;
	}
}
