namespace Citris60.Server;

/// <summary>
/// 组队随机深渊派对准入抽取与通关累计条增长逻辑
/// （对应 C++ session/random_hell.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool prepareRandomHell(TutorialDungeonDefinition dungeon, PartyEntrySnapshot members, string script)
    {
        DungeonSessionState state = character.dungeon;
        DungeonWorldState world = state.World();

        if (members.Identity is null || character.tutorialActive || state.towerFloor != 0)
            return true;

        world.HellProgress = members.Identity.Hell;
        if (services.Pvf is null || !world.HellProgress.Initialize(services.Pvf))
            return false;

        var fields = QuestRules.ReadQuestFields(script);
        if (!QuestRules.QuestNumbers(fields, "[ancient dungeon]", out List<int> ancient) || ancient.Count > 1)
            return false;

        world.HellAncient = ancient.Count > 0 && ancient[0] != 0;
        if (world.HellActive || !state.dungeonUsesFatigue)
            return true;

        uint count = 0;
        uint highest = 0;
        uint lowest = byte.MaxValue;

        foreach (PartyEntryMember member in members.Members)
        {
            if (member.Connection is null)
                continue;

            if (!services.Characters.Get(member.State.AccountId, member.State.Slot, out CharacterRecord current) ||
                current.CharacterId != member.State.CharacterId)
            {
                return false;
            }

            count++;
            highest = Math.Max(highest, current.Level);
            lowest = Math.Min(lowest, current.Level);
        }

        if (count < 2 || highest > (uint)dungeon.BasisLevel + 5u || highest - lowest > 8u)
            return true;

        var maps = new List<ushort>();
        string list = services.Pvf.ReadText("worldmap/worldmap.lst");
        DungeonLoader.ParseDungeonIds(list, maps);

        foreach (ushort id in maps)
        {
            if (!DungeonLoader.FindListPath(list, id, out string path))
                continue;

            if (!DungeonEntryRules.ReadHellEntry(
                    script,
                    services.Pvf.ReadText("worldmap/" + DungeonLoader.LowerPath(path)),
                    dungeon.DungeonId,
                    [],
                    out SpecialDungeonEntry special,
                    ticket: false))
            {
                continue;
            }

            if (!world.HellProgress.Roll())
                return true;

            state.specialEntry = special;
            world.HellActive = true;
            DnfLog.Info(
                "server",
                $"Citris random-hell selected dungeon={dungeon.DungeonId} members={count} minLevel={lowest} maxLevel={highest} " +
                $"sealMap={state.specialEntry.SealMap} seal={state.specialEntry.SealX},{state.specialEntry.SealY}");
            return true;
        }

        return true;
    }

    internal bool growRandomHell()
    {
        DungeonSessionState state = character.dungeon;
        DungeonWorldState world = state.World();

        if (state.partyRun is null ||
            world.HellProgress is null ||
            world.HellActive ||
            state.towerFloor != 0 ||
            character.tutorialActive ||
            !state.dungeonUsesFatigue ||
            partyRunCount() < 2)
        {
            return true;
        }

        uint highest = 0;
        foreach (PartyDungeonMember member in state.partyRun.Members)
        {
            if (!member.Active)
                continue;

            if (!services.Characters.Get(member.Account, member.Slot, out CharacterRecord current) ||
                current.CharacterId != member.Character)
            {
                return false;
            }

            highest = Math.Max(highest, current.Level);
        }

        uint difference = highest > state.activeBasisLevel
            ? highest - state.activeBasisLevel
            : state.activeBasisLevel - highest;

        world.HellProgress.Grow(partyRunCount(), state.dungeonDifficulty, difference, world.HellAncient);

        var body = new ByteBuffer(4);
        body.U32(world.HellProgress.Percent());

        var packet = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.HELL_PARTY_VALUE,
            Body = body.Raw(),
        };

        return sendDungeonPacket(packet);
    }
}
