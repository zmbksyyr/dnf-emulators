namespace Serve100.Game;

/// <summary>公会大厅设施。原生 N1818/N1819 每行是设施 ID、等级、升级截止、契约截止四个 U32。</summary>
public sealed class LocalGuildFacility
{
    public uint NpcId { get; set; }
    public byte Level { get; set; } = 1;
    public uint UpgradeEndsAt { get; set; }
    public uint ContractEndsAt { get; set; }
}

public sealed class LocalGuildBenefitEntry
{
    public uint BenefitId { get; set; }
    public short CountOrValue { get; set; }
    public uint ExpireAt { get; set; }
    /// <summary>精炼的时空石：本周次数在这个时间（周四 06:00）重置。</summary>
    public long ResetAt { get; set; }
}
/// <summary>制作完成、等角色在城镇时用邮件发出的产物。</summary>
public sealed class LocalGuildDelivery
{
    public Guid Key { get; set; }
    public uint Item { get; set; }
    public uint Count { get; set; }
}

public sealed record LocalGuildBenefitSpec(uint BenefitId,uint NpcId,byte RequiredNpcLevel,bool IsCommon,string Kind,
    uint PublicFundsCost,uint GuildCoinCost,uint GoldCost,uint DurationMinutes,short Value,uint OutputItemId=0,uint OutputCount=0);

/// <summary>
/// 100 版公会大厅规则。等级门槛、设施升级成本和契约档位取自客户端资源/110CN 对照实现，
/// 帧字段已由成品服实抓确认（见 Docs/Protocols/Guild.md 的大厅设施节）。
/// </summary>
public static class LocalGuildHallRules
{
    public const uint GuardianStoneNpcId = 400001060, GuardianSpriteNpcId = 400001061,
        UpgradeMachineNpcId = 400001062, RefineFurnaceNpcId = 400001063,
        TrainerNpcId = 400001064, AlchemistNpcId = 400001065, WitchNpcId = 400001066, EngineerNpcId = 400001067;
    public const uint FacilityManage = 1u << 18;
    public const int MaxContractDays = 90;
    public const int CommonBenefitSlots = 40, IndividualBenefitSlots = 50, TrainerBuffSlots = 16;
    public const uint PureCrystalItemId = 490013121;

    public static readonly uint[] FacilityIds =
    [
        GuardianStoneNpcId, GuardianSpriteNpcId, UpgradeMachineNpcId, RefineFurnaceNpcId,
        TrainerNpcId, AlchemistNpcId, WitchNpcId, EngineerNpcId
    ];

    // 每品阶（守护石等级-1）的最低累计经验；下标 0 为 Lv1 的起点。
    private static readonly uint[][] LevelStarts =
    [
        [0, 150000, 305250, 465934, 632241, 804370, 982523, 1166911, 1357753, 1555274],
        [0, 2394478, 3051465, 3731446, 4435226, 5163638, 5917545, 6697839, 7505443, 8341313],
        [0, 11892654, 14672886, 17550427, 20528681, 23611175, 26801556, 30103600, 33521215, 37058447],
        [0, 49139864, 57854958, 66875081, 76210908, 85873489, 95874260, 106225059, 116938135, 128026169],
        [0, 159298583, 179787752, 200994042, 222942552, 245659260, 269171053, 293505758, 318692178, 344760123]
    ];

    public static List<LocalGuildFacility> NewFacilities()
        => FacilityIds.Select(id => new LocalGuildFacility { NpcId = id }).ToList();
    public static bool IsContractNpc(uint npcId) => npcId is >= TrainerNpcId and <= EngineerNpcId;
    public static byte MaxLevel(uint npcId) => IsContractNpc(npcId) ? (byte)4 : (byte)5;
    public static bool IsFacility(uint npcId) => Array.IndexOf(FacilityIds, npcId) >= 0;
    public static bool IsCraftBenefit(LocalGuildBenefitSpec spec)
        => spec.Kind is "pure will crystal craft" or "purified teranium craft" or "crafting item";
    /// <summary>守护石生产纯粹的结晶体。生产中记为一行公共福利：产量、完成时间。</summary>
    public static bool IsCrystalCraft(uint benefitId)=>benefitId is 1004 or 1009 or 1014 or 1019 or 1024;
    public const uint MaxCrystal=5000;
    // etc/guildreform.etc [npc benefit info] 1001、1006、1011、1016、1021。
    public static uint FundsLimit(byte guardian)=>guardian switch
    {1=>1_000_000,2=>1_200_000,3=>1_500_000,4=>2_000_000,5=>3_000_000,_=>0};
    /// <summary>守护者的精炼时空石、炼金术师的药水：个人制作，做好后发邮件。</summary>
    public static bool IsPersonalCraft(uint benefitId)=>IsTeranium(benefitId)||benefitId is >=7001 and <=7005;
    public static bool IsTeranium(uint benefitId)=>benefitId is 2001 or 2003 or 2005 or 2007 or 2009;
    /// <summary>下一个周四 06:00（北京时间）。1970-01-01 就是周四。</summary>
    public static long NextThursday(long now)=>((now+7200)/604800+1)*604800-7200;
    public static bool IsTrainerBenefit(uint benefitId) => benefitId is >= 5001u and <= 5016u;

    public static readonly IReadOnlyDictionary<uint,LocalGuildBenefitSpec> BenefitSpecs=BuildBenefitSpecs();
    private static IReadOnlyDictionary<uint,LocalGuildBenefitSpec> BuildBenefitSpecs()
    {
        var specs=new Dictionary<uint,LocalGuildBenefitSpec>();
        void Add(LocalGuildBenefitSpec spec)=>specs[spec.BenefitId]=spec;
        // 110CN 对照表：制作类福利走 action4/5，不允许 action3 购买。
        uint[] gsIds=[1004,1009,1014,1019,1024],gsFunds=[10_000,30_000,50_000,100_000,200_000],gsYield=[1,3,5,7,10];
        for(int i=0;i<5;i++)Add(new(gsIds[i],GuardianStoneNpcId,(byte)(i+1),true,"pure will crystal craft",gsFunds[i],0,0,1440,checked((short)gsYield[i]),PureCrystalItemId,gsYield[i]));
        uint[] spIds=[2001,2003,2005,2007,2009],spYield=[4,6,8,12,16];
        for(int i=0;i<5;i++)Add(new(spIds[i],GuardianSpriteNpcId,(byte)(i+1),false,"purified teranium craft",0,400,0,1440,1,10158964,spYield[i]));
        uint[] upFunds=[30_000,60_000,100_000,150_000,200_000],upCoins=[200,400,600,800,1000];
        for(int i=0;i<5;i++)
        {
            Add(new((uint)(3001+i*2),UpgradeMachineNpcId,(byte)(i+1),true,"equip upgrade buff",upFunds[i],0,0,180,checked((short)(i+1))));
            Add(new((uint)(3002+i*2),UpgradeMachineNpcId,(byte)(i+1),false,"equip upgrade buff",0,upCoins[i],0,30,checked((short)(i+1))));
            Add(new((uint)(4001+i*2),RefineFurnaceNpcId,(byte)(i+1),true,"equip upgrade separate buff",upFunds[i],0,0,180,checked((short)(i+1))));
            Add(new((uint)(4002+i*2),RefineFurnaceNpcId,(byte)(i+1),false,"equip upgrade separate buff",0,upCoins[i],0,30,checked((short)(i+1))));
        }
        uint[] trCoins=[200,400,600,1000],trGold=[300_000,500_000,800_000,1_500_000];
        for(int cat=0;cat<4;cat++)
        for(int lv=0;lv<4;lv++)
            Add(new((uint)(5001+cat*4+lv),TrainerNpcId,(byte)(lv+1),false,"training buff",0,trCoins[lv],trGold[lv],0,1));
        uint[] wiFunds=[60_000,100_000,150_000,200_000],wiCoins=[400,600,800,1000];
        for(int i=0;i<4;i++)
        {
            Add(new((uint)(6001+i*2),WitchNpcId,(byte)(i+1),true,"emblem compound buff",wiFunds[i],0,0,180,5));
            Add(new((uint)(6002+i*2),WitchNpcId,(byte)(i+1),false,"emblem compound buff",0,wiCoins[i],0,30,5));
            Add(new((uint)(8001+i*2),EngineerNpcId,(byte)(i+1),true,"equip amplify upgrade buff",wiFunds[i],0,0,180,checked((short)(i+2))));
            Add(new((uint)(8002+i*2),EngineerNpcId,(byte)(i+1),false,"equip amplify upgrade buff",0,wiCoins[i],0,30,checked((short)(i+2))));
        }
        byte[] alReq=[1,1,2,3,4];uint[] alCoins=[200,200,300,400,500],alGold=[100_000,100_000,150_000,300_000,500_000];
        for(int i=0;i<5;i++)Add(new((uint)(7001+i),AlchemistNpcId,alReq[i],false,"crafting item",0,alCoins[i],alGold[i],1440,30,(uint)(490013242+i),30));
        return specs;
    }

    public static (byte Class, byte Level) ClassAndLevel(byte guardianLevel, uint experience)
    {
        int cls = Math.Clamp(guardianLevel - 1, 0, 4);
        byte level = checked((byte)Math.Clamp(LevelStarts[cls].Count(v => v <= experience), 1, 10));
        return (checked((byte)cls), level);
    }

    public static string ClassName(byte cls) => cls switch
    {
        0 => "初级公会", 1 => "中级公会", 2 => "高级公会", 3 => "守护者公会", 4 => "征服者公会", _ => "公会"
    };

    public sealed record ContractOption(uint Days, uint PublicFundsCost);
    /// <summary>
    /// 100 客户端传的是选项序号：0=1 天、1=7 天、2=15 天（实抓选 7 天发 1、选 15 天发 2）。
    /// </summary>
    public static bool TryContractOption(byte npcLevel, uint choice, out ContractOption option)
    {
        uint days = choice switch { 0 => 1, 1 => 7, 2 => 15, _ => 0 };
        uint perDay = npcLevel switch { 1 => 3000, 2 => 6000, 3 => 10000, 4 => 15000, _ => 0 };
        option = new(days, checked(perDay * days));
        return days != 0 && perDay != 0;
    }

    public sealed record UpgradeTier(byte RequiredClass, byte RequiredLevel, uint PublicFunds, uint GuildCrystal, ushort Days);
    public static UpgradeTier? GetUpgradeTier(uint npcId, byte currentLevel)
    {
        if (!IsFacility(npcId) || currentLevel < 1 || currentLevel >= MaxLevel(npcId)) return null;
        if (IsContractNpc(npcId))
        {
            (uint funds, uint crystal, ushort days) = currentLevel switch
            {
                1 => (200_000u, 15u, (ushort)7),
                2 => (300_000u, 30u, (ushort)10),
                3 => (500_000u, 50u, (ushort)15),
                _ => (0u, 0u, (ushort)0)
            };
            byte reqClass = checked((byte)(currentLevel + 1));
            byte reqLevel = npcId switch
            {
                TrainerNpcId => 2,
                AlchemistNpcId => 1,
                WitchNpcId => currentLevel == 3 ? (byte)9 : (byte)10,
                EngineerNpcId => currentLevel == 3 ? (byte)7 : (byte)8,
                _ => 1
            };
            return new(reqClass, reqLevel, funds, crystal, days);
        }
        (uint nFunds, uint nCrystal, ushort nDays) = currentLevel switch
        {
            1 => (100_000u, 1u, (ushort)5),
            2 => (200_000u, 15u, (ushort)7),
            3 => (300_000u, 30u, (ushort)10),
            4 => (500_000u, 50u, (ushort)15),
            _ => (0u, 0u, (ushort)0)
        };
        if (npcId == GuardianStoneNpcId) return new(checked((byte)(currentLevel - 1)), 10, nFunds, nCrystal, nDays);
        byte requiredClass = currentLevel;
        byte requiredLevel = npcId switch
        {
            GuardianSpriteNpcId => 1,
            UpgradeMachineNpcId => 4,
            RefineFurnaceNpcId => currentLevel == 4 ? (byte)5 : (byte)6,
            _ => 1
        };
        return new(requiredClass, requiredLevel, nFunds, nCrystal, nDays);
    }
}
