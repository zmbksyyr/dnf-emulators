using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>A complete ordinary weapon instance in a bag, cargo, or native main/offhand worn slot.</summary>
public sealed record LocalWeaponAsset(LocalEquippedWeapon Weapon, byte Location, ushort Slot, ImmutableArray<byte> Raw119,
    LocalItemAttributes? Attributes=null, ImmutableArray<byte> Detail=default)
{
    // New acquisition rules retain their full template; legacy weapons use the canonical columns.
    public LocalItemTemplate? FrozenTemplate { get; init; }
}
public sealed record LocalAssetMove(ushort Sequence, byte SourceList, ushort SourceSlot, uint SourceTemplate, uint Count,
    byte DestinationList, ushort DestinationSlot, uint DestinationTemplate, uint DestinationStack,
    uint ActorIndex, byte State0, byte State1);
public sealed record LocalAssetMoveResult(byte SourceList, ushort SourceSlot, uint Count, byte DestinationList, ushort DestinationSlot);
public sealed record LocalAssetMoveReceipt(LocalAssetMove Request, LocalAssetMoveResult Result, long Revision);
public sealed record LocalCashPurchaseCount(long PeriodStart,uint Count);
public sealed record LocalAssetsSnapshot(Guid Owner, long Epoch, ushort CharacterId, long Revision,
    ImmutableArray<LocalWeaponAsset> Weapons, LocalAssetMoveReceipt? LastMove=null) : IModuleState
{
    public ImmutableArray<LocalItemAsset> Items { get; init; } = [];
    public long Gold { get; init; }
    public long AccountCargoGold { get; init; }
    public long Coin { get; init; }
    public long Cera { get; init; }
    public LocalAccountPremium Premium { get; init; } = LocalAccountPremium.Empty;
    public long AccountRevision { get; init; }
    public int UniqueAvatarGauge { get; init; }
    public ImmutableArray<LocalOculusGuideBinding> OculusGuideBindings {get;init;}=[];
    // Account-scoped native units; the PVF currently uses 10 units per displayed 1%.
    public uint TreasureGauge { get; init; }
    // 商城积分（账号级），存 local_entry_accounts.mileage；只经点券消费返还、积分商店、积分魔袋改变。
    public long Mileage { get; init; }
    // 欢乐代币（账号级），对应 0/53 的第三个余额，存 local_entry_accounts.event_cera。
    public long EventCera { get; init; }
    public ImmutableDictionary<uint,LocalCashPurchaseCount> CashPurchases { get; init; } = ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty;
    public ushort PersonalCargoCapacity { get; init; } = 152;
    public ushort AccountCargoCapacity { get; init; }
    public ushort BagExpansion { get; init; } = 24;
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalAssetCarryLimits? CarryLimits { get; init; }
    public ImmutableDictionary<string,LocalRewardReceipt> Receipts { get; init; } = ImmutableDictionary<string,LocalRewardReceipt>.Empty;
    internal LocalReceiptAdditions? ReceiptAppend {get;init;}
    public LocalFateExchangeState Exchange { get; init; } = LocalFateExchangeState.Empty;
    public LocalFateExchangeInput? PendingExchange { get; init; }
    public bool Current(LocalAccountSnapshot account)=>account.Selected is {} character
        && Owner==account.OwnerGuid && Epoch==account.Epoch && CharacterId==character.Id && Revision==character.Revision;
    public LocalEquippedWeapon? Equipped=>Weapons.SingleOrDefault(w=>w.Location==3&&w.Slot==12)?.Weapon;
    public ImmutableArray<LocalItemAsset> Worn=>LocalItemRules.All(this).Where(row=>row.Location==3).OrderBy(row=>row.Slot).ToImmutableArray();
}
public enum LocalAssetsStatus { Projected, Moved, Replayed, Rejected, LeaseLost, PersistenceFailure, Sorted, Protected, SharedMaterialsImported }
public sealed record LocalAssetsOutcome(LocalAssetsStatus Result, LocalAccountSnapshot Account, LocalAssetsSnapshot? Assets,
    LocalAssetMoveResult? Move=null, bool Apply=false, bool ApplyAccount=false, string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public LocalMegaphoneDelivery? Megaphone {get;init;}
    public bool ProtectionUnlocked {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null ? [] : Megaphone is {} sent?
        [Account,Assets,sent.Receipt]:ApplyAccount ? [Account,Assets] : [Assets];
}
public sealed record LocalAssetsReadCommand : SessionCommand
{
    public bool SpaceSync {get;init;}
}
public sealed record LocalTownInventoryCommand : SessionCommand;
public sealed record LocalAssetsMoveCommand(LocalAssetMove Move) : SessionCommand;
public interface IPreparedLocalAssetsWrite : IDisposable
{
    LocalBattlePassGameplayProgress? BattlePassProgress=>null;
    LocalAccountSnapshot ProposedAccount { get; }
    LocalAssetsSnapshot ProposedAssets { get; }
    // LocalEntryPersistenceException means a proved rollback; every uncertain commit must retain its original exception.
    void Commit();
}
public interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareInventoryActionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalInventoryActionPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Inventory actions are not supported by this store");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetArtifactSaleAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,ImmutableArray<Guid> artifacts,CancellationToken token)
        =>throw new InvalidDataException("Pet equipment sale storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentDisassemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalEquipmentDisassemblyPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Equipment disassembly requires catalog-revalidated storage");
    ValueTask<IPreparedLocalAssetsWrite> PrepareExpertDisassemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalExpertDisassembly disassembly,CancellationToken token)
        =>throw new NotSupportedException("Expert disassembly storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareItemProtectionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalItemProtectionTarget target,CancellationToken token)
        =>throw new NotSupportedException("Native item protection storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareTutorialCompletionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalTutorialCompletionPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Tutorial completion requires an atomic durable store");
    ValueTask<IPreparedLocalAssetsWrite> PrepareNpcPurchaseAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalNpcPurchaseProof proof,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("NPC purchase requires catalog-revalidated storage");
    ValueTask<IPreparedLocalAssetsWrite> PrepareSeriaExchangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalSeriaExchangeProof proof,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("Seria exchange requires catalog-revalidated account purchase storage");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarCompoundPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated avatar compound transactions");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAbsoluteAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAbsoluteAvatarPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support PVF-revalidated absolute avatar compound transactions");
    ValueTask<IPreparedLocalAssetsWrite> PrepareUniqueAvatarAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalUniqueAvatarPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Unique avatar storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDrillAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarDrillPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar drill storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarEmblemAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEmblemPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar emblem storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentEmblemAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEquipmentEmblemPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Equipment emblem storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentSocketAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEquipmentSocketPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Equipment socket storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarConversionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarConversionPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar conversion storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDisassemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarDisassemblyPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar disassembly storage unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEmblemCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEmblemCompoundPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Emblem compound storage unavailable");
    Task<ImmutableArray<LocalAbaddonHistory>> ReadAbaddonHistoryAsync(LocalAccountSnapshot expected,CancellationToken token)
        =>throw new NotSupportedException("Abaddon requires account-wide admission history");
    Task<ImmutableArray<LocalAbaddonHistory>> ReadValleyViewHistoryAsync(LocalAccountSnapshot expected,CancellationToken token)
        =>ReadAbaddonHistoryAsync(expected,token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareAncientHeroLuckyBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAncientHeroLuckyBoxPlan plan,ILocalTownRoutes towns,CancellationToken token)
        =>throw new NotSupportedException("Lucky-box rewards and account gauge require one atomic transaction");
    ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMaterialConsumeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalSkillMaterialConsumePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("Skill material consumption requires its dedicated atomic proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,CancellationToken token)
        =>PrepareBattlePassCombatAsync(expected,before,character,next,proof,null,token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,LocalPetGrowthPlan? petGrowth,CancellationToken token)
        =>throw new NotSupportedException("Battle Pass combat progress requires the same death transaction and frozen run proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassMissionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassMissionPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Battle Pass missions require a frozen account transaction proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassClaimAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassPlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("Battle Pass requires its complete account and reward proof");
    ValueTask<IPreparedLocalAssetsWrite> PreparePrivilegeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalPrivilegePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("Privilege service requires its complete account and reward proof");
    ValueTask<IPreparedLocalAssetsWrite> PreparePremiumCartAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,CancellationToken token)
        =>throw new NotSupportedException("Premium cart requires its complete atomic commerce implementation");
    ValueTask<IPreparedLocalAssetsWrite> PreparePremiumAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("Premium requires its dedicated account transaction");
    ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMasterExpiryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalSkillMasterExpiry expiry,ILocalSkillCatalog skills,CancellationToken token)
        =>throw new NotSupportedException("Contract expiry requires exact skill refund proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAwakeningRecoveryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAwakeningRecovery recovery,ILocalSkillCatalog skills,CancellationToken token)
        =>throw new NotSupportedException("Inactive page recovery requires exact second awakening grants");

    ValueTask<IPreparedLocalAssetsWrite> PrepareCharacterRenameGrantAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacterRenameGrantPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Character rename requires its dedicated atomic entitlement proof");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetCareAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetCarePlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support verified pet care transactions");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetGrowthAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalPetGrowthPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Pet growth requires its same-death atomic proof");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetRenameAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetRenamePlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated pet rename transactions");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetQuestAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetQuestPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Pet quest evolution requires the bound instance and quest transaction");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetChangePlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support atomic pet changes");
    ValueTask<IPreparedLocalAssetsWrite> PreparePetHatchAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetHatchPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated pet hatching");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAutomaticRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAutomaticRepairPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Automatic repair requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareHpMpRecoveryAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalHpMpRecoveryPlan plan,CancellationToken token)
        =>throw new NotSupportedException("HP/MP recovery writer unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalSelectionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCrystalSelectionPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Crystal selection requires its dedicated atomic proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareSevenBuffAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalSevenBuffPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Seven buffs require exact character usage proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareStaminaAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalStaminaPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Town recovery requires exact service usage proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDyeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarDyePlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated avatar dye transactions");
    ValueTask<IPreparedLocalAssetsWrite> PrepareCommunicatorAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCommunicatorPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support the dedicated communicator transaction");
    ValueTask<IPreparedLocalAssetsWrite> PrepareContainerCouponAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalContainerCouponPlan plan,CancellationToken token)
        =>throw new NotSupportedException("ContainerCoupon requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareCargoStageGiftAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCargoStageGiftPlan plan,CancellationToken token)
        =>throw new NotSupportedException("CargoStageGift requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareQualityBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalQualityBoxPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Quality box requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAutumnTitleUpgradeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAutumnTitleUpgradePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("Title upgrade requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentAssemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalEquipmentAssemblyProof proof,CancellationToken token)
        =>throw new NotSupportedException("Equipment drawing requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareTeleportAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalTeleportPlan plan,CancellationToken token)
        =>throw new NotSupportedException("This store does not support the teleport transaction");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarAbilityChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarAbilityChangePlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar ability requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentDurabilityAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEquipmentDurabilityPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Durability requires its dedicated atomic implementation");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAuraSkinAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAuraSkinPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Aura skin unlock requires its dedicated ticket transaction");
    Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token);
    // Only for display counters derived from the immutable receipt ledger.
    ValueTask<bool> ReceiptsCurrentAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,CancellationToken token)
        =>ValueTask.FromResult(false);
    ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
        =>throw new NotSupportedException("This store does not support shared gameplay commits");
    ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonTransitionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        =>PrepareGameplayChangeAsync(expected,before,character,next,token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonGoldAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        =>PrepareGameplayChangeAsync(expected,before,expected.Selected!,next,token);
    // A teammate's kill grants this character its own rewards but no personal kill credit.
    ValueTask<IPreparedLocalAssetsWrite> PreparePartyKillAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalDungeonState run,LocalDungeonRoom room,ushort actor,CancellationToken token)
        =>PrepareGameplayChangeAsync(expected,before,character,next,token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareSirocoReturnAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalDungeonState run,CancellationToken token)
        =>throw new NotSupportedException("This store does not support Siroco challenge return");
    /// <summary>礼包开出的契约道具折算账号特权：带专用证明，只放行这一次特权递增。</summary>
    ValueTask<IPreparedLocalAssetsWrite> PrepareContractGrantAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalContractGrantProof proof,CancellationToken token)
        =>throw new NotSupportedException("This store does not support contract grants");
    /// <summary>礼盒奖励含护石、符文或司南时，专用栏与背包在同一事务提交。</summary>
    ValueTask<IPreparedLocalAssetsWrite> PrepareGiftChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalContractGrantProof? contracts,LocalTalismanChange? talismans,
        ImmutableArray<LocalWeiyangCompass> compasses,CancellationToken token)
        =>throw new NotSupportedException("This store does not support dedicated gift rewards");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarPresetAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarPresetPlan plan,CancellationToken token)
        =>throw new NotSupportedException("Avatar preset requires its dedicated transaction");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCloneMoveAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarCloneMovePlan plan,CancellationToken token)
        =>throw new NotSupportedException("Clone appearance changes require an exact move proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareSkillStyleCartAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalSkillStylePurchase purchase,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,ILocalSkillCatalog skills,CancellationToken token)
        =>throw new NotSupportedException("Skill style requires its complete atomic purchase proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareFreeCashPurchaseAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalCashFreePurchaseProof proof,
        ILocalCommerceCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated free cash purchases");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalAccountCargoGoldCommand command,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("Account cargo gold requires its exact shared wallet transfer proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,bool open,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("This store does not support account cargo opening and resource-paid upgrades");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalCommerceCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated equipment repair");
    /// <summary>副职业附魔：除指定装备的附魔字段外，仍按普通玩法变更校验。</summary>
    ValueTask<IPreparedLocalAssetsWrite> PrepareExpertEnchantAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,Guid target,CancellationToken token)
        =>throw new NotSupportedException("Expert enchant storage is unavailable");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        =>throw new NotSupportedException("This store does not support catalog-revalidated equipment crafting");
}

public static partial class LocalAssetsRules
{
    public const ushort FirstBagSlot=9,LastBagSlot=64,WeaponSlot=12;
    public static bool CanProject(LocalAccountSnapshot account)=>account.Selected is not null
        && account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady;
    // 决斗大厅的账号停在 Selected，不经过城镇就绪。AI 房和练习房内不开放。
    internal static bool InDuelLobby(LocalAccountSnapshot account,SessionSnapshot snapshot)=>
        account is {Phase:LocalEntryPhase.Selected,Selected:{Level:>=50,Gameplay.Initialized:true}}
        &&snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel,Ready:true,Position.Town:10}
        &&snapshot.Get<LocalDungeonState>() is not {Phase:not LocalDungeonPhase.Idle}
        &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true&&snapshot.Get<LocalArcadeState>() is not {Closed:false};
    public static bool CanMove(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery=null)=>!(recovery is {SelectorOnly:false} pending && pending.Current(account)) && account.Selected is not null
        && account.Phase==LocalEntryPhase.TownReady
        && (run is null || !run.Current(account) || run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting);
    public static bool CanMoveEquipment(LocalAccountSnapshot account,LocalDungeonState? run,LocalAssetMove move,LocalTownRecovery? recovery=null)
    {
        if(CanMove(account,run,recovery))return true;
        bool equipmentExchange=(move.SourceList==0 && move.DestinationList==3) || (move.SourceList==3 && move.DestinationList==0);
        // A freshly created character auto-equips its starter weapon (bag 9 -> slot 12)
        // before the client reports the town ready; the inventory is already projected.
        if(equipmentExchange && account.Phase==LocalEntryPhase.TownLoading && account.Selected is not null
            && LocalEntryRules.Owns(account,account.OwnerGuid) && recovery?.MatchesOwner(account)!=true
            && (run is null || run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting
                || run.Owner!=account.OwnerGuid || run.Epoch!=account.Epoch || run.CharacterId!=account.Selected.Id))
            return true;
        // C19 拖到空格时客户端也可能把空格放在前端；由容器规划按两端的实际物品处理。
        bool withinBag=move.SourceList==0 && move.DestinationList==0;
        return (equipmentExchange || withinBag) && CanExchangeInDungeon(account,run,recovery);
    }
    // Ordinary and special equipment share the room checks. Each move planner
    // still owns its allowed endpoints, wearer, locks and capacity.
    internal static bool CanExchangeInDungeon(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery)
    {
        if(!LocalEntryRules.Owns(account,account.OwnerGuid) || recovery?.Current(account)==true
            || run is null || !run.Current(account) || run.Phase!=LocalDungeonPhase.Ready || run.RunId==Guid.Empty
            || run.InCinematicLayer || run.Death is not null || !account.Selected!.Gameplay.Initialized
            || account.Selected.Gameplay.Progression.Hp==0 || run.Definition is not {} definition
            || string.IsNullOrWhiteSpace(definition.ResourceHash) || run.Room is not {} room
            || !run.InitializedRooms.Contains((room.X,room.Y)))return false;
        return LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(r=>r.X==room.X && r.Y==room.Y)==room;
    }
    public static void Validate(LocalAssetsSnapshot assets,LocalAccountSnapshot account)
    {
        LocalFateExchangeRules.ValidateState(account.Exchange,account.AssetRevision);
        LocalOculusGuideBindingRules.Validate(assets.OculusGuideBindings);
        LocalPremiumRules.Validate(account.Premium);
        if(assets.Premium!=account.Premium)throw new InvalidDataException("Assets and account activity state disagree");
        if(assets.PendingExchange is not null || !LocalFateExchangeRules.Same(assets.Exchange,account.Exchange))
            throw new InvalidDataException("Assets and account exchange facts disagree");
        if(!assets.Current(account) || assets.Weapons.IsDefault || assets.Weapons.Length>721)
            throw new LocalEntryLeaseException();
        var selected=account.Selected!;
        LocalSkillBuilds.Validate(selected.Gameplay);
        LocalCrystalContractRules.Validate(selected.Gameplay);
        LocalCharacterServiceRules.Validate(account.Premium.Services,selected.Gameplay.CharacterServices);
        LocalGoldExpansionRules.Validate(selected.Gameplay.GoldExpansion);
        int itemCount=assets.Weapons.Length+(assets.Items.IsDefault?0:assets.Items.Length);
        var instances=new HashSet<Guid>(itemCount);var positions=new HashSet<(byte,ushort)>(itemCount);
        foreach(var row in assets.Weapons)
        {
            var item=LocalItemRules.FromWeapon(row);
            LocalItemRules.Validate(item,assets);
            if(!LocalItemRules.Position(item,assets) || !Enumerable.Range(0,16).Any(job=>row.Weapon.IsValidFor((byte)job,byte.MaxValue))
                || row.Raw119.IsDefault || row.Raw119.Length!=119 || !instances.Add(row.Weapon.InstanceId)
                || !positions.Add((row.Location,row.Slot))
                || row.Attributes is {} attributes && (attributes.QualitySeed!=row.Weapon.QualitySeed || attributes.Durability!=row.Weapon.Durability)
                || row.Location==3 && !row.Weapon.IsValidFor(selected.Job,byte.MaxValue))
                throw new InvalidDataException("Invalid ordinary weapon instance or position");
            if(row.Location==3&&row.Slot==LocalOffhandWeaponRules.Slot
                &&!LocalOffhandWeaponRules.Allows(selected,item.Template))
                throw new InvalidDataException("Saved offhand weapon is incompatible with its wearer");
        }
        foreach(var row in assets.Items)
        {
            LocalItemRules.Validate(row,assets);
            if(row.Location==3 && (selected.Job>15 || (row.Template.UsableJobs&(1<<selected.Job))==0))
                throw new InvalidDataException("Saved ordinary equipment is incompatible with its character");
            if(!instances.Add(row.InstanceId)||!positions.Add((row.Location,row.Slot)))throw new InvalidDataException("Asset identity or position is duplicated");
        }
        if(assets.UniqueAvatarGauge is <0 or >1000 || assets.Gold is <0 or >uint.MaxValue || assets.Coin is <0 or >uint.MaxValue || assets.Cera is <0 or >int.MaxValue
            || assets.AccountCargoGold is <0 or >int.MaxValue || assets.AccountCargoGold!=account.AccountCargoGold
            || assets.Cera!=account.Cera || assets.AccountRevision!=account.AssetRevision || assets.PersonalCargoCapacity>264
            || assets.AccountCargoCapacity>256 || assets.BagExpansion is not (0 or 8 or 16 or 24)
            || assets.TreasureGauge>int.MaxValue || assets.Mileage is <0 or >int.MaxValue
            || assets.EventCera is <0 or >int.MaxValue || assets.EventCera!=account.EventCera || assets.Items.IsDefault)throw new InvalidDataException("Asset wallet, gauge or capacity is invalid");
        if(assets.Equipped!=selected.Weapon)throw new InvalidDataException("Actor weapon and asset position disagree");
        if(!selected.Worn.IsDefaultOrEmpty)
        {
            var worn=assets.Worn;
            if(selected.Worn.Length!=worn.Length||selected.Worn.Any(row=>!worn.Any(other=>LocalItemRules.Same(row,other))))
                throw new InvalidDataException("Actor ordinary wear and complete asset positions disagree");
        }
    }
    public static LocalAccountSnapshot ProposedAccount(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        Validate(before,account);
        if(account.Phase is not (LocalEntryPhase.TownReady or LocalEntryPhase.Selected) || !next.Current(account with {Selected=account.Selected! with {Revision=next.Revision}})
            || next.Weapons.IsDefault || next.Revision!=checked(before.Revision+1) || before.Weapons.Length!=next.Weapons.Length
            || !before.Weapons.All(row=>next.Weapons.Any(other=>row.Weapon==other.Weapon
                && row.Raw119.AsSpan().SequenceEqual(other.Raw119.AsSpan()))))
            throw new InvalidDataException("Asset movement must preserve the owner, every instance and every opaque byte");
        var selected=account.Selected! with {Revision=next.Revision,Weapon=next.Equipped,Worn=next.Worn};
        if(account.Characters.Count(c=>c.Id==selected.Id)!=1)throw new InvalidDataException("Selected character is absent from the roster");
        var proposed=account with {Selected=selected,Characters=account.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
        Validate(next,proposed);return proposed;
    }
    public static bool SameWeapons(LocalAssetsSnapshot left,LocalAssetsSnapshot right)=>left.Weapons.Length==right.Weapons.Length
        && left.Weapons.All(row=>right.Weapons.Any(other=>row.Weapon==other.Weapon && row.Location==other.Location
            && row.Slot==other.Slot && row.Raw119.AsSpan().SequenceEqual(other.Raw119.AsSpan())));
    public static bool SameAccountFacts(LocalAccountSnapshot left,LocalAccountSnapshot right)
    {
        if((left with {Characters=right.Characters,Selected=right.Selected,Exchange=right.Exchange,GameOptions=right.GameOptions,Hotkeys=right.Hotkeys})!=right
            || !left.GameOptions.AsSpan().SequenceEqual(right.GameOptions.AsSpan())
            || !left.Hotkeys.AsSpan().SequenceEqual(right.Hotkeys.AsSpan())
            || !LocalFateExchangeRules.Same(left.Exchange,right.Exchange) || left.Characters.Length!=right.Characters.Length
            || (left.Selected is null)!=(right.Selected is null))return false;
        if(left.Selected is {} selected && !SameCharacter(selected,right.Selected!))return false;
        return left.Characters.Zip(right.Characters).All(pair=>
            // The exact selected objects were already compared above. Keep
            // comparing separately materialized roster entries, even with the
            // same ID, so an inconsistent selected/roster pair still rejects.
            ReferenceEquals(pair.First,left.Selected)&&ReferenceEquals(pair.Second,right.Selected)
                ||SameCharacter(pair.First,pair.Second));
        static bool SameCharacter(LocalCharacter left,LocalCharacter right)=>(left with {Stats=right.Stats,Gameplay=right.Gameplay,Worn=right.Worn})==right
            && left.Stats.Values.Count==right.Stats.Values.Count
            && left.Stats.Values.All(pair=>right.Stats.Values.TryGetValue(pair.Key,out long value) && value==pair.Value)
            && LocalItemRules.SameProfile(left.Gameplay,right.Gameplay) && left.Worn.Length==right.Worn.Length
            && left.Worn.All(row=>right.Worn.Any(other=>LocalItemRules.Same(row,other)));
    }
    public static (LocalAssetsSnapshot Next,LocalAssetMoveResult Result) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAssetMove move)
        =>PlanContainerMove(account,before,move);
}

/// <summary>Assets use the existing session queue and account lease. No independent owner or writer.</summary>
public sealed class LocalAssetsExecutor(ILocalAssetsStore store,ICommandExecutor inner,ILocalItemTemplates? templates=null,ILocalInventorySortCatalog? sortCatalog=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalAssetsReadCommand or LocalAssetsMoveCommand or LocalInventorySortCommand or LocalItemProtectionCommand or LocalTownInventoryCommand or LocalSharedMaterialImportCommand or LocalInventoryExpiryCommand or LocalMegaphoneCommand or LocalUpgradeGiftCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var previous=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalAssetsStatus status,string? reason=null)=>new("LocalAssets",new LocalAssetsOutcome(status,account,previous,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalAssetsStatus.LeaseLost);
        bool duelLobby=command is (LocalAssetsMoveCommand or LocalInventorySortCommand or LocalAssetsReadCommand {SpaceSync:true})
            &&LocalAssetsRules.InDuelLobby(account,context.Snapshot);
        if(!duelLobby&&!LocalAssetsRules.CanProject(account))return Result(LocalAssetsStatus.Rejected,"Selected character is not loaded");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before,account);
            if((duelLobby||account.Phase==LocalEntryPhase.TownReady) && previous is not null && previous.Current(account) && LocalItemRules.SameAssets(previous,before))
                before=before with {LastMove=previous.LastMove};
            if(command is LocalAssetsReadCommand)
                return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
            if(command is LocalUpgradeGiftCommand gift)
            {
                if(account.Selected?.Id!=gift.Actor||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),
                    context.Snapshot.Get<LocalTownRecovery>()))return Result(LocalAssetsStatus.Rejected,"Gift outside town");
                var after=gift.Plan(account,before);
                var spend=await store.PrepareGameplayChangeAsync(account,before,account.Selected,after,token);
                try{return new("LocalAssets",Prepared:new ImportPrepared(spend,account,before,account.Selected,after));}
                catch{spend.Dispose();throw;}
            }
            if(command is LocalMegaphoneCommand horn)
            {
                var (after,delivery)=await LocalMegaphone.PlanAsync(store,context,account,before,horn,token);
                var sender=LocalTitleItemEvents.Used(account.Selected!,before.Items.Single(row=>row.InstanceId==horn.InstanceId).Template.TemplateId);
                var spend=await store.PrepareGameplayChangeAsync(account,before,sender,after,token);
                try{return new("LocalAssets",Prepared:new ImportPrepared(spend,account,before,sender,after,megaphone:delivery));}
                catch{spend.Dispose();throw;}
            }
            if(command is LocalTownInventoryCommand or LocalSharedMaterialImportCommand or LocalInventoryExpiryCommand)
            {
                var character=account.Selected!;var next=before;var status=LocalAssetsStatus.Projected;
                if(command is not LocalInventoryExpiryCommand)
                {
                    if(account.Phase!=LocalEntryPhase.TownLoading)return Result(LocalAssetsStatus.Rejected,"Shared material import belongs to initial town projection");
                    (character,next)=LocalSharedMaterialRules.Import(account,before);
                    if(command is LocalTownInventoryCommand&&!ReferenceEquals(next,before))status=LocalAssetsStatus.SharedMaterialsImported;
                }
                // The import proof requires all unrelated items to survive intact.
                // Only an unchanged import can share this read with expiry.
                if(ReferenceEquals(next,before)&&command is not LocalSharedMaterialImportCommand)
                    next=LocalInventoryExpiryRules.Plan(account,before,
                        account.Phase==LocalEntryPhase.TownLoading?templates:null,DateTimeOffset.UtcNow);
                if(ReferenceEquals(next,before))return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
                var change=await store.PrepareGameplayChangeAsync(account,before,character,next,token);
                try{return new("LocalAssets",Prepared:new ImportPrepared(change,account,before,character,next,status));}
                catch{change.Dispose();throw;}
            }
            if(command is LocalInventorySortCommand sort)
            {
                var run=context.Snapshot.Get<LocalDungeonState>();
                var recovery=context.Snapshot.Get<LocalTownRecovery>();
                if(!duelLobby&&!LocalAssetsRules.CanMove(account,run,recovery)
                    && !(sort.List is 0 or 1 or 7 && LocalAssetsRules.CanExchangeInDungeon(account,run,recovery))
                    && !(sort.List==2 && LocalCargoOwl.CanAccess(account,before,context.Snapshot)))
                    return Result(LocalAssetsStatus.Rejected,"Inventory sorting is unavailable in this scene");
                if(sort.List is 1 or 7)
                {
                    var character=LocalInventorySortRules.PlanSpecial(account,before,sort,sortCatalog);
                    if(ReferenceEquals(character,account.Selected))
                        return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Sorted,account,before,Apply:true));
                    var specialWrite=await store.PrepareGameplayChangeAsync(account,before,character,before,token);
                    try{return new("LocalAssets",Prepared:new ImportPrepared(specialWrite,account,before,character,before,LocalAssetsStatus.Sorted));}
                    catch{specialWrite.Dispose();throw;}
                }
                var sorted=LocalInventorySortRules.Plan(account,before,sort,sortCatalog);
                if(ReferenceEquals(sorted,before))
                    return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Sorted,account,before,Apply:true));
                var sorting=await store.PrepareAssetsAsync(account,before,sorted,token);
                try{return new("LocalAssets",Prepared:new Prepared(sorting,account,before,sorted,null,LocalAssetsStatus.Sorted));}
                catch{sorting.Dispose();throw;}
            }
            if(command is LocalItemProtectionCommand protection)
            {
                var run=context.Snapshot.Get<LocalDungeonState>();
                var recovery=context.Snapshot.Get<LocalTownRecovery>();
                if(!LocalAssetsRules.CanMove(account,run,recovery)&&!LocalAssetsRules.CanExchangeInDungeon(account,run,recovery))
                    return Result(LocalAssetsStatus.Rejected,"Item protection is unavailable in this scene");
                var target=LocalItemProtectionRules.Plan(before,protection);
                IPreparedLocalAssetsWrite protectionWrite;
                try{protectionWrite=await store.PrepareItemProtectionAsync(account,before,target,token);}
                catch(NotSupportedException){return Result(LocalAssetsStatus.Rejected,"Native item protection storage is unavailable");}
                try{return new("LocalAssets",Prepared:new ProtectionPrepared(protectionWrite,account,before,target));}
                catch{protectionWrite.Dispose();throw;}
            }
            var request=((LocalAssetsMoveCommand)command).Move;
            if(!duelLobby&&!LocalAssetsRules.CanMoveEquipment(account,context.Snapshot.Get<LocalDungeonState>(),request,context.Snapshot.Get<LocalTownRecovery>())
                && !(request.SourceList is 0 or 2 && request.DestinationList is 0 or 2
                    && LocalCargoOwl.CanAccess(account,before,context.Snapshot)))
                return Result(LocalAssetsStatus.Rejected,"Container move is unavailable in this scene");
            // This module's bounded immediate retransmission policy: same sequence,
            // exact body and unchanged post-commit revision only. New sequences are new moves.
            if(before.LastMove is {} receipt && receipt.Request==request && receipt.Revision==before.Revision)
                return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Replayed,account,before,receipt.Result,Apply:true));
            var plan=LocalAssetsRules.PlanContainerMove(account,before,request,
                context.Snapshot.Get<LocalChannelState>() is null or {Kind:LocalChannelKind.Town});
            var write=await store.PrepareAssetsAsync(account,before,plan.Next,token);
            try{return new("LocalAssets",Prepared:new Prepared(write,account,before,plan.Next,plan.Result));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalAssetsStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalAssetsStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalAssetsStatus.Rejected,ex.Message);}
    }
    private sealed class ImportPrepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success {get;}
        public ImportPrepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot planned,
            LocalAssetsStatus status=LocalAssetsStatus.Projected,LocalMegaphoneDelivery? megaphone=null)
        {
            _write=write;var assets=write.ProposedAssets;var expected=LocalAssetsRules.ProposedGameplayAccount(account,before,character,assets);
            if(!LocalAssetsRules.MatchesMaterialization(before,planned,assets)||!LocalAssetsRules.SameAccountFacts(expected,write.ProposedAccount))
                throw new InvalidDataException("Prepared gameplay asset change differs from its complete source facts");
            LocalAssetsRules.Validate(assets,write.ProposedAccount);
            Success=new("LocalAssets",new LocalAssetsOutcome(status,write.ProposedAccount,assets,Apply:true,ApplyAccount:true){Megaphone=megaphone});
            _failure=new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.PersistenceFailure,account,before,Reason:"ImportCommit"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;
        private readonly CommandEffect _failure;
        private int _disposed;
        public CommandEffect Success { get; }
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot before,LocalAssetsSnapshot assets,
            LocalAssetsSnapshot planned,LocalAssetMoveResult? move,LocalAssetsStatus status=LocalAssetsStatus.Moved)
        {
            _write=write;
            // Read and validate every proposed value before the owner may COMMIT.
            var proposedAccount=write.ProposedAccount;var proposedAssets=write.ProposedAssets;
            var expected=LocalAssetsRules.ProposedGameplayAccount(before,assets,before.Selected!,proposedAssets);
            LocalAssetsRules.Validate(proposedAssets,proposedAccount);
            if(!LocalAssetsRules.SameAccountFacts(proposedAccount,expected)
                || !proposedAssets.Current(expected) || !LocalAssetsRules.MatchesMaterialization(assets,planned,proposedAssets))
                throw new InvalidDataException("Prepared assets differ from the authorized complete container move");
            Success=new("LocalAssets",new LocalAssetsOutcome(status,proposedAccount,proposedAssets,move,true,true));
            _failure=new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.PersistenceFailure,before,assets,Reason:"Commit"));
        }
        public CommandEffect? Commit()
        {try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
    private sealed class ProtectionPrepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;
        private readonly CommandEffect _failure;
        private int _disposed;
        public CommandEffect Success { get; }
        public ProtectionPrepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalItemProtectionTarget target)
        {
            _write=write;
            var proposedAccount=write.ProposedAccount;var proposedAssets=write.ProposedAssets;
            var expectedAssets=LocalItemProtectionRules.Project(before,target);
            var expectedAccount=LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,expectedAssets);
            LocalAssetsRules.Validate(proposedAssets,proposedAccount);
            if(!LocalAssetsRules.SameAccountFacts(proposedAccount,expectedAccount)
                ||!LocalItemRules.SameAssets(proposedAssets,expectedAssets)||!proposedAssets.Current(expectedAccount))
                throw new InvalidDataException("Prepared item protection differs from the authorized native protection change");
            Success=new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Protected,proposedAccount,proposedAssets,Apply:true,ApplyAccount:true){ProtectionUnlocked=target.Unlock});
            _failure=new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.PersistenceFailure,account,before,Reason:"Commit"));
        }
        public CommandEffect? Commit()
        {try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
