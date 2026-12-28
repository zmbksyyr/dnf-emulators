using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

internal static class LocalConquestResources
{
    public static LocalConquestCatalog Load(PvfResourceProvider pvf,string info,LocalPvfItemTemplates items,
        ImmutableArray<LocalAdventureChallenge> challenges)
    {
        string Read(string path)=>pvf.ReadText(path,1024*1024);
        LocalItemTemplate Reward(int id)
        {
            items.PrepareGm((uint)id);
            if(items.GetGm((uint)id) is not {Kind:LocalItemKind.Stackable} template||!LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException("Invalid conquest reward "+id);
            return template;
        }
        var limits=new Dictionary<int,(int Group,int Count)>();
        foreach(string row in Blocks(Read("aradadventure/etc/dungeon_enterance.etc"),"dungeon entrance"))
        {
            int group=Scalar(row,"dungeon",0),count=Scalar(row,"entrance count",0);
            if(Scalar(row,"reset day",0)!=4||count<=0)throw new InvalidDataException("Invalid conquest reset table");
            foreach(int id in Integers(Section(row,"shared dungeon")).Append(group))limits[id]=(group,count);
        }
        const string path="aradadventure/conquer";
        var stages=ImmutableDictionary.CreateBuilder<int,LocalConquestStage>();
        foreach(var (area,file) in LocalGameplayResourceText.List(Read(path+"/conquer.lst"),path))
        {
            var con=Read(file);
            var groups=Integers(Section(con,"play group")).Chunk(2).ToDictionary(r=>r[0],r=>r[1]);
            int limit=Scalar(con,"max play dungeon",0),position=0;
            foreach(var row in Integers(Section(con,"dungeon info")).Chunk(10))
            {
                int id=row[0];
                var dgn=Read($"aradadventure/dungeon/{id}.dgn");
                int power=Scalar(dgn,"antievilvalue",0),excess=Scalar(dgn,"over antievilvalue",0);
                int seats=Scalar(dgn,"max play character",4);
                var requirement=Integers(Section(dgn,"require clear dungeon"));
                if(area is not (1 or 2)||position>=7||row.Length!=10||row[1]<=0||row[4]<=0||row[5]!=LocalAdventureShop.Ruby||
                    row[6]<=0||seats is not (4 or 8)||power<=0||power>=excess||limit<=0)
                    throw new InvalidDataException("Invalid conquest dungeon "+id);
                var (group,count)=limits[id];
                stages.Add(id,new(area,id,position++,row[2],groups[row[2]],limit,row[1],seats,power,excess,group,count,
                    requirement,Reward(row[3]),(uint)row[4],row[6],Reward(row[7])));
            }
        }
        var cooldowns=Integers(Section(info,"conquer wait time"));
        if(stages.Count!=LocalAdventureRotation.Dungeons||cooldowns.IsEmpty||cooldowns.Any(n=>n<1))
            throw new InvalidDataException("Incomplete conquest table");
        string score=Section(info,"new rank point");
        string expedition=Read("etc/adventurersystem/adventurerexpeditionsystem.etc");
        // 255 号的属性名和组名内有空格，按 PVF 引号分词。
        string[] Fields(string tag)=>System.Text.RegularExpressions.Regex.Matches(Section(expedition,tag),@"`[^`]*`|[^\s`]+")
            .Select(m=>m.Value).ToArray();
        var traits=Fields("attribute data").Chunk(4).ToDictionary(row=>row[1],row=>byte.Parse(row[0]));
        var roles=Fields("character attribute").Chunk(6).ToImmutableDictionary(
            row=>(byte.Parse(row[0]),byte.Parse(row[1])),row=>row.Skip(3).Select(t=>traits[t]).ToImmutableArray());
        // 只查实际穿戴的装备，按模板缓存 PVF 的抗魔值。
        var equipment=pvf.ReadCommerceIndex("equipment").Entries;
        var gear=new ConcurrentDictionary<uint,int>();
        int Power(uint id)=>gear.GetOrAdd(id,key=>equipment.TryGetValue(key,out var file)
            ?Math.Max(0,Scalar(Read(file),"anti evil",0)):0);
        const string missions="etc/adventurersystem/challengemission";
        var files=LocalGameplayResourceText.List(Read(missions+"/challenge.lst"),missions);
        var objectives=ImmutableArray.CreateBuilder<LocalConquestObjective>();
        // challenge.lst 的公告编号与 .chl 文件内前置编号不同，前置引用同组的文件编号。
        foreach(var group in challenges.Where(c=>c.Category is 3014 or 3015 or 3017 or 3018).GroupBy(c=>c.Category))
        {
            var ids=new Dictionary<int,ushort>();
            foreach(var row in group.OrderBy(c=>c.Id))
            {
                string script=files[row.Id];
                var number=System.Text.RegularExpressions.Regex.Match(script,@"(\d+)\.chl$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                ids.Add(int.Parse(number.Groups[1].Value),row.Id);
                string definition=Read(script);
                string condition=Section(definition,"condition type");
                var dungeons=Integers(Section(condition,"multi condition"));
                if(dungeons.IsEmpty)dungeons=[Scalar(condition,"main condition",0)];
                var requirements=Integers(Section(definition,"pre challenge condition")).Select(n=>ids[n]).ToImmutableArray();
                if(!dungeons.All(stages.ContainsKey)||row.Target<=0||!string.IsNullOrEmpty(Section(definition,"reward data")))
                    throw new InvalidDataException("Invalid conquest objective "+row.Id);
                objectives.Add(new(row.Id,dungeons,requirements,row.Target,row.Category is 3015 or 3018));
            }
        }
        return new(stages.ToImmutable(),cooldowns,Scalar(score,"max rank per min",0),Scalar(score,"rank per min",0),
            Scalar(score,"rank attribute",0),Scalar(score,"rank antievil",0),Scalar(info,"avatar antievil",0),roles,Power)
            {Objectives=objectives.ToImmutable()};
    }
}
