using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class MainlineQuestDropTests
{
    private static Task ActualCompleteSourceCoverage()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var items=new LocalPvfItemTemplates(resources);
        items.Prepare(quests.All.SelectMany(q=>q.DropRules).Select(row=>row.Template).Distinct());
        int sourceQuests=0,ordinary=0,sourceRows=0,emptyClearBlocks=0;
        var excluded=new List<ushort>();
        foreach(var (id,path) in resources.ReadIndex("quest",1024*1024).Entries)
        {
            string raw=resources.ReadText(path,1024*1024);
            var expected=new List<LocalQuestDropRule>();bool hasSource=false;
            foreach(string tag in new[]{"monster reward item","enemy reward item","clear reward item"})
            {
                var blocks=Regex.Matches(raw,@"(?ims)^\["+Regex.Escape(tag)+@"\][ \t]*\r?\n(.*?)^\[/"+Regex.Escape(tag)+@"\]");
                foreach(Match block in blocks)
                {
                    string body=block.Groups[1].Value.Trim();
                    if(body.Length==0){if(tag=="clear reward item")emptyClearBlocks++;continue;}
                    hasSource=true;
                    // Clear-source declarations would need their own native trigger.
                    // A newly populated block must not silently become a death row.
                    Check.True(tag!="clear reward item",$"Unimplemented populated clear source quest{id}");
                    int[] values=body.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
                        .Select(value=>int.Parse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture)).ToArray();
                    int width=tag=="monster reward item"?7:8;Check.Equal(0,values.Length%width);
                    foreach(var row in values.Chunk(width))
                    {
                        int at=width==7?1:2;
                        expected.Add(new(checked((uint)row[0]),width==7?(byte)1:checked((byte)row[1]),row[at],row[at+1],
                            checked((uint)row[at+2]),checked((uint)row[at+3]),checked((byte)row[at+4]),row[at+5]));
                    }
                }
            }
            if(!hasSource)continue;
            sourceQuests++;var quest=quests.Get(checked((ushort)id))!;
            if(id is 8538 or 8546)
            {
                Check.True(quest.UnsupportedReason is not null&&quest.DropRules.IsEmpty,"Deferred activity owner cannot obtain executable drop rules");
                excluded.Add((ushort)id);continue;
            }
            Check.True(quest is {UnsupportedReason:null,Kind:LocalQuestKind.Seeking},$"Source quest{id} must retain its executable collection owner");
            Check.True(quest.DropRules.SequenceEqual(expected),$"Source quest{id} changed or lost a native row");
            ordinary++;sourceRows+=expected.Count;
            foreach(var row in expected)
            {
                Check.True(quest.Materials.Any(material=>material.Template==row.Template));
                var item=items.Get(row.Template);
                Check.True(item is {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232,ResourceExpiration:null}
                    &&LocalItemRules.ValidTemplate(item),$"Source quest{id} item{row.Template} is not prepared for complete quest-bag acquisition");
            }
        }
        Check.Equal(114,sourceQuests);Check.Equal(112,ordinary);Check.Equal(287,sourceRows);Check.Equal(11,emptyClearBlocks);
        Check.True(excluded.Order().SequenceEqual(new ushort[]{8538,8546}));
        return Task.CompletedTask;
    }
}
