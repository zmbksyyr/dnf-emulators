using System.Buffers.Binary;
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

    public static bool Powered(LocalWeiyangRow row)
    {
        if(row is not {List:47,Slot:>=201 and <=208,Valid:true}||!ValidSlot(row.Template,row.Slot)
            ||row.Expires!=0&&row.Expires<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())return false;
        var core=row.Core.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(core,100);
        try{return !Read(core).IsReal;}
        catch(InvalidDataException){return false;}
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

    public static (uint Material,uint Count,long Gold,byte[] Core) Compound(byte[] first,byte[] second,byte mode)
    {
        var kind=Read(first);
        if(mode>1||Read(second)!=kind||!first.AsSpan(2,4).SequenceEqual(second.AsSpan(2,4))
            ||first.AsSpan(0,2).SequenceEqual(second.AsSpan(0,2)))
            throw new InvalidDataException("Unsupported Weiyang compound pair");

        // Quotes are per input; this path accepts two of the same template.
        int rank=kind.Rank;
        uint each=kind.IsReal
            ?(uint)(mode==0?Math.Min(7,2*rank):rank)
            :(uint)(mode==0?3*rank:2*rank);
        long gold=mode==0?0L:(kind.IsReal?10000L:5000L)*rank;
        var result=new byte[153];
        first.AsSpan(0,10).CopyTo(result);
        // For a matched pair the only variable attachment outcome is
        // seal + unseal, split equally in the CN100 trade table.
        result[13]=first[13]==second[13]?first[13]:(byte)RandomNumberGenerator.GetInt32(2);

        // Local approximation, not an original-server RNG reconstruction:
        // inherit each effect within its mount and use the PVF grade strategy
        // weights on virtual values. Mixed-template outcomes are not guessed.
        int strategy=kind.IsReal?0:RandomNumberGenerator.GetInt32(100);
        for(int i=0;i<rank;i++)
        {
            byte id=first[128+i];
            var source=RandomNumberGenerator.GetInt32(2)==0?first:second;
            if(!kind.IsReal&&Option(false,id).Color!=Option(false,source[128+i]).Color)source=first;
            result[128+i]=source[128+i];
            byte value=source[132+i];
            result[132+i]=kind.IsReal?value:RollVirtual(strategy,value,Option(false,result[128+i]).Maximum);
        }
        return (kind.Material,each*2,gold,result);
    }

    private static byte RollVirtual(int strategy,byte value,int maximum)
    {
        int step=maximum/10;
        int grade=(value-1)/step+1;
        // pick_grade 37%, pick_grade_m 15%, pick_grade_p 8%, random_grade
        // 30%, random_grade_m 10% across the seven virtual compound rows.
        int next=strategy switch
        {
            <37=>grade,<52=>Math.Max(1,grade-1),<60=>Math.Min(10,grade+1),
            <90=>RandomNumberGenerator.GetInt32(1,11),_=>RandomNumberGenerator.GetInt32(1,10)
        };
        return (byte)RandomNumberGenerator.GetInt32((next-1)*step+1,next*step+1);
    }
}
