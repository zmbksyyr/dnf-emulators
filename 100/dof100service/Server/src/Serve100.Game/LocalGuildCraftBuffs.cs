namespace Serve100.Game;

// 仅由公会服务在本次操作开始时取样。有效期内同种福利择高，徽章使用 PVF 表的配方档位。
public readonly record struct LocalGuildCraftBuffs(int Reinforce,int Amplify,int Forge,int EmblemTier)
{
    public static LocalGuildCraftBuffs Resolve(LocalGuild? guild,ushort actor,long now)
    {
        if(guild?.Member(actor) is not {} member)return default;
        int reinforce=0,amplify=0,forge=0,emblem=0;
        void Add(IEnumerable<LocalGuildBenefitEntry> rows,bool common)
        {
            foreach(var row in rows)
            {
                if(row.ExpireAt<=now||!LocalGuildHallRules.BenefitSpecs.TryGetValue(row.BenefitId,out var spec)
                    ||spec.IsCommon!=common)continue;
                switch(spec.NpcId)
                {
                    case LocalGuildHallRules.UpgradeMachineNpcId:reinforce=Math.Max(reinforce,spec.Value);break;
                    case LocalGuildHallRules.EngineerNpcId:amplify=Math.Max(amplify,spec.Value);break;
                    case LocalGuildHallRules.RefineFurnaceNpcId:forge=Math.Max(forge,spec.Value);break;
                    case LocalGuildHallRules.WitchNpcId:emblem=Math.Max(emblem,spec.RequiredNpcLevel);break;
                }
            }
        }
        Add(guild.CommonBenefits,true);Add(member.Benefits,false);
        return new(reinforce,amplify,forge,emblem);
    }
    public LocalEquipmentCraftQuote Apply(LocalEquipmentCraftQuote quote,LocalEquipmentCraftMethod method,byte current)
    {
        if(Reinforce is <0 or >5||Amplify is <0 or 1 or >5||Forge is <0 or >5||EmblemTier is <0 or >4)
            throw new InvalidDataException("Guild craft benefits exceed the hall table");
        int percent=method switch
        {
            LocalEquipmentCraftMethod.Reinforce when current<=10=>Reinforce,
            LocalEquipmentCraftMethod.Amplify when current<=7=>Amplify,
            LocalEquipmentCraftMethod.Forge when current<=5=>Forge,
            _=>0
        };
        if(percent==0||quote.FailureWeight is <0 or >100000)return quote;
        return quote with {FailureWeight=Math.Max(0,quote.FailureWeight-percent*1000)};
    }
}
