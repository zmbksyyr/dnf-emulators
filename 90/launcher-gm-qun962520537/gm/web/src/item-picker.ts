import type { Attachment, Item } from "./domain.ts";

export type CatalogItem = Pick<Item, "id" | "name" | "expiration"> & {
  category?: string;
  kind?: string;
  subtype?: string;
  remote?: { kind?: string; subtype?: string };
};
export const catalogBatchSizes = [300, 500, 1000] as const;

export function isSingleCountEquipment(item: { kind?: string; category?: string; subtype?: string; remote?: { kind?: string; subtype?: string } }): boolean {
  const kind = item.kind || item.remote?.kind;
  if (kind === "equipment") return true;
  return ["武器", "防具", "首饰", "辅助装备", "特殊装备", "装备", "时装", "宠物", "宠物装备"].includes(item.category || "");
}

const ENHANCEABLE_SUBTYPES = new Set([
  "weapon",
  "coat",
  "shoulder",
  "pants",
  "shoes",
  "waist",
  "amulet",
  "wrist",
  "ring",
  "support",
  "magic stone",
  "support weapon",
]);

export function canEnhanceAttachment(item: { kind?: string; category?: string; subtype?: string }): boolean {
  const sub = (item.subtype || "").trim().toLowerCase();
  if (sub) {
    return (!item.kind || item.kind === "equipment") && ENHANCEABLE_SUBTYPES.has(sub);
  }
  if (["时装", "徽章", "宠物", "宠物装备", "称号"].includes(item.category || "")) return false;
  return item.kind === "equipment" || ["武器", "防具", "首饰", "辅助装备", "特殊装备", "装备"].includes(item.category || "");
}

export function canForgeAttachment(item: { kind?: string; category?: string; subtype?: string }): boolean {
  const sub = (item.subtype || "").trim().toLowerCase();
  if (sub) return (!item.kind || item.kind === "equipment") && sub === "weapon";
  return item.category === "武器";
}

// 增幅（异次元属性红字）与强化共用同一张"可强化装备类型"表：后端的
// gmItemSupportsEquipmentAttributes 对两者是同一个集合（武器/上衣/头肩/下装/鞋/
// 腰带/项链/手镯/戒指/辅助装备/魔法石/副武器），时装、宠物、称号都不支持。
// 这里只决定附件行是否渲染控件；能不能算出红字初值由服务端按 PVF 再判定一次。
export function canAmplifyAttachment(item: { kind?: string; category?: string; subtype?: string }): boolean {
  return canEnhanceAttachment(item);
}

// 异次元属性（红字类型）→ 中文名。数值口径与后端 itemcfgAmplifyTypeOptions /
// InventoryModels 一致：1=体力、2=精神、3=力量、4=智力。
// 展示顺序按玩家习惯排成 力量/智力/体力/精神，界面只出现中文名。
export const amplifyStatOptions = [
  { value: 3, label: "力量" },
  { value: 4, label: "智力" },
  { value: 1, label: "体力" },
  { value: 2, label: "精神" },
] as const;

export function amplifyStatLabel(value?: number): string {
  return amplifyStatOptions.find((v) => v.value === value)?.label || "";
}

function clampInt(value: unknown, max: number): number {
  return typeof value === "number" && Number.isInteger(value) && value >= 0
    ? Math.min(max, value)
    : 0;
}

// 红字类型是 1..4 的枚举，0 表示"无红字（可强化）"。
function clampAmplifyStat(value: unknown): number {
  return typeof value === "number" && Number.isInteger(value) && value >= 1 && value <= 4
    ? value
    : 0;
}

function cleanAttachment(item: Attachment): Attachment {
  const kind = item.kind;
  const subtype = item.subtype;
  const category = item.category;
  const enhanceable = canEnhanceAttachment({ kind, category, subtype });
  const forgeable = canForgeAttachment({ kind, category, subtype });
  const amplify = canAmplifyAttachment({ kind, category, subtype })
    ? clampAmplifyStat(item.amplify)
    : 0;
  return {
    id: item.id,
    name: item.name,
    ...(item.expiration ? { expiration: item.expiration } : {}),
    ...(kind ? { kind } : {}),
    ...(subtype ? { subtype } : {}),
    ...(category ? { category } : {}),
    count: item.count,
    // 强化与增幅是同一个 +N 等级槽，只能二选一；选择了增幅属性就不再保留强化等级。
    enhance: enhanceable && !amplify ? clampInt(item.enhance, 31) : 0,
    ...(forgeable ? { forge: clampInt(item.forge, 8) } : {}),
    ...(amplify
      ? { amplify, amplifyLevel: clampInt(item.amplifyLevel, 31) }
      : {}),
  };
}

export function appendAttachments(current: Attachment[], selected: CatalogItem[], count: number): Attachment[] {
  if (!Number.isInteger(count) || count < 1 || count > 99999) throw new Error("数量须为 1–99999 的整数");
  const result = new Map(current.map(item => [item.id, cleanAttachment(item)]));
  for (const item of new Map(selected.map(item => [item.id, item])).values()) {
    const previous = result.get(item.id);
    const single = isSingleCountEquipment(item);
    const prevCount = previous && Number.isInteger(previous.count) && previous.count > 0 ? previous.count : 0;
    const nextCount = single ? 1 : prevCount + count;
    if (nextCount > 99999) throw new Error(`${item.name} 的附件总数量不能超过 99999`);
    const kind = item.kind || item.remote?.kind || previous?.kind;
    const subtype = item.subtype || item.remote?.subtype || previous?.subtype;
    const category = item.category || previous?.category;
    const expiration = item.expiration ?? previous?.expiration;
    const enhanceable = canEnhanceAttachment({ kind, category, subtype });
    const forgeable = canForgeAttachment({ kind, category, subtype });
    const amplify = canAmplifyAttachment({ kind, category, subtype })
      ? clampAmplifyStat(previous?.amplify)
      : 0;
    result.set(item.id, {
      id: item.id,
      name: item.name,
      ...(expiration ? { expiration } : {}),
      ...(kind ? { kind } : {}),
      ...(subtype ? { subtype } : {}),
      ...(category ? { category } : {}),
      count: nextCount,
      enhance: enhanceable && !amplify ? clampInt(previous?.enhance, 31) : 0,
      ...(forgeable ? { forge: clampInt(previous?.forge, 8) } : {}),
      ...(amplify
        ? { amplify, amplifyLevel: clampInt(previous?.amplifyLevel, 31) }
        : {}),
    });
  }
  return [...result.values()];
}
