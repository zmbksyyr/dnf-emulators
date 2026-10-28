using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

/// <summary>
/// Owns the typed PVF snapshot build.  The host creates this dependency only
/// through the preparation gate, so catalog constructors and their reads do not
/// run while the ordinary listener is coming up.
/// </summary>
internal sealed class LocalResourcePreparation(
    LocalPreparationOptions options,
    ILocalEntryStore localStore,
    LocalCharacterTemplates templates,
    LocalTownRoutes towns,
    LocalQuestCatalog quests,
    LocalArcadeCatalog arcade,
    LocalOculusCatalog oculus,
    LocalOculusRewardCatalog oculusRewards,
    LocalWisdomEquipmentCatalog? wisdomEquipment,
    ILocalDungeonCatalog dungeons,
    LocalFateCatalog fate,
    LocalFateExchangeCatalog fateExchange,
    LocalFateRewardBoxCatalog fateRewardBoxes,
    LocalDungeonExperienceCatalog? dungeonExperience,
    LocalDungeonDropCatalog? dungeonDrops,
    LocalAwakeningMaterialDropCatalog? awakeningMaterials,
    LocalOculusBossEquipmentCatalog? oculusEquipment,
    LocalDungeonCardRewardCatalog? cardRewards,
    LocalDungeonPaidCardRewardCatalog? paidCardRewards,
    LocalGhentPremiumCardRewardCatalog? challengePaidCardRewards,
    LocalSkillCatalog skills,
    LocalProgressionCatalog progression,
    LocalCommerceCatalog commerce,
    LocalPvfItemTemplates items,
    LocalPvfCharacterRenameCatalog characterRenames,
    LocalDisguiseCatalog disguises,
    LocalPvfContainerCouponCatalog containerCoupons,
    LocalPvfCargoStageGiftCatalog cargoStageGifts,
    LocalCashAvatarCatalog cashAvatars,
    LocalPvfRandomBoxCatalog randomBoxes,
    LocalPvfAncientHeroLuckyBoxCatalog ancientHeroLuckyBoxes,
    LocalEquipmentCraftCatalog equipmentCraft,
    LocalPlayerMailPolicy mailPolicy,
    LocalGhentSpecialRewardCatalog? ghentSpecial,
    ILogger<LocalResourcePreparation> log)
{
    private int _templateCount;
    private int _townCount;
    private int _questCount;
    /// <summary>
    /// Builds only the indexes needed to admit the account and render the
    /// character list.  Drops, shops, mail and combat resources intentionally
    /// stay out of this path; they are prepared by <see cref="PrepareAsync"/>
    /// after character selection or on the first request that needs them.
    /// </summary>
    public Task PrepareCoreAsync(CancellationToken cancellationToken)
    {
        long started=System.Diagnostics.Stopwatch.GetTimestamp();
        log.LogInformation("LocalResourceCorePreparationStarted Mode={Mode} Trigger={Trigger}",options.Mode,
            string.Equals(options.Mode,"full",StringComparison.OrdinalIgnoreCase)?"before-listener":"first-gameplay-request");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count=templates!.Prepare();
            int townCount=towns!.Prepare();
            _templateCount=count;_townCount=townCount;
            // Quest, arcade and Oculus catalogs are gameplay resources.  They
            // are intentionally prepared by PrepareAsync after character
            // selection; parsing them here would turn the roster warm-up back
            // into a full PVF scan and can block or crash the client before
            // the character list is rendered.
            log.LogInformation("LocalResourceCorePreparationFinished ElapsedMs={ElapsedMs} Templates={Templates} Towns={Towns} Quests=PENDING",
                System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,count,townCount);
            return Task.CompletedTask;
        }
        catch
        {
            log.LogInformation("LocalResourceCorePreparationFailed ElapsedMs={ElapsedMs}",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }

    public async Task PrepareAsync(CancellationToken cancellationToken)
    {
        long started=System.Diagnostics.Stopwatch.GetTimestamp();
        log.LogInformation("LocalResourceHeavyPreparationStarted Mode={Mode} Trigger={Trigger}",options.Mode,
            string.Equals(options.Mode,"full",StringComparison.OrdinalIgnoreCase)?"before-listener":"after-character-selection");
        try
        {
            int questCount=quests!.Prepare();
            _questCount=questCount;
            int arcadeCount=arcade?.Prepare()??0;
            log.LogInformation("LocalArcadeReady Definitions={Count} CombatSource=ClientDelegated Economy=RewardFree ClientUI=NOT_OBSERVED",arcadeCount);
            if(oculus is not null)
            {
                log.LogInformation("LocalOculusResourcesPrepared Modes={Modes} EntryFatigue=SemiRaidResource Lifecycle=PENDING ClientUI=NOT_OBSERVED",oculus.Prepare());
                if(oculusRewards is not null)
                    log.LogInformation("LocalOculusRewardResourcesPrepared Templates={Templates} Period=RAW Consumption=PENDING ClientUI=NOT_OBSERVED",oculusRewards.Prepare(oculus.Modes));
            }
            if(wisdomEquipment is not null)log.LogInformation("LocalWisdomEquipmentPrepared Templates={Templates} Policy={Policy} NativeTriggerRates=UNCONFIRMED ClientUI=NOT_OBSERVED",
                wisdomEquipment.Prepare(),LocalWisdomRules.Policy);
            int dungeonCount=dungeons is LocalDungeonCatalog preparedCatalog
                ?preparedCatalog.PreparedDefinitions().Length:dungeons!.Available(2,byte.MaxValue).Length;
            if(dungeons is LocalDungeonCatalog coverage)
                foreach(var issue in coverage.UnavailableMainlineMazes)
                    log.LogWarning("LocalMainlineMazeUnavailable Dungeon={Dungeon} Maze={Maze} Reason={Reason}",issue.Dungeon,issue.Maze,issue.Reason);
            int fateLayouts=fate?.Prepare()??0;
            int fateExchangeCount=fateExchange?.Prepare(fate?.Definition)??0;
            int fateRewardBoxCount=fateRewardBoxes?.Prepare(fateExchange?.Definition)??0;
            dungeonExperience?.Prepare();
            if(dungeonDrops is not null)
            {
                if(dungeons is not LocalDungeonCatalog preparedDungeons)
                    throw new InvalidOperationException("Ground rewards require the prepared native dungeon definitions");
                int pool=dungeonDrops.Prepare(preparedDungeons.PreparedDefinitions());
                log.LogInformation("LocalDungeonDropsReady Policy={Policy} Candidates={Candidates} Unsupported={Unsupported} IndependentRecords={IndependentRecords} IndependentSupported={IndependentSupported} FarmingBossTemplates={FarmingBossTemplates} PvfRewardDungeons={PvfRewardDungeons} PvfRewardGroups={PvfRewardGroups} PvfCompletionDungeons={PvfCompletionDungeons} PvfCompletionGroups={PvfCompletionGroups} IndependentCardEntries={IndependentCardEntries} Hash={Hash} DropParameters=PVFServerParameter WeightModel=sum-positive-pvf-weights;without-replacement CompletionSource=PVF-secretshop-dungeon-npc-and-difficulty-pools ClientUI=NOT_OBSERVED",
                    LocalDungeonDropCatalog.Policy,pool,dungeonDrops.UnsupportedCount,dungeonDrops.IndependentDropRecordCount,dungeonDrops.IndependentDropSupportedRecordCount,dungeonDrops.FarmingBossTemplateCount,dungeonDrops.PvfRewardDungeonCount,dungeonDrops.PvfRewardGroupCount,dungeonDrops.PvfCompletionDungeonCount,dungeonDrops.PvfCompletionGroupCount,dungeonDrops.IndependentCardEntryCount,dungeonDrops.Hash);
                if(awakeningMaterials is not null)
                {
                    awakeningMaterials.Prepare(preparedDungeons.PreparedDefinitions(),oculus?.Modes);
                    log.LogInformation("LocalAwakeningMaterialDropsReady Policy={Policy} Hash={Hash} Items={Items} Source=etc/worlddrop.etc+etc/independent_drop.etc ClientUI=NOT_OBSERVED",
                        LocalAwakeningMaterialDropRules.Policy,awakeningMaterials.Hash,awakeningMaterials.PreparedItemCount);
                }
                if(oculusEquipment is not null)
                    log.LogInformation("LocalOculusBossEquipmentReady Candidates={Candidates} Policy={Policy} EpicRate={EpicRate}/{Denominator} MythicRate={MythicRate}/{Denominator} Source=PVF-Wisdom-pools-with-explicit-fallback-rates ClientUI=NOT_OBSERVED",
                        oculusEquipment.Prepare(),LocalOculusBossEquipmentRules.Policy,LocalOculusBossEquipmentRules.ReferenceEpic,
                        LocalOculusBossEquipmentRules.Denominator,LocalOculusBossEquipmentRules.ReferenceMythic,LocalOculusBossEquipmentRules.Denominator);
                if(cardRewards is not null)
                    log.LogInformation("LocalFreeCardRewardsReady Levels={Levels} Candidates={Candidates} Unsupported={Unsupported} Policy={Policy} Hash={Hash} Source=itemdropinfo_clearreward.etc ClientUI=NOT_OBSERVED",
                        cardRewards.Prepare(),cardRewards.EquipmentCandidateCount,cardRewards.UnsupportedEquipmentCount,LocalDungeonCardRewardCatalog.Policy,cardRewards.Hash);
                if(paidCardRewards is not null)
                    log.LogInformation("LocalPaidCardRewardsReady Candidates={Candidates} Unsupported={Unsupported} Policy={Policy} Hash={Hash} Source=itemdropinfo_clearreward.etc ClientUI=NOT_OBSERVED",
                        paidCardRewards.Prepare(preparedDungeons.PreparedDefinitions()),paidCardRewards.PoolCount,LocalDungeonPaidCardRewardCatalog.Policy,paidCardRewards.Hash);
                if(challengePaidCardRewards is not null)
                    log.LogInformation("LocalChallengePaidCardRewardsReady Templates={Templates} Policy={Policy} Source=dungeonspecialreward.etc;section=dungeon premium card reward challenge;stageRows=1,2 ClientUI=NOT_OBSERVED",
                        challengePaidCardRewards.Prepare(preparedDungeons.PreparedDefinitions()),LocalGhentPremiumCardRewardCatalog.ChallengePolicyPrefix);
            }
            byte[] jobs=Enumerable.Range(0,16).Select(i=>(byte)i).Where(job=>templates.Get(job) is not null).ToArray();
            int skillCount=skills!.Prepare(jobs);progression!.Prepare(jobs);
            int commerceCount=commerce!.Prepare();
            items!.RegisterGiftTemplates(commerce.NpcPurchaseTemplates);
            log.LogInformation("LocalNpcPurchasesReady Templates={Templates} UnsupportedProducts={Unsupported} ClientUI=NOT_OBSERVED",
                commerce.NpcPurchaseTemplates.Length,commerce.ProductGaps.Length);
            foreach(var gap in commerce.ProductGaps)
                log.LogDebug("LocalNpcProductGap Npc={Npc} Shop={Shop} Item={Item} Path={Path} Reason={Reason}",gap.Npc,gap.Shop,gap.Item,gap.Path,gap.Reason);
            characterRenames?.Prepare();
            if(characterRenames is not null)items!.RegisterGiftTemplates(characterRenames.Templates);
            disguises?.Prepare();
            items!.RegisterGiftTemplates(commerce.BattlePassRewardTemplates);
            containerCoupons?.Prepare();
            if(containerCoupons is not null)items.RegisterGiftTemplates(containerCoupons.Templates);
            cargoStageGifts?.Prepare();
            if(cargoStageGifts?.Source is {} cargoStageSource)items.RegisterGiftTemplates([cargoStageSource]);
            cashAvatars?.Prepare();
            uint[] existingIds=localStore is SqliteStateStore sqlite?(await sqlite.ReadOwnedItemTemplateIdsAsync(cancellationToken)).ToArray():[];
            if(randomBoxes is not null)
            {
                randomBoxes.Prepare(new uint[]{490708133}.Concat(commerce.TemplateIds).Concat(existingIds));
                items!.RegisterGiftTemplates(randomBoxes.Templates);
            }
            if(ancientHeroLuckyBoxes is not null)
            {
                int luckyBoxCount=ancientHeroLuckyBoxes.Prepare(new uint[]{490708135}.Concat(commerce.TemplateIds).Concat(existingIds));
                items!.RegisterGiftTemplates(ancientHeroLuckyBoxes.Templates);
                foreach(var unavailable in ancientHeroLuckyBoxes.Unavailable)
                    log.LogWarning("LocalAncientHeroLuckyBoxUnavailable Template={Template} Reason={Reason}",unavailable.Key,unavailable.Value);
                log.LogInformation("LocalAncientHeroLuckyBoxReady Sources={Sources} Open=1829 Finish=1830 Gauge=1987 ClientUI=NOT_OBSERVED",luckyBoxCount);
            }
            int giftBoxes=commerce.PrepareGiftBoxes(quests.RewardTemplateIds.Concat(commerce.TemplateIds).Concat(existingIds).Concat(dungeons?.RubyResources?.TreasureIds??[]),items);
            cashAvatars?.PrepareGiftBoxes(quests.RewardTemplateIds.Concat(commerce.TemplateIds).Concat(existingIds));
            commerce.PrepareDyes((cashAvatars?.TemplateIds??[]).Concat(commerce.GiftTemplateIds).Concat(commerce.TemplateIds).Concat(existingIds),items);
            commerce.PrepareAvatarAbilityChanges((cashAvatars?.TemplateIds??[]).Concat(commerce.GiftTemplateIds).Concat(commerce.TemplateIds).Concat(existingIds),items);
            commerce.PreparePetHatches(existingIds);
            commerce.PetCare.Prepare();
            commerce.PetGrowth.Prepare();
            commerce.PreparePetRenames(existingIds);
            log.LogInformation("LocalGiftBoxesReady Boxes={Boxes} Templates={Templates} ClientUI=NOT_OBSERVED",giftBoxes,commerce.GiftTemplateIds.Count());
            int itemCount=items!.Prepare(quests.RewardTemplateIds.Concat(quests.MaterialTemplateIds).Concat(commerce.TemplateIds).Concat(existingIds).Concat(LocalDungeonCatalog.TournamentRewardTemplates)
                .Concat(dungeons?.RubyResources?.TreasureIds??[]));
            if(ghentSpecial is not null)
            {
                if(dungeons is not LocalDungeonCatalog nativeGhent)throw new InvalidOperationException("Ghent special rewards require prepared dungeon definitions");
                int specialItems=ghentSpecial.Prepare(nativeGhent.PreparedDefinitions());
                log.LogInformation("LocalGhentSpecialRewardsReady Templates={Templates} DailyLimit={Limit} Hash={Hash} ClientUI=NOT_OBSERVED",
                    specialItems,ghentSpecial.GhentDailyLimit,ghentSpecial.Hash);
                log.LogInformation("LocalMemoryLandSpecialRewardsReady DailyLimit={Limit} ClientUI=NOT_OBSERVED",
                    ghentSpecial.DailyLimit(LocalDungeonSpecialRewardRules.MemoryLand));
            }
            foreach(uint id in quests.RewardTemplateIds.Concat(quests.MaterialTemplateIds).Concat(existingIds).Distinct().Where(id=>items.Get(id) is not null))
                commerce.PreheatItem(id);
            itemCount=items.Prepare(commerce.TemplateIds);
            int lotteries=commerce.PrepareLottery(commerce.TemplateIds.Concat(commerce.GiftTemplateIds).Concat(existingIds),items);
            log.LogInformation("LocalLotteryReady Sources={Sources} Unavailable={Unavailable} ClientUI=NOT_OBSERVED",lotteries,commerce.LotteryUnavailable.Count);
            if(equipmentCraft is not null)
            {
                int craftEquipment=equipmentCraft.Prepare(items.PreparedTemplateIds.Concat(existingIds)
                    .Concat(LocalEquipmentCraftCatalog.TicketTemplateIds));
                itemCount=items.Prepare(equipmentCraft.TemplateIds);
                log.LogInformation("LocalEquipmentCraftReady Equipment={Equipment} Policy=Native100Standard Upgrade=80 Forge=430 EnchantBead=272 ClientUI=NOT_OBSERVED",craftEquipment);
            }
            // Gift, lottery and crafting acquisition can add items after the
            // merchant/old-inventory pass. Freeze sale values for those items too.
            foreach(uint id in items.PreparedTemplateIds)commerce.PreheatItem(id);
            // Keep the main-branch Oculus equipment catalog in the quality-box
            // preparation path.  This is a lazy equivalent of the old startup
            // call and must retain the #122 resource adapter argument.
            commerce.PrepareQualityBoxes(items.PreparedTemplateIds.Concat(existingIds),items,oculusEquipment);
            if(localStore is SqliteStateStore weaponStore)
            {weaponStore.BindWeaponTemplates(items);weaponStore.BindBattlePassDefinition(commerce.BattlePass);}
            int carryCount=mailPolicy?.Prepare(items.PreparedTemplateIds.Concat(existingIds))??0;
            log.LogInformation("LocalMailCarryPolicyReady Templates={Templates} PlayerMail=SameAccount BagCapacity=Persisted ClientUI=NOT_OBSERVED",carryCount);
            cancellationToken.ThrowIfCancellationRequested();
            foreach(var townResource in towns.ResourceProbes)
                log.LogInformation("LocalTownResourceReady {Path} {Bytes} {Sha256}",townResource.Path,townResource.Bytes,townResource.Sha256);
            log.LogInformation("LocalEntryReady Account=local Templates={Count} Tutorial=LocalDirectTown OtherGameplay=PENDING ClientUI=NOT_OBSERVED",_templateCount);
            foreach(var gap in towns.CatalogGaps)
                log.LogWarning("LocalTownRoutingGap Town={Town} Area={Area} Path={Path} Reason={Reason}",gap.Town,gap.Area,gap.Path,gap.Reason);
            log.LogInformation("LocalTownRoutesReady Towns={Towns} DeclaredAreas={Declared} PreparedAreas={Count} RouteDeclarations={Routes} Gaps={Gaps} SeriaWarp=QualifiedXuiMenu CollisionGeometry=PENDING",
                towns.TownCount,towns.DeclaredAreaCount,_townCount,towns.DeclaredRouteCount,towns.CatalogGaps.Length);
            log.LogInformation("LocalDungeonCatalogReady PreparedDefinitions={Count} Scope=OrdinaryRooms CombatSource={Source} ClientUI=NOT_OBSERVED",dungeonCount,dungeonExperience is null?"Disabled":"ClientDelegated");
            log.LogInformation("LocalGameplayCatalogReady Skills={Skills} Quests={Quests} Commerce={Commerce} Items={Items} ClientUI=NOT_OBSERVED",skillCount,_questCount,commerceCount,itemCount);
            if(commerce is not null)
            {
                log.LogInformation("LocalTownCommerceReady Towns={Towns} Areas={Areas} Merchants={Merchants} Shops={Shops} SharedShopPlacements={SharedShopPlacements}",commerce.TownCount,commerce.AreaCount,commerce.MerchantCount,commerce.ShopCount,commerce.SharedShopPlacementCount);
                foreach(var gap in commerce.SceneGaps)log.LogWarning("LocalCommerceSceneGap Town={Town} Area={Area} Path={Path} Reason={Reason}",gap.Town,gap.Area,gap.Path,gap.Reason);
                foreach(var gap in commerce.MerchantGaps)log.LogWarning("LocalCommerceMerchantGap Npc={Npc} Shop={Shop} Path={Path} Reason={Reason}",gap.Npc,gap.Shop,gap.Path,gap.Reason);
            }
            log.LogInformation("LocalFateReady Layouts={Layouts} Enabled={Enabled} ClientUI=NOT_OBSERVED",fateLayouts,fate?.Definition is not null);
            log.LogInformation("LocalFateExchangeReady Enabled={Enabled} Products={Products} ClientUI=NOT_OBSERVED",fateExchangeCount!=0,fateExchange?.Definition?.Offers.Count??0);
            log.LogInformation("LocalFateRewardBoxesReady Enabled={Enabled} Products={Products} ClientUI=NOT_OBSERVED",fateRewardBoxCount!=0,fateRewardBoxes?.Definition?.Boxes.Count??0);
        }
        finally
        {
            log.LogInformation("LocalResourceHeavyPreparationFinished ElapsedMs={ElapsedMs}",System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}
