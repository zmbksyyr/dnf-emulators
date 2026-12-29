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

	public PvfBuffSwapCatalog Catalog => catalog;

	private bool Learned(CharacterRecord c, ushort skill)
	{
		if (skill != 0)
		{
			Cn115Skills? skills = inventory.Skills;
			if (skills == null)
			{
				return false;
			}
			return SqliteBuffSwapStore.HasLearnedSkill(skills.ReadReadOnly(c), skill);
		}
		return true;
	}

	/// <summary>
	/// Pure read-only lookup of the character's currently registered, valid BuffSwap record.
	/// </summary>
	public BuffSwapRecord? ReadValid(CharacterRecord c)
	{
		BuffSwapRecord? record = saved.Read(c.AccountId, c.Id);
		if (record == null || record.Skill == 0 || !SkillAllowed(c, record.Skill))
		{
			return null;
		}
		BuffSwapRegistration[] valid = record.Registrations
			.Where(r => Allows(c, record.Skill, r.Target, r.Item))
			.ToArray();
		return new BuffSwapRecord(record.Skill, valid);
	}

	/// <summary>
	/// Estimates additional skill levels (+0..+10) granted by registered BuffSwap gear that is NOT
	/// already worn in Space=3 (so N1382 AI companion snapshots recover missing swap buff power without
	/// double-counting equipped items or mutating any character save data).
	/// </summary>
	public byte EstimateSwapBonusLevels(CharacterRecord c, ushort skillId)
	{
		if (skillId == 0)
		{
			return 0;
		}
		try
		{
			BuffSwapRecord? record = ReadValid(c);
			if (record == null || record.Skill != skillId || record.Registrations.Length == 0)
			{
				return 0;
			}
			string? jobToken = inventory.JobToken(c);
			if (string.IsNullOrEmpty(jobToken))
			{
				return 0;
			}
			int totalBonus = 0;
			foreach (BuffSwapRegistration reg in record.Registrations)
			{
				// Items already equipped in Space=3 are natively evaluated by the client from N1382 WornEquipment.
				if (reg.Item.Address.Space == 3)
				{
					continue;
				}
				int itemBonus = ReadItemSkillLevelUp(reg.Item.Item, jobToken, skillId, isEquipment: true);
				if (inventory.Rule(reg.Item.Item)?.Type == "[title name]")
					itemBonus += Cn115TitleRandomEnchants.ResolveStateSkillLevel(inventory.DocumentsForEnchant, reg.Item.State, jobToken, skillId);
				if (reg.Item.State.Length >= 19)
				{
					var ench = EquipmentEnhancementCn115.Read(reg.Item.State);
					if (ench.Card != 0)
					{
						itemBonus += ReadItemSkillLevelUp(ench.Card, jobToken, skillId, isEquipment: false);
					}
				}
				if (reg.Item.Sockets is { Length: >= 30 })
				{
					for (int off = 2; off + 4 <= 30; off += 6)
					{
						uint emblemId = BinaryPrimitives.ReadUInt32LittleEndian(reg.Item.Sockets.AsSpan(off, 4));
						if (emblemId != 0)
						{
							itemBonus += ReadItemSkillLevelUp(emblemId, jobToken, skillId, isEquipment: false);
						}
					}
				}
				// Even if a swapped item carries set/avatar skill bonuses without explicit direct tags,
				// a registered non-worn abyss/buff-swap coat/title/weapon contributes at least its parsed delta.
				totalBonus += Math.Clamp(itemBonus, 0, 5);
			}
			// Abyssal / 115 swap set completion (6+ / 9+ non-worn pieces registered) commonly grants +1..+3 set bonus.
			int nonWornCount = record.Registrations.Count(r => r.Item.Address.Space != 3);
			if (nonWornCount >= 9)
			{
				totalBonus += 3;
			}
			else if (nonWornCount >= 6)
			{
				totalBonus += 2;
			}
			else if (nonWornCount >= 3 && totalBonus == 0)
			{
				totalBonus += 1;
			}
			return (byte)Math.Clamp(totalBonus, 0, 10);
		}
		catch
		{
			return 0;
		}
	}

	private int ReadItemSkillLevelUp(uint itemId, string jobToken, ushort skillId, bool isEquipment)
	{
		try
		{
			PvfContentRecord? rec = isEquipment ? inventory.Equipment(itemId) : inventory.Stackable(itemId);
			if (rec == null || !rec.Sections.TryGetProperty("[skill levelup]", out var sec) || sec.ValueKind != System.Text.Json.JsonValueKind.Array)
			{
				return 0;
			}
			int add = 0;
			foreach (var row in sec.EnumerateArray())
			{
				if (row.ValueKind != System.Text.Json.JsonValueKind.Array || row.GetArrayLength() < 3)
				{
					continue;
				}
				// Pattern: [jobToken, skillId, +lv, ...] repeated in triples
				int len = row.GetArrayLength();
				for (int i = 0; i + 2 < len; i += 3)
				{
					if (row[i].ValueKind != System.Text.Json.JsonValueKind.String
						|| row[i + 1].ValueKind != System.Text.Json.JsonValueKind.Number
						|| row[i + 2].ValueKind != System.Text.Json.JsonValueKind.Number)
					{
						break;
					}
					string? jt = row[i].GetString();
					if (jt != jobToken && jt != "[all]")
					{
						continue;
					}
					if (row[i + 1].GetInt32() == skillId)
					{
						int delta = row[i + 2].GetInt32();
						if (delta > 0 && delta <= 5)
						{
							add += delta;
						}
					}
				}
			}
			return add;
		}
		catch
		{
			return 0;
		}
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
				if (text != null && inventory.CanPlace(c, item, new ItemAddress(3, target)) /* PVF lock list marks non-recommended buff parts; item placement is still enforced. */)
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
