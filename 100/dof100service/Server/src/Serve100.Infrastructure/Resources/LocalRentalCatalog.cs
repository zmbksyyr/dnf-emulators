using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalRentalCatalog(PvfResourceProvider provider):ILocalRentalCatalog
{
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage",
        "demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    private readonly Lazy<ImmutableDictionary<byte,ImmutableArray<LocalRentalPiece>>> _weapons=
        new(()=>Parse(new CommerceResourceTexts(provider).Text("etc/pcbangrentalservice.etc")));

    public ImmutableArray<LocalRentalPiece> Weapons(byte job)=>_weapons.Value.GetValueOrDefault(job,[]);

    /// <summary>[group] 给出职业，[package selection] 每四个数为武器、强化、锻造、选择数量。</summary>
    public static ImmutableDictionary<byte,ImmutableArray<LocalRentalPiece>> Parse(string text)
    {
        var result=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<LocalRentalPiece>>();
        int job=-1;
        foreach(var field in new GiftResourceScript(text).Fields)
        {
            if(field.Name=="group")job=Array.IndexOf(Jobs,field.Value.Split('`') is [_,var name,..]?name.Trim('[',']'):"");
            else if(field.Name=="package selection"&&job>=0)
                result[(byte)job]=[..GiftResourceScript.Numbers(field.Value).Chunk(4).Where(r=>r.Length==4)
                    .Select(r=>new LocalRentalPiece((uint)r[0],(byte)r[1],(byte)r[2]))];
        }
        return result.ToImmutable();
    }
}
