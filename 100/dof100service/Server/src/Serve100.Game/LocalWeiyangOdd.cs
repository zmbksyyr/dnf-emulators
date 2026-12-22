using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

// CN100 etc/gcontents/200618_miangdevilpalace: equipment IDs, mounts and
// option counts from miangdevilpalacecompounddata.etc. The 188..198 drop
// placeholders are not inventory products in either compound list.
public static class LocalWeiyangOdd
{
    private const uint Soul=490015887,Essence=490015886;
    [Flags]
    private enum Mount { None=0, Real=1, Red=2, Green=4, Blue=8 }
    private readonly record struct Kind(Mount Mounts,int Rank,bool Sealable)
    {
        public bool IsReal=>Mounts==Mount.Real;
        public uint Material=>IsReal?Soul:Essence;
    }

    private static Kind Describe(uint item)=>item switch
    {
        >=400410171 and <=400410174=>new(Mount.Real,(int)item-400410170,true),
        >=400410178 and <=400410181=>new(Mount.Real,(int)item-400410177,false),
        400410000 or 400410175=>new(Mount.Red,1,item==400410000),
        400410001 or 400410182=>new(Mount.Green,1,item==400410001),
        400410002 or 400410183=>new(Mount.Blue,1,item==400410002),
        400410003 or 400410176=>new(Mount.Red,2,item==400410003),
        400410004 or 400410177=>new(Mount.Red|Mount.Green,2,item==400410004),
        400410005 or 400410184=>new(Mount.Red|Mount.Blue,2,item==400410005),
        400410006 or 400410185=>new(Mount.Green,2,item==400410006),
        400410007 or 400410186=>new(Mount.Green|Mount.Blue,2,item==400410007),
        400410008 or 400410187=>new(Mount.Blue,2,item==400410008),
        _=>default
    };

    public static bool Real(uint template)=>Describe(template).IsReal;

    public static bool Sealable(uint template)=>Describe(template).Sealable;
    public static int Rank(uint template)=>Describe(template).Rank;
    /// <summary>每条词条取自哪个词条池：A 辟邪玉，R/G/B 红绿蓝玉荣。</summary>
    public static ImmutableArray<char> Pools(uint template)
    {
        var kind=Describe(template);
        if(kind.IsReal)return Enumerable.Repeat('A',kind.Rank).ToImmutableArray();
        var colors=new[]{(Mount.Red,'R'),(Mount.Green,'G'),(Mount.Blue,'B')}.Where(x=>(kind.Mounts&x.Item1)!=0).Select(x=>x.Item2).ToList();
        while(colors.Count>0&&colors.Count<kind.Rank)colors.Add(colors[0]);
        return colors.ToImmutableArray();
    }
    public static bool Complete(byte[] core)
    {
        try{Read(core);return true;}
        catch(InvalidDataException){return false;}
    }

    // odddata.etc：每条玉荣词条的魔化值都是 1..100，按数值占上限的比例折算。
    public static int Power(byte[] core)
    {
        var copy=core.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(copy,100);
        var kind=Read(copy);
        if(kind.IsReal)return 0;
        return Enumerable.Range(0,kind.Rank).Sum(i=>Math.Clamp(100*core[132+i]/Option(false,core[128+i]).Maximum,1,100));
    }
    public static int WornPower(IEnumerable<LocalWeiyangRow> rows)
    {
        int total=0;
        foreach(var row in rows)
        {
            if(row is not {List:47,Slot:>=201 and <=208,Valid:true}||!ValidSlot(row.Template,row.Slot)
                ||row.Expires!=0&&row.Expires<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())continue;
            try{total+=Power(row.Core.ToArray());}
            catch(InvalidDataException){}
        }
        return total;
    }

    public static bool ValidSlot(uint template,ushort slot)
    {
        var kind=Describe(template);
        if(kind.Mounts==Mount.None)return false;
        return slot switch
        {
            <100=>kind.IsReal,
            <200=>!kind.IsReal,
            200=>kind.IsReal,
            <=203=>(kind.Mounts&Mount.Red)!=0,
            <=206=>(kind.Mounts&Mount.Blue)!=0,
            <=208=>(kind.Mounts&Mount.Green)!=0,
            _=>false
        };
    }

    public static (uint Material,uint Count) Disjoint(uint template)
    {
        var kind=Describe(template);
        if(kind.Rank==0)throw new InvalidDataException("Unknown Weiyang disassembly item");
        // miangdevilpalacedisjointdata.etc: 3/6/9/12 souls or 3/6 essences.
        return (kind.Material,3u*(uint)kind.Rank);
    }

    // odddata.etc uses signed effect values for real options, unsigned for
    // virtual. IDs overlap between the two tables. Fixed real effects have
    // explicit sealing quotes instead of a grade.
    private static (Mount Color,int Maximum) Option(bool real,byte id)
    {
        if(real)return (Mount.Real,id switch
        {
            6=>30,13 or 33 or 34=>25,15 or (>=23 and <=32) or 49=>5,17=>100,
            >=19 and <=22=>10,>=35 and <=47=>1,>=1 and <=18=>50,
            _=>throw new InvalidDataException("Unknown real odd option")
        });
        return id switch
        {
            25 or 26 or 27 or 28 or 30 or 120 or 121=>(Mount.Blue,50),
            21 or 22=>(Mount.Blue,100),
            19 or 20 or 33 or 34 or (>=76 and <=89)=>(Mount.Blue,200),
            (>=63 and <=75) or 110 or 111 or 127 or 128=>(Mount.Green,100),
            >=90 and <=102=>(Mount.Green,200),
            14 or 15 or 16 or 18 or (>=35 and <=47) or 107 or 108=>(Mount.Red,10),
            13 or 23 or 24 or 29 or 31 or 119=>(Mount.Red,50),
            (>=1 and <=12) or (>=103 and <=106) or (>=122 and <=126) or (>=129 and <=134)=>(Mount.Red,100),
            (>=50 and <=62) or 109 or 118=>(Mount.Red,150),
            17 or (>=112 and <=117)=>(Mount.Red,200),
            _=>throw new InvalidDataException("Unknown virtual odd option")
        };
    }

    private static Kind Read(byte[] core)
    {
        if(core.Length!=153)throw new InvalidDataException("Invalid Weiyang item size");
        ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(core);
        uint item=BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2));
        var kind=Describe(item);
        if(slot>=200||!ValidSlot(item,slot)||core[13]>(kind.Sealable?1:0))
            throw new InvalidDataException("Weiyang item is not a valid unequipped source");
        var colors=Mount.None;
        for(int i=0;i<4;i++)
        {
            byte id=core[128+i];
            int value=kind.IsReal?(int)(sbyte)core[132+i]:core[132+i];
            if(i>=kind.Rank)
            {
                if(id!=0||value!=0)throw new InvalidDataException("Unexpected extra Weiyang option");
                continue;
            }
            var (color,max)=Option(kind.IsReal,id);
            int min=kind.IsReal&&max>1?-max:1;
            if(value==0||value<min||value>max)throw new InvalidDataException("Weiyang option outside PVF range");
            colors|=color;
        }
        if(colors!=kind.Mounts)throw new InvalidDataException("Weiyang option color mismatch");
        return kind;
    }

    public static (uint Material,uint Count,byte[] Core) Seal(byte[] core)
    {
        var kind=Read(core);
        if(!kind.Sealable||core[13]!=0)throw new InvalidDataException("Not an unsealed Weiyang item");
        uint total=0;
        for(int i=0;i<kind.Rank;i++)
        {
            byte id=core[128+i];
            int max=Option(kind.IsReal,id).Maximum;
            // miangdevilpalacesealingdata.etc: sum all option quotes.
            if(!kind.IsReal)total+=50u*(uint)((core[132+i]*10+max-1)/max);
            else if(max==1)total+=id switch {<=38=>100u,<=45=>300u,_=>500u};
            else
            {
                int value=(sbyte)core[132+i];
                int grade=1+(value+max-(value>0?1:0))/(max/5);
                total+=grade switch {<=5=>50u,6=>150u,7=>200u,8=>250u,9=>300u,_=>500u};
            }
        }
        var result=core.ToArray();result[13]=1;
        return (kind.Material,total,result);
    }

    // miangdevilpalacecompounddata.etc [real odd list] / [virtual odd list]
    private static uint Template(Mount mounts,int rank,bool sealable)
    {
        if(mounts==Mount.Real)return (sealable?400410170u:400410177u)+(uint)rank;
        if(rank==1)return mounts switch
        {
            Mount.Red=>sealable?400410000u:400410175u,Mount.Green=>sealable?400410001u:400410182u,_=>sealable?400410002u:400410183u
        };
        return mounts switch
        {
            Mount.Red=>sealable?400410003u:400410176u,Mount.Red|Mount.Green=>sealable?400410004u:400410177u,
            Mount.Red|Mount.Blue=>sealable?400410005u:400410184u,Mount.Green=>sealable?400410006u:400410185u,
            Mount.Green|Mount.Blue=>sealable?400410007u:400410186u,_=>sealable?400410008u:400410187u
        };
    }

    // [rarity] result rate，百分比；行为较低品级，列为较高品级，值依次是稀有、神器、传说、史诗。
    private static int[] RealRates(int low,int high)=>(low,high) switch
    {
        (1,2)=>[60,40,0,0],(1,3)=>[30,50,20,0],(1,4)=>[20,40,30,10],
        (2,3)=>[0,60,40,0],(2,4)=>[0,30,50,20],(3,4)=>[0,0,60,40],
        _=>Enumerable.Range(1,4).Select(rank=>rank==high?100:0).ToArray()
    };

    public static (uint Material,uint Count,long Gold,byte[] Core) Compound(byte[] first,byte[] second,byte mode)
    {
        Kind a=Read(first),b=Read(second);
        if(mode>1||a.IsReal!=b.IsReal||first.AsSpan(0,2).SequenceEqual(second.AsSpan(0,2)))
            throw new InvalidDataException("Unsupported Weiyang compound pair");

        // Quotes are per input.
        bool real=a.IsReal;
        uint Material(int rank)=>real?(uint)(mode==0?Math.Min(7,2*rank):rank):(uint)(mode==0?3*rank:2*rank);
        long gold=mode==0?0L:(real?5000L:2500L)*(a.Rank+b.Rank);

        // [trade] result rate: equal attachments stay, trade+sealable is an even trade/unseal split, seal+unseal an even split.
        static int Attach(Kind kind,byte[] core)=>!kind.Sealable?0:core[13]==1?1:2;
        int left=Attach(a,first),right=Attach(b,second),attach=left;
        if(left!=right)attach=RandomNumberGenerator.GetInt32(2)==0?2:Math.Min(left,right);

        static List<(byte Id,byte Value)> Lines(Kind kind,byte[] core)
            =>Enumerable.Range(0,kind.Rank).Select(i=>(core[128+i],core[132+i])).ToList();
        static List<(byte Id,byte Value)> Shuffle(IEnumerable<(byte Id,byte Value)> source)
            =>source.OrderBy(_=>RandomNumberGenerator.GetInt32(int.MaxValue)).DistinctBy(x=>x.Id).ToList();
        List<(byte Id,byte Value)> picked;
        var mounts=Mount.Real;
        if(real)
        {
            int roll=RandomNumberGenerator.GetInt32(100),rank=1;
            foreach(int rate in RealRates(Math.Min(a.Rank,b.Rank),Math.Max(a.Rank,b.Rank)))
            {
                if((roll-=rate)<0)break;
                rank++;
            }
            picked=Shuffle(Lines(a,first).Concat(Lines(b,second))).Take(rank).ToList();
        }
        else
        {
            // [virtual compound rate] 5/5/8/32/10/30/10. 234256 抓包里两块同词条 4 级蓝玉合成得到同词条 46，
            // 说明 random_grade 改的是数值档位；两块各出一条的两种方式是双词条玉荣唯一的来源。
            int strategy=RandomNumberGenerator.GetInt32(100);
            picked=strategy switch
            {
                <10=>Shuffle(Lines(a,first).Concat(Lines(b,second))).Take(2).ToList(),
                <60=>Shuffle([Shuffle(Lines(a,first))[0],Shuffle(Lines(b,second))[0]]),
                _=>RandomNumberGenerator.GetInt32(2)==0?Lines(a,first):Lines(b,second)
            };
            picked=picked.Select(x=>(x.Id,RollVirtual(strategy,x.Value,Option(false,x.Id).Maximum)))
                .OrderBy(x=>Option(false,x.Id).Color).ToList();
            mounts=picked.Aggregate(Mount.None,(sum,x)=>sum|Option(false,x.Id).Color);
        }
        var result=new byte[153];
        first.AsSpan(0,10).CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2),Template(mounts,picked.Count,attach!=0));
        result[13]=(byte)(attach==1?1:0);
        for(int i=0;i<picked.Count;i++)(result[128+i],result[132+i])=picked[i];
        return (a.Material,Material(a.Rank)+Material(b.Rank),gold,result);
    }

    private static byte RollVirtual(int strategy,byte value,int maximum)
    {
        int step=maximum/10;
        int grade=(value-1)/step+1;
        int next=strategy switch
        {
            <5=>grade,<10=>Math.Max(1,grade-1),<18=>Math.Min(10,grade+1),<50=>grade,<60=>Math.Max(1,grade-1),
            <90=>RandomNumberGenerator.GetInt32(1,11),_=>RandomNumberGenerator.GetInt32(1,10)
        };
        return (byte)RandomNumberGenerator.GetInt32((next-1)*step+1,next*step+1);
    }
}
