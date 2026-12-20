using System.Text.Json;

namespace Serve100.Game;

// The launcher and host share the same selectable APCs. The first column is
// the job and the second is the base branch, not the awakened grow byte.
public sealed record LocalDuelFighter(byte Job,byte Branch,string Name,uint Normal,uint Expert,uint Master)
{
    public uint Template(int tier)=>tier switch {0=>Normal,1=>Expert,2=>Master,_=>0};
    public override string ToString()=>Name;
}

public sealed record LocalDuelRoster(uint[][] Teams,bool Visible=true,bool Walk=true)
{
    public static string PathIn(string server)=>Path.Combine(server,"runtime","duel-roster.json");
    public static LocalDuelRoster Recommended()=>new([[1201,6201,15121],[11205,56207,21206],[1211,41206,71202]]);
    public static string Tier(int tier)=>tier switch{0=>"普通",1=>"专家",2=>"大师",_=>throw new ArgumentOutOfRangeException(nameof(tier))};

    // 100CN etc/pvparcade plus the job-specific opponent pools. Paladin and
    // Dragon Knight have no expert/master entries for their own branch.
    public static IReadOnlyList<LocalDuelFighter> Fighters {get;} =
    [
        new(0,1,"剑神",1201,1205,1209),new(0,2,"黑暗君主",1202,1206,1210),
        new(0,3,"帝血弑天",1203,1207,1211),new(0,4,"天帝",1204,1208,1212),
        new(1,1,"念帝",6200,6204,6208),new(1,2,"极武圣",6201,6205,6209),
        new(1,3,"毒神绝",6202,6206,6210),new(1,4,"风暴女皇",6203,6207,6211),
        new(2,1,"掠天之翼",11201,11205,11209),new(2,2,"毁灭者",11202,11206,11210),
        new(2,3,"机械元首",11203,11207,11211),new(2,4,"战场统治者",11204,11208,11212),
        new(3,1,"元素圣灵",15121,15125,15129),new(3,2,"月蚀",15122,15126,15130),
        new(3,3,"伊斯塔战灵",15123,15127,15131),new(3,4,"古灵精怪",15124,15128,15132),
        new(4,1,"神思者",21201,21205,21209),new(4,2,"正义仲裁者",21202,21206,21210),
        new(4,3,"真龙星君",21203,21207,21211),new(4,4,"永生者",21204,21208,21212),
        new(5,1,"绯红玫瑰",26201,26205,26209),new(5,2,"风暴骑兵",26202,26206,26210),
        new(5,3,"机械之灵",26203,26207,26211),new(5,4,"芙蕾雅",26204,26208,26212),
        new(6,1,"月影星劫",31200,31204,31208),new(6,2,"亡魂主宰",31201,31205,31209),
        new(6,3,"不知火",31202,31206,31210),new(6,4,"幽冥",31203,31207,31211),
        new(7,1,"念皇",36200,36204,36208),new(7,2,"极武皇",36201,36205,36209),
        new(7,3,"暗街之王",36202,36206,36210),new(7,4,"宗师",36203,36207,36211),
        new(8,1,"湮灭之瞳",41201,41203,41205),new(8,2,"刹那永恒",41202,41204,41206),
        new(8,3,"血狱君主",41210,41211,41212),new(8,4,"风神",41213,41214,41215),
        new(8,5,"混沌行者",41216,41217,41218),
        new(11,1,"剑皇",56200,56204,56208),new(11,2,"裁决女神",56201,56205,56209),
        new(11,3,"弑神者",56202,56206,56210),new(11,4,"剑帝",56203,56207,56211),
        new(12,1,"大地女神",61200,61201,61202),new(12,2,"黑曜神",61209,61210,61211),
        new(12,3,"破晓女神",61203,0,0),new(12,4,"龙神",61206,0,0),
        new(13,1,"不灭战神",65121,65123,65125),new(13,2,"圣武枪魂",65122,65124,65126),
        new(14,1,"炽天使",71200,71201,71202),new(14,2,"炎狱裁决者",71203,71204,71205),
        new(14,3,"神龙天女",71206,71207,71208),new(14,4,"救世主",71209,71210,71211)
    ];

    public bool Valid()=>Teams is {Length:3}&&Teams.Select((team,tier)=>team is {Length:3}
        &&team.Distinct().Count()==3&&team.All(id=>id!=0&&Fighters.Any(f=>f.Template(tier)==id))).All(valid=>valid);

    public static LocalDuelRoster Load(string path)
    {
        if(!File.Exists(path))return Recommended();
        var roster=JsonSerializer.Deserialize<LocalDuelRoster>(File.ReadAllText(path));
        return roster?.Valid()==true?roster:throw new InvalidDataException("陪练阵容与本版模板不符");
    }

    public void Save(string path)
    {
        if(!Valid())throw new InvalidDataException("每档请选择三位不同的陪练");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,JsonSerializer.Serialize(this));
            File.Move(temp,path,true);
        }
        finally{File.Delete(temp);}
    }
}
