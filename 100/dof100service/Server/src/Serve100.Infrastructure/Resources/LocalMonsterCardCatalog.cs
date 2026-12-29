using System.Collections.Concurrent;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalMonsterCardCatalog : ILocalMonsterCardCatalog,ILocalCardBindingCatalog
{
    private readonly PvfResourceProvider _provider;
    private readonly Lazy<IReadOnlyDictionary<long,string>> _index;
    private readonly ConcurrentDictionary<uint,LocalMonsterCard?> _cards=new();
    private readonly Dictionary<byte,int[]> _upgrade=[];
    public LocalMonsterCardCatalog(PvfResourceProvider provider,LocalPvfItemTemplates? items=null)
    {
        _provider=provider;
        _index=new(()=>provider.ReadCommerceIndex("stackable").Entries);
        var tables=new GiftResourceScript(provider.ReadText("etc/monstercardcontents.etc",1048576));
        _binders=new(ReadBinders);
        _binding=new(()=>ReadBinding(tables,items??new LocalPvfItemTemplates(provider)));
        foreach(var field in tables.Fields.Where(x=>x.Name=="upgrade info"))
        {
            var cells=GiftResourceScript.Integers(field.Value);
            if(cells.Length!=6||cells[0]>byte.MaxValue||cells.Skip(1).Any(x=>x>100)
                ||!_upgrade.TryAdd((byte)cells[0],cells.Skip(1).Select(x=>(int)x).ToArray()))
                throw new InvalidDataException("卡片升级概率表无效。");
        }
    }
    public int UpgradeChance(byte rarity,int count)=>count is >=1 and <=3&&_upgrade.TryGetValue(rarity,out var chances)?chances[count-1]:0;
    public LocalMonsterCard? Card(uint id)=>_cards.GetOrAdd(id,key=>
    {
        if(!_index.Value.TryGetValue(key,out var path))return null;
        string text=_provider.ReadText(path,1048576);
        var script=new GiftResourceScript(text);
        // 部分活动卡在卡片分类之后又声明 event，须保留此前的升级专用标志。
        var tags=script.Fields.Where(f=>f.Name=="item category").SelectMany(f=>f.Value.Split('`')).ToHashSet();
        if(!tags.Contains("monster card")||script.Section("stackable type")!="`[material expert job]` 1"
            ||script.Section("sub type")!="1"||!byte.TryParse(script.Section("rarity"),out var rarity))return null;
        bool special=tags.Contains("monster card only upgrade material");
        var levels=LocalEquipmentCraftCatalog.EnchantLevels(text);
        if(levels.Where((v,i)=>v!=i).Any()||special&&levels.Length!=1)return null;
        // 只有本版明确写明同品级及以下必成的专用材料可跨到低品级，其他专用材料仍限同品级。
        var usage=script.Section("explain")+script.Section("flavor text");
        bool lower=special&&usage.Contains("相同品级及以下的卡片升级时")&&usage.Contains("升级成功率为100%");
        return new(rarity,levels[^1],special,rarity<=3&&!special&&!tags.Contains("cannot bind"),lower);
    });
}
