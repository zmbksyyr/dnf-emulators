import type { InventoryTab } from "./domain";
export const bagTabs: { id: InventoryTab; label: string }[] = [
  { id: "bag", label: "物品栏" },
  { id: "equipped", label: "穿戴栏" },
  { id: "petbag", label: "宠物栏" },
  { id: "warehouse", label: "仓库" },
  { id: "account", label: "账号仓库" },
  { id: "pets", label: "宠物" },
  { id: "avatars", label: "时装" },
  { id: "emblems", label: "徽章" },
];
