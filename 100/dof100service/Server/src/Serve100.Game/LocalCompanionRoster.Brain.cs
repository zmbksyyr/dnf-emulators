// DNF100CN-Perfect · FreshRoot f1a95c5ee4787c09cfabbfff4e4ba9382382cd46
using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalCompanionRoster
{
    [Flags]
    private enum Aid
    {
        None=0, Heal=1, Guard=2, Buff=4, Cleanse=8, Revive=16, Attack=32
    }

    private readonly record struct Option(int Id, int Level, int Required, Move Moves, Aid Help, bool Boost)
    {
        internal bool Has(Move mask) => (Moves & mask) != 0;
        internal bool Helps(Aid mask) => (Help & mask) != 0;
        internal bool Attacks => Has(Move.Hit | Move.Summon) || Helps(Aid.Attack);
    }


    // CompanionBrain.cs assigns loadout slots. The client's APC controls casting.
    private static Dictionary<int,(int Level,int Slot)> Select(
        LocalCompanionProfile profile, int level, Dictionary<int,(int Level,int Slot)> learned,
        LocalCompanionSituation situation, ILocalSkillCatalog catalog)
    {
        var result = new Dictionary<int,(int Level,int Slot)>();
        int job = profile.Job, branch = profile.Grow & 15;
        var legal = new Dictionary<int,LocalSkillDefinition>();
        foreach (int id in learned.Keys)
        {
            if (id is <= 0 or >= 512 or >= 191 and <= 194) continue;
            if(catalog.Get(profile.Job,(ushort)id) is {} def) legal.Add(id,def);
        }
        bool Has(int id) => legal.ContainsKey(id);
        bool hammer = job==4 && branch==1 && Has(258);
        bool Forbidden(int id) =>
            (job,branch,id) is (3,5,332 or 335 or 337 or 341 or 345) or (0,2,25) or (14,1,30)
                or (3,_,95 or 115 or 129 or 302 or 319) or (12,_,73 or 90 or 106) ||
            (hammer && id is 21 or 45);
        int danger = Math.Clamp(situation.Threat,0,100);
        int company = Math.Clamp(situation.Allies,0,3);
        bool many = situation.Enemies >= Math.Max(4,company+2);
        bool boss = situation.Boss;
        bool pressed = danger >= 55 || many && !situation.Support;
        bool leadAid = profile.Role==3 && !situation.Support;
        bool soloAid = company>0 && !situation.Support;
        bool empty = situation.Enemies<=0 && !boss;
        var pool = new List<Option>();
        var keep = new HashSet<int>();
        foreach (var (id,def) in legal)
        {
            // Include TP, innate passives, basic attack, system movement,
            // combo containers and Creator sub-actions off the action bar.
            if (Forbidden(id)) continue;
            if (!def.Active || def.UsesTp || id is BasicAttack or 169 or 190 ||
                job==9 && id is >=118 and <=123)
            {
                keep.Add(id);
                continue;
            }
            if (id is 504 or 505) continue;
            if (job==9 && (def.RequiredLevel>45 || !InCombo(id,Has))) continue;
            if (job==10 && id!=267 && !CreatorGroup(id,Has)) continue;

            // No input driver for switching modes or feeding an ally HP.
            // Do not arm a curse with friendly HP loss on an uncontrolled timer.
            if (job==0 && branch==1 && id is 107 or 108 or 109 && !Has(105)) continue;
            if (job is 2 or 5 && id is 80 or 81 && !Has(79)) continue;
            if (job==0 && branch==3 && id is 79 or 81 or 278 && (!Has(76) || pressed)) continue;
            if (job==0 && branch==3 && pressed && id is 64 or 76 or 237) continue;
            if (job==4 && branch==3 && id==48 && Has(47)) continue;
            if (job==4 && branch==2 && id==35 && !Has(13)) continue;

            var aid = SupportKind(job,branch,id);
            if ((aid & Aid.Revive)!=0) continue; // no confirmed fallen target in the snapshot
            if (hammer && id is 23 or 84 or 107 or 240 or 288 or 289) aid &= Aid.Attack;
            if (job==14 && branch==3 && id==64 && learned[id].Level<3) aid &= Aid.Attack;
            if (job==12 && branch==3 && id==122 && !Has(108)) aid &= ~Aid.Heal;
            var moves = Traits(job,id);
            bool boost = BoostSkill(job,branch,(ushort)id);
            if (moves==Move.None && aid==Aid.None && !boost && !Foundation(job,branch,id)) continue;
            pool.Add(new(id,learned[id].Level,def.RequiredLevel,moves,aid,boost));
        }

        // Hints affect which skills fit, not a promised execution order.
        // Retain a short-cooldown attack even when the first room is empty.
        int Score(Option option)
        {
            int points = Math.Min(option.Level,20) + Math.Min(option.Required,95)/4;
            if (option.Boost) points += 48;
            if (option.Has(Move.Quick)) points += boss ? 8 : 20;
            if (option.Has(Move.Area)) points += many ? 42 : empty ? 15 : 4;
            if (option.Has(Move.Control)) points += pressed ? 29 : boss ? 5 : 11;
            if (option.Has(Move.Far) && profile.Role==2) points += 16;
            if (option.Has(Move.Close) && profile.Role==1) points += 12;
            if (option.Has(Move.Slow)) points += boss ? 20 : empty ? 0 : -12;
            if (option.Has(Move.Ultimate)) points += boss ? 16 : -25;
            if (option.Has(Move.Shelter)) points += pressed ? 22 : -10;
            if (option.Helps(Aid.Heal)) points += soloAid ? 20 : 4;
            if (option.Helps(Aid.Guard)) points += pressed ? 28 : 6;
            if (option.Helps(Aid.Buff)) points += 5*company;
            if (option.Helps(Aid.Cleanse)) points += pressed && soloAid ? 9 : 0;
            return points;
        }
        var sorted = pool.OrderByDescending(Score).ThenBy(x=>x.Id).ToArray();
        // Choose a bounded set rather than merely reordering an identical list.
        int budget = job==9 ? 8 : 8 + (boss || empty ? 1 : 0) + (leadAid && pressed ? 1 : 0);
        var selected = new List<Option>(budget);
        // Original mycharacters_apc AI checks 0..8 in Action_Type_Slot_A,
        // 9..11 in Action_Buff and 12/13 in the two awakening actions.
        // Only suggest matching bar positions. The native APC owns its
        // custom-slot remap and decides whether a skill can actually fire.
        int normalSlot=0, buffSlot=9;
        var awakenings = AwakeningSlots[profile.Id-1];
        bool Chosen(int id) => result.ContainsKey(id);
        bool Take(Option skill)
        {
            if (result.Count>=budget || Chosen(skill.Id)) return false;
            if (skill.Has(Move.Ultimate) && selected.Any(x=>x.Has(Move.Ultimate))) return false;
            if (job==14 && branch==1 && skill.Id is 23 or 91 && (Chosen(23) || Chosen(91))) return false;
            if (job==0 && branch==3 && skill.Id is 79 or 81 or 278 && !Chosen(76)) return false;
            if (job==4 && branch==2 && skill.Id==35 && !Chosen(13)) return false;
            if (job==0 && branch==1 && skill.Id is 107 or 108 or 109 && !Chosen(105)) return false;
            if (job is 2 or 5 && skill.Id is 80 or 81 && !Chosen(79)) return false;
            int slot;
            if (skill.Id==awakenings.First) slot=12;
            else if (skill.Id==awakenings.Second) slot=13;
            else if (skill.Boost || (!skill.Attacks && !skill.Helps(Aid.Heal) &&
                     (skill.Helps(Aid.Buff) || Foundation(job,branch,skill.Id))))
            {
                if (buffSlot>11) return false;
                slot=buffSlot++;
            }
            else
            {
                if (normalSlot>8) return false;
                slot=normalSlot++;
            }
            result.Add(skill.Id,(skill.Level,slot));
            selected.Add(skill);
            return true;
        }
        void Pick(Func<Option,bool> test, int count=1)
        {
            foreach (var skill in sorted)
            {
                if (result.Count>=budget || count<=0) break;
                if (test(skill) && Take(skill)) count--;
            }
        }

        Pick(x=>x.Attacks && x.Has(Move.Quick) && !x.Has(Move.Ultimate));
        if (!selected.Any(x=>x.Attacks)) Pick(x=>x.Attacks);
        Pick(x=>Foundation(job,branch,x.Id),2);
        Pick(x=>x.Boost);
        if (company>0)
        {
            if (leadAid || pressed || soloAid) Pick(x=>x.Helps(Aid.Heal));
            if (leadAid || pressed || company>=2) Pick(x=>x.Helps(Aid.Guard));
            if (leadAid || company>=2 && !situation.Support) Pick(x=>x.Helps(Aid.Buff));
        }
        if (Summoner(job,branch)) Pick(x=>x.Has(Move.Summon),2);
        if (boss || empty) Pick(x=>x.Attacks && x.Has(Move.Slow));
        if (many || empty) Pick(x=>x.Attacks && x.Has(Move.Area),many ? 2 : 1);
        if (pressed) Pick(x=>x.Has(Move.Control | Move.Shelter));
        if (pressed && leadAid) Pick(x=>x.Helps(Aid.Heal | Aid.Cleanse));
        Pick(x=>x.Attacks && !x.Has(Move.Ultimate),budget);
        Pick(x=>x.Attacks || x.Boost || company>0 && x.Helps(Aid.Heal | Aid.Guard | Aid.Buff),budget);

        // Retain already learned prerequisite rows, including those which
        // the role uses only as a dependency. A free grant can legitimately
        // lack a paid prerequisite (e.g. Ghost Soul 18 without 41).
        var needed = new Queue<int>(keep.Concat(result.Keys));
        while (needed.TryDequeue(out int child))
        {
            foreach (var prerequisite in legal[child].Prerequisites)
            {
                int parent = prerequisite.Id;
                if (!Has(parent) || Chosen(parent) || Forbidden(parent) ||
                    learned[parent].Level<prerequisite.Level || !keep.Add(parent)) continue;
                needed.Enqueue(parent);
            }
        }
        int listSlot = 102; // CN100 list positions 102..254, hotbar 0..13
        foreach (int id in keep.OrderBy(k=>k))
        {
            if (listSlot>=255) return new();
            result.Add(id,(learned[id].Level,listSlot++));
        }
        return result;
    }

    private static bool Summoner(int job,int branch) => (job,branch) is
        (2 or 5,3) or (3,2) or (6,2) or (8,5) or (12,2 or 4);

    private static bool Foundation(int job,int branch,int id) => (job,branch,id) is
        (0,1,105) or (0,3,76) or (0,4,47) or (2 or 5,3,79) or (3,1,33) or
        (3,3,40) or (4,2,13) or (12,2,61 or 62) or (14,2,43) or
        (6,2,37 or 51) or (8,5,101) or (12,4,131);

    // DemonicSwordman/comboset0..5.skl, [combo set]. Slot 5 has no entries.
    private static bool InCombo(int id, Func<int,bool> has) => id switch
    {
        46 or 8 or 77 or 107 or 68 or 82 => has(118),
        5 or 108 or 112 or 111 or 44 or 60 => has(119),
        64 or 65 or 24 or 79 or 103 or 81 => has(120),
        20 or 50 or 117 or 2 or 57 or 74 => has(121),
        58 or 72 or 31 or 9 or 73 => has(122),
        _ => false
    };

    // Only equip a Creator school if at least one of its native actions
    // survived learning. The child action remains a non-hotbar skill.
    private static bool CreatorGroup(int id, Func<int,bool> has) => id switch
    {
        250 => has(131) || has(133), 251 => has(134) || has(136),
        252 => has(137) || has(138), 253 => has(132) || has(135),
        255 => has(248) || has(249), 257 => has(258), 259 => has(260),
        261 => has(262), 265 => has(266), 276 => has(277),
        408 => has(409), 410 => has(411),
        _ => false
    };
}
