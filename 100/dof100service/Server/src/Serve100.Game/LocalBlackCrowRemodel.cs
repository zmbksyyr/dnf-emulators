using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public interface ILocalBlackCrowRemodelCatalog
{
    void PrepareBlackCrow(IEnumerable<uint> worn,uint target);
    LocalBlackCrowRule? BlackCrow(uint target);
    void PrepareLight(uint source,uint output)=>throw new InvalidDataException("Light upgrade unavailable");
    LocalBlackCrowLight? Light(uint source)=>null;
}

public sealed record LocalBlackCrowFee(uint Material,uint Count,int Gold);
public sealed record LocalBlackCrowLight(LocalItemTemplate Source,LocalItemTemplate Output,LocalBlackCrowFee Fee,string Hash);
public sealed record LocalBlackCrowOption(int Group,int Tier,byte Id,int Weight);
public sealed record LocalBlackCrowRule(ImmutableArray<LocalBlackCrowOption> Options,LocalBlackCrowFee Normal,
    LocalBlackCrowFee Master,string Hash)
{
    public string Type {get;init;}="change epic";
    public ImmutableArray<int> Keys {get;init;}=[];
    public ImmutableArray<LocalBlackCrowOption> Second {get;init;}=[];
    public ImmutableArray<LocalBlackCrowOption> Third {get;init;}=[];
    public byte Roll(int draw)=>Roll(Options,draw);
    private static byte Roll(ImmutableArray<LocalBlackCrowOption> table,int draw)
    {
        if(draw is >=0 and <1_000_000)
            foreach(var row in table)if((draw-=row.Weight)<0)return row.Id;
        throw new InvalidDataException("Invalid Black Crow draw");
    }
    public uint RollPacked(int draw,int second,int third)=>Type=="remodel"
        ?Roll(draw)|((uint)Roll(Second,second)<<8)|((uint)Roll(Third,third)<<16):Roll(draw);
    public bool Valid(uint packed)=>Type=="remodel"
        ?packed>>24==0&&Options.Any(o=>o.Id==(byte)packed)&&Second.Any(o=>o.Id==(byte)(packed>>8))
            &&Third.Any(o=>o.Id==(byte)(packed>>16))
        :Options.Any(o=>o.Id==packed);
    public byte Maximum(uint current)=>checked((byte)MaximumPacked(current));
    public uint MaximumPacked(uint current)
    {
        if(Type=="remodel")throw new InvalidDataException("Light options have no master recipe");
        var option=Options.FirstOrDefault(o=>o.Id==current)??throw new InvalidDataException("No applied Black Crow ability");
        var best=Options.Where(o=>o.Group==option.Group).MaxBy(o=>o.Tier)!;
        return best.Tier>option.Tier?best.Id:throw new InvalidDataException("Black Crow ability is already at maximum");
    }
}

public static partial class LocalEquipmentCraftRules
{
    // C1855 只回显槽和模板。候选来自上一次已提交的 C1854 费用回执。
    public const byte BlackCrowLightUpgrade=254;
    internal const byte BlackCrowAccept=255;
    private static LocalEquipmentCraftPlan PlanBlackCrow(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,int draw)
    {
        var inventory=LocalItemRules.All(before);
        bool upgrade=command.Mode==BlackCrowLightUpgrade;
        bool light=upgrade||command.Mode==2;
        if(catalog is not ILocalBlackCrowRemodelCatalog options
            ||options.BlackCrow(upgrade?command.BlackCrowOutput:command.TemplateId) is not {} rule
            ||light!=(rule.Type=="remodel")||!upgrade&&(command.BlackCrowOutput!=0||command.Selection!=-1)
            ||!light&&(command.List!=3||command.Slot is not (12 or 16 or 21 or 22)||command.Mode is not (0 or 1 or BlackCrowAccept)
                ||command.BlackCrowSecondDraw!=0||command.BlackCrowThirdDraw!=0))
            throw new InvalidDataException("Missing Black Crow equipment definition");
        if(!light)foreach(ushort slot in LocalItemRules.OrdinaryWearSlots)
        {
            if(slot is 13 or 32)continue;
            var item=inventory.SingleOrDefault(i=>i.Location==3&&i.Slot==slot);
            if(item==null||catalog.FindEquipment(item.Template.TemplateId) is not {MinimumLevel:100,Rarity:4 or 6 or 7} equ
                ||equ.TargetEquipmentSlot!=slot||equ.ResourceHash!=item.Template.ResourceHash)
                throw new InvalidDataException("Black Crow requires a complete level 100 set");
        }
        var target=inventory.SingleOrDefault(i=>i.Location==command.List&&i.Slot==command.Slot);
        if(target is not {Count:1}||target.InstanceId==Guid.Empty||target.Template.TemplateId!=command.TemplateId
            ||target.Attributes.Locked||target.Attributes.ExpiresAt!=null||target.Attributes.PendingChangeAbility!=0
            ||catalog.FindEquipment(command.TemplateId) is not {MinimumLevel:100,Rarity:4} definition
            ||definition.TargetEquipmentSlot!=target.Template.WornSlot||definition.ResourceHash!=target.Template.ResourceHash)
            throw new InvalidDataException("Black Crow target changed, locked, temporary or unsupported");
        uint old=target.Attributes.ChangeAbility;
        if(old!=0&&!rule.Valid(old))throw new InvalidDataException("Invalid existing Black Crow option");
        LocalBlackCrowFee fee;
        uint option;
        LocalItemTemplate output=target.Template;
        string recipeHash="";
        if(light)
        {
            var a=target.Attributes;
            if(account.Selected is not {Level:>=100,Town:85,Area:1}
                ||command.List is not (0 or 3)||command.List==0&&(command.Slot is <9 or >64||!LocalItemQuickSlots.OpenInventory(target,before))
                ||command.List==3&&command.Slot!=target.Template.WornSlot
                ||target.Template.WornSlot is not (12 or >=14 and <=23 or 25)
                ||!Remodelable(target)||a.Forge!=0||a.AmplificationType!=0||a.AmplificationValue!=0||a.Reinforcement>31
                ||upgrade!=(old==0))
                throw new InvalidDataException("Invalid light altar, item or applied options");
            fee=rule.Normal;
            if(upgrade)
            {
                if(command.List!=0||command.Selection!=a.Reinforcement||options.Light(command.TemplateId) is not {} recipe
                    ||recipe.Output.TemplateId!=command.BlackCrowOutput||KeepAcquisition(recipe.Source)!=target.Template
                    ||recipe.Output.TemplateId==command.TemplateId||recipe.Output.Kind!=target.Template.Kind
                    ||recipe.Output.WornSlot!=target.Template.WornSlot||recipe.Output.MinimumLevel!=100
                    ||recipe.Output.MaximumDurability<a.Durability
                    ||catalog.FindEquipment(command.BlackCrowOutput) is not {MinimumLevel:100,Rarity:4} dest
                    ||dest.ResourceHash!=recipe.Output.ResourceHash||dest.TargetEquipmentSlot!=definition.TargetEquipmentSlot)
                    throw new InvalidDataException("Light upgrade recipe or level changed");
                // 同一 EQU 从礼包、GM 或普通装备目录进入时，获得途径与初始封装标记不同。
                // 光影升级原位换模板，保留这两个实例标记，当前封装仍由原属性和核心的 +13 决定。
                LocalItemTemplate KeepAcquisition(LocalItemTemplate template)=>template with
                    {PvfGiftItem=target.Template.PvfGiftItem,InitialSealed=target.Template.InitialSealed};
                output=KeepAcquisition(recipe.Output);
                fee=recipe.Fee;
                recipeHash=recipe.Hash;
            }
            if(a.Amalgamation!=0||a.FusionSource!=null||a.FusionGrades!=0)
            {
                var fusion=FusionSource(target);
                if(fusion.Template.TemplateId!=a.Amalgamation
                    ||!LocalAmalgamation.Valid(a.Amalgamation,BitConverter.GetBytes(a.FusionGrades)[..5])
                    ||!LocalAmalgamation.Match(target.Template,fusion.Template,4)||!LocalAmalgamation.Match(output,fusion.Template,4))
                    throw new InvalidDataException("Incompatible light upgrade fusion");
            }
            option=rule.RollPacked(draw,command.BlackCrowSecondDraw,command.BlackCrowThirdDraw);
        }
        else if(command.Mode==BlackCrowAccept)
        {
            long revision=command.BlackCrowPreviewRevision;
            string prior=$"{Prefix}{before.CharacterId}:{revision}";
            if(revision<=0||revision>before.Revision||!before.Receipts.TryGetValue(prior,out var paid)
                ||JsonSerializer.Deserialize<LocalEquipmentCraftInput>(paid.Input) is not
                    {Command:{Method:LocalEquipmentCraftMethod.BlackCrowRemodel,Mode:0,List:3}} input
                ||input.InstanceId!=target.InstanceId||input.Command.Slot!=command.Slot||input.Command.TemplateId!=command.TemplateId
                ||input.SourceHash!=target.Template.ResourceHash||input.Quote.ResourceHash!=rule.Hash||input.Draw!=draw
                ||JsonSerializer.Deserialize<LocalEquipmentCraftResult>(paid.Result) is not {Succeeded:true} preview
                ||preview.PreviousLevel!=old||preview.BlackCrowOption!=rule.Roll(draw))
                throw new InvalidDataException("Black Crow preview has expired");
            option=preview.BlackCrowOption;
            fee=new(0,0,0);
        }
        else
        {
            option=command.Mode==0?rule.Roll(draw):rule.MaximumPacked(old);
            fee=command.Mode==0?rule.Normal:rule.Master;
        }
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        uint left=fee.Count;
        foreach(var item in inventory.Where(i=>i.Location==0&&i.Template.Kind==LocalItemKind.Stackable
            &&i.Template.TemplateId==fee.Material&&!i.Attributes.Locked&&i.Attributes.ExpiresAt==null).OrderBy(i=>i.Slot))
        {
            uint take=Math.Min(left,item.Count);
            debits.Add(new(item.InstanceId,take,item));
            if((left-=take)==0)break;
        }
        if(left!=0)throw new InvalidDataException("Insufficient Black Crow materials");
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(Gold:-fee.Gold));
        if(command.Mode!=0)
        {
            var changed=target with {Template=output,Attributes=target.Attributes with {ChangeAbility=option}};
            LocalItemRules.Validate(changed,before);
            next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(i=>i.InstanceId==target.InstanceId?changed:i));
        }
        var quote=new LocalEquipmentCraftQuote(fee.Gold,fee.Material,fee.Count,0,0,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=rule.Hash};
        var frozen=new LocalEquipmentCraftInput(command,target.InstanceId,draw,quote,target.Template.ResourceHash,recipeHash);
        var result=new LocalEquipmentCraftResult(true,(byte)old,(byte)option,0,-1,0,fee.Material){BlackCrowOption=option};
        string key=Key(before);
        return new(next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(frozen),JsonSerializer.Serialize(result)))},result);
    }
}
