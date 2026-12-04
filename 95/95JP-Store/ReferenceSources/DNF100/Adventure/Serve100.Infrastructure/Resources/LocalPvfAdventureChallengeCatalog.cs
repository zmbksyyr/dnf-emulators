using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// 解析 PVF etc/adventurersystem/adventurechallenge.etc 的 [challenge list]。
// 每行 9 个 tab 分隔字段：Text, Goal, Image, ImageIndex, Kind, Flag, Id, Category, Type。
// 只取 Id(第7) / Category(第8) / Type(第9)，其余字段（图片、奖励）客户端本地也有。
internal sealed class LocalPvfAdventureChallengeCatalog : IAdventureChallengeCatalog
{
    private const string Path="etc/adventurersystem/adventurechallenge.etc";
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private ImmutableArray<LocalAdventureChallenge> _challenges=[];
    private bool _ready;

    public LocalPvfAdventureChallengeCatalog(CommerceResourceTexts resources)=>_resources=resources;

    public ImmutableArray<LocalAdventureChallenge> Challenges{get{EnsureReady();return _challenges;}}

    private void EnsureReady()
    {
        if(_ready)return;
        lock(_gate)
        {
            if(_ready)return;
            var text=_resources.Text(Path);
            var result=ImmutableArray.CreateBuilder<LocalAdventureChallenge>();
            var seen=new HashSet<ushort>();
            foreach(var raw in text.Replace("\r","").Split('\n'))
            {
                string line=raw.TrimEnd();
                if(!line.Contains("adv_tab_challenge_detail",StringComparison.Ordinal))continue;
                var parts=line.Split('\t',StringSplitOptions.RemoveEmptyEntries);
                if(parts.Length<9)continue;
                if(!ushort.TryParse(parts[6].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out ushort id)||id==0)continue;
                if(!ushort.TryParse(parts[7].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out ushort category)||category==0)continue;
                if(!byte.TryParse(parts[8].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out byte type))continue;
                if(type is <1 or >4)continue;
                if(!seen.Add(id))continue;
                result.Add(new LocalAdventureChallenge(id,category,type));
            }
            _challenges=result.ToImmutable();
            _ready=true;
        }
    }
}
