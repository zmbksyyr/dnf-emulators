using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public static class LocalCollectBoxCatalog
{
    public static LocalCollectBoxRules Load(PvfResourceProvider resources)
    {
        var effects=new Dictionary<int,LocalCollectBoxBonus>();
        foreach(string block in Blocks(resources.ReadText("localization/collectbox/collectboxbuffinfo.etc",1048576),"Enchant Info"))
        {
            int First(string tag)=>Integers(Section(block,tag)).FirstOrDefault();
            int index=Integers(block.Split('[')[0]).Single();
            effects.Add(index,new(First("physical attack"),First("equipment physical attack"),First("separate attack"),
                First("all elemental attack"),First("all elemental resistance"),First("fame value")));
        }
        var cells=new List<LocalCollectBoxCell>();
        foreach(string block in Blocks(resources.ReadText("localization/collectbox/collectboxinfo.etc",1048576),"Collect Box Info"))
        {
            byte group=checked((byte)Scalar(block,"Index",0));
            var grid=Integers(Section(block,"Item Position Info"));
            if(grid.Length<2||grid.Length!=2+2*grid[0]*grid[1])throw new InvalidDataException("Malformed collection grid");
            for(int i=2;i<grid.Length;i+=2)
            {
                if(grid[i]<=0)continue;
                if(!effects.TryGetValue(grid[i+1],out var effect))throw new InvalidDataException("Missing collection effect");
                cells.Add(new(group,(uint)grid[i],effect));
            }
        }
        return new(cells);
    }
}
