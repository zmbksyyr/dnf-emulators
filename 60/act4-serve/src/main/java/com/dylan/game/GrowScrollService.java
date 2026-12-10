package com.dylan.game;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import com.dylan.protocol.body.Cmd32ReplyBody;
import com.dylan.protocol.body.ItemListType;
import com.dylan.store.CharacterRow;
import com.dylan.store.blob.InvenItem;
import com.dylan.store.blob.ItemArray;

/**
 * 转职秘籍 / 觉醒秘籍（任务页道具，右键 → 确认窗 61 → CMD 32 {@code u16 槽}）。
 *
 * <p>照台服 {@code CUser::UseQuestItem}：
 * <ul>
 *   <li>按物品号查（职业, 一转, 觉醒）；职业不符回 REPLY 32 {@code 00 11}；觉醒秘籍要求已经转职。</li>
 *   <li>删掉快捷栏和任务页里同一类（转职类 / 觉醒类）的全部秘籍。</li>
 *   <li>转职：技能树重置（SP 按等级和已完成任务重算），换成新一转的技能；
 *       觉醒：保留技能，加觉醒技能。</li>
 *   <li>成功不回 REPLY 32，发自己和周围的 NOTI 2 + 技能信息。</li>
 * </ul>
 */
public final class GrowScrollService {

    /** 职业（character.lst 编号）、一转编号（[growtype name] 里的位置）、是否觉醒。 */
    record Scroll(int job, int firstGrow, boolean awakening) {}

    private static final int SWORDMAN = 0;
    private static final int FIGHTER = 1;
    private static final int GUNNER = 2;
    private static final int MAGE = 3;
    private static final int PRIEST = 4;

    private static final Map<Integer, Scroll> SCROLLS = Map.ofEntries(
            // 转职秘籍（台服 0xFC9..0xFD4、0xFEF..0xFF2、0x1045..0x1048）
            job(4041, SWORDMAN, 1), job(4042, SWORDMAN, 2), job(4043, SWORDMAN, 3), job(4044, SWORDMAN, 4),
            job(4046, FIGHTER, 1), job(4045, FIGHTER, 2), job(4047, FIGHTER, 3), job(4048, FIGHTER, 4),
            job(4049, GUNNER, 1), job(4051, GUNNER, 2), job(4050, GUNNER, 3), job(4052, GUNNER, 4),
            job(4079, MAGE, 1), job(4081, MAGE, 2), job(4080, MAGE, 3), job(4082, MAGE, 4),
            job(4165, PRIEST, 1), job(4166, PRIEST, 2), job(4167, PRIEST, 3), job(4168, PRIEST, 4),
            // 转职秘籍第二套（台服 0xFF7..0x1006）
            job(4087, SWORDMAN, 1), job(4088, SWORDMAN, 2), job(4089, SWORDMAN, 3), job(4090, SWORDMAN, 4),
            job(4092, FIGHTER, 1), job(4091, FIGHTER, 2), job(4093, FIGHTER, 3), job(4094, FIGHTER, 4),
            job(4095, GUNNER, 1), job(4097, GUNNER, 2), job(4096, GUNNER, 3), job(4098, GUNNER, 4),
            job(4099, MAGE, 1), job(4101, MAGE, 2), job(4100, MAGE, 3), job(4102, MAGE, 4),
            // 觉醒秘籍（台服 0x105C..0x1065、0x1079..0x107D）
            awaken(4188, FIGHTER, 1), awaken(4189, FIGHTER, 2), awaken(4190, FIGHTER, 3), awaken(4191, FIGHTER, 4),
            awaken(4192, GUNNER, 1), awaken(4193, GUNNER, 2), awaken(4194, GUNNER, 3), awaken(4195, GUNNER, 4),
            awaken(4196, MAGE, 1), awaken(4197, MAGE, 2), awaken(4217, MAGE, 3),
            awaken(4218, SWORDMAN, 1), awaken(4219, SWORDMAN, 2), awaken(4220, SWORDMAN, 3),
            awaken(4221, SWORDMAN, 4));

    private static Map.Entry<Integer, Scroll> job(int id, int job, int grow) {
        return Map.entry(id, new Scroll(job, grow, false));
    }

    private static Map.Entry<Integer, Scroll> awaken(int id, int job, int grow) {
        return Map.entry(id, new Scroll(job, grow, true));
    }

    private GrowScrollService() {
    }

    public static boolean isScroll(int itemId) {
        return SCROLLS.containsKey(itemId);
    }

    /** 成功返回 null（不回 REPLY 32）；失败返回错误码和原因。 */
    static IncreaseStatusService.Outcome use(GameSession s, int itemId) {
        Scroll scroll = SCROLLS.get(itemId);
        CharacterRow row = s.character();
        var store = s.store();
        if (scroll == null || row == null || store == null) {
            return failed("物品 " + itemId + " 不是转职 / 觉醒秘籍，或角色数据没装载");
        }
        if (row.job() != scroll.job()) {
            return failed("秘籍 " + itemId + " 是职业 " + scroll.job() + " 的，角色职业 " + row.job());
        }
        int curFirst = StatService.firstGrow(row.growType());
        if (scroll.awakening() && curFirst == 0) {
            return failed("还没转职，觉醒秘籍 " + itemId + " 用不了");
        }

        int first = scroll.firstGrow();
        int second = scroll.awakening() ? 1 : 0;
        int packed = StatService.packGrowType(first, second);
        if (!store.character().saveGrowType(s.characNo(), packed)) {
            return failed("转职存库失败");
        }
        s.character(new CharacterRow(row.characNo(), row.characName(), row.job(),
                row.lev(), packed, row.sex(), row.guildId()));

        removeScrolls(s, scroll.awakening());

        if (scroll.awakening()) {
            s.skills().changeGrowType(first, second, row.lev());
        } else {
            s.skills().resetSkills(row.lev());
        }
        s.skills().save();

        s.stats(CharacterService.combatStats(s, s.character()));
        CharacterService.resendOwnCharacterInfo(s, "秘籍转职 一转 " + first + " 觉醒 " + second);
        s.sendNow(com.dylan.protocol.body.Noti19SkillInfoBody.PACKET_ID,
                s.skills().skillInfo().toBytes());
        CharacterService.refreshDetail(s, "秘籍转职");
        System.out.println("[秘籍转职] " + s.characName() + " 用 " + itemId + " → 一转 " + first
                + " 觉醒 " + second + "（原一转 " + curFirst + "）");
        return null;
    }

    /** 台服扫快捷栏 3..8 和任务页，同一类秘籍整堆删掉（用掉的那一本也在里面）。 */
    private static void removeScrolls(GameSession s, boolean awakening) {
        InventoryService inv = s.inventory();
        ItemArray bag = inv == null ? null : inv.containerOf(ItemListType.LIST_MAIN);
        if (bag == null) {
            return;
        }
        List<Integer> slots = new ArrayList<>();
        for (int slot = BagLayout.QUICK_FIRST; slot < bag.slots(); slot++) {
            if (slot > BagLayout.QUICK_LAST && !BagLayout.TAB4.contains(slot)) {
                continue;
            }
            InvenItem item = bag.get(slot);
            if (item.isEmpty()) {
                continue;
            }
            Scroll other = SCROLLS.get((int) item.itemId());
            if (other == null || other.awakening() != awakening) {
                continue;
            }
            int count = (int) Math.max(1, item.stackCount());
            if (inv.deleteItem(ItemListType.LIST_MAIN, slot, (int) item.itemId(), count) > 0) {
                slots.add(slot);
            }
        }
        if (!slots.isEmpty()) {
            inv.save();
            inv.sendItemUpdate(ItemListType.LIST_MAIN, "秘籍转职删掉同类秘籍",
                    slots.stream().mapToInt(Integer::intValue).toArray());
        }
    }

    private static IncreaseStatusService.Outcome failed(String detail) {
        return new IncreaseStatusService.Outcome(Cmd32ReplyBody.ERROR_CANNOT_USE, false, 0, 0, 0,
                detail);
    }
}
