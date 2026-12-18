using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// 解析 PVF etc/linksystem/charactermanage.etc：
//   [point bonus]        三元组 低等级 高等级 点数（逐级贡献）
//   [manage level point] 等级阈值列表（第 1 项=1 级门槛）
//   [manage level max]   等级上限
//   [exp bonus]/[gold bonus] 成对表（当前 PVF 为空，保留解析）
//   [manage option]      成对表 等级 数值（面板加成）
internal sealed class LocalPvfAdventureGroupCatalog : ILocalAdventureGroupCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private readonly int[] _pointByLevel=new int[byte.MaxValue+1];
    private ImmutableArray<int> _thresholds=[];
    private ImmutableArray<int> _manageOptions=[];
    private bool _ready;

    public LocalPvfAdventureGroupCatalog(CommerceResourceTexts resources)=>_resources=resources;

    public int PointForLevel(byte level)
    {
        EnsureReady();
        return _pointByLevel[level];
    }

    public LocalAdventureGroupSummary Calculate(IEnumerable<byte> characterLevels)
    {
        ArgumentNullException.ThrowIfNull(characterLevels);
        EnsureReady();
        long total=0;
        foreach(byte level in characterLevels)total+=_pointByLevel[level];
        if(total>int.MaxValue)throw new InvalidDataException("Adventure group point exceeds its bound");
        return LocalAdventureGroupRules.Summarize((int)total,_thresholds,_manageOptions);
    }

    private void EnsureReady()
    {
        if(_ready)return;
        lock(_gate)
        {
            if(_ready)return;
            string text=_resources.Text("etc/linksystem/charactermanage.etc");
            ParsePointBonus(CommerceResourceTexts.Section(text,"point bonus"));
            var thresholds=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"manage level point"));
            if(thresholds.Length==0)throw new InvalidDataException("Adventure group thresholds are missing");
            _thresholds=[..thresholds.Select(v=>checked((int)v))];
            var options=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"manage option"));
            var list=new List<int>();
            for(int i=0;i+1<options.Length;i+=2)list.Add(checked((int)options[i+1]));
            _manageOptions=[..list];
            int maximum=(int)(CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"manage level max")).FirstOrDefault());
            if(maximum>0 && _thresholds.Length>maximum)
                _thresholds=_thresholds[..maximum];
            _ready=true;
        }
    }

    private void ParsePointBonus(string section)
    {
        var numbers=CommerceResourceTexts.Numbers(section);
        for(int i=0;i+2<numbers.Length;i+=3)
        {
            int minimum=checked((int)numbers[i]),maximum=checked((int)numbers[i+1]),point=checked((int)numbers[i+2]);
            if(minimum<=0 || maximum<minimum || maximum>byte.MaxValue || point<0)
                throw new InvalidDataException("Adventure group point bonus row is invalid");
            for(int level=minimum;level<=maximum;level++)_pointByLevel[level]=point;
        }
    }
}
