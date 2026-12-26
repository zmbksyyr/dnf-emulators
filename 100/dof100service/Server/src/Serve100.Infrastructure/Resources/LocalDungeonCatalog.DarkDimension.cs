using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private LocalDungeonDefinition? DarkDungeon(uint id,byte difficulty,uint seed)
    {
        if(!LocalDarkDimension.Supported(id))return null;
        var dungeons=resources.ReadIndex("dungeon",Budget);
        var maps=resources.ReadIndex("map",Budget);
        var monsters=resources.ReadIndex("monster",Budget);
        string text=resources.ReadText(dungeons.Entries[id],Budget);
        bool trace=id==LocalDarkDimension.Trace;
        byte fixedDifficulty=checked((byte)Scalar(text,"designate dungeon difficulty",-1));
        if(difficulty!=0&&difficulty!=fixedDifficulty)return null;
        int count=Regex.Matches(text,@"(?im)^\[maze info\]\s*$").Count;
        if(count==0||fixedDifficulty!=(trace?1:4))throw new InvalidDataException("Invalid Dark Dimension DGN");
        // 专属图的展示掉落没有普通副本的五档难度开关，不能交给普通掉落解析器。
        text=Regex.Replace(text,@"(?s)\[difficulty dropitem list\].*?\[/difficulty dropitem list\]","");
        if(!trace)
        {
            // 庭院 1~5 省略全空第二排，16~20 部分末尾少一个 A。只补空格，不造通路。
            text=Regex.Replace(text,@"\[size\]\s*(\d+)\s+2\s*\[greed\]\s*[\x60]([A-P\s]+)[\x60]",m=>
            {
                int width=int.Parse(m.Groups[1].Value);
                string grid=Regex.Replace(m.Groups[2].Value,@"\s","");
                if(width is <4 or >7||grid.Length<width*2||grid.Length>width*4)
                    throw new InvalidDataException("Invalid courtyard grid");
                return $"[size]\n{width} 2\n[greed]\n\x60{grid.PadRight(width*4,'A')}\x60";
            });
        }
        var d=ParseDefinition(id,text,map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),
            code=>monsters.Entries.ContainsKey(code),(int)(seed%(uint)count),true);
        if(d is null||d.MinimumLevel!=100||!d.Rooms.Any(r=>r.X==d.BossX&&r.Y==d.BossY&&r.Monsters.Any(m=>m.Type==3)))
            throw new InvalidDataException("Dark Dimension boss missing");
        return d with {Difficulty=fixedDifficulty,PartyLimit=1,EntryFatigueCost=(ushort)(trace?8:id==LocalDarkDimension.First?20:0),
            RoomFatigueCost=0,UsesOrdinaryRewards=false,DisableClearReward=true,DisableDrops=true,
            UsesOrdinaryMonsterDrops=false,DisableExperience=true};
    }
}
