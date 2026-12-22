using System.Buffers.Binary;

namespace Serve100.Game;

public sealed partial record LocalLostLandRun
{
    // The captive is a passive map object, not a generated monster.
    // Its destruction survives a room change and never unlocks a guard.
    internal LocalLostLandRun BreakCaptive(LocalAccountSnapshot account)
    {
        Require(account,Visit);
        if(Room.MapId!=11211||Dead.Contains(LocalLostLandQuests.Captive))
            throw new InvalidDataException("Lost Land captive is not present in this visit");
        return this with {Dead=Dead.Add(LocalLostLandQuests.Captive)};
    }
}

public static class LocalLostLandQuests
{
    public const ushort Captive=37080;

    public static bool ObjectReport(ReadOnlySpan<byte> body)=>body.Length>=70
        &&BinaryPrimitives.ReadUInt32LittleEndian(body)==Captive
        &&BinaryPrimitives.ReadUInt16LittleEndian(body[4..])==ushort.MaxValue
        &&body.Slice(6,30).IndexOfAnyExcept((byte)0)<0&&body[37]==1;

    // These are active-quest objective keys, not ordinary combat receipts.
    // The same static actor must keep its key across successive room visits.
    public static string Key(LocalLostLandRun run,ushort actor)
        =>$"lost-land-kill:v1:{run.Visit.RunId:N}:{run.Room.MapId}:{actor}";

    // The session owner verifies the native death report, and commits the
    // character and task-bag grants together before publishing the next run.
    public static (LocalLostLandRun Run,LocalCharacter Character,LocalQuestDropPlan Drop) Kill(
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalLostLandRun run,ushort actor,
        ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> templates)
    {
        if(!assets.Current(account)||!run.Current(account))throw new LocalEntryLeaseException();
        string key=Key(run,actor);
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("Lost Land defeat already committed");
        bool passive=actor==Captive;
        var next=passive?run.BreakCaptive(account):run.Defeat(account,run.Visit,actor);
        uint code=passive?Captive:run.Living[actor].Code;
        var character=LocalQuestsRules.AdvanceDungeon(account.Selected!,assets,
            new(key,(int)LocalLostLandRun.Dungeon,LocalQuestDungeonEventKind.MonsterKilled,
                checked((int)code),passive?3:1,run.Room.MapId),quests);

        // 13604/13613 are inventory checks. Only the three designated
        // collection quests have quest-bag drops in this dungeon. Project
        // the source for the common PVF roll/cap rules, not for a clear or
        // an additional ordinary monster drop.
        if(passive||!account.Selected!.Gameplay.Quests.Active.Keys.Any(id=>id is 13607 or 13611 or 13612))
            return(next,character,new([],null));
        var source=new LocalDungeonState(account.OwnerGuid,account.Epoch,assets.CharacterId,
            LocalDungeonPhase.Ready,-1,[],new(LocalLostLandRun.Dungeon,25,0,0,0,run.Room))
            {RunId=run.Visit.RunId};
        var drop=LocalQuestDrops.Plan(account,assets,source,key,code,1,quests,templates);
        return(next,character,drop);
    }

    // C33 is the encounter, not the later C34 town reward claim. Keeping
    // the normal NPC flag allows a player to return from the doctor first.
    public static LocalCharacter Talk(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalLostLandRun? run,LocalQuestTriggerCommand command,ILocalQuestCatalog quests)
    {
        if(!assets.Current(account)||account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} character)
            throw new LocalEntryLeaseException();
        if(command.Id is not (13601 or 13609)||command.Increment!=0||command.Trigger is not (0 or 0x10)
            ||quests.Get(command.Id) is not {Kind:LocalQuestKind.MeetNpc,Grade:"side"} q
            ||!LocalQuestsRules.IsCurrentDungeonCandidate(character,q,quests))
            throw new InvalidDataException("Lost Land encounter does not match an active quest");
        bool atNpc=q.Id==13601
            ?run is null&&character is {Town:40,Area:0}&&q.Data is [146]
            :run is {Loaded:true,Room.MapId:LocalLostLandRun.Doctor}&&run.Current(account)
                &&!run.Time.Expired&&character.Gameplay.Progression.Hp>0&&q.Data is [1052];
        if(!atNpc)throw new InvalidDataException("Lost Land encounter is outside its NPC scene");
        return LocalQuestsRules.Trigger(character,assets,q,0,0,quests);
    }
}
