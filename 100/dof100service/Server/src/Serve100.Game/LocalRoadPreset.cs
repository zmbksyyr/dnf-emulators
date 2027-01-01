using System.Buffers.Binary;
using System.Text;

namespace Serve100.Game;

// dpl-road-2021-v1 的职业武器位。护石、符文属性以本服 runebook 目录为准。
internal sealed class LocalRoadPreset(ILocalTalismanCatalog catalog)
{
    public bool Complete(LocalRoadBook book,LocalCharacter actor)
    {
        if(book.Presets.GetValueOrDefault(actor.Id) is not {Length:330} data||data[4]>=5
            ||!RoadWeaponAllowed(actor,BitConverter.ToInt32(data)))return false;
        var slot=data.AsSpan(5+65*data[4],65);
        for(int i=0;i<48;i+=4)if(BitConverter.ToInt32(slot[i..])<=0)return false;
        return ValidRoadSlot(actor,slot);
    }
    public void Apply(LocalRoadBook book,LocalCharacter actor,ushort op,byte[] body)
    {
        var data=book.Presets.GetValueOrDefault(actor.Id)??new byte[330];
        switch(op)
        {
            case 1943 when body.Length==4&&RoadWeaponAllowed(actor,BitConverter.ToInt32(body)):
                body.CopyTo(data,0);break;
            case 1944 when body is [<5]:
                data[4]=body[0];break;
            case 1945 when body.Length==66&&body[0]<5&&ValidRoadSlot(actor,body.AsSpan(1)):
                var slot=data.AsSpan(5+65*body[0],65);
                body.AsSpan(1).CopyTo(slot);
                slot[(48+slot[48..].IndexOf((byte)0))..].Clear();
                break;
            default:throw LocalUseItemRules.Refuse("请检查试炼武器、护石及符文适用职业和预设名称。");
        }
        book.Presets[actor.Id]=data;
    }
    private static bool RoadWeaponAllowed(LocalCharacter row,int weapon)
    {
        int grow=LocalTalismanRules.Branch(row);
        if(grow<0 || grow>(row.Job switch {0 or 2 or 3 or 8 or 11=>5,9 or 10=>0,_=>4})) return false;
        return row.Job switch
        {
            0 or 9 or 11 or 12=>weapon is 401000099 or 401010093 or 401020090 or 401030101 ||
                weapon==401040090 && (row.Job,grow) is (0,1) or (9,0) or (11,4),
            1 or 7=>weapon is 402000088 or 402010089 or 402020089 or 402040082 ||
                weapon==402030086 && grow==2,
            2 or 5=>weapon is 404000088 or 404010089 or 404020084 or 404030088 or 404040086,
            3 or 8 or 10=>weapon is 406000081 or 406010079 or 406020090 or 406030090 ||
                weapon==406040088 && (row.Job,grow) is (3,4 or 5) or (8,5) or (10,0),
            4 or 14=>weapon is 408000086 or 408010084 or 408020080 or 408030084 or 408040085,
            6=>weapon is 409000083 or 409010084 or 409030058 || weapon==409040101 && grow==3,
            13=>weapon is 414000091 or 414010087 or 414020071 or 414030061,
            15=>weapon is 416010052 or 416020052 or 416030052 or 416000054,
            _=>false
        };
    }

    // 01113030..011130ED 每组 3 × (护石、符文、符文、符文)，0 和 -1 都是空位。
    // ROD_UI_22/23 禁止重复护石及单个护石下重复符文颜色。
    private bool ValidRoadSlot(LocalCharacter row,ReadOnlySpan<byte> slot)
    {
        int end=slot[48..].IndexOf((byte)0);
        if(end<0)return false;
        try
        {
            string name=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,
                DecoderFallback.ExceptionFallback).GetString(slot.Slice(48,end));
            foreach(char ch in name) if(char.IsControl(ch)) return false;
        }
        catch(DecoderFallbackException){return false;}
        var skills=new HashSet<int>();
        for(int i=0;i<48;i+=16)
        {
            int stone=BinaryPrimitives.ReadInt32LittleEndian(slot[i..]);
            if(stone is not (0 or -1) &&
               (catalog.Rules.Find((uint)stone) is not {Family:1 or 2} talisman ||
                !talisman.Wearable(row) || !skills.Add(talisman.Skill)))return false;
            var camps=new HashSet<int>();
            for(int j=i+4;j<i+16;j+=4)
            {
                int rune=BinaryPrimitives.ReadInt32LittleEndian(slot[j..]);
                if(rune is 0 or -1)continue;
                if(stone is 0 or -1 || catalog.Rules.Find((uint)rune) is not {Family:0} entry ||
                   !entry.Wearable(row) || !camps.Add(entry.Camp))return false;
            }
        }
        return true;
    }

}
