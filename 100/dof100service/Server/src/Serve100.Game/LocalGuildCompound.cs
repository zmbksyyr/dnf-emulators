using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>PVF-backed template preparation for the guild medal/guardian-gem compound rows.</summary>
public interface ILocalGuildCompoundCatalog
{
    void PrepareGuildCompound();
    LocalItemTemplate? GuildCompoundTemplate(uint templateId);
    int? GuildMedalRarity(uint templateId);
}

public static partial class LocalEquipmentCraftRules
{
    // CN100 etc/guilddungeoncompound.etc. Each row is grade/maximum inputs/per-input
    // historical rate. The accepted model always produces one item; terminal rows
    // only accept their two-item same-grade recipe.
    private static readonly (int Grade,int Max,int Rate)[] GemCompound=[(0,4,2000),(1,4,1500),(2,4,750),(3,2,0)];
    private static readonly (int Grade,int Max,int Rate)[] MedalCompound=[(0,4,2500),(1,4,2000),(2,4,1000),(3,4,500),(6,2,0)];
    private static readonly float[] MedalCoinWeight=[1f,2.2f,5.5f,10.5f,20f,15f,18.4f,20f];
    private static readonly int[] MedalFailure=
    [
        0,15000,28000,39000,48000,56000,62000,68000,73000,77000,
        80000,83000,86000,88000,90000,91000,93000,94000,95000,95000
    ];
    private const uint GuildCoin=LocalGuildFeeCommand.CoinItem;
    private const uint MedalFixed10=490026233, MedalTool=490026250;
    private const uint MedalGemBase=89999;

    public static int GuildCompoundGrade(uint templateId,bool gem)
    {
        if(gem)return templateId is >=90000 and <=90123 && templateId%10<=3?(int)(templateId%10):-1;
        return templateId switch
        {
            100380017 or >=100380021 and <=100380025=>0,
            100380018 or >=100380026 and <=100380030=>1,
            100380019 or >=100380031 and <=100380037=>2,
            100380020 or >=100380038 and <=100380050=>3,
            >=100380051 and <=100380063=>6,
            _=>-1
        };
    }

    public static ImmutableArray<uint> GuildCompoundCandidates(bool gem,int grade)
    {
        if(gem)
        {
            if(grade is <0 or >3)return [];
            var all=ImmutableArray.CreateBuilder<uint>(13);
            for(uint family=0;family<13;family++)all.Add(90000+family*10+(uint)grade);
            return all.MoveToImmutable();
        }
        return grade switch
        {
            0=>[100380017,100380021,100380022,100380023,100380024,100380025],
            1=>[100380018,100380026,100380027,100380028,100380029,100380030],
            2=>[100380019,100380031,100380032,100380033,100380034,100380035,100380036,100380037],
            3=>[100380020,100380038,100380039,100380040,100380041,100380042,100380043,100380044,100380045,100380046,100380047,100380048,100380049,100380050],
            6=>[100380051,100380052,100380053,100380054,100380055,100380056,100380057,100380058,100380059,100380060,100380061,100380062,100380063],
            _=>[]
        };
    }

    private static int? GuildCompoundResultGrade(bool gem,int grade,int count)
    {
        var rows=gem?GemCompound:MedalCompound;
        int at=Array.FindIndex(rows,row=>row.Grade==grade);
        if(at<0 || count<2 || count>rows[at].Max)return null;
        bool terminal=at==rows.Length-1 && rows[at].Rate==0 && rows[at].Max==2;
        return terminal?(count==2?grade:null):rows[at+1].Grade;
    }

    private static LocalEquipmentCraftPlan PlanMedalFeature(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,int draw,int rewardSeed)
    {
        var plan=command.Method switch
        {
            LocalEquipmentCraftMethod.MedalGem=>PlanMedalGem(account,before,command),
            LocalEquipmentCraftMethod.MedalUpgrade=>PlanMedalUpgrade(account,before,command,catalog,draw),
            LocalEquipmentCraftMethod.GuildCompoundGem or LocalEquipmentCraftMethod.GuildCompoundMedal
                =>PlanGuildCompound(account,before,command,catalog,draw,rewardSeed),
            _=>throw new InvalidDataException("Unsupported medal operation")
        };
        // EquipmentCraftExecutor persists one frozen receipt and re-runs this plan on
        // commit. Medal operations have no ordinary upgrade quote; a zero quote keeps
        // the receipt shape and carries the exact random draw/result seed.
        Guid anchor=command.Method switch
        {
            LocalEquipmentCraftMethod.MedalGem=>LocalItemRules.All(before).Single(row=>row.Location==3&&row.Slot==32).InstanceId,
            LocalEquipmentCraftMethod.MedalUpgrade=>LocalItemRules.All(before).Single(row=>row.Location==LocalMedalInventory.Location&&row.Slot==command.Slot).InstanceId,
            _=>LocalItemRules.All(before).Single(row=>row.Location==LocalMedalInventory.Location&&row.Slot==command.CompoundSlots[0]).InstanceId
        };
        var input=new LocalEquipmentCraftInput(command,anchor,draw,new LocalEquipmentCraftQuote(0,0,0,0,0,0,ImmutableDictionary<uint,uint>.Empty),"","")
            {RewardSeed=rewardSeed};
        string key=Key(before);
        var next=plan.Assets with {Receipts=plan.Assets.Receipts.Add(key,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(plan.Result)))};
        return plan with {Assets=next};
    }

    private static LocalEquipmentCraftPlan PlanMedalGem(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command)
    {
        if(command.List!=LocalMedalInventory.Location || command.ProtectionSlot!=-1 || command.RawMethod!=0
            || command.GemTemplate==0 || command.MaterialSlot is <(short)LocalMedalInventory.FirstGemSlot or >(short)LocalMedalInventory.LastGemSlot)
            throw new InvalidDataException("Guardian gem embed request is malformed");
        int socket=command.Slot;
        if(socket>3)throw new InvalidDataException("Guardian gem socket index is outside the four medal sockets");
        var inventory=LocalItemRules.All(before).ToList();
        var worn=inventory.Where(row=>row.Location==3 && row.Slot==32).ToArray();
        if(worn.Length!=1)throw new InvalidDataException("Guardian gem embed requires one worn medal");
        var target=worn[0];
        if(target.Template.TemplateId!=command.TemplateId || !LocalMedalInventory.IsMedal(target.Template)
            || target.Count!=1 || target.Raw119.Length!=119 || target.Attributes.PinnedForSort)
            throw new InvalidDataException("Guardian gem embed target is not the requested worn medal");
        var source=inventory.SingleOrDefault(row=>row.Location==LocalMedalInventory.Location && row.Slot==command.MaterialSlot);
        if(source is null || source.Template.TemplateId!=command.GemTemplate || !LocalMedalInventory.IsGem(source.Template)
            || source.Count==0 || source.Attributes.PinnedForSort)
            throw new InvalidDataException("Guardian gem source is not the requested dedicated gem stack");
        var raw=target.Raw119.ToArray();
        ushort encoded=checked((ushort)(source.Template.TemplateId-MedalGemBase));
        if(BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(101+socket*2,2))==encoded)
            throw new InvalidDataException("This guardian gem is already in the selected socket");
        uint family=source.Template.TemplateId/10;
        for(int i=0;i<4;i++)
        {
            if(i==socket)continue;
            ushort old=BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(101+i*2,2));
            if(old>0 && (old+MedalGemBase)/10==family)
                throw new InvalidDataException("Guardian gem shares the same attribute as another socket");
        }
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(101+socket*2,2),encoded);
        inventory[inventory.IndexOf(target)]=target with {Raw119=raw.ToImmutableArray()};
        var debits=ImmutableArray.Create(new LocalAssetDebit(source.InstanceId,1,source));
        var next=LocalAssetMutations.PlanChange(account,LocalItemRules.WithItems(before,inventory),debits,[],new());
        return new(next,new LocalEquipmentCraftResult(true,0,0,0,checked((short)source.Slot),source.Count-1,source.Template.TemplateId));
    }

    private static LocalEquipmentCraftPlan PlanMedalUpgrade(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,int draw)
    {
        if(command.List!=LocalMedalInventory.Location || command.RawMethod!=0 || command.Mode!=0
            || command.ProtectionSlot!=-1 || command.Slot>LocalMedalInventory.LastSlot || command.TemplateId==0
            || command.MaterialSlot<0)throw new InvalidDataException("Medal upgrade request is malformed");
        var inventory=LocalItemRules.All(before).ToList();
        var target=inventory.SingleOrDefault(row=>row.Location==LocalMedalInventory.Location && row.Slot==command.Slot);
        if(target is null || target.Template.TemplateId!=command.TemplateId || !LocalMedalInventory.IsMedal(target.Template)
            || target.Count!=1 || target.Raw119.Length!=119 || target.Attributes.PinnedForSort
            || target.Attributes.Reinforcement!=target.Raw119[10] || target.Attributes.Reinforcement>20)
            throw new InvalidDataException("Medal upgrade target is not the requested unmodified medal");
        var material=inventory.SingleOrDefault(row=>row.Location==0 && row.Slot==command.MaterialSlot);
        if(material is null || material.Count==0 || material.Template.Kind!=LocalItemKind.Stackable || material.Attributes.PinnedForSort)
            throw new InvalidDataException("Medal upgrade material is absent or unavailable");
        int level=target.Attributes.Reinforcement;
        uint tool=material.Template.TemplateId;
        bool paid=tool==GuildCoin;
        bool fixedLevel=tool==MedalFixed10;
        if(!paid && tool is not (MedalFixed10 or MedalTool))
            throw new InvalidDataException("Medal upgrade requires a guild coin, portable tool or fixed +10 ticket");
        if(fixedLevel ? level==10 : level>=MedalFailure.Length)
            throw new InvalidDataException("Medal upgrade level does not accept this material");
        var payment=new List<LocalAssetDebit>();
        if(paid)
        {
            if(catalog is not ILocalGuildCompoundCatalog compound || compound.GuildMedalRarity(target.Template.TemplateId) is not int rarity
                ||(uint)rarity>=MedalCoinWeight.Length)
                throw new InvalidDataException("Medal rarity is outside the guild coin table");
            uint remaining=(uint)((level+1)*MedalCoinWeight[rarity]);
            foreach(var part in inventory.Where(row=>row.Location==0 && row.Template.TemplateId==tool && row.Count>0)
                .OrderBy(row=>row.Slot==command.MaterialSlot?0:1).ThenBy(row=>row.Slot))
            {
                if(payment.Count==0 && part.Slot!=command.MaterialSlot)
                    throw new InvalidDataException("Guild coin payment must start from the requested stack");
                if(part.Attributes.PinnedForSort)continue;
                uint take=Math.Min(part.Count,remaining);
                payment.Add(new(part.InstanceId,take,part));remaining-=take;
                if(remaining==0)break;
            }
            if(remaining!=0)throw new InvalidDataException("Guild coin balance is insufficient for the next medal level");
        }
        else payment.Add(new(material.InstanceId,1,material));
        bool success=fixedLevel || draw>=MedalFailure[level];
        byte result=success?(byte)0:level<7?(byte)1:level<10?(byte)2:(byte)3;
        int nextLevel=result switch {0=>fixedLevel?10:level+1,1=>level,2=>level-3,_=>0};
        LocalAssetsSnapshot next;
        if(result==3)
        {
            payment.Add(new(target.InstanceId,1,target));
            next=LocalAssetMutations.PlanChange(account,before,payment.ToImmutableArray(),[],new());
        }
        else
        {
            var raw=target.Raw119.ToArray();raw[10]=checked((byte)nextLevel);
            inventory[inventory.IndexOf(target)]=target with {Attributes=target.Attributes with {Reinforcement=(byte)nextLevel},Raw119=raw.ToImmutableArray()};
            next=LocalAssetMutations.PlanChange(account,LocalItemRules.WithItems(before,inventory),payment.ToImmutableArray(),[],new());
        }
        uint left=next.Items.Where(row=>row.Location==0 && row.Slot==command.MaterialSlot && row.Template.TemplateId==tool)
            .Select(row=>row.Count).FirstOrDefault();
        return new(next,new LocalEquipmentCraftResult(success,(byte)level,(byte)nextLevel,result,command.MaterialSlot,left,tool));
    }

    private static LocalEquipmentCraftPlan PlanGuildCompound(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,int draw,int rewardSeed)
    {
        bool gem=command.Method==LocalEquipmentCraftMethod.GuildCompoundGem;
        if(command.CompoundSlots.IsDefault || command.CompoundCount is <2 or >4
            || command.CompoundCount!=command.CompoundSlots.Length || command.CompoundGrade>6)
            throw new InvalidDataException("Guild compound request is malformed");
        int count=command.CompoundCount,grade=command.CompoundGrade;
        int resultGrade=GuildCompoundResultGrade(gem,grade,count)
            ??throw new InvalidDataException("Guild compound grade and material count have no recipe");
        if(catalog is not ILocalGuildCompoundCatalog templates)
            throw new InvalidDataException("Guild compound PVF template catalog is unavailable");
        templates.PrepareGuildCompound();
        var inventory=LocalItemRules.All(before);
        var needed=new Dictionary<ushort,int>();
        foreach(ushort slot in command.CompoundSlots)
        {
            if(gem ? slot is <LocalMedalInventory.FirstGemSlot or >LocalMedalInventory.LastGemSlot
                : slot>LocalMedalInventory.LastSlot)throw new InvalidDataException("Guild compound slot is outside its list38 page");
            needed[slot]=needed.GetValueOrDefault(slot)+1;
        }
        if(!gem && needed.Values.Any(amount=>amount!=1))
            throw new InvalidDataException("Medal compound requires distinct single-item slots");
        var inputs=new List<uint>(count);
        foreach(ushort slot in command.CompoundSlots)
        {
            var row=inventory.SingleOrDefault(item=>item.Location==LocalMedalInventory.Location && item.Slot==slot)
                ??throw new InvalidDataException("Guild compound material slot is empty");
            int own=GuildCompoundGrade(row.Template.TemplateId,gem);
            // 配方表之外的勋章按 PVF 稀有度归档。
            if(own<0&&!gem)own=templates.GuildMedalRarity(row.Template.TemplateId)??-1;
            if(own!=grade || row.Raw119.Length!=119
                || row.Attributes.PinnedForSort || row.Raw119[10]!=0 || row.Attributes.Reinforcement!=0
                || !gem && (row.Raw119.AsSpan(101,8).IndexOfAnyExcept((byte)0)>=0))
                throw new InvalidDataException("Guild compound material grade, enhancement, sockets or lock is ineligible");
            inputs.Add(row.Template.TemplateId);
        }
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>(needed.Count);
        foreach(var pair in needed.OrderBy(pair=>pair.Key))
        {
            var row=inventory.Single(item=>item.Location==LocalMedalInventory.Location && item.Slot==pair.Key);
            if(row.Count<(uint)pair.Value || gem && row.Template.Kind!=LocalItemKind.Stackable
                || !gem && row.Count!=1)throw new InvalidDataException("Guild compound source quantity is insufficient");
            debits.Add(new(row.InstanceId,(uint)pair.Value,row));
        }
        uint produced;
        if(gem && count==4 && inputs.All(id=>id==inputs[0]))produced=checked(inputs[0]+1);
        else
        {
            var pool=GuildCompoundCandidates(gem,resultGrade);
            if(pool.IsEmpty)throw new InvalidDataException("Guild compound result pool is empty");
            produced=pool[(int)((uint)draw%(uint)pool.Length)];
        }
        if(GuildCompoundGrade(produced,gem)!=resultGrade)
            throw new InvalidDataException("Guild compound result grade differs from its recipe");
        var template=templates.GuildCompoundTemplate(produced)
            ??throw new InvalidDataException("Guild compound result template is unavailable");
        if((gem?LocalMedalInventory.IsGem(template):LocalMedalInventory.IsMedal(template))!=true)
            throw new InvalidDataException("Guild compound result template has the wrong family");
        uint quality=1u+(uint)rewardSeed%999999998u;
        var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow,qualitySeed:quality);
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[grant],new());
        return new(next,new LocalEquipmentCraftResult(true,0,0,0,-1,0,0){ProducedTemplate=produced});
    }
}
