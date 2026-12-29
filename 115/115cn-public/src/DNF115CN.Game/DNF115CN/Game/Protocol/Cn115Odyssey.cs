using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Odyssey(PvfOdysseyCatalog catalog, SqliteOdysseyStore store, SqliteInventoryStore items, Cn115Inventory inventory, Cn115ShopInventory delivery, PvfQuestRewards experience, string source, PvfSkillCatalog professions, PvfQuestChain? quests = null)
{
	public PvfOdysseyCatalog Catalog => catalog;

	public long MinimumExperience(byte level) => experience.MinimumExperience(level);

	public Func<long, uint>? AdventurerLevel { get; set; }

	public byte AccountEntryOpaquePrefix { get; set; }

	public Func<GameConnectionState, int?>? ChannelType { get; set; }

	public Cn115GmDropRules? GmDrops { get; set; }

	public bool CreationLimitsWaived => GmDrops?.Access.IgnoreOdysseyMonthlyCreationLimits ?? false;

	public bool CanUseChannel(GameConnectionState connection)
	{
		int? num = ChannelType?.Invoke(connection);
		if (num.HasValue)
		{
			int valueOrDefault = num.GetValueOrDefault();
			if (valueOrDefault >= 0)
			{
				return catalog.ChannelTypes.Contains((uint)valueOrDefault);
			}
		}
		return false;
	}

	public bool CanCreate(long account)
	{
		return AdventurerLevel?.Invoke(account) >= catalog.AdventurerLevel;
	}

	public static bool ClearReady(QuestAdventureState run)
	{
		if (!run.Loaded || !run.Profile.IsOdyssey || run.Room != run.Profile.Rooms.Length - 1 || run.CurrentRoom.Map.MapId != run.Profile.ClearMap)
		{
			return false;
		}
		QuestAdventureRoom room = run.CurrentRoom;
		if (run.Profile.HuntMonster != 0)
		{
			byte[][] array = room.Map.Records.Where((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == run.Profile.HuntMonster).ToArray();
			if (array.Length != 0)
			{
				return array.All((byte[] r) => run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))));
			}
			return false;
		}
		if (room.Map.Records.Length != 0)
		{
			return room.Map.Records.All((byte[] r) => run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))) || room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))));
		}
		return false;
	}

	public async Task ReconcileTownAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, Cn115Progression progression, CancellationToken ct)
	{
		bool flag = frame.Length < 13 || frame.Span[0] != 1;
		if (!flag)
		{
			bool flag2;
			switch (BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)))
			{
			case 36:
			case 42:
			case 72:
			case 120:
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag || connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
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
		OdysseyProgress odysseyProgress = store.Read(valueOrDefault, valueOrDefault2);
		if ((object)odysseyProgress != null && odysseyProgress.Character.IsOdyssey && odysseyProgress.Character.TutorialCompleted)
		{
			CharacterRecord graduated = PrepareSelection(odysseyProgress.Character);
			if (odysseyProgress.Character.Level >= catalog.MaximumLevel)
			{
				await connection.Sink.SendAsync(inventory.BuildAppearance(connection, graduated), "CN115 Odyssey graduation identity", ct);
				await progression.SendCompletedQuestsAsync(connection, graduated, ct);
				await progression.SendProgressAsync(connection, graduated, ct);
				await progression.SendQuestsAsync(connection, graduated, ct);
				await inventory.SendBagsAsync(connection, graduated, ct);
				await SendAccountAsync(connection, ct);
				if (connection.Cn115KeyMaterial is { Length: 334 })
				{
					await Handlers.Cn115StoryDigestHandler.SendSnapshotAsync(connection, graduated.Level, ct);
				}
			}
		}
	}

	public bool CanEnter(CharacterRecord character, uint dungeon)
	{
		if (!catalog.EntryLevels.TryGetValue(dungeon, out var value))
		{
			if (character.IsOdyssey)
			{
				return catalog.EnterableDungeons.Contains(dungeon);
			}
			return true;
		}
		if (character.IsOdyssey && character.TutorialCompleted)
		{
			return character.Level >= value;
		}
		return false;
	}

	public bool CanEnter(CharacterRecord character, QuestAdventureProfile profile)
	{
		if (!profile.IsOdyssey)
		{
			return CanEnter(character, profile.Id);
		}
		if (character.IsOdyssey && character.TutorialCompleted && character.Level >= profile.MinimumLevel)
		{
			if (catalog.EntryLevels.TryGetValue(profile.Id, out var value))
			{
				return character.Level >= value;
			}
			return true;
		}
		return false;
	}

	public PvfOdysseyCatalog.Node? Destination(CharacterRecord character, Cn115TownAreaRequest request)
	{
		if (!character.IsOdyssey || !character.TutorialCompleted || request.Direction != 5)
		{
			return null;
		}
		OdysseyProgress odysseyProgress = store.Read(character.AccountId, character.Id);
		if ((object)odysseyProgress != null)
		{
			return catalog.Destination(request.TownId, request.AreaId, odysseyProgress.Completed.ToHashSet());
		}
		return null;
	}

	public CharacterRecord PrepareSelection(CharacterRecord character)
	{
		if (!character.CreatedAsOdyssey)
		{
			return character;
		}
		CharacterRecord characterRecord = store.Reconcile(character.AccountId, character.Id, (OdysseyProgress p) => Plan(p, null, p.Character.Level >= catalog.MaximumLevel), character.Level >= catalog.MaximumLevel) ?? throw new InvalidOperationException("Odyssey selection ownership changed");
		PayPending(characterRecord);
		return characterRecord;
	}

	public DungeonSettlementResult? Complete(CharacterRecord character, QuestAdventureState run, IReadOnlyList<DungeonQuestProgress> progress, Action<CharacterRecord> validate)
	{
		if (!character.IsOdyssey || !character.TutorialCompleted || !run.Loaded || !run.Clear || !catalog.ClearLevels.ContainsKey(run.Profile.Id))
		{
			return null;
		}
		DungeonSettlementResult dungeonSettlementResult = store.Complete(character.AccountId, character.Id, run.RunId, run.Profile.Id, source, (OdysseyProgress p) =>
		{
			OdysseyGrowth odysseyGrowth = Plan(p, run.Profile.Id, graduating: false);
			validate(p.Character with
			{
				Experience = odysseyGrowth.Experience,
				Level = odysseyGrowth.Level,
				Awakening = odysseyGrowth.Awakening,
				EquipmentSlots = odysseyGrowth.EquipmentSlots
			});
			return odysseyGrowth;
		}, progress);
		if ((object)dungeonSettlementResult != null)
		{
			PayPending(dungeonSettlementResult.Character);
		}
		return dungeonSettlementResult;
	}

	private OdysseyGrowth Plan(OdysseyProgress progress, uint? dungeon, bool graduating)
	{
		CharacterRecord character = progress.Character;
		byte b;
		if (dungeon.HasValue)
		{
			uint valueOrDefault = dungeon.GetValueOrDefault();
			b = Math.Max(character.Level, catalog.ClearLevels[valueOrDefault]);
		}
		else
		{
			b = character.Level;
		}
		byte level = b;
		long num = Math.Max(character.Experience, experience.MinimumExperience(level));
		HashSet<uint> completed = progress.Completed.ToHashSet();
		if (dungeon.HasValue)
		{
			uint valueOrDefault2 = dungeon.GetValueOrDefault();
			completed.Add(valueOrDefault2);
		}
		byte b2 = character.EquipmentSlots;
		byte b3 = character.Awakening;
		if (character.IsOdyssey)
		{
			foreach (string item in catalog.Actions.Where((KeyValuePair<byte, string[]> p) => p.Key <= level).SelectMany((KeyValuePair<byte, string[]> p) => p.Value))
			{
				switch (item)
				{
				case "unlock support":
					b2 |= 1;
					break;
				case "unlock magic stone":
					b2 |= 2;
					break;
				case "unlock earring":
					b2 |= 0x10;
					break;
				case "first awakening":
					if (professions.For(character.Job).SupportsAwakening(character.Growth, 1))
					{
						b3 = Math.Max(b3, (byte)1);
					}
					break;
				case "second awakening":
					if (professions.For(character.Job).SupportsAwakening(character.Growth, 2))
					{
						b3 = Math.Max(b3, (byte)2);
					}
					break;
				case "third awakening":
					if (professions.For(character.Job).SupportsAwakening(character.Growth, 3))
					{
						b3 = Math.Max(b3, (byte)3);
					}
					break;
				}
			}
		}
		List<OdysseyRewardDebt> list = new List<OdysseyRewardDebt>();
		if (character.TutorialCompleted && !progress.LegacyCreationReward)
		{
			PvfOdysseyCatalog.Reward reward = catalog.Creation.Single();
			list.Add(new OdysseyRewardDebt("create-package-v1", reward.Item, reward.Count, Mail: true));
		}
		list.AddRange(from p in catalog.Gifts
			where p.Key <= level
			select new OdysseyRewardDebt($"level:{p.Key}:{p.Value}", p.Value, 1u));
		foreach (PvfOdysseyCatalog.Chapter chapter in catalog.Chapters.Where((PvfOdysseyCatalog.Chapter c) => completed.Contains(c.Final)))
		{
			list.AddRange(chapter.Rewards.Select((PvfOdysseyCatalog.Reward r, int i) => new OdysseyRewardDebt($"chapter:{chapter.Number}:{i}:{r.Item}", r.Item, r.Count)));
		}
		if (level >= catalog.MaximumLevel)
		{
			list.Add(new OdysseyRewardDebt("honor-v1", catalog.HonorBox, 1u, Mail: true));
		}
		ushort[] array = catalog.QuestsAt(level, character.Job, character.Growth);
		if (graduating && quests != null)
		{
			array = array.Concat(quests.OdysseyGraduationCompletion(character, catalog.MaximumLevel)).Except(from branch in catalog.Branches
				where branch.Level >= catalog.MaximumLevel
				select branch.Quest).Distinct()
				.Order()
				.ToArray();
		}
		return new OdysseyGrowth(num, level, b3, b2, array, list.ToArray());
	}

	public void PayPending(CharacterRecord character)
	{
		OdysseyProgress odysseyProgress = store.Read(character.AccountId, character.Id);
		if ((object)odysseyProgress == null || !odysseyProgress.Character.CreatedAsOdyssey)
		{
			return;
		}
		OdysseyRewardDebt[] pending = odysseyProgress.Pending;
		foreach (OdysseyRewardDebt debt in pending)
		{
			byte? equipmentGrade = debt.EquipmentGrade;
			if (equipmentGrade.HasValue)
			{
				byte valueOrDefault = equipmentGrade.GetValueOrDefault();
				if (valueOrDefault != 4)
				{
					throw new InvalidDataException("Odyssey creation equipment grade is not supported by the captured instance form");
				}
			}
			items.PayOdysseyReward(character.AccountId, character.Id, debt, (IReadOnlyList<InventoryItemRecord> stored) =>
			{
				Cn115StackGrantPlanner.Plan plan = delivery.Plan(stored, new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((debt.Item, debt.Count)));
				return ((object)plan == null) ? null : new OdysseyInventoryPlan(plan.NewItems, plan.Updates);
			}, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
		}
	}

	public Task SendAccountAsync(GameConnectionState connection, CancellationToken ct)
	{
		long? accountId = connection.Session.AccountId;
		if (accountId.HasValue)
		{
			long valueOrDefault = accountId.GetValueOrDefault();
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				uint monthlyCreated;
				OdysseyAccountCn115.Entry[] entries;
				if (CreationLimitsWaived)
				{
					monthlyCreated = 0u;
					entries = Array.Empty<OdysseyAccountCn115.Entry>();
				}
				else
				{
					OdysseyAccountStatus odysseyAccountStatus = store.ReadAccount(valueOrDefault, limit: OdysseyAccountCn115.Capacity);
					monthlyCreated = odysseyAccountStatus.MonthlyCreated;
					entries = odysseyAccountStatus.Characters.Select((CharacterRecord c) => new OdysseyAccountCn115.Entry(AccountEntryOpaquePrefix, c.Job, c.Level, c.Growth, c.Awakening, c.NameBytes)).ToArray();
				}
				byte[] array = OdysseyAccountCn115.Build(monthlyCreated, entries);
				using MemoryStream memoryStream = new MemoryStream();
				using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
				{
					zLibStream.Write(array);
				}
				array = memoryStream.ToArray();
				Array.Resize(ref array, (array.Length + 7) / 8 * 8);
				return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2849, Cn115PacketCipher.Transform(cn115KeyMaterial, 2849, array, encrypt: true), compressed: true), "CN115 Odyssey account", ct);
			}
		}
		return Task.CompletedTask;
	}

	public async Task SendProgressAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys != null && keys.Length == 334 && connection.Session.AccountId == character.AccountId && connection.Session.SelectedCharacterId == character.Id)
		{
			await SendAccountAsync(connection, ct);
			if (character.IsOdyssey)
			{
				byte[] array = OdysseyProgressCn115.Build((store.Read(character.AccountId, character.Id) ?? throw new InvalidOperationException("Odyssey journal ownership changed")).Completed);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2850, Cn115PacketCipher.Transform(keys, 2850, array, encrypt: true)), "CN115 Odyssey journal", ct);
			}
		}
	}
}
