using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalFavorCatalog
{
    public static LocalFavorRules Load(PvfResourceProvider pvf)
    {
        var config=new GiftResourceScript(pvf.ReadText("etc/npcfavorsystem.etc",1048576));
        var leaders=GiftResourceScript.Integers(config.Last("total favor leader npc")).ToHashSet();
        var npcs=new Dictionary<uint,LocalFavorRule>();
        var shared=new Dictionary<uint,uint>();
        foreach(var (key,path) in pvf.ReadIndex("npc",1048576).Entries)
        {
            if(key<=0)continue;
            var id=(uint)key;
            var text=pvf.ReadText(path,1048576);
            if(!leaders.Contains(id)&&!text.Contains("[favor sharing]",StringComparison.Ordinal))continue;
            var npc=new GiftResourceScript(text);
            if(leaders.Contains(id))
            {
                var bounds=GiftResourceScript.Integers(npc.Last("favor level point"));
                if(bounds is not [_,>0,_]||bounds[2]<bounds[1])throw new InvalidDataException($"好感阶段配置异常 {id}");
                var branch=GiftResourceScript.Numbers(npc.Last("favor ban character job"));
                npcs.Add(id,new(id,(int)bounds[1],(int)bounds[2],npc.JobMask("favor ban character job"),
                    branch.Length==0?(byte)0:checked((byte)branch[0])));
            }
            else if(GiftResourceScript.Integers(npc.Last("favor sharing"),true) is [var primary]&&leaders.Contains(primary))
                shared.Add(id,primary);
        }
        foreach(var (alias,primary) in shared)npcs.Add(alias,npcs[primary]);
        var gifts=new Dictionary<(uint,uint),LocalFavorGift>();
        uint cost=GiftResourceScript.Integers(config.Last("favor gift item count")).Single();
        foreach(var row in GiftResourceScript.Integers(config.Last("favor level point up")).Chunk(3))
            gifts.Add((0,row[0]),new(cost,(int)row[1],(int)row[2]));
        foreach(var row in GiftResourceScript.Numbers(config.Last("extra favor gift")).Chunk(5))
            gifts.Add((row[0]==-1?0u:checked((uint)row[0]),(uint)row[1]),new((uint)row[2],(int)row[3],(int)row[4]));
        var palette=GiftResourceScript.Numbers(config.Last("npc color map")).Chunk(4).Select(c=>checked((byte)c[0])).ToImmutableHashSet();

        // 本版 favorite npc 使用类别，NPC 可指向同源的剧情形态。六条专属礼物条件来自台湾 ChallengeCatalog。
        string challenge=pvf.ReadText("etc/adventurersystem/adventurechallenge.etc",1048576);
        var byCategory=LocalMercenaryCatalog.ReadChallenges(challenge).Where(c=>c.Tab==4&&c.Target==1).ToDictionary(c=>c.Category);
        var special=new Dictionary<uint,uint>{{4010,10310269},{4011,10310270},{4012,10310271},{4013,10310271},{4014,10310273},{4015,10310280}};
        var tasks=ImmutableArray.CreateBuilder<LocalFavorChallenge>();
        foreach(var pair in GiftResourceScript.Integers(new GiftResourceScript(challenge).Last("favorite npc")).Chunk(2))
        {
            var item=special.GetValueOrDefault(pair[0]);uint owner=npcs[pair[1]].Owner;
            if(item!=0&&!gifts.ContainsKey((owner,item))&&!gifts.ContainsKey((0u,item)))throw new InvalidDataException("好感挑战缺少指定礼物");
            tasks.Add(new(byCategory[(ushort)pair[0]].Id,owner,item));
        }
        return new(){MinLevel=(byte)config.Scalar("favor condition level",0),Limit=(byte)config.Scalar("favor gift limit",0),
            Npcs=npcs,Gifts=gifts,Challenges=tasks.ToImmutable(),Palette=palette};
    }
}
