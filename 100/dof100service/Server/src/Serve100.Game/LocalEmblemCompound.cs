using System.Collections.Immutable;
using System.Security.Cryptography;
namespace Serve100.Game;
public sealed record LocalEmblemCompoundInput(ushort Slot,uint Template);
public sealed record LocalEmblemCompoundReward(uint Template,uint Count);
public sealed record LocalEmblemCompoundSource(LocalItemTemplate Template,int Grade);
public sealed record LocalEmblemCompoundNode(LocalItemTemplate? Leaf,ImmutableArray<LocalGiftBoxRandomPool> Pools);
public sealed record LocalEmblemCompoundDefinition(uint Root,ImmutableDictionary<uint,LocalEmblemCompoundNode> Nodes);
public interface ILocalEmblemCompoundCatalog
{
    LocalEmblemCompoundSource? Source(uint id);
    LocalEmblemCompoundDefinition? Recipe(int grade,int count);
    LocalEmblemCompoundDefinition? GuildRecipe(int tier,int grade,int count)=>null;
}
public sealed record LocalEmblemCompoundCommand(ushort Sequence,ImmutableArray<LocalEmblemCompoundInput> Rows):SessionCommand;
public sealed record LocalEmblemCompoundPlan(LocalEmblemCompoundCommand Request,long Time,int Seed,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalEmblemCompoundCatalog Catalog,ImmutableArray<LocalEmblemCompoundReward> Rewards,int GuildTier=0);
public sealed record LocalEmblemCompoundReplay(Guid Owner,long Epoch,int Character,LocalEmblemCompoundCommand Request,long Revision,long AccountRevision):IModuleState
{
    public bool Matches(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalEmblemCompoundCommand request)
        =>Owner==account.OwnerGuid && Epoch==account.Epoch && Character==account.Selected?.Id
            && Revision==assets.Revision && AccountRevision==assets.AccountRevision && LocalEmblemCompoundRules.SameRequest(Request,request);
}
public sealed record LocalEmblemCompoundOutcome(LocalAvatarCompoundStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalEmblemCompoundReplay? Replay=null,ImmutableArray<LocalEmblemCompoundReward> Rewards=default):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarCompoundStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalEmblemCompoundRules
{
    public static bool SameRequest(LocalEmblemCompoundCommand a,LocalEmblemCompoundCommand b)=>a.Sequence==b.Sequence&&a.Rows.SequenceEqual(b.Rows);
    public static LocalEmblemCompoundPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEmblemCompoundCommand request,
        ILocalEmblemCompoundCatalog catalog,long time,int seed,int guildTier=0)
    {
        LocalAssetsRules.Validate(before,account);var c=LocalEmblemRules.RequireTownCharacter(account,before,time,"Emblem compound");
        if(request.Rows.IsDefault||request.Rows.Length is <2 or >5)throw new InvalidDataException("Emblem compound requires two to five inputs");
        var inventory=LocalItemRules.All(before).ToArray();int? grade=null;var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var group in request.Rows.GroupBy(r=>r.Slot))
        {
            var source=inventory.SingleOrDefault(x=>x.Location==0&&x.Slot==group.Key)??throw new InvalidDataException("Emblem source is no longer in its bag slot");
            LocalEmblemRules.RequireEmblemSource(source,time);
            var definition=catalog.Source(source.Template.TemplateId)??throw new InvalidDataException("Emblem compound resource is not prepared");
            // Existing ordinary and gift acquisitions differ in their creation-policy
            // marker. Compare all resource fields, retaining the saved instance marker.
            if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Template with {PvfGiftItem=source.Template.PvfGiftItem})
                ||group.Any(r=>r.Template!=source.Template.TemplateId)||source.Count<group.Count())
                throw new InvalidDataException("Emblem template, quantity or resource changed");
            grade??=definition.Grade;if(grade!=definition.Grade)throw new InvalidDataException("Mixed-grade emblem recipes have not been verified");
            debits.Add(new(source.InstanceId,(uint)group.Count(),source));
        }
        if(guildTier is <0 or >4)throw new InvalidDataException("Invalid guild emblem tier");
        var recipe=(guildTier==0 ? catalog.Recipe(grade!.Value,request.Rows.Length)
            :catalog.GuildRecipe(guildTier,grade!.Value,request.Rows.Length))??throw new InvalidDataException("This emblem grade/count has no supported PVF recipe");
        var random=new Random(seed);var rewards=new Dictionary<uint,uint>();int steps=0;
        void Draw(uint id,int depth)
        {
            if(depth>8||++steps>4096||!recipe.Nodes.TryGetValue(id,out var node))throw new InvalidDataException("Invalid emblem reward graph");
            if(node.Leaf is not null){rewards[id]=checked(rewards.GetValueOrDefault(id)+1);return;}
            var pools=node.Pools.Where(p=>c.Job<16&&(p.UsableJobs&(1<<c.Job))!=0&&c.Level>=p.MinimumLevel&&c.Level<=p.MaximumLevel
                &&(p.GrowType is null||p.GrowType==(c.Gameplay.Progression.GrowType&15))).ToArray();
            if(pools.Length==0)throw new InvalidDataException("Emblem reward pool does not match this character");
            foreach(var pool in pools)for(int i=0;i<pool.DrawCount;i++)
            {
                long roll=random.NextInt64(checked((long)pool.Entries.Sum(e=>(decimal)e.Weight)));
                var chosen=pool.Entries.First(e=>{if((ulong)roll<e.Weight)return true;roll-=checked((long)e.Weight);return false;}).Reward;
                for(uint n=0;n<chosen.Count;n++)Draw(chosen.TemplateId,depth+1);
            }
        }
        Draw(recipe.Root,0);if(rewards.Count is <1 or >32)throw new InvalidDataException("Invalid emblem reward count");
        var grants=rewards.OrderBy(x=>x.Key).Select(x=>LocalGiftBoxRules.Grant(recipe.Nodes[x.Key].Leaf!,x.Value,DateTimeOffset.FromUnixTimeSeconds(time))).ToImmutableArray();
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants,new());
        return new(request,time,seed,c,next,catalog,rewards.OrderBy(x=>x.Key).Select(x=>new LocalEmblemCompoundReward(x.Key,x.Value)).ToImmutableArray(),guildTier);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEmblemCompoundPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.Time,plan.Seed,plan.GuildTier);
        if(!expected.Rewards.SequenceEqual(plan.Rewards)||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Emblem compound changes its frozen inputs or rewards");
    }
}

public sealed class LocalEmblemCompoundExecutor(ILocalAssetsStore store,ILocalEmblemCompoundCatalog catalog,ICommandExecutor inner,Func<ushort,CancellationToken,ValueTask<LocalGuildCraftBuffs>>? buffs=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEmblemCompoundCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarCompoundStatus s,string? reason=null)=>new("LocalEmblemCompound",new LocalEmblemCompoundOutcome(s,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarCompoundStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))return Reject(LocalAvatarCompoundStatus.Rejected,"Compound requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalEmblemCompoundReplay>()?.Matches(account,assets,request)==true)
                return Reject(LocalAvatarCompoundStatus.Replay);
            var guild=buffs is not null?await buffs(account.Selected!.Id,token):default;
            var plan=LocalEmblemCompoundRules.Plan(account,assets,request,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),RandomNumberGenerator.GetInt32(int.MaxValue),guild.EmblemTier);
            var write=await store.PrepareEmblemCompoundAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var proposed=write.ProposedAssets;
                var success=new CommandEffect("LocalEmblemCompound",new LocalEmblemCompoundOutcome(LocalAvatarCompoundStatus.Used,next,proposed,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,proposed.Revision,proposed.AccountRevision),Rewards:plan.Rewards));
                return new("LocalEmblemCompound",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarCompoundStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarCompoundStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarCompoundStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarCompoundStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarCompoundStatus.Rejected,"Emblem compound exceeds native bounds");}
    }
}
