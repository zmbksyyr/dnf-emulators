using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static Task HellCapability()
    {
        foreach(var (first,last,expected) in new (string,string,bool)[]{
            ("","",false),("1","",true),("0","",false),("1","0",false),
            ("0","1",true),("-1","",true),("2","",true)})
        {
            static string Flag(string value)=>value.Length==0?"":"[hell dungeon]\n"+value+"\n";
            string text="[minimum required level]\n21\n[basis level]\n23\n"
                +Maze(100)+Flag(first)+Maze(200,101)+Flag(last);
            // The native destination remains the original dungeon resource,
            // not whichever maze currently owns the surrounding declarations.
            foreach(int maze in new[]{0,1})
            {
                var definition=LocalDungeonCatalog.ParseDefinition(14,text,_=>Room,_=>true,maze)!;
                Check.Equal(expected,definition.HellDungeon);Check.Equal((byte)maze,definition.MazeIndex);
            }
        }
        foreach(string invalid in new[]{"","1 0","1.5","2147483648","word"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(14,
                Dungeon+"[hell dungeon]\n"+invalid+"\n",_=>Room,_=>true,0));
        return Task.CompletedTask;
    }
}
