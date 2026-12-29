using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalRentalCatalog(PvfResourceProvider provider):ILocalRentalCatalog
{
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage",
        "demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    private readonly Lazy<ImmutableDictionary<(byte,int,bool),ImmutableArray<LocalRentalPiece>>>
        _rooms=new(()=>Parse(new CommerceResourceTexts(provider).Text("etc/pcbangrentalservice.etc"))),
        _privilege=new(()=>Parse(new CommerceResourceTexts(provider).Text("etc/chn_privilegeservice.etc")));

    public ImmutableArray<LocalRentalPiece> Weapons(byte job)=>_rooms.Value.GetValueOrDefault((job,0,false),[]);
    public ImmutableArray<LocalRentalPiece> Privilege(byte job,byte choice,bool buff)=>_privilege.Value.GetValueOrDefault((job,choice,buff),[]);

    /// <summary>[group] 给出职业，[select type] 给出选项，套装行每四个数为装备、强化、锻造、附魔卡片。</summary>
    public static ImmutableDictionary<(byte,int,bool),ImmutableArray<LocalRentalPiece>> Parse(string text)
    {
        var result=ImmutableDictionary.CreateBuilder<(byte,int,bool),ImmutableArray<LocalRentalPiece>>();
        int job=-1,choice=0;
        foreach(var field in new GiftResourceScript(text).Fields)
        {
            var numbers=GiftResourceScript.Numbers(field.Value);
            switch(field.Name)
            {
                case "group":
                    job=Array.IndexOf(Jobs,field.Value.Split('`') is [_,var name,..]?name.Trim('[',']'):"");choice=0;
                    break;
                case "select type":choice=(int)numbers[^1];break;
                case "package selection" or "default package" or "buff package" when job>=0:
                    // 网吧表第四个数是选择数量，不是附魔卡片。
                    bool room=field.Name=="package selection";
                    result[((byte)job,choice,field.Name=="buff package")]=[..numbers.Chunk(4).Where(r=>r.Length==4)
                        .Select(r=>new LocalRentalPiece((uint)r[0],(byte)r[1],(byte)r[2],room?0:(uint)r[3]))];
                    break;
            }
        }
        return result.ToImmutable();
    }
}
