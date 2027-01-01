using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalAssetsStore,ILocalGmWebValueStore,ILocalWeaponSkinStore
{
    public async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> ReadWebTargetAsync(
        LocalGmWebTarget target,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token,readOnly:true);using var transaction=db.BeginTransaction(deferred:true);
            var source=await ReadLocalSnapshot(db,transaction,token);
            var account=target.Project(source);
            if(target.Live is {} live&&!LocalAssetsRules.SameAccountFacts(source with
                {EmptyRosterProbe=live.EmptyRosterProbe,LastSceneTransition=live.LastSceneTransition},live))
                throw new LocalEntryLeaseException();
            var assets=await ReadAssets(db,transaction,account,token);
            LocalAssetsRules.Validate(assets,account);
            token.ThrowIfCancellationRequested();transaction.CommitWrite();return (account,assets);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("WebTargetQuery",ex);}
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareWebTargetAsync(LocalGmWebTarget? target,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        =>PrepareGameplayChangeCore(account,assets,character,next,null,token,webTarget:target);

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWebItemsAsync(LocalGmWebTarget? target,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalCharacter character,LocalAssetsSnapshot next,LocalGmItemCommand operation,CancellationToken token)
        =>PrepareGameplayChangeCore(account,assets,character,next,null,token,webTarget:target,webItems:operation);

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWebCargoAsync(LocalGmWebTarget? target,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalAssetsSnapshot next,LocalGmCargoCommand operation,CancellationToken token)
        =>PrepareGameplayChangeCore(account,assets,account.Selected!,next,null,token,webTarget:target,webCargo:operation);

    public async Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token,readOnly:true);using var transaction=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,transaction,token);FenceAssets(current,expected);
            var assets=await ReadAssets(db,transaction,current,token);LocalAssetsRules.Validate(assets,current);
            token.ThrowIfCancellationRequested();transaction.CommitWrite();return assets;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AssetsQuery",ex);}
    }
    private static void FenceAssets(LocalAccountSnapshot current,LocalAccountSnapshot expected)
    {
        Fence(current,expected);
        if(current.Selected is not {} selected || expected.Selected is not {} previous
            || selected.Revision!=previous.Revision || selected.Weapon!=previous.Weapon
            || current.AssetRevision!=expected.AssetRevision || current.Cera!=expected.Cera)
            throw new LocalEntryLeaseException();
    }
    private async Task<LocalAssetsSnapshot> ReadAssets(SqliteConnection db,SqliteTransaction transaction,
        LocalAccountSnapshot account,CancellationToken token)
        =>(await ReadAssetsAndReceipts(db,transaction,account,token)).Assets;
    private async Task<(LocalAssetsSnapshot Assets,ReceiptHead Receipts)> ReadAssetsAndReceipts(SqliteConnection db,SqliteTransaction transaction,
        LocalAccountSnapshot account,CancellationToken token,ReceiptAppend? staged=null)
    {
        var weapons=ImmutableArray.CreateBuilder<LocalWeaponAsset>();var items=ImmutableArray.CreateBuilder<LocalItemAsset>();
        using(var command=db.StoreCommand())
        {
            command.Transaction=transaction;
            command.CommandText="""
                SELECT instance_id,template_id,quality_seed,durability,maximum_durability,minimum_level,usable_jobs,resource_hash,
                    location,slot,raw119,attributes_json,detail,weapon_qualification_json FROM local_weapon_assets
                WHERE account=$account AND (character_id=$id OR location=12) ORDER BY location,slot;
                """;
            BindAccount(command);
            command.Parameters.AddWithValue("$id",account.Selected!.Id);
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                var weapon=new LocalEquippedWeapon(Guid.ParseExact(reader.GetString(0),"N"),checked((uint)reader.GetInt64(1)),
                    checked((uint)reader.GetInt64(2)),checked((ushort)reader.GetInt32(3)),checked((ushort)reader.GetInt32(4)),
                    checked((byte)reader.GetInt32(5)),checked((ushort)reader.GetInt32(6)),reader.GetString(7))
                    {Qualification=WeaponQualification(checked((uint)reader.GetInt64(1)),reader.GetString(7),reader.GetString(13),
                        checked((ushort)reader.GetInt32(4)),checked((byte)reader.GetInt32(5)),checked((ushort)reader.GetInt32(6)),reader.GetString(11))};
                string attributesJson=reader.GetString(11);
                var attributes=attributesJson=="null"?null:SavedItemJson.Attributes(attributesJson);
                weapons.Add(new(weapon,checked((byte)reader.GetInt32(8)),checked((ushort)reader.GetInt32(9)),
                    ImmutableArray.CreateRange((byte[])reader.GetValue(10)),attributes,ImmutableArray.CreateRange((byte[])reader.GetValue(12)))
                    {FrozenTemplate=ReadFrozenWeaponTemplate(attributesJson)});
            }
        }
        using(var command=db.StoreCommand())
        {
            command.Transaction=transaction;command.CommandText="""
                SELECT instance_id,template_json,count,location,slot,attributes_json,raw119,detail FROM local_item_assets
                WHERE account=$account AND (character_id=$id OR location IN (12,44,45))
                UNION ALL
                SELECT instance_id,template_json,count,0,slot,attributes_json,raw119,detail FROM local_shared_material_assets
                WHERE account=$account ORDER BY location,slot;
                """;
            BindAccount(command);
            command.Parameters.AddWithValue("$id",account.Selected!.Id);using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))items.Add(new(Guid.ParseExact(reader.GetString(0),"N"),
                SavedItemJson.Template(reader,1)??throw new InvalidDataException("Saved item template is absent"),
                checked((uint)reader.GetInt64(2)),checked((byte)reader.GetInt32(3)),checked((ushort)reader.GetInt32(4)),
                SavedItemJson.Attributes(reader,5)??throw new InvalidDataException("Saved item attributes are absent"),
                ReadItemBytes(reader,6),ReadItemBytes(reader,7)));
        }
        var selected=account.Selected!;
        if(db is NativeStorageSql.PlayersConnection)
            ReadNativeProtection(db,transaction,selected.Id,weapons,items);
        var cashPurchases=ImmutableDictionary.CreateBuilder<uint,LocalCashPurchaseCount>();
        using(var history=db.StoreCommand())
        {
            history.Transaction=transaction;history.CommandText="SELECT restriction_id,period_start,count FROM local_cash_purchases WHERE account=$account ORDER BY period_start";
            BindAccount(history);
            using var historyReader=await history.ExecuteReaderAsync(token);
            while(await historyReader.ReadAsync(token))cashPurchases[checked((uint)historyReader.GetInt64(0))]=new(historyReader.GetInt64(1),checked((uint)historyReader.GetInt64(2)));
        }
        using var wallet=db.StoreCommand();wallet.Transaction=transaction;
        wallet.CommandText="""
            SELECT c.gold,c.coin,c.personal_capacity_100,a.cargo_capacity,c.bag_expansion,
                a.oculus_guide_bindings_json,a.treasure_gauge,a.unique_avatar_gauge,a.mileage,h.version,h.stamp
            FROM local_entry_characters c JOIN local_entry_accounts a ON a.account=c.account
            JOIN local_receipt_heads h ON h.character_id=c.id WHERE c.id=$id AND c.account=$account
            """;
        BindAccount(wallet);
        wallet.Parameters.AddWithValue("$id",selected.Id);using var values=await wallet.ExecuteReaderAsync(token);
        if(!await values.ReadAsync(token))throw new LocalEntryLeaseException();
        var head=new ReceiptHead(values.GetInt64(9),new Guid((byte[])values.GetValue(10)));
        if(staged is not null)head.CheckAppend(staged.Before,staged.Count);
        return(BindCarrySnapshot(account,new(account.OwnerGuid,account.Epoch,selected.Id,selected.Revision,weapons.ToImmutable())
        {
            Items=items.ToImmutable(),Gold=values.GetInt64(0),Coin=values.GetInt64(1),PersonalCargoCapacity=checked((ushort)values.GetInt32(2)),
            Receipts=staged?.Values??ReadReceipts(db,transaction,selected.Id,head,token),
            AccountCargoCapacity=checked((ushort)values.GetInt32(3)),Cera=account.Cera,EventCera=account.EventCera,AccountCargoGold=account.AccountCargoGold,AccountRevision=account.AssetRevision,
            BagExpansion=checked((ushort)values.GetInt32(4)),CashPurchases=cashPurchases.ToImmutable(),Exchange=account.Exchange,Premium=account.Premium,
            OculusGuideBindings=JsonSerializer.Deserialize<ImmutableArray<LocalOculusGuideBinding>>(values.GetString(5)),
            UniqueAvatarGauge=values.GetInt32(7),TreasureGauge=checked((uint)values.GetInt64(6)),Mileage=values.GetInt64(8)
        }),head);
    }
    private static ImmutableArray<byte> ReadItemBytes(SqliteDataReader reader,int ordinal)
    {
        var statement=reader.Handle!;
        return SQLitePCL.raw.sqlite3_column_type(statement,ordinal)==SQLitePCL.raw.SQLITE_BLOB
            ?ImmutableArray.Create(SQLitePCL.raw.sqlite3_column_blob(statement,ordinal))
            :ImmutableArray.CreateRange((byte[])reader.GetValue(ordinal));
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
    {
        if(next.AccountCargoGold!=before.AccountCargoGold||next.Gold!=before.Gold||next.Coin!=before.Coin||next.Cera!=before.Cera||next.Mileage!=before.Mileage||next.EventCera!=before.EventCera||next.Receipts!=before.Receipts||!LocalItemRules.SameCashPurchases(before,next)
            ||!LocalOculusGuideBindingRules.Same(before,next))
            throw new InvalidDataException("Inventory move cannot change a wallet or receipt");
        if(next.PersonalCargoCapacity!=before.PersonalCargoCapacity || next.AccountCargoCapacity!=before.AccountCargoCapacity || next.BagExpansion!=before.BagExpansion
            || !LocalItemRules.SameQuantities(before,next))throw new InvalidDataException("Inventory move must conserve every frozen asset quantity and container capacity");
        return PrepareGameplayChangeAsync(expected,before,expected.Selected! with {Weapon=next.Equipped},next,token);
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareItemProtectionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalItemProtectionTarget target,CancellationToken token)
    {
        if(_playersRoot is null)throw new NotSupportedException("Native item protection requires players.sqlite3");
        return PrepareGameplayChangeCore(expected,before,expected.Selected!,before,null,token,itemProtection:target);
    }
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAncientHeroLuckyBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAncientHeroLuckyBoxPlan plan,ILocalTownRoutes towns,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,luckyBox:plan,luckyBoxTowns:towns);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePetCareAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetCarePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petCare:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePetGrowthAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalPetGrowthPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petGrowth:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePetRenameAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetRenamePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,rename:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetQuestAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetQuestPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petQuest:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePetChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetChangePlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,petChange:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePetHatchAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetHatchPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,before,null,token,hatch:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAutomaticRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAutomaticRepairPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,automaticRepair:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareHpMpRecoveryAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalHpMpRecoveryPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,hpMpRecovery:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSevenBuffAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalSevenBuffPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,sevenBuff:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareStaminaAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalStaminaPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,stamina:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDyeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarDyePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,dye:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMaterialConsumeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalSkillMaterialConsumePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,LocalTitleQuestRules.SkillCost(expected.Selected!,plan.Request),plan.Assets,null,token,skillMaterial:plan,skillMaterialTemplates:templates);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,nextCharacter,next,null,token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonGoldAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,dungeonGold:true);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonTransitionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
    {
        var previous=expected.Selected!;
        var progress=character.Gameplay.Progression;
        var charged=previous.Gameplay.Progression with
            {Fatigue=progress.Fatigue,FatigueDay=progress.FatigueDay,LuckPoints=progress.LuckPoints};
        bool fatigueOnly=ReferenceEquals(before,next)&&character==previous with {Gameplay=previous.Gameplay with {Progression=charged}};
        return PrepareGameplayChangeCore(expected,before,character,next,null,token,dungeonFatigue:fatigueOnly);
    }
    public ValueTask<IPreparedLocalAssetsWrite> PreparePartyKillAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalDungeonState run,LocalDungeonRoom room,ushort actor,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,partyKill:(run,room,actor));
    public ValueTask<IPreparedLocalAssetsWrite> PrepareSirocoReturnAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalDungeonState run,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,nextCharacter,before,null,token,sirocoReturn:run);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareContractGrantAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalContractGrantProof proof,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,nextCharacter,next,null,token,contractGrant:proof);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGiftChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalContractGrantProof? contracts,LocalTalismanChange? talismans,
        ImmutableArray<LocalWeiyangCompass> compasses,CancellationToken token)
    {
        if(_playersRoot is null||talismans is null&&compasses.IsDefaultOrEmpty||talismans is {Remove.IsEmpty:false}
            ||!compasses.IsDefaultOrEmpty&&(compasses.Length>100||compasses.Any(c=>!c.Usable)
                ||compasses.Select(c=>c.Identity).Distinct().Count()!=compasses.Length))
            throw new InvalidDataException("Invalid dedicated gift rewards");
        return PrepareGameplayChangeCore(expected,before,nextCharacter,next,null,token,contractGrant:contracts,
            talismanChange:talismans,compassImport:compasses);
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarPresetAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarPresetPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,avatarPreset:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCloneMoveAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarCloneMovePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,before,null,token,cloneMove:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareNpcPurchaseAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalNpcPurchaseProof proof,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(account,before,character,next,null,token,npcPurchase:proof,npcCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSeriaExchangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalSeriaExchangeProof proof,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(account,before,account.Selected!,next,null,token,seriaPurchase:proof,seriaCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareFreeCashPurchaseAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalCashFreePurchaseProof proof,
        ILocalCommerceCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,next,null,token,freePurchase:proof,freeCatalog:catalog,freeTemplates:templates);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalAccountCargoGoldCommand command,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,accountCargoGold:command,accountCargoCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,bool open,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,accountCargoOpen:open,accountCargoCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentRepairAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,repairCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,craftCatalog:catalog,craftTemplates:templates);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareExpertEnchantAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,Guid target,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,next,null,token,expertEnchanted:target);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareExpertDisassemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalExpertDisassembly disassembly,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,next,null,token,expertDisassembly:disassembly);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalSelectionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCrystalSelectionPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,crystalSelection:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareContainerCouponAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalContainerCouponPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,containerCoupon:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareCargoStageGiftAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCargoStageGiftPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,cargoStageGift:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareQualityBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalQualityBoxPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,qualityBox:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAutumnTitleUpgradeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAutumnTitleUpgradePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,
            autumnTitle:plan,autumnTemplates:templates);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentAssemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalEquipmentAssemblyProof proof,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,drawingRecipe:proof);
    private static LocalItemAsset VerifyAutumnTitle(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAutumnTitleUpgradePlan plan,ILocalItemTemplates templates)
    {
        LocalEquipmentCraftRules.RequireTown(account);
        var original=before.Items.SingleOrDefault(i=>i.Location==0&&i.Slot==plan.Title.Slot)
            ??throw new InvalidDataException("Title upgrade source is absent");
        var expected=LocalAutumnTitleUpgrade.Plan(account,before,plan.CubeSlot,original.Slot,templates);
        if(original.InstanceId!=plan.Title.InstanceId || expected.CubeSlot!=plan.CubeSlot || expected.Remaining!=plan.Remaining
            || !LocalItemRules.Same(expected.Title,plan.Title) || !LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            || expected.Assets.Owner!=plan.Assets.Owner || expected.Assets.Epoch!=plan.Assets.Epoch
            || expected.Assets.CharacterId!=plan.Assets.CharacterId || expected.Assets.Revision!=plan.Assets.Revision
            || expected.Assets.LastMove!=plan.Assets.LastMove)
            throw new InvalidDataException("Title upgrade differs from its verified item and payment");
        return original;
    }
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarAbilityChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarAbilityChangePlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,avatarAbility:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSkillStyleCartAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalSkillStylePurchase purchase,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,ILocalSkillCatalog skills,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,next,null,token,skillStyle:purchase,premiumCatalog:catalog,
            freeTemplates:templates,premiumAvatars:avatars,skillCatalog:skills);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentDurabilityAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEquipmentDurabilityPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,durability:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarCompoundPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,compound:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAbsoluteAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAbsoluteAvatarPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,absoluteCompound:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareUniqueAvatarAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalUniqueAvatarPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,uniqueAvatar:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDrillAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarDrillPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,drill:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarEmblemAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEmblemPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,emblem:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentEmblemAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEquipmentEmblemPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,equipmentEmblem:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentSocketAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalEquipmentSocketPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,equipmentSocket:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarConversionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAvatarConversionPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,conversion:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePetArtifactSaleAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,ImmutableArray<Guid> artifacts,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,next,null,token,soldArtifacts:artifacts);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentDisassemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEquipmentDisassemblyPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,LocalTitleItemEvents.Disassembled(expected.Selected??throw new LocalEntryLeaseException(),before,plan),plan.Assets,null,token,disassembly:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareEmblemCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEmblemCompoundPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,emblemCompound:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDisassemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarDisassemblyPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,avatarDisassembly:plan);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAuraSkinAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAuraSkinPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,auraSkin:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareTutorialCompletionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalTutorialCompletionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,tutorial:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAwakeningRecoveryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAwakeningRecovery recovery,ILocalSkillCatalog skills,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,before,null,token,skillCatalog:skills,awakeningRecovery:recovery);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeaponSkinAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeaponSkinPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,weaponSkin:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareInventoryActionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalInventoryActionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,inventoryAction:plan);
    private async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeCore(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalPlayerMailPlan? playerMail,CancellationToken token,LocalCommunicatorPlan? communicator=null,
        ILocalCommerceCatalog? repairCatalog=null,ILocalEquipmentCraftCatalog? craftCatalog=null,ILocalItemTemplates? craftTemplates=null,LocalAvatarDyePlan? dye=null,
        LocalCashFreePurchaseProof? freePurchase=null,ILocalCommerceCatalog? freeCatalog=null,ILocalItemTemplates? freeTemplates=null,LocalPetHatchPlan? hatch=null,LocalCharacterRenameGrantPlan? characterRename=null,LocalPetCarePlan? petCare=null,LocalPetGrowthPlan? petGrowth=null,LocalPetRenamePlan? rename=null,
        LocalPetChangePlan? petChange=null,LocalPetQuestPlan? petQuest=null,
        LocalPremiumPurchase? premium=null,ILocalCommerceCatalog? premiumCatalog=null,ILocalCashAvatarCatalog? premiumAvatars=null,
        LocalBattlePassPlan? battlePass=null,ILocalItemTemplates? battlePassTemplates=null,
        LocalBattlePassSocialPlan? passSocial=null,LocalBattlePassMissionPlan? battlePassMission=null,LocalBattlePassCombatProof? battlePassCombat=null,LocalSkillMaterialConsumePlan? skillMaterial=null,ILocalItemTemplates? skillMaterialTemplates=null,
        LocalAncientHeroLuckyBoxPlan? luckyBox=null,ILocalTownRoutes? luckyBoxTowns=null,bool? accountCargoOpen=null,ILocalCommerceCatalog? accountCargoCatalog=null,
        ILocalSkillCatalog? skillCatalog=null,LocalSkillMasterExpiry? skillMasterExpiry=null,LocalAwakeningRecovery? awakeningRecovery=null,
        LocalAutomaticRepairPlan? automaticRepair=null,LocalSevenBuffPlan? sevenBuff=null,LocalHpMpRecoveryPlan? hpMpRecovery=null,
        LocalStaminaPlan? stamina=null,
        LocalCrystalSelectionPlan? crystalSelection=null,LocalEquipmentDurabilityPlan? durability=null,LocalSkillStylePurchase? skillStyle=null,LocalTeleportPlan? teleport=null,LocalAvatarAbilityChangePlan? avatarAbility=null,
        LocalAvatarCompoundPlan? compound=null,LocalAbsoluteAvatarPlan? absoluteCompound=null,LocalUniqueAvatarPlan? uniqueAvatar=null,
        LocalAvatarDrillPlan? drill=null,LocalAvatarConversionPlan? conversion=null,LocalAvatarDisassemblyPlan? avatarDisassembly=null,LocalEmblemCompoundPlan? emblemCompound=null,LocalAuraSkinPlan? auraSkin=null,
        LocalQualityBoxPlan? qualityBox=null,LocalContainerCouponPlan? containerCoupon=null,LocalCargoStageGiftPlan? cargoStageGift=null,LocalSeriaExchangeProof? seriaPurchase=null,ILocalCommerceCatalog? seriaCatalog=null,LocalNpcPurchaseProof? npcPurchase=null,ILocalCommerceCatalog? npcCatalog=null,LocalAvatarCloneMovePlan? cloneMove=null,LocalAccountCargoGoldCommand? accountCargoGold=null,
        LocalEmblemPlan? emblem=null,LocalEquipmentEmblemPlan? equipmentEmblem=null,LocalEquipmentSocketPlan? equipmentSocket=null,
        LocalContractGrantProof? contractGrant=null,LocalTutorialCompletionPlan? tutorial=null,LocalGmWebTarget? webTarget=null,
        LocalGmCargoCommand? webCargo=null,LocalGmItemCommand? webItems=null,LocalAdventurePlan? adventure=null,LocalSupportPlan? support=null,
        LocalWeiyangCompass? weiyang=null,LocalWeaponSkinPlan? weaponSkin=null,LocalPeriodConnectionPlan? periodConnection=null,
        LocalItemProtectionTarget? itemProtection=null,ImmutableArray<LocalWeiyangCompass> compassImport=default,
        LocalMiningState? mining=null,LocalDungeonState? sirocoReturn=null,LocalWeiyangChange? weiyangChange=null,
        LocalTalismanChange? talismanChange=null,Guid expertEnchanted=default,LocalExpertDisassembly? expertDisassembly=null,
        LocalEquipmentDisassemblyPlan? disassembly=null,LocalWiseDnfLifePlan? wise=null,LocalFissureWatcherPlan? fissure=null,
        LocalWeeklyMissionPlan? weekly=null,LocalPrivilegePlan? privilege=null,ILocalItemTemplates? privilegeTemplates=null,
        LocalFavorPlan? favor=null,LocalCollectBoxPlan? collectBox=null,LocalAutumnTitleUpgradePlan? autumnTitle=null,ILocalItemTemplates? autumnTemplates=null,
        LocalEquipmentAssemblyProof? drawingRecipe=null,LocalAvatarPresetPlan? avatarPreset=null,
        LocalGiftMailCommand? cdkMail=null,LocalInventoryActionPlan? inventoryAction=null,
        Guid evolved=default,Action<NativeSaveExport.Database>? onWrite=null,bool tagItem=false,Guid sealedPet=default,ImmutableArray<Guid> soldArtifacts=default,IReadOnlyList<LocalMail>? inbox=null,
        (LocalDungeonState Run,LocalDungeonRoom Room,ushort Actor)? partyKill=null,bool dungeonFatigue=false,bool dungeonGold=false,
        LocalDungeonSaveWindow? dungeonWindow=null)
    {
        LocalAssetsRules.Validate(before,expected);
        Guid? upgradedEquipment=null;
        if(drawingRecipe is not null)
            (upgradedEquipment,nextCharacter)=drawingRecipe.Verify(expected,before,next);
        if(disassembly is not null)LocalEquipmentDisassemblyRules.ValidatePlan(expected,before,disassembly);
        if(inventoryAction is not null)LocalInventoryActionRules.Validate(expected,before,inventoryAction);
        if(itemProtection is not null)LocalItemProtectionRules.ValidatePlan(before,itemProtection);
        if(webItems is not null)LocalGmItemRules.Validate(webTarget,expected,before,next,webItems,nextCharacter);
        if(webCargo is not null)LocalGmCargoRules.Validate(webTarget,expected,before,next,webCargo);
        if(tutorial is not null)LocalTutorialRules.Validate(expected,before,tutorial);
        else if(nextCharacter.Gameplay.Tutorial!=expected.Selected!.Gameplay.Tutorial)
            throw new InvalidDataException("Tutorial progress requires its dedicated durable proof");
        if(cloneMove is not null)
        {
            LocalAvatarCloneMoveRules.ValidatePlan(expected,before,cloneMove);
            if(!LocalAssetsRules.SameAccountFacts(expected with {Selected=cloneMove.Character},expected with {Selected=nextCharacter})
                ||!LocalItemRules.SameAssets(before,next))throw new InvalidDataException("Clone move storage proof differs from the complete proposed change");
        }
        if(crystalSelection is not null)LocalCrystalContractRules.ValidatePlan(expected,before,crystalSelection);
        if(next.Owner!=before.Owner||next.Epoch!=before.Epoch||next.CharacterId!=before.CharacterId||nextCharacter.Id!=before.CharacterId)
            throw new InvalidDataException("Gameplay plan changes the owner identity");
        if(accountCargoGold is not null)LocalAccountCargoGoldRules.Validate(expected,before,next,accountCargoGold,accountCargoCatalog!);
        if(accountCargoOpen is {} opening)LocalAccountCargoUpgradeRules.Validate(expected,before,next,opening,accountCargoCatalog!);
        if(luckyBox is not null)LocalAncientHeroLuckyBoxRules.ValidatePlan(expected,before,luckyBox,luckyBoxTowns!);
        if(skillMaterial is not null)LocalSkillMaterialConsumeRules.ValidatePlan(expected,before,skillMaterial,skillMaterialTemplates!);
        if(communicator is not null)LocalCommunicatorRules.ValidatePlan(expected,before,communicator);
        if(automaticRepair is not null)LocalAutomaticRepairRules.ValidatePlan(expected,before,automaticRepair);
        if(sevenBuff is not null)LocalSevenBuffRules.ValidatePlan(expected,before,sevenBuff);
        if(stamina is not null)LocalTownStamina.ValidatePlan(expected,before,stamina);
        if(hpMpRecovery is not null)LocalHpMpRecoveryRules.ValidatePlan(expected,before,hpMpRecovery);
        if(containerCoupon is not null)LocalContainerCouponRules.ValidatePlan(expected,before,containerCoupon);
        if(cargoStageGift is not null)LocalCargoStageGiftRules.ValidatePlan(expected,before,cargoStageGift);
        if(qualityBox is not null)LocalQualityBoxRules.ValidatePlan(expected,before,qualityBox);
        if(teleport is not null)LocalTeleportRules.Validate(expected,before,teleport);
        if(avatarAbility is not null)LocalAvatarAbilityChangeRules.ValidatePlan(expected,before,avatarAbility);
        if(durability is not null)LocalEquipmentDurabilityRules.ValidatePlan(expected,before,durability);
        if(auraSkin is not null)LocalAuraSkinRules.ValidatePlan(expected,before,auraSkin);
        if(weaponSkin is not null)LocalWeaponSkinRules.ValidatePlan(expected,before,weaponSkin);
        if(dye is not null)LocalAvatarDyeRules.ValidatePlan(expected,before,dye);
        if(hatch is not null)LocalPetHatchRules.ValidatePlan(expected,before,hatch);
        if(characterRename is not null)LocalCharacterRenameRules.ValidatePlan(expected,before,characterRename);
        if(petCare is not null)LocalPetCareRules.ValidatePlan(expected,before,petCare);
        if(petGrowth is not null)LocalPetGrowthRules.ValidatePlan(expected,before,petGrowth);
        if(rename is not null)LocalPetRenameRules.ValidatePlan(expected,before,rename);
        if(petChange is not null)LocalPetChangeRules.ValidatePlan(expected,before,petChange);
        if(petQuest is not null)LocalPetQuestRules.ValidatePlan(expected,before,petQuest);
        if(premium is not null)LocalPremiumRules.ValidatePlan(expected,before,nextCharacter,next,premium,premiumCatalog??throw new InvalidDataException("Premium catalog is absent"),premiumAvatars,freeTemplates);
        if(skillMasterExpiry is not null)LocalSkillMasterRules.ValidatePlan(expected,nextCharacter,skillMasterExpiry,skillCatalog!);
        if(compound is not null)LocalAvatarCompoundRules.ValidatePlan(expected,before,compound);
        if(absoluteCompound is not null)LocalAbsoluteAvatarRules.ValidatePlan(expected,before,absoluteCompound);
        if(uniqueAvatar is not null)LocalUniqueAvatarRules.ValidatePlan(expected,before,uniqueAvatar);
        if(drill is not null)LocalAvatarDrillRules.ValidatePlan(expected,before,drill);
        if(emblem is not null)LocalEmblemRules.ValidatePlan(expected,before,emblem);
        if(equipmentEmblem is not null)LocalEquipmentEmblemRules.ValidatePlan(expected,before,equipmentEmblem);
        if(equipmentSocket is not null)LocalEquipmentSocketRules.ValidatePlan(expected,before,equipmentSocket);
        if(conversion is not null)LocalAvatarConversionRules.ValidatePlan(expected,before,conversion);
        if(avatarDisassembly is not null)LocalAvatarDisassemblyRules.ValidatePlan(expected,before,avatarDisassembly);
        if(emblemCompound is not null)LocalEmblemCompoundRules.ValidatePlan(expected,before,emblemCompound);
        if(skillStyle is not null)LocalSkillStyles.ValidatePurchase(expected,before,nextCharacter,next,skillStyle,premiumCatalog!,freeTemplates!,premiumAvatars,skillCatalog!);
        if(periodConnection is not null)periodConnection.Validate();
        var verifiedCharacter=communicator is null?nextCharacter:LocalCommunicatorRules.RestoreOrigin(nextCharacter,expected.Selected!);
        if(sirocoReturn is not null)
        {
            if(sirocoReturn.Definition?.Id!=LocalSirocoChallenge.Last||expected.Selected is not {Town:40,Area:8} origin
                ||nextCharacter is not {Town:40,Area:3,X:925,Y:158,State:0})
                throw new InvalidDataException("Siroco return is outside the terminal challenge route");
            _=LocalSirocoChallenge.RequireClear(expected,before,sirocoReturn);
            verifiedCharacter=nextCharacter with {Area=origin.Area,X=origin.X,Y=origin.Y};
        }
        if(crystalSelection is not null)verifiedCharacter=LocalCrystalContractRules.RestoreSelection(verifiedCharacter,expected.Selected!);
        if(dye is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(avatarPreset is not null)
        {
            LocalAvatarPresetRules.ValidatePlan(expected,before,avatarPreset);
            verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with
                {SpecialAssets=expected.Selected!.Gameplay.SpecialAssets,AvatarPresets=expected.Selected.Gameplay.AvatarPresets}};
        }
        if(cloneMove is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(hatch is not null||petChange is not null||petQuest is not null)verifiedCharacter=LocalPetHatchRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(skillMasterExpiry is not null)verifiedCharacter=verifiedCharacter with {Gameplay=expected.Selected!.Gameplay};
        if(awakeningRecovery is not null)
        {
            LocalAwakeningSkills.ValidateRecovery(expected,nextCharacter,skillCatalog!,awakeningRecovery);
            verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with {SkillStyles=expected.Selected!.Gameplay.SkillStyles}};
        }
        if(automaticRepair is not null)verifiedCharacter=LocalCharacterServiceRules.RestoreUsage(verifiedCharacter,expected.Selected!);
        if(sevenBuff is not null)verifiedCharacter=LocalCharacterServiceRules.RestoreUsage(verifiedCharacter,expected.Selected!);
        if(stamina is not null)verifiedCharacter=LocalCharacterServiceRules.RestoreUsage(verifiedCharacter,expected.Selected!);
        if(teleport is not null)verifiedCharacter=LocalTeleportRules.RestoreOrigin(nextCharacter,expected.Selected!);
        if(avatarAbility is not null)verifiedCharacter=LocalAvatarAbilityChangeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(characterRename is not null)verifiedCharacter=LocalCharacterRenameRules.Restore(verifiedCharacter,expected.Selected!);
        if(petCare is not null)verifiedCharacter=LocalPetCareRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(petGrowth is not null)verifiedCharacter=LocalPetGrowthRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(rename is not null)verifiedCharacter=LocalPetRenameRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(battlePass is not null)LocalBattlePassRules.ValidatePlan(expected,before,battlePass,battlePassTemplates!);
        if(battlePassMission is not null)LocalBattlePassMissionRules.ValidatePlan(expected,before,battlePassMission);
        if(privilege is not null)LocalPrivilegeRules.ValidatePlan(expected,before,privilege,privilegeTemplates!);
        if(auraSkin is not null)verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with
            {AuraSkinUnlocked=expected.Selected!.Gameplay.AuraSkinUnlocked,PetSkinUnlocked=expected.Selected.Gameplay.PetSkinUnlocked}};
        if(skillStyle is not null)verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with {SkillStyles=expected.Selected!.Gameplay.SkillStyles}};
        if(tutorial is not null)verifiedCharacter=LocalTutorialRules.Restore(verifiedCharacter,expected.Selected!);
        if(premium is null&&freePurchase is not null&&!freePurchase.Lines.IsDefault
            &&freePurchase.Lines.Any(row=>row?.Commodity==LocalPremiumRules.KingOffer.Commodity))
            throw new InvalidDataException("King contract counter requires a complete premium cart proof");
        var verifiedAssets=skillStyle is null&&premium is null&&battlePass is null&&battlePassMission is null&&passSocial is null&&privilege is null?next:next with {Premium=before.Premium};
        if(weaponSkin is not null)
        {
            verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with {WeaponSkins=expected.Selected!.Gameplay.WeaponSkins}};
            if(weaponSkin.Request.Action==LocalWeaponSkinAction.Make)verifiedAssets=LocalWeaponSkinRules.RestoreCore(verifiedAssets);
        }
        if(luckyBox is not null)verifiedAssets=verifiedAssets with {TreasureGauge=before.TreasureGauge};
        if(automaticRepair is not null)verifiedAssets=LocalAutomaticRepairRules.RestoreTargets(before,verifiedAssets,automaticRepair);
        if(containerCoupon is not null)verifiedAssets=LocalContainerCouponRules.RestoreCapacity(before,verifiedAssets);
        if(cargoStageGift is not null)verifiedAssets=verifiedAssets with {PersonalCargoCapacity=before.PersonalCargoCapacity};
        if(qualityBox is not null)verifiedAssets=LocalQualityBoxRules.RestoreTarget(before,verifiedAssets,qualityBox);
        if(upgradedEquipment is {} upgradedId)
        {
            // C25 已逐项重算原装备、制作熟练度和扣款。通用校验只排除这一件已证明的同槽转换。
            var original=LocalItemRules.All(before).Single(i=>i.InstanceId==upgradedId);
            verifiedAssets=LocalItemRules.WithItems(verifiedAssets,LocalItemRules.All(verifiedAssets)
                .Select(i=>i.InstanceId==upgradedId?original:i));
        }
        if(autumnTitle is not null)
        {
            // Only this title's verified replacement is exempt from the normal
            // immutable-equipment check. Keep the cube debit and receipt visible.
            var source=VerifyAutumnTitle(expected,before,autumnTitle,autumnTemplates!);
            verifiedAssets=verifiedAssets with {Items=verifiedAssets.Items.Select(i=>i.InstanceId==source.InstanceId?source:i).ToImmutableArray()};
        }
        // 精髓只换这一件装备的模板，其余属性仍按原件核对。
        if(evolved!=default&&before.Items.Single(i=>i.InstanceId==evolved) is var prior)
            verifiedAssets=verifiedAssets with {Items=verifiedAssets.Items.Select(i=>i.InstanceId==evolved?i with {Template=prior.Template}:i).ToImmutableArray()};
        if(durability is not null)verifiedAssets=LocalEquipmentDurabilityRules.RestoreTarget(before,verifiedAssets,durability);
        if(accountCargoGold is not null)verifiedAssets=verifiedAssets with {AccountCargoGold=before.AccountCargoGold};
        if(accountCargoOpen is not null)verifiedAssets=verifiedAssets with {AccountCargoCapacity=before.AccountCargoCapacity};
        // 直接生效道具的金库阶段和战令经验由道具规则给出，其余资产仍按普通规则核对。
        if(tagItem)verifiedAssets=verifiedAssets with {AccountCargoCapacity=before.AccountCargoCapacity,Premium=before.Premium};
        // 内辅卖掉或分解的宠物装备：只允许恰好少掉这几件。
        if((disassembly?.Artifacts??soldArtifacts) is {IsDefaultOrEmpty:false} artifacts)
            verifiedCharacter=LocalPetArtifactTrade.Restore(verifiedCharacter,expected.Selected!,artifacts);
        // 封印只取走这一只宠物，其余宠物、装扮仍按普通规则核对。
        if(sealedPet!=default&&expected.Selected!.Gameplay.SpecialAssets.Items is var owned&&owned.Single(i=>i.InstanceId==sealedPet) is var pet)
            verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with {SpecialAssets=
                verifiedCharacter.Gameplay.SpecialAssets with {Items=verifiedCharacter.Gameplay.SpecialAssets.Items.Insert(owned.IndexOf(pet),pet)}}};
        // The exact attribute delta was checked by the item plan. Generic writes still cannot edit gear.
        if(webItems?.Action is LocalGmItemAction.Upgrade or LocalGmItemAction.Options or LocalGmItemAction.Manage)
            verifiedAssets=before with {Receipts=next.Receipts};
        if(webItems?.Action==LocalGmItemAction.Manage)
            verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with
                {SpecialAssets=expected.Selected!.Gameplay.SpecialAssets}};
        if(webCargo is not null)verifiedAssets=verifiedAssets with {AccountCargoGold=before.AccountCargoGold,
            AccountCargoCapacity=before.AccountCargoCapacity,PersonalCargoCapacity=before.PersonalCargoCapacity};
        if(compound is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(absoluteCompound is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(uniqueAvatar is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(drill is not null)verifiedCharacter=LocalAvatarDrillRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(conversion is not null)verifiedCharacter=LocalAvatarConversionRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(avatarDisassembly is not null)verifiedCharacter=LocalAvatarDyeRules.RestoreDetails(verifiedCharacter,expected.Selected!);
        if(uniqueAvatar is not null)verifiedAssets=verifiedAssets with {UniqueAvatarGauge=before.UniqueAvatarGauge};
        if(inventoryAction is not null)verifiedCharacter=verifiedCharacter with {Gameplay=verifiedCharacter.Gameplay with
            {SpecialAssets=expected.Selected!.Gameplay.SpecialAssets,StoryVolumes=expected.Selected.Gameplay.StoryVolumes}};
        ImmutableHashSet<Guid>? socketedItems=null;
        if(inventoryAction is {Socketed:var updated}&&updated!=Guid.Empty)socketedItems=ImmutableHashSet.Create(updated);
        if(equipmentEmblem is not null)socketedItems=LocalEquipmentEmblemRules.SocketedItems(equipmentEmblem);
        if(equipmentSocket is not null)socketedItems=(socketedItems??ImmutableHashSet<Guid>.Empty).Union(LocalEquipmentSocketRules.SocketedItems(equipmentSocket));
        var receiptAdditions=LocalAssetsRules.ValidateGameplayPlanReceipts(expected,before,verifiedCharacter,verifiedAssets,repairCatalog,craftCatalog,craftTemplates,freePurchase,freeCatalog,freeTemplates,seriaPurchase,seriaCatalog,npcPurchase,npcCatalog,
            emblem is null?null:LocalEmblemRules.SocketedAvatars(emblem),socketedItems,contractGrant,expertEnchanted,inbox,inventoryAction);
        var newReceiptKeys=receiptAdditions.Keys;
        if(craftCatalog is not null)nextCharacter=LocalTitleItemEvents.Crafted(nextCharacter,before,next,craftCatalog);
        LocalAssetCarryingRules.ValidateTransition(expected,before,next,nextCharacter);
        if(playerMail is not null)LocalPlayerMailValidation.ValidatePlan(expected,before,playerMail);
        // 在写事务外冻结推荐等级判定。战令与每周任务共用同一批结算事实。
        ImmutableArray<LocalActivityFact> activityFacts=playerMail is not null||webTarget is not null||_playersRoot is null?[]
            :LocalActivityFacts.CollectAdditions(expected,nextCharacter,next,disassembly,_activityCatalog,newReceiptKeys);
        if(expertDisassembly is not null&&_playersRoot is not null)
            activityFacts=activityFacts.AddRange(LocalActivityFacts.Disassembled(expertDisassembly.Count,expertDisassembly.BladeCount));
        LocalBattlePassGameplayProgress? progressProof=_battlePassDefinition is {} passDefinition&&playerMail is null
            ?new(passDefinition,_battlePassClock(),battlePassCombat,skillMaterial,adventure,
                disassembly,compound,absoluteCompound,avatarDisassembly,emblemCompound)
                {ReceiptAdditions=receiptAdditions,RecommendedClears=activityFacts.Count(f=>f.Type==5),
                    ExpertDisassembled=expertDisassembly?.Count??0}:null;
        // Without pass progression the proof is checked once, against the durable
        // snapshot below. Materialized death validation still precedes every write.
        var progressed=progressProof?.ValidateAndApply(expected,before,nextCharacter,next)??next;
        if(progressed.Premium==next.Premium)progressProof=null;
        if(dungeonWindow!=null)
        {
            if(_playersRoot!=null&&CanStageDungeon(expected,before,nextCharacter,next,receiptAdditions,battlePassCombat is not null||partyKill is not null))
                return StageDungeon(dungeonWindow,expected,before,nextCharacter,progressed,receiptAdditions,
                    battlePassCombat,partyKill,progressProof,activityFacts);
            await dungeonWindow.FlushAsync();
        }
        bool unchanged=itemProtection is null&&LocalItemRules.SameAssets(before,next) && nextCharacter.Level==expected.Selected!.Level && nextCharacter.State==expected.Selected.State
            && nextCharacter.Stats.Values.OrderBy(p=>p.Key).SequenceEqual(expected.Selected.Stats.Values.OrderBy(p=>p.Key))
            && LocalItemRules.SameProfile(nextCharacter.Gameplay,expected.Selected.Gameplay) && playerMail is null
            && LocalTownRules.Point(nextCharacter)==LocalTownRules.Point(expected.Selected)&&progressProof is null;
        if(unchanged)activityFacts=[];
        else if(luckyBox is not null&&_playersRoot is not null)
            activityFacts=activityFacts.Add(new(LocalActivityFacts.MileageBoxes,luckyBox.Request.Mode==0?1:10));
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            bool readOnly=unchanged&&favor is null&&adventure is null&&mining is null&&weiyangChange is null&&talismanChange is null&&collectBox is null&&onWrite is null;
            db=await OpenLocal(token,writer:!readOnly,readOnly:readOnly);
            transaction=readOnly?db.BeginTransaction(deferred:true):await db.BeginWriteAsync(token);
            if(!readOnly)BeginPlayersWrite(db,transaction);
            var (source,identityIndex)=await ReadLocalSnapshotIndexed(db,transaction,token);
            var current=webTarget?.Project(source)??source;
            FenceAssets(current,expected);
            if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
                throw new LocalEntryLeaseException();
            var (actual,receiptBefore)=await ReadAssetsAndReceipts(db,transaction,current,token);
            if(sirocoReturn is not null)_=LocalSirocoChallenge.RequireClear(current,actual,sirocoReturn);
            if(tutorial is not null)LocalTutorialRules.Validate(current,actual,tutorial);
            else if(nextCharacter.Gameplay.Tutorial!=current.Selected!.Gameplay.Tutorial)
                throw new InvalidDataException("Tutorial progress changed during preparation");
            if(crystalSelection is not null)LocalCrystalContractRules.ValidatePlan(current,actual,crystalSelection);
            if(!LocalItemRules.SameAssets(actual,before))throw new LocalEntryLeaseException();
            if(itemProtection is not null)LocalItemProtectionRules.ValidatePlan(actual,itemProtection);
            LocalOculusGuideBindingRules.ValidateTransition(actual,next,receiptAdditions);
            if(accountCargoGold is not null)LocalAccountCargoGoldRules.Validate(current,actual,next,accountCargoGold,accountCargoCatalog!);
            if(webItems is not null)
            {
                LocalGmItemRules.Validate(webTarget,current,actual,next,webItems,nextCharacter);
                GuardNativeGmItems(db,transaction,webItems,current.Selected!,actual,next);
                webItems.SavePrevious?.Invoke(db,transaction);
                if(webItems.Edit?.Action=="unlock")UnlockNativeGmItems(db,transaction,webItems);
                if(webItems.Edit?.Action=="copy"&&db is NativeStorageSql.PlayersConnection)
                    CopyNativeGmDetails(db,transaction,webItems,actual,next);
            }
            if(webCargo is not null)LocalGmCargoRules.Validate(webTarget,current,actual,next,webCargo);
            if(luckyBox is not null)LocalAncientHeroLuckyBoxRules.ValidatePlan(current,actual,luckyBox,luckyBoxTowns!);
            if(repairCatalog is not null)_=LocalEquipmentRepairRules.ValidateTransition(current,actual,current.Selected!,next,repairCatalog);
            if(craftCatalog is not null)_=LocalEquipmentCraftRules.ValidateTransition(current,actual,current.Selected!,next,craftCatalog,craftTemplates);
            LocalAssetCarryingRules.ValidateTransition(current,actual,next,nextCharacter);
            if(playerMail is not null)await RevalidatePlayerMail(db,transaction,current,actual,playerMail,token);
            if(skillMaterial is not null)LocalSkillMaterialConsumeRules.ValidatePlan(current,actual,skillMaterial,skillMaterialTemplates!);
            if(communicator is not null)LocalCommunicatorRules.ValidatePlan(current,actual,communicator);
            if(automaticRepair is not null)LocalAutomaticRepairRules.ValidatePlan(current,actual,automaticRepair);
            if(sevenBuff is not null)LocalSevenBuffRules.ValidatePlan(current,actual,sevenBuff);
            if(stamina is not null)LocalTownStamina.ValidatePlan(current,actual,stamina);
            if(hpMpRecovery is not null)LocalHpMpRecoveryRules.ValidatePlan(current,actual,hpMpRecovery);
            if(containerCoupon is not null)LocalContainerCouponRules.ValidatePlan(current,actual,containerCoupon);
            if(cargoStageGift is not null)LocalCargoStageGiftRules.ValidatePlan(current,actual,cargoStageGift);
            if(qualityBox is not null)LocalQualityBoxRules.ValidatePlan(current,actual,qualityBox);
            if(autumnTitle is not null)VerifyAutumnTitle(current,actual,autumnTitle,autumnTemplates!);
            if(drawingRecipe is not null)
            {
                var verified=drawingRecipe.Verify(current,actual,next);
                if(verified.Upgraded!=upgradedEquipment||!LocalItemRules.SameProfile(verified.Character.Gameplay,nextCharacter.Gameplay))
                    throw new InvalidDataException("Drawing source or mastery changed during preparation");
            }
            if(teleport is not null)LocalTeleportRules.Validate(current,actual,teleport);
            if(avatarPreset is not null)LocalAvatarPresetRules.ValidatePlan(current,actual,avatarPreset);
            if(avatarAbility is not null)LocalAvatarAbilityChangeRules.ValidatePlan(current,actual,avatarAbility);
            if(durability is not null)LocalEquipmentDurabilityRules.ValidatePlan(current,actual,durability);
            if(dye is not null)LocalAvatarDyeRules.ValidatePlan(current,actual,dye);
            if(hatch is not null)LocalPetHatchRules.ValidatePlan(current,actual,hatch);
            if(characterRename is not null)LocalCharacterRenameRules.ValidatePlan(current,actual,characterRename);
            if(petCare is not null)LocalPetCareRules.ValidatePlan(current,actual,petCare);
            if(petGrowth is not null)LocalPetGrowthRules.ValidatePlan(current,actual,petGrowth);
            if(rename is not null)LocalPetRenameRules.ValidatePlan(current,actual,rename);
            if(petChange is not null)LocalPetChangeRules.ValidatePlan(current,actual,petChange);
            if(petQuest is not null)LocalPetQuestRules.ValidatePlan(current,actual,petQuest);
            if(auraSkin is not null)LocalAuraSkinRules.ValidatePlan(current,actual,auraSkin);
            if(weaponSkin is not null)LocalWeaponSkinRules.ValidatePlan(current,actual,weaponSkin);
            if(disassembly is not null)LocalEquipmentDisassemblyRules.ValidatePlan(current,actual,disassembly);
            if(inventoryAction is not null)LocalInventoryActionRules.Validate(current,actual,inventoryAction);
            if(inventoryAction is {Request.Action:LocalInventoryAction.RevelationExtra or LocalInventoryAction.RevelationRewardExtra} voucher)
            {
                var period=LocalOculusEntryRules.Periods(DateTimeOffset.FromUnixTimeSeconds(voucher.Time));
                var usage=RevelationAccount(db,transaction,period) with {Daily=LocalRevelationUsage.Read(actual.Receipts.Keys,period).Daily};
                usage.RequireSpent(voucher.Request.Action==LocalInventoryAction.RevelationRewardExtra);
            }
            if(compound is not null)LocalAvatarCompoundRules.ValidatePlan(current,actual,compound);
            if(absoluteCompound is not null)LocalAbsoluteAvatarRules.ValidatePlan(current,actual,absoluteCompound);
            if(uniqueAvatar is not null)LocalUniqueAvatarRules.ValidatePlan(current,actual,uniqueAvatar);
            if(drill is not null)LocalAvatarDrillRules.ValidatePlan(current,actual,drill);
            if(emblem is not null)LocalEmblemRules.ValidatePlan(current,actual,emblem);
            if(equipmentEmblem is not null)LocalEquipmentEmblemRules.ValidatePlan(current,actual,equipmentEmblem);
            if(equipmentSocket is not null)LocalEquipmentSocketRules.ValidatePlan(current,actual,equipmentSocket);
            if(conversion is not null)LocalAvatarConversionRules.ValidatePlan(current,actual,conversion);
            if(avatarDisassembly is not null)LocalAvatarDisassemblyRules.ValidatePlan(current,actual,avatarDisassembly);
            if(emblemCompound is not null)LocalEmblemCompoundRules.ValidatePlan(current,actual,emblemCompound);
            if(premium is not null)LocalPremiumRules.ValidatePlan(current,actual,nextCharacter,next,premium,premiumCatalog!,premiumAvatars,freeTemplates);
            if(skillMasterExpiry is not null)LocalSkillMasterRules.ValidatePlan(current,nextCharacter,skillMasterExpiry,skillCatalog!);
            if(skillStyle is not null)LocalSkillStyles.ValidatePurchase(current,actual,nextCharacter,next,skillStyle,premiumCatalog!,freeTemplates!,premiumAvatars,skillCatalog!);
            if(battlePass is not null)LocalBattlePassRules.ValidatePlan(current,actual,battlePass,battlePassTemplates!);
            if(battlePassMission is not null)LocalBattlePassMissionRules.ValidatePlan(current,actual,battlePassMission);
            if(passSocial is not null)SavePassSocial(db,transaction,current,actual,next,passSocial);
            if(privilege is not null)LocalPrivilegeRules.ValidatePlan(current,actual,privilege,privilegeTemplates!);
            if(progressProof is null&&battlePassCombat is not null)_=battlePassCombat.Events(current,actual,next);
            LocalPremiumRules.ValidateNewWear(current,actual,nextCharacter,next);
            if(npcPurchase is not null)LocalNpcPurchaseRules.Validate(current,actual,nextCharacter,next,npcPurchase,npcCatalog!);
            if(seriaPurchase is not null)LocalSeriaExchangeRules.Validate(current,actual,nextCharacter,next,seriaPurchase,seriaCatalog!);
            if(freePurchase is not null)LocalCashFreePurchaseRules.Validate(current,actual,nextCharacter,premium is null?next:next with {Premium=before.Premium},freePurchase,freeCatalog!,freeTemplates!);
            if(progressProof is not null)
            {
                var revalidated=progressProof.ValidateAndApply(current,actual,nextCharacter,next);
                if(!LocalItemRules.SameAssets(progressed,revalidated))throw new InvalidDataException("Battle Pass gameplay progress changed during preparation");
                next=progressed;
            }
            bool goldOnly=dungeonGold&&newReceiptKeys.Length==1&&newReceiptKeys[0].StartsWith("dungeon-pickup:",StringComparison.Ordinal)
                &&next.Gold>before.Gold&&next.Items==before.Items&&next.Weapons==before.Weapons
                &&LocalItemRules.SameAssets(before with {Gold=next.Gold,Receipts=next.Receipts},next);
            bool combatReceipt=(battlePassCombat is not null||partyKill is not null||goldOnly)&&newReceiptKeys.Length==1;
            int changesBefore=dungeonFatigue||combatReceipt?SQLitePCL.raw.sqlite3_total_changes(db.Handle!):0;
            if(adventure is not null)SaveAdventure(db,transaction,current,adventure);
            if(support is not null)SaveSupportGift(db,transaction,current,support);
            if(periodConnection is not null)SavePeriodConnection(db,transaction,current,periodConnection);
            if(wise is not null)SaveWise(db,transaction,current,wise);
            if(fissure is not null)SaveFissure(db,transaction,current,fissure);
            if(weekly is not null)SaveWeekly(db,transaction,current,weekly);
            ApplyActivityFacts(db,transaction,current,activityFacts);
            if(!unchanged)ApplyAeternaClears(db,transaction,current,next,newReceiptKeys);
            if(mining is not null)SaveMining(db,transaction,current,mining);
            if(weiyangChange is not null)WriteWeiyangRows(db,transaction,current,weiyangChange);
            if(talismanChange is not null)WriteTalismanRows(db,transaction,current,talismanChange);
            if(favor is not null)SaveFavor(db,transaction,current,favor);
            if(collectBox is not null)SaveCollectBox(db,transaction,current,collectBox);
            UpdateEpicPieces(db,transaction,current,disassembly?.EpicPieces??expertDisassembly?.Pieces
                ??(craftCatalog is not null&&!unchanged?LocalEquipmentCraftRules.DestroyedPieces(before,next,craftCatalog):null),inventoryAction?.Epic);
            if(!compassImport.IsDefaultOrEmpty)InsertCompasses(db,transaction,current,compassImport);
            if(weiyang is not null)
            {
                if(unchanged)throw new InvalidDataException("A compass requires a committed admission");
                ConsumeWeiyang(db,transaction,current,weiyang);
            }
            if(unchanged)
            {
                token.ThrowIfCancellationRequested();
                // 角色和背包都没变时，附带的文档仍要写入。
                onWrite?.Invoke(new(db,transaction,db is NativeStorageSql.PlayersConnection));
                if(onWrite is not null||adventure is not null||mining is not null||weiyangChange is not null||talismanChange is not null||collectBox is not null||favor is not null)FlushPlayers(db,transaction,token);
                return new AssetsWrite(db,transaction,expected,before);
            }
            if(webTarget is not null)identityIndex=await ReadAccountAssetIdentities(db,transaction,current,token);
            var used=identityIndex.Identities;
            Guid Allocate(){Guid id;do{id=Guid.NewGuid();}while(!used.Add(id));return id;}
            uint AllocatePetSerial()
            {
                // The allocator belongs to this same SQLite transaction: dispose/fault rolls it back with the grant.
                using var command=db.StoreCommand();command.Transaction=transaction;
                command.CommandText="""
                    UPDATE local_asset_sequences SET next=MAX(next,$minimum)+1
                    WHERE name='pet_serial' AND MAX(next,$minimum)<=4294967295 RETURNING next-1;
                    """;
                command.Parameters.AddWithValue("$minimum",identityIndex.Serials.Count==0?1L:checked((long)identityIndex.Serials.Max()+1));
                object? value=command.ExecuteScalar();token.ThrowIfCancellationRequested();
                if(value is null || value is DBNull)throw new InvalidDataException("Native pet serial allocator is exhausted or absent");
                uint serial=checked((uint)Convert.ToInt64(value));
                if(!identityIndex.Serials.Add(serial))throw new InvalidDataException("Native pet serial duplicates a saved pet");return serial;
            }
            // A split creates a distinct item. The native sort lock remains with the source UID.
            var materialized=next.Items==before.Items&&next.Weapons==before.Weapons?next:
                LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==Guid.Empty
                    ?x with {InstanceId=Allocate(),Attributes=x.Attributes.NativeSortLocked?x.Attributes with {NativeSortLocked=false}:x.Attributes}:x));
            long revision=checked(before.Revision+1);
            bool shared=next.AccountCargoGold!=before.AccountCargoGold||next.UniqueAvatarGauge!=before.UniqueAvatarGauge||next.Cera!=before.Cera||next.Mileage!=before.Mileage||next.EventCera!=before.EventCera||next.Premium!=before.Premium||next.TreasureGauge!=before.TreasureGauge||next.AccountCargoCapacity!=before.AccountCargoCapacity||!SameCargo(before,next)||!LocalItemRules.SameCashPurchases(before,next)||!LocalOculusGuideBindingRules.Same(before,next);
            var grants=newReceiptKeys.Any(key=>!next.Receipts[key].MetadataOnly)?LocalAssetMutations.Granted(before,materialized):[];
            materialized=receiptAdditions.Materialize(before,materialized,revision,grants) with
                {Revision=revision,LastMove=next.LastMove,AccountRevision=shared?checked(before.AccountRevision+1):before.AccountRevision};
            materialized=materialized with {Exchange=LocalFateExchangeRules.Materialize(before,next,materialized),PendingExchange=null};
            battlePassCombat?.ValidateMaterialized(current,actual,materialized);
            var character=nextCharacter with {Revision=revision,Gameplay=nextCharacter.Gameplay.MaterializePendingAssets(Allocate)
                .MaterializeSpecialAssets(Allocate,AllocatePetSerial)};
            if(!LocalSpecialAssetsRules.MatchesSpecialMaterialization(nextCharacter.Gameplay,character.Gameplay))
                throw new InvalidDataException("Prepared special assets differ from their complete frozen plan");
            foreach(var key in newReceiptKeys)
            {
                var receipt=materialized.Receipts[key];
                if(!receipt.SpecialGrants.IsDefault)
                    materialized=materialized with {Receipts=materialized.Receipts.SetItem(key,receipt with
                        {SpecialGrants=LocalSpecialReceiptRules.Materialize(receipt.SpecialGrants,nextCharacter.Gameplay,character.Gameplay)})};
            }
            var proposed=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,materialized);
            LocalCharacter? mailRecipient=null;
            if(playerMail is not null)
            {
                mailRecipient=playerMail.Recipient with {Revision=checked(playerMail.Recipient.Revision+1),
                    Gameplay=playerMail.Recipient.Gameplay.MaterializePendingAssets(Allocate)};
                proposed=proposed with {Characters=proposed.Characters.Select(c=>c.Id==mailRecipient.Id?mailRecipient:c).ToImmutableArray()};
                LocalPlayerMailValidation.ValidatePrepared(expected,before,playerMail,proposed,materialized);
            }
            materialized=BindCarrySnapshot(proposed,materialized);
            LocalAssetsRules.Validate(materialized,proposed);
            var reserved=proposed.Selected!.Gameplay.ReservedAssets();
            if(reserved.Any(x=>x.InstanceId==Guid.Empty)||reserved.Select(x=>x.InstanceId).Distinct().Count()!=reserved.Length
                || reserved.Any(x=>LocalItemRules.All(materialized).Any(y=>y.InstanceId==x.InstanceId)))
                throw new InvalidDataException("Reserved assets duplicate an inventory identity");
            if(cdkMail is not null)GmOperationsStore.CommitCdk(db,transaction,cdkMail);
            AppendReceipts(db,transaction,character.Id,materialized.Receipts,newReceiptKeys,token);
            goldOnly=goldOnly&&!shared&&ReferenceEquals(character.Gameplay,expected.Selected!.Gameplay);
            if(goldOnly)
            {
                // The character profile, equipment and shared wallet have already been
                // checked in this transaction. Only advance gold and the revision.
                using var gold=db.StoreCommand();gold.Transaction=transaction;
                gold.CommandText="""
                    UPDATE local_entry_characters SET gold=$gold,revision=$nextRevision
                    WHERE id=$id AND account=$account AND revision=$revision AND gold=$oldGold
                    AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=$account AND owner=$owner AND epoch=$epoch
                        AND phase=$phase AND selected_id=$id AND asset_revision=$assetRevision AND cera=$oldCera)
                    RETURNING gold,revision
                    """;
                BindAccount(gold);LocalExpected(gold,current);
                gold.Parameters.AddWithValue("$id",character.Id);gold.Parameters.AddWithValue("$revision",before.Revision);
                gold.Parameters.AddWithValue("$gold",materialized.Gold);gold.Parameters.AddWithValue("$oldGold",before.Gold);
                gold.Parameters.AddWithValue("$nextRevision",revision);gold.Parameters.AddWithValue("$assetRevision",current.AssetRevision);
                gold.Parameters.AddWithValue("$oldCera",current.Cera);
                using var returned=await gold.ExecuteReaderAsync(token);
                if(!await returned.ReadAsync(token)||returned.GetInt64(0)!=materialized.Gold||returned.GetInt64(1)!=revision)
                    throw new LocalEntryLeaseException();
            }
            else
            using(var update=db.StoreCommand())
            {
                bool updatePosition=communicator is not null||teleport is not null||sirocoReturn is not null;
                string positionColumns=updatePosition?",town=$town,area=$area,x=$x,y=$y,direction=$direction":"";
                if(teleport is not null)positionColumns+=",return_town=$returnTown,return_area=$returnArea,return_x=$returnX,return_y=$returnY,return_direction=$returnDirection";
                update.Transaction=transaction;update.CommandText=$"""
                    UPDATE local_entry_characters SET revision=$nextRevision,level=$level,stats_json=$stats,gameplay_json=$gameplay,
                        gold=$gold,coin=$coin,personal_capacity_100=$capacity,state=$state,bag_expansion=$bagExpansion{positionColumns}
                    WHERE id=$id AND account=$account AND revision=$revision
                    AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=$account AND owner IS $owner AND epoch=$epoch
                        AND phase=$phase AND selected_id IS $selected AND asset_revision=$assetRevision AND cera=$oldCera);
                    """;
                BindAccount(update);
                update.Parameters.AddWithValue("$id",character.Id);update.Parameters.AddWithValue("$revision",before.Revision);
                update.Parameters.AddWithValue("$nextRevision",revision);update.Parameters.AddWithValue("$level",character.Level);
                update.Parameters.AddWithValue("$state",character.State);
                if(updatePosition)
                {
                    update.Parameters.AddWithValue("$town",character.Town);update.Parameters.AddWithValue("$area",character.Area);
                    update.Parameters.AddWithValue("$x",character.X);update.Parameters.AddWithValue("$y",character.Y);update.Parameters.AddWithValue("$direction",character.Direction);
                }
                if(teleport is not null)
                {
                    update.Parameters.AddWithValue("$returnTown",character.RoomReturnPoint is {} r1?(object)r1.Town:DBNull.Value);
                    update.Parameters.AddWithValue("$returnArea",character.RoomReturnPoint is {} r2?(object)r2.Area:DBNull.Value);
                    update.Parameters.AddWithValue("$returnX",character.RoomReturnPoint is {} r3?(object)r3.X:DBNull.Value);
                    update.Parameters.AddWithValue("$returnY",character.RoomReturnPoint is {} r4?(object)r4.Y:DBNull.Value);
                    update.Parameters.AddWithValue("$returnDirection",character.RoomReturnPoint is {} r5?(object)r5.Direction:DBNull.Value);
                }
                update.Parameters.AddWithValue("$stats",JsonSerializer.Serialize(character.Stats));update.Parameters.AddWithValue("$gameplay",await SerializeGameplayAsync(db,transaction,character.Id,character.Gameplay,token));
                update.Parameters.AddWithValue("$gold",materialized.Gold);update.Parameters.AddWithValue("$coin",materialized.Coin);
                update.Parameters.AddWithValue("$capacity",materialized.PersonalCargoCapacity);
                update.Parameters.AddWithValue("$bagExpansion",materialized.BagExpansion);
                // The real selection and lease may both be NULL. Never persist the operator's planning view.
                update.Parameters.AddWithValue("$assetRevision",before.AccountRevision);update.Parameters.AddWithValue("$oldCera",before.Cera);
                update.Parameters.AddWithValue("$selected",source.Selected is {} selected?(object)selected.Id:DBNull.Value);
                update.Parameters.AddWithValue("$owner",source.OwnerGuid==Guid.Empty?DBNull.Value:source.OwnerGuid.ToString("N"));
                update.Parameters.AddWithValue("$epoch",source.Epoch);update.Parameters.AddWithValue("$phase",(int)source.Phase);
                if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            }
            if(mailRecipient is not null&&playerMail!.ExternalRecipient is not null)
                QueuePlayerMail(db,transaction,mailRecipient,playerMail.MailId);
            else if(mailRecipient is not null)
                await SavePlayerMailRecipient(db,transaction,expected,playerMail!.Recipient.Revision,mailRecipient,token);
            if(shared)
            {
                using var wallet=db.StoreCommand();wallet.Transaction=transaction;wallet.CommandText="""
                    UPDATE local_entry_accounts SET cera=$cera,mileage=$mileage,event_cera=$eventCera,cargo_gold=$cargoGold,asset_revision=$next,cargo_capacity=$capacity,treasure_gauge=$gauge,unique_avatar_gauge=$uniqueGauge,oculus_guide_bindings_json=$oculusBindings
                    WHERE account=$account AND owner IS $owner AND epoch=$epoch AND asset_revision=$old AND cera=$before AND cargo_gold=$oldCargoGold AND treasure_gauge=$oldGauge AND mileage=$oldMileage AND event_cera=$oldEventCera;
                    """;
                BindAccount(wallet);
                wallet.Parameters.AddWithValue("$uniqueGauge",materialized.UniqueAvatarGauge);
                wallet.Parameters.AddWithValue("$mileage",materialized.Mileage);wallet.Parameters.AddWithValue("$oldMileage",before.Mileage);
                wallet.Parameters.AddWithValue("$eventCera",materialized.EventCera);wallet.Parameters.AddWithValue("$oldEventCera",before.EventCera);
                wallet.Parameters.AddWithValue("$cargoGold",materialized.AccountCargoGold);wallet.Parameters.AddWithValue("$oldCargoGold",before.AccountCargoGold);
                wallet.Parameters.AddWithValue("$cera",materialized.Cera);wallet.Parameters.AddWithValue("$next",materialized.AccountRevision);
                wallet.Parameters.AddWithValue("$capacity",materialized.AccountCargoCapacity);wallet.Parameters.AddWithValue("$old",before.AccountRevision);
                wallet.Parameters.AddWithValue("$oculusBindings",JsonSerializer.Serialize(materialized.OculusGuideBindings));
                wallet.Parameters.AddWithValue("$gauge",(long)materialized.TreasureGauge);wallet.Parameters.AddWithValue("$oldGauge",(long)before.TreasureGauge);
                wallet.Parameters.AddWithValue("$before",before.Cera);
                wallet.Parameters.AddWithValue("$owner",source.OwnerGuid==Guid.Empty?DBNull.Value:source.OwnerGuid.ToString("N"));wallet.Parameters.AddWithValue("$epoch",source.Epoch);
                if(await wallet.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            }
            foreach(uint returned in before.CashPurchases.Keys.Where(key=>!materialized.CashPurchases.ContainsKey(key)))
            {
                // 读取时取最近一期，旧周期的行也要一起清掉。
                using var history=db.StoreCommand();history.Transaction=transaction;
                history.CommandText="DELETE FROM local_cash_purchases WHERE account=$account AND restriction_id=$id";
                BindAccount(history);
                history.Parameters.AddWithValue("$id",(long)returned);
                await history.ExecuteNonQueryAsync(token);
            }
            foreach(var purchase in materialized.CashPurchases.Where(p=>before.CashPurchases.GetValueOrDefault(p.Key)!=p.Value))
            {
                using var history=db.StoreCommand();history.Transaction=transaction;
                history.CommandText="INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES($account,$id,$period,$count) ON CONFLICT(account,restriction_id,period_start) DO UPDATE SET count=excluded.count";
                BindAccount(history);
                history.Parameters.AddWithValue("$id",(long)purchase.Key);history.Parameters.AddWithValue("$period",purchase.Value.PeriodStart);history.Parameters.AddWithValue("$count",(long)purchase.Value.Count);
                await history.ExecuteNonQueryAsync(token);
            }
            // ReadAccountAssetIdentities already checked all three tables under
            // this writer lock. Only a single character + receipt can reuse that check.
            bool sameInventory=combatReceipt&&!shared&&before.Items==materialized.Items&&before.Weapons==materialized.Weapons
                &&SQLitePCL.raw.sqlite3_total_changes(db.Handle!)-changesBefore==(db is NativeStorageSql.PlayersConnection?6:4);
            await SaveAssetRows(db,transaction,before,materialized,token,sameInventory);
            await SavePremium(db,transaction,before,materialized,token);
            await AppendFateExchange(db,transaction,before,next,materialized,token);
            onWrite?.Invoke(new(db,transaction,db is NativeStorageSql.PlayersConnection));
            if(inbox is not null)CompleteInbox(new(db,transaction),character.Id,inbox);
            if(itemProtection is not null)SaveItemProtection(db,transaction,current,actual,itemProtection);
            // Kills are the most frequent write. The full state was checked above under the writer lock, every row update
            // reports its count, and the next save compares the durable rows again before it changes anything.
            // Ordinary teammate XP uses the same checked combat commit only when no item or
            // shared account row changed. Validate the frozen kill without awarding pass events.
            bool partyExperience=partyKill is not null&&!shared&&before.Items==materialized.Items&&before.Weapons==materialized.Weapons;
            if(partyExperience&&partyKill is {} kill)
            {
                var key=LocalDungeonCombatRules.DeathKey(kill.Run,kill.Room,kill.Actor);
                if(!kill.Run.Current(current)||!newReceiptKeys.Contains(key)||materialized.Receipts[key].Revision!=revision)
                    throw new InvalidDataException("Party kill does not belong to this character's current death transaction");
                _=LocalDungeonCombatRules.ReadCommittedDeath(current,materialized,kill.Run,kill.Room,kill.Actor,allowScriptTerminal:false);
            }
            // A fatigue-only transition writes one character. NativeSaveDelta also captures
            // its old image and dirty key. Extra changes (including trigger writes) require
            // the full read-back below, just like a ticket, quest or shared account change.
            bool fatigueOnly=dungeonFatigue&&!shared&&newReceiptKeys.IsEmpty
                &&SQLitePCL.raw.sqlite3_total_changes(db.Handle!)-changesBefore==(db is NativeStorageSql.PlayersConnection?3:1);
            // Gold adds exactly three writes (receipt, head and index) on top of
            // the character and its native captures. Extra writes require full read-back.
            bool checkedGold=goldOnly&&SQLitePCL.raw.sqlite3_total_changes(db.Handle!)-changesBefore
                ==(db is NativeStorageSql.PlayersConnection?6:4);
            if((battlePassCombat is not null||partyExperience||fatigueOnly||checkedGold)&&itemProtection is null)
            {
                token.ThrowIfCancellationRequested();FlushPlayers(db,transaction,token);
                var combatHead=ReadHead(db,transaction,character.Id);
                combatHead.CheckAppend(receiptBefore,newReceiptKeys.Length);
                return Prepared(combatHead);
            }
            var saved=await ReadLocalSnapshot(db,transaction,token);
            if(webTarget!=null)saved=webTarget.Project(saved);
            var (savedAssets,savedHead)=await ReadAssetsAndReceipts(db,transaction,saved,token,
                new(receiptBefore,newReceiptKeys.Length,materialized.Receipts));
            if(webTarget!=null)_=await ReadAccountAssetIdentities(db,transaction,saved,token);
            LocalAssetsRules.Validate(savedAssets,saved);
            var facts=saved with {EmptyRosterProbe=proposed.EmptyRosterProbe,LastSceneTransition=proposed.LastSceneTransition};
            var expectedAssets=itemProtection is null?materialized:LocalItemProtectionRules.Project(before,itemProtection);
            // A protection change on list 3 also changes the selected actor's worn snapshot.
            if(itemProtection is {List:3})proposed=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,expectedAssets);
            if(!LocalAssetsRules.SameAccountFacts(facts,proposed)||!LocalItemRules.SameAssets(savedAssets,expectedAssets))
                throw new InvalidDataException("Stored gameplay facts differ from the authorized complete mutation");
            if(itemProtection is not null)materialized=savedAssets;
            token.ThrowIfCancellationRequested();FlushPlayers(db,transaction,token,upgradedEquipment);return Prepared(savedHead);

            AssetsWrite Prepared(ReceiptHead head)=>new(db,transaction,proposed,materialized,progressProof,
                newReceiptKeys.IsEmpty?null:()=>_receiptSnapshots[character.Id]=new(head,new(materialized.Receipts)));
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException)throw new LocalEntryPersistenceException("AssetsPrepare",ex);throw;
        }
    }
    private static bool SameCargo(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        if(before.Items==next.Items&&before.Weapons==next.Weapons)return true;
        var a=LocalItemRules.All(before).Where(x=>LocalItemRules.SharedLocation(x.Location)||LocalSharedMaterialRules.IsShared(x)).ToArray();
        var b=LocalItemRules.All(next).Where(x=>LocalItemRules.SharedLocation(x.Location)||LocalSharedMaterialRules.IsShared(x)).ToArray();
        return a.Length==b.Length&&a.All(x=>b.Any(y=>LocalItemRules.Same(x,y)));
    }
    private sealed class AssetsWrite(SqliteConnection db,SqliteTransaction transaction,
        LocalAccountSnapshot proposed,LocalAssetsSnapshot assets,LocalBattlePassGameplayProgress? battlePassProgress=null,Action? committed=null) : IPreparedLocalAssetsWrite
    {
        private bool _finished;private int _disposed;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>battlePassProgress;
        public LocalAccountSnapshot ProposedAccount=>proposed;
        public LocalAssetsSnapshot ProposedAssets=>assets;
        public void Commit()
        {
            try{transaction.CommitWrite();_finished=true;committed?.Invoke();}
            catch(SqliteException ex) when(ex.SqliteErrorCode is 5 or 6 or 19)
            {
                bool rolledBack=false;try{transaction.RollbackWrite();rolledBack=true;}catch(Exception){ }
                if(!rolledBack)throw;_finished=true;throw new LocalEntryPersistenceException("AssetsCommit",ex);
            }
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref _disposed,1)!=0)return;
            try{if(!_finished)transaction.RollbackWrite();}
            finally{try{transaction.Dispose();}finally{db.Dispose();}}
        }
    }
}
