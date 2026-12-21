using System.Collections.Generic;

namespace FreshRoot;

// Frozen from this server's Script.pvf ([action type] of every stackable .stk).
// All items sharing an action label behave identically; the active
// stackable.lst set and retired event variants are listed together so GM-issued
// duplicates work too.
//   99  [achievement quest clear]  title-book achievement ticket
//   183 [side quest clear]         side ticket (same achievement-title rule as 99)
//   130 [any quest clear] a...     explicit target-list tickets (slot chains + frozen lists)
//   119 [first awaken clear]       first awakening (1 1 = includes self-awakening)
//   122 [second awaken clear]      second awakening (0 1 = includes self-awakening)
//   171 [gm quest clear]           Lv1..90 epic main-line marking (10164630)
//   182 [lv clear] N               Lv1..N epic main-line + general titles (10301410)
//   181 [epic quest clear] N       Lv1..N epic main-line only (10162215)
//   -   [third awaken clear] 0     third awakening (10314891; client action id is not in
//                                  the reference label table, identified by item id instead)
public static partial class CompletionTicketCatalog
{
    public enum MainLineTicketKind { Gm, LevelClear, EpicClear }

    public readonly record struct GeneralTitleQuest(uint QuestId, int MinLevel, long TitleItemId);

    public static readonly uint[][] SlotChains =
    {
        new uint[] { 674, 649 },
        new uint[] { 675, 650 },
        new uint[] { 2635, 2636 }
    };

    public static readonly HashSet<long> AchievementTicketIds = new()
    {
        10006087L, 10006106L, 10006417L, 10090489L, 10147979L, 10148494L, 10149036L, 10150600L, 10150921L, 10151253L,
        10152179L, 10153514L, 10154425L, 10155946L, 10156033L, 10157166L, 10157202L, 10157748L, 10158450L, 10158513L,
        10158730L, 10158862L, 10159419L, 10160336L, 10160424L, 10160542L, 10160886L, 10161092L, 10162927L, 10163926L,
        10164043L, 490000006L, 490000153L, 490000694L, 490001424L, 490001724L, 490001880L, 490001926L, 490001939L, 490001977L,
        490002785L, 490002880L, 490003565L, 490003754L, 490003907L, 490003948L, 490004365L, 490004430L, 490004673L, 490004747L,
        490005064L, 490005219L, 490005569L, 490005730L, 490006068L, 490006561L
    };

    public static readonly HashSet<long> SideTicketIds = new()
    {
        10162220L
    };

    public static readonly HashSet<long> AuxSlotTicketIds = new()
    {
        10005391L, 10151837L, 10154422L, 10156036L, 10157168L, 10157337L, 10157473L, 10158511L, 10160334L, 10160884L,
        10162217L, 10163944L, 10303917L, 10304130L, 10307291L, 10308252L, 10309804L, 10314766L, 10318856L, 10319001L,
        10319643L, 10320947L, 50060633L, 490000716L, 490000730L, 490001725L, 490001885L, 490001974L, 490003030L, 490003091L,
        490003128L, 490003560L, 490003905L, 490004056L, 490004366L, 490004434L, 490004671L, 490005087L, 490005565L, 490005722L,
        490006077L, 490006557L, 490007895L, 490008165L, 490009130L, 490009354L, 490010413L, 490010922L, 490011390L, 490012858L,
        490012993L, 490014411L, 490016730L, 490016923L, 490016982L, 490017209L, 490017392L, 490017852L, 490018019L, 490018077L,
        490018842L, 490018991L, 490019493L, 490020056L, 490020588L, 490020822L, 490021490L, 490021620L, 490021872L, 490022524L,
        490022728L, 490023088L, 490023161L, 490024967L, 490025823L, 490702985L, 490703158L, 490704510L, 490705262L, 490705636L,
        490706667L, 490706830L, 490706911L, 490707136L, 490709723L, 490710143L, 490711256L
    };

    public static readonly HashSet<long> MagicSlotTicketIds = new()
    {
        10005390L, 10151838L, 10154423L, 10156037L, 10157169L, 10157747L, 10158512L, 10160335L, 10160885L, 10162218L,
        10163945L, 10303918L, 10304131L, 10307292L, 10308253L, 10309805L, 10314767L, 10318857L, 10319002L, 10319644L,
        10320948L, 50060634L, 490000717L, 490000731L, 490001726L, 490001886L, 490001975L, 490003031L, 490003090L, 490003129L,
        490003906L, 490004057L, 490004367L, 490004435L, 490004672L, 490005088L, 490005566L, 490005727L, 490006078L, 490006558L,
        490006696L, 490007896L, 490008164L, 490009131L, 490009357L, 490010417L, 490010924L, 490011392L, 490012859L, 490012994L,
        490014412L, 490016731L, 490016924L, 490016983L, 490017211L, 490017393L, 490017853L, 490018020L, 490018080L, 490018845L,
        490018994L, 490019494L, 490020057L, 490020591L, 490020825L, 490021493L, 490021621L, 490021875L, 490022525L, 490022729L,
        490023089L, 490023160L, 490024970L, 490025824L, 490702986L, 490703159L, 490704511L, 490705263L, 490705637L, 490706668L,
        490706831L, 490706912L, 490707137L, 490709725L, 490710144L, 490711257L
    };

    public static readonly HashSet<long> EarringSlotTicketIds = new()
    {
        10158900L, 10162219L, 10163181L, 10303919L, 10304129L, 10307293L, 10308254L, 10309806L, 10314768L, 10318858L,
        10319003L, 10319645L, 10320949L, 50060635L, 490006002L, 490006407L, 490006598L, 490006814L, 490007897L, 490008013L,
        490008091L, 490008163L, 490008275L, 490008546L, 490009132L, 490009392L, 490009878L, 490010426L, 490010930L, 490011403L,
        490012277L, 490012867L, 490012995L, 490014413L, 490016732L, 490016925L, 490016984L, 490017217L, 490017394L, 490017854L,
        490018021L, 490018089L, 490018855L, 490019003L, 490019499L, 490020062L, 490020600L, 490020834L, 490021507L, 490021622L,
        490021889L, 490022530L, 490022731L, 490023097L, 490023162L, 490024979L, 490025829L, 490702987L, 490703160L, 490704545L,
        490705264L, 490705638L, 490706669L, 490706832L, 490706913L, 490707138L, 490709732L, 490710145L, 490711258L
    };

    public static readonly HashSet<long> FirstAwakeningTicketIds = new()
    {
        10004717L, 10004941L, 10005342L, 10005938L, 10006085L, 10006340L, 10006418L, 10006504L, 10006706L, 10007534L,
        10008465L, 10099184L, 10101880L, 10146822L, 10146830L, 10146831L, 10149033L, 10150724L, 10150752L, 10150811L,
        10151464L, 10156035L, 10157167L, 10157835L, 10158863L, 10159052L, 10160337L, 10160891L, 10162418L, 10162928L,
        10163924L, 10164042L, 10303236L, 10303915L, 10318999L, 490000007L, 490000051L, 490000111L, 490000477L, 490000733L,
        490000739L, 490001310L, 490001869L, 490001935L, 490002878L, 490003029L, 490003184L, 490003558L, 490003900L, 490004173L,
        490004369L, 490004665L, 490004743L, 490005061L, 490005563L, 490005721L, 490006069L, 490006555L, 490008306L, 490009128L,
        490011684L, 490016728L, 490016945L, 490017205L, 490017390L, 490017850L, 490018017L, 490018074L, 490018839L, 490018987L,
        490019492L, 490020055L, 490020585L, 490020819L, 490021485L, 490021618L, 490021867L, 490022523L, 490022727L, 490023087L,
        490024963L, 490025821L, 490700077L, 490703960L, 490704512L, 490705634L, 490709721L, 490710141L, 490711254L
    };

// Single-parameter [first awaken clear] 1 tickets: "外传角色无法使用" (jobs 9/10).
    public static readonly HashSet<long> FirstAwakeningNoOutcastIds = new()
    {
        10099184L, 10101880L, 10146822L, 10146830L, 10146831L, 10149033L, 10150724L, 10150752L, 10150811L, 10151464L,
        10156035L, 10157167L, 10158863L, 10160337L, 10160891L, 10162418L, 10162928L, 10163924L, 10164042L, 490000111L,
        490001869L, 490001935L, 490002878L, 490004173L, 490004369L, 490703960L, 490704512L
    };

    public static readonly HashSet<long> SecondAwakeningTicketIds = new()
    {
        10005343L, 10005939L, 10006086L, 10006419L, 10146823L, 10147978L, 10148493L, 10149034L, 10150599L, 10150725L,
        10150753L, 10150812L, 10151252L, 10151465L, 10151834L, 10153513L, 10155945L, 10156034L, 10157170L, 10157836L,
        10158864L, 10159418L, 10160338L, 10161363L, 10162422L, 10162929L, 10164039L, 10164650L, 10303235L, 10303829L,
        10303916L, 10304288L, 10307295L, 10309850L, 10314765L, 10318837L, 10319000L, 10320950L, 50060636L, 490000008L,
        490000052L, 490000112L, 490000317L, 490000734L, 490000742L, 490001857L, 490001936L, 490002879L, 490003032L, 490003185L,
        490003567L, 490003901L, 490004172L, 490004368L, 490004666L, 490004746L, 490005728L, 490006070L, 490008307L, 490009129L,
        490012992L, 490016729L, 490016946L, 490017214L, 490017391L, 490017851L, 490018018L, 490018085L, 490018850L, 490018998L,
        490019498L, 490020061L, 490020595L, 490020829L, 490021499L, 490021619L, 490021881L, 490022529L, 490022730L, 490023093L,
        490023163L, 490024974L, 490025826L, 490703961L, 490704513L, 490705635L, 490709728L, 490710142L, 490711255L
    };

// Single-parameter [second awaken clear] 0 tickets: "外传角色无法使用" (jobs 9/10).
    public static readonly HashSet<long> SecondAwakeningNoOutcastIds = new()
    {
        10005343L, 10005939L, 10006086L, 10006419L, 10146823L, 10147978L, 10148493L, 10149034L, 10150599L, 10150725L,
        10150753L, 10150812L, 10151252L, 10151465L, 10151834L, 10153513L, 10155945L, 10156034L, 10157170L, 10158864L,
        10159418L, 10160338L, 10161363L, 10162422L, 10162929L, 10164039L, 10164650L, 10303829L, 10304288L, 490000008L,
        490000052L, 490000112L, 490000317L, 490000734L, 490000742L, 490001857L, 490001936L, 490002879L, 490003032L, 490004172L,
        490004368L, 490703961L, 490704513L
    };

    public static readonly HashSet<long> ThirdAwakeningTicketIds = new()
    {
        10314891L
    };

    // Main-line marking tickets (no exp/gold/item rewards, no job/skill change).
    // [gm quest clear] marks all job-eligible epic quests up to Lv90 (the item's
    // description range 1~90); [lv clear] N also marks the title-book general
    // quests up to N and grants the general title set; [epic quest clear] N only
    // marks epic quests up to N.
    public static readonly HashSet<long> GmQuestClearTicketIds = new() { 10164630L };
    public static readonly HashSet<long> LevelClearTicketIds = new() { 10301410L };
    public static readonly HashSet<long> EpicClearTicketIds = new() { 10162215L };

    public static bool TryMainLineTicket(long itemId, out MainLineTicketKind kind, out int maxLevel)
    {
        if (GmQuestClearTicketIds.Contains(itemId)) { kind = MainLineTicketKind.Gm; maxLevel = 90; return true; }
        if (LevelClearTicketIds.Contains(itemId)) { kind = MainLineTicketKind.LevelClear; maxLevel = 90; return true; }
        if (EpicClearTicketIds.Contains(itemId)) { kind = MainLineTicketKind.EpicClear; maxLevel = 90; return true; }
        kind = default; maxLevel = 0; return false;
    }

    public static bool IsKnownTicketItem(long itemId) =>
        TryMainLineTicket(itemId, out _, out _) || IsThirdAwakeningTicket(itemId) ||
        IsAchievementTicket(itemId) || FirstAwakeningTicketIds.Contains(itemId) ||
        SecondAwakeningTicketIds.Contains(itemId) || AuxSlotTicketIds.Contains(itemId) ||
        MagicSlotTicketIds.Contains(itemId) || EarringSlotTicketIds.Contains(itemId) ||
        AnyQuestTickets.ContainsKey(itemId);

    // etc/titlebook.etc [title collection info] `general` (普通成就), in slot order.
    // MinLevel 10000 entries are unreachable placeholders kept for completeness.
    public static readonly GeneralTitleQuest[] GeneralTitleQuests =
    {
        new(6501, 10, 26596L),
        new(6502, 10, 26597L),
        new(6503, 10, 26598L),
        new(6504, 10, 26599L),
        new(6505, 10, 26600L),
        new(6506, 10, 26601L),
        new(6507, 10, 26602L),
        new(6508, 10, 26603L),
        new(6509, 10, 26604L),
        new(6510, 10, 26605L),
        new(6512, 10, 26607L),
        new(6513, 10, 26608L),
        new(6515, 10, 26610L),
        new(6516, 10, 26611L),
        new(6517, 10, 26612L),
        new(6518, 10, 26613L),
        new(6519, 10, 26614L),
        new(6520, 10, 26615L),
        new(6521, 10, 26616L),
        new(6522, 10, 26617L),
        new(6523, 10, 26618L),
        new(6524, 10, 26620L),
        new(6525, 10, 26621L),
        new(6526, 10, 26622L),
        new(6527, 10, 26623L),
        new(6528, 10, 26624L),
        new(6529, 10, 26625L),
        new(6530, 10, 26626L),
        new(6531, 10000, 26628L),
        new(6545, 10, 26634L),
        new(6546, 10, 26660L),
        new(6547, 10, 26661L),
        new(6548, 10, 26662L),
        new(6549, 10, 26636L),
        new(6550, 10, 26637L),
        new(6551, 10, 26638L),
        new(6552, 10, 26639L),
        new(6553, 10, 26640L),
        new(6554, 10, 26641L),
        new(6555, 10, 26663L),
        new(6556, 10, 26664L),
        new(6557, 10, 26665L),
        new(6558, 10, 26666L),
        new(6559, 10, 26667L),
        new(6560, 10, 26668L),
        new(6561, 10, 26669L),
        new(6562, 10, 26670L),
        new(6649, 10, 26735L),
        new(6650, 10, 26736L),
        new(6652, 10, 26810L),
        new(6653, 10, 26811L),
        new(6654, 10, 26812L),
        new(6655, 10, 26813L),
        new(6656, 10, 26814L),
        new(6657, 10, 26815L),
        new(6658, 10, 26825L),
        new(6659, 10, 26826L),
        new(6660, 10, 26827L),
        new(6661, 10, 26828L),
        new(6662, 10, 26829L),
        new(6697, 10000, 100331240L),
        new(6698, 10, 100331284L),
        new(6719, 10000, 100331295L),
        new(6720, 10000, 100331296L),
        new(6721, 10000, 100331297L),
        new(6726, 10, 100331317L),
        new(6727, 10, 100331318L),
        new(6728, 10, 100331319L),
        new(6729, 10, 100331320L),
        new(6730, 10, 100331321L),
        new(6731, 10, 100331322L),
        new(6732, 10, 100331323L),
        new(6733, 10, 100331324L),
        new(6734, 10, 100331325L),
        new(6735, 85, 100331403L),
        new(6736, 85, 100331404L),
        new(6737, 85, 100331405L),
        new(6738, 85, 100331406L),
        new(6739, 85, 100331407L),
        new(6740, 85, 100331408L),
        new(6741, 85, 100331410L),
        new(6742, 85, 100331411L),
        new(6743, 85, 100331412L),
        new(6744, 85, 100331413L),
        new(6745, 85, 100331414L),
        new(6746, 85, 100331415L),
        new(6754, 90, 100331568L),
        new(6755, 90, 100331569L),
        new(6756, 90, 100331570L),
        new(6757, 90, 100331571L),
        new(6758, 90, 100331572L),
        new(6759, 90, 100331573L),
        new(6771, 86, 100331556L),
        new(6772, 86, 100331557L),
        new(6773, 87, 100331558L),
        new(6774, 87, 100331559L),
        new(6775, 87, 100331560L),
        new(6776, 88, 100331561L),
        new(8907, 90, 400330129L),
        new(8908, 90, 400330130L),
        new(8909, 90, 400330131L),
        new(8910, 90, 400330132L),
        new(8911, 90, 400330133L),
        new(8912, 90, 400330134L)
    };

    public static bool IsAchievementTicket(long id) => AchievementTicketIds.Contains(id) || SideTicketIds.Contains(id);
    public static bool IsThirdAwakeningTicket(long id) => ThirdAwakeningTicketIds.Contains(id);

    public static bool TrySlotTicket(long itemId, out uint[] quests, out int minLevel, out int slotBit)
    {
        if (AuxSlotTicketIds.Contains(itemId)) { quests = new uint[] { 674, 649 }; minLevel = 60; slotBit = 1; return true; }
        if (MagicSlotTicketIds.Contains(itemId)) { quests = new uint[] { 675, 650 }; minLevel = 65; slotBit = 2; return true; }
        if (EarringSlotTicketIds.Contains(itemId)) { quests = new uint[] { 2635, 2636 }; minLevel = 90; slotBit = 16; return true; }
        if (AnyQuestTickets.TryGetValue(itemId, out var any)) { quests = any.Quests; minLevel = any.MinLevel; slotBit = 0; return true; }
        quests = null!; minLevel = 0; slotBit = 0; return false;
    }
}
