using System.Buffers.Binary;

namespace Serve100.Game;

/// <summary>本版 etc/famevalueinfo.etc 的装备融合与已应用遴选增量。</summary>
public static class LocalEquipmentFame
{
    public static int Bonus(IEnumerable<LocalItemAsset> worn)
    {
        int total=0,pants=0,ring=0,support=0,secondary=0;
        Span<byte> options=stackalloc byte[8];
        foreach(var item in worn.Where(i=>i.Location==3&&LocalItemRules.WearSlot(i)).DistinctBy(i=>i.Slot))
        {
            uint id=item.Template.TemplateId,material=item.Attributes.Amalgamation;
            if(item.Template.MinimumLevel==100&&item.Attributes.ChangeAbility!=0)
                total+=AppliedOption(item.Slot,id,item.Attributes.ChangeAbility,item.Attributes.Reinforcement);
            if(material==0||item.Template.MinimumLevel is 0 or >100||LocalAmalgamation.Group(id)!=0)continue;
            BinaryPrimitives.WriteUInt64LittleEndian(options,item.Attributes.FusionGrades);
            if(!LocalAmalgamation.Valid(material,options[..5]))continue;
            switch(LocalAmalgamation.Group(material))
            {
                case 1 or 3 when item.Slot==12&&item.Template.MinimumLevel==100&&LocalAmalgamation.Weapon(id)!=0:
                    // 两个词条独立。普通残香三档循环，协同残香每档连续六项。
                    int Tier(int option)=>material==10316033?(option-1)%3:(option-1)/6;
                    total+=Tier(options[0]) switch {0=>46,1=>61,_=>77};
                    secondary=Tier(options[1]) switch {0=>23,1=>31,_=>39};
                    break;
                case 2:
                    if(item.Slot==16&&SameTexture(id,material))pants=PantsSet(material);
                    if(item.Slot==21&&material is >=100322826 and <=100322830)ring=(int)material-100322825;
                    if(item.Slot==22&&material is >=100345352 and <=100345356)support=(int)material-100345351;
                    break;
                case 4 when OzmaSlot(material)==item.Slot:
                    if(item.Slot>=19||SameTexture(id,material))total+=116;
                    break;
            }
        }
        // 下装看戒指，戒指看辅助装备，辅助装备看下装。残香副词条只要求三部位齐全。
        if(pants!=0)total+=pants==ring?116:58;
        if(ring!=0)total+=ring==support?116:58;
        if(support!=0)total+=support==pants?116:58;
        if(pants!=0&&ring!=0&&support!=0)total+=secondary;
        return total;
    }

    private static bool SameTexture(uint id,uint material)
        =>LocalAmalgamation.Texture(material)>0&&LocalAmalgamation.Texture(material)==LocalAmalgamation.Texture(id);

    private static int PantsSet(uint id)=>id switch
    {
        100140564 or 100100843 or 100120738 or 100130752 or 100110796=>1,
        100140566 or 100100849 or 100120739 or 100130753 or 100110791=>2,
        100120733 or 100130754 or 100100848 or 100140565 or 100110797=>3,
        100140567 or 100100850 or 100120740 or 100130747 or 100110798=>4,
        100140559 or 100100851 or 100120741 or 100130755 or 100110799=>5,
        _=>0
    };

    // 调用前已通过 Group 的 85 项白名单。
    private static ushort OzmaSlot(uint material)=>material switch
    {
        <=400190157=>15,<=400240157=>18,<=400290163=>17,<=400300508=>19,_=>23
    };

    // 本版装备脚本 [change ability type]，包括 [import ability script] 指回原件的材质转换品。
    private static int AppliedOption(ushort slot,uint id,uint option,byte grade)
    {
        if(LocalLightOptions.Supports(slot,id))
        {
            uint active=LocalLightOptions.Active(option,grade);
            ReadOnlySpan<int> points=[0,54,71,91,0,9,12,15,0,6,8,10];
            return points[(byte)active]+points[4+(byte)(active>>8)]+points[8+(byte)(active>>16)];
        }
        bool epic=slot switch
        {
            12=>LocalAmalgamation.Weapon(id)==1&&id is not (>=404000086 and <=404040085),
            16=>id is 100100783 or >=100100792 and <=100100809 or 100110730 or >=100110739 and <=100110756
                or 100120676 or >=100120685 and <=100120702 or 100130688 or >=100130697 and <=100130714
                or 100140504 or >=100140513 and <=100140530,
            21=>id is >=100322713 and <=100322720,
            22=>id is >=100345240 and <=100345247,
            _=>false
        };
        if(epic&&option<=(slot==12?48u:24u))return ((option-1)%4) switch {0=>69,1=>83,2=>98,_=>116};
        bool synergy=slot switch
        {
            16=>id is >=100100907 and <=100100914 or >=100110861 and <=100110868 or >=100120794 and <=100120801
                or >=100130811 and <=100130818 or >=100140615 and <=100140622,
            21=>id is >=100323033 and <=100323040,
            22=>id is >=100345559 and <=100345566,
            _=>false
        };
        if(!synergy||option>25)return 0;
        return option switch {<=6=>69,<=12=>83,<=18=>98,_=>116};
    }

}

public static class LocalLightOptions
{
    // EQU 的三条 [change ability info] 分别无条件、[condition] remodel 6 和 7。
    // 只裁剪战斗和名望使用的副本，改造降级不丢失已抽出的后两条。
    public static uint Active(uint packed,byte grade)
    {
        if(packed>>24!=0||(byte)packed is <1 or >3||(byte)(packed>>8) is <1 or >3
            ||(byte)(packed>>16) is <1 or >3)return 0;
        return packed&(grade>=7?0xffffffu:grade>=6?0xffffu:0xffu);
    }

    // equipmentupgradesystem.etc 的 [upgrade item list] 第 5 组，按输出 EQU 部位分组。
    public static bool Supports(ushort slot,uint id)=>slot switch
    {
        12=>id is 101001013 or 101011185 or 101020947 or 101031055 or 101040724 or 102000778 or 102010826
            or 102020725 or 102030703 or 102040764 or 104000800 or 104010779 or 104020758 or 104030788 or 104040787
            or 106000750 or 106010767 or 106020814 or 106030847 or 106040722 or 108000741 or 108010724 or 108020628
            or 108030752 or 108040703 or 109000704 or 109010648 or 109030625 or 109040479 or 114000401 or 114010381
            or 114020272 or 114030272 or 116000291 or 116010266 or 116020268 or 116030303,
        14=>id is >=100051066 and <=100051087 or >=100060935 and <=100060956 or >=100070863 and <=100070884
            or >=100080891 and <=100080912 or >=100090680 and <=100090701,
        15=>id is >=100150901 and <=100150917 or >=100160825 and <=100160841 or >=100170794 and <=100170810
            or >=100180803 and <=100180819 or >=100190611 and <=100190627,
        16=>id is >=100100953 and <=100100972 or >=100110907 and <=100110926 or >=100120841 and <=100120860
            or >=100130857 and <=100130876 or >=100140661 and <=100140680,
        17=>id is >=100250905 and <=100250924 or >=100260879 and <=100260898 or >=100270804 and <=100270823
            or >=100280810 and <=100280829 or >=100290644 and <=100290663,
        18=>id is >=100200874 and <=100200889 or >=100210849 and <=100210864 or >=100220794 and <=100220809
            or >=100230805 and <=100230820 or >=100240616 and <=100240631,
        19=>id is >=100301459 and <=100301473,
        20=>id is >=100313172 and <=100313183 or 400310502,
        21=>id is >=100323058 and <=100323067,
        22=>id is >=100345584 and <=100345598 or 400340589,
        23=>id is >=100353726 and <=100353738,
        25=>id is >=100390640 and <=100390650,
        _=>false
    };
}
