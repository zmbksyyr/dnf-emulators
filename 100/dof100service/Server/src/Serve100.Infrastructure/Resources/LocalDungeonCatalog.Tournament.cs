using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal sealed record TournamentResource(LocalTournamentDefinition Definition,string ResourceHash);
    private sealed record TournamentBranch(int Gate,LocalQuestDefinition Quest,LocalDungeonDefinition Dungeon,
        LocalTournamentDefinition Tournament);

    public static ImmutableArray<uint> TournamentRewardTemplates {get;}=[3329,3323];

    public LocalDungeonDefinition? SoloArena(uint id)
    {
        var map=Current().Advancement.FirstOrDefault(row=>row.Dungeon.Id==id&&row.Dungeon.Tournament!=null)?.Dungeon;
        return map is null?null:map with {QuestConnections=ImmutableHashSet<ushort>.Empty};
    }

    private ImmutableArray<TournamentBranch> BuildTournament(ResourceIndex worlds,ResourceIndex dungeons,
        ResourceIndex maps,ResourceIndex monsters)
    {
        if(quests is null)return [];
        if(!worlds.Entries.TryGetValue(16,out var worldPath))throw new InvalidDataException("Tournament world16 is missing");
        string world=resources.ReadText(worldPath,Budget);
        var branches=ImmutableArray.CreateBuilder<TournamentBranch>();
        foreach(var (id,arenaId) in new (uint,uint)[]{(123,95265),(124,95266)})
        {
            if(!dungeons.Entries.TryGetValue(id,out var dungeonPath)||!maps.Entries.TryGetValue(arenaId,out var arenaPath))
                throw new InvalidDataException("Tournament dungeon or arena is absent");
            string dungeon=resources.ReadText(dungeonPath,Budget),arena=resources.ReadText(arenaPath,Budget);
            var parsed=ParseTournament(id,arenaId,dungeon,arena,code=>monsters.Entries.TryGetValue(code,out var path)
                ?resources.ReadText(path,Budget):throw new InvalidDataException("Tournament opponent is absent from the monster index"));
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(parsed.ResourceHash+"\n"+world)));
            var room=new LocalDungeonRoom(0,0,arenaId,[],1){NpcTemplates=UnconditionalNpcs(arena),PassiveObjectCodes=PassiveObjects(arena)};
            foreach(ushort questId in AdvancementSelectors(world,id).Order())
            {
                var quest=quests.Get(questId);
                if(quest is not {UnsupportedReason:null,Kind:LocalQuestKind.ClearMap,AdvancementChain:3}
                    ||quest.Data.Length!=1||quest.Data[0]!=arenaId)continue;
                var definition=new LocalDungeonDefinition(id,75,0,0,0,room)
                {
                    Rooms=[room],ResourceHash=hash,QuestConnections=ImmutableHashSet.Create(questId),Difficulty=2,
                    DisableDrops=true,DisableExperience=true,UsesOrdinaryRewards=false
                };
                branches.Add(new(16,quest,definition,parsed.Definition));
            }
        }
        return branches.ToImmutable();
    }

    // These resources have no ordinary [map specification]. Their arena and
    // opponent list belong to NOTI372/373 and must not enter ParseDefinition.
    internal static TournamentResource ParseTournament(uint dungeonId,uint arenaId,string dungeon,string arena,
        Func<uint,string> readMonster)
    {
        if(dungeonId is not (123 or 124)||arenaId!=(dungeonId==123?95265U:95266U)
            ||dungeon.Length>Budget||arena.Length>Budget)
            throw new InvalidDataException("Unknown awakening tournament resource");
        long Scalar(string text,string tag)
        {
            if(Matches(text,@"^\["+Regex.Escape(tag)+@"\]").Count()!=1
                ||!long.TryParse(Section(text,tag).Trim(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value))
                throw new InvalidDataException("Tournament scalar is missing or malformed: "+tag);
            return value;
        }
        long[] Integers(string text)
            =>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(token=>
                long.TryParse(token,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value)
                    ?value:throw new InvalidDataException("Tournament integer row is malformed")).ToArray();
        foreach(var (tag,value) in new (string,long)[]{("tournament dungeon",1),("minimum required level",75),
            ("basis level",75),("designate dungeon difficulty",2),("enter without fatigue",1),
            ("tournament round fatigue",0),("limit party count",1)})
            if(Scalar(dungeon,tag)!=value)throw new InvalidDataException("Tournament qualification changed: "+tag);
        foreach(string tag in new[]{"disable drop item","disable exp","no fatigue"})
            if(Matches(dungeon,@"^\["+Regex.Escape(tag)+@"\]").Count()!=1||!string.IsNullOrWhiteSpace(Section(dungeon,tag)))
                throw new InvalidDataException("Tournament reward restriction changed: "+tag);
        if(Match(dungeon,@"^\[disable clear reward\]").Success)
            throw new InvalidDataException("Tournament fixed rewards are disabled by the resource");
        if(Scalar(arena,"dungeon")!=dungeonId||Matches(dungeon,@"^\[maze info\]").Count()!=1
            ||Match(dungeon,@"^\[map specification\]").Success||Section(dungeon,"size").Trim()!="1 1"
            ||Block(dungeon,"start map").Trim()!="0 0"||Block(dungeon,"boss map").Trim()!="0 0")
            throw new InvalidDataException("Tournament arena connection changed");
        uint reward=dungeonId==123?3329U:3323U;
        if(!Integers(Block(dungeon,"reward item rate")).SequenceEqual(new long[]{reward,100,1})
            ||!Integers(Block(dungeon,"tournament clear reward exp")).SequenceEqual(new long[]{0,0,1,0,2,0,3,0,4,0}))
            throw new InvalidDataException("Tournament fixed reward changed");
        if(Matches(arena,@"^\[tournament enemies\]").Count()!=1||Matches(arena,@"^\[/tournament enemies\]").Count()!=1)
            throw new InvalidDataException("Tournament requires one complete enemy list");
        string body=Block(arena,"tournament enemies");
        var header=Regex.Match(body,@"\A\s*1\s+`\[monster\]`\s*",RegexOptions.CultureInvariant);
        if(!header.Success)throw new InvalidDataException("Tournament enemy category changed");
        string rowsText=body[header.Length..];
        var rows=Regex.Matches(rowsText,@"\G\s*(\d+)\s+(\d+)\s+`([^`\r\n]+)`\s*",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(rows.Count!=15||rows[^1].Index+rows[^1].Length!=rowsText.Length)
            throw new InvalidDataException("Tournament requires fifteen complete opponent rows");
        var enemies=ImmutableArray.CreateBuilder<LocalTournamentEnemy>(15);
        var codes=new HashSet<uint>();
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void AddSource(string source)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(source);
            hash.AppendData(BitConverter.GetBytes(bytes.Length));hash.AppendData(bytes);
        }
        AddSource(dungeonId.ToString(CultureInfo.InvariantCulture));AddSource(arenaId.ToString(CultureInfo.InvariantCulture));
        AddSource(dungeon);AddSource(arena);
        foreach(Match row in rows)
        {
            if(!uint.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint code)||code==0||!codes.Add(code)
                ||!int.TryParse(row.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int parameter)||parameter is not (300 or 600 or 900))
                throw new InvalidDataException("Tournament opponent identity or resource parameter is invalid");
            string template=readMonster(code);
            if(string.IsNullOrWhiteSpace(template)||template.Length>Budget)
                throw new InvalidDataException("Tournament opponent template is missing or oversized");
            long[] levels=Integers(Section(template,"level"));
            if(levels.Length!=2||levels[0]<1||levels[1]<levels[0]||levels[1]>255)
                throw new InvalidDataException("Tournament opponent level range is invalid");
            AddSource(code.ToString(CultureInfo.InvariantCulture));AddSource(template);
            enemies.Add(new(code,parameter,row.Groups[3].Value));
        }
        return new(new(arenaId,75,enemies.MoveToImmutable(),reward),Convert.ToHexString(hash.GetHashAndReset()));
    }
}
