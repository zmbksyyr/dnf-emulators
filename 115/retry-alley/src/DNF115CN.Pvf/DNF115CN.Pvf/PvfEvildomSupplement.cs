using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Pvf;

// [SERVER_POLICY] The semiraid board still references these archived scripts.
// Opt in only on the pinned gameplay view; never redirect IDs to scenario rooms.
internal static class PvfEvildomSupplement
{
    private const string Root = "kcontents2/theevildomwar/";
    private static readonly string[] Sites = ["thethroneofhelix", "chapeloftheomerta", "academy",
        "subwayofthebleed", "reversestreet", "giselles_laboratory"];
    private static readonly (string Dir, int First, int[] Maps)[] Families =
    [
        ("normal_p", 5416, [500070,500081,500091,500101,500111,500121]),
        ("hard", 5422, [500076,500085,500095,500105,500115,500123]),
        ("guide", 5436, [500250,500256,500260,500264,500268,500272]),
        ("challenge", 100000225, [100000685,100000691,100000695,100000699,100000703,100000707]),
        ("normal_1p", 100002670, [100004100,100004106,100004110,100004114,100004118,100004122])
    ];

    internal static void Add(PvfContentSource source, Dictionary<int,string> dungeons, Dictionary<int,string> maps)
    {
        if (source.Fingerprint != PvfCirculationSupplement.Fingerprint) return;
        foreach (var family in Families)
        {
            var stagedDungeons = new Dictionary<int,string>();
            var stagedMaps = new Dictionary<int,string>();
            for (int site=0; site<Sites.Length; site++)
            {
                int id=family.First+site;
                bool single = family.Dir == "normal_1p";
                string file = single ? Sites[site]+"_1p" : FormattableString.Invariant($"{id}_{Sites[site]}");
                string path = "dungeon/"+Root+family.Dir+"/"+file+".dgn";
                if (dungeons.TryGetValue(id, out var existing) &&
                    !string.Equals(existing.Replace('\\','/').TrimStart('/'),path,StringComparison.OrdinalIgnoreCase)) break;
                if (!source.Contains(path)) break;
                var tokens=source.Read(path);
                var start=Enumerable.Range(0,tokens.Count).Where(i => tokens[i].Kind==3 && tokens[i].Text=="[map specification]").ToArray();
                if (start.Length!=1) break;
                int count=site==0 ? 6 : site==5 ? 2 : 4;
                int pos=start[0]+1;
                if (pos+count*4>=tokens.Count || tokens[pos+count*4].Kind!=3 || tokens[pos+count*4].Text!="[/map specification]") break;
                int ordinal=0;
                for (;ordinal<count;ordinal++,pos+=4)
                {
                    bool boss = ordinal==Math.Min(3,count-1);
                    // The academy has an L-shaped dungeon graph, despite straight-line filenames.
                    int px=Math.Min(ordinal,3), py=Math.Max(0,ordinal-3);
                    int x=site==2 ? Math.Min(2,ordinal) : px;
                    int y=site==2 ? (boss ? 0 : 1) : py;
                    int expected=id==5422 && ordinal==5 ? 500090 : family.Maps[site]+ordinal;
                    if (tokens[pos].Text!=(boss ? "boss" : "map") || !Number(tokens[pos+1],x) ||
                        !Number(tokens[pos+2],y) || !Number(tokens[pos+3],expected) || maps.ContainsKey(expected)) break;
                    // Single-player filenames retain the corresponding normal layout's older numbers.
                    int fileId=single ? Families[0].First+site : id;
                    int fileMap=single ? Families[0].Maps[site]+ordinal : expected;
                    string room = FormattableString.Invariant($"map/{Root}{family.Dir}/{Sites[site]}/{fileMap}_{fileId}_({px},{py}).map");
                    if (!source.Contains(room) || !Matches(source.Read(room), id, boss) || !stagedMaps.TryAdd(expected,room)) break;
                }
                if (ordinal!=count || !stagedDungeons.TryAdd(id,path)) break;
            }
            // Never expose a partially resolved board or replace a listed binding.
            if (stagedDungeons.Count!=Sites.Length || stagedMaps.Count!=24) continue;
            foreach (var d in stagedDungeons) dungeons.TryAdd(d.Key,d.Value);
            foreach (var m in stagedMaps) maps.Add(m.Key,m.Value);
        }
    }

    private static bool Number(PvfToken token,int value) => token.IsInteger && token.Bits==value;
    private static bool Matches(IReadOnlyList<PvfToken> data,int id,bool boss)
    {
        int owners=0; bool marked=false;
        for (int i=0;i<data.Count;i++)
        {
            var t=data[i];
            if (t.Kind!=3 && t.Text=="[boss]") marked=true;
            if (t.Kind!=3 || t.Text!="[dungeon]") continue;
            if (++owners!=1 || i+2>=data.Count || !Number(data[i+1],id) ||
                data[i+2].Kind!=3 || data[i+2].Text!="[/dungeon]") return false;
        }
        return owners==1 && marked==boss;
    }
}
