using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115BoostUpTraining(SqliteBoostUpTrainingStore progress, SqliteInventoryStore items, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115ContentRewards rewards, PvfBoostUpTrainingModeCatalog catalog)
{
	public sealed record MissionSnapshot(BoostUpTrainingState State, IReadOnlyList<InventoryItemRecord> Items, IReadOnlyList<ArmoryItemRecord> Armory);

	private readonly string instance = Guid.NewGuid().ToString("N");

	private readonly ConcurrentDictionary<(long Account, long Character), long> owners = new ConcurrentDictionary<(long, long), long>();

	private readonly ConcurrentDictionary<long, MissionSnapshot> observations = new ConcurrentDictionary<long, MissionSnapshot>();

	private readonly ConcurrentDictionary<string, BoostUpTrainingState> battles = new ConcurrentDictionary<string, BoostUpTrainingState>();

	private readonly ConcurrentDictionary<long, (long Character, string Run, byte Step)> supportApcBindings = new();

	public Cn115BoostUpCapsules? Capsules { get; set; }

	public Cn115BoostUpPass? BoostUpPass { get; set; }

	public PvfBoostUpTrainingModeCatalog Catalog => catalog;

	public PvfBoostUpTrainingEnrollmentCatalog? Enrollment { get; set; }

	public PvfBoostUpTrainingQuestClear? QuestClear { get; set; }

	public PvfQuestChain? QuestChain { get; set; }

	public CharacterLocation Spawn { get; set; }

	public CharacterLocation? CompletedExit { get; set; }

	public PvfBoostUpTrainingEquipmentBoxCatalog? EquipmentBoxes { get; set; }

	public PvfBoostUpTrainingItemRestrictions? Restrictions { get; set; }

	public PvfBoostUpTrainingEquipmentGroups? Groups { get; set; }

	public SqliteSkillStore? SkillStore { get; set; }

	public SqlitePremiumStore? PremiumStore { get; set; }

	public Cn115Odyssey? Odyssey { get; set; }

	public TimeProvider Time { get; set; } = TimeProvider.System;

	public Func<byte, long>? MinimumExperience { get; set; }

	public Cn115Progression? Progression { get; set; }

	public Cn115BootstrapOptions? Options { get; set; }

	public IProtocolLog? Log { get; set; }

	public PvfBoostUpTrainingSupportApc? SupportApc { get; set; }

	public BoostUpGuideCn115.Entry[] AccountList(long account)
	{
		return (from character in characters.List(account)
			select (character: character, state: progress.Read(character.AccountId, character.Id)) into row
			where (object)row.state != null
			select new BoostUpGuideCn115.Entry(2, checked((uint)row.character.Slot), (byte)(row.state.Completed ? 3 : row.state.Branch), 0)).ToArray();
	}

	public Task SendAccountListAsync(GameConnectionState c, CancellationToken ct)
	{
		long valueOrDefault = default;
		int num;
		if (!c.Disconnected.IsCancellationRequested)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				valueOrDefault = accountId.GetValueOrDefault();
				byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
				num = ((cn115KeyMaterial == null || cn115KeyMaterial.Length != 334) ? 1 : 0);
				goto IL_004d;
			}
		}
		num = 1;
		goto IL_004d;
		IL_004d:
		bool flag = (byte)num != 0;
		if (!flag)
		{
			SessionState state = c.Session.State;
			bool flag2 = (uint)(state - 2) <= 2u;
			flag = !flag2;
		}
		if (flag)
		{
			return Task.CompletedTask;
		}
		return Send(c, 0, 2639, BoostUpGuideCn115.BuildList(AccountList(valueOrDefault)), ct);
	}

	private Task SendCapsuleStateAsync(GameConnectionState c, CharacterRecord character, Cn115BoostUpCapsules capsules, CancellationToken ct)
	{
		return Send(c, 0, 2638, BoostUpGuideCn115.BuildState(new BoostUpGuideCn115.State(2u, capsules.Flags(character.AccountId))), ct);
	}

	public async Task HandleCapsuleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null || !Owns(c, characterRecord))
		{
			return;
		}
		Cn115BoostUpCapsules capsules = Capsules;
		if (capsules != null && capsules.Available && frame.Length >= 21)
		{
			uint index = BoostUpCapsuleCn115.ParseClaim(Cn115PacketCipher.Transform(cn115KeyMaterial, 2300, frame.Span.Slice(13), encrypt: false));
			ActivityClaimStatus status = capsules.Claim(characterRecord, index);
			bool granted = (uint)status <= 1u;
            int projectionStageR500 = granted ? capsules.ProjectionStageR500(characterRecord, index) : -1;
            if (!granted || projectionStageR500 < 1)
            {
				if ((object)State(characterRecord) != null)
				{
					await SendStateAsync(c, characterRecord, ct);
				}
				else
				{
					await SendCapsuleStateAsync(c, characterRecord, capsules, ct);
				}
                if (granted) capsules.AdvanceProjectionR500(characterRecord, index, 1);
            }
            if (!granted || projectionStageR500 < 2)
            {
				await Send(c, 1, 2300, BoostUpCapsuleCn115.BuildReply(granted), ct);
                if (granted) capsules.AdvanceProjectionR500(characterRecord, index, 2);
            }
            if (granted) capsules.CompleteProjectionR500(characterRecord, index, 2);
		}
	}

	public InventoryUseResult Enroll(CharacterRecord character, string key, byte[] identity)
	{
		EtcItemCn115.Request request = EtcItemCn115.Parse(identity);
		if (request.Action != 374 || request.SourceSpace != 0 || request.TargetSpace > 1 || request.TargetSlot != 0)
		{
			throw new InvalidDataException("Unsupported training capsule request");
		}
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		PvfBoostUpTrainingEnrollmentCatalog pvfBoostUpTrainingEnrollmentCatalog = Enrollment ?? throw new InvalidDataException("Training enrollment catalog is unavailable");
		bool localPermanent = inventory.ItemsNeverExpire;
		List<string> failures = new List<string>();
		if (State(character) != null)
		{
			failures.Add("already enrolled");
		}
		if (character.Level > pvfBoostUpTrainingEnrollmentCatalog.Level)
		{
			failures.Add($"level {character.Level} > {pvfBoostUpTrainingEnrollmentCatalog.Level}");
		}
		if (!localPermanent && !pvfBoostUpTrainingEnrollmentCatalog.AllowsBranch(character, (byte)request.TargetSpace))
		{
			failures.Add($"branch {request.TargetSpace} not allowed for job={character.Job} growth={character.Growth}");
		}
		uint fame = localPermanent ? 0 : inventory.Fame(character);
		if (!localPermanent && fame >= pvfBoostUpTrainingEnrollmentCatalog.FameLimit)
		{
			failures.Add($"fame {fame} >= {pvfBoostUpTrainingEnrollmentCatalog.FameLimit}");
		}
		if (character.TownId != 38)
		{
			failures.Add($"town {character.TownId} != 38");
		}
		if (character.AreaId != 1)
		{
			failures.Add($"area {character.AreaId} != 1");
		}
		if (!character.TutorialCompleted)
		{
			failures.Add("tutorial not completed");
		}
		DateTimeOffset now = Time.GetUtcNow();
		if (!localPermanent && (now < pvfBoostUpTrainingEnrollmentCatalog.Begins || now >= pvfBoostUpTrainingEnrollmentCatalog.Ends))
		{
			failures.Add($"outside event period {pvfBoostUpTrainingEnrollmentCatalog.Begins:o}..{pvfBoostUpTrainingEnrollmentCatalog.Ends:o}");
		}
		if (failures.Count != 0)
		{
			throw new InvalidDataException("Training capsule eligibility failed: " + string.Join("; ", failures));
		}
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.SourceSpace, request.SourceSlot)) ?? throw new InvalidDataException("Training capsule is not owned");
		PvfContentRecord? pvfContentRecord = delivery.Stackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing training capsule definition");
		if (!pvfContentRecord.Sections.TryGetProperty("[action type]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() < 1 || value[0][0].ValueKind != System.Text.Json.JsonValueKind.String || value[0][0].GetString() != "[boost up mode capsule]")
		{
			throw new InvalidDataException("Owned item is not a training capsule");
		}
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(pvfContentRecord, inventory.ItemsNeverExpire);
		if (character.Level < rule.MinimumLevel || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, Time.GetUtcNow(), inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Training capsule is unusable");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		byte[] array = num switch
		{
			0u => throw new InvalidDataException("Empty training capsule stack"), 
			1u => null, 
			_ => inventoryItemRecord.State.ToArray(), 
		};
		if (array != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - 1);
		}
		BoostUpTrainingState state = new BoostUpTrainingState(catalog.Fingerprint, Guid.NewGuid().ToString("N"), (byte)request.TargetSpace, 1, 1, 0L);
		InventoryTravelUpdate inventoryTravelUpdate = new InventoryTravelUpdate(character, Spawn, characters.ActiveQuests(character.AccountId, character.Id), characters.CompletedQuests(character.AccountId, character.Id), Array.Empty<ushort>());
		long val;
		byte b;
		IReadOnlyDictionary<ushort, byte> readOnlyDictionary;
		BoostUpTrainingQuestPlan boostUpTrainingQuestPlan;
		checked
		{
			val = MinimumExperience?.Invoke((byte)catalog.GoalLevel) ?? character.Experience;
			b = character.Awakening;
			PvfOdysseyCatalog odysseyGrowth = Odyssey?.Catalog;
			if (odysseyGrowth != null)
			{
				PvfSkillCatalog.Profession profession = inventory.Skills?.Catalog.For(character.Job) ?? throw new InvalidDataException("Training profession catalog unavailable");
				if (!profession.Growths.Contains(character.Growth))
				{
					throw new InvalidDataException("Training growth is absent from the current profession");
				}
				foreach (string item in odysseyGrowth.Actions.Where((KeyValuePair<byte, string[]> a) => a.Key <= catalog.GoalLevel).SelectMany((KeyValuePair<byte, string[]> a) => a.Value))
				{
					byte b2 = item switch
					{
						"first awakening" => (byte)1, 
						"second awakening" => (byte)2, 
						"third awakening" => (byte)3, 
						_ => (byte)0, 
					};
					if (b2 > b && profession.SupportsAwakening(character.Growth, b2))
					{
						b = b2;
					}
				}
			}
			readOnlyDictionary = characters.QuestAnswers(character.AccountId, character.Id);
			PvfBoostUpTrainingQuestClear questClear = QuestClear;
			if ((object)questClear != null)
			{
				PvfQuestChain questChain = QuestChain;
				if (questChain != null)
				{
					boostUpTrainingQuestPlan = questChain.TrainingQuestCompletion(character with
					{
						Level = (byte)catalog.GoalLevel,
						Awakening = b
					}, inventoryTravelUpdate.Completed, inventoryTravelUpdate.Active, questClear, pvfBoostUpTrainingEnrollmentCatalog.ClearQuests, readOnlyDictionary, Options?.TrainingAutoClearQuestionOverrides);
					goto IL_052a;
				}
			}
			if ((object)QuestClear != null || QuestChain != null || pvfBoostUpTrainingEnrollmentCatalog.ClearQuests.Length != 0)
			{
				throw new InvalidDataException("Training quest-clear catalog is unavailable");
			}
			boostUpTrainingQuestPlan = new BoostUpTrainingQuestPlan(Array.Empty<ushort>(), new Dictionary<ushort, byte>());
			goto IL_052a;
		}
		IL_052a:
		BoostUpTrainingQuestPlan boostUpTrainingQuestPlan2 = boostUpTrainingQuestPlan;
		long validUntil = inventory.ItemsNeverExpire ? 0L : pvfBoostUpTrainingEnrollmentCatalog.Ends.ToUnixTimeSeconds();
		return items.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array, Array.Empty<InventoryGrant>(), EtcItemCn115.Result(request, 0), null, null, null, 0L, null, null, inventoryTravelUpdate, null, null, null, null, null, null, null, null, null, null, null, null, null, 0, new BoostUpTrainingStart(state, character.Level, character.Experience, checked((byte)catalog.GoalLevel), Math.Max(val, character.Experience), boostUpTrainingQuestPlan2.Completed, pvfBoostUpTrainingEnrollmentCatalog.SlotUnlocks, validUntil, character.Growth, character.Awakening, b, readOnlyDictionary, boostUpTrainingQuestPlan2.Answers, QuestClear?.Identity)) ?? throw new InvalidDataException("Training capsule or character changed before commit");
	}

	public BoostUpTrainingState? State(CharacterRecord character)
	{
		BoostUpTrainingState boostUpTrainingState = progress.Read(character.AccountId, character.Id);
		if ((object)boostUpTrainingState != null && !boostUpTrainingState.Completed && boostUpTrainingState.Fingerprint != catalog.Fingerprint)
		{
			throw new InvalidDataException("Training PVF revision changed");
		}
		return boostUpTrainingState;
	}

	public BoostUpTrainingState TriggerGuide(CharacterRecord character, uint step)
	{
		BoostUpTrainingState boostUpTrainingState = State(character) ?? throw new InvalidDataException("Training character is not enrolled");
		if (boostUpTrainingState.Completed || boostUpTrainingState.Step != step || catalog.Find(boostUpTrainingState.Step).GuideType != "normal")
		{
			throw new InvalidDataException("Only the current normal training guide can be triggered");
		}
		if (boostUpTrainingState.Guide != 0)
		{
			return boostUpTrainingState;
		}
		return progress.MarkGuide(character.AccountId, character.Id, boostUpTrainingState) ?? throw new InvalidDataException("Training guide changed before commit");
	}

	public InventoryUseResult Claim(CharacterRecord character, uint requestedStep, Random random)
	{
		BoostUpTrainingState state = State(character) ?? throw new InvalidDataException("Training character is not enrolled");
		if ((requestedStep < 1 || requestedStep > 11) ? true : false)
		{
			throw new InvalidDataException("Invalid training claim step");
		}
		byte[] array = progress.ClaimReceipt(character.AccountId, character.Id, state.Run, (byte)requestedStep);
		if (array != null)
		{
			return new InventoryUseResult(Replayed: true, array);
		}
		if (state.Completed || state.Step != requestedStep || state.Guide != 1)
		{
			throw new InvalidDataException("Training guide is not claimable");
		}
		PvfBoostUpTrainingModeCatalog.Step step = catalog.Find(state.Step);
		if (state.FrozenRewards == null)
		{
			PvfBoostUpTrainingGuideCatalog.Reward[] source = ((state.Branch == 1 && step.BufferRewards.Length != 0) ? step.BufferRewards : step.Rewards);
			Cn115ContentRewards.Draw[] array2 = (step.OpenBox ? rewards.Resolve(source.Select((PvfBoostUpTrainingGuideCatalog.Reward r) => new Cn115ContentRewards.Request(r.Item, r.Count, "training662")).ToArray(), random) : rewards.ResolveSelections(source.Select((PvfBoostUpTrainingGuideCatalog.Reward r) => new PvfContentRewardRecipe.Selection(r.Item, r.Count, null)).ToArray(), "training662", random));
			if (array2.Length == 0)
			{
				throw new InvalidDataException("Training guide resolved no reward");
			}
			if (step.OpenBox)
			{
				PvfBoostUpTrainingItemRestrictions restrictions = Restrictions;
				if (restrictions != null)
				{
					PvfContentRecord[] array3 = (from r in source
						select delivery.Stackable(r.Item) into pvfContentRecord
						where (object)pvfContentRecord != null && restrictions.ResultGroup(pvfContentRecord).HasValue
						select pvfContentRecord).ToArray();
					if (array3.Length > 1)
					{
						throw new InvalidDataException("Mixed training result restriction sources");
					}
					PvfContentRecord policy = array3.SingleOrDefault();
					if ((object)policy != null)
					{
						array2 = array2.Select((Cn115ContentRewards.Draw d) => d with
						{
							Item = d.Item with
							{
								State = restrictions.ApplyResult(policy, d.Item.Item, d.Item.State, inventory.ItemsNeverExpire, (object)inventory.Rule(d.Item.Item) != null)
							}
						}).ToArray();
					}
				}
			}
			state = progress.FreezeClaim(character.AccountId, character.Id, state, array2.Select((Cn115ContentRewards.Draw d) => d.Item).ToArray()) ?? throw new InvalidDataException("Training reward reservation changed before commit");
		}
		byte[] response = BoostUpGuideCn115.BuildAcceptedReply(680, requestedStep);
		bool capacityRejected = false;
		if (!items.PayBoostUpTrainingClaim(character.AccountId, character.Id, state, step.Mission.Type == "none", response, (IReadOnlyList<InventoryItemRecord> stored) =>
		{
			Cn115StackGrantPlanner.Plan plan = delivery.Plan(stored, state.FrozenRewards.Select((MailAttachment r) => (Item: r.Item, Quantity: r.Quantity)).ToArray(), null, state.FrozenRewards, avatarLastSlot: inventory.AvatarLastSlot(character));
			if ((object)plan == null)
			{
				capacityRejected = true;
				return (BoostUpTrainingInventoryPlan?)null;
			}
			return new BoostUpTrainingInventoryPlan(plan.NewItems, plan.Updates);
		}, CompletedExit))
		{
			if (capacityRejected)
			{
				throw new TrainingGuideCapacityException();
			}
			throw new InvalidDataException("Training progress or inventory changed before claim commit");
		}
		return new InventoryUseResult(Replayed: false, response);
	}

	public bool CompleteBattle(CharacterRecord character, BoostUpTrainingState expected, uint dungeon)
	{
		if (!expected.Completed && expected.Guide == 0 && !(catalog.Find(expected.Step).GuideType != "dungeon"))
		{
			string text = inventory.JobToken(character);
			if (text != null && catalog.DungeonFor(expected.Step, text, character.Growth, expected.Branch) == dungeon)
			{
				return (object)progress.MarkGuide(character.AccountId, character.Id, expected) != null;
			}
		}
		return false;
	}

	public bool CompleteMission(CharacterRecord character, BoostUpTrainingState expected, bool conditionVerified)
	{
		if (!conditionVerified || expected.Completed || expected.Guide != 2 || catalog.Find(expected.Step).Mission.Type == "none")
		{
			return false;
		}
		return (object)progress.CompleteMission(character.AccountId, character.Id, expected) != null;
	}

	public bool ManagesBattle(uint dungeon)
	{
		return catalog.Steps.Where((PvfBoostUpTrainingModeCatalog.Step s) => s.GuideType == "dungeon").Any((PvfBoostUpTrainingModeCatalog.Step s) => s.Dungeon == dungeon || s.SpecificDungeons.Any((PvfBoostUpTrainingGuideCatalog.SpecificDungeon d) => d.Dungeon == dungeon));
	}

	public bool CanEnterBattle(CharacterRecord character, uint dungeon)
	{
		BoostUpTrainingState boostUpTrainingState = State(character);
		if ((object)boostUpTrainingState != null && !boostUpTrainingState.Completed && boostUpTrainingState.Guide == 0 && catalog.Find(boostUpTrainingState.Step).GuideType == "dungeon")
		{
			string text = inventory.JobToken(character);
			if (text != null)
			{
				return catalog.DungeonFor(boostUpTrainingState.Step, text, character.Growth, boostUpTrainingState.Branch) == dungeon;
			}
		}
		return false;
	}

	public InventoryUseResult OpenEquipment(CharacterRecord character, string key, byte[] identity, Random random)
	{
		EtcItemCn115.Request request = EtcItemCn115.Parse(identity);
		if (request.Action != 355 || request.SourceSpace != 0 || request.TargetSpace != 0 || request.TargetSlot != 0)
		{
			throw new InvalidDataException("Unsupported training equipment-box request");
		}
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		BoostUpTrainingState boostUpTrainingState = State(character);
		if ((object)boostUpTrainingState == null || boostUpTrainingState.Completed || boostUpTrainingState.Step != 1 || boostUpTrainingState.Guide != 2)
		{
			throw new InvalidDataException("Training equipment guide has not been claimed");
		}
		IReadOnlyList<InventoryItemRecord> source = inventory.Items(character);
		InventoryItemRecord source2 = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, request.SourceSlot)) ?? throw new InvalidDataException("Equipment box is not owned");
		PvfContentRecord definition = delivery.Stackable(source2.Item) ?? throw new InvalidDataException("Missing equipment-box PVF");
		if (!definition.Sections.TryGetProperty("[action type]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 2 || value[0][0].GetString() != "[one shot equipment box]" || !value[0][1].TryGetInt32(out var value2) || !IsEquipmentReward(source2.Item, boostUpTrainingState.Branch))
		{
			throw new InvalidDataException("Equipment box does not match the selected training branch");
		}
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(definition, inventory.ItemsNeverExpire);
		if (Cn115ItemExpiration.IsExpired(source2.State, rule.ExpirationLocal, Time.GetUtcNow(), inventory.ItemsNeverExpire))
		{
			throw new InvalidDataException("Expired training equipment box");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(source2.State.AsSpan(6));
		if (num == 0)
		{
			throw new InvalidDataException("Empty equipment-box stack");
		}
		PvfBoostUpTrainingEquipmentBoxCatalog.Selection selection = (EquipmentBoxes ?? throw new InvalidDataException("Equipment-box catalog unavailable")).Resolve(value2);
		InventoryItemRecord[] array = source.Where((InventoryItemRecord i) => i.Instance != source2.Instance).ToArray();
		if (num > 1)
		{
			InventoryItemRecord[] array2 = array;
			int num2 = 0;
			InventoryItemRecord[] array3 = new InventoryItemRecord[1 + array2.Length];
			ReadOnlySpan<InventoryItemRecord> readOnlySpan = new ReadOnlySpan<InventoryItemRecord>(array2);
			readOnlySpan.CopyTo(new Span<InventoryItemRecord>(array3).Slice(num2, readOnlySpan.Length));
			num2 += readOnlySpan.Length;
			array3[num2] = source2;
			array = array3;
		}
		if ((object)delivery.Plan(array, selection.Items.Select((PvfBoostUpTrainingEquipmentBoxCatalog.Equipment i) => (Item: i.Item, 1u)).ToArray(), avatarLastSlot: inventory.AvatarLastSlot(character)) == null)
		{
			throw new InvalidDataException("Training equipment set does not fit the bag");
		}
		PvfBoostUpTrainingItemRestrictions restriction = Restrictions ?? throw new InvalidDataException("Training equipment restrictions unavailable");
		_ = restriction.ResultGroup(definition) ?? throw new InvalidDataException("Training equipment box has no result restrictions");
		MailAttachment[] array4 = rewards.ResolveSelections(selection.Items.Select((PvfBoostUpTrainingEquipmentBoxCatalog.Equipment i) => new PvfContentRewardRecipe.Selection(i.Item, 1u, selection.Context)).ToArray(), "training equipment", random).Select((Cn115ContentRewards.Draw d, int index) =>
		{
			uint card = selection.Items[index].Card;
			byte[] state = EquipmentEnhancementCn115.Apply(d.Item.State, EquipmentEnhancementCn115.Read(d.Item.State) with
			{
				Card = card,
				CardLevel = 0
			});
			return d.Item with
			{
				State = restriction.ApplyResult(definition, d.Item.Item, state, inventory.ItemsNeverExpire)
			};
		}).ToArray();
		Cn115StackGrantPlanner.Plan plan = delivery.Plan(array, array4.Select((MailAttachment i) => (Item: i.Item, Quantity: i.Quantity)).ToArray(), null, array4, avatarLastSlot: inventory.AvatarLastSlot(character)) ?? throw new InvalidDataException("Training equipment capacity changed");
		byte[] array5 = ((num == 1) ? null : source2.State.ToArray());
		if (array5 != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array5.AsSpan(6), num - 1);
		}
		return items.UseOnce(character.AccountId, character.Id, key, identity, source2, array5, Array.Empty<InventoryGrant>(), EtcItemCn115.Result(request, 0), plan.Updates, null, null, 0L, null, null, null, null, null, null, null, plan.NewItems, null, null, null, null, null, null, null, null, 0, null, boostUpTrainingState) ?? throw new InvalidDataException("Equipment source or inventory changed before commit");
	}

	private bool IsEquipmentReward(uint item, byte branch)
	{
		PvfBoostUpTrainingModeCatalog.Step step = catalog.Find(1);
		Stack<uint> stack = new Stack<uint>(from r in (branch == 1 && step.BufferRewards.Length != 0) ? step.BufferRewards : step.Rewards
			where r.Count != 0
			select r.Item);
		HashSet<uint> hashSet = new HashSet<uint>();
		uint result;
		while (stack.TryPop(out result))
		{
			if (!hashSet.Add(result))
			{
				continue;
			}
			if (hashSet.Count > 1024)
			{
				throw new InvalidDataException("Excessive training reward graph");
			}
			if (result == item)
			{
				return true;
			}
			PvfContentRecord pvfContentRecord = delivery.Stackable(result);
			if ((object)pvfContentRecord == null)
			{
				continue;
			}
			switch (PvfStackableInventoryRules.Read(pvfContentRecord).Type)
			{
			case "[booster]":
			case "[booster random]":
				foreach (PvfBoosterTable.Candidate item2 in (from g in PvfBoosterTable.Read(pvfContentRecord)
					where g.Draws > 0
					select g).SelectMany((PvfBoosterTable.Group g) => g.Candidates))
				{
					if (item2.Quantity != 0 && item2.Weight > 0)
					{
						stack.Push(item2.Item);
					}
				}
				break;
			case "[booster selection]":
			{
				PvfSelectionTable pvfSelectionTable = new PvfSelectionTable(pvfContentRecord);
				(byte, byte)[] categories = pvfSelectionTable.Categories;
				for (int num = 0; num < categories.Length; num++)
				{
					(byte, byte) tuple = categories[num];
					PvfSelectionTable.Candidate[] array = pvfSelectionTable.Candidates(tuple.Item1, tuple.Item2);
					foreach (PvfSelectionTable.Candidate candidate in array)
					{
						if (candidate.Count != 0)
						{
							stack.Push(candidate.Item);
						}
					}
				}
				break;
			}
			}
		}
		return false;
	}

	public MissionSnapshot? CaptureMission(CharacterRecord character)
	{
		BoostUpTrainingState boostUpTrainingState = State(character);
		if ((object)boostUpTrainingState == null || boostUpTrainingState.Completed || boostUpTrainingState.Guide != 2)
		{
			return null;
		}
		return new MissionSnapshot(boostUpTrainingState, inventory.Items(character), items.Armory(character.AccountId, character.Id));
	}

	public bool EvaluateMission(CharacterRecord character, MissionSnapshot before, ushort operation)
	{
		BoostUpTrainingState boostUpTrainingState = State(character);
		if ((object)boostUpTrainingState == null || boostUpTrainingState.Run != before.State.Run || boostUpTrainingState.Revision != before.State.Revision || boostUpTrainingState.Guide != 2 || boostUpTrainingState.Completed)
		{
			return false;
		}
		PvfBoostUpTrainingModeCatalog.Step step = catalog.Find(boostUpTrainingState.Step);
		InventoryItemRecord[] equipped = (from i in inventory.Items(character)
			where i.Address.Space == 3
			select i).ToArray();
		bool flag2;
		switch (step.Mission.Type)
		{
		case "partset point only equip item and contract":
		{
			bool flag;
			switch (operation)
			{
			case 19:
			case 134:
			case 160:
			case 507:
			case 680:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				flag2 = PremiumStore != null && step.Mission.Conditions.All((int type) => PremiumStore.List(character.AccountId).Any((PremiumState contract) => contract.Type == type && contract.UntilSeconds > Time.GetUtcNow().ToUnixTimeSeconds())) && step.Mission.SecondaryConditions.Length == 1 && (from p in equipped.SelectMany((InventoryItemRecord i) => PvfEquipment115.Default.Points(i.Item, EquipmentAwakeningCn115.Level(i.State)))
					group p by p.Set).Any((IGrouping<int, PvfEquipment115.SetPoint> set) => set.Sum((PvfEquipment115.SetPoint p) => p.Points) >= step.Mission.SecondaryConditions[0]);
				break;
			}
			goto default;
		}
		case "equip item":
		{
			bool flag;
			switch (operation)
			{
			case 19:
			case 134:
			case 160:
			case 680:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				flag2 = ((step.Mission.Groups.Length != 0) ? (equipped.Count(Grouped) >= step.Mission.GroupCount) : step.Mission.EquipmentTypes.All(Type));
				break;
			}
			goto default;
		}
		case "skill vp option":
			if ((operation == 29 || operation == 680) ? true : false)
			{
				SqliteSkillStore? skillStore = SkillStore;
				flag2 = skillStore != null && skillStore.Saved(character.AccountId, character.Id)?.Any((SkillPageRecord p) => Enumerable.Range(0, 3).Count((int i) =>
				{
					bool flag3 = BinaryPrimitives.ReadUInt16LittleEndian(p.Enhancement.AsSpan(i * 7)) != 0;
					if (flag3)
					{
						uint num = BinaryPrimitives.ReadUInt32LittleEndian(p.Enhancement.AsSpan(i * 7 + 2));
						bool flag4 = num - 1 <= 1;
						flag3 = flag4;
					}
					return flag3;
				}) >= step.Mission.Conditions.Single()) == true;
				break;
			}
			goto default;
		case "equip emblem":
			if ((operation == 680 || operation == 2407) ? true : false)
			{
				flag2 = items.StarEmblems(character.AccountId, character.Id).Any((StarEmblemRecord e) => e.Item != 0);
				break;
			}
			goto default;
		case "equip enchanted item":
		{
			bool flag;
			switch (operation)
			{
			case 19:
			case 134:
			case 272:
			case 680:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				flag2 = equipped.Any((InventoryItemRecord i) => i.Address.Slot == 12 && EquipmentEnhancementCn115.Read(i.State).Card != 0);
				break;
			}
			goto default;
		}
		case "disjoint":
			flag2 = false;
			break;
		case "transform equip journal or equip item":
		{
			bool flag;
			switch (operation)
			{
			case 19:
			case 134:
			case 680:
			case 2260:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				flag2 = equipped.Count(Grouped) >= step.Mission.GroupCount || TransformCommitted(character, before, step);
				break;
			}
			goto default;
		}
		default:
			flag2 = false;
			break;
		}
		bool conditionVerified = flag2;
		return CompleteMission(character, boostUpTrainingState, conditionVerified);
		bool Grouped(InventoryItemRecord i)
		{
			return Groups?.Contains(step.Mission.Groups, i.Item) ?? false;
		}
		bool Type(string name)
		{
			return equipped.Any((InventoryItemRecord i) =>
			{
				string text = inventory.Rule(i.Item)?.Type;
				string text2 = name;
				string text3 = ((text2 == "title") ? "[title name]" : ((!(text2 == "aurora")) ? ("[" + name + "]") : "[aurora avatar]"));
				return text == text3;
			});
		}
	}

	public (uint Item, uint Count)? TrainingJournalNotice(CharacterRecord character, InventoryItemRecord source, PvfContentRecord script)
	{
		BoostUpTrainingState boostUpTrainingState = State(character);
		if ((object)boostUpTrainingState == null || boostUpTrainingState.Step != 9 || boostUpTrainingState.Guide != 2 || boostUpTrainingState.Completed || source.Item != 100051281 || Restrictions?.Read(source)?.Group != 208 || !Restrictions.BanTradableSoul(source) || !PvfBoostUpTrainingItemRestrictions.ZeroPrice(source.State))
		{
			return null;
		}
		PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(script);
		PvfContentRecord pvfContentRecord = delivery.Stackable(10362395u);
		if ((object)rule == null || !(rule.Type == "[coat]") || rule.MinimumLevel != 115 || PvfNpcShopCatalog.Scalar(script, "[rarity]") != 6 || (object)pvfContentRecord == null || PvfConsumableRules.Read(pvfContentRecord, inventory.ItemsNeverExpire).Type != "[material]")
		{
			throw new InvalidDataException("Captured training journal material source changed");
		}
		return (10362395u, 1u);
	}

	private bool JournalDisjointCommitted(CharacterRecord character, MissionSnapshot before)
	{
		IReadOnlyList<InventoryItemRecord> after = inventory.Items(character);
		Dictionary<uint, uint> armory = items.Armory(character.AccountId, character.Id).ToDictionary((ArmoryItemRecord i) => i.Item, (ArmoryItemRecord i) => i.Quantity);
		return before.Items.Any((InventoryItemRecord i) => i.Item == 100051281 && !after.Any((InventoryItemRecord a) => a.Instance == i.Instance) && armory.GetValueOrDefault(i.Item) > (before.Armory.SingleOrDefault((ArmoryItemRecord a) => a.Item == i.Item)?.Quantity ?? 0));
	}

	private bool TransformCommitted(CharacterRecord character, MissionSnapshot before, PvfBoostUpTrainingModeCatalog.Step step)
	{
		return inventory.Items(character).Any((InventoryItemRecord i) =>
		{
			PvfBoostUpTrainingEquipmentGroups? groups = Groups;
			return groups != null && groups.Contains(step.Mission.Groups, i.Item) && before.Items.All((InventoryItemRecord old) => old.Instance != i.Instance || old.Item != i.Item);
		});
	}

	public bool Owns(GameConnectionState c, CharacterRecord character)
	{
		if (owners.TryGetValue((character.AccountId, character.Id), out var value))
		{
			return value == c.ConnectionId;
		}
		return false;
	}

	public void Disconnect(GameConnectionState c)
	{
		foreach (KeyValuePair<(long, long), long> item in owners.Where((KeyValuePair<(long Account, long Character), long> row) => row.Value == c.ConnectionId))
		{
			owners.TryRemove(item);
		}
		observations.TryRemove(c.ConnectionId, out MissionSnapshot _);
		supportApcBindings.TryRemove(c.ConnectionId, out _);
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure != null)
		{
			battles.TryRemove(questAdventure.RunId, out BoostUpTrainingState _);
		}
	}

	public async Task RestoreAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct)
	{
		owners[(character.AccountId, character.Id)] = c.ConnectionId;
		MissionSnapshot missionSnapshot = CaptureMission(character);
		if ((object)missionSnapshot != null)
		{
			EvaluateMission(character, missionSnapshot, 680);
		}
		if ((object)State(character) != null)
		{
			await SendStateAsync(c, character, ct);
		}
		else
		{
			Cn115BoostUpCapsules capsules = Capsules;
			if (capsules != null && capsules.Available)
			{
                Cn110ActivityProjectionBatchR880 capsuleProjectionR900 =
                    capsules.CaptureLoginStateProjectionR900(character);
				await SendCapsuleStateAsync(c, character, capsules, ct);
                capsules.MarkLoginStateProjectionR900(capsuleProjectionR900);
			}
		}
		await EnsureSupportApcAsync(c, character, ct);
	}

	public async Task SendStateAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct)
	{
		BoostUpTrainingState boostUpTrainingState = State(character);
		if ((object)boostUpTrainingState != null)
		{
			uint packedState = (uint)((boostUpTrainingState.Completed ? 2 : boostUpTrainingState.Branch) | (boostUpTrainingState.Step << 8) | (boostUpTrainingState.Guide << 16));
			await Send(c, 0, 2638, BoostUpGuideCn115.BuildState(new BoostUpGuideCn115.State(packedState, 3)), ct);
		}
	}

	public async Task HandleGuideAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null || !Owns(c, character))
		{
			return;
		}
		if (c.QuestAdventure != null)
		{
			if (opcode == 681)
			{
				return;
			}
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure == null || !questAdventure.Settled)
			{
				return;
			}
			QuestAdventureProfile profile = questAdventure.Profile;
			if ((object)profile == null || !profile.IsBoostUpTraining)
			{
				return;
			}
		}
		if (frame.Length < 21)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
		if (array.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(array) != 662)
		{
			return;
		}
		BoostUpGuideCn115.Request request = BoostUpGuideCn115.ParseRequest(opcode, array);
		if (request.Steps.Length != 1)
		{
			throw new InvalidDataException("Only the current single training guide is supported");
		}
		byte[] response;
		if (opcode == 681)
		{
			TriggerGuide(character, request.Steps[0]);
			response = BoostUpGuideCn115.BuildAcceptedReply(opcode, request.Steps[0]);
		}
		else
		{
			response = Claim(character, request.Steps[0], Random.Shared).Response;
			MissionSnapshot missionSnapshot = CaptureMission(character);
			if ((object)missionSnapshot != null)
			{
				EvaluateMission(character, missionSnapshot, 680);
			}
			if (State(character)?.Completed ?? false)
			{
				await SendAccountListAsync(c, ct);
			}
		}
		await inventory.SendBagsAsync(c, character, ct);
		await SendStateAsync(c, character, ct);
		await EnsureSupportApcAsync(c, character, ct);
		await Send(c, 1, opcode, response, ct);
	}

	public async Task RejectCapacityAsync(GameConnectionState c, CancellationToken ct)
	{
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (accountId.HasValue)
		{
			long valueOrDefault2 = accountId.GetValueOrDefault();
			CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
			if ((object)characterRecord != null && Owns(c, characterRecord))
			{
				await SendStateAsync(c, characterRecord, ct);
				await Send(c, 1, 680, BoostUpGuideCn115.BuildCapacityRejectedClaim(), ct);
			}
		}
	}

	public async Task UseAsync(GameConnectionState c, CharacterRecord character, byte[] identity, ushort sequence, CancellationToken ct)
	{
		EtcItemCn115.Request request = EtcItemCn115.Parse(identity);
		string key = Cn110GeneralDurableWireReplayR400.TrainingItem(character.AccountId, character.Id, sequence, identity);
		InventoryUseResult saved;
		try
		{
			bool num = c.Session.State == SessionState.CharacterSelected && c.Session.AccountId == character.AccountId && c.Session.SelectedCharacterId == character.Id;
			bool flag = request.Action == 374 && !owners.ContainsKey((character.AccountId, character.Id));
			if (!num || (!Owns(c, character) && !flag) || c.QuestAdventure != null || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent))
			{
				throw new InvalidDataException("Training item requires the selected character's town connection");
			}
			saved = ((request.Action == 374) ? Enroll(character, key, identity) : OpenEquipment(character, key, identity, Random.Shared));
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			Log?.Write(ProtocolLogLevel.Warn, "TRAINING", "Item retained: " + ex.Message, c.ConnectionId);
			await Send(c, 1, 507, EtcItemCn115.Result(request, Options?.AvatarChangeFailureCode ?? 1), ct);
			return;
		}
		CharacterRecord current = characters.Find(character.AccountId, character.Id) ?? throw new InvalidDataException("Training character disappeared after commit");
		if (request.Action == 374)
		{
			if (Odyssey is { } odyssey && current.IsOdyssey && current.Level >= odyssey.Catalog.MaximumLevel)
            {
                current = odyssey.PrepareSelection(current);
                await c.Sink.SendAsync(inventory.BuildAppearance(c, current), "CN115 training capsule graduation", ct);
                await odyssey.SendAccountAsync(c, ct);
            }
			owners[(current.AccountId, current.Id)] = c.ConnectionId;
			c.QuestTownId = current.TownId;
			c.QuestTownArea = current.AreaId;
			c.QuestTownX = current.X;
			c.QuestTownY = current.Y;
			await Send(c, 0, StoryDigestCn115.Notification, StoryDigestCn115.Snapshot(current.Level), ct);
			// Send NOTI 342 (CLEAR_QUEST_LIST) before S2638 activates BoostUp on the client; otherwise
			// FUN_143569bc0 erases Seria's Room's type 3 right-door warp and FUN_14356ba30 skips
			// re-injecting it because BoostUp blocks FUN_147046280(0x69) (and live boostup.evt sets
			// [event release guide index] -1 so FUN_140bb3a20 never runs on graduation).
			Cn115Progression quests = Progression;
			if (quests != null)
			{
				await quests.SendCompletedQuestsAsync(c, current, ct);
				await quests.SendQuestsAsync(c, current, ct);
			}
			await SendStateAsync(c, current, ct);
			await SendAccountListAsync(c, ct);
		}
		await inventory.SendBagsAsync(c, current, ct);
		await Send(c, 1, 507, saved.Response, ct);
		if (request.Action == 374)
		{
			Cn115Skills skills = inventory.Skills;
			if (skills != null)
			{
				await skills.SendAsync(c, current, "CN115 training capsule skills", ct);
			}
			Cn115Progression quests = Progression;
			if (quests != null)
			{
				await quests.SendExperienceAsync(c, current, ct);
				await quests.SendProgressAsync(c, current, ct);
			}
			Cn115BootstrapOptions options = Options;
			if (options != null)
			{
				await Cn115TownQuestRefresh.SendAsync(c, current.Id, current.TownState, options, ct);
			}
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, current.Id, ct);
			if (BoostUpPass != null)
			{
				await BoostUpPass.SendTownAsync(c, current, ct);
			}
		}
	}

	public void BeforeDispatch(GameConnectionState c, ReadOnlyMemory<byte> frame)
	{
		observations.TryRemove(c.ConnectionId, out MissionSnapshot _);
		if (frame.Length < 13 || frame.Span[0] != 1 || c.QuestAdventure != null)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null || !Owns(c, characterRecord))
		{
			return;
		}
		bool flag;
		switch (BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)))
		{
		case 19:
		case 26:
		case 29:
		case 134:
		case 160:
		case 272:
		case 507:
		case 2260:
		case 2407:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			MissionSnapshot missionSnapshot = CaptureMission(characterRecord);
			if ((object)missionSnapshot != null)
			{
				observations[c.ConnectionId] = missionSnapshot;
			}
		}
	}

	public async Task AfterDispatchAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!observations.TryRemove(c.ConnectionId, out MissionSnapshot value) || frame.Length < 13)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord != null && Owns(c, characterRecord))
		{
			BoostUpTrainingState boostUpTrainingState = State(characterRecord);
			if (((object)boostUpTrainingState != null && boostUpTrainingState.Run == value.State.Run && boostUpTrainingState.Step == value.State.Step + 1 && boostUpTrainingState.Revision == value.State.Revision + 1) || EvaluateMission(characterRecord, value, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1))))
			{
				await SendStateAsync(c, characterRecord, ct);
			}
		}
	}

	public bool AllowsTown(CharacterRecord character, uint town, uint area)
	{
		if (town != catalog.Town)
		{
			return true;
		}
		BoostUpTrainingState boostUpTrainingState = State(character);
		if ((object)boostUpTrainingState != null && !boostUpTrainingState.Completed)
		{
			return area < boostUpTrainingState.Step;
		}
		return false;
	}

	public bool CanEnterTown(GameConnectionState c, CharacterRecord character, uint town, uint area)
	{
		if (town == catalog.Town && Owns(c, character))
		{
			return AllowsTown(character, town, area);
		}
		return false;
	}

	public void ReleaseBattle(QuestAdventureState run)
	{
		battles.TryRemove(run.RunId, out BoostUpTrainingState _);
	}

	public bool BindBattle(GameConnectionState c, CharacterRecord character, QuestAdventureState run)
	{
		BoostUpTrainingState boostUpTrainingState = State(character);
		if (Owns(c, character) && (object)boostUpTrainingState != null &&
			(CanEnterBattle(character, run.Profile.Id) ||
			 (run.Profile.IsBoostUpTraining && run.Clear && run.Settled))) // R246 settled replay bind
		{
			return battles.TryAdd(run.RunId, boostUpTrainingState);
		}
		return false;
	}

	public async Task<bool> FinishBattleAsync(GameConnectionState c, CharacterRecord character, QuestAdventureState run, CancellationToken ct)
	{
		if (!Owns(c, character) || !battles.TryGetValue(run.RunId, out BoostUpTrainingState value) || !run.Loaded || !run.Clear || run.Settled)
		{
			return false;
		}
		if (!CompleteBattle(character, value, run.Profile.Id))
		{
			return false;
		}
		run.Settled = true;
		run.ClearGold = 0u;
		battles.TryRemove(run.RunId, out BoostUpTrainingState _);
		await SendStateAsync(c, character, ct);
		return true;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, body, encrypt: true)), "CN115 training662", ct);
	}

	public TrainingStoryRepairResult RepairCompletedStory(CharacterRecord character)
	{
		BoostUpTrainingState boostUpTrainingState = State(character);
		if ((object)boostUpTrainingState != null && boostUpTrainingState.Completed)
		{
			PvfBoostUpTrainingQuestClear questClear = QuestClear;
			if ((object)questClear != null)
			{
				PvfQuestChain questChain = QuestChain;
				if (questChain != null)
				{
					PvfBoostUpTrainingEnrollmentCatalog enrollment = Enrollment;
					if ((object)enrollment != null)
					{
						if (progress.StoryApplied(character.AccountId, character.Id, boostUpTrainingState.Run, questClear.Identity))
						{
							return TrainingStoryRepairResult.AlreadyApplied;
						}
						IReadOnlyList<QuestRecord> readOnlyList = characters.ActiveQuests(character.AccountId, character.Id);
						IReadOnlyList<uint> completed = characters.CompletedQuests(character.AccountId, character.Id);
						if (!questChain.TrainingStoryRepairEligible(character, readOnlyList, completed, questClear, catalog.GoalLevel))
						{
							return TrainingStoryRepairResult.Unproven;
						}
						IReadOnlyDictionary<ushort, byte> readOnlyDictionary = characters.QuestAnswers(character.AccountId, character.Id);
						BoostUpTrainingQuestPlan plan;
						try
						{
							plan = questChain.TrainingQuestCompletion(character, completed, readOnlyList, questClear, enrollment.ClearQuests, readOnlyDictionary, Options?.TrainingAutoClearQuestionOverrides);
						}
						catch (TrainingQuestionAnswerRequiredException)
						{
							return TrainingStoryRepairResult.Unproven;
						}
						if (!readOnlyList.Any((QuestRecord q) => plan.Completed.Contains(q.Id)))
						{
							return TrainingStoryRepairResult.Unproven;
						}
						return progress.RepairStory(character, boostUpTrainingState, questClear.Identity, readOnlyList, completed, readOnlyDictionary, plan.Completed, plan.Answers);
					}
				}
			}
		}
		return TrainingStoryRepairResult.Unproven;
	}

	public CharacterRecord PrepareSelection(CharacterRecord character)
	{
		Cn115BootstrapOptions? options = Options;
		if (options != null)
		{
			long[] boostUpTrainingStoryRepairCharacterIds = options.BoostUpTrainingStoryRepairCharacterIds;
			if (((boostUpTrainingStoryRepairCharacterIds != null) ? new bool?(boostUpTrainingStoryRepairCharacterIds.Contains(character.Id)) : ((bool?)null)) == true)
			{
				if (RepairCompletedStory(character) == TrainingStoryRepairResult.Conflict)
				{
					throw new InvalidDataException("Training story changed before selection; reconnect to refresh the snapshot");
				}
				return character;
			}
		}
		return character;
	}

	public async Task<bool> EnsureSupportApcAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct)
	{
		PvfBoostUpTrainingSupportApc supportApc = SupportApc;
		if ((object)supportApc != null && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId == character.AccountId && c.Session.SelectedCharacterId == character.Id)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && Owns(c, character))
			{
				BoostUpTrainingState boostUpTrainingState = State(character);
				if ((object)boostUpTrainingState != null && !boostUpTrainingState.Completed)
				{
					QuestAdventureState questAdventure = c.QuestAdventure;
					if (questAdventure != null)
					{
						QuestAdventureProfile profile = questAdventure.Profile;
						if ((object)profile != null && !profile.IsBoostUpTraining)
						{
							goto IL_0120;
						}
					}
					var binding = (character.Id, boostUpTrainingState.Run, boostUpTrainingState.Step);
					if (supportApcBindings.TryGetValue(c.ConnectionId, out var previous) && previous == binding)
						return true;
					ushort uid = checked((ushort)character.Id);
					await SendSupportSelectionAsync(c, BoostUpApcCn115.Selection(supportApc.SpecialIndex), ct);
					await Send(c, 0, 1382, BoostUpApcCn115.Owner(uid), ct);
					await Send(c, 0, 1879, BoostUpApcCn115.Active(), ct);
					supportApcBindings[c.ConnectionId] = binding;
					return true;
				}
			}
		}
		goto IL_0120;
		IL_0120:
		return false;
	}

	private static Task SendSupportSelectionAsync(GameConnectionState c, byte[] body, CancellationToken ct)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
		{
			zLibStream.Write(body);
		}
		return c.Sink.SendAsync(GamePacketCn115.Seal(0, 1754, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 1754, memoryStream.ToArray(), encrypt: true), compressed: true), "CN115 training662 support APC selection", ct);
	}

	public async Task HandleSupportApcAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null || !Owns(c, character))
		{
			return;
		}
		BoostUpTrainingState boostUpTrainingState = State(character);
		if ((object)boostUpTrainingState == null || boostUpTrainingState.Completed || frame.Length != ((opcode == 2334) ? 17 : 21))
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
		int num;
		switch (opcode)
		{
		case 2334:
			if (c.QuestAdventure == null && BoostUpApcCn115.IsRequest(array) && (object)SupportApc != null)
			{
				supportApcBindings.TryRemove(c.ConnectionId, out _);
				await Send(c, 1, opcode, BoostUpApcCn115.Accepted(), ct);
				await EnsureSupportApcAsync(c, character, ct);
			}
			return;
		case 1811:
			num = (BoostUpApcCn115.IsTagRequest(array) ? 1 : 0);
			break;
		default:
			num = 0;
			break;
		}
		bool flag = (byte)num != 0;
		if (flag)
		{
			flag = await EnsureSupportApcAsync(c, character, ct);
		}
		if (flag)
		{
			await Send(c, 1, opcode, BoostUpApcCn115.Accepted(), ct);
		}
	}
}
