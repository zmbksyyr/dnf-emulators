using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

internal static class LocalWeiyangDropCatalog
{
    public static LocalWeiyangDropTable Load(PvfResourceProvider resources)
    {
        const string root="etc/gcontents/200618_miangdevilpalace/";
        string floor=resources.ReadText(root+"droptable/floor_1.etc",1048576);
        string options=resources.ReadText(root+"optiondata/floor_2.etc",1048576);
        var boss=Section(floor,"boss");
        var tickets=Integers(Section(boss,"group single play"));
        static int Weight(ImmutableArray<int> table,int id)
        {
            for(int i=0;i+1<table.Length;i+=2)
                if(table[i]==id&&table[i+1] is >0 and <=100000)return table[i+1];
            throw new InvalidDataException("Missing first-floor Weiyang drop weight");
        }
        static int Green(string section)
        {
            var groups=Blocks(section,"group");
            if(groups.Length!=2)throw new InvalidDataException("Unexpected jade drop groups");
            return Weight(Integers(groups[1]),400410182);
        }
        var groups=ImmutableArray.CreateBuilder<LocalWeiyangOptionGroup>();
        foreach(string block in Blocks(Section(options,"compass"),"group"))
        {
            var fields=Integers(block);
            if(fields.Length<3||fields.Length%2==0)throw new InvalidDataException("Invalid compass option group");
            if(fields[0]<=0)continue;
            var choices=ImmutableArray.CreateBuilder<(byte,int)>();
            for(int i=1;i<fields.Length;i+=2)
                if(fields[i+1]>0)choices.Add((checked((byte)fields[i]),fields[i+1]));
            if(choices.Count>0)groups.Add(new(fields[0],choices.ToImmutable()));
        }
        if(groups.Count<2)throw new InvalidDataException("Second-floor compass requires two option groups");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("WeiyangGround/v1:"+floor+options)));
        return new(hash,Green(Section(floor,"common")),Green(boss),Weight(tickets,490015200),Weight(tickets,490015207),groups.ToImmutable());
    }
}
