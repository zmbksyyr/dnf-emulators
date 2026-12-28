using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static partial class QuestCatalog
{
    private sealed record Quest(uint Id,int Min,int Max,string Job,string Grade,uint[] Previous,uint[] Excluded,int Grow=-1,int Stage=-1,int Chain=0,int[][] Targets=null,int[][] NonTargets=null,bool EventPath=false,bool EventTag=false);
    private static readonly string[] Jobs={"swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"};
    private static Lazy<Quest[]> Quests=new Lazy<Quest[]>(BuildMergedQuests,true);
    public static void ResetForTests() => Quests=new Lazy<Quest[]>(BuildMergedQuests,true);
    private static Quest[] BuildMergedQuests(){
        var main=LoadMainCatalog().Select(q=>q.Id switch {
            6067 => q with {Min=95,Previous=[6066],Chain=0},
            8683 => q with {Excluded=[8643]},
            13200 => q with {Excluded=[2943,12830]},
            6413 => q with {Excluded=[12313]},
            12313 => q with {Excluded=[6413]},
            _=>q
        }).ToArray();
        // DIAG blade-song-quests: 合并刃影专属任务目录（blade-quest-catalog.json，
        // 12450-12461 剧情链 + 12443-12446 指引；12486-12497 无原文不进目录）。
        // 主目录已有的 ID 以主目录为准，不覆盖。
        var known=main.Select(q=>q.Id).ToHashSet();
        var blade=BladeSongRestrictions.QuestEntries.Where(e=>!known.Contains(e.Id))
            .Select(e=>new Quest(e.Id,e.Min,e.Max,e.Job,e.Grade,e.Previous,Array.Empty<uint>(),e.Grow,-1,0,Array.Empty<int[]>(),Array.Empty<int[]>()));
        var dimension=Enumerable.Range(8891,3).Select(i=>new Quest((uint)i,100,10000,"`[all]`","`[special]`",i==8891?[]:[(uint)i-1],[]));
        return main.Concat(blade).Concat(dimension.Where(q=>!known.Contains(q.Id))).ToArray();
    }

    // Main-story quests that carry a cinematic (PVF cinematic.lst,
    // Cataclysm Act story folders /Q<id>/). 181 ids, all [epic] grade,
    // Min level 1-97. A Lv.100 character is presented to the client as
    // having completed all of them, so the client no longer triggers
    // their town-entry CGs. Only applies at Level>=100; lower levels are
    // unaffected. Derived from PVF, not invented. Server-side view only:
    // the stored completed_quests in the DB is NOT changed.
    public static readonly uint[] MainStoryQuestIds = new uint[]
    {
        3145u, 3146u, 3147u, 3148u, 3149u, 3150u, 3151u, 3154u, 3230u, 3232u,
        3236u, 3237u, 3238u, 3239u, 3240u, 3241u, 3242u, 3243u, 3244u, 3245u,
        3246u, 3247u, 3248u, 3257u, 3259u, 3261u, 3262u, 3263u, 3264u, 3265u,
        3271u, 3272u, 3273u, 3274u, 3275u, 3333u, 3336u, 3337u, 3340u, 3342u,
        3343u, 3344u, 3349u, 3350u, 3351u, 3352u, 3354u, 3355u, 3356u, 3447u,
        3449u, 3452u, 3456u, 3463u, 3465u, 3466u, 3468u, 3469u, 3482u, 3483u,
        3486u, 3487u, 3490u, 3493u, 3494u, 3495u, 3496u, 3498u, 3499u, 3503u,
        3505u, 3506u, 3508u, 3623u, 3625u, 3627u, 3628u, 3629u, 3630u, 3634u,
        3636u, 3639u, 3640u, 3642u, 3643u, 3645u, 3647u, 3648u, 3649u, 3650u,
        3651u, 3653u, 3654u, 3656u, 3658u, 3659u, 3661u, 3662u, 3667u, 3669u,
        3675u, 3676u, 3678u, 3732u, 3737u, 3740u, 3745u, 3746u, 3748u, 3749u,
        3752u, 3753u, 3754u, 3838u, 3841u, 3843u, 3851u, 3854u, 3857u, 3859u,
        3861u, 3864u, 3875u, 3876u, 3881u, 3946u, 3947u, 3960u, 3961u, 3962u,
        3963u, 3966u, 3967u, 3969u, 3970u, 3975u, 3976u, 3981u, 3984u, 3985u,
        3987u, 3990u, 3991u, 3997u, 3998u, 3999u, 4830u, 6925u, 10412u, 10414u,
        10415u, 10416u, 10417u, 10421u, 10423u, 10424u, 12103u, 12105u, 12107u, 12108u,
        12109u, 12110u, 12111u, 12113u, 12115u, 12117u, 12118u, 12119u, 12123u, 12127u,
        12128u, 12129u, 12132u, 12133u, 12134u, 12137u, 12138u, 12139u, 12140u, 12141u,
        21410u
    };

    private static readonly HashSet<uint> MainStoryQuestSet = new HashSet<uint>(MainStoryQuestIds);

    // Effective completed quest ids for SENDING to the client.
    // Auto-unlock raid channel prerequisite quests (etc/enterablespecialchannel.etc):
    //   Lv95+: 8672 (超时空漩涡), 8935 ([伊希斯攻坚战]前往夜之摩天楼)
    //   Lv100+: 12312 (希洛克攻坚战), 12422 (混沌之奥兹玛攻坚战)
    public static List<uint> EffectiveCompleted(CharRow row)
    {
        var list = CharStore.GetCompletedQuests(row);
        if (row != null && row.Level >= 95)
        {
            if (!list.Contains(8672u)) list.Add(8672u);
            if (!list.Contains(8935u)) list.Add(8935u);
        }
        if (row != null && row.Level >= 100)
        {
            // 12422 完成时客户端会执行 [npc visibility] [clear][hide]，隐藏夏特利/切斯特废墟等地的剧情 NPC
            // （100000601 欧贝斯等）。正在推进该主线时不能虚拟补完成，否则任务 NPC 消失、任务无法交付。
            bool story = InExileMainStory(row, list);
            if (!list.Contains(12312u) && !story) list.Add(12312u);
            if (!list.Contains(12422u) && !story) list.Add(12422u);
        }
        return list;
    }

    // 夏特利/流放者山脉/奥兹玛主线(12350-12430)进行中：字符已真正完成 12422 前不虚拟补 12312/12422。
    private static bool InExileMainStory(CharRow row, List<uint> completed)
    {
        if (completed.Contains(12422u)) return false;
        if (CharStore.GetAcceptedQuests(row).Any(id => id >= 12350u && id <= 12430u)) return true;
        return completed.Any(id => id is 12353u or 12363u or 12421u);
    }

    // Effective accepted quest ids for SENDING to the client.
    public static IReadOnlyList<uint> EffectiveAccepted(CharRow? row, IReadOnlyList<uint> accepted)
    {
        var completed=row==null?new HashSet<uint>():EffectiveCompleted(row).ToHashSet();
        return accepted.Where(id=>FactionQuests.Visible(row,id)&&!IsRetired(id)&&!completed.Contains(id)&&!EpicQuests.IsSubOfCompletedParent(id,completed)&&(row==null||CharacterEligible(row,id))).Distinct().ToArray();
    }
    public static bool CharacterEligible(CharRow row,uint id)
    {
        // DIAG blade-song-quests: 专属任务只有活动角色可接；12486-12497 无 PVF 原文，
        // 条件没查到，一律不可接（不猜等级/前置）。
        if(IsRetired(id) || BladeSongRestrictions.IsUnmappedBladeQuest(id))return false;
        if(BladeSongRestrictions.IsBladeQuest(id)&&!BladeSongRestrictions.IsBladeSongChar(row))return false;
        var q=Quests.Value.FirstOrDefault(q=>q.Id==id);
        return q==null || CharacterEligible(row,q);
    }
    private static bool CharacterEligible(CharRow row,Quest q, int? knownGrow = null)
    {
        if(q.Id is >=8891 and <=8893 && (row.Level<100 || ((knownGrow??CharStore.GetGrowType(row))>>4)<2))return false;
        if(q.Chain==20) return ExpertJobs.Eligible(row,q.Id,q.Previous);
        int grow=knownGrow ?? CharStore.GetGrowType(row),branch=grow&15,stage=grow>>4;
        string job=row.Job>=0&&row.Job<Jobs.Length?"`["+Jobs[row.Job]+"]`":"";
        bool Target(int[] t)=>t.Length==3&&(t[0]<0||t[0]==row.Job)&&(t[1]<0||t[1]==branch)&&(t[2]<0||t[2]==stage);
        return (q.Job==""||q.Job=="`[all]`"||q.Job==job)&&(q.Grow<0||q.Grow==branch)
            &&(q.Chain<2||q.Chain-2==stage)
            &&(q.Targets==null||q.Targets.Length==0||q.Targets.Any(Target))
            &&!(q.NonTargets??Array.Empty<int[]>()).Any(Target);
    }
    public static byte[] Completed(CharRow row) => Completed(row,0,0);
    public static byte[] Completed(CharRow row, uint town, uint area) => Completed(row, town, area, false);

    // Reserved only in the client's N342 bitmap. V34 list/quest.lst has no such
    // quest. TeleportBtn8 in ui/warpgate/warpgate.xui reads this clearQuest bit.
    internal const int NamelessWarpFlag = 29998;
    internal static byte[] Completed(CharRow row, uint town, uint area, bool showNameless)
    {
        var bytes=new byte[30004];BitConverter.GetBytes(30000u).CopyTo(bytes,0);
        if(row!=null)foreach(uint id in EffectiveCompleted(row))if(id>0&&id<30000)bytes[4+id]=1;
        bytes[4 + NamelessWarpFlag] = showNameless ? (byte)1 : (byte)0;
        // hiddennpc.etc hides Seria (2) until the normal rescue quest 3149.
        // Blade meets NPC 2 at the end of 12461. Project only the shared
        // inn's reveal, without granting the normal rescue or its rewards.
        const int meetSeria = 12461, rescueSeria = 3149;
        if (showNameless && town == 38 && area == 1 &&
            bytes[4 + meetSeria] != 0 && bytes[4 + rescueSeria] == 0 &&
            BladeSongRestrictions.IsBladeSongChar(row) && !CharStore.GetAcceptedQuests(row).Contains((uint)rescueSeria))
            bytes[4 + rescueSeria] = 1;
        // The Oculus 12154 hides Dana (331). Replay the earlier Jelva scene only
        // while talking to her. Never change server completion or quest eligibility.
        if (town == 22 && area == 3 && bytes[4 + 12154] != 0 &&
            CharStore.GetAcceptedQuests(row).Any(id => (id is 3868 or 3869 or 3871 or 3872)
                && bytes[4 + id] == 0 && FactionQuests.Visible(row,id) && CharacterEligible(row,id)))
            bytes[4 + 12154] = 0;
        return Wire.ZlibCompress(bytes);
    }

    private static readonly Lazy<HashSet<uint>> KnownIds = new(() => Quests.Value.Select(q => q.Id).ToHashSet());
    public static bool Exists(uint id) => KnownIds.Value.Contains(id);

    // Main-line marks for [gm quest clear] / [lv clear] / [epic quest clear]:
    // every not-yet-completed epic quest whose minimum level is within 1..maxLevel
    // and whose job/grow/stage requirements match this character. Prerequisites
    // are bypassed by design (bulk marking ticket), matching the reference rules.
    public static uint[] MainLineCandidates(CharRow row, int maxLevel)
    {
        var done = CharStore.GetCompletedQuests(row).ToHashSet();
        return Quests.Value
            .Where(q => q.Id > 0 && q.Id < 30000 && q.Grade == "`[epic]`" && q.Min >= 1 && q.Min <= maxLevel &&
                !done.Contains(q.Id) && CharacterEligible(row, q.Id))
            .Select(q => q.Id).Distinct().OrderBy(id => id).ToArray();
    }
    // Cache by immutable row identity during the offer and finish sequence.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CharRow,IReadOnlyList<uint>> Offers = new();
    public static IReadOnlyList<uint> Available(CharRow row) => Offers.GetValue(row, BuildOffers);

    // Frozen V34 quest IDs. Keep real marriage, normal progression, and current event chains.
    public static bool IsRetired(uint id) => id is
        // 旧卢克孤立任务或旧决斗场重置
        >= 3879 and <= 3880 or
        >= 20698 and <= 20701 or
        // 旧活动与称号
        >= 5612 and <= 5617 or 6511 or 6514 or 6538 or
        >= 6700 and <= 6711 or
        >= 6713 and <= 6718 or
        >= 6748 and <= 6753 or
        >= 8317 and <= 8318 or
        >= 8501 and <= 8513 or
        >= 8516 and <= 8525 or
        >= 8529 and <= 8531 or
        >= 8534 and <= 8536 or
        >= 8538 and <= 8555 or
        >= 8557 and <= 8558 or
        8562 or
        >= 8566 and <= 8567 or
        >= 8901 and <= 8906 or
        >= 9592 and <= 9598 or
        >= 20501 and <= 20537 or
        >= 20539 and <= 20546 or
        >= 20552 and <= 20568 or
        20571 or
        >= 20580 and <= 20584 or
        >= 20624 and <= 20633 or
        >= 20638 and <= 20652 or
        >= 20666 and <= 20668 or
        >= 20670 and <= 20692 or
        >= 20696 and <= 20697 or
        >= 20702 and <= 20719 or
        20736 or
        20739 or
        >= 20741 and <= 20742 or
        >= 20744 and <= 20746 or
        >= 20750 and <= 20753 or
        >= 20815 and <= 20862 or
        >= 20994 and <= 20996 or
        // 旧装备支援、庆典或已关闭的周任务
        >= 8722 and <= 8724 or
        8734 or
        8746 or
        // 圣域预热及绝望之塔限时挑战
        >= 17000 and <= 17007;

    // Event quests actually implemented by a server system. Every other PVF
    // event quest is an old unopened activity; its client-side reward panel is
    // empty, so keep it out of the quest manual until an event is implemented.
    private static readonly HashSet<uint> ActiveEventQuests = [20737u,20738u,20743u,8884u,8885u,8886u,8891u,8892u,8893u,8895u,8896u,SeriaDailyQuest.QuestId, 9758u, 9759u]; // 8895/8896：成长支援教官/司令部任务（解锁活动NPC进入）
    private static bool IsUnopenedEventQuest(uint id, bool eventPath, bool eventTag, HashSet<uint> accepted)
        => (eventPath || eventTag) && !ActiveEventQuests.Contains(id) && !accepted.Contains(id);
    private static bool IsUnopenedEventQuest(uint id)
    {
        if (ActiveEventQuests.Contains(id)) return false;
        var q=Quests.Value.FirstOrDefault(x=>x.Id==id);
        return q!=null && (q.EventPath||q.EventTag);
    }

    // The flat catalog keeps only the first prerequisite group. At story joins
    // any complete group qualifies, but every quest within that group is required.
    private static bool PrerequisitesMet(Quest q, HashSet<uint> complete, uint? finished = null)
    {
        // Legacy upper awakening and the current scroll are alternate paths.
        if(q.Id==6420) return finished.HasValue ? (finished.Value is 6413 or 12313) && complete.Contains(finished.Value)
            : complete.Contains(6413u) || complete.Contains(12313u);
        // 2679 has two separate [pre required quest] blocks in V34.
        if(q.Id==2679)return finished.HasValue?finished.Value is 2674 or 2678 && complete.Contains(finished.Value)
            : complete.Contains(2674u) || complete.Contains(2678u);
        var branch = PastQuests.EpicBranch(q.Id);
        if (branch != null && branch.Collisions.Any(complete.Contains)) return false;
        if (branch != null && branch.Required.Length > 1)
            return branch.Required.Any(group => group.Length > 0 &&
                (!finished.HasValue || group.Contains(finished.Value)) && group.All(complete.Contains));
        return (!finished.HasValue || q.Previous.Contains(finished.Value)) &&
            (q.Id == 8935 || q.Previous.All(complete.Contains));
    }

    private static IReadOnlyList<uint> BuildOffers(CharRow row)
    {
        int grow = CharStore.GetGrowType(row);
        var blade = BladeSongRestrictions.Parse(row);
        var books=CharStore.ReadBooks(row);
        var history = CharStore.GetCompletedQuests(row).ToHashSet();
        var complete=EffectiveCompleted(row).ToHashSet();var accepted=CharStore.GetAcceptedQuests(row).ToHashSet();
        // DIAG blade-song-quests: 限制中的活动角色可接列表只剩 etc [acceptable quest list]；
        // 非活动角色看不到专属任务。活动结束的转换在角色列表阶段已落标记，这里不用再判结束。
        return Array.AsReadOnly(Quests.Value.Where(q=>
            (EpicQuests.ParentOf(q.Id)==0 || accepted.Contains(EpicQuests.ParentOf(q.Id)))
            && !IsRetired(q.Id)
            && !(q.Id==12313 && accepted.Contains(6413u) || q.Id==6413 && accepted.Contains(12313u))
            && (!CharStore.BookIds.Contains(q.Id) || accepted.Contains(q.Id) || books.Contains(q.Id))
            && TitleAchievements.MayOffer(q.Id,history)
            && (!TitleAchievements.Handles(q.Id) || row.Level>=q.Min && row.Level<=q.Max)
            && !IsUnopenedEventQuest(q.Id,q.EventPath,q.EventTag,accepted)
            && !complete.Contains(q.Id)&&!EpicQuests.IsSubOfCompletedParent(q.Id,complete)&&BladeSongRestrictions.CanAcceptQuest(blade,row.Level,q.Id)&&FactionQuests.Visible(row,q.Id)&&CharacterEligible(row,q,grow)&&(accepted.Contains(q.Id)||
            row.Level>=q.Min&&row.Level<=q.Max&&q.Grade!="`[invisible]`"&&q.Grade!="`[system]`"
            &&(PrerequisitesMet(q,complete) || (q.Id==12462 && blade.IsBlade && complete.Contains(12461u)))&&!q.Excluded.Any(complete.Contains)))
            .Select(q=>q.Id).Distinct().Order().ToArray());
    }
    // Validate client story requests before persisting them.
    public static bool CanRequestStory(CharRow row, uint id)
    {
        var active = CharStore.GetAcceptedQuests(row);
        if (!Exists(id) || IsRetired(id) || !FactionQuests.Visible(row,id)) return false;
        if (TitleAchievements.Handles(id)) return Available(row).Contains(id);
        if (active.Contains(id)) return true;
        if(CharStore.BookIds.Contains(id))return Available(row).Contains(id);
        if (id is >=8737 and <=8743) return active.Contains(8736u) && Available(row).Contains(id);
        if (id==8736) return Available(row).Contains(id);
        if (QuestSeries.Catalog.ContainsKey(id) || Quests.Value.Any(q=>q.Id==id && q.Chain is 2 or 3 or 4))
            return Available(row).Contains(id);
        if (id is >=8891 and <=8893 or 8895 or 8896 or 9758 or 9759 or >=8884 and <=8886 or >=12211 and <=12217 or >=6062 and <=6065 || SeasonCatalog.ProofQuest(id)) return Available(row).Contains(id);
        if (IsUnopenedEventQuest(id)) return false;
        uint parent = EpicQuests.ParentOf(id);
        if (parent != 0 && Quests.Value.Any(q=>q.Id==parent && q.Grade=="`[epic]`"))
            return active.Contains(parent);
        return !Quests.Value.Any(q=>q.Id==id && q.Grade=="`[epic]`" && q.Previous.Length>0)
            || Available(row).Contains(id);
    }

    // N21 drives the NPC offer icons. The manual also contains active quests,
    // which must only be sent in N561 while they are being tracked.
    public static IReadOnlyList<uint> GuidanceOffers(CharRow row)
    {
        var accepted = CharStore.GetAcceptedQuests(row);
        return accepted.Count == 0 ? Available(row) : Available(row).Except(accepted).ToArray();
    }

    public static uint NextEpic(CharRow row, uint finished)
    {
        const string epic = "`[epic]`";
        if (!Quests.Value.Any(q=>q.Id==finished && q.Grade==epic) ||
            !CharStore.GetCompletedQuests(row).Contains(finished)) return 0;
        var active = CharStore.GetAcceptedQuests(row);
        var available = Available(row).ToHashSet();
        var complete = EffectiveCompleted(row).ToHashSet();
        var next = Quests.Value.Where(q=>q.Grade==epic && PrerequisitesMet(q,complete,finished)
            && !active.Contains(q.Id) && available.Contains(q.Id) && PastQuests.CanAcceptKnownQuest(row,q.Id))
            .Select(q=>q.Id).Distinct().Take(2).ToArray();
        return next.Length==1 && !FactionQuests.Handles(next[0]) ? next[0] : 0;
    }

    public static int NextBlockedEpicMinLevel(CharRow? row)
    {
        if (row == null || row.Level >= 100) return 0;
        var complete = EffectiveCompleted(row).ToHashSet();
        var accepted = CharStore.GetAcceptedQuests(row).ToHashSet();
        int grow = CharStore.GetGrowType(row);
        bool hasEpicNow = Quests.Value.Any(q => q.Grade == "`[epic]`" && !complete.Contains(q.Id) && CharacterEligible(row, q, grow)
            && (accepted.Contains(q.Id) || (row.Level >= q.Min && row.Level <= q.Max && PrerequisitesMet(q,complete) && !q.Excluded.Any(complete.Contains))));
        if (hasEpicNow) return 0;
        int best = int.MaxValue;
        foreach (var q in Quests.Value)
        {
            if (q.Grade != "`[epic]`" || q.Previous.Length == 0 || q.Min <= row.Level || q.Min > 100 || q.Min - row.Level > 5) continue;
            if (complete.Contains(q.Id) || q.Excluded.Any(complete.Contains)) continue;
            if (!PrerequisitesMet(q,complete) || !CharacterEligible(row, q, grow)) continue;
            if (q.Min < best) best = q.Min;
        }
        return best == int.MaxValue ? 0 : best;
    }
}
