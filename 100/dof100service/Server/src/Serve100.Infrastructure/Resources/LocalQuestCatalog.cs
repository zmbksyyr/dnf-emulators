using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog(PvfResourceProvider resources,int experienceMultiplier=1) : ILocalQuestCatalog,ILocalPastQuestCatalog,ILocalQuestTicketCatalog,ILocalDungeonEntryQuestCatalog
{
    private readonly LocalExperienceEventPolicy _experienceEvent=new(experienceMultiplier);
    private ImmutableDictionary<ushort,LocalQuestDefinition> _quests=ImmutableDictionary<ushort,LocalQuestDefinition>.Empty;
    private ImmutableDictionary<ushort,LocalQuestExperiencePolicy> _experience=ImmutableDictionary<ushort,LocalQuestExperiencePolicy>.Empty;
    private LocalQuestExperienceTable? _table;
    public ImmutableArray<ushort> StoryBookIds {get;private set;}=[];
    public ImmutableArray<LocalQuestDefinition> All {get;private set;}=[];
    public ImmutableArray<uint> MaterialTemplateIds=>_quests.Values.Where(q=>q.UnsupportedReason is null)
        .SelectMany(q=>q.Materials).Select(m=>m.Template).Distinct().Order().ToImmutableArray();
    public ImmutableArray<uint> RewardTemplateIds=>_quests.Values.Where(q=>q.UnsupportedReason is null).SelectMany(q=>q.Rewards.Concat(q.RewardRows.Select(r=>r.Item)).Concat(q.SelectionRewardRows.Select(r=>r.Item))).Select(r=>r.Template).Concat(_quests.Values.Where(q=>q.UnsupportedReason is null).SelectMany(q=>q.DropRules).Select(r=>r.Template)).Concat(_quests.Values.Where(q=>q.Id==2674&&q.Kind==LocalQuestKind.DuelTraining&&q.UnsupportedReason is null).Select(_=>LocalQuestDuelTraining.Manual)).Concat(TicketQuests.Where(q=>q.UnsupportedReason is null).SelectMany(q=>q.TitleRewards.Concat(q.LegacyUpperAwakening?q.Rewards.Select(r=>r.Template):[]))).Distinct().Order().ToImmutableArray();
    public LocalQuestDefinition? Get(ushort id)=>_quests.GetValueOrDefault(id);

    private sealed record PreparedRows(ImmutableDictionary<ushort,LocalQuestDefinition> Quests,
        ImmutableDictionary<ushort,LocalQuestExperiencePolicy> Experience,ImmutableArray<LocalPastQuestDefinition> Past,
        ImmutableArray<LocalQuestTicketQuestDefinition> Tickets);
    private sealed record CachedRows([property:JsonConverter(typeof(PreparedRowsConverter))] PreparedRows Value);

    // Answer requirements are value tuples in the three quest definition types.
    private sealed class PreparedRowsConverter : JsonConverter<PreparedRows>
    {
        private static readonly JsonSerializerOptions QuestJson=new(){IncludeFields=true,MaxDepth=128};
        public PreparedRowsConverter(){ }
        public override PreparedRows? Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
            =>JsonSerializer.Deserialize<PreparedRows>(ref reader,QuestJson);
        public override void Write(Utf8JsonWriter writer,PreparedRows value,JsonSerializerOptions options)
            =>JsonSerializer.Serialize(writer,value,QuestJson);
    }

    public int Prepare(IEnumerable<ushort>? ids=null)
    {
        // Native100 indexes quests in list/quest.lst. Its full entries point
        // into n_quest/; the script directory is not the index category.
        var index=resources.ReadIndex("quest",1024*1024);var selected=ids?.ToHashSet();
        // The story book directory includes play-only chapters outside ordinary quest acceptance.
        StoryBookIds=index.Entries.Where(p=>p.Key is >0 and <30000&&(selected is null||selected.Contains((ushort)p.Key))
            &&p.Value.StartsWith("n_quest/StoryBook/",StringComparison.OrdinalIgnoreCase))
            .Select(p=>(ushort)p.Key).Order().ToImmutableArray();
        const string ticketPolicyPath="etc/chn_questclearcoupon.etc";
        try{TicketPolicy=ParseTicketPolicy(resources.ReadText(ticketPolicyPath,1024*1024),resources.Probe(ticketPolicyPath).Sha256);}
        catch(FileNotFoundException){TicketPolicy=LocalQuestTicketPolicy.Empty with {UnsupportedReason="Native action110 table is absent"};}
        _table=LocalQuestExperienceTable.Parse(resources.ReadText("n_quest/questparameter.etc",1024*1024));
        // The full directory depends only on this provider's immutable resources.
        // Explicit subsets still read just their own rows and title rewards.
        var prepared=selected is null
            ?resources.Cached("quest-catalog","town-quest-guides-v15",()=>new CachedRows(PrepareRows(index,null))).Value
            :PrepareRows(index,selected);
        _quests=prepared.Quests;_experience=prepared.Experience;PastQuests=prepared.Past;TicketQuests=prepared.Tickets;
        All=_quests.Values.OrderBy(q=>q.Id).ToImmutableArray();
        PrepareEntryOffers();
        return _quests.Count;
    }

    private PreparedRows PrepareRows(ResourceIndex index,HashSet<ushort>? selected)
    {
        var rows=ImmutableDictionary.CreateBuilder<ushort,LocalQuestDefinition>();var policies=ImmutableDictionary.CreateBuilder<ushort,LocalQuestExperiencePolicy>();
        var past=ImmutableArray.CreateBuilder<LocalPastQuestDefinition>();
        var tickets=ImmutableArray.CreateBuilder<LocalQuestTicketQuestDefinition>();
        var townRoutes=new TownRouteCatalog(resources);
        var childRanges=new LocalQuestChildRangeResources(resources,townRoutes);
        foreach(var entry in index.Entries)
        {
            if(entry.Key is <=0 or >=30000 || selected is not null&&!selected.Contains((ushort)entry.Key))continue;
            ushort id=(ushort)entry.Key;string text=resources.ReadText(entry.Value,1024*1024);
            bool npcRange=false;
            try{tickets.Add(ParseTicket(id,text));}
            catch(InvalidDataException ex){tickets.Add(UnsupportedTicket(id,text,ex.Message));}
            try{if(ParsePast(id,text) is {} skippable)past.Add(skippable);}
            catch(InvalidDataException){/* Unknown skip qualification remains ineligible. */}
            try
            {
                var quest=StoryBookIds.Contains(id)?ParseStoryBook(id,text):Parse(id,text);
                npcRange=quest is {Kind:LocalQuestKind.ReachRange,Subtype:0};
                if(npcRange)quest=quest.Grade=="sub"?childRanges.Prepare(quest):MainlineNpcRangeResources.Prepare(resources,townRoutes,quest);
                if(quest.Kind==LocalQuestKind.UseItemAndMeetNpc)quest=LocalCommunicatorResources.Prepare(resources,quest);
                if(quest.Kind==LocalQuestKind.Question)
                {
                    var target=LocalQuestQuestionResources.Prepare(resources,quest);
                    quest=quest with {NpcRangeTarget=target,Hash=Hash(quest.Hash+"\n"+target.ResourceHash)};
                }
                if(quest.Kind==LocalQuestKind.Cinematic)
                {
                    var movies=resources.ReadIndex("cinematic",1024*1024);
                    if(!movies.Entries.TryGetValue(checked((uint)quest.Data[0]),out string? path))throw new InvalidDataException("Supported quest movie is missing");
                    string movie=resources.ReadText(path,1024*1024);
                    int movieMap=LocalGameplayResourceText.Scalar(movie,"MAP",0);
                    if(LocalGameplayResourceText.Blocks(movie,"SCENARIO").Length!=1)
                        throw new InvalidDataException("Quest movie is not a scenario");
                    if(quest.TownCinematicTarget is not null)
                    {
                        if(movieMap!=-1)throw new InvalidDataException("Town quest movie is not a town scenario");
                    }
                    else
                    {
                        if(movieMap<=0||quest.DestinationDungeons.IsEmpty)throw new InvalidDataException("Dungeon movie has no positive map and dungeon binding");
                        string movieHash=resources.Probe(path).Sha256;
                        quest=quest with {DungeonCinematicTarget=new((uint)quest.Data[0],(uint)movieMap,movieHash),Hash=Hash(quest.Hash+"\n"+movieHash)};
                    }
                }
                rows.Add(id,quest);
                // 副职业任务没有 [difficulty]，原表不给经验。
                var policy=ExperiencePolicy(text);
                policies.Add(id,policy.Difficulty.Length==0&&LocalExpertJobRules.Route(id) is not null?policy with {NoExperience=true}:policy);
            }
            catch(InvalidDataException ex){rows.Add(id,Unsupported(id,text,ex.Message));}
            catch(FileNotFoundException ex) when(id is 3868 or 3869 or 12122||npcRange){rows.Add(id,Unsupported(id,text,ex.Message));}
        }
        PrepareBladeStory(index,selected,rows,policies);
        return new(rows.ToImmutable(),policies.ToImmutable(),past.OrderBy(q=>q.Id).ToImmutableArray(),
            PrepareTicketTitles(tickets.OrderBy(q=>q.Id).ToImmutableArray()));
    }
    private static LocalQuestDefinition ParseStoryBook(ushort id,string text)
    {
        string Tag(string name)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,name));
        ImmutableArray<int> Data(string name)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name));
        bool meet=id is 3100 or 3101;
        if(Tag("grade")!="side"||Tag("job")!="all"||Data("grow type") is not [-1]
            ||Data("level") is not [>=1 and <=100,10000]||Data("sub type") is not [-1]
            ||Tag("reward type")!="item"||Data("reward int data") is not [0,0]
            ||(meet?Tag("type")!="meet npc"||Data("int data") is not [2]||Data("complete npc index") is not [2]
                    :Tag("type")!="play only"||!Data("int data").IsEmpty||Data("complete npc index") is not [-1]))
            throw new InvalidDataException("Story chapter has a different objective or reward");
        return new(id,meet?LocalQuestKind.MeetNpc:LocalQuestKind.StoryBook,-1,Data("int data"),Hash(text),
            (byte)Data("level")[0],100,-1,-1,-1,"side",0,[],[],[],[],[],[],[],[],null)
            {Name=LocalGameplayResourceText.Blocks(text,"name").FirstOrDefault()?.Trim('`').Trim()??""};
    }
    public uint ExperienceReward(LocalQuestDefinition quest,byte level)
    {
        // Archived activity introduction is reopened for already level100 characters.
        // The matching archive ends its EXP table at90; no level100 EXP is fabricated.
        if(quest.FateIntroduction||quest.FateDungeon)return 0;
        if(quest.LevelExperiencePercent>0)
        {
            if(level>=LocalProgressionRules.MaximumLevel)return 0;
            long span=_levelThresholds[level-1]-(level==1?0:_levelThresholds[level-2]);
            return _experienceEvent.Apply(checked((uint)(span*quest.LevelExperiencePercent/100)));
        }
        if(_table is null || !_experience.TryGetValue(quest.Id,out var policy))throw new InvalidDataException("Quest experience policy is unsupported or unprepared");
        uint ordinaryReward=_table.Calculate(policy,level);
        return _experienceEvent.Apply(ordinaryReward);
    }
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    private static int Job(string text){string tag=LocalGameplayResourceText.Tag(text);int value=Array.IndexOf(Jobs,tag);return tag is "" or "all"?-1:value>=0?value:throw new InvalidDataException("Unknown quest job restriction");}
    public static LocalQuestDefinition Parse(ushort id,string text)
    {
        string Tag(string name)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,name));
        ImmutableArray<int> Data(string name)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name));
        int Scalar(string name,int fallback)=>LocalGameplayResourceText.Scalar(text,name,fallback);
        bool legacyUpper=IsLegacyUpperAwakening(id,text);
        bool fateIntroduction=id is 8884 or 8885 && Scalar("event",0)==1 && Scalar("show quest on event",0)==4171
            && Tag("grade")=="special" && Tag("type")=="meet npc" && Scalar("npc index",0)==400001285
            && Scalar("complete npc index",0)==(id==8884?400001285:400001287)
            && Data("int data").SequenceEqual(new[]{id==8884?400001285:400001287})
            && Data("level").SequenceEqual(new[]{100,10000}) && Scalar("synchronization account quest",0)==1
            && Data("pre required quest").SequenceEqual(id==8884?Array.Empty<int>():new[]{8884})
            && Tag("reward type")=="item" && Data("reward int data").SequenceEqual(new[]{0,100});
        bool fateDungeon=id==8886 && Scalar("event",0)==1 && Scalar("show quest on event",0)==4171
            && Tag("grade")=="special" && Tag("type")=="clear a dungeon"
            && Scalar("npc index",0)==400001287 && Scalar("complete npc index",0)==400001287
            && Data("int data").SequenceEqual(new[]{400001963,-1})
            && Data("level").SequenceEqual(new[]{100,10000}) && Scalar("synchronization account quest",0)==1
            && Data("pre required quest").SequenceEqual(new[]{8885})
            && Tag("reward type")=="item" && Data("reward int data").SequenceEqual(new[]{0,100});
        foreach(string name in new[]{"clear reward item","account collision quest","event quest","is account quest","expertjob level"})
            if(LocalGameplayResourceText.Section(text,name).Length>0)throw new InvalidDataException("Quest owner/reward is unsupported: "+name);
        // Native [account quest] is a presence flag and is commonly empty.
        // These three non-NPC listings have explicit character, prerequisite and reward data.
        bool hiddenStory=Scalar("exposed by npc",1)==0 && (id switch
        {
            4740=>Tag("grade")=="epic"&&Tag("type")=="meet npc"&&Scalar("npc index",0)==6
                &&Scalar("complete npc index",0)==159&&Data("int data") is [159]&&Data("level") is [35,10000]
                &&Tag("reward type")=="item"&&Data("reward int data") is [0,0],
            12463=>Tag("grade")=="epic"&&Tag("type")=="clear map"&&Tag("job")=="at swordman"
                &&Scalar("grow type",-1)==5&&Scalar("grow number",-1)==0&&Scalar("job change quest",0)==2
                &&Data("level") is [50,10000]&&Data("int data") is [53546]&&Data("dungeon info") is [7123,-1]
                &&Data("pre required quest") is [3356]&&Data("collision quest").Contains(12462)
                &&Tag("reward type")=="awakening type"&&Data("reward int data") is [1],
            12829=>Tag("grade")=="side"&&Tag("type")=="seeking"&&Scalar("npc index",0)==332
                &&Scalar("complete npc index",0)==-1&&Data("level") is [85,10000]&&Data("pre required quest") is [3779]
                &&Data("int data") is [3262,100]&&Tag("reward type")=="item"
                &&Data("reward int data") is [10095688,3,10095689,3,10095690,3,10095687,1],
            _=>false
        });
        if(LocalGameplayResourceText.Blocks(text,"account quest").Length>0 || Scalar("event",0)!=0 && !fateIntroduction && !fateDungeon
            || Scalar("creature kind",-1)>=0 || Scalar("expert job type",-1)>=0 || Scalar("is event",0)!=0 || Scalar("is account",0)!=0 || Scalar("exposed by npc",1)==0&&!legacyUpper&&!hiddenStory)
            throw new InvalidDataException("Event/account/creature/profession/hidden quest eligibility is unsupported");
        // Native grade24 is mission, distinct from repeat4 and daily mission26.
        // Daily collection IDs use a character day cycle; event/account quests
        // and other recurring objective owners are not opened by this parser.
        string grade=Tag("grade");
        bool dailyCollection=grade=="daily mission"&&LocalDailyQuestRules.IsKnown(id)&&Tag("type")=="seeking"
            &&Data("main quest").IsEmpty&&Scalar("job change quest",0)==0&&Data("casecade clear").IsEmpty;
        // Episode is a narrative grade, not the event/account ownership flag.
        // Restore ordinary episode objectives without relaxing the guards above
        // or changing the resource identity held by already accepted quests.
        bool autoClear=grade=="automission"&&Tag("type")=="clear a dungeon"&&Tag("reward type")=="percent exp";
        bool districtHunt=grade=="auto daily mission"&&Tag("type")=="hunt monster";
        bool autoDaily=grade=="daily mission"&&(id==6117&&Tag("type")=="hunt monster"||id==8926&&Tag("type")=="condition under clear"
            ||id==8746&&Tag("type")=="raid phase clear");
        if(grade is not ("" or "normal" or "side" or "sub" or "epic" or "episode" or "mission" or "achievement" or "common unique" or "realization" or "system")
            &&!fateIntroduction&&!fateDungeon&&!dailyCollection&&!autoClear&&!districtHunt&&!autoDaily)
            throw new InvalidDataException("Repeated/daily or unknown quest grade is unsupported");
        int subtype=Scalar("sub type",-1);var data=Data("int data");
        bool production=Tag("type")=="epic production"&&data.IsEmpty&&grade=="side"&&subtype==-1
            &&Scalar("npc index",0)==17&&Scalar("complete npc index",0)==17&&Tag("reward type")=="item"
            &&(id,Data("level"),Data("pre required quest"),Data("reward int data")) is
                (10024,[55,10000],[10023],[10163130,2]) or (10026,[85,10000],[10025],[10302653,1]);
        if(data.IsEmpty&&!production)throw new InvalidDataException("Quest objective data is empty");
        bool towerClear=id is 2929 or 6400&&grade=="side"&&subtype==6&&Scalar("npc index",0)==72
            &&Tag("type")=="clear a dungeon"&&data.Length%2==0&&data.Chunk(2).All(pair=>pair[1]==-1
                &&(id==2929?pair[0] is >=5115 and <=5214:pair[0] is >=7601 and <=7620 or >=7651 and <=7660 or >=7701 and <=7703));
        string type=Tag("type");var kind=type switch {"meet npc"=>LocalQuestKind.MeetNpc,"clear map"=>LocalQuestKind.ClearMap,
            "epic production" when production=>LocalQuestKind.EpicProduction,
            "clear a dungeon" when towerClear=>LocalQuestKind.ClearCondition,
            "custom quest" when id is >=8737 and <=8742=>LocalQuestKind.SirocoTrial,
            "raid phase clear" when id==8743=>LocalQuestKind.RaidClear,
            "raid phase clear" when (id,grade,subtype,data) is
                (8744,"side",1,[0,6,1,-1,1,6,1,-1]) or (8746,"daily mission",3,[0,6,2,-1,1,6,2,-1])
                or (16001,"side",0,[0,6,5,-1,1,6,5,-1]) or (12435,"side",4,[0,7,5,1,1,7,5,1])=>LocalQuestKind.RaidClear,
            "custom multi condition" when id is 6401 or 6402 or 6403&&grade=="side"&&subtype==1&&data is [1,0,0,0]
                &&Scalar("npc index",0)==72&&Data("pre required quest") is [var prior]&&prior==id-1=>LocalQuestKind.Dazzlement,
            "ui click" when id==12196&&grade=="episode"&&subtype==6&&data is [2]
                &&Scalar("npc index",0)==100000198&&Scalar("complete npc index",0)==100000198
                &&Data("level") is [96,10000]&&Data("pre required quest") is [12122]
                &&Regex.IsMatch(LocalGameplayResourceText.Section(text,"go guide"),@"^\s*76\s+0\s+100000199\s+-1\s+")
                =>LocalQuestKind.StormLaneNavigation,
            "pvp quest" when id is 4742 or 4744=>LocalQuestKind.DuelRank,
            "hunt enemy"=>LocalQuestKind.HuntEnemy,"hunt monster"=>LocalQuestKind.HuntMonster,"seeking"=>LocalQuestKind.Seeking,
            "seek n meet npc"=>LocalQuestKind.SeekAndMeetNpc,"quest clear"=>LocalQuestKind.QuestClear,"reach the range"=>LocalQuestKind.ReachRange,
            "condition under clear"=>LocalQuestKind.ClearCondition,"look cinematic"=>LocalQuestKind.Cinematic,"question"=>LocalQuestKind.Question,"custom quest" or "self disjoint item" when LocalExpertJobRules.Route(id)?.Final==id=>LocalQuestKind.ExpertPractice,"use item n meet npc"=>LocalQuestKind.UseItemAndMeetNpc,"custom multi condition" when LocalQuestDuelTraining.IsKnown(id)=>LocalQuestKind.DuelTraining,"clear a dungeon" when fateDungeon=>LocalQuestKind.FateDungeon,
            // [裂缝注视者]被蚕食的裂缝：通关剧情本 100002576，目标行与 condition under clear 同形。
            "clear a dungeon" when (autoClear||grade is "episode" or "side" or "mission")&&subtype==6
                &&data is [>0,>=-1 and <=4]=>LocalQuestKind.ClearCondition,
            _=>throw new InvalidDataException("Quest objective has no migrated owner: "+type)};
        // 深渊和时空裂缝以任务完成标志开放入口。奖励参数是功能标志或副本 ID，不能当作物品发放。
        bool unlock=grade=="side"&&kind==LocalQuestKind.MeetNpc
            &&Tag("reward type") is "hell challenge" or "inferno challenge" or "hell legend" or "cosmo challenge"
            &&Scalar("job change quest",0)==0
            &&Scalar("npc index",0)>0&&Data("main quest").IsEmpty&&Data("casecade clear").IsEmpty
            &&(id,subtype,data,Scalar("complete npc index",0),Tag("reward type"),Data("reward int data")) switch
            {
                (6880 or 4391 or 4539 or 2002 or 2900 or 6080,1,[45],-1,"hell challenge",[1])=>Scalar("npc index",0)==45,
                (5783,1,[45],45,"inferno challenge",[7542]) or (10104,1,[45],45,"inferno challenge",[7527])
                    or (10106,1,[45],45,"inferno challenge",[7530]) or (10108,1,[45],45,"inferno challenge",[7533])
                    or (10110,1,[45],45,"inferno challenge",[7539])=>true,
                (6081,-1,[609],-1,"hell legend",[291100268])=>Scalar("npc index",0)==609,
                (10112,-1,[486],486,"cosmo challenge",[7191])=>true,
                _=>false
            };
        var materials=ImmutableArray<LocalQuestItemRequirement>.Empty;var children=ImmutableArray<ushort>.Empty;uint goldRequirement=0;
        LocalQuestTownCinematicTarget? cinematicTarget=null;byte questionChoices=0;
        if(id is >=8736 and <=8743)
        {
            // 希洛克七个并行试炼无单独经验或物品，只有主任务交付一次奖励。
            bool shape=id switch
            {
                8736=>grade=="mission"&&kind==LocalQuestKind.QuestClear&&subtype==-1
                    &&data is [8737,8738,8739,8740,8741,8742,8743]&&Data("pre required quest") is [12312]
                    &&Scalar("cant giveup",0)==3&&Data("reward int data") is [490018170,1],
                8743=>kind==LocalQuestKind.RaidClear&&subtype==2&&Data("check count") is [12,0,0]
                    &&data is [0,6,12,-1,1,6,12,-1],
                _=>kind==LocalQuestKind.SirocoTrial&&subtype==3&&data is [var count,0,0]&&count==(id<8740?10:5)
            };
            if(!shape||Scalar("npc index",0)!=100000374||Scalar("complete npc index",0)!=-1
                ||Data("level") is not [100,10000]||Tag("reward type")!="item"
                ||id!=8736&&(grade!="sub"||Data("main quest") is not [8736]
                    ||Data("reward int data") is not [0,0]||!ExperiencePolicy(text).NoExperience))
                throw new InvalidDataException("Siroco trial objective or reward differs from its raid mission");
        }
        if(kind==LocalQuestKind.DuelTraining||id is >=2676 and <=2679 or 4740 or 4742 or 4744)
            RequireDuelStory(id,text,grade,kind,subtype,data);
        switch(kind)
        {
            case LocalQuestKind.DuelTraining:
            case LocalQuestKind.DuelRank:
                break;
            case LocalQuestKind.UseItemAndMeetNpc:LocalCommunicatorResources.Parse(id,grade,subtype,data,text);break;
            case LocalQuestKind.Question:questionChoices=LocalQuestQuestionResources.Parse(id,grade,subtype,data,text);break;
            case LocalQuestKind.MeetNpc:
                // This native scroll hand-in uses subtype1, but retains the same
                // explicit NPC callback and permanent reward/skill-effect owner.
                bool scroll=id==12313&&subtype==1&&grade=="achievement"&&Scalar("job change quest",0)==4
                    &&data.SequenceEqual(new[]{100000263})&&Scalar("npc index",0)==100000263
                    &&Data("pre required quest").SequenceEqual(new[]{12301})
                    &&Data("casecade clear").SequenceEqual(new[]{6413})
                    &&Data("level").SequenceEqual(new[]{100,10000})
                    &&Tag("reward type")=="item"&&Data("reward int data").SequenceEqual(new[]{10313702,1});
                bool oculusIntroduction=id==6225&&subtype==1&&grade=="episode"
                    &&data.SequenceEqual(new[]{100000320})&&Scalar("npc index",0)==100000327
                    &&Scalar("complete npc index",0)==100000320&&Data("pre required quest").SequenceEqual(new[]{12167})
                    &&Data("level").SequenceEqual(new[]{100,10000})&&Tag("reward type")=="item"
                    &&Data("reward int data").SequenceEqual(new[]{0,0});
                // [代号 : 希望] 追击佧修派：替代 NPC 只改变剧情中的人物，交付目标仍为 611。
                bool hopeIntroduction=id==6170&&subtype==1&&grade=="side"
                    &&data.SequenceEqual(new[]{611})&&Scalar("npc index",0)==607&&Scalar("complete npc index",0)==611
                    &&Data("pre required quest").SequenceEqual(new[]{6045})&&Data("level").SequenceEqual(new[]{95,10000})
                    &&Tag("reward type")=="item"&&Data("reward int data").SequenceEqual(new[]{0,0});
                // 奔赴前线：从 28 接取，交给假面骑士；与普通超时空之战任务无关。
                bool fiendWarIntroduction=id==8672&&subtype==1&&grade=="side"&&data is [618]
                    &&Scalar("npc index",0)==28&&Scalar("complete npc index",0)==618
                    &&Data("pre required quest").IsEmpty&&Data("level") is [95,10000]
                    &&Tag("reward type")=="item"&&Data("reward int data") is [0,0];
                bool dialogue=subtype==1&&grade is "episode" or "side"&&data is [>0]&&Scalar("complete npc index",0)==data[0]
                    &&Scalar("npc index",0)>0&&Scalar("job change quest",0)==0&&Tag("reward type")=="item";
                // 部分支线由同一位 NPC 接取和会面，-1 表示没有额外的交付 NPC。
                bool sameNpc=subtype==1&&grade=="side"&&(id,data) is (2888,[469]) or (6050,[614]) or (6924,[562])
                    &&Scalar("complete npc index",0)==-1
                    &&Scalar("npc index",0)==data[0]&&Scalar("job change quest",0)==0
                    &&Tag("reward type")=="item"&&Data("reward int data") is [0,0];
                if(subtype!=-1&&!scroll&&!oculusIntroduction&&!hopeIntroduction&&!fiendWarIntroduction&&!dialogue&&!sameNpc&&!unlock||data.Length!=1||data[0]<=0)throw new InvalidDataException("Invalid meet-NPC objective");
                break;
            case LocalQuestKind.ClearMap:
                // 朋友与敌人：第二项为首房同行的 APC，并非第二个通关目标。
                if(id==6376&&grade=="episode"&&subtype==0&&data is [292101143,12008]
                    &&Data("dungeon info") is [5107,-1]&&Data("pre required quest") is [6375])break;
                if(subtype!=-1||data[0]<=0||!(data.Length==1||data.Length==2&&data[1]==-1))
                    throw new InvalidDataException("Invalid clear-map objective");
                break;
            case LocalQuestKind.HuntEnemy: case LocalQuestKind.HuntMonster:
                if(id is >=12443 and <=12445)
                {
                    // -2 是选图区域，-3 是领主。保留四列讨伐格式，范围另按本区选图表核实。
                    if(grade!="episode"||kind!=LocalQuestKind.HuntMonster||subtype!=-1
                        ||data is not [-2,var gate,-1,-3,1]||gate!=320+id-12443
                        ||Tag("job")!="at swordman"||Scalar("grow type",-1)!=5||Data("level") is not [17,10000]
                        ||Scalar("npc index",0)!=100000824||Scalar("complete npc index",0)!=-1
                        ||Data("pre required quest") is not [var priorBlade]||priorBlade!=(id==12443?12461:id-1)
                        ||Scalar("relation quest",0)!=id+1||Data("reward int data") is not [490022958,1]
                        ||!Data("dungeon info").IsEmpty)
                        throw new InvalidDataException("Blade guide region, boss or prerequisite differs from its episode");
                    data=[-1,-1,-3,1];
                }
                // 冥灵之塔开场物件的交互已由 LocalValleyTowerExecutor 记录，限定到本图。
                if(id==12476&&grade=="side"&&kind==LocalQuestKind.HuntEnemy&&subtype==0
                    &&data is [-1,-1,(int)LocalGraveRunRules.QuestObject,3,1]&&Data("dungeon info") is [(int)LocalGraveRules.Dungeon,-1])
                {
                    data=data.SetItem(0,(int)LocalGraveRules.Dungeon);
                    break;
                }
                if(districtHunt)
                {
                    // -4 区域号 难度 目标 数量。目标行归一为普通猎杀，区域边界由 dungeon info 限定。
                    if(data.Length%5!=0||data.Chunk(5).Any(row=>row[0]!=-4||row[1]<=0||row[1]!=data[1]))
                        throw new InvalidDataException("Invalid district hunt region");
                    data=data.Chunk(5).SelectMany(row=>new[]{-1,row[2],row[3],row[4]}).ToImmutableArray();
                }
                int stride=kind==LocalQuestKind.HuntEnemy?5:4;
                if(subtype!=-1||data.Length%stride!=0||data.Length/stride is <1 or >3 || data.Chunk(stride).Any(r=>(r[0]!=-1&&r[0]<=0)||r[1] is < -1 or > 4||(r[2]<=0&&!(kind==LocalQuestKind.HuntMonster&&r[2] is (-1 or -2 or -3 or -5)))||r[^1] is <1 or >511||stride==5&&r[3] is not (1 or 2 or 3)))
                    // Hunt rows may pin a native difficulty (674/675 require 勇士 level 2) or use -1 for any.
                    throw new InvalidDataException("Hunt objective requires a native difficulty, positive monster codes and one to three bounded rows");break;
            case LocalQuestKind.Seeking: case LocalQuestKind.SeekAndMeetNpc:
                int length=data.Length-(kind==LocalQuestKind.SeekAndMeetNpc?1:0);
                if(kind==LocalQuestKind.Seeking&&subtype is not (-1 or 0) || kind==LocalQuestKind.SeekAndMeetNpc&&subtype!=-1 || length<2||length%2!=0||length/2>32)throw new InvalidDataException("Invalid collection objective");
                // Native slot-expansion collection quests (649/650/2636) declare the gold
                // requirement as a template-0 row; every other row is an item template.
                {
                    var collection=ImmutableArray.CreateBuilder<LocalQuestItemRequirement>();
                    for(int row=0;row<length/2;row++)
                    {
                        int template=data[row*2],count=data[row*2+1];
                        if(count<=0)throw new InvalidDataException("Invalid collection objective");
                        if(template==0)
                        {
                            if(goldRequirement!=0)throw new InvalidDataException("Duplicate quest gold requirement");
                            goldRequirement=checked((uint)count);
                            continue;
                        }
                        if(template<0)throw new InvalidDataException("Invalid collection objective");
                        collection.Add(new LocalQuestItemRequirement((uint)template,(uint)count));
                    }
                    if(collection.Count==0&&goldRequirement==0)throw new InvalidDataException("Invalid collection objective");
                    materials=collection.ToImmutable();
                }
                break;
            case LocalQuestKind.ExpertPractice:
                if(!(type=="custom quest"&&subtype==1&&data.SequenceEqual(new[]{1,0,1})
                    ||type=="self disjoint item"&&subtype==0&&data.SequenceEqual(new[]{-2,-1,-1})))throw new InvalidDataException("Invalid expert practice objective");
                break;
            case LocalQuestKind.QuestClear: if(subtype!=2&&id!=8736||data.Length>511||data.Any(n=>n is <=0 or >=30000)||data.Distinct().Count()!=data.Length)throw new InvalidDataException("Invalid quest-clear children");children=data.Select(n=>(ushort)n).ToImmutableArray();break;
            case LocalQuestKind.ReachRange:
                if(subtype==0)
                {
                    if(!(grade is "epic" or "episode" && Data("main quest").IsEmpty && data is [>0,>0,>0])
                        &&!LocalQuestChildRangeResources.Supports(grade,subtype,data,text))
                        throw new InvalidDataException("NPC range target or visibility is not confirmed for this quest");
                }
                else if(subtype!=1||data.Length!=6||data[0]<=0||data.Skip(1).Any(n=>n<0)||data[4]==0||data[5]==0)
                    throw new InvalidDataException("Only saved town/area rectangular reach objectives are supported");
                break;
            case LocalQuestKind.ClearCondition:
                if(towerClear)break;
                if(data.Length is <2 or >3||data[0]<=0||data[1]!=-1&&!(subtype==6&&data[1] is >=0 and <=4)
                    ||!(subtype==6&&(data.Length==2||data[2] is >0 and <=511)
                        ||subtype==11&&data.Length==3&&(data[2]==-1||data[2] is >0 and <=511)))
                    throw new InvalidDataException("Clear condition difficulty/runtime is unsupported");
                break;
            case LocalQuestKind.Cinematic:
                // 永恒大陆降临：MAP -1，剧情回调可以来自大陆内，领取只能在港口。
                if(id==8775&&grade=="episode"&&subtype==-1&&data is [400000067]
                    &&Data("pre required quest") is [8774]&&Scalar("complete npc index",0)==400001172)
                {
                    cinematicTarget=new(400000067,LocalAeternaEncounter.Town,1);
                    break;
                }
                bool mainlineChild=id==3817&&grade=="sub"&&Scalar("main quest",0)==3494&&data.SequenceEqual(new[]{2123});
                if(subtype!=-1||grade!="epic"&&!mainlineChild||data.Length!=1||data[0]<=0)
                    throw new InvalidDataException("Town cinematic requires one positive movie ID");
                string areaGuide=LocalGameplayResourceText.Section(text,"go area guide"),npcGuide=LocalGameplayResourceText.Section(text,"go guide");
                if(areaGuide.Length==0&&npcGuide.Length==0)break;
                var guide=areaGuide.Length>0&&npcGuide.Length==0
                    ?Regex.Match(areaGuide,@"\A(?<town>\d+)\s+(?<area>\d+)\s+\d+\s+\d+\s+`\[bottom\]`\z")
                    :areaGuide.Length==0?Regex.Match(npcGuide,@"\A(?<town>\d+)\s+(?<area>\d+)\s+[1-9]\d*\s+-1\s+`\[bottom\]`\z"):Match.Empty;
                if(!guide.Success||!ushort.TryParse(guide.Groups["town"].Value,out ushort movieTown)||movieTown==0
                    ||!ushort.TryParse(guide.Groups["area"].Value,out ushort movieArea))
                    throw new InvalidDataException("Cinematic has no supported explicit town/area guide; dungeon movies need a dungeon callback owner");
                string autoAccept=LocalGameplayResourceText.Section(text,"auto accept");
                if(autoAccept.Length>0&&!Regex.IsMatch(autoAccept,@"\A`enter town`\s+"+movieTown+@"\z"))
                    throw new InvalidDataException("Town cinematic auto-accept conflicts with its guide");
                cinematicTarget=new((uint)data[0],movieTown,movieArea);
                break;
        }
        // Matching mainline3465 repeats the same dungeon-info declaration.
        // Repetition may restate one value, but cannot broaden its destinations.
        var dungeonBlocks=LocalGameplayResourceText.Blocks(text,"dungeon info")
            .Select(LocalGameplayResourceText.Integers).ToArray();
        var dungeonInfo=dungeonBlocks.Length==0?ImmutableArray<int>.Empty:dungeonBlocks[0];
        if(dungeonBlocks.Any(block=>!block.SequenceEqual(dungeonInfo)))
            throw new InvalidDataException("Conflicting quest dungeon info declarations");
        bool collectionDifficulty=kind==LocalQuestKind.Seeking&&grade is "epic" or "side" or "mission" or "achievement" or "daily mission";
        // Hunt rows carry their own native difficulty (674/675 pin 勇士 level 2), so the
        // dungeon-info pair must accept the same 0..4 range for those quest kinds.
        bool nativeDifficulty=collectionDifficulty
            ||kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster&&grade is "epic" or "side" or "mission" or "achievement" or "daily mission";
        if(dungeonInfo.Length%2!=0||dungeonInfo.Chunk(2).Any(row=>row[0]<=0||row[1] is < -1 or >4||!nativeDifficulty&&row[1]!=-1))
            throw new InvalidDataException("Quest dungeon info requires positive dungeon and native difficulty pairs");
        var destinationDungeons=dungeonInfo.Where((_,index)=>index%2==0).Distinct().ToImmutableArray();
        if(id is >=12443 and <=12445&&kind==LocalQuestKind.HuntMonster)
            destinationDungeons=LocalBladeStory.Region(id);
        if(districtHunt&&destinationDungeons.IsEmpty)throw new InvalidDataException("District quest has no dungeon list");
        var destinationRequirements=dungeonInfo.Chunk(2).Select(row=>new LocalQuestDungeonRequirement(row[0],row[1])).Distinct().ToImmutableArray();
        if(id is >=12443 and <=12445&&kind==LocalQuestKind.HuntMonster)
            destinationRequirements=destinationDungeons.Select(d=>new LocalQuestDungeonRequirement(d,-1)).ToImmutableArray();
        if(kind==LocalQuestKind.Cinematic&&grade=="sub"&&(!destinationDungeons.SequenceEqual(new[]{163})||cinematicTarget is not null))
            throw new InvalidDataException("Mainline cinematic child differs from its frozen dungeon destination");
        if(cinematicTarget is not null&&!destinationDungeons.IsEmpty)
            throw new InvalidDataException("Town cinematic cannot authorize a dungeon movie callback");
        if(kind==LocalQuestKind.Cinematic&&cinematicTarget is null&&destinationDungeons.IsEmpty)
            throw new InvalidDataException("Cinematic requires a town guide or an ordinary dungeon destination");
        var levels=Data("level");if(levels.Length>2 || levels.Any(n=>n<1))throw new InvalidDataException("Invalid quest level restriction");int low=levels.IsEmpty?1:levels[0],high=levels.Length<2?255:Math.Min(255,levels[1]);
        if(low>255||high<low)throw new InvalidDataException("Quest level restriction exceeds native level range");
        ushort IdValue(int n)=>n is >0 and <30000?(ushort)n:throw new InvalidDataException("Quest dependency ID is out of range");
        // An empty [pre required quest] block is native "no prerequisite" (675),
        // not an empty OR-group; drop it instead of broadening eligibility.
        var required=LocalGameplayResourceText.Blocks(text,"pre required quest").Select(b=>LocalGameplayResourceText.Integers(b).Select(IdValue).ToImmutableArray())
            .Where(g=>!g.IsEmpty).ToImmutableArray();
        var answers=ImmutableArray.CreateBuilder<(ushort,byte)>();
        foreach(string block in LocalGameplayResourceText.Blocks(text,"pre required quest answer"))
        {var values=LocalGameplayResourceText.Integers(block);if(values.Length%2!=0||values.IsEmpty)throw new InvalidDataException("Invalid prerequisite answer pairs");for(int i=0;i<values.Length;i+=2){if(values[i+1] is <0 or >=255)throw new InvalidDataException("Answer branch out of range");answers.Add((IdValue(values[i]),(byte)values[i+1]));}}
        var collisions=LocalGameplayResourceText.Blocks(text,"collision quest").SelectMany(b=>LocalGameplayResourceText.Integers(b)).Select(IdValue).ToImmutableArray();
        // Matching mainline3320 repeats [job] all. Every declaration must still
        // resolve to the same restriction; conflicting jobs never become all.
        var jobs=LocalGameplayResourceText.Blocks(text,"job").Select(Job).Distinct().ToArray();
        if(jobs.Length>1)throw new InvalidDataException("Conflicting quest job declarations");
        // Child3511 repeats the same main quest. Every declaration must name
        // one identical parent; an empty or conflicting declaration is invalid.
        var parents=LocalGameplayResourceText.Blocks(text,"main quest").Select(LocalGameplayResourceText.Integers).ToArray();
        if(parents.Any(row=>row.Length!=1)||parents.Select(row=>row[0]).Distinct().Count()>1)
            throw new InvalidDataException("Conflicting or malformed quest parent declarations");
        int job=jobs.Length==0?-1:jobs[0],grow=Scalar("grow type",-1),awakening=Scalar("grow number",-1),parent=parents.Length==0?0:parents[0][0];
        if(grow is <-1 or >5 || awakening is <-1 or >5 || parent is <0 or >=30000)throw new InvalidDataException("Quest branch or parent is invalid");
        if(dailyCollection&&(parent!=0||!children.IsEmpty||Tag("reward type")!="item"))
            throw new InvalidDataException("Daily collection requires a standalone item-reward owner");
        var targets=StoryContinuationTargets(id,text);var nonTargets=Targets(text,"non target character");
        string reward=Tag("reward type"),rewardText=LocalGameplayResourceText.Section(text,"reward int data");var rewards=ImmutableArray<LocalQuestItemRequirement>.Empty;
        var rewardRows=ImmutableArray<LocalQuestRewardRow>.Empty;LocalQuestAwakening? award=null;
        int chain=Scalar("job change quest",0);uint goldAward=0;ushort tpAward=0;byte levelPercent=0;
        // 20 是副职业任务分类，与转职觉醒链无关；资格由副职业路线决定。
        if(chain==20&&LocalExpertJobRules.Route(id) is not null)chain=0;
        if(chain is not (0 or 2 or 3 or 4))throw new InvalidDataException("Legacy or unknown class-change quest chain is unsupported");
        if(reward=="awakening type")
        {
            var rewardData=LocalGameplayResourceText.Integers(rewardText);
            if(grade is not ("epic" or "achievement" or "realization")||kind is not (LocalQuestKind.ClearMap or LocalQuestKind.Seeking or LocalQuestKind.MeetNpc)
                ||rewardData.Length!=1||rewardData[0] is <1 or >3||!nonTargets.IsEmpty||chain!=0&&chain!=rewardData[0]+1)
                throw new InvalidDataException("Unsupported advancement reward shape");
            byte stage=(byte)rewardData[0];
            if(chain==0)
            {
                if(stage!=1||grade!="epic"||kind!=LocalQuestKind.ClearMap||job!=-1||grow!=-1||targets.Length!=1||targets[0] is not {Job:9 or 10,Grow:0,Awakening:-1})
                    throw new InvalidDataException("Unsupported unchained advancement reward");
                award=new(targets[0].Job,0,stage);
            }
            else
            {
                if(job<0&&targets.IsEmpty||stage<3&&grow<0&&targets.IsEmpty&&job is not (9 or 10))
                    throw new InvalidDataException("Advancement reward has no character qualification");
                award=new(job,grow,stage);
            }
        }
        else
        {
            if(reward=="expert job"&&LocalExpertJobRules.Route(id) is {} expert&&expert.Start==id
                &&LocalGameplayResourceText.Integers(rewardText).SequenceEqual(new[]{(int)expert.Job})){ }
            else if(autoClear&&Data("reward int data") is [var percent]&&percent is >0 and <=100)
                levelPercent=(byte)percent;
            else if(reward=="item")
            {
                // 亚瑟的两次对话：6211 → 决战准备 → 前往夜之摩天楼。0 100 是金币，不是物品 0。
                bool isysIntroduction=(id==8925&&grade=="mission"&&required is [[6211]]
                        ||id==8935&&grade=="side"&&required is [[8925]])
                    &&kind==LocalQuestKind.MeetNpc&&subtype==-1&&data is [8001]&&levels is [95,10000]
                    &&Scalar("npc index",0)==8001&&Scalar("complete npc index",0)==-1;
                bool goldDialogue=grade=="side"&&kind==LocalQuestKind.MeetNpc&&subtype==-1&&(id,data[0],low) switch
                {
                    (8702 or 8703,400001092,17) or (8704 or 8705,400001093,17) or (8706,400001094,17)
                        or (8709,400001083,50) or (8710,400001081,50) or (8734,400001083,96)=>true,
                    _=>false
                };
                if((fateIntroduction||WeiyangIntroduction(id,text)||isysIntroduction||goldDialogue||towerClear&&id==6400)
                    &&LocalGameplayResourceText.Integers(rewardText) is [0,100])goldAward=100;
                else (rewards,rewardRows)=ItemRewards(rewardText);
            }
            else if(reward=="tp"&&id==2674&&kind==LocalQuestKind.DuelTraining&&rewardText.Length==0
                &&Data("sub reward").SequenceEqual(new[]{(int)LocalQuestDuelTraining.Manual}))
            {
                // Explicit local end-of-training reward: two permanent TP, once,
                // with one manual consumed in the same quest-claim transaction.
                tpAward=2;materials=[new(LocalQuestDuelTraining.Manual,1)];
            }
            else if(reward.Length==0&&grade=="achievement"&&chain==2
                &&(kind==LocalQuestKind.Seeking||kind==LocalQuestKind.HuntMonster&&id is 943 or 958 or 975 or 982 or 5154
                    &&data is [53,2,62110,1]&&targets.Length==1)
                &&LocalGameplayResourceText.Integers(rewardText).SequenceEqual(new[]{0,0}))
            { /* 旧一觉收集与五条第二环讨伐显式声明空奖励。 */ }
            else if(reward=="slot expansion")
            {
                // Native equipment-slot unlock quests (support/magic stone/earring):
                // materials are gold plus item stacks and the cleared quest itself is the
                // durable unlock fact (LocalEquipmentSlotRules.UnlockMask). No item rows.
                var rewardData=LocalGameplayResourceText.Integers(rewardText);
                if(kind!=LocalQuestKind.Seeking||subtype!=-1||grade!="side"||rewardData.Length!=1
                    ||rewardData[0] is <0 or >2||materials.IsEmpty||goldRequirement==0
                    ||Tag("attribute") is not ("slot expansion" or "magic stone"))
                    throw new InvalidDataException("Unsupported slot expansion reward shape");
            }
            else if(!unlock&&(reward.Length>0||rewardText.Length>0))throw new InvalidDataException("Unknown quest reward type is unsupported");
        }
        var selectionRows=ImmutableArray<LocalQuestRewardRow>.Empty;
        var selectionBlocks=LocalGameplayResourceText.Blocks(text,"reward selection int data");
        if(selectionBlocks.Length>1)throw new InvalidDataException("Duplicate selectable quest reward declaration");
        if(selectionBlocks.Length==1&&selectionBlocks[0].Length>0)
        {
            if(Regex.Matches(text,@"(?im)^\[/reward selection int data\]\s*$").Count!=1
                ||!LocalQuestsRules.SupportsSelection(grade,kind)||reward!="item"
                ||parent!=0||!children.IsEmpty||chain!=0||award is not null||!Data("casecade clear").IsEmpty)
                throw new InvalidDataException("Selectable quest reward owner is unsupported");
            (_,selectionRows)=ItemRewards(selectionBlocks[0],selection:true);
            if(selectionRows.IsEmpty||selectionRows.Length>ushort.MaxValue)throw new InvalidDataException("Selectable quest reward rows are empty or exceed the wire index");
        }
        return new(id,kind,subtype,data,Hash(text),(byte)low,(byte)high,job,grow,awakening,grade,(ushort)parent,required,answers.ToImmutable(),collisions,targets,nonTargets,children,materials,rewards,award)
            {Name=LocalGameplayResourceText.Blocks(text,"name").FirstOrDefault()?.Trim('`').Trim()??"",
                LevelExperiencePercent=levelPercent,
                // 通信器指向米娅，交付对象是另一名远程 NPC。接取 NPC 可以与两者都不同。
                VideoCallNpc=kind==LocalQuestKind.MeetNpc&&grade=="epic"&&subtype==-1&&data is [>0 and not 78]
                    &&LocalGameplayResourceText.Blocks(text,"go guide") is [var videoGuide]
                    &&Regex.IsMatch(videoGuide,@"\A14\s+1\s+78\s+-1\s+`\[bottom\]`\z")
                    &&LocalGameplayResourceText.Blocks(text,"complete npc index") is [var completeNpc]
                    &&int.TryParse(completeNpc,NumberStyles.None,CultureInfo.InvariantCulture,out int remote)&&remote==data[0]?remote:0,
                StorySuccessor=grade is "episode" or "epic"&&kind==LocalQuestKind.ClearMap&&parent==0
                    &&LocalGameplayResourceText.Blocks(text,"complete npc index") is [var npc]&&npc.Trim()=="-1"
                    &&LocalGameplayResourceText.Blocks(text,"relation quest") is [var related]
                    &&ushort.TryParse(related.Trim(),out var successor)&&successor is >0 and <30000?successor:(ushort)0,
                FateIntroduction=fateIntroduction,FateDungeon=fateDungeon,GoldAward=goldAward,GoldRequirement=goldRequirement,TpAward=tpAward,QuestionChoices=questionChoices,CanAbandon=Scalar("cant giveup",0)==0,RewardRows=rewardRows,DestinationDungeons=destinationDungeons,DestinationRequirements=destinationRequirements,AdvancementChain=chain,TownCinematicTarget=cinematicTarget,DropRules=LocalMainlineQuestDrops.Parse(id,grade,kind,materials,destinationDungeons,text),
                LegacyUpperAwakening=legacyUpper,AcceptItems=ParseAcceptanceItems(text,kind,materials),SelectionRewardRows=selectionRows,CascadeClear=Data("casecade clear").Select(IdValue).Distinct().ToImmutableArray(),SkillEffects=SkillEffects(text)};
    }
    // MiangDevilPalace_01..04.qst. Pin the exact NPCs, prerequisites, side
    // quest flags and the fourth objective's dungeon/map. Only the 0 100
    // reward pair changes classification. The usual level, EXP, quest state
    // and completion evidence rules remain in force.
    private static bool WeiyangIntroduction(ushort id,string text)
    {
        string? expected=id switch
        {
            8717=>"AC3E2D25AF3F6B08513D3CFEB5F9DC9FDBB29EF3B48FE56B9E93288DCE7DC938",
            8718=>"6A72AD7597493E79E52E6BDEBC161A9D1156388E233AF46752A19A627C44AAC6",
            8719=>"3B5BDC38C49EAB77D63330A92A3791ABF83296364C9B520DC2F11524EC9640B1",
            8720=>"320B674A3A3215E82F5824DDF72BB564A36CFD0C1E1CCD0E11AA0A48976B5D40",
            _=>null
        };
        return expected!=null&&Serve100.Game.ResourcePins.Matches(Hash(text),expected,"quest#"+id);
    }
    private static ImmutableArray<LocalQuestItemRequirement> ParseAcceptanceItems(string text,LocalQuestKind kind,
        ImmutableArray<LocalQuestItemRequirement> materials)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"depend give item");
        if(blocks.Length==0)return [];
        if(blocks.Length!=1||Regex.Matches(text,@"(?im)^\[/depend give item\]\s*$").Count!=1)
            throw new InvalidDataException("Duplicate or incomplete acceptance-item declaration");
        var values=LocalGameplayResourceText.Integers(blocks[0]);
        if(values.IsEmpty)return [];
        if(kind!=LocalQuestKind.Seeking||values.Length%2!=0||values.Length>62
            ||values.Chunk(2).Any(row=>row[0]<=0||row[1]<=0||!materials.Any(m=>m.Template==row[0]&&m.Count>=row[1])))
            throw new InvalidDataException("Acceptance items require positive collection material pairs");
        var rows=values.Chunk(2).Select(row=>new LocalQuestItemRequirement((uint)row[0],(uint)row[1])).ToImmutableArray();
        if(rows.Select(row=>row.Template).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Acceptance item templates must be unique");
        return rows;
    }
    private static ImmutableArray<LocalSkillQuestEffect> SkillEffects(string text)
    {
        var rows=ImmutableArray.CreateBuilder<LocalSkillQuestEffect>();
        foreach(string block in LocalGameplayResourceText.Blocks(text,"check skill on clear"))
        {
            var matches=Regex.Matches(block,@"\G\s*(?<job>\d+)\s+(?<skill>\d+)\s+`(?<effect>sp discount|maximum refund)`\s*");
            if(matches.Count==0||matches[^1].Index+matches[^1].Length!=block.Length)
                throw new InvalidDataException("Unsupported quest skill effect syntax");
            foreach(Match match in matches)
            {
                if(!byte.TryParse(match.Groups["job"].Value,out byte job)||job>15||!ushort.TryParse(match.Groups["skill"].Value,out ushort id)||id==0)
                    throw new InvalidDataException("Quest skill effect target is out of range");
                bool discount=match.Groups["effect"].Value=="sp discount";
                if(rows.Any(row=>row.Job==job&&row.Id==id))throw new InvalidDataException("Duplicate quest skill effect target");
                rows.Add(new(job,id,discount,!discount));
            }
        }
        return rows.ToImmutable();
    }
    // Native100/fd59e68 QuestItemRewards: template [job] job grow count;
    // unconditioned rows are template count, and only0 0 is a gold placeholder.
    // Validate every row before character filtering, including unselected jobs.
    private static (ImmutableArray<LocalQuestItemRequirement>,ImmutableArray<LocalQuestRewardRow>) ItemRewards(string text,bool selection=false)
    {
        var tokens=Regex.Matches(text,@"\G\s*(?<token>-?\d+|`\[job\]`)\s*");
        if(tokens.Count==0?text.Length!=0:tokens[^1].Index+tokens[^1].Length!=text.Length)throw new InvalidDataException("Quest item reward contains unsupported syntax");
        var plain=ImmutableArray.CreateBuilder<LocalQuestItemRequirement>();var rows=ImmutableArray.CreateBuilder<LocalQuestRewardRow>();int at=0;
        long Integer()=>at<tokens.Count&&long.TryParse(tokens[at++].Groups["token"].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value)
            ?value:throw new InvalidDataException("Quest item reward requires complete integer rows");
        while(at<tokens.Count)
        {
            long template=Integer();int job=-1,grow=-1;
            if(at<tokens.Count&&tokens[at].Groups["token"].Value=="`[job]`")
            {
                at++;long jobValue=Integer(),growValue=Integer();
                if(jobValue is <0 or >15||growValue is <-1 or >5)throw new InvalidDataException("Quest reward job/grow condition is out of range");
                job=(int)jobValue;grow=(int)growValue;
            }
            long count=Integer();if(template==0&&count==0&&job==-1&&!selection)continue;
            if(template is <=0 or >uint.MaxValue||count is <=0 or >uint.MaxValue)throw new InvalidDataException("Gold or invalid item reward is unsupported");
            var item=new LocalQuestItemRequirement((uint)template,(uint)count);
            if(job==-1)plain.Add(item);rows.Add(new(item,job,grow));
        }
        return (plain.ToImmutable(),rows.ToImmutable());
    }
    private static ImmutableArray<LocalQuestTarget> Targets(string text,string tag)
    {
        var result=ImmutableArray.CreateBuilder<LocalQuestTarget>();
        foreach(string block in LocalGameplayResourceText.Blocks(text,tag))
        {
            int offset=0;var matches=Regex.Matches(block,@"\G\s*`\[([^\]]+)\]`\s+(-?\d+)\s+(-?\d+)\s*");
            foreach(Match row in matches){int grow=int.Parse(row.Groups[2].Value),awake=int.Parse(row.Groups[3].Value);if(grow is <-1 or >5||awake is <-1 or >3)throw new InvalidDataException("Invalid target character tuple");result.Add(new(Job(row.Groups[1].Value),grow,awake));offset=row.Index+row.Length;}
            if(matches.Count==0||offset!=block.Length)throw new InvalidDataException("Malformed target character tuple");
        }
        return result.ToImmutable();
    }
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static LocalQuestDefinition Unsupported(ushort id,string text,string reason)=>new(id,LocalQuestKind.Unsupported,-1,[],Hash(text),1,255,-1,-1,-1,"",0,[],[],[],[],[],[],[],[],null,reason);
    public static LocalQuestExperiencePolicy ExperiencePolicy(string text)
    {
        var levels=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"level"));
        return new(levels.IsEmpty?1:levels[0],LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,"difficulty")),
            LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,"grade"))=="epic",
            Regex.IsMatch(text,@"(?im)^\s*\[ignore quest level 4 exp\]"),LocalGameplayResourceText.Section(text,"attribute").Contains("not give exp quest",StringComparison.OrdinalIgnoreCase));
    }
}
public sealed record LocalQuestExperiencePolicy(int Level,string Difficulty,bool Epic,bool IgnoreLevel,bool NoExperience);
public sealed class LocalQuestExperienceTable
{
    private readonly ImmutableArray<long> _base;
    private readonly ImmutableDictionary<string,long> _difficulty;
    private readonly ImmutableDictionary<string,ImmutableArray<int>> _penalties;
    private readonly int _basic;
    private LocalQuestExperienceTable(ImmutableArray<long> values,ImmutableDictionary<string,long> difficulty,ImmutableDictionary<string,ImmutableArray<int>> penalties,int basic)
    {_base=values;_difficulty=difficulty;_penalties=penalties;_basic=basic;}
    public static LocalQuestExperienceTable Parse(string text)
    {
        var difficulty=ImmutableDictionary.CreateBuilder<string,long>(StringComparer.OrdinalIgnoreCase);string raw=LocalGameplayResourceText.Section(text,"difficulty");int end=0;
        foreach(Match row in Regex.Matches(raw,@"\G\s*`([^`]+)`\s+(-?\d+)\s*")){long rate=long.Parse(row.Groups[2].Value);if(rate< -1000||!difficulty.TryAdd(row.Groups[1].Value,rate))throw new InvalidDataException("Invalid quest EXP difficulty");end=row.Index+row.Length;}
        var pairs=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"exp reward table"));
        if(end!=raw.Length||difficulty.Count==0||pairs.IsEmpty||pairs.Length%2!=0||pairs.Where((n,i)=>i%2==0?n<0:n!=-1).Any())throw new InvalidDataException("Quest EXP table requires complete explicit level rows");
        var penalties=ImmutableDictionary.CreateBuilder<string,ImmutableArray<int>>();
        foreach(string name in new[]{"green","grey","epic green","epic grey"}){var row=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name+" level penalty"));if(row.Length!=3||row[0]>row[1]||row[2]<0)throw new InvalidDataException("Invalid quest EXP penalty");penalties.Add(name,row);}
        int basic=LocalGameplayResourceText.Scalar(text,"basic level penalty",100);if(basic<0)throw new InvalidDataException("Negative basic quest EXP penalty");
        return new(pairs.Where((_,i)=>i%2==0).Select(n=>(long)n).ToImmutableArray(),difficulty.ToImmutable(),penalties.ToImmutable(),basic);
    }
    public uint Calculate(LocalQuestExperiencePolicy policy,byte playerLevel)
    {
        if(policy.NoExperience)return 0;int level=policy.IgnoreLevel?playerLevel:policy.Level;
        // Native100's paired table includes row zero: RVA 05AECEB6 reads
        // [table + level * 8], with the level passed unchanged by 030057FF.
        if(level<1||level>=_base.Length||!_difficulty.TryGetValue(policy.Difficulty,out long rate))throw new InvalidDataException("Quest EXP level or difficulty is unsupported");
        long penalty=policy.IgnoreLevel?100:_basic;int difference=playerLevel-level;
        if(!policy.IgnoreLevel)foreach(string color in new[]{"green","grey"}){var p=_penalties[(policy.Epic?"epic ":"")+color];if(difference>=p[0]&&difference<=p[1]){penalty=p[2];break;}}
        // Capped non-epic letter difficulties are percentages of the quest-level row.
        // The level penalty applies before the account growth bonus in the quest owner.
        if(playerLevel==LocalProgressionRules.MaximumLevel&&!policy.Epic&&rate>=0
            &&policy.Difficulty.Length==1&&char.IsAsciiLetter(policy.Difficulty[0]))
            return checked((uint)(_base[level]*rate*penalty/10000));
        return checked((uint)(checked(_base[level]*checked(1000+rate))/1000*penalty/100));
    }
}
