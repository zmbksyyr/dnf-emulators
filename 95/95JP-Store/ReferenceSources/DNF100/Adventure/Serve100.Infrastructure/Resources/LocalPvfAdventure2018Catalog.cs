using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// 解析 PVF etc/adventurersystem/adventurersystem2018.etc（新版冒险团，1395 面板用）。
//   [max adventure level]  等级上限（本服为 40）
//   [adventure exp rate]   经验倍率（满级角色折算用，本服为 0.3）
//   [adventure exp table]  成对：等级 \`累计经验\`（1 级=0；升到 N 级所需累计值）
//   [attribute list]       属性加成（结构复杂，暂不解析）
// 全部实时读 PVF，代码里不抄任何数值。
internal sealed class LocalPvfAdventure2018Catalog : IAdventure2018Catalog
{
    private const string Path="etc/adventurersystem/adventurersystem2018.etc";
    // 角色卡"熟练度"的真实来源：荣誉等级（1..59，[maxexp on maxlevel]=589999999）。
    private const string HonorPath="etc/honorlevel.etc";
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private byte _maximumLevel;
    private float _rate;
    private ulong[] _thresholds=[];
    private byte _honorMaximumLevel=1;
    private ulong _honorMaximumExperience;
    private ulong[] _honorThresholds=[];
    private bool _ready;

    public LocalPvfAdventure2018Catalog(CommerceResourceTexts resources)=>_resources=resources;

    public byte MaximumLevel{get{EnsureReady();return _maximumLevel;}}
    public float ExperienceRate{get{EnsureReady();return _rate;}}
    public byte HonorMaximumLevel{get{EnsureReady();return _honorMaximumLevel;}}
    public ulong HonorMaximumExperience{get{EnsureReady();return _honorMaximumExperience;}}

    public ulong HonorThresholdFor(byte level)
    {
        EnsureReady();
        return level>=1 && level<_honorThresholds.Length?_honorThresholds[level]:0UL;
    }

    public ulong ThresholdAfter(byte level)
    {
        EnsureReady();
        int index=level+1;
        return index>=1 && index<_thresholds.Length?_thresholds[index]:0UL;
    }

    public bool IsValid(byte level,ulong experience)
    {
        EnsureReady();
        if(level<1 || level>_maximumLevel)return false;
        if(level==_maximumLevel)return experience==0;
        ulong threshold=ThresholdAfter(level);
        return threshold==0 || experience<threshold;
    }

    private void EnsureReady()
    {
        if(_ready)return;
        lock(_gate)
        {
            if(_ready)return;
            string text=_resources.Text(Path);
            int maximum=(int)CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"max adventure level")).FirstOrDefault();
            if(maximum<1 || maximum>byte.MaxValue)
                throw new InvalidDataException("adventurersystem2018: max adventure level is invalid");
            float rate=(float)CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"adventure exp rate")).FirstOrDefault();
            if(!float.IsFinite(rate) || rate<0f)
                throw new InvalidDataException("adventurersystem2018: adventure exp rate is invalid");

            var table=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"adventure exp table"));
            if(table.Length<2 || table.Length%2!=0)
                throw new InvalidDataException("adventurersystem2018: adventure exp table is invalid");
            var thresholds=new ulong[table.Length/2+2];
            for(int i=0;i+1<table.Length;i+=2)
            {
                int level=(int)table[i];
                if(level<1 || level>byte.MaxValue)
                    throw new InvalidDataException("adventurersystem2018: exp table level is invalid");
                if(table[i+1]<0)
                    throw new InvalidDataException("adventurersystem2018: exp table value is negative");
                thresholds[level]=(ulong)table[i+1];
            }
            if(thresholds.Length<=maximum)
                throw new InvalidDataException("adventurersystem2018: exp table does not cover max level");

            _maximumLevel=(byte)maximum;
            _rate=rate;
            _thresholds=thresholds;
            ParseHonor();
            _ready=true;
        }
    }

    // etc/honorlevel.etc：6 个 [grade] 块，每块尾部是 (等级, 累计经验) 对（1..59，每级 +10000000），
    // [maxexp on maxlevel] 是硬上限（589999999）。解析失败时回退到"59 级、每级 +1000 万"并与本 PVF 一致，
    // 同时把 WARN 写进 runtime/logs/arad-honorlevel.txt；无论如何都不影响冒险团主表。
    private void ParseHonor()
    {
        try
        {
            string text=_resources.Text(HonorPath).Replace("\r","");
            var levels=new SortedDictionary<int,ulong>();
            var current=new List<double>();
            bool inGrade=false;
            foreach(string raw in text.Split('\n'))
            {
                string line=raw.Trim();
                if(line.Length==0)continue;
                if(line.Equals("[grade]",StringComparison.OrdinalIgnoreCase)){inGrade=true;current.Clear();continue;}
                if(line.Equals("[/grade]",StringComparison.OrdinalIgnoreCase))
                {
                    inGrade=false;
                    CollectHonorPairs(current,levels);
                    current.Clear();
                    continue;
                }
                if(!inGrade)continue;
                current.AddRange(CommerceResourceTexts.Numbers(line));
            }
            if(levels.Count==0)
            {
                ApplyHonorFallback("etc/honorlevel.etc 未解析到 [grade] 数据");
                return;
            }
            int maximumLevel=levels.Keys.Max();
            var honorThresholds=new ulong[maximumLevel+1];
            foreach(KeyValuePair<int,ulong> pair in levels)
            {
                if(pair.Key>=1&&pair.Key<=maximumLevel)honorThresholds[pair.Key]=pair.Value;
            }
            ulong maximumExperience=(ulong)Math.Max(0d,CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"maxexp on maxlevel")).FirstOrDefault());
            _honorMaximumLevel=(byte)Math.Clamp(maximumLevel,1,byte.MaxValue);
            _honorMaximumExperience=maximumExperience;
            _honorThresholds=honorThresholds;
        }
        catch(Exception ex)
        {
            ApplyHonorFallback("etc/honorlevel.etc 解析失败: " + ex.Message);
        }
    }

    // 兜底：59 级、每级 +1000 万、硬顶 589999999（与本 PVF 实测完全一致），并落一条 WARN 便于线上排查。
    private void ApplyHonorFallback(string reason)
    {
        const int fallbackMaximumLevel=59;
        const ulong fallbackStep=10000000UL;
        var honorThresholds=new ulong[fallbackMaximumLevel+1];
        for(int level=2;level<=fallbackMaximumLevel;level++)honorThresholds[level]=(ulong)(level-1)*fallbackStep;
        _honorMaximumLevel=(byte)fallbackMaximumLevel;
        _honorMaximumExperience=(ulong)fallbackMaximumLevel*fallbackStep-1UL;
        _honorThresholds=honorThresholds;
        try
        {
            // 注意：本类有字段 Path，这里必须用 System.IO.Path。
            string directory=System.IO.Path.Combine(AppContext.BaseDirectory,"runtime","logs");
            Directory.CreateDirectory(directory);
            File.AppendAllText(System.IO.Path.Combine(directory,"arad-honorlevel.txt"),DateTimeOffset.UtcNow.ToString("O")+" WARN "+reason+Environment.NewLine);
        }
        catch(Exception)
        {
        }
    }

    // 块里除了 (等级, 经验) 对，前面还有 grade 序号和图片索引（甚至 ani 文件名里的数字），
    // 所以从尾部按"等级 -1 递减"配对，配对到 1 级即停。
    private static void CollectHonorPairs(List<double> numbers,SortedDictionary<int,ulong> sink)
    {
        int previous=0;
        for(int index=numbers.Count-2;index>=0;index-=2)
        {
            long level=(long)numbers[index];
            double experience=numbers[index+1];
            if(level<=0||experience<0d)break;
            if(previous!=0&&level!=previous-1)break;
            if(!sink.ContainsKey((int)level))sink[(int)level]=(ulong)experience;
            previous=(int)level;
            if(level==1)break;
        }
    }
}
