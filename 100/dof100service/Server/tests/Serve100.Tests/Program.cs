using System.Diagnostics;
using System.Text.Json;

namespace Serve100.Tests;

internal static class Program
{
    internal static string Root = "";
    internal static string Fixtures => Path.Combine(AppContext.BaseDirectory,"Fixtures");
    internal static string ExternalFixtures = "";
    internal static string Work = "";
    internal static BuildReport Build = null!;
    public static async Task<int> Main(string[] args)
    {
        try
        {
            var options=TestOptions.Parse(args);string suite=options.Suite;bool evidenceSeen=options.EvidenceRoot!=null;
            if(evidenceSeen)ExternalFixtures=Path.GetFullPath(options.EvidenceRoot!);
            if(evidenceSeen && !Directory.Exists(ExternalFixtures))throw new DirectoryNotFoundException("Explicit external evidence directory is missing: "+ExternalFixtures);
            Root=Path.GetFullPath(options.Root);
            var lifecycle=LifecycleTests.Cases();var bats=BatTests.Cases();var configuration=ConfigurationTests.Cases();
            if(suite is "basic" or "portable")
            {
                lifecycle=lifecycle.Where(x=>x.Item1!="PVF actual pinned reader, bounded read and dispose");
                bats=bats.Where(x=>x.Item1 is not "START BAT in spaced directory: actual Generic Host and graceful stop"
                    and not "START BAT explicit counter test mode: separate database and actual reply"
                    and not "START BAT shared boundary test mode: atomic module state and graceful stop"
                    and not "START STOP BAT local PVF override and environment stop path release ports");
            }
            if(suite=="portable")
            {
                bats=[];
                configuration=configuration.Where(x=>x.Item1=="Effective configuration shares server local environment priority and runtime path checks");
            }
            var sqliteBoundary=OperatingSystem.IsWindows() && suite!="portable" ? SqlitePathBoundaryTests.Cases() : [];
            var tests=Group(nameof(NpcPurchaseTests),NpcPurchaseTests.Cases()).Concat(suite=="full"?Group(nameof(NpcPurchaseTests),NpcPurchaseTests.FullCases()):[]).Concat(Group(nameof(SeriaExchangeTests),SeriaExchangeTests.Cases())).Concat(suite=="full"?Group(nameof(SeriaExchangeTests),SeriaExchangeTests.FullCases()):[]).Concat(Group(nameof(BuildIdentity),BuildIdentity.Cases())).Concat(Group(nameof(GoldExpansionTests),GoldExpansionTests.Cases())).Concat(Group(nameof(ArchitectureTests),ArchitectureTests.Cases())).Concat(Group(nameof(ProtocolTests),ProtocolTests.Cases())).Concat(Group(nameof(NativePaddedRequestTests),NativePaddedRequestTests.Cases())).Concat(Group(nameof(LifecycleTests),lifecycle)).Concat(Group(nameof(TcpTests),TcpTests.Cases())).Concat(Group(nameof(CounterTests),CounterTests.Cases())).Concat(Group(nameof(LocalEntryTests),LocalEntryTests.Cases()))
                .Concat(Group(nameof(PartyWorldTests),PartyWorldTests.Cases()))
                .Concat(Group(nameof(TutorialTests),TutorialTests.Cases()))
                .Concat(suite=="full"?Group(nameof(TutorialTests),TutorialTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(DplQuestTicketTests),DplQuestTicketTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(LocalEntryTests),LocalEntryTests.FullCases()):[])
                .Concat(Group(nameof(LocalChannelTests),LocalChannelTests.Cases()))
                .Concat(Group(nameof(LocalCrystalContractPacketTests),LocalCrystalContractPacketTests.Cases()))
                .Concat(Group(nameof(LocalCrystalContractTests),LocalCrystalContractTests.Cases()))
                .Concat(Group(nameof(LocalCrystalContractHostTests),LocalCrystalContractHostTests.Cases()))
                .Concat(Group(nameof(LocalPremiumTests),LocalPremiumTests.Cases()))
                .Concat(Group(nameof(LocalCharacterSlotTests),LocalCharacterSlotTests.Cases()))
                .Concat(Group(nameof(LocalSkillMasterTests),LocalSkillMasterTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LocalSkillMasterTests),LocalSkillMasterTests.FullCases()):[])
                .Concat(Group(nameof(LocalCrystalPremiumTests),LocalCrystalPremiumTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LocalCrystalPremiumTests),LocalCrystalPremiumTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(LocalPremiumTests),LocalPremiumTests.FullCases()):[])
                .Concat(Group(nameof(FastJarServiceTests),FastJarServiceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(FastJarServiceTests),FastJarServiceTests.FullCases()):[])
                .Concat(Group(nameof(AutomaticRepairTests),AutomaticRepairTests.Cases()))
                .Concat(suite=="full"?Group(nameof(AutomaticRepairTests),AutomaticRepairTests.FullCases()):[])
                .Concat(Group(nameof(SevenBuffServiceTests),SevenBuffServiceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(SevenBuffServiceTests),SevenBuffServiceTests.FullCases()):[])
                .Concat(Group(nameof(HpMpRecoveryTests),HpMpRecoveryTests.Cases()))
                .Concat(suite=="full"?Group(nameof(HpMpRecoveryTests),HpMpRecoveryTests.FullCases()):[])
                .Concat(Group(nameof(ContainerCouponTests),ContainerCouponTests.Cases()))
                .Concat(Group(nameof(CargoStageGiftTests),CargoStageGiftTests.Cases()))
                .Concat(suite=="full"?Group(nameof(ContainerCouponTests),ContainerCouponTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(CargoStageGiftTests),CargoStageGiftTests.FullCases()):[])
                .Concat(Group(nameof(LocalLotteryTests),LocalLotteryTests.Cases()))
                .Concat(Group(nameof(LocalLotteryProtocolTests),LocalLotteryProtocolTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LocalLotteryTests),LocalLotteryTests.FullCases()):[])
                .Concat(Group(nameof(LocalQualityBoxTests),LocalQualityBoxTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LocalQualityBoxTests),LocalQualityBoxTests.FullCases()):[])
                .Concat(Group(nameof(AvatarAbilityChangeTests),AvatarAbilityChangeTests.Cases()))
                .Concat(suite=="full"?Group(nameof(AvatarAbilityChangeTests),AvatarAbilityChangeTests.FullCases()):[])
                .Concat(Group(nameof(EquipmentDurabilityTests),EquipmentDurabilityTests.Cases()))
                .Concat(Group(nameof(PotionTests),PotionTests.Cases()))
                .Concat(Group(nameof(NativePercentPotionTests),NativePercentPotionTests.Cases()))
                .Concat(suite=="full"?Group(nameof(NativePercentPotionTests),NativePercentPotionTests.FullCases()):[])
                .Concat(Group(nameof(DisguiseTests),DisguiseTests.Cases()))
                .Concat(suite=="full"?Group(nameof(DisguiseTests),DisguiseTests.FullCases()):[])
                .Concat(Group(nameof(BuiltInPotionTests),BuiltInPotionTests.Cases()))
                .Concat(Group(nameof(StatusRecoveryPotionTests),StatusRecoveryPotionTests.Cases()))
                .Concat(suite=="full"?Group(nameof(StatusRecoveryPotionTests),StatusRecoveryPotionTests.FullCases()):[])
                .Concat(Group(nameof(NativeStatPotionTests),NativeStatPotionTests.Cases()))
                .Concat(Group(nameof(NativeApcPotionTests),NativeApcPotionTests.Cases()))
                .Concat(suite=="full"?Group(nameof(NativeApcPotionTests),NativeApcPotionTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(NativeStatPotionTests),NativeStatPotionTests.FullCases()):[])
                .Concat(Group(nameof(CashOrdinaryPurchaseTests),CashOrdinaryPurchaseTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashOrdinaryPurchaseTests),CashOrdinaryPurchaseTests.FullCases()):[])
                .Concat(Group(nameof(CashActionSourceTests),CashActionSourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashActionSourceTests),CashActionSourceTests.FullCases()):[])
                .Concat(Group(nameof(CashCommunityMaterialTests),CashCommunityMaterialTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashCommunityMaterialTests),CashCommunityMaterialTests.FullCases()):[])
                .Concat(Group(nameof(CashMonthlyPurchaseTests),CashMonthlyPurchaseTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashMonthlyPurchaseTests),CashMonthlyPurchaseTests.FullCases()):[])
                .Concat(Group(nameof(CashMonthlyPurchaseIntegrationTests),CashMonthlyPurchaseIntegrationTests.Cases()))
                .Concat(Group(nameof(CashWeeklyCalendarMigrationTests),CashWeeklyCalendarMigrationTests.Cases()))
                .Concat(Group(nameof(CashPetSourceTests),CashPetSourceTests.Cases()))
                .Concat(Group(nameof(CashPetCapsulePurchaseTests),CashPetCapsulePurchaseTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashPetCapsulePurchaseTests),CashPetCapsulePurchaseTests.FullCases()):[])
                .Concat(Group(nameof(CashAvatarSourceTests),CashAvatarSourceTests.Cases()))
                .Concat(Group(nameof(CashCouponResourceTests),CashCouponResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashCouponResourceTests),CashCouponResourceTests.FullCases()):[])
                .Concat(Group(nameof(CashCouponPurchaseTests),CashCouponPurchaseTests.Cases()))
                .Concat(Group(nameof(CashGoldPurchaseTests),CashGoldPurchaseTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashGoldPurchaseTests),CashGoldPurchaseTests.FullCases()):[])
                .Concat(Group(nameof(CashFreeWeeklyPurchaseTests),CashFreeWeeklyPurchaseTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashFreeWeeklyPurchaseTests),CashFreeWeeklyPurchaseTests.FullCases()):[])
                .Concat(Group(nameof(CashOwlPurchaseTests),CashOwlPurchaseTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashOwlPurchaseTests),CashOwlPurchaseTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(CashPetSourceTests),CashPetSourceTests.FullCases()):[])
                .Concat(Group(nameof(CashCargoTests),CashCargoTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashCargoTests),CashCargoTests.FullCases()):[])
                .Concat(Group(nameof(CashAccountCargoTests),CashAccountCargoTests.Cases()))
                .Concat(Group(nameof(AccountCargoGoldTests),AccountCargoGoldTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashAccountCargoTests),CashAccountCargoTests.FullCases()):[])
                .Concat(Group(nameof(PersonalCargoMigrationTests),PersonalCargoMigrationTests.Cases()))
                .Concat(Group(nameof(CashAvatarCapacityTests),CashAvatarCapacityTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashAvatarCapacityTests),CashAvatarCapacityTests.FullCases()):[])
                .Concat(Group(nameof(AvatarCapacityMigrationTests),AvatarCapacityMigrationTests.Cases()))
                .Concat(Group(nameof(PetBagTests),PetBagTests.Cases()))
                .Concat(Group(nameof(PetHatchTests),PetHatchTests.Cases()))
                .Concat(Group(nameof(LocalCharacterRenameTests),LocalCharacterRenameTests.Cases()))
                .Concat(Group(nameof(LocalCharacterOrderTests),LocalCharacterOrderTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LocalCharacterRenameTests),LocalCharacterRenameTests.FullCases()):[])
                .Concat(Group(nameof(PetCareTests),PetCareTests.Cases()))
                .Concat(Group(nameof(PetGrowthTests),PetGrowthTests.Cases()))
                .Concat(suite=="full"?Group(nameof(PetCareTests),PetCareTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(PetGrowthTests),PetGrowthTests.FullCases()):[])
                .Concat(Group(nameof(PetRenameTests),PetRenameTests.Cases()))
                .Concat(Group(nameof(MileageBagProtocolTests),MileageBagProtocolTests.Cases()))
                .Concat(Group(nameof(GmMainQuestTests),GmMainQuestTests.Cases()))
                .Concat(Group(nameof(SupportGuideTests),SupportGuideTests.Cases()))
                .Concat(Group(nameof(SupportGiftResourceTests),SupportGiftResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(SupportGiftResourceTests),SupportGiftResourceTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(PetRenameTests),PetRenameTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(PetHatchTests),PetHatchTests.FullCases()):[])
                .Concat(Group(nameof(PetSupplyWireTests),PetSupplyWireTests.Cases()))
                .Concat(Group(nameof(PetConsumableTests),PetConsumableTests.Cases()))
                .Concat(Group(nameof(CashNameTagTests),CashNameTagTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashNameTagTests),CashNameTagTests.FullCases()):[])
                .Concat(Group(nameof(CashNameTagIntegrationTests),CashNameTagIntegrationTests.Cases()))
                .Concat(Group(nameof(AvatarDyeTests),AvatarDyeTests.Cases()))
                .Concat(Group(nameof(AvatarCloneMoveTests),AvatarCloneMoveTests.Cases()))
                .Concat(suite=="full"?Group(nameof(AvatarCloneMoveTests),AvatarCloneMoveTests.FullCases()):[])
                .Concat(Group(nameof(NativeInventorySocialProbeTests),NativeInventorySocialProbeTests.Cases()))
                .Concat(Group(nameof(LocalGuildLifecycleTests),LocalGuildLifecycleTests.Cases()))
                .Concat(Group(nameof(AvatarDrillTests),AvatarDrillTests.Cases()))
                .Concat(Group(nameof(AvatarDisassemblyTests),AvatarDisassemblyTests.Cases()))
                .Concat(Group(nameof(AvatarEmblemTests),AvatarEmblemTests.Cases())).Concat(Group(nameof(EmblemCompoundTests),EmblemCompoundTests.Cases())).Concat(suite=="full"?Group(nameof(EmblemCompoundTests),EmblemCompoundTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(AvatarDisassemblyTests),AvatarDisassemblyTests.FullCases()):[])
                .Concat(Group(nameof(AuraSkinTests),AuraSkinTests.Cases()))
                .Concat(Group(nameof(WeaponSkinTests),WeaponSkinTests.Cases()))
                .Concat(suite=="full"?Group(nameof(WeaponSkinTests),WeaponSkinTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(AuraSkinTests),AuraSkinTests.FullCases()):[])
                .Concat(Group(nameof(AvatarConversionTests),AvatarConversionTests.Cases()))
                .Concat(suite=="full"?Group(nameof(AvatarConversionTests),AvatarConversionTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(AvatarDrillTests),AvatarDrillTests.FullCases()):[])
                .Concat(Group(nameof(AvatarCompoundTests),AvatarCompoundTests.Cases()))
                .Concat(Group(nameof(AbsoluteAvatarTests),AbsoluteAvatarTests.Cases()))
                .Concat(Group(nameof(UniqueAvatarTests),UniqueAvatarTests.Cases()))
                .Concat(Group(nameof(OffhandWeaponTests),OffhandWeaponTests.Cases()))
                .Concat(Group(nameof(UniqueAvatarActionTests),UniqueAvatarActionTests.Cases()))
                .Concat(suite=="full"?Group(nameof(UniqueAvatarActionTests),UniqueAvatarActionTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(UniqueAvatarTests),UniqueAvatarTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(AbsoluteAvatarTests),AbsoluteAvatarTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(AvatarCompoundTests),AvatarCompoundTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(AvatarDyeTests),AvatarDyeTests.FullCases()):[])
                .Concat(Group(nameof(CashAvatarTradeTests),CashAvatarTradeTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashAvatarTradeTests),CashAvatarTradeTests.FullCases()):[])
                .Concat(Group(nameof(CashAvatarPeriodTests),CashAvatarPeriodTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashAvatarPeriodTests),CashAvatarPeriodTests.FullCases()):[])
                .Concat(Group(nameof(FatigueItemTests),FatigueItemTests.Cases()))
                .Concat(suite=="full"?Group(nameof(FatigueItemTests),FatigueItemTests.FullCases()):[])
                .Concat(Group(nameof(FatigueItemProtocolTests),FatigueItemProtocolTests.Cases()))
                .Concat(Group(nameof(CashFatiguePurchaseTests),CashFatiguePurchaseTests.Cases()))
                .Concat(suite=="full"?Group(nameof(CashFatiguePurchaseTests),CashFatiguePurchaseTests.FullCases()):[])
                .Concat(Group(nameof(CashFatigueProtocolTests),CashFatigueProtocolTests.Cases()))
                .Concat(suite=="full"?Group(nameof(BuiltInPotionTests),BuiltInPotionTests.FullCases()):[])
                .Concat(Group(nameof(ExperienceItemTests),ExperienceItemTests.Cases()))
                .Concat(Group(nameof(ExperienceBookTests),ExperienceBookTests.Cases()))
                .Concat(suite=="full"?Group(nameof(ExperienceBookTests),ExperienceBookTests.FullCases()):[])
                .Concat(Group(nameof(BuffRegistrationTests),BuffRegistrationTests.Cases()))
                .Concat(Group(nameof(LevelTicketTests),LevelTicketTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LevelTicketTests),LevelTicketTests.FullCases()):[])
                .Concat(Group(nameof(ExperienceItemProtocolTests),ExperienceItemProtocolTests.Cases()))
                .Concat(Group(nameof(ExperienceItemResourceTests),ExperienceItemResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(ExperienceItemResourceTests),ExperienceItemResourceTests.FullCases()):[])
                .Concat(Group(nameof(EquipmentRepairTests),EquipmentRepairTests.Cases()))
                .Concat(Group(nameof(EquipmentCraftTests),EquipmentCraftTests.Cases()))
                .Concat(Group(nameof(EquipmentCraftPacketTests),EquipmentCraftPacketTests.Cases()))
                .Concat(Group(nameof(EquipmentCraftResourceTests),EquipmentCraftResourceTests.Cases()))
                .Concat(Group(nameof(EquipmentEnchantResourceTests),EquipmentEnchantResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(EquipmentCraftResourceTests),EquipmentCraftResourceTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(EquipmentEnchantResourceTests),EquipmentEnchantResourceTests.FullCases()):[])
                .Concat(Group(nameof(InventoryDiscardTests),InventoryDiscardTests.Cases()))
                .Concat(Group(nameof(SkillMaterialConsumptionTests),SkillMaterialConsumptionTests.Cases()))
                .Concat(Group(nameof(LocalSkillStyleStateTests),LocalSkillStyleStateTests.Cases()))
                .Concat(Group(nameof(LocalSkillStylePurchaseTests),LocalSkillStylePurchaseTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LocalSkillStylePurchaseTests),LocalSkillStylePurchaseTests.FullCases()):[])
                .Concat(Group(nameof(LocalSkillStyleIntegrationTests),LocalSkillStyleIntegrationTests.Cases()))
                .Concat(Group(nameof(LocalRandomBoxTests),LocalRandomBoxTests.Cases()))
                .Concat(Group(nameof(LocalRandomBoxProtocolTests),LocalRandomBoxProtocolTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LocalRandomBoxTests),LocalRandomBoxTests.FullCases()):[])
                .Concat(Group(nameof(LocalAncientHeroLuckyBoxProtocolTests),LocalAncientHeroLuckyBoxProtocolTests.Cases()))
                .Concat(Group(nameof(LocalAncientHeroLuckyBoxTests),LocalAncientHeroLuckyBoxTests.Cases()))
                .Concat(Group(nameof(LocalAncientHeroLuckyBoxHostTests),LocalAncientHeroLuckyBoxHostTests.Cases()))
                .Concat(Group(nameof(LocalAncientHeroLuckyBoxStorageTests),LocalAncientHeroLuckyBoxStorageTests.Cases()))
                .Concat(Group(nameof(LocalAncientHeroLuckyBoxResourceTests),LocalAncientHeroLuckyBoxResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LocalAncientHeroLuckyBoxResourceTests),LocalAncientHeroLuckyBoxResourceTests.FullCases()):[])
                .Concat(Group(nameof(BattlePassTests),BattlePassTests.Cases()))
                .Concat(Group(nameof(BattlePassMissionTests),BattlePassMissionTests.Cases()))
                .Concat(Group(nameof(BattlePassGameplayEventTests),BattlePassGameplayEventTests.Cases()))
                .Concat(Group(nameof(BattlePassMissionStorageTests),BattlePassMissionStorageTests.Cases()))
                .Concat(Group(nameof(BattlePassMissionProtocolTests),BattlePassMissionProtocolTests.Cases()))
                .Concat(Group(nameof(BattlePassSocialTests),BattlePassSocialTests.Cases()))
                .Concat(Group(nameof(BattlePassCombatProofTests),BattlePassCombatProofTests.Cases()))
                .Concat(suite=="full"?Group(nameof(BattlePassTests),BattlePassTests.FullCases()):[])
                .Concat(Group(nameof(ItemQuickSlotsTests),ItemQuickSlotsTests.Cases()))
                .Concat(Group(nameof(ItemQuickSlotMigrationTests),ItemQuickSlotMigrationTests.Cases()))
                .Concat(Group(nameof(ZeroDurabilityMigrationTests),ZeroDurabilityMigrationTests.Cases()))
                .Concat(suite=="full"?Group(nameof(ItemQuickSlotsTests),ItemQuickSlotsTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(InventoryDiscardTests),InventoryDiscardTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(EquipmentRepairTests),EquipmentRepairTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(PotionTests),PotionTests.FullCases()):[])
                .Concat(Group(nameof(Level100ProgressionTests),Level100ProgressionTests.Cases()))
                .Concat(Group(nameof(Level100ProtocolTests),Level100ProtocolTests.Cases()))
                .Concat(Group(nameof(Level100ResourceTests),Level100ResourceTests.Cases()))
                .Concat(Group(nameof(Level100CapsuleTests),Level100CapsuleTests.Cases()))
                .Concat(Group(nameof(Level100CapsuleResourceTests),Level100CapsuleResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(Level100CapsuleResourceTests),Level100CapsuleResourceTests.FullCases()):[])
                .Concat(Group(nameof(SeriaDplPurchaseTests),SeriaDplPurchaseTests.Cases()))
                .Concat(Group(nameof(SeriaCommerceImportTests),SeriaCommerceImportTests.Cases()))
                .Concat(Group(nameof(Level100CapsuleProtocolTests),Level100CapsuleProtocolTests.Cases()))
                .Concat(Group(nameof(MagicSealResourceTests),MagicSealResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(MagicSealResourceTests),MagicSealResourceTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(DisassemblyMaterialTests),DisassemblyMaterialTests.FullCases()):[])
                .Concat(Group(nameof(MagicSealProtocolTests),MagicSealProtocolTests.Cases()))
                .Concat(Group(nameof(Level100RewardBoundaryTests),Level100RewardBoundaryTests.Cases()))
                .Concat(Group(nameof(QuestAdvancementTests),QuestAdvancementTests.Cases()))
                .Concat(Group(nameof(ThirdAwakeningFlowTests),ThirdAwakeningFlowTests.Cases()))
                .Concat(suite=="full"?Group(nameof(ThirdAwakeningFlowTests),ThirdAwakeningFlowTests.FullCases()):[])
                .Concat(Group(nameof(QuestTicketResourceTests),QuestTicketResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(QuestTicketResourceTests),QuestTicketResourceTests.FullCases()):[])
                .Concat(Group(nameof(QuestTicketProtocolTests),QuestTicketProtocolTests.Cases()))
                .Concat(Group(nameof(QuestTicketRuleTests),QuestTicketRuleTests.Cases()))
                .Concat(Group(nameof(QuestTicketTransactionTests),QuestTicketTransactionTests.Cases()))
                .Concat(Group(nameof(DungeonAdvancementTests),DungeonAdvancementTests.Cases()))
                .Concat(Group(nameof(TournamentProtocolTests),TournamentProtocolTests.Cases()))
                .Concat(Group(nameof(TournamentResourceTests),TournamentResourceTests.Cases()))
                .Concat(Group(nameof(TournamentGameplayTests),TournamentGameplayTests.Cases()))
                .Concat(Group(nameof(ScriptTerminalTests),ScriptTerminalTests.Cases()))
                .Concat(Group(nameof(ScriptTerminalTransactionTests),ScriptTerminalTransactionTests.Cases()))
                .Concat(Group(nameof(FrostGateTests),FrostGateTests.Cases())).Concat(suite=="full"?Group(nameof(FrostGateTests),FrostGateTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(LocalDungeonSettlementTests),LocalDungeonSettlementTests.CinematicFullCases()):[])
                .Concat(suite=="full"?Group(nameof(LocalDungeonSettlementTests),LocalDungeonSettlementTests.ExperienceFullCases()):[])
                .Concat(Group(nameof(AwakeningMaterialResourceTests),AwakeningMaterialResourceTests.Cases()))
                .Concat(Group(nameof(PvfStartupIntegrityTests),PvfStartupIntegrityTests.Cases()))
                .Concat(Group(nameof(MonthlyGiftSourceTests),MonthlyGiftSourceTests.Cases()))
                .Concat(Group(nameof(GiftSourceMetadataTests),GiftSourceMetadataTests.Cases()))
                .Concat(Group(nameof(GiftOrdinaryAcquisitionTests),GiftOrdinaryAcquisitionTests.Cases()))
                .Concat(Group(nameof(CommerceIntegrationTests),CommerceIntegrationTests.GiftRestrictionCases()))
                .Concat(suite=="full"?Group(nameof(GiftOrdinaryAcquisitionTests),GiftOrdinaryAcquisitionTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(GiftSourceMetadataTests),GiftSourceMetadataTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(MonthlyGiftSourceTests),MonthlyGiftSourceTests.FullCases()):[])
                .Concat(Group(nameof(InputPreflightTests),InputPreflightTests.Cases())).Concat(OperatingSystem.IsWindows() && suite!="portable"?Group(nameof(InputPreflightTests),InputPreflightTests.WindowsCases()):[])
                .Concat(Group(nameof(ClientSourcePackageTests),ClientSourcePackageTests.Cases())).Concat(OperatingSystem.IsWindows() && suite!="portable"?Group(nameof(ClientSourcePackageTests),ClientSourcePackageTests.WindowsCases()):[])
                .Concat(Group(nameof(TownTransitionTests),TownTransitionTests.Cases())).Concat(Group(nameof(TownProtocolTests),TownProtocolTests.Cases())).Concat(Group(nameof(LocalTownResourceTests),LocalTownResourceTests.Cases()))
                .Concat(Group(nameof(GranForestTests),GranForestTests.Cases())).Concat(Group(nameof(DungeonCombatTests),DungeonCombatTests.Cases())).Concat(Group(nameof(LocalDungeonSettlementTests),LocalDungeonSettlementTests.Cases())).Concat(Group(nameof(LocalDungeonSelectionReturnTests),LocalDungeonSelectionReturnTests.Cases())).Concat(Group(nameof(GameplayFullFlowTests),GameplayFullFlowTests.Cases())).Concat(Group(nameof(LocalWeaponTests),LocalWeaponTests.Cases())).Concat(suite=="full"?Group(nameof(GranForestTests),GranForestTests.FullCases()):[])
                .Concat(Group(nameof(DungeonDropProtocolTests),DungeonDropProtocolTests.Cases())).Concat(Group(nameof(DungeonDropTests),DungeonDropTests.Cases())).Concat(Group(nameof(DungeonDropResourceTests),DungeonDropResourceTests.Cases())).Concat(Group(nameof(DungeonDropIntegrationTests),DungeonDropIntegrationTests.Cases()))
                .Concat(Group(nameof(MonsterTemplateDropTests),MonsterTemplateDropTests.Cases())).Concat(suite=="full"?Group(nameof(MonsterTemplateDropTests),MonsterTemplateDropTests.FullCases()):[])
                .Concat(Group(nameof(LocalAreaMonsterCardGroupingTests),LocalAreaMonsterCardGroupingTests.Cases()))
                .Concat(Group(nameof(DungeonLuckTests),DungeonLuckTests.Cases()))
                .Concat(Group(nameof(IndependentDropTests),IndependentDropTests.Cases()))
                .Concat(Group(nameof(IndependentCardDropTests),IndependentCardDropTests.Cases()))
                .Concat(Group(nameof(MedalDropTests),MedalDropTests.Cases()))
                .Concat(Group(nameof(NativeClearRewardResourceTests),NativeClearRewardResourceTests.Cases()))
                .Concat(Group(nameof(NativeDungeonSpecialRewardResourceTests),NativeDungeonSpecialRewardResourceTests.Cases()))
                .Concat(Group(nameof(NativeSecondaryDropSourceTests),NativeSecondaryDropSourceTests.Cases()))
                .Concat(Group(nameof(MonsterSourceAcquisitionTests),MonsterSourceAcquisitionTests.Cases()))
                .Concat(Group(nameof(LocalDungeonCompletionRewardTests),LocalDungeonCompletionRewardTests.Cases()))
                .Concat(Group(nameof(FarmingBossDropTests),FarmingBossDropTests.Cases()))
                .Concat(Group(nameof(QuestDungeonCompletionTests),QuestDungeonCompletionTests.Cases()))
                .Concat(suite=="full"?Group(nameof(QuestDungeonCompletionTests),QuestDungeonCompletionTests.FullCases()):[])
                .Concat(Group(nameof(LocalDungeonCardRewardCatalogTests),LocalDungeonCardRewardCatalogTests.Cases()))
                .Concat(Group(nameof(DuelTrainingPersistenceTests),DuelTrainingPersistenceTests.Cases()))
                .Concat(Group(nameof(DuelTrainingSkillsTests),DuelTrainingSkillsTests.Cases()))
                .Concat(Group(nameof(DuelTrainingArcadeTests),DuelTrainingArcadeTests.Cases()))
                .Concat(Group(nameof(ArcadeResourceTests),ArcadeResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(ArcadeResourceTests),ArcadeResourceTests.FullCases()):[])
                .Concat(Group(nameof(LocalDungeonPaidCardRewardCatalogTests),LocalDungeonPaidCardRewardCatalogTests.Cases()))
                .Concat(Group(nameof(LocalDungeonPaidCardProtocolTests),LocalDungeonPaidCardProtocolTests.Cases()))
                .Concat(Group(nameof(QuestCallbackReplayTests),QuestCallbackReplayTests.Cases()))
                .Concat(Group(nameof(QuestCinematicTests),QuestCinematicTests.Cases()))
                .Concat(Group(nameof(MainlineCinematicTests),MainlineCinematicTests.Cases()))
                .Concat(suite=="full"?Group(nameof(MainlineCinematicTests),MainlineCinematicTests.FullCases()):[])
                .Concat(Group(nameof(QuestNpcRangeResourceTests),QuestNpcRangeResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(QuestNpcRangeResourceTests),QuestNpcRangeResourceTests.FullCases()):[])
                .Concat(Group(nameof(SkyQuestDungeonResourceTests),SkyQuestDungeonResourceTests.Cases()))
                .Concat(Group(nameof(MainlineDungeonResourceTests),MainlineDungeonResourceTests.Cases()))
                .Concat(Group(nameof(MainlineQuestResourceTests),MainlineQuestResourceTests.Cases()))
                .Concat(Group(nameof(MainlineApcTests),MainlineApcTests.Cases()))
                .Concat(Group(nameof(MainlineNpcRangeTests),MainlineNpcRangeTests.Cases()))
                .Concat(Group(nameof(MainlineChildNpcRangeTests),MainlineChildNpcRangeTests.Cases()))
                .Concat(Group(nameof(MainlineCommunicatorTests),MainlineCommunicatorTests.Cases()))
                .Concat(Group(nameof(LocalVideoCommunicationTests),LocalVideoCommunicationTests.Cases()))
                .Concat(Group(nameof(MainlineHuntSelectorTests),MainlineHuntSelectorTests.Cases()))
                .Concat(Group(nameof(MainlineQuestDropTests),MainlineQuestDropTests.Cases()))
                .Concat(suite=="full"?Group(nameof(MainlineQuestDropTests),MainlineQuestDropTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(LocalGameplayRulesTests),LocalGameplayRulesTests.QuestMaterialFullCases()):[])
                .Concat(Group(nameof(MainlineQuestionTests),MainlineQuestionTests.Cases()))
                .Concat(suite=="full"?Group(nameof(MainlineDungeonResourceTests),MainlineDungeonResourceTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(MainlineCommunicatorTests),MainlineCommunicatorTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(SkyQuestDungeonResourceTests),SkyQuestDungeonResourceTests.FullCases()):[])
                .Concat(Group(nameof(DungeonCompanionProtocolTests),DungeonCompanionProtocolTests.Cases()))
                .Concat(Group(nameof(SharedMaterialStorageTests),SharedMaterialStorageTests.Cases()))
                .Concat(Group(nameof(SharedMaterialRulesTests),SharedMaterialRulesTests.Cases()))
                .Concat(Group(nameof(SharedMaterialSourcesTests),SharedMaterialSourcesTests.Cases()))
                .Concat(Group(nameof(EmblemResourceTests),EmblemResourceTests.Cases()))
                .Concat(Group(nameof(EmblemPurchaseTests),EmblemPurchaseTests.Cases()))
                .Concat(Group(nameof(WestCoastSaleTests),WestCoastSaleTests.Cases()))
                .Concat(Group(nameof(TownCommerceTests),TownCommerceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(TownCommerceTests),TownCommerceTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(WestCoastSaleTests),WestCoastSaleTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(EmblemResourceTests),EmblemResourceTests.FullCases()):[])
                .Concat(Group(nameof(SharedMaterialResourceTests),SharedMaterialResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(SharedMaterialResourceTests),SharedMaterialResourceTests.FullCases()):[])
                .Concat(Group(nameof(DungeonPassiveCombatTests),DungeonPassiveCombatTests.Cases()))
                .Concat(Group(nameof(PlayerMailTests),PlayerMailTests.Cases())).Concat(Group(nameof(MailboxManagementTests),MailboxManagementTests.Cases())).Concat(Group(nameof(AssetCarryingTests),AssetCarryingTests.Cases()))
                .Concat(Group(nameof(InventoryExpansionTests),InventoryExpansionTests.Cases())).Concat(Group(nameof(RewardCarryingTests),RewardCarryingTests.Cases()))
                .Concat(Group(nameof(ReleaseDatabaseSeedTests),ReleaseDatabaseSeedTests.Cases()))
                .Concat(Group(nameof(DatabaseMigrationTests),DatabaseMigrationTests.Cases())).Concat(Group(nameof(AssetsTests),AssetsTests.Cases())).Concat(Group(nameof(EquipmentAssetsTests),EquipmentAssetsTests.Cases())).Concat(Group(nameof(GameplayAssetsTests),GameplayAssetsTests.Cases())).Concat(Group(nameof(CommerceTests),CommerceTests.Cases())).Concat(Group(nameof(CashDisguiseResourceTests),CashDisguiseResourceTests.Cases())).Concat(Group(nameof(CashMaterialResourceTests),CashMaterialResourceTests.Cases())).Concat(Group(nameof(CommerceIntegrationTests),CommerceIntegrationTests.Cases())).Concat(Group(nameof(DungeonCommerceTests),DungeonCommerceTests.Cases())).Concat(Group(nameof(LocalGameplayRulesTests),LocalGameplayRulesTests.Cases())).Concat(Group(nameof(SpecialAssetsTests),SpecialAssetsTests.Cases())).Concat(Group(nameof(SpecialAssetsIntegrationTests),SpecialAssetsIntegrationTests.Cases())).Concat(Group(nameof(RevivalMigrationTests),RevivalMigrationTests.Cases())).Concat(Group(nameof(ResourceCacheTests),ResourceCacheTests.Cases()))
                .Concat(Group(nameof(PvfPreparationCacheTests),PvfPreparationCacheTests.Cases()))
            .Concat(Group(nameof(PvfTextDiskCacheTests),PvfTextDiskCacheTests.Cases()))
            .Concat(Group(nameof(QuestPreparationCacheTests),QuestPreparationCacheTests.Cases()))
                .Concat(Group(nameof(CommercePreparationCacheTests),CommercePreparationCacheTests.Cases())).Concat(Group(nameof(SharedBoundaryTests),SharedBoundaryTests.Cases())).Concat(Group(nameof(LongTaskTests),LongTaskTests.Cases())).Concat(Group(nameof(PublicationTests),PublicationTests.Cases()))
                .Concat(Group(nameof(ConnectionQuotaTests),ConnectionQuotaTests.Cases())).Concat(Group(nameof(CommitDiagnosticTests),CommitDiagnosticTests.Cases())).Concat(Group(nameof(DiagnosticsTests),DiagnosticsTests.Cases())).Concat(Group(nameof(ServerLoggingTests),ServerLoggingTests.Cases())).Concat(Group(nameof(DiagnosticHostFailureTests),DiagnosticHostFailureTests.Cases())).Concat(OperatingSystem.IsWindows() && suite!="portable"?Group(nameof(DiagnosticLifecycleTests),DiagnosticLifecycleTests.Cases()):[]).Concat(Group(nameof(ConfigurationTests),configuration)).Concat(Group(nameof(BatTests),bats)).Concat(Group(nameof(SqlitePathBoundaryTests),sqliteBoundary))
                .Concat(Group(nameof(BoundedLogRetentionTests),BoundedLogRetentionTests.Cases())).Concat(Group(nameof(BoundedConsoleTests),BoundedConsoleTests.Cases()))
                .Concat(Group(nameof(ResourceProfileTests),ResourceProfileTests.Cases())).Concat(suite=="full"?Group(nameof(LocalEntryHostTests),LocalEntryHostTests.Cases()):[]).Concat(suite=="full"?Group(nameof(LocalTownResourceTests),LocalTownResourceTests.FullCases()):[])
                .Concat(Group(nameof(CommonInventoryTests),CommonInventoryTests.Cases())).Concat(Group(nameof(FateBoxProtocolTests),FateBoxProtocolTests.Cases()))
                .Concat(Group(nameof(FateBoxTests),FateBoxTests.Cases())).Concat(Group(nameof(FateExchangeGameTests),FateExchangeGameTests.Cases()))
                .Concat(Group(nameof(FateExchangeProtocolTests),FateExchangeProtocolTests.Cases())).Concat(Group(nameof(FateExchangeResourceTests),FateExchangeResourceTests.Cases()))
                .Concat(Group(nameof(FateExchangeStorageTests),FateExchangeStorageTests.Cases())).Concat(Group(nameof(FateExchangeTcpTests),FateExchangeTcpTests.Cases()))
                .Concat(Group(nameof(FateHostTests),FateHostTests.Cases())).Concat(Group(nameof(FateIntroductionTests),FateIntroductionTests.Cases()))
                .Concat(Group(nameof(FateProtocolTests),FateProtocolTests.Cases())).Concat(Group(nameof(FateResourceTests),FateResourceTests.Cases()))
                .Concat(Group(nameof(FateRewardBoxGameTests),FateRewardBoxGameTests.Cases())).Concat(Group(nameof(FateRewardBoxResourceTests),FateRewardBoxResourceTests.Cases()))
                .Concat(Group(nameof(FateRewardBoxTcpTests),FateRewardBoxTcpTests.Cases())).Concat(Group(nameof(FateRulesTests),FateRulesTests.Cases()))
                .Concat(Group(nameof(FateStorageTests),FateStorageTests.Cases())).Concat(Group(nameof(FateStoryCloseTests),FateStoryCloseTests.Cases()))
                .Concat(Group(nameof(WeaponQualificationTests),WeaponQualificationTests.Cases()))
                .Concat(evidenceSeen?Group(nameof(EvidenceTests),EvidenceTests.Cases()):[]).Concat(evidenceSeen?Group(nameof(InputPreflightTests),InputPreflightTests.FullCases()):[]).Concat(Group(nameof(TestSelectionTests),TestSelectionTests.Cases())).ToArray();
            tests=tests.Concat(Group(nameof(LocalGmSpecialTests),LocalGmSpecialTests.Cases())).Concat(Group(nameof(LocalGmGameTests),LocalGmGameTests.Cases())).Concat(Group(nameof(LocalGmWireTests),LocalGmWireTests.Cases()))
                .Concat(Group(nameof(LocalTeleportTests),LocalTeleportTests.Cases()))
                .Concat(Group(nameof(GmItemCatalogTests),GmItemCatalogTests.Cases()))
                .Concat(Group(nameof(GmWebServiceTests),GmWebServiceTests.Cases()))
                .Concat(Group(nameof(GmWebCargoTests),GmWebCargoTests.Cases()))
                .Concat(Group(nameof(LocalGmWebOfflineTests),LocalGmWebOfflineTests.Cases()))
                .Concat(Group(nameof(LocalWeiyangTests),LocalWeiyangTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LocalWeiyangTests),LocalWeiyangTests.FullCases()):[])
                .Concat(Group(nameof(LocalGmHostTests),LocalGmHostTests.Cases()))
                .Concat(suite=="full"?Group(nameof(LocalGmHostTests),LocalGmHostTests.FullCases()):[]).ToArray();
            tests=tests.Concat(suite=="full"?Group(nameof(CommerceIntegrationTests),CommerceIntegrationTests.FullAvatarCases()):[]).ToArray();
            tests=tests.Concat(suite=="full"?Group(nameof(CommerceIntegrationTests),CommerceIntegrationTests.FullCashProductCases()):[]).ToArray();
            tests=tests.Concat(suite=="full"?Group(nameof(CommerceIntegrationTests),CommerceIntegrationTests.FullAuraGiftCases()):[]).ToArray();
            tests=tests.Concat(suite=="full"?Group(nameof(Level100ResourceTests),Level100ResourceTests.FullCases()):[]).ToArray();
            tests=tests.Concat(Group(nameof(OculusProtocolTests),OculusProtocolTests.Cases()))
                .Concat(Group(nameof(MercenaryTests),MercenaryTests.Cases()))
                .Concat(suite=="full"?Group(nameof(MercenaryTests),MercenaryTests.FullCases()):[])
                .Concat(Group(nameof(AdventureStoreTests),AdventureStoreTests.Cases()))
                .Concat(Group(nameof(AdventurePacketTests),AdventurePacketTests.Cases()))
                .Concat(Group(nameof(RaidPacketTests),RaidPacketTests.Cases()))
                .Concat(Group(nameof(OculusChannelTests),OculusChannelTests.Cases()))
                .Concat(Group(nameof(OculusPartyTests),OculusPartyTests.Cases()))
                .Concat(Group(nameof(OculusEntryTests),OculusEntryTests.Cases()))
                .Concat(Group(nameof(OculusLayoutTests),OculusLayoutTests.Cases()))
                .Concat(Group(nameof(OculusBossDropTests),OculusBossDropTests.Cases()))
                .Concat(Group(nameof(OculusBossEquipmentTests),OculusBossEquipmentTests.Cases()))
                .Concat(Group(nameof(WisdomTests),WisdomTests.Cases()))
                .Concat(suite=="full"?Group(nameof(WisdomTests),WisdomTests.FullCases()):[])
                .Concat(Group(nameof(StormLaneTests),StormLaneTests.Cases()))
                .Concat(Group(nameof(RubyCurseTests),RubyCurseTests.Cases()))
                .Concat(Group(nameof(AbaddonTests),AbaddonTests.Cases()))
                .Concat(suite=="full"?Group(nameof(AbaddonTests),AbaddonTests.FullCases()):[])
                .Concat(Group(nameof(ValleyTowerTests),ValleyTowerTests.Cases()))
                .Concat(suite=="full"?Group(nameof(ValleyTowerTests),ValleyTowerTests.FullCases()):[])
                .Concat(Group(nameof(SpiritHeavenTests),SpiritHeavenTests.Cases()))
                .Concat(suite=="full"?Group(nameof(SpiritHeavenTests),SpiritHeavenTests.FullCases()):[])
                .Concat(Group(nameof(GriefTests),GriefTests.Cases()))
                .Concat(suite=="full"?Group(nameof(GriefTests),GriefTests.FullCases()):[])
                .Concat(Group(nameof(GraveTests),GraveTests.Cases()))
                .Concat(suite=="full"?Group(nameof(GraveTests),GraveTests.FullCases()):[])
                .Concat(Group(nameof(RubyExtensionTests),RubyExtensionTests.Cases()))
                .Concat(suite=="full"?Group(nameof(RubyExtensionTests),RubyExtensionTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(RubyCurseTests),RubyCurseTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(StormLaneTests),StormLaneTests.FullCases()):[])
                .Concat(suite=="full"?Group(nameof(OculusBossEquipmentTests),OculusBossEquipmentTests.FullCases()):[])
                .Concat(Group(nameof(OculusGuideBindingTests),OculusGuideBindingTests.Cases()))
                .Concat(Group(nameof(OculusEntryLedgerTests),OculusEntryLedgerTests.Cases()))
                .Concat(Group(nameof(OculusRitualTests),OculusRitualTests.Cases()))
                .Concat(Group(nameof(OculusRitualTcpTests),OculusRitualTcpTests.Cases()))
                .Concat(Group(nameof(OculusSceneRulesTests),OculusSceneRulesTests.Cases()))
                .Concat(Group(nameof(OculusRetreatTests),OculusRetreatTests.Cases()))
                .Concat(Group(nameof(WiseDnfLifeTests),WiseDnfLifeTests.Cases()))
                .Concat(suite=="full"?Group(nameof(WiseDnfLifeTests),WiseDnfLifeTests.FullCases()):[])
                .Concat(Group(nameof(BurningFatigueTests),BurningFatigueTests.Cases()))
                .Concat(Group(nameof(PeriodConnectionTests),PeriodConnectionTests.Cases()))
                .Concat(Group(nameof(MiningTests),MiningTests.Cases()))
                .Concat(suite=="full"?Group(nameof(MiningTests),MiningTests.FullCases()):[])
                .Concat(Group(nameof(FissureWatcherTests),FissureWatcherTests.Cases()))
                .Concat(Group(nameof(DailyAttendanceTests),DailyAttendanceTests.Cases()))
                .Concat(Group(nameof(OculusCoinTests),OculusCoinTests.Cases()))
                .Concat(Group(nameof(OculusCommerceTests),OculusCommerceTests.Cases()))
                .Concat(Group(nameof(OculusRepairTests),OculusRepairTests.Cases()))
                .Concat(Group(nameof(OculusCommerceResourceTests),OculusCommerceResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(OculusCommerceResourceTests),OculusCommerceResourceTests.FullCases()):[])
                .Concat(Group(nameof(OculusSettlementTests),OculusSettlementTests.Cases()))
                .Concat(Group(nameof(OculusRewardResourceTests),OculusRewardResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(OculusRewardResourceTests),OculusRewardResourceTests.FullCases()):[])
                .Concat(Group(nameof(OculusResourceTests),OculusResourceTests.Cases()))
                .Concat(suite=="full"?Group(nameof(OculusResourceTests),OculusResourceTests.FullCases()):[]).ToArray();
            var selected=TestSelection.Select(tests,options);
            if(options.List)
            {
                Console.WriteLine("Groups: smoke, "+string.Join(", ",TestSelection.Aliases.Keys));
                foreach(var test in selected)Console.WriteLine(test.Id+(test.Smoke?" [smoke]":""));
                Console.WriteLine($"Available {tests.Length}; selected {selected.Count}; suite {suite}; LIST ONLY");
                return 0;
            }
            Work=Path.Combine(Root,"artifacts","test-runs",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Work);
            Build=BuildIdentity.Capture();
            var results=new List<object>();int failed=0;
            foreach(var test in selected)
            {
                var watch=Stopwatch.StartNew();string? error=null;
                // The actual-PVF entry group includes two isolated cold Host starts, each with its own
                // readiness deadline and process-tree cleanup. Allow both passes to finish within one case.
                int timeoutSeconds=test.Group==nameof(LocalEntryHostTests)?420:120;
                try { await test.Run().WaitAsync(TimeSpan.FromSeconds(timeoutSeconds)); }
                catch(Exception ex) { failed++;error=ex.ToString(); }
                results.Add(new {test.Id,test.Group,test.Name,Passed=error==null,Milliseconds=watch.ElapsedMilliseconds,Error=error});
                Console.WriteLine($"{(error==null?"PASS":"FAIL")} {test.Name} ({watch.ElapsedMilliseconds} ms)");
                if(error!=null) Console.Error.WriteLine(error);
            }
            string output=Path.Combine(Root,"artifacts/test-results/latest.json");Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            string report=JsonSerializer.Serialize(new {Time=DateTimeOffset.UtcNow,Suite=suite,Build,ExternalEvidence=evidenceSeen?new {Root=ExternalFixtures,Mode="OriginalReadonly"}:null,
                ProtocolSamples="Independent synthetic public schema vectors; original replay only with explicit external evidence",
                Selection=new {Mode=options.DefaultSmoke?"smoke":options.IsFiltered?"filtered":"suite",AvailableTotal=tests.Length,SelectedTotal=selected.Count,
                    Groups=options.Groups,Cases=options.Cases,FailedReport=options.FailedReport},Total=selected.Count,Passed=selected.Count-failed,Failed=failed,
                Assertions=Check.Assertions,WorkDirectory=Work,ClientUI="NOT_OBSERVED",Results=results},new JsonSerializerOptions {WriteIndented=true});
            await File.WriteAllTextAsync(output,report);
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(output)!,"latest-"+suite+(options.IsFiltered?"-selected":"")+".json"),report);
            await File.WriteAllTextAsync(Path.Combine(Work,"test-report.json"),report); // Keep failures and build identities after later runs replace latest.
            Console.WriteLine($"Tests {selected.Count-failed}/{selected.Count} of {tests.Length} available; assertions {Check.Assertions}; report {output}");
            return failed==0?0:1;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex);return 2; }
    }

    private static IEnumerable<TestCase> Group(string group,IEnumerable<(string,Func<Task>)> cases)
    {
        foreach(var (name,run) in cases)
            yield return new TestCase(group,name,run,group is nameof(ArchitectureTests) or nameof(ProtocolTests) or nameof(TestSelectionTests)
                ||group==nameof(BuildIdentity)&&name=="Compiled source identity and five assembly hashes are recorded"
                ||group==nameof(TcpTests)&&name is "Real TCP split/coalesced requests and no fake gameplay ACK"
                    or "Real TCP bounded send path using independent synthetic reply"
                    or "Real TCP normal stop joins tasks and releases both ports"
                    or "Startup bind failure releases earlier listener");
    }
}
internal static class Check
{
    public static int Assertions;
    public static void True(bool condition,string message="Assertion failed") {Interlocked.Increment(ref Assertions);if(!condition)throw new InvalidOperationException(message);}
    public static void Equal<T>(T expected,T actual) => True(EqualityComparer<T>.Default.Equals(expected,actual),$"Expected {expected}, got {actual}");
    public static void Bytes(byte[] expected,byte[] actual)=>True(expected.AsSpan().SequenceEqual(actual),"Byte mismatch");
    public static void Throws<T>(Action action) where T:Exception
    { try {action();} catch(T) {Interlocked.Increment(ref Assertions);return;}throw new InvalidOperationException("Expected "+typeof(T).Name); }
    public static async Task ThrowsAsync<T>(Func<Task> action) where T:Exception
    { try {await action();} catch(T) {Interlocked.Increment(ref Assertions);return;}throw new InvalidOperationException("Expected "+typeof(T).Name); }
    public static async Task Eventually(Func<bool> condition,string message="Condition timed out")
    {var watch=Stopwatch.StartNew();while(!condition()){if(watch.Elapsed>TimeSpan.FromSeconds(10))throw new TimeoutException(message);await Task.Delay(10);}True(true);}
}
