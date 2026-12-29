using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115BuffSwap(SqliteBuffSwapStore saved, SqliteInventoryStore items, SqliteStorageStore storage, Cn115Inventory inventory, PvfBuffSwapCatalog catalog)
{
	private sealed class Sent
	{
		public long Character;

		public long Revision = -1L;

		public byte[] Body = Array.Empty<byte>();
	}

	private readonly ConditionalWeakTable<GameConnectionState, Sent> sent = new ConditionalWeakTable<GameConnectionState, Sent>();

	private bool Learned(CharacterRecord c, ushort skill)
	{
		if (skill != 0)
		{
			Cn115Skills? skills = inventory.Skills;
			if (skills == null)
			{
				return false;
			}
			return skills.Read(c)[0].Skills.Any((LearnedSkillRecord s) => s.Id == skill && s.Level > 0);
		}
		return true;
	}

	private bool SkillAllowed(CharacterRecord c, ushort skill)
	{
		string text = inventory.JobToken(c);
		if (text != null && catalog.Supports(text, c.Growth, skill))
		{
			return Learned(c, skill);
		}
		return false;
	}

	private bool Allows(CharacterRecord c, ushort skill, byte target, InventoryItemRecord item)
	{
		if (target <= 26 && target != 11)
		{
			PvfEquipmentRules.Rule rule = inventory.Rule(item.Item);
			if ((object)rule != null)
			{
				string text = inventory.JobToken(c);
				if (text != null && inventory.CanPlace(c, item, new ItemAddress(3, target)) && !catalog.Locked(text, c.Growth, c.Awakening, skill, rule.Type))
				{
					if (item.Address.Space == 3)
					{
						return item.Address.Slot == target;
					}
					byte space = item.Address.Space;
					if (((uint)space <= 1u || space == 7) ? true : false)
					{
						return inventory.CanPlace(c, item, item.Address);
					}
					space = item.Address.Space;
					bool flag = ((space == 2 || space == 49) ? true : false);
					if (!flag || inventory.Shape(item.Item) != TownEquipmentCn115.Shape.Ordinary)
					{
						return false;
					}
					StorageSnapshot storageSnapshot = storage.Read(c.AccountId, c.Id);
					if (item.Address.Slot >= 0)
					{
						return item.Address.Slot < ((item.Address.Space == 2) ? storageSnapshot.FirstCapacity : storageSnapshot.SecondCapacity);
					}
					return false;
				}
			}
		}
		return false;
	}

	public InventoryUseResult Edit(CharacterRecord c, string key, byte[] identity)
	{
		BuffSwapCn115.Request r = BuffSwapCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = items.FindUse(c.AccountId, c.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (r.Target > 50 || !SkillAllowed(c, r.Skill))
		{
			throw new InvalidDataException("Unsupported or unlearned buff skill");
		}
		InventoryItemRecord inventoryItemRecord = null;
		if (r.Target == 50)
		{
			if (!r.Empty)
			{
				throw new InvalidDataException("Skill selection must have an empty source");
			}
		}
		else if (!r.Empty)
		{
			if (r.Slot > 32767)
			{
				throw new InvalidDataException("Invalid buff source slot");
			}
			inventoryItemRecord = items.List(c.AccountId, c.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(r.Space, (short)r.Slot));
			if ((object)inventoryItemRecord == null || !Allows(c, r.Skill, r.Target, inventoryItemRecord))
			{
				throw new InvalidDataException("Invalid buff equipment source");
			}
		}
		return saved.Save(c, r.Skill, r.Target, inventoryItemRecord, key, identity, BuffSwapCn115.Result(success: true, 19)) ?? throw new InvalidDataException("Buff source or skill changed concurrently");
	}

	public byte[] Snapshot(CharacterRecord c)
	{
		BuffSwapRecord buffSwapRecord = saved.Read(c.AccountId, c.Id);
		if ((object)buffSwapRecord == null)
		{
			return BuffSwapCn115.Snapshot(0, Array.Empty<BuffSwapCn115.Entry>());
		}
		ushort skill = (ushort)(SkillAllowed(c, buffSwapRecord.Skill) ? buffSwapRecord.Skill : 0);
		return BuffSwapCn115.Snapshot(skill, (from r in buffSwapRecord.Registrations
			where Allows(c, skill, r.Target, r.Item)
			select new BuffSwapCn115.Entry(r.Target, r.Item.Address.Space, checked((ushort)r.Item.Address.Slot))).ToArray());
	}

	public async Task SendAsync(GameConnectionState connection, CharacterRecord c, bool force, CancellationToken ct)
	{
		connection.TrackCharacterProjection();
		if (connection.Session.AccountId != c.AccountId || connection.Session.SelectedCharacterId != c.Id)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
		{
			Sent previous = sent.GetOrCreateValue(connection);
			byte[] body = Snapshot(c);
			long revision = connection.CharacterProjectionRevision;
			if (force || previous.Character != c.Id || previous.Revision != revision || !((ReadOnlySpan<byte>)previous.Body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body))
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 1361, Cn115PacketCipher.Transform(cn115KeyMaterial, 1361, body, encrypt: true)), "CN115 saved buff equipment bindings", ct);
				previous.Character = c.Id;
				previous.Revision = revision;
				previous.Body = body;
			}
		}
	}

	public async Task ReconcileAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, ICharacterStore characters, CancellationToken ct)
	{
		if (!connection.CombatLevelSent.HasValue)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		Sent orCreateValue = sent.GetOrCreateValue(connection);
		if ((frame.Length >= 13 && frame.Span[0] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) == 19) || orCreateValue.Character != valueOrDefault2 || orCreateValue.Revision != connection.CharacterProjectionRevision)
		{
			CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
			if ((object)characterRecord != null)
			{
				await SendAsync(connection, characterRecord, force: false, ct);
			}
		}
	}
}
