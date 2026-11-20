// Combat, first step: USE_SKILL (op38) -> damage -> monster death.
// S4 only (called from S4GamePacketRouter).
//
// Rules, all documented assumptions (no capture defines server-side
// combat -- the client computes its own visuals; the server only
// tracks HP and announces deaths):
// - A skill hits EVERY alive monster in the current room (AoE
//   assumption: the op38 target field is undecoded -- the 5
//   game-19-10 samples carry no entity id in any field -- so
//   single-target cannot be implemented honestly yet).
// - Damage = BaseDamage * learned level. Monster HP = 100 each
//   (Lv.1 tutorial monsters; RoomActors carries no HP -- the
//   client owns monster stats, the server tracks a stand-in).
// - A monster at HP <= 0 dies: removed from the room, and one
//   noti 38 DIE_MONSTER (172B, MovementPackets.DieMonster) is sent.
//   Its firstByte is the session's total dungeon kill count, its
//   tailCount is the session's cumulative abyss epic-drop count
//   (0 outside the abyss); both are guesses -- the capture
//   shows firstByte 9/7 and tailCount 4/2, read as kill/drop counts.
// - No reply at all when: not in a dungeon, no character selected,
//   unknown skill, skill not learned, cooldown active, or not
//   enough MP. op38 is fire-and-forget on the wire (game-19-10:
//   no S2C reply follows it), so silence is the correct failure
//   mode; every rejection is logged with the reason.

using DnfServer.Game;
using DnfServer.Game.Dungeon;
using DnfServer.Game.Skills;
using DnfServer.Protocol;

namespace DnfServer.Infrastructure;

public sealed class CombatService
{
    // Stand-in HP for a fresh tutorial-room monster.
    public const int MonsterMaxHp = 100;

    private readonly SkillStore _skills;

    public CombatService(SkillStore skills)
    {
        _skills = skills;
    }

    // (Re)populate the session's monster table for a room just entered
    // via StartMap. EntityIds come from RoomActors (1,2,3 for room 2).
    public static void SpawnRoom(GameSession session, IReadOnlyList<StartMapActor> actors)
    {
        session.MonsterHp.Clear();
        session.MonsterKind.Clear();
        foreach (StartMapActor actor in actors)
        {
            session.MonsterHp[actor.EntityId] = MonsterMaxHp;
            session.MonsterKind[actor.EntityId] = actor.MonsterTemplateId;
        }
    }

    // Handle one USE_SKILL. Returns DIE_MONSTER replies (one per
    // monster killed by this use), or empty when nothing died / the
    // use had no effect.
    public IReadOnlyList<GameReply> UseSkill(GameSession session, ushort skillId, ushort dieMonsterOpcode)
    {
        if (!session.InDungeon)
        {
            Console.WriteLine($"[s4] session={session.Id} op38 use-skill {skillId}: not in a dungeon; no effect");
            return Array.Empty<GameReply>();
        }
        if (session.SelectedCharacter == null)
        {
            Console.WriteLine($"[s4] session={session.Id} op38 use-skill {skillId}: no character selected; no effect");
            return Array.Empty<GameReply>();
        }
        Character character = session.SelectedCharacter;
        SkillDefinition? def = SkillCatalog.Get(character.Job, skillId);
        if (def == null)
        {
            Console.WriteLine($"[s4] session={session.Id} op38 use-skill {skillId}: unknown skill for job {character.Job}; no effect");
            return Array.Empty<GameReply>();
        }
        int level = _skills.GetLevel(character.Id, skillId);
        if (level <= 0)
        {
            Console.WriteLine($"[s4] session={session.Id} op38 use-skill {skillId}: not learned; no effect");
            return Array.Empty<GameReply>();
        }
        if (session.LastSkillUse.TryGetValue(skillId, out DateTime last)
            && DateTime.UtcNow - last < def.Cooldown)
        {
            Console.WriteLine($"[s4] session={session.Id} op38 use-skill {skillId}: on cooldown; no effect");
            return Array.Empty<GameReply>();
        }
        if (session.CurrentMp < def.MpCost)
        {
            Console.WriteLine($"[s4] session={session.Id} op38 use-skill {skillId}: not enough MP (have {session.CurrentMp}, need {def.MpCost}); no effect");
            return Array.Empty<GameReply>();
        }
        session.CurrentMp -= def.MpCost;
        session.LastSkillUse[skillId] = DateTime.UtcNow;
        int damage = def.BaseDamage * level;
        var deaths = new List<GameReply>();
        foreach (int entityId in session.MonsterHp.Keys.ToList())
        {
            int hp = session.MonsterHp[entityId] - damage;
            if (hp <= 0)
            {
                uint kind = session.MonsterKind.TryGetValue(entityId, out uint k) ? k : 0;
                session.MonsterHp.Remove(entityId);
                session.MonsterKind.Remove(entityId);
                session.KillsInDungeon++;
                // ABYSS: one epic-drop roll per monster killed in abyss
                // mode. On a hit the session's AbyssEpicDrops increments
                // and the DIE_MONSTER tailCount carries the cumulative
                // drop count (the capture reads [163] as a drop count --
                // guess, unproven, same as the kill count in [0]).
                // The hit is also recorded here (entity -> epic
                // ordinal) so the router's drop loop can turn it into
                // a real ground item via DropService.GrantEpicDrop
                // (noti 40, picked up with op43 like any other drop).
                // Combat does NOT emit the noti 40 itself: drops are
                // DropService's job, and the router already rolls the
                // normal drops after UseSkill returns.
                int abyssDrops = 0;
                if (session.InAbyss && AbyssDungeon.RollEpicDrop())
                {
                    session.AbyssEpicDrops++;
                    abyssDrops = session.AbyssEpicDrops;
                    session.EpicDropEntities[entityId] = session.AbyssEpicDrops;
                    Console.WriteLine($"[s4] session={session.Id} op38 use-skill {skillId} lv{level}: ABYSS epic drop! item={AbyssDungeon.EpicItemForDrop(session.AbyssEpicDrops)} (placeholder table, 待PVF校准), drops={session.AbyssEpicDrops}, monster {kind} (entity {entityId})");
                }
                Console.WriteLine($"[s4] session={session.Id} op38 use-skill {skillId} lv{level}: monster {kind} (entity {entityId}) died, dmg={damage}, kills={session.KillsInDungeon}, mp={session.CurrentMp}");
                deaths.Add(new GameReply(dieMonsterOpcode, 0,
                    MovementPackets.DieMonster((byte)session.KillsInDungeon, 0, (byte)abyssDrops)));
            }
            else
            {
                session.MonsterHp[entityId] = hp;
            }
        }
        Console.WriteLine($"[s4] session={session.Id} op38 use-skill {skillId} lv{level}: dmg={damage}, mp={session.CurrentMp}, monsters left={session.MonsterHp.Count}, deaths={deaths.Count}");
        return deaths;
    }
}
