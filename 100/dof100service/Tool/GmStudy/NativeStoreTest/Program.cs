using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

// Independent integration probe. Both the native writer and the local owner see one private file.
internal static partial class Program
{
    private sealed class Failure(string reason) : Exception(reason);
    private static string _phase="inputs";
    private static int _checks;

    private static void Check(bool ok,string reason)
    {
        if(!ok)throw new Failure(reason);
        _checks++;
    }

    private static async Task<int> Main(string[] args)
    {
        if(args is not ["--players",var sample,"--root",var resources])
        {
            Console.Error.WriteLine("NativeStoreTest --players <offline players.sqlite3> --root <Server>");
            return 2;
        }
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var temp=Directory.CreateTempSubdirectory("native-store-");
            try
            {
                using var input=File.Open(Path.GetFullPath(sample),FileMode.Open,FileAccess.Read,FileShare.Read);
                bool Offline()=>new[]{"-journal","-wal","-shm"}.All(s=>!File.Exists(input.Name+s));
                Check(Offline(),"sample has SQLite side files");
                string baseline=Path.Combine(temp.FullName,"original.sqlite3");
                using(var file=File.Create(baseline))input.CopyTo(file);
                var root=temp.CreateSubdirectory("Server");
                string path=Path.Combine(root.CreateSubdirectory("runtime/data").FullName,"players.sqlite3");
                File.Copy(baseline,path);
                string pvf=root.CreateSubdirectory("Data/Pvf").FullName;
                foreach(string file in new[]{"Script.pvf","Client100Profile.json","sk.dat"})
                    File.Copy(Path.Combine(resources,"Data","Pvf",file),Path.Combine(pvf,file));
                await EmptyBootstrap(temp.CreateSubdirectory("empty"),baseline,root.FullName,timeout.Token);
                _phase="snapshot_wal";
                var sampleCopy=Path.Combine(temp.FullName,"snapshot-source.sqlite3");
                File.Copy(baseline,sampleCopy);
                new NativeProbe(sampleCopy).CheckBackup(Path.Combine(temp.FullName,"snapshot"));
                await Run(path,baseline,root.FullName,temp.CreateSubdirectory("legacy"),timeout.Token);
                _phase="isolation";
                input.Position=0;
                using var original=File.OpenRead(baseline);
                Check(Offline()&&SHA256.HashData(input).SequenceEqual(SHA256.HashData(original)),"sample changed");
                Check(!root.EnumerateFiles("next-local.db",SearchOption.AllDirectories).Any(),"unexpected second save");
            }
            finally{temp.Delete(true);}
            Console.WriteLine(JsonSerializer.Serialize(new {result="PASS",checks=_checks,
                infrastructure=typeof(SqliteStateStore).Module.ModuleVersionId,game=typeof(LocalGmExecutor).Module.ModuleVersionId,
                verified=new[]{"empty_bootstrap_121_tables","legacy_sentinel_ignored","snapshot_wal","gm_edit_rollback","gm_edit_owner","legacy_two_accounts","legacy_replay",
                    "legacy_input_unchanged","owner_motion","inventory_and_cargo",
                    "origin_relocation","prepared_dispose","native_failure_rollback",
                    "gm_wallet_replay","owner_takeover","web_gm_vault","restart","external_write_fence","native_edits","opaque_fields",
                    "second_account_create","account_isolation","mapping_restart","account_specific_refresh","integrity","sample_hash"}}));
            return 0;
        }
        catch(Exception error)
        {
            // Database and resource exceptions may contain private values. Emit only our own labels and code locations.
            var frames=new StackTrace(error,true).GetFrames().Take(5).Select(f=>new {method=f.GetMethod()?.Name,line=f.GetFileLineNumber()});
            Console.Error.WriteLine(JsonSerializer.Serialize(new {result="FAIL",phase=_phase,checks=_checks,
                reason=error is Failure?error.Message:error.GetType().Name,inner=error.InnerException?.GetType().Name,frames}));
            return 1;
        }
    }

    private static async Task<SqliteStateStore> Open(string path,string root,CancellationToken token)
    {
        var store=SqliteStateStore.OpenPlayers(path,root);
        await store.InitializeAsync(token);
        await store.InitializeLocalEntryAsync(token);
        return store;
    }

    private static async Task EmptyBootstrap(DirectoryInfo empty,string baseline,string root,CancellationToken token)
    {
        _phase="empty_bootstrap";
        string data=Path.Combine(empty.FullName,"runtime","data");
        string path=Path.Combine(data,"players.sqlite3"),legacy=Path.Combine(data,"next-local.db");
        var store=SqliteStateStore.OpenPlayers(path,root);
        await store.InitializeAsync(token);
        Check(File.Exists(path)&&!File.Exists(legacy),"empty bootstrap did not publish just players.sqlite3");
        var db=new NativeProbe(path);
        db.CheckEmpty(baseline);
        await store.InitializeLocalEntryAsync(token);
        async Task<long> Inspect()
        {
            LocalAccountSnapshot owner;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),token)){login.Commit();owner=login.Proposed;}
            Check(owner.Account=="local"&&owner.Characters.IsEmpty,"new save has unexpected roster");
            await store.ReleaseOwnerAsync(owner.OwnerGuid,token);
            return owner.Epoch;
        }
        long epoch=await Inspect();
        _phase="legacy_sentinel";
        byte[] marker="unreadable legacy sentinel"u8.ToArray();
        File.WriteAllBytes(legacy,marker);
        // An existing players file takes precedence even when the older file cannot be opened.
        using(var exclusive=File.Open(legacy,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            store=await Open(path,root,token);
            Check(await Inspect()>epoch,"empty save was recreated on restart");
            db.CheckEmpty(baseline);
        }
        Check(File.ReadAllBytes(legacy).SequenceEqual(marker)&&!Directory.EnumerateFiles(data,"next-local.db-*").Any(),
            "legacy sentinel changed or acquired SQLite side files");
        _phase="sample_copy";
    }

    private static async Task<LocalAccountSnapshot> Login(SqliteStateStore store,ushort id,CancellationToken token)
    {
        LocalAccountSnapshot list;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),token)){login.Commit();list=login.Proposed;}
        var chosen=list.Characters.Single(c=>c.Id==id);
        using var select=await store.PrepareSaveAsync(list,list with {Phase=LocalEntryPhase.TownReady,Selected=chosen},false,token);
        select.Commit();
        return select.Proposed;
    }

    private static async Task<LocalAccountSnapshot> CreateCharacter(SqliteStateStore store,string name,
        LocalCharacterTemplate template,CancellationToken token)
    {
        LocalAccountSnapshot owner;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),token)){login.Commit();owner=login.Proposed;}
        Check(owner.Account==LocalAccountContext.Current&&owner.Characters.IsEmpty,"new account can see an existing roster");
        using(var list=await store.PrepareSaveAsync(owner,owner with {Phase=LocalEntryPhase.CharacterList},false,token))
        {
            list.Commit();
            owner=list.Proposed;
        }
        using var create=await store.PrepareCreateAsync(owner,name,template,checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()),token);
        create.Commit();
        return create.Proposed;
    }

    private static Guid WalletId(ushort id)
    {
        byte[] op=Guid.NewGuid().ToByteArray();
        BinaryPrimitives.WriteUInt16LittleEndian(op,id);
        op[2]=0x57;op[3]=0x31;
        return new Guid(op);
    }

    private static LocalGmWalletDecreaseCommand Debit(ushort id)
        =>new("local",id,7,11,WalletId(id),"Native store integration probe");

    private static async Task<LocalGmOutcome> Gm(LocalGmExecutor gm,SessionCommand intent,LocalGmStatus expected,
        CancellationToken token,LocalAccountSnapshot? account=null,LocalAssetsSnapshot? assets=null)
    {
        var modules=ImmutableDictionary<Type,IModuleState>.Empty;
        if(account!=null&&assets!=null)
            modules=modules.Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets)
                .Add(typeof(LocalDungeonState),LocalDungeonState.Empty);
        var context=new CommandContext(account?.OwnerGuid??Guid.NewGuid(),new(true,0,null,modules));
        var effect=await gm.ExecuteAsync(intent,context,token);
        using var prepared=effect.Prepared;
        var actual=prepared==null?effect:prepared.Commit()??prepared.Success;
        var result=actual.Outcome is LocalGmWebValueOutcome web?web.Target:(LocalGmOutcome)actual.Outcome!;
        Check(result.Result==expected,$"GM expected {expected}, got {result.Result}");
        return result;
    }

    private static async Task LegacyBootstrap(DirectoryInfo empty,string root,PvfResourceProvider pvf,
        LocalCharacterTemplate template,CancellationToken token)
    {
        // Everything here is generated by the old public store in a new private directory.
        _phase="synthetic_legacy_seed";
        string data=empty.CreateSubdirectory("runtime/data").FullName;
        string legacy=Path.Combine(data,"next-local.db"),path=Path.Combine(data,"players.sqlite3");
        var store=new SqliteStateStore(legacy);
        await store.InitializeAsync(token);
        await store.InitializeLocalEntryAsync(token);
        LocalGmExecutor Executor()=>new(store,new LocalQuestCatalog(pvf),_=>null,new(["local","testing2"]),new FoundationExecutor());
        var rows=new List<(LocalAccountSnapshot Owner,LocalAssetsSnapshot Assets,LocalGmWalletGrantCommand Grant)>();
        foreach(string key in new[]{"local","testing2"})
        {
            using var scope=LocalAccountContext.Use(key);
            var list=await CreateCharacter(store,key=="local"?"LegacyOne":"LegacyTwo",template,token);
            var hero=list.Characters.Single();
            LocalAccountSnapshot owner;
            using(var select=await store.PrepareSaveAsync(list,list with {Phase=LocalEntryPhase.TownReady,Selected=hero},false,token))
            {
                select.Commit();
                owner=select.Proposed;
            }
            var assets=await store.ReadAssetsAsync(owner,token);
            var grant=new LocalGmWalletGrantCommand(key,hero.Id,31+rows.Count,271+rows.Count,WalletId(hero.Id),"Legacy migration probe");
            var paid=await Gm(Executor(),grant,LocalGmStatus.Granted,token,owner,assets);
            rows.Add((paid.Account,paid.Assets!,grant));
            // Leave a persisted lease without a running process. Migration must invalidate it.
        }
        Check(!File.Exists(path)&&!File.Exists(legacy+"-wal"),"unexpected files before legacy migration");
        byte[] hash=SHA256.HashData(File.ReadAllBytes(legacy));
        var db=new NativeProbe(path);
        for(int round=0;round<2;round++)
        {
            _phase=round==0?"legacy_migration":"legacy_reopen";
            store=await Open(path,root,token);
            foreach(var (prior,assets,grant) in rows)
            {
                using var scope=LocalAccountContext.Use(prior.Account);
                var hero=prior.Selected!;
                db.CheckMigrated(prior,assets);
                try
                {
                    await store.ReadLocalEntryAsync(prior.OwnerGuid,prior.Epoch,token);
                    throw new Failure("legacy owner retained its lease");
                }
                catch(LocalEntryLeaseException){_checks++;}
                var current=await Login(store,hero.Id,token);
                var saved=await store.ReadAssetsAsync(current,token);
                Check(current.Characters.Single().Name==hero.Name&&current.Epoch>prior.Epoch
                    &&saved.Revision==assets.Revision&&LocalItemRules.SameAssets(assets,saved),
                    "legacy character, balances or receipts lost");
                await Gm(Executor(),grant,LocalGmStatus.Replay,token,current,saved);
                await store.ReleaseOwnerAsync(current.OwnerGuid,token);
                db.CheckMigrated(prior,assets);
            }
            Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(legacy))),"migration changed the synthetic old file");
        }
    }

    private static async Task Run(string path,string baseline,string root,DirectoryInfo legacy,CancellationToken token)
    {
        _phase="template";
        string data=Path.Combine(root,"Data","Pvf");
        using var pvf=new PvfResourceProvider(Path.Combine(data,"Script.pvf"),Path.Combine(data,"Client100Profile.json"));
        var growth=new LocalProgressionCatalog(pvf);
        var skills=new LocalSkillCatalog(pvf);
        growth.Prepare([0]);
        skills.Prepare([0]);
        var template=new LocalGameplayCharacterTemplates(new LocalCharacterTemplates(pvf),skills,growth).Get(0)
            ??throw new Failure("no matching character template");
        await LegacyBootstrap(legacy,root,pvf,template,token);
        _phase="sample_copy";
        var db=new NativeProbe(path);
        var (id,slot)=db.Seed();
        _phase="initialize";
        var store=await Open(path,root,token);
        db.CheckOfflineBeforeLogin();
        _phase="gm_edit_rollback";
        bool aborted=false;
        try
        {
            await store.EditOfflinePlayersAsync<bool>((sql,tx)=>{
                using var cmd=sql.CreateCommand();
                cmd.Transaction=tx;cmd.CommandText="UPDATE native_inventory SET gold=0; CREATE TABLE test_uncommitted(id INTEGER);";
                cmd.ExecuteNonQuery();
                throw new InvalidDataException("intentional rollback");
            },token);
        }
        catch(InvalidDataException error) when(error.Message=="intentional rollback"){aborted=true;}
        Check(aborted,"edit exception not propagated");
        Check(await store.EditOfflinePlayersAsync((sql,tx)=>{
            using var cmd=sql.CreateCommand();
            cmd.Transaction=tx;cmd.CommandText="SELECT 1 FROM sqlite_schema WHERE name='test_uncommitted'";
            return cmd.ExecuteScalar()==null;
        },token),"offline edit leaked changes");
        var definition=LocalAccountCargoUpgradeCatalog.Parse(pvf.ReadText("etc/accountcargo.etc",1024*1024).Replace("\r",""));
        LocalGmExecutor Executor()=>new(store,new LocalQuestCatalog(pvf),_=>null,new(["local"]),new FoundationExecutor());
        var gm=Executor();
        var account=await Login(store,id,token);
        _phase="gm_edit_owner";
        bool invoked=false,rejected=false;
        try{await store.EditOfflinePlayersAsync((_,_)=>invoked=true,token);}
        catch(InvalidDataException){rejected=true;}
        Check(rejected&&!invoked,"offline edit allowed during login");
        var assets=await store.ReadAssetsAsync(account,token);
        db.CheckOwner(account,assets);
        db.CheckPreserved(id,baseline);

        _phase="owner_motion";
        var hero=account.Selected!;
        var moved=hero with {X=checked((ushort)(hero.X+1)),Revision=hero.Revision+1};
        using(var motion=await store.PrepareSaveAsync(account,account with {Selected=moved},false,token))
        {
            motion.Commit();
            account=motion.Proposed;
        }
        assets=await store.ReadAssetsAsync(account,token);
        Check(account.Selected!.X==moved.X,"motion lost");
        db.CheckOwner(account,assets);

        _phase="prepared_dispose";
        var bag=assets.Items.Single(i=>i.Location==0&&i.Slot==slot&&i.Template.Kind==LocalItemKind.Stackable&&i.Count>=5
            && !i.Attributes.Locked&&i.Attributes.ExpiresAt==null&&!LocalSharedMaterialRules.IsShared(i)
            && !assets.Items.Any(x=>x.Location==2&&x.Template.TemplateId==i.Template.TemplateId));
        var split=LocalAssetsRules.PlanContainerMove(account,assets,
            new(1,0,bag.Slot,bag.Template.TemplateId,2,2,ushort.MaxValue,0,0,uint.MaxValue,0,0));
        ushort cargo=split.Result.DestinationSlot;
        using(var abandoned=await store.PrepareAssetsAsync(account,assets,split.Next,token))
            Check(abandoned.ProposedAssets.Revision>assets.Revision,"split was not staged");
        async Task Unchanged()
        {
            var current=await store.ReadAssetsAsync(account,token);
            Check(current.Revision==assets.Revision&&LocalItemRules.SameAssets(current,assets),"rollback changed owner facts");
            db.CheckOwner(account,current);
        }
        await Unchanged();
        db.CheckStack(id,bag,cargo,bag.Count,0);

        _phase="inventory_and_cargo";
        async Task CommitMove(LocalAssetsSnapshot plan)
        {
            using var write=await store.PrepareAssetsAsync(account,assets,plan,token);
            write.Commit();
            account=write.ProposedAccount;
            assets=write.ProposedAssets;
        }
        await CommitMove(split.Next);
        db.CheckStack(id,bag,cargo,bag.Count-2,2);
        var merge=LocalAssetsRules.PlanContainerMove(account,assets,
            new(2,2,cargo,bag.Template.TemplateId,2,0,bag.Slot,bag.Template.TemplateId,0,uint.MaxValue,0,0));
        await CommitMove(merge.Next);
        db.CheckStack(id,bag,cargo,bag.Count,0);
        _phase="origin_relocation";
        await CommitMove(LocalAssetsRules.PlanContainerMove(account,assets,
            new(3,0,bag.Slot,bag.Template.TemplateId,0,2,cargo,0,0,uint.MaxValue,0,0)).Next);
        db.CheckOrigin(id,2,cargo,bag.Count);
        await CommitMove(LocalAssetsRules.PlanContainerMove(account,assets,
            new(4,2,cargo,bag.Template.TemplateId,0,0,bag.Slot,0,0,uint.MaxValue,0,0)).Next);
        db.CheckStack(id,bag,cargo,bag.Count,0);
        var again=LocalAssetsRules.PlanContainerMove(account,assets,
            new(5,0,bag.Slot,bag.Template.TemplateId,2,2,ushort.MaxValue,0,0,uint.MaxValue,0,0));
        await CommitMove(again.Next);
        cargo=again.Result.DestinationSlot;
        db.CheckStack(id,bag,cargo,bag.Count-2,2);

        _phase="native_failure_rollback";
        var debit=Debit(id);
        db.FailCashWrites();
        await Gm(gm,debit,LocalGmStatus.PersistenceFailure,token,account,assets);
        db.AllowCashWrites();
        await Unchanged();

        _phase="gm_wallet";
        var paid=await Gm(gm,debit,LocalGmStatus.Granted,token,account,assets);
        Check(paid.Assets!.Gold==assets.Gold-debit.GoldAmount&&paid.Assets.Cera==assets.Cera-debit.CeraAmount,
            "GM wallet delta differs");
        account=paid.Account;
        assets=paid.Assets;
        db.CheckOwner(account,assets);
        await Gm(gm,debit,LocalGmStatus.Replay,token,account,assets);
        await Unchanged();

        _phase="owner_takeover";
        var stale=account;
        account=await Login(store,id,token);
        Check(account.Epoch>stale.Epoch&&account.OwnerGuid!=stale.OwnerGuid,"owner not replaced");
        await Gm(gm,Debit(id),LocalGmStatus.LeaseLost,token,stale,assets);
        try
        {
            var outdated=stale.Selected! with {X=hero.X,Revision=stale.Selected!.Revision+1};
            using var blocked=await store.PrepareSaveAsync(stale,stale with {Selected=outdated},false,token);
            throw new Failure("stale owner prepared motion");
        }
        catch(LocalEntryLeaseException){_checks++;}
        await store.ReleaseOwnerAsync(stale.OwnerGuid,token);
        await Unchanged();
        await store.ReleaseOwnerAsync(account.OwnerGuid,token);

        _phase="web_gm_vault";
        var deposit=new LocalGmCargoCommand("local",id,Guid.NewGuid(),LocalGmCargoAction.Gold,assets.AccountRevision,
            CharacterRevision:assets.Revision,Amount:13,Deposit:true){Definition=definition};
        var web=new LocalGmWebValueCommand(deposit);
        var vault=await Gm(gm,web,LocalGmStatus.Granted,token);
        Check(vault.Assets!.AccountCargoGold==assets.AccountCargoGold+13&&vault.Assets.Gold==assets.Gold-13,
            "vault transfer did not conserve gold");
        assets=vault.Assets;
        db.CheckOwner(vault.Account,assets);
        db.CheckPreserved(id,baseline);

        _phase="restart";
        store=await Open(path,root,token);
        gm=Executor();
        await Gm(gm,web,LocalGmStatus.Replay,token);
        account=await Login(store,id,token);
        await Unchanged();
        await Gm(gm,debit,LocalGmStatus.Replay,token,account,assets);
        db.CheckStack(id,bag,cargo,bag.Count-2,2);
        Check(account.Selected!.X==moved.X,"motion lost on restart");
        await store.ReleaseOwnerAsync(account.OwnerGuid,token);

        _phase="external_write_fence";
        db.NativeEdits(id,bag,cargo);
        db.CheckPending(true);
        try
        {
            using var blocked=await store.PrepareLoginAsync(Guid.NewGuid(),token);
            throw new Failure("old store admitted login after external edits");
        }
        catch(InvalidDataException){_checks++;}
        db.CheckPending(true);
        db.CheckStack(id,bag,cargo,bag.Count-3,3);
        _phase="native_edits";
        var previous=assets;
        store=await Open(path,root,token);
        db.CheckPending(false);
        account=await Login(store,id,token);
        assets=await store.ReadAssetsAsync(account,token);
        Check(account.Selected!.X==hero.X&&assets.Gold==previous.Gold-1&&assets.Cera==previous.Cera-1
            &&assets.Mileage==previous.Mileage+1&&assets.AccountCargoGold==previous.AccountCargoGold+1,
            "local owner ignored external position or balances");
        Check(assets.Items.Single(i=>i.Location==0&&i.Slot==bag.Slot).Count==bag.Count-3
            &&assets.Items.Single(i=>i.Location==2&&i.Slot==cargo).Count==3,"local owner ignored external stack changes");
        db.CheckOwner(account,assets);
        db.CheckStack(id,bag,cargo,bag.Count-3,3);
        await store.ReleaseOwnerAsync(account.OwnerGuid,token);
        db.CheckPreserved(id,baseline);

        _phase="second_account_create";
        var firstRoster=account.Characters.Select(c=>c.Id).ToHashSet();
        ushort secondId;
        long secondNative,secondCash;
        using(LocalAccountContext.Use("testing2"))
        {
            var second=await CreateCharacter(store,"ProbeTwo",template,token);
            secondId=second.Characters.Single().Id;
            Check(!firstRoster.Contains(secondId),"second character reused an occupied ID");
            secondCash=second.Cera;
            secondNative=db.CheckSecondAccount(id,secondId,secondCash);
            await store.ReleaseOwnerAsync(second.OwnerGuid,token);
        }
        _phase="account_isolation";
        account=await Login(store,id,token);
        Check(account.Account=="local"&&firstRoster.SetEquals(account.Characters.Select(c=>c.Id)),"original roster changed");
        await Unchanged();
        await store.ReleaseOwnerAsync(account.OwnerGuid,token);
        _phase="mapping_restart";
        store=await Open(path,root,token);
        using(LocalAccountContext.Use("testing2"))
        {
            var second=await Login(store,secondId,token);
            var wallet=await store.ReadAssetsAsync(second,token);
            Check(second.Account=="testing2"&&second.Characters.Single().Name=="ProbeTwo"&&second.Cera==secondCash
                &&wallet.Cera==secondCash&&wallet.AccountCargoGold==0,"second account changed on restart");
            Check(secondNative==db.CheckSecondAccount(id,secondId,secondCash),"native account mapping changed on restart");
            await store.ReleaseOwnerAsync(second.OwnerGuid,token);
        }
        account=await Login(store,id,token);
        Check(firstRoster.SetEquals(account.Characters.Select(c=>c.Id)),"original account sees the second character after restart");
        await Unchanged();
        await store.ReleaseOwnerAsync(account.OwnerGuid,token);

        _phase="account_specific_refresh";
        secondCash+=secondCash>=19?-19:19;
        db.EditCash(secondNative,secondCash);
        db.CheckPending(true);
        store=await Open(path,root,token);
        db.CheckPending(false);
        using(LocalAccountContext.Use("testing2"))
        {
            var second=await Login(store,secondId,token);
            var wallet=await store.ReadAssetsAsync(second,token);
            Check(second.Cera==secondCash&&wallet.Cera==secondCash,"second account missed its own native edit");
            Check(secondNative==db.CheckSecondAccount(id,secondId,secondCash),"native edit changed account ownership");
            await store.ReleaseOwnerAsync(second.OwnerGuid,token);
        }
        gm=Executor();
        await Gm(gm,web,LocalGmStatus.Replay,token);
        account=await Login(store,id,token);
        var reloaded=await store.ReadAssetsAsync(account,token);
        // A native refresh may invalidate every account's revision, including unaffected owners.
        Check(LocalItemRules.SameAssets(assets with {AccountRevision=reloaded.AccountRevision},reloaded),
            "second account edit changed the original inventory, balances or receipts");
        assets=reloaded;
        await Gm(gm,debit,LocalGmStatus.Replay,token,account,assets);
        await Unchanged();
        await store.ReleaseOwnerAsync(account.OwnerGuid,token);
        db.CheckPreserved(id,baseline);
    }
}
