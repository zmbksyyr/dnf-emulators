using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog:ILocalBlackCrowToolsCatalog
{
    private readonly ConcurrentDictionary<uint,LocalBlackCrowTools> _blackCrowTools=[];
    public LocalBlackCrowTools? Tools(uint target)=>_blackCrowTools.GetValueOrDefault(target);
    public void PrepareTools(uint target)
    {
        PrepareBlackCrow([target],target);
        _blackCrowTools.GetOrAdd(target,ReadTools);
    }

    private LocalBlackCrowTools ReadTools(uint target)
    {
        static InvalidDataException Invalid()=>new("Invalid Black Crow transfer, selection or blessing table");
        if(BlackCrow(target) is not {Type:"change epic" or "spring festival"} rule||FindEquipment(target) is not {} equipment)
            throw Invalid();
        string config=_resources.Text("etc/changeability/changeability.etc");
        string table=CrowUnique(CrowBlocks(config,"info").Where(s=>CrowSection(s,"change ability type")==rule.Type));
        int[][] Rows(string tag)
        {
            var parts=CrowUnique(CrowBlocks(table,tag)).Split((char)96);
            return Enumerable.Range(1,parts.Length-1).Where(i=>parts[i-1]==equipment.EquipmentType)
                .Select(i=>CrowNumbers(parts[i])).ToArray();
        }
        if(Rows("transfer material item") is not [[1,0,>0 and var gold]])throw Invalid();
        LocalBlackCrowFee? select=null;
        if(rule.Type=="change epic")
        {
            if(Rows("select material item") is not [[2,>0 and var material,>0 and var count,0,>0 and var price]])throw Invalid();
            select=new((uint)material,(uint)count,price);
        }
        var blessings=ImmutableDictionary.CreateBuilder<uint,string>();
        foreach(var row in Rows("max ability material item"))
        {
            if(row is not [1,>0 and var id,1]||!LocalEquipmentCraftRules.BlackCrowVoucher((uint)id))throw Invalid();
            string path=_resources.Resolve("stackable",id);
            if(CommerceResourceTexts.Block(_resources.Text(path),"action type").Trim().Trim((char)96)!="[change to max ability]")
                throw Invalid();
            if(!blessings.TryAdd((uint)id,_resources.Hash(path)))throw Invalid();
        }
        if(blessings.Count==0)throw Invalid();
        return new(select,gold,blessings.ToImmutable());
    }
}
