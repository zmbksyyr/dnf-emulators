using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Serve100.GameWorld.NativePvf100;

// For the V34 file-store server with Blade Song as the sole owner of 368/851.
// Return replacements to the source editor. Never modify a running client here.
public static class BladeV34
{
    private readonly record struct Token(byte Kind, int Value);

    public static Dictionary<int,byte[]> Build(PvfArchive archive)
    {
        var changes = new Dictionary<int,byte[]>();
        int Find(string path) => archive.Find(path) is int i && i>=0 ? i : throw new InvalidDataException(path);
        List<Token> Read(int index)
        {
            var raw=archive.ReadRaw(index);
            if (raw.Length%5!=0) throw new InvalidDataException(archive.GetPath(index));
            return Enumerable.Range(0,raw.Length/5).Select(i=>new Token(raw[i*5],BitConverter.ToInt32(raw,i*5+1))).ToList();
        }
        void Save(int index,List<Token> rows)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            foreach(var row in rows){writer.Write(row.Kind);writer.Write(row.Value);}
            changes.Add(index,bytes.ToArray());
        }
        string Text(Token t)=>t.Kind==3 ? archive.ResolveString(t.Value) : "";
        int room=Find("map/common/(r)gate_seria.map");
        var list=Read(room);
        int first=list.FindIndex(t=>Text(t)=="[NPC]")+1, end=list.FindIndex(t=>Text(t)=="[/NPC]");
        if(first==0 || end<=first || (end-first)%5!=0) throw new InvalidDataException("NPC table");
        int captain=Enumerable.Range(0,(end-first)/5).Select(n=>first+n*5)
            .Single(i=>list[i]==new Token(0,400001346));
        if(list[captain+2].Value!=684 || list[captain+3].Value is not (100 or 205))
            throw new InvalidDataException("unexpected Ruth position");
        list[captain+3]=new Token(0,205);
        Save(room,list);

        int evt=Find("event/levelupandspecevent.evt");
        var table=Read(evt);
        int start=table.FindIndex(t=>Text(t)=="[levelup reward]")+1;
        int stop=table.FindIndex(t=>Text(t)=="[/levelup reward]");
        int[] levels={17,20,25,30,35,40,45,50,55,60,65,70,75,80,85,90,95,100};
        if(start==0 || stop-start!=55 || table[start+1].Value!=490025811 || table[stop-4].Value!=490025832)
            throw new InvalidDataException("expected V34 growth rewards");
        var template=table.GetRange(start,5);
        table.RemoveRange(start,stop-start);
        for(int i=0;i<levels.Length;i++)
            table.InsertRange(start+i*5,new Token[]{new(0,levels[i]),new(0,490022926+i),new(0,1),template[3],template[4]});
        Save(evt,table);

        // Native mission and level windows have the old title baked into the
        // background. Retain all original control IDs, tabs and click targets.
        void Panel(string file,int frame,int width,int height,string label)
        {
            int idx=Find("ui/event/20181115_justrun/"+file+".xui");
            var raw=archive.ReadRaw(idx);
            var doc=XDocument.Parse(Encoding.Unicode.GetString(raw).TrimEnd('\0',' ','\r','\n'));
            var popup=doc.Descendants("POPUPWINDOW").Single();
            popup.SetAttributeValue("TitleString","STR:刃影之歌");
            var bg=doc.Descendants("CNUIControlImage").Single(e=>
                ((string?)e.Attribute("ImagePack"))?.Contains("0421_GrowthBooster")==true &&
                (string?)e.Attribute("imageIndex")=="NUM:"+frame &&
                ((string?)e.Attribute("Size"))?.StartsWith("VECTOR:"+width+",")==true);
            var header=new XElement(doc.Descendants("CNBoardImage").First());
            header.RemoveNodes();
            foreach(string key in new[]{"ID","IsVisible","IsEnable"})header.Attribute(key)?.Remove();
            header.SetAttributeValue("Pos","VECTOR:0, 0");
            header.SetAttributeValue("Size",$"VECTOR:{width}, {height}");
            header.SetAttributeValue("IsMouseEventIgnored","BOOL:true");
            header.Add(new XElement("CNUIControlText",new XAttribute("Pos",$"VECTOR:0, {height/2-6}"),
                new XAttribute("Size",$"VECTOR:{width}, 14"),new XAttribute("TextColor","COLOR:255, 213, 124"),
                new XAttribute("sortType","NUM:1"),new XAttribute("string","STR:刃影之歌   ·   "+label),
                new XAttribute("stringLenth","NUM:"+width),new XAttribute("IsMouseEventIgnored","BOOL:true")));
            bg.AddFirst(header);
            string xml=doc.Declaration+"\r\n"+doc.ToString(SaveOptions.DisableFormatting);
            changes.Add(idx,Encoding.Unicode.GetBytes(xml+'\0'));
        }
        Panel("course_mission/main",0,484,86,"活动任务");
        Panel("reward",29,363,64,"等级奖励");
        Panel("login_reward",54,269,62,"登录奖励");
        return changes;
    }
}
