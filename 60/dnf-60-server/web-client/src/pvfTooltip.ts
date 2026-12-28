// 100% PVF-Driven Item, Equipment Set, Avatar Set, Skill, and HUD Pill Tooltip Engine.
// Parses .equ, .stk, .skl, and etc/equipmentpartset.etc directly from Script.pvf via PvfCatalog,
// caches parsed definitions for zero-allocation 60fps hover rendering, and draws authentic A12 tooltips.

import type { WornEquipEntry } from './a12Client'
import type { GL2SpriteRenderer } from './glRenderer'
import { normalizeImgPath } from './pvfFormat'
import type { IconRef, PvfCatalog } from './pvfCatalog'
import type { ResourceManager } from './resourceManager'
import type { WebGLTextAtlas } from './textAtlas'

export interface PvfStatLine {
  label: string
  color: 'white' | 'cyan' | 'green' | 'gray'
}

export interface PvfSetPieceInfo {
  itemId: number
  name: string
  wearSlot: number
}

export interface PvfPieceBonusBlock {
  pieces: number // 0 = full set ([set ability]), 3/5/8 = [piece set ability]
  lines: string[]
}

export interface PvfPartSetDef {
  index: number
  setName: string
  pieces: Array<{ name: string; equipType: string; wearSlot: number }>
  bonuses: PvfPieceBonusBlock[]
}

export interface WeaponArchetypeInfo {
  label: string
  speedLabel: string
  physMpPct: number
  physCdPct: number
  magMpPct: number
  magCdPct: number
}

export interface PvfItemDetail {
  itemId: number
  kind: 'equip' | 'avatar' | 'stackable'
  name: string
  name2: string
  icon: IconRef | null
  iconMark: IconRef | null
  extraIcon: IconRef | null
  fieldIcon: IconRef | null
  rarity: number // 0 common, 1 uncommon, 2 rare, 3 unique, 4 epic (史诗), 5 chronicle (勇者)
  wearSlot: number // 0..8 avatar, 9..18 equip, -1 stackable
  bagSlotRange: [number, number] // [9,40] equip, [41,72] consumable, [73,104] material, [105,136] expert, [137,168] quest
  weightGrams: number
  price: number
  value: number
  minLevel: number
  usableJobLabel: string
  attachType: 'free' | 'sealing' | 'trade' | 'trade_delete' | 'account'
  subTypeLabel: string
  slotCategoryLabel: string
  armorClass: 'cloth' | 'leather' | 'light' | 'heavy' | 'plate' | null
  weaponKey: string
  weaponInfo: WeaponArchetypeInfo | null
  maxDurability: number
  coolTimeMs: number
  stackLimit: number
  usableConsumable: boolean
  statLines: PvfStatLine[]
  rawEquipPhysAtk: number
  rawEquipMagAtk: number
  rawEquipPhysDef: number
  rawEquipMagDef: number
  rawStr: number
  rawInt: number
  rawVit: number
  rawSpr: number
  skillBonusLines: string[]
  avatarOptionDefault: string
  basicExplain: string
  explain: string
  flavorText: string
  setName: string
  setPieces: PvfSetPieceInfo[]
  setBonuses: PvfPieceBonusBlock[]
  partSetIndex: number
}

export interface PvfSkillDetail {
  job: number
  skillId: number
  name: string
  name2: string
  icon: IconRef | null
  skillClass: number // 0..4 category tab index
  isActive: boolean
  isFeatureSkill: boolean
  weaponEffectType: 'physical' | 'magical' | 'none'
  maxLevel: number
  growTypeMaxLevels: number[] // [base, grow1, grow2, grow3, grow4, ...]
  fitnessGrowTypes: number[]  // 1..4 recommended subclass(es), empty = general
  requiredLevel: number
  levelStep: number
  spCost: number
  preRequired: Array<{ skillId: number; level: number }>
  consumeCubeCount: number
  mpValues: number[]
  cdValuesMs: number[]
  castValuesMs: number[]
  commandText: string
  cmdCdDiscountPct: number
  cmdMpDiscountPct: number
  basicExplain: string
  explain: string
}

const WEAPON_ARCHETYPES: Record<string, WeaponArchetypeInfo> = {
  hcannon: { label: '手炮', speedLabel: '极慢取出速度', physMpPct: 25, physCdPct: 10, magMpPct: -25, magCdPct: 0 },
  revolver: { label: '左轮枪', speedLabel: '快速取出速度', physMpPct: 5, physCdPct: 0, magMpPct: -5, magCdPct: -5 },
  autorev: { label: '自动手枪', speedLabel: '极快取出速度', physMpPct: -10, physCdPct: -5, magMpPct: 5, magCdPct: -5 },
  musket: { label: '步枪', speedLabel: '缓慢取出速度', physMpPct: 5, physCdPct: 5, magMpPct: 5, magCdPct: 5 },
  bowgun: { label: '手弩', speedLabel: '普通取出速度', physMpPct: -5, physCdPct: -5, magMpPct: 0, magCdPct: -5 },
  ssword: { label: '短剑', speedLabel: '普通攻击速度', physMpPct: -5, physCdPct: -5, magMpPct: 5, magCdPct: 0 },
  katana: { label: '太刀', speedLabel: '快速攻击速度', physMpPct: -5, physCdPct: -5, magMpPct: -5, magCdPct: -5 },
  club: { label: '钝器', speedLabel: '普通攻击速度', physMpPct: 0, physCdPct: 0, magMpPct: 0, magCdPct: 0 },
  lsword: { label: '巨剑', speedLabel: '极慢攻击速度', physMpPct: 20, physCdPct: 10, magMpPct: -10, magCdPct: 0 },
  beamswd: { label: '光剑', speedLabel: '极快攻击速度', physMpPct: -10, physCdPct: -10, magMpPct: 0, magCdPct: 0 },
  knuckle: { label: '手套', speedLabel: '快速攻击速度', physMpPct: -5, physCdPct: -5, magMpPct: 5, magCdPct: -5 },
  gauntlet: { label: '臂铠', speedLabel: '极慢攻击速度', physMpPct: 15, physCdPct: 10, magMpPct: -10, magCdPct: 0 },
  claw: { label: '爪', speedLabel: '普通攻击速度', physMpPct: 0, physCdPct: 0, magMpPct: 0, magCdPct: 0 },
  boxing: { label: '拳套', speedLabel: '极快攻击速度', physMpPct: -5, physCdPct: -10, magMpPct: -10, magCdPct: 0 },
  tonfa: { label: '东方棍', speedLabel: '快速攻击速度', physMpPct: -5, physCdPct: -5, magMpPct: -5, magCdPct: -5 },
  spear: { label: '矛', speedLabel: '缓慢攻击速度', physMpPct: 10, physCdPct: 5, magMpPct: -10, magCdPct: 0 },
  pole: { label: '棍棒', speedLabel: '快速攻击速度', physMpPct: -5, physCdPct: -5, magMpPct: -5, magCdPct: -5 },
  rod: { label: '魔杖', speedLabel: '快速施放速度', physMpPct: -5, physCdPct: 0, magMpPct: 0, magCdPct: -5 },
  staff: { label: '法杖', speedLabel: '缓慢施放速度', physMpPct: 0, physCdPct: 0, magMpPct: 10, magCdPct: 5 },
  broom: { label: '扫把', speedLabel: '普通攻击速度', physMpPct: 0, physCdPct: 0, magMpPct: 5, magCdPct: 0 },
  cross: { label: '十字架', speedLabel: '普通攻击速度', physMpPct: 0, physCdPct: 0, magMpPct: 5, magCdPct: -5 },
  rosary: { label: '念珠', speedLabel: '缓慢攻击速度', physMpPct: -10, physCdPct: 0, magMpPct: 10, magCdPct: 5 },
  totem: { label: '图腾', speedLabel: '快速攻击速度', physMpPct: 0, physCdPct: -5, magMpPct: -5, magCdPct: 0 },
  scythe: { label: '镰刀', speedLabel: '极快攻击速度', physMpPct: -5, physCdPct: -5, magMpPct: -5, magCdPct: -5 },
  axe: { label: '战斧', speedLabel: '极慢攻击速度', physMpPct: 15, physCdPct: 10, magMpPct: -15, magCdPct: 0 },
  dagger: { label: '匕首', speedLabel: '极快攻击速度', physMpPct: -10, physCdPct: -10, magMpPct: -5, magCdPct: -5 },
  twinswd: { label: '双剑', speedLabel: '普通攻击速度', physMpPct: 10, physCdPct: 5, magMpPct: -5, magCdPct: 0 },
  wand: { label: '手杖', speedLabel: '快速施放速度', physMpPct: -5, physCdPct: 0, magMpPct: 5, magCdPct: 0 },
}

const EQUIP_TYPE_META: Record<string, { wearSlot: number; slotLabel: string; defaultSub: string }> = {
  'hat avatar': { wearSlot: 0, slotLabel: '帽子装扮', defaultSub: '帽子装扮' },
  'hair avatar': { wearSlot: 1, slotLabel: '头部装扮', defaultSub: '头部装扮' },
  'face avatar': { wearSlot: 2, slotLabel: '脸部装扮', defaultSub: '脸部装扮' },
  'coat avatar': { wearSlot: 3, slotLabel: '上衣装扮', defaultSub: '上衣装扮' },
  'pants avatar': { wearSlot: 4, slotLabel: '下装装扮', defaultSub: '下装装扮' },
  'shoes avatar': { wearSlot: 5, slotLabel: '鞋装扮', defaultSub: '鞋装扮' },
  'breast avatar': { wearSlot: 6, slotLabel: '胸部装扮', defaultSub: '胸部装扮' },
  'waist avatar': { wearSlot: 7, slotLabel: '腰部装扮', defaultSub: '腰部装扮' },
  'skin avatar': { wearSlot: 8, slotLabel: '皮肤装扮', defaultSub: '皮肤装扮' },
  weapon: { wearSlot: 9, slotLabel: '武器', defaultSub: '武器' },
  'title name': { wearSlot: 10, slotLabel: '称号', defaultSub: '称号' },
  coat: { wearSlot: 11, slotLabel: '上衣', defaultSub: '防具' },
  shoulder: { wearSlot: 12, slotLabel: '头肩', defaultSub: '防具' },
  pants: { wearSlot: 13, slotLabel: '下装', defaultSub: '防具' },
  shoes: { wearSlot: 14, slotLabel: '鞋', defaultSub: '防具' },
  waist: { wearSlot: 15, slotLabel: '腰带', defaultSub: '防具' },
  amulet: { wearSlot: 16, slotLabel: '项链', defaultSub: '首饰' },
  wrist: { wearSlot: 17, slotLabel: '手镯', defaultSub: '首饰' },
  ring: { wearSlot: 18, slotLabel: '戒指', defaultSub: '首饰' },
}

const JOB_TAG_CN: Record<string, string> = {
  all: '所有职业',
  swordman: '鬼剑士',
  fighter: '格斗家',
  'at fighter': '格斗家(男)',
  gunner: '神枪手(男)',
  'at gunner': '神枪手(女)',
  mage: '魔法师',
  priest: '圣职者',
  thief: '暗夜使者',
}

const JOB_TAG_TO_ID: Record<string, number> = {
  swordman: 0,
  fighter: 1,
  gunner: 2,
  mage: 3,
  priest: 4,
  'at gunner': 5,
  thief: 6,
  'at fighter': 7,
}

function stripComment(s: string): string {
  const i = s.indexOf('//')
  return (i >= 0 ? s.slice(0, i) : s).trim()
}

function unq(s: string): string {
  return s.trim().replace(/^`|`$/g, '').replace(/^"|"$/g, '').replace(/%%/g, '%').trim()
}

function parseFirstSignedInt(s: string): number {
  const m = s.match(/([+-]?\d+)/)
  return m ? parseInt(m[1], 10) : 0
}

function parseSignedInts(s: string): number[] {
  const out: number[] = []
  const re = /[+-]?\d+/g
  let m: RegExpExecArray | null
  while ((m = re.exec(s)) !== null) out.push(parseInt(m[0], 10))
  return out
}

export function rarityColor(rarity: number, isAvatar = false): [number, number, number] {
  if (isAvatar) return rarity === 2 ? [0.702, 0.42, 1.0] : [1.0, 0.71, 0.0] // Rare purple vs Gold avatar
  switch (rarity) {
    case 1: return [0.408, 0.835, 0.929] // 高级 Uncommon Cyan (#68D5ED)
    case 2: return [0.702, 0.42, 1.0]    // 稀有 Rare Purple (#B36BFF)
    case 3: return [1.0, 0.25, 0.72]     // 神器 Unique Pink (#FF40B8)
    case 4: return [1.0, 0.71, 0.0]      // 史诗 Epic Gold (#FFB500, e.g. (旧) 地灵绝魂炮)
    case 5: return [1.0, 0.42, 0.24]     // 勇者 Chronicle Red-Orange
    default: return [1.0, 1.0, 1.0]      // 普通 Common White
  }
}

export const ITEM_BORDER_IMGS = {
  attachIcon: 'item/attachicon.img',
  iconMark: 'item/iconmark.img',
  itemLock: 'interface/itemlock/itemlock.img',
  fieldImage: 'item/fieldimage.img',
  fieldWeapon: 'item/field_weapon.img',
} as const

export interface DrawItemIconOptions {
  w?: number
  h?: number
  alpha?: number
  seal?: number
  isEquipped?: boolean
}

/**
 * Exact DNF.exe `sub_4B0410` + `sub_4B1310` item icon & PVF border renderer:
 * 1) Base `[icon]` (28x28)
 * 2) `[extra icon]` (`IconCloneCover.img` for clone avatars)
 * 3) Seal lock (`interface/itemlock/itemlock.img #0`) OR `[attach type]` border (`item/attachicon.img #0/#1/#2`)
 * 4) `[icon mark]` (`item/iconmark.img #<frame>`, e.g. #11 gold frame, #31 Q, #34 E, #5 recipe)
 */
export function drawPvfItemIcon(
  r: GL2SpriteRenderer,
  res: ResourceManager,
  icon: IconRef | null | undefined,
  detail: PvfItemDetail | null | undefined,
  x: number,
  y: number,
  opts?: DrawItemIconOptions,
): void {
  const w = opts?.w ?? 28
  const h = opts?.h ?? 28
  const alpha = opts?.alpha ?? 1
  const scaleX = w / 28
  const scaleY = h / 28

  const drawSheetFrame = (imgPath: string, frameIdx: number, useKey = false) => {
    const f = res.ensureImg(imgPath)?.frames[frameIdx]
    if (!f) return
    if (useKey) {
      r.drawSprite(
        f.gpu, f.sx, f.sy, f.w, f.h,
        Math.round(x + f.keyX * scaleX),
        Math.round(y + f.keyY * scaleY),
        Math.round(f.w * scaleX),
        Math.round(f.h * scaleY),
        false, 1, 1, 1, alpha,
      )
    } else {
      r.drawSprite(f.gpu, f.sx, f.sy, f.w, f.h, x, y, w, h, false, 1, 1, 1, alpha)
    }
  }

  const baseIcon = icon ?? detail?.icon
  if (baseIcon) {
    drawSheetFrame(baseIcon.img, baseIcon.frame, false)
  }

  if (!detail) return

  // 2. Clone avatar cover ([extra icon])
  if (detail.extraIcon) {
    const cloneFrame = detail.rarity === 3 ? 1 : detail.rarity === 2 ? 3 : 5
    drawSheetFrame(detail.extraIcon.img, detail.extraIcon.frame || cloneFrame, true)
  }

  // 3. Sealed lock or [attach type] border (AttachIcon.img #0 trade/sealing, #1 trade delete, #2 account)
  const isSealed = (opts?.seal ?? 0) > 0 && !opts?.isEquipped
  if (isSealed) {
    drawSheetFrame(ITEM_BORDER_IMGS.itemLock, 0, true)
  } else if (detail.attachType === 'account') {
    drawSheetFrame(ITEM_BORDER_IMGS.attachIcon, 2, false)
  } else if (detail.attachType === 'trade' || detail.attachType === 'sealing') {
    drawSheetFrame(ITEM_BORDER_IMGS.attachIcon, 0, false)
  } else if (detail.attachType === 'trade_delete') {
    drawSheetFrame(ITEM_BORDER_IMGS.attachIcon, 1, false)
  }

  // 4. PVF [icon mark] overlay (e.g. IconMark.img #11 gold border, #31 quest Q, #34 event E, #5 recipe)
  if (detail.iconMark) {
    drawSheetFrame(detail.iconMark.img, detail.iconMark.frame, true)
  }
}

export function gradeInfoFromSeed(seed: number): { label: string; r: number; g: number; b: number; scale: number } {
  if (seed >= 900) return { label: '最上级', r: 0.93, g: 0.80, b: 0.38, scale: 1.0 }
  if (seed >= 700) return { label: '上级', r: 0.85, g: 0.76, b: 0.52, scale: 0.97 }
  if (seed >= 400) return { label: '中级', r: 0.46, g: 0.82, b: 0.92, scale: 0.94 }
  if (seed >= 150) return { label: '下级', r: 0.72, g: 0.74, b: 0.76, scale: 0.90 }
  return { label: '最下级', r: 0.60, g: 0.62, b: 0.64, scale: 0.86 }
}

function parseStatBlockLines(blockText: string, includeActualHint = false): string[] {
  const lines: string[] = []
  for (const raw of blockText.split(/\r?\n/)) {
    const s = stripComment(raw)
    if (!s) continue
    const low = s.toLowerCase()
    const v = parseFirstSignedInt(s.slice(s.indexOf(']') + 1))
    if (!v) continue
    const sign = v >= 0 ? `+${v}` : `${v}`
    if (low.startsWith('[equipment physical attack]')) lines.push(`物理攻击力 ${sign}`)
    else if (low.startsWith('[equipment magical attack]')) lines.push(`魔法攻击力 ${sign}`)
    else if (low.startsWith('[equipment physical defense]')) lines.push(`物理防御力 ${sign}`)
    else if (low.startsWith('[equipment magical defense]')) lines.push(`魔法防御力 ${sign}`)
    else if (low.startsWith('[physical attack]')) lines.push(`力量 ${sign}`)
    else if (low.startsWith('[magical attack]')) lines.push(`智力 ${sign}`)
    else if (low.startsWith('[physical defense]')) lines.push(`体力 ${sign}`)
    else if (low.startsWith('[magical defense]')) lines.push(`精神 ${sign}`)
    else if (low.startsWith('[hp max]')) {
      lines.push(includeActualHint ? `HP 最大值 ${sign} (实际效果 +${Math.round(v * 2.1)})` : `HP 最大值 ${sign}`)
    } else if (low.startsWith('[mp max]')) {
      lines.push(includeActualHint ? `MP 最大值 ${sign} (实际效果 +${Math.round(v * 2.2)})` : `MP 最大值 ${sign}`)
    } else if (low.startsWith('[mp regen speed]')) {
      const pm = v * 3
      lines.push(includeActualHint ? `每分钟恢复${pm}MP (实际效果 +${Math.round(pm * 1.8)})` : `每分钟恢复${pm}MP`)
    } else if (low.startsWith('[hp regen speed]')) {
      lines.push(`每分钟恢复${v * 3}HP`)
    } else if (low.startsWith('[inventory limit]')) {
      const kg = +(v / 1000).toFixed(1)
      lines.push(`物品栏负重上限 +${kg}kg`)
    } else if (low.startsWith('[attack speed]')) {
      const pct = +(v / 10).toFixed(1)
      lines.push(`攻击速度 ${pct >= 0 ? '+' : ''}${pct}%`)
    } else if (low.startsWith('[move speed]')) {
      const pct = +(v / 10).toFixed(1)
      lines.push(`移动速度 ${pct >= 0 ? '+' : ''}${pct}%`)
    } else if (low.startsWith('[cast speed]')) {
      const pct = +(v / 10).toFixed(1)
      lines.push(`施放速度 ${pct >= 0 ? '+' : ''}${pct}%`)
    } else if (low.startsWith('[hit recovery]')) {
      lines.push(`硬直 ${sign}`)
    } else if (low.startsWith('[jump power]')) {
      lines.push(`跳跃力 ${sign}`)
    } else if (low.startsWith('[stuck]')) {
      const pct = +(-v / 10).toFixed(1)
      lines.push(`命中率 ${pct >= 0 ? '+' : ''}${pct}%`)
    } else if (low.startsWith('[fire resistance]')) lines.push(`火属性抗性 ${sign}`)
    else if (low.startsWith('[water resistance]')) lines.push(`冰属性抗性 ${sign}`)
    else if (low.startsWith('[light resistance]')) lines.push(`光属性抗性 ${sign}`)
    else if (low.startsWith('[dark resistance]')) lines.push(`暗属性抗性 ${sign}`)
    else if (low.startsWith('[all elemental resistance]')) lines.push(`所有属性抗性 ${sign}`)
  }
  return lines
}

export class PvfTooltipEngine {
  private itemPromises = new Map<number, Promise<PvfItemDetail | null>>()
  private itemReady = new Map<number, PvfItemDetail | null>()
  private skillPromises = new Map<string, Promise<PvfSkillDetail | null>>()
  private skillReady = new Map<string, PvfSkillDetail | null>()
  private partSetsPromise: Promise<Map<number, PvfPartSetDef>> | null = null
  private partSetsReady: Map<number, PvfPartSetDef> | null = null

  private borderImgsPreloaded = false

  constructor(private catalog: PvfCatalog) {}

  private ensureBorderImgsLoaded(): void {
    if (this.borderImgsPreloaded) return
    this.borderImgsPreloaded = true
    for (const p of Object.values(ITEM_BORDER_IMGS)) {
      void this.catalog.res.loadImg(p)
    }
  }

  peekItem(itemId: number): PvfItemDetail | null {
    if (itemId <= 0) return null
    if (this.itemReady.has(itemId)) return this.itemReady.get(itemId) ?? null
    void this.loadItem(itemId)
    return null
  }

  peekSkill(job: number, skillId: number): PvfSkillDetail | null {
    const key = `${job}:${skillId}`
    if (this.skillReady.has(key)) return this.skillReady.get(key) ?? null
    void this.loadSkill(job, skillId)
    return null
  }

  peekPartSet(idx: number): PvfPartSetDef | null {
    if (idx <= 0) return null
    if (this.partSetsReady) return this.partSetsReady.get(idx) ?? null
    void this.ensurePartSets()
    return null
  }

  async ensurePartSets(): Promise<Map<number, PvfPartSetDef>> {
    if (this.partSetsPromise) return this.partSetsPromise
    this.partSetsPromise = (async () => {
      const map = new Map<number, PvfPartSetDef>()
      const txt = await this.catalog.res.readPvfText('etc/equipmentpartset.etc', true)
      if (!txt) {
        this.partSetsReady = map
        return map
      }
      const blocks = txt.split(/\[equipment part set\]/i).slice(1)
      const parsedBlocks: Array<{
        idx: number
        equPath: string
        pieces: Array<{ name: string; equipType: string; wearSlot: number }>
      }> = []

      for (const blk of blocks) {
        const endI = blk.toLowerCase().indexOf('[/equipment part set]')
        const body = endI >= 0 ? blk.slice(0, endI) : blk
        const lines = body.split(/\r?\n/).map(stripComment).filter(Boolean)
        if (lines.length < 2) continue
        const idx = parseInt(lines[0], 10)
        if (Number.isNaN(idx)) continue
        const relEqu = unq(lines[1]).toLowerCase().replace(/\\/g, '/')
        const equPath = relEqu.startsWith('equipment/') ? relEqu : `equipment/${relEqu}`
        const pieces: Array<{ name: string; equipType: string; wearSlot: number }> = []
        for (let i = 2; i < lines.length; i++) {
          const m = lines[i].match(/^(.+?)\s+`?\[([^\]]+)\]`?\s+\d+/)
          if (m) {
            const et = m[2].toLowerCase().trim()
            pieces.push({
              name: unq(m[1]),
              equipType: et,
              wearSlot: EQUIP_TYPE_META[et]?.wearSlot ?? -1,
            })
          }
        }
        parsedBlocks.push({ idx, equPath, pieces })
      }

      const equTexts = await this.catalog.res.readPvfTexts(
        Array.from(new Set(parsedBlocks.map((b) => b.equPath))),
        true,
      )

      for (const pb of parsedBlocks) {
        const etxt = equTexts.get(pb.equPath) || ''
        let setName = pb.idx === 2 ? '高级装扮  套装' : pb.idx === 3 ? '稀有装扮  套装' : pb.idx === 1 ? '低级装扮  套装' : `套装 #${pb.idx}`
        const snm = etxt.match(/\[set name\]\s*([^\r\n]+)/i)
        if (snm) {
          const candidate = unq(stripComment(snm[1]))
          if (candidate && !/[\ufffd\uac00-\ud7af]/.test(candidate)) setName = candidate
        }
        const bonuses: PvfPieceBonusBlock[] = []
        const re = /\[piece set ability\]\s*(\d+)([\s\S]*?)\[\/piece set ability\]/gi
        let m: RegExpExecArray | null
        while ((m = re.exec(etxt)) !== null) {
          bonuses.push({
            pieces: parseInt(m[1], 10),
            lines: parseStatBlockLines(m[2], true),
          })
        }
        map.set(pb.idx, { index: pb.idx, setName, pieces: pb.pieces, bonuses })
      }

      this.partSetsReady = map
      return map
    })()
    return this.partSetsPromise
  }

  loadItem(itemId: number): Promise<PvfItemDetail | null> {
    if (itemId <= 0) return Promise.resolve(null)
    const hit = this.itemPromises.get(itemId)
    if (hit) return hit
    const p = this.parseItemInternal(itemId).then((res) => {
      this.itemReady.set(itemId, res)
      return res
    })
    this.itemPromises.set(itemId, p)
    return p
  }

  private async parseItemInternal(itemId: number): Promise<PvfItemDetail | null> {
    this.ensureBorderImgsLoaded()
    const [eqIdx, stkIdx] = await Promise.all([
      this.catalog.ensureEquipIndex(),
      this.catalog.ensureStackIndex(),
      this.ensurePartSets(),
    ])
    const eqPath = eqIdx.get(itemId)
    const stkPath = eqPath ? undefined : stkIdx.get(itemId)
    const path = eqPath ?? stkPath
    if (!path) return null

    const txt = await this.catalog.res.readPvfText(path, true)
    if (!txt) return null

    let name = `#${itemId}`
    let name2 = ''
    let rarity = 0
    let weightGrams = 0
    let price = 0
    let value = 0
    let minLevel = 1
    let equipType = ''
    let stackType = ''
    let itemGroup = ''
    let attachType: PvfItemDetail['attachType'] = 'free'
    let maxDurability = 0
    let coolTimeMs = 0
    let stackLimit = 0
    let partSetIndex = 0
    let setName = ''
    let icon: IconRef | null = null
    let iconMark: IconRef | null = null
    let extraIcon: IconRef | null = null
    let fieldIcon: IconRef | null = null
    const usableJobs: string[] = []
    const setItemIds: number[] = []
    const skillLevelUps: Array<{ jobTag: string; skillId: number; lv: number }> = []
    const avatarSelectSkills: Array<{ jobTag: string; skillId: number; lv: number }> = []

    // Multi-line section extraction
    const extractTagText = (tag: string): string => {
      const esc = tag.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
      const closed = txt.match(new RegExp(`\\[${esc}\\]\\s*([\\s\\S]*?)\\[\\/${esc}\\]`, 'i'))
      if (closed) return closed[1].split(/\r?\n/).map((l) => unq(stripComment(l))).filter(Boolean).join('\n')
      const lines = txt.split(/\r?\n/)
      for (let i = 0; i < lines.length; i++) {
        const s = stripComment(lines[i])
        if (s.toLowerCase().startsWith(`[${tag.toLowerCase()}]`)) {
          const inline = unq(s.slice(tag.length + 2))
          if (inline) return inline
          const collected: string[] = []
          for (let j = i + 1; j < lines.length; j++) {
            const sj = stripComment(lines[j])
            if (!sj) continue
            if (sj.startsWith('[')) break
            collected.push(unq(sj))
          }
          return collected.join('\n')
        }
      }
      return ''
    }

    const basicExplain = extractTagText('basic explain')
    const explain = extractTagText('explain')
    const flavorText = extractTagText('flavor text')

    let sec = ''
    for (const raw of txt.split(/\r?\n/)) {
      const s = stripComment(raw)
      if (!s) continue
      const low = s.toLowerCase()

      if (low.startsWith('[/')) {
        sec = ''
        continue
      }
      if (low === '[usable job]' || low === '[set item]' || low === '[skill levelup]' || low === '[avatar select ability]') {
        sec = low
        continue
      }

      if (sec === '[usable job]') {
        const m = s.match(/\[([^\]]+)\]/)
        if (m) usableJobs.push(m[1].toLowerCase().trim())
        continue
      }
      if (sec === '[set item]') {
        for (const id of parseSignedInts(s)) if (id > 0) setItemIds.push(id)
        continue
      }
      if (sec === '[skill levelup]') {
        const m = s.match(/`?\[([^\]]+)\]`?\s+(\d+)\s+([+-]?\d+)/)
        if (m) skillLevelUps.push({ jobTag: m[1].toLowerCase(), skillId: parseInt(m[2], 10), lv: parseInt(m[3], 10) })
        continue
      }
      if (sec === '[avatar select ability]') {
        const m = s.match(/`?\[SKILL_LEVEL\]`?\s+`?\[([^\]]+)\]`?\s+(\d+)\s+([+-]?\d+)/i)
        if (m) avatarSelectSkills.push({ jobTag: m[1].toLowerCase(), skillId: parseInt(m[2], 10), lv: parseInt(m[3], 10) })
        continue
      }

      if (low.startsWith('[name]')) name = unq(s.slice(6))
      else if (low.startsWith('[name2]')) name2 = unq(s.slice(7))
      else if (low.startsWith('[rarity]')) rarity = parseFirstSignedInt(s.slice(8))
      else if (low.startsWith('[weight]')) weightGrams = Math.max(0, parseFirstSignedInt(s.slice(8)))
      else if (low.startsWith('[price]')) price = Math.max(0, parseFirstSignedInt(s.slice(7)))
      else if (low.startsWith('[value]')) value = Math.max(0, parseFirstSignedInt(s.slice(7)))
      else if (low.startsWith('[minimum level]')) minLevel = Math.max(1, parseFirstSignedInt(s.slice(15)))
      else if (low.startsWith('[durability]')) maxDurability = Math.max(0, parseFirstSignedInt(s.slice(12)))
      else if (low.startsWith('[cool time]')) coolTimeMs = Math.max(0, parseFirstSignedInt(s.slice(11)))
      else if (low.startsWith('[stack limit]')) stackLimit = Math.max(0, parseFirstSignedInt(s.slice(13)))
      else if (low.startsWith('[part set index]')) partSetIndex = Math.max(0, parseFirstSignedInt(s.slice(16)))
      else if (low.startsWith('[set name]')) setName = unq(s.slice(10))
      else if (low.startsWith('[item group name]')) itemGroup = unq(s.slice(17)).toLowerCase()
      else if (low.startsWith('[attach type]')) {
        if (low.includes('trade delete') || low.includes('tradedelete')) attachType = 'trade_delete'
        else if (low.includes('trade') || low.includes('impossible')) attachType = 'trade'
        else if (low.includes('sealing')) attachType = 'sealing'
        else if (low.includes('account')) attachType = 'account'
        else attachType = 'free'
      } else if (low.startsWith('[equipment type]')) {
        const m = s.slice(16).match(/`?\[([^\]]+)\]`?/)
        if (m) equipType = m[1].toLowerCase().trim()
      } else if (low.startsWith('[stackable type]')) {
        const m = s.slice(16).match(/`?\[([^\]]+)\]`?/)
        if (m) stackType = m[1].toLowerCase().trim()
      } else if (low.startsWith('[icon mark]')) {
        const im = s.match(/\[icon mark\]\s*`([^`]+)`\s*(\d+)/i)
        if (im) {
          const img = normalizeImgPath(im[1])
          void this.catalog.res.loadImg(img)
          iconMark = { img, frame: parseInt(im[2], 10), name: '' }
        }
      } else if (low.startsWith('[extra icon]')) {
        const ei = s.match(/\[extra icon\]\s*`([^`]+)`\s*(\d+)/i)
        if (ei) {
          const img = normalizeImgPath(ei[1])
          void this.catalog.res.loadImg(img)
          extraIcon = { img, frame: parseInt(ei[2], 10), name: '' }
        }
      } else if (low.startsWith('[field image]')) {
        const fi = s.match(/\[field image\]\s*`([^`]+)`\s*(\d+)/i)
        if (fi) {
          const img = normalizeImgPath(fi[1])
          void this.catalog.res.loadImg(img)
          fieldIcon = { img, frame: parseInt(fi[2], 10), name: '' }
        }
      } else if (low.startsWith('[icon]')) {
        const ic = s.match(/\[icon\]\s*`([^`]+)`\s*(\d+)/i)
        if (ic) {
          const img = normalizeImgPath(ic[1])
          void this.catalog.res.loadImg(img)
          icon = { img, frame: parseInt(ic[2], 10), name }
        }
      }
    }

    // Determine usable job label
    let usableJobLabel = ''
    if (usableJobs.length > 0 && !usableJobs.includes('all')) {
      if (usableJobs.includes('gunner') && usableJobs.includes('at gunner') && usableJobs.length === 2) {
        usableJobLabel = '神枪手可以使用'
      } else if (usableJobs.includes('fighter') && usableJobs.includes('at fighter') && usableJobs.length === 2) {
        usableJobLabel = '格斗家可以使用'
      } else {
        usableJobLabel = usableJobs.map((j) => JOB_TAG_CN[j] || j).join('、') + ' 可以使用'
      }
    }

    if (stkPath) {
      // Stackable (.stk)
      let subLabel = '材料'
      let usableConsumable = false
      let bagSlotRange: [number, number] = [73, 104]
      if (stackType === 'waste' || stackType === 'booster' || stackType === 'cera booster') {
        subLabel = '消耗品'
        usableConsumable = true
        bagSlotRange = [41, 72]
      } else if (stackType === 'throw') {
        subLabel = '投掷物'
        usableConsumable = true
        bagSlotRange = [41, 72]
      } else if (stackType.includes('quest')) {
        subLabel = '任务材料'
        bagSlotRange = [137, 168]
      } else if (stackType.includes('expert') || stackType.includes('recipe')) {
        subLabel = '副职材料'
        bagSlotRange = [105, 136]
      } else if (stackType.includes('package') || stackType.includes('cera') || stackType === 'etc') {
        subLabel = stackType.includes('package') ? '礼包' : '消耗品'
        bagSlotRange = [41, 72]
      }
      if (!stackLimit && (subLabel === '消耗品' || subLabel === '材料' || subLabel === '副职材料')) {
        stackLimit = path.includes('cash/') ? 1000 : 1000
      }

      return {
        itemId,
        kind: 'stackable',
        name,
        name2,
        icon,
        iconMark,
        extraIcon,
        fieldIcon,
        rarity,
        wearSlot: -1,
        bagSlotRange,
        weightGrams,
        price,
        value,
        minLevel,
        usableJobLabel,
        attachType,
        subTypeLabel: subLabel,
        slotCategoryLabel: '',
        armorClass: null,
        weaponKey: '',
        weaponInfo: null,
        maxDurability: 0,
        coolTimeMs,
        stackLimit,
        usableConsumable,
        statLines: [],
        rawEquipPhysAtk: 0,
        rawEquipMagAtk: 0,
        rawEquipPhysDef: 0,
        rawEquipMagDef: 0,
        rawStr: 0,
        rawInt: 0,
        rawVit: 0,
        rawSpr: 0,
        skillBonusLines: [],
        avatarOptionDefault: '',
        basicExplain,
        explain,
        flavorText,
        setName: '',
        setPieces: [],
        setBonuses: [],
        partSetIndex: 0,
      }
    }

    // Equipment or Avatar (.equ)
    const meta = EQUIP_TYPE_META[equipType] ?? { wearSlot: 9, slotLabel: '装备', defaultSub: '装备' }
    const isAvatar = meta.wearSlot >= 0 && meta.wearSlot <= 8

    let armorClass: PvfItemDetail['armorClass'] = null
    let subTypeLabel = meta.defaultSub
    let weaponKey = ''
    let weaponInfo: WeaponArchetypeInfo | null = null

    if (meta.wearSlot === 9) {
      const wKey = Object.keys(WEAPON_ARCHETYPES).find((k) => itemGroup.includes(k) || path.includes(`/${k}/`))
      if (wKey) {
        weaponKey = wKey
        weaponInfo = WEAPON_ARCHETYPES[wKey]
        subTypeLabel = weaponInfo.label
      }
    } else if (meta.wearSlot >= 11 && meta.wearSlot <= 15) {
      if (itemGroup.startsWith('ha ') || path.includes('/heavy/')) { armorClass = 'heavy'; subTypeLabel = '重甲' }
      else if (itemGroup.startsWith('la ') || path.includes('/light/')) { armorClass = 'light'; subTypeLabel = '轻甲' }
      else if (itemGroup.startsWith('pl ') || path.includes('/plate/')) { armorClass = 'plate'; subTypeLabel = '板甲' }
      else if (itemGroup.startsWith('lt ') || path.includes('/leather/')) { armorClass = 'leather'; subTypeLabel = '皮甲' }
      else if (itemGroup.startsWith('cl ') || path.includes('/cloth/')) { armorClass = 'cloth'; subTypeLabel = '布甲' }
    } else if (meta.wearSlot >= 16 && meta.wearSlot <= 18) {
      subTypeLabel = ''
    }

    // Strip [set ability] / [piece set ability] before parsing item's own stats
    const bodyWithoutSet = txt
      .replace(/\[set ability\][\s\S]*?\[\/set ability\]/gi, '')
      .replace(/\[piece set ability\][\s\S]*?\[\/piece set ability\]/gi, '')

    const rawLines = parseStatBlockLines(bodyWithoutSet, false)
    const statLines: PvfStatLine[] = rawLines.map((label) => ({
      label,
      color: label.includes('抗性') || label.includes('命中') || label.includes('速度') ? 'cyan' : 'white',
    }))

    let rawEquipPhysAtk = 0
    let rawEquipMagAtk = 0
    let rawEquipPhysDef = 0
    let rawEquipMagDef = 0
    let rawStr = 0
    let rawInt = 0
    let rawVit = 0
    let rawSpr = 0
    for (const raw of bodyWithoutSet.split(/\r?\n/)) {
      const s = stripComment(raw)
      const low = s.toLowerCase()
      if (low.startsWith('[equipment physical attack]')) rawEquipPhysAtk = parseFirstSignedInt(s.slice(27))
      else if (low.startsWith('[equipment magical attack]')) rawEquipMagAtk = parseFirstSignedInt(s.slice(26))
      else if (low.startsWith('[equipment physical defense]')) rawEquipPhysDef = parseFirstSignedInt(s.slice(28))
      else if (low.startsWith('[equipment magical defense]')) rawEquipMagDef = parseFirstSignedInt(s.slice(27))
      else if (low.startsWith('[physical attack]')) rawStr = parseFirstSignedInt(s.slice(17))
      else if (low.startsWith('[magical attack]')) rawInt = parseFirstSignedInt(s.slice(16))
      else if (low.startsWith('[physical defense]')) rawVit = parseFirstSignedInt(s.slice(18))
      else if (low.startsWith('[magical defense]')) rawSpr = parseFirstSignedInt(s.slice(17))
    }

    // Resolve skill bonus names
    const skillBonusLines: string[] = []
    for (const sb of skillLevelUps.slice(0, 4)) {
      const jid = JOB_TAG_TO_ID[sb.jobTag] ?? 2
      const skMap = await this.catalog.ensureSkillIndex(jid)
      const skPath = skMap.get(sb.skillId)
      let skName = `技能#${sb.skillId}`
      if (skPath) {
        const stxt = await this.catalog.res.readPvfText(skPath, true)
        const nm = stxt?.match(/\[name\]\s*([^\r\n]+)/i)
        if (nm) skName = unq(stripComment(nm[1]))
      }
      skillBonusLines.push(`[${JOB_TAG_CN[sb.jobTag] || ''}] [${skName}] 技能Lv +${sb.lv}`)
    }

    let avatarOptionDefault = ''
    if (isAvatar && avatarSelectSkills.length > 0) {
      const pick = avatarSelectSkills[0]
      const jid = JOB_TAG_TO_ID[pick.jobTag] ?? 2
      const skMap = await this.catalog.ensureSkillIndex(jid)
      const skPath = skMap.get(pick.skillId)
      if (skPath) {
        const stxt = await this.catalog.res.readPvfText(skPath, true)
        const nm = stxt?.match(/\[name\]\s*([^\r\n]+)/i)
        if (nm) avatarOptionDefault = `玩家[${unq(stripComment(nm[1]))}]技能Lv +${pick.lv}`
      }
    }

    // Resolve equipment set pieces & bonuses ([set item] / [set ability] / [piece set ability])
    const setPieces: PvfSetPieceInfo[] = []
    if (setItemIds.length > 0) {
      const piecePaths = setItemIds.map((id) => eqIdx.get(id)).filter(Boolean) as string[]
      const pieceTexts = await this.catalog.res.readPvfTexts(piecePaths, true)
      for (const pid of setItemIds) {
        const pp = eqIdx.get(pid)
        const pt = pp ? pieceTexts.get(pp) : undefined
        let pname = `#${pid}`
        let pSlot = -1
        if (pt) {
          const nm = pt.match(/\[name\]\s*([^\r\n]+)/i)
          if (nm) pname = unq(stripComment(nm[1]))
          const etm = pt.match(/\[equipment type\]\s*`?\[([^\]]+)\]`?/i)
          if (etm) pSlot = EQUIP_TYPE_META[etm[1].toLowerCase().trim()]?.wearSlot ?? -1
        }
        setPieces.push({ itemId: pid, name: pname, wearSlot: pSlot })
      }
    }

    const setBonuses: PvfPieceBonusBlock[] = []
    const fullSetMatch = txt.match(/\[set ability\]([\s\S]*?)\[\/set ability\]/i)
    if (fullSetMatch) {
      const lines = parseStatBlockLines(fullSetMatch[1], false)
      if (lines.length > 0) setBonuses.push({ pieces: 0, lines })
    }
    const pieceRe = /\[piece set ability\]\s*(\d+)([\s\S]*?)\[\/piece set ability\]/gi
    let pm: RegExpExecArray | null
    while ((pm = pieceRe.exec(txt)) !== null) {
      const lines = parseStatBlockLines(pm[2], false)
      if (lines.length > 0) setBonuses.push({ pieces: parseInt(pm[1], 10), lines })
    }

    return {
      itemId,
      kind: isAvatar ? 'avatar' : 'equip',
      name,
      name2,
      icon,
      iconMark,
      extraIcon,
      fieldIcon,
      rarity,
      wearSlot: meta.wearSlot,
      bagSlotRange: isAvatar ? [0, 104] : [9, 40],
      weightGrams,
      price,
      value,
      minLevel,
      usableJobLabel,
      attachType,
      subTypeLabel,
      slotCategoryLabel: isAvatar ? '' : meta.slotLabel,
      armorClass,
      weaponKey,
      weaponInfo,
      maxDurability,
      coolTimeMs,
      stackLimit: 1,
      usableConsumable: false,
      statLines,
      rawEquipPhysAtk,
      rawEquipMagAtk,
      rawEquipPhysDef,
      rawEquipMagDef,
      rawStr,
      rawInt,
      rawVit,
      rawSpr,
      skillBonusLines,
      avatarOptionDefault,
      basicExplain,
      explain,
      flavorText,
      setName,
      setPieces,
      setBonuses,
      partSetIndex,
    }
  }

  private allJobSkillsPromises = new Map<number, Promise<PvfSkillDetail[]>>()

  loadAllJobSkills(job: number): Promise<PvfSkillDetail[]> {
    const hit = this.allJobSkillsPromises.get(job)
    if (hit) return hit
    const p = (async (): Promise<PvfSkillDetail[]> => {
      const skMap = await this.catalog.ensureSkillIndex(job)
      const entries = Array.from(skMap.entries()).filter(([sid]) => sid > 0 && sid < 255)
      await this.catalog.res.readPvfTexts(entries.map(([, path]) => path), true)
      const loaded = await Promise.all(entries.map(([sid]) => this.loadSkill(job, sid)))
      return loaded
        .filter((x): x is PvfSkillDetail => x !== null && !x.name.startsWith('[') && !x.name.startsWith('<'))
        .sort((a, b) => a.requiredLevel - b.requiredLevel || a.skillId - b.skillId)
    })()
    this.allJobSkillsPromises.set(job, p)
    return p
  }

  loadSkill(job: number, skillId: number): Promise<PvfSkillDetail | null> {
    const key = `${job}:${skillId}`
    const hit = this.skillPromises.get(key)
    if (hit) return hit
    const p = this.parseSkillInternal(job, skillId).then((res) => {
      this.skillReady.set(key, res)
      return res
    })
    this.skillPromises.set(key, p)
    return p
  }

  private async parseSkillInternal(job: number, skillId: number): Promise<PvfSkillDetail | null> {
    const skMap = await this.catalog.ensureSkillIndex(job)
    const sp = skMap.get(skillId)
    if (!sp) return null
    const txt = await this.catalog.res.readPvfText(sp, true)
    if (!txt) return null

    let name = `技能 #${skillId}`
    let name2 = ''
    let icon: IconRef | null = null
    let skillClass = skillId >= 169 ? 4 : 0
    let isActive = true
    let isFeatureSkill = false
    let weaponEffectType: PvfSkillDetail['weaponEffectType'] = 'physical'
    let maxLevel = 20
    let growTypeMaxLevels: number[] = []
    let fitnessGrowTypes: number[] = []
    let requiredLevel = 1
    let levelStep = 2
    let spCost = 20
    const preRequired: Array<{ skillId: number; level: number }> = []
    let consumeCubeCount = 0
    let mpValues: number[] = []
    let cdValuesMs: number[] = []
    let castValuesMs: number[] = []
    let commandKeyExplain = ''
    let rawCommand = ''
    let cmdCdDiscountPct = 0
    let cmdMpDiscountPct = 0

    const readTagBlockNums = (tag: string): number[] => {
      const esc = tag.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
      const closed = txt.match(new RegExp(`\\[${esc}\\]([\\s\\S]*?)\\[\\/${esc}\\]`, 'i'))
      if (closed) return parseSignedInts(closed[1].split(/\r?\n/).map(stripComment).join(' '))
      const inline = txt.match(new RegExp(`\\[${esc}\\]\\s*([^\\r\\n]+)`, 'i'))
      return inline ? parseSignedInts(stripComment(inline[1])) : []
    }

    mpValues = readTagBlockNums('consume MP')
    cdValuesMs = readTagBlockNums('cool time')
    castValuesMs = readTagBlockNums('casting time')
    const costNums = readTagBlockNums('purchase cost')
    const spCostNums = readTagBlockNums('special purchase cost')
    if (costNums.length > 0) spCost = Math.max(0, costNums[0])
    else if (spCostNums.length > 0) spCost = Math.max(0, spCostNums[0])
    fitnessGrowTypes = readTagBlockNums('skill fitness growtype').filter((x) => x > 0)
    const preNums = readTagBlockNums('pre required skill')
    for (let i = 0; i + 1 < preNums.length; i += 2) {
      if (preNums[i] > 0 && preNums[i + 1] > 0) {
        preRequired.push({ skillId: preNums[i], level: preNums[i + 1] })
      }
    }
    const cubeBlock = txt.match(/\[consume item\]([\s\S]*?)\[\/consume item\]/i)
    if (cubeBlock) {
      const cNums = parseSignedInts(cubeBlock[1].split(/\r?\n/).map(stripComment).join(' '))
      for (let i = 0; i + 1 < cNums.length; i += 2) {
        if (cNums[i] === 3037) consumeCubeCount = Math.max(0, cNums[i + 1])
      }
    }
    const icMatch = txt.match(/\[icon\][\s\r\n]*`([^`]+)`\s*(\d+)/i)
    if (icMatch) {
      const img = normalizeImgPath(icMatch[1])
      void this.catalog.res.loadImg(img)
      icon = { img, frame: parseInt(icMatch[2], 10), name }
    }

    const cmdBlock = txt.match(/\[command\]([\s\S]*?)\[\/command\]/i)
    if (cmdBlock) rawCommand = cmdBlock[1].split(/\r?\n/).map(stripComment).join(' ')

    for (const raw of txt.split(/\r?\n/)) {
      const s = stripComment(raw)
      if (!s) continue
      const low = s.toLowerCase()
      if (low.startsWith('[name]')) name = unq(s.slice(6))
      else if (low.startsWith('[name2]')) name2 = unq(s.slice(7))
      else if (low.startsWith('[skill class]')) skillClass = Math.max(0, Math.min(4, parseFirstSignedInt(s.slice(13))))
      else if (low.startsWith('[type]')) isActive = !low.includes('passive')
      else if (low.startsWith('[feature skill type]')) isFeatureSkill = parseFirstSignedInt(s.slice(20)) > 0
      else if (low.startsWith('[maximum level]')) maxLevel = Math.max(1, parseFirstSignedInt(s.slice(15)))
      else if (low.startsWith('[growtype maximum level]')) growTypeMaxLevels = parseSignedInts(s.slice(24))
      else if (low.startsWith('[required level]')) requiredLevel = Math.max(1, parseFirstSignedInt(s.slice(16)))
      else if (low.startsWith('[required level range]')) levelStep = Math.max(1, parseFirstSignedInt(s.slice(22)))
      else if (low.startsWith('[weapon effect type]')) {
        if (low.includes('magical')) weaponEffectType = 'magical'
        else if (low.includes('physical')) weaponEffectType = 'physical'
        else weaponEffectType = 'none'
      } else if (low.startsWith('[command key explain]')) {
        commandKeyExplain = unq(s.slice(21))
      } else if (low.startsWith('[skill command advantage]')) {
        const nums = parseSignedInts(s.slice(25))
        if (nums.length >= 2) {
          cmdCdDiscountPct = +(nums[0] / 10).toFixed(1)
          cmdMpDiscountPct = +(nums[1] / 10).toFixed(1)
        }
      }
    }

    const grabMultiText = (tag: string): string => {
      const lines = txt.split(/\r?\n/)
      for (let i = 0; i < lines.length; i++) {
        const s = stripComment(lines[i])
        if (s.toLowerCase().startsWith(`[${tag}]`)) {
          const rest = unq(s.slice(tag.length + 2))
          if (rest) return rest
          const next: string[] = []
          for (let j = i + 1; j < lines.length; j++) {
            const sj = stripComment(lines[j])
            if (!sj) continue
            if (sj.startsWith('[')) break
            next.push(unq(sj))
          }
          return next.join('\n')
        }
      }
      return ''
    }

    const basicExplain = grabMultiText('basic explain')
    const explain = grabMultiText('explain')

    let commandText = commandKeyExplain.replace(/^操作指令\s*[:：]\s*/, '').trim()
    if (!commandText && rawCommand) {
      const tokens = rawCommand
        .split(/[,]+/)
        .map((t) => t.trim().toUpperCase())
        .filter(Boolean)
      const mapped = tokens.map((t) => {
        if (t.includes('UP')) return '↑'
        if (t.includes('DOWN')) return '↓'
        if (t.includes('RIGHT') || t.includes('FORWARD')) return '→'
        if (t.includes('LEFT') || t.includes('BACK')) return '←'
        if (t.includes('SKILL2') || t.includes('SPACE')) return 'Space'
        if (t.includes('SKILL')) return 'Z'
        if (t.includes('ATTACK')) return 'X'
        if (t.includes('JUMP')) return 'C'
        return ''
      }).filter(Boolean)
      if (mapped.length >= 2) {
        commandText = mapped.slice(0, -1).join('') + '+' + mapped[mapped.length - 1]
      } else if (mapped.length === 1) {
        commandText = mapped[0]
      }
    }

    if (icon) icon.name = name

    return {
      job,
      skillId,
      name,
      name2,
      icon,
      skillClass,
      isActive,
      isFeatureSkill,
      weaponEffectType,
      maxLevel,
      growTypeMaxLevels,
      fitnessGrowTypes,
      requiredLevel,
      levelStep,
      spCost,
      preRequired,
      consumeCubeCount,
      mpValues,
      cdValuesMs,
      castValuesMs,
      commandText,
      cmdCdDiscountPct,
      cmdMpDiscountPct,
      basicExplain,
      explain,
    }
  }
}

// ============================================================================
// Authentic A12 Tooltip Renderers
// ============================================================================

/** Draw rounded dark-indigo pill tooltip with beige/gold border (HP/MP orbs, micro-menu buttons). */
export function renderPillTooltip(
  r: GL2SpriteRenderer,
  text: WebGLTextAtlas,
  anchorX: number,
  anchorY: number,
  label: string,
): void {
  const tw = text.measureWidth(label, 12, false)
  const w = Math.max(54, tw + 16)
  const h = 23
  const x = Math.max(2, Math.min(638 - w, Math.round(anchorX - w * 0.5)))
  const y = Math.max(2, Math.round(anchorY - h - 4))

  // Beveled dark-indigo body + warm gold/beige 1px rounded outline (matching media_1798290184161_86de3d19.png)
  r.drawRect(x + 1, y + 1, w - 2, h - 2, 0.13, 0.12, 0.30, 0.90)
  r.drawRect(x + 2, y, w - 4, 1, 0.78, 0.70, 0.55, 0.96)
  r.drawRect(x + 2, y + h - 1, w - 4, 1, 0.78, 0.70, 0.55, 0.96)
  r.drawRect(x, y + 2, 1, h - 4, 0.78, 0.70, 0.55, 0.96)
  r.drawRect(x + w - 1, y + 2, 1, h - 4, 0.78, 0.70, 0.55, 0.96)
  // 4 corner bevel pixels
  r.drawRect(x + 1, y + 1, 1, 1, 0.78, 0.70, 0.55, 0.90)
  r.drawRect(x + w - 2, y + 1, 1, 1, 0.78, 0.70, 0.55, 0.90)
  r.drawRect(x + 1, y + h - 2, 1, 1, 0.78, 0.70, 0.55, 0.90)
  r.drawRect(x + w - 2, y + h - 2, 1, 1, 0.78, 0.70, 0.55, 0.90)

  text.drawText(label, x + Math.round(w * 0.5), y + 5, {
    align: 'center',
    size: 12,
    r: 0.98,
    g: 0.98,
    b: 0.98,
  })
}

function interpSkillSeries(vals: number[], level: number, maxLevel: number): number {
  if (!vals.length) return 0
  if (vals.length === 1) return vals[0]
  if (vals.length === 2 && maxLevel > 2) {
    return vals[0] + ((vals[1] - vals[0]) * Math.max(0, level - 1)) / Math.max(1, maxLevel - 1)
  }
  const idx = Math.max(0, Math.min(vals.length - 1, level - 1))
  return vals[idx]
}

/** Draw authentic A12 Skill Tooltip (`media_1798290230902_33458f85.jpg`). */
export function renderSkillTooltip(
  r: GL2SpriteRenderer,
  text: WebGLTextAtlas,
  sk: PvfSkillDetail,
  level: number,
  anchorX: number,
  anchorY: number,
  detailedMode: boolean,
  equippedWeapon: WeaponArchetypeInfo | null,
): void {
  const padX = 10
  const boxW = 278

  let mp = interpSkillSeries(sk.mpValues, level, sk.maxLevel)
  let cdMs = interpSkillSeries(sk.cdValuesMs, level, sk.maxLevel)
  const castMs = interpSkillSeries(sk.castValuesMs, level, sk.maxLevel)

  if (equippedWeapon) {
    if (sk.weaponEffectType === 'physical') {
      mp *= 1 + equippedWeapon.physMpPct / 100
      cdMs *= 1 + equippedWeapon.physCdPct / 100
    } else if (sk.weaponEffectType === 'magical') {
      mp *= 1 + equippedWeapon.magMpPct / 100
      cdMs *= 1 + equippedWeapon.magCdPct / 100
    }
  }
  const mpInt = Math.round(mp)
  const cdSec = +(cdMs / 1000).toFixed(1)

  const descRaw = (detailedMode && sk.explain ? sk.explain : sk.basicExplain || sk.explain).trim()
  const descLines = descRaw ? text.wrapLines(descRaw, boxW - padX * 2, 12, false) : []

  // Calculate dynamic panel height
  let curH = 10 + 16 // Title
  if (sk.name2) curH += 15
  curH += 10
  if (sk.isActive) {
    curH += 16 // Cast time + MP/CD
    if (sk.commandText) curH += 16
    if (sk.cmdMpDiscountPct || sk.cmdCdDiscountPct) curH += 16
    curH += 8
  } else {
    curH += 18
  }
  if (descLines.length > 0) {
    curH += descLines.length * 15 + 10
  }
  curH += 46 + 8 // 3 footer hint lines

  const x = Math.max(6, Math.min(634 - boxW, Math.round(anchorX - boxW * 0.5)))
  const y = Math.max(6, Math.min(474 - curH, Math.round(anchorY - curH - 6)))

  r.drawRect(x, y, boxW, curH, 0.05, 0.07, 0.11, 0.84)
  r.drawOutline(x, y, boxW, curH, 0.24, 0.28, 0.36, 0.88, 1)

  let cy = y + 9
  text.drawText(`${sk.name} Lv ${level}[地下城]`, x + padX, cy, { r: 0.98, g: 0.98, b: 0.96, bold: true })
  cy += 16
  if (sk.name2) {
    text.drawText(sk.name2, x + padX, cy, { r: 0.78, g: 0.78, b: 0.78 })
    cy += 15
  }
  cy += 8

  if (sk.isActive) {
    if (mpInt > 0) {
      text.drawText(`MP ${mpInt}`, x + boxW - padX, cy - 12, { align: 'right', r: 0.96, g: 0.30, b: 0.25 })
    }
    const castLabel = castMs <= 0 ? '瞬发' : `${+(castMs / 1000).toFixed(1)}秒`
    text.drawText(`施放时间 : ${castLabel}`, x + padX, cy, { r: 0.96, g: 0.96, b: 0.96 })
    if (cdSec > 0) {
      text.drawText(`冷却时间 : ${cdSec}秒`, x + boxW - padX, cy, { align: 'right', r: 0.96, g: 0.30, b: 0.25 })
    }
    cy += 16

    if (sk.commandText) {
      text.drawText(`操作指令 : ${sk.commandText}`, x + padX, cy, { r: 0.96, g: 0.96, b: 0.96 })
      cy += 16
    }
    if (sk.cmdMpDiscountPct || sk.cmdCdDiscountPct) {
      text.drawText(
        `以操作指令使用时 MP-${sk.cmdMpDiscountPct.toFixed(1)}% 冷却时间-${sk.cmdCdDiscountPct.toFixed(1)}%`,
        x + padX,
        cy,
        { r: 0.38, g: 0.85, b: 0.96 },
      )
      cy += 16
    }
    cy += 8
  } else {
    text.drawText('被动技能', x + padX, cy, { r: 0.65, g: 0.88, b: 0.62 })
    cy += 18
  }

  for (const ln of descLines) {
    text.drawText(ln, x + padX, cy, { r: 0.88, g: 0.90, b: 0.92 })
    cy += 15
  }
  if (descLines.length > 0) cy += 8

  text.drawText(`详细说明 : (R)键${detailedMode ? ' [已展开]' : ''}`, x + padX, cy, { r: 0.84, g: 0.80, b: 0.66 })
  cy += 15
  text.drawText('其它类别的技能说明 : (F7)键', x + padX, cy, { r: 0.84, g: 0.80, b: 0.66 })
  cy += 15
  text.drawText('锁定技能指令 : 点击右键', x + padX, cy, { r: 0.72, g: 0.70, b: 0.58 })
}

export interface TooltipItemInstance {
  itemId: number
  countOrSeed: number
  upgrade: number
  durability: number
  seal: number
  isAvatarTab: boolean
  isEquipped: boolean
}

function getSubclassArmorMastery(
  job: number,
  growType: number,
  armorClass: PvfItemDetail['armorClass'],
  wearSlot: number,
): { title: string; lines: string[] } | null {
  if (!armorClass || wearSlot < 11 || wearSlot > 15) return null
  // Canonical DNF A12 slot ratio: Coat 30%, Pants 25%, Shoulder 20%, Belt 12.5%, Shoes 12.5%
  const ratio = wearSlot === 11 ? 0.30 : wearSlot === 13 ? 0.25 : wearSlot === 12 ? 0.20 : 0.125

  // Gunner (job 2 / 5) -> growType 2 Launcher: 重甲专精
  if ((job === 2 || job === 5) && growType === 2 && armorClass === 'heavy') {
    const spr = +(73.5 * ratio).toFixed(2)
    const mpReg = Math.round(60 * ratio)
    const str = +(65 * ratio).toFixed(1)
    const mpMax = Math.round(1000 * ratio)
    const hit = +(2.0 * ratio).toFixed(1)
    return {
      title: '[枪炮师重甲专精]',
      lines: [
        `精神 +${spr}`,
        `每分钟恢复${mpReg}MP (实际效果 +${Math.round(mpReg * 1.95)})`,
        `力量 +${str}`,
        `MP 最大值 +${mpMax} (实际效果 +${Math.round(mpMax * 2.7)})`,
        `命中率 +${hit}%`,
      ],
    }
  }
  if (job === 0 && growType === 3 && armorClass === 'heavy') {
    return {
      title: '[狂战士重甲专精]',
      lines: [`力量 +${+(72 * ratio).toFixed(1)}`, `体力 +${+(60 * ratio).toFixed(1)}`, `HP 最大值 +${Math.round(1100 * ratio)}`],
    }
  }
  if (job === 0 && growType === 1 && armorClass === 'light') {
    return {
      title: '[剑魂轻甲专精]',
      lines: [`力量 +${+(75 * ratio).toFixed(1)}`, `硬直 +${Math.round(120 * ratio)}`],
    }
  }
  return null
}

/** Draw authentic A12 Item Tooltip + automatic side-by-side Equipment/Avatar Set Tooltip! */
export function renderItemTooltip(
  r: GL2SpriteRenderer,
  text: WebGLTextAtlas,
  engine: PvfTooltipEngine,
  item: PvfItemDetail,
  inst: TooltipItemInstance,
  anchorX: number,
  anchorY: number,
  playerJob: number,
  playerGrowType: number,
  playerLevel: number,
  wornItems: WornEquipEntry[],
  detailedMode: boolean,
): void {
  const padX = 10
  const boxW = item.kind === 'stackable' ? 214 : 228
  const [nr, ng, nb] = rarityColor(item.rarity, item.kind === 'avatar')

  interface LineSpec {
    left?: string
    right?: string
    lr?: [number, number, number]
    rr?: [number, number, number]
    dividerAfter?: boolean
    gapAfter?: number
  }
  const rows: LineSpec[] = []

  const upPrefix = inst.upgrade > 0 && item.kind === 'equip' ? `+${inst.upgrade} ` : ''
  rows.push({ left: `${upPrefix}${item.name}`, lr: [nr, ng, nb] })
  if (item.name2) {
    for (const n2 of text.wrapLines(item.name2, boxW - padX * 2, 11, false)) {
      rows.push({ left: n2, lr: [nr * 0.92, ng * 0.92, nb * 0.92] })
    }
  }
  rows[rows.length - 1].dividerAfter = true
  rows[rows.length - 1].gapAfter = 7

  const curDur = inst.durability > 0 ? inst.durability : item.maxDurability
  const durRatio = item.maxDurability > 0 ? Math.min(1, curDur / item.maxDurability) : 1
  const sellGold = Math.floor((item.value || item.price) * 0.2 * durRatio)
  const weightStr = item.weightGrams > 0 ? `${+(item.weightGrams / 1000).toFixed(2)}kg` : ''
  const goldStr = sellGold > 0 ? `${sellGold.toLocaleString()}金币` : ''

  if (item.kind === 'stackable') {
    if (weightStr || goldStr) {
      rows.push({ left: weightStr, right: goldStr, lr: [0.95, 0.95, 0.95], rr: [0.95, 0.95, 0.95] })
    }
    const cdStr = item.coolTimeMs > 0 ? `冷却时间 : ${+(item.coolTimeMs / 1000).toFixed(1)}秒` : ''
    rows.push({ left: item.subTypeLabel, right: cdStr, lr: [0.95, 0.95, 0.95], rr: [0.95, 0.95, 0.95] })
    if (item.stackLimit > 1) {
      rows.push({ right: `携带上限 : ${item.stackLimit}个`, rr: [0.95, 0.95, 0.95] })
    }
    if (item.attachType === 'trade' || item.attachType === 'trade_delete' || item.attachType === 'account') {
      rows.push({
        right: item.attachType === 'account' ? '账号绑定' : item.attachType === 'trade_delete' ? '无法交易(删除)' : '无法交易',
        rr: [0.95, 0.95, 0.95],
      })
    }
    if (item.minLevel > 1) {
      const okLv = playerLevel >= item.minLevel
      rows.push({
        left: `Lv${item.minLevel}以上可以使用`,
        lr: okLv ? [0.95, 0.95, 0.95] : [0.96, 0.30, 0.26],
      })
    }
    rows[rows.length - 1].gapAfter = 8

    const effText = (item.explain || item.basicExplain).trim()
    if (effText) {
      for (const ln of text.wrapLines(effText, boxW - padX * 2, 12, false)) {
        rows.push({ left: ln, lr: [0.42, 0.86, 0.96] })
      }
      rows[rows.length - 1].gapAfter = 8
    }
    if (item.flavorText) {
      for (const ln of text.wrapLines(item.flavorText, boxW - padX * 2, 12, false)) {
        rows.push({ left: ln, lr: [0.68, 0.68, 0.70] })
      }
      rows[rows.length - 1].gapAfter = 8
    }
    if (item.usableConsumable) {
      rows.push({ left: '『点击鼠标右键可使用』', lr: [0.38, 0.84, 0.98] })
    }
  } else if (item.kind === 'avatar') {
    rows.push({
      left: `Lv${item.minLevel}以上可以使用`,
      lr: playerLevel >= item.minLevel ? [0.95, 0.95, 0.95] : [0.96, 0.30, 0.26],
    })
    if (item.usableJobLabel) {
      rows.push({ left: item.usableJobLabel, lr: [0.95, 0.95, 0.95] })
    }
    rows.push({ left: item.subTypeLabel, lr: [0.95, 0.95, 0.95], gapAfter: 8 })

    if (item.avatarOptionDefault) {
      rows.push({ left: '[选择属性值]', lr: [0.46, 0.84, 0.92] })
      for (const ln of text.wrapLines(item.avatarOptionDefault, boxW - padX * 2, 12, false)) {
        rows.push({ left: ln, lr: [0.96, 0.96, 0.96] })
      }
      rows[rows.length - 1].gapAfter = 8
    }

    const remSec = inst.isAvatarTab ? inst.countOrSeed : 0
    const remStr =
      remSec <= 0
        ? '剩余时间 : 无限制'
        : remSec >= 86400
          ? `剩余时间 : ${Math.ceil(remSec / 86400)}天`
          : `剩余时间 : ${Math.max(1, Math.ceil(remSec / 3600))}小时`
    rows.push({ left: remStr, lr: [0.95, 0.95, 0.95] })
  } else {
    // Standard Equipment (Weapon / Armor / Accessory / Title)
    const grade = gradeInfoFromSeed(inst.countOrSeed || 999)
    if (weightStr || goldStr) {
      rows.push({ left: weightStr, right: goldStr, lr: [0.95, 0.95, 0.95], rr: [0.95, 0.95, 0.95] })
    }
    if (item.subTypeLabel || item.slotCategoryLabel) {
      rows.push({
        left: item.subTypeLabel,
        right: item.slotCategoryLabel,
        lr: [0.95, 0.95, 0.95],
        rr: [0.95, 0.95, 0.95],
      })
    }
    if (item.weaponInfo) {
      rows.push({ left: item.weaponInfo.speedLabel, lr: [0.95, 0.95, 0.95] })
      if (item.weaponInfo.physMpPct || item.weaponInfo.physCdPct) {
        const mpS = item.weaponInfo.physMpPct > 0 ? `+${item.weaponInfo.physMpPct}%` : `${item.weaponInfo.physMpPct}%`
        const cdS = item.weaponInfo.physCdPct
          ? ` 冷却时间${item.weaponInfo.physCdPct > 0 ? '+' : ''}${item.weaponInfo.physCdPct}%`
          : ''
        rows.push({ left: `武器物理技能 : MP${mpS}${cdS}`, lr: [0.95, 0.95, 0.95] })
      }
      if (item.weaponInfo.magMpPct || item.weaponInfo.magCdPct) {
        const mpS = item.weaponInfo.magMpPct > 0 ? `+${item.weaponInfo.magMpPct}%` : `${item.weaponInfo.magMpPct}%`
        const cdS = item.weaponInfo.magCdPct
          ? ` 冷却时间${item.weaponInfo.magCdPct > 0 ? '+' : ''}${item.weaponInfo.magCdPct}%`
          : ''
        rows.push({ left: `武器魔法技能 : MP${mpS}${cdS}`, lr: [0.95, 0.95, 0.95] })
      }
    }

    const tradeLabel =
      item.attachType === 'trade'
        ? '无法交易'
        : item.attachType === 'trade_delete'
          ? '无法交易(删除)'
          : item.attachType === 'account'
            ? '账号绑定'
            : item.attachType === 'sealing'
              ? (inst.seal && !inst.isEquipped ? '封装' : '无法交易')
              : ''
    if (item.maxDurability > 0 || tradeLabel) {
      rows.push({
        left: item.maxDurability > 0 ? `耐久度 ${curDur}/${item.maxDurability}` : '',
        right: tradeLabel,
        lr: [0.95, 0.95, 0.95],
        rr: [0.95, 0.95, 0.95],
      })
    }
    rows.push({
      left: `Lv${item.minLevel}以上可以使用`,
      right: !item. usableJobLabel ? grade.label : '',
      lr: playerLevel >= item.minLevel ? [0.95, 0.95, 0.95] : [0.96, 0.30, 0.26],
      rr: [grade.r, grade.g, grade.b],
    })
    if (item.usableJobLabel) {
      rows.push({
        left: item.usableJobLabel,
        right: grade.label,
        lr: [0.95, 0.95, 0.95],
        rr: [grade.r, grade.g, grade.b],
      })
    }
    rows[rows.length - 1].gapAfter = 7

    for (const st of item.statLines) {
      const col: [number, number, number] =
        st.color === 'cyan' ? [0.46, 0.82, 0.96] : [0.95, 0.95, 0.95]
      rows.push({ left: st.label, lr: col })
    }
    for (const sb of item.skillBonusLines) {
      for (const ln of text.wrapLines(sb, boxW - padX * 2, 12, false)) {
        rows.push({ left: ln, lr: [0.46, 0.84, 0.96] })
      }
    }
    if (item.statLines.length > 0 || item.skillBonusLines.length > 0) {
      rows[rows.length - 1].gapAfter = 7
    }

    const eff = (detailedMode && item.explain ? item.explain : item.basicExplain || item.explain).trim()
    if (eff) {
      for (const ln of text.wrapLines(eff, boxW - padX * 2, 12, false)) {
        rows.push({ left: ln, lr: [0.46, 0.84, 0.96] })
      }
      rows[rows.length - 1].gapAfter = 6
      if (item.explain && item.basicExplain && item.explain !== item.basicExplain) {
        rows.push({ left: '按(R)键，查看详细说明', lr: [0.95, 0.95, 0.95], gapAfter: 6 })
      }
    }

    const mastery = getSubclassArmorMastery(playerJob, playerGrowType, item.armorClass, item.wearSlot)
    if (mastery) {
      rows.push({ left: mastery.title, lr: [0.76, 0.88, 0.82] })
      for (const ml of mastery.lines) {
        rows.push({ left: `  ${ml}`, lr: [0.95, 0.95, 0.95] })
      }
      rows[rows.length - 1].gapAfter = 6
    }

    if (item.flavorText) {
      for (const ln of text.wrapLines(item.flavorText, boxW - padX * 2, 12, false)) {
        rows.push({ left: ln, lr: [0.66, 0.66, 0.68] })
      }
    }
  }

  let boxH = 14
  for (const row of rows) boxH += 15 + (row.gapAfter ?? 0)

  // Position primary tooltip smartly around anchor without overflowing 640x480
  let x = Math.round(anchorX - boxW - 10)
  if (x < 6) x = Math.min(634 - boxW, Math.round(anchorX + 24))
  let y = Math.round(anchorY - boxH * 0.45)
  if (anchorY > 385) y = Math.round(anchorY - boxH - 8) // Quickslot hover -> above HUD!
  y = Math.max(4, Math.min(476 - boxH, y))

  r.drawRect(x, y, boxW, boxH, 0.05, 0.07, 0.11, 0.84)
  r.drawOutline(x, y, boxW, boxH, 0.25, 0.30, 0.38, 0.88, 1)

  let cy = y + 7
  for (const row of rows) {
    if (row.left) {
      const [cr, cg, cb] = row.lr ?? [0.95, 0.95, 0.95]
      text.drawText(row.left, x + padX, cy, { r: cr, g: cg, b: cb })
    }
    if (row.right) {
      const [cr, cg, cb] = row.rr ?? [0.95, 0.95, 0.95]
      text.drawText(row.right, x + boxW - padX, cy, { align: 'right', r: cr, g: cg, b: cb })
    }
    cy += 15
    if (row.dividerAfter) {
      r.drawRect(x + padX, cy + 2, boxW - padX * 2, 1, 0.36, 0.40, 0.46, 0.85)
    }
    cy += row.gapAfter ?? 0
  }

  // ---- Companion Side-by-Side Set Tooltip ([set item] or [part set index]) ----
  const wornIds = new Set(wornItems.map((w) => w.itemId))
  const wornSlots = new Set(wornItems.map((w) => w.slot))

  if (item.setPieces.length > 0 && item.setBonuses.length > 0) {
    const setW = 196
    const sRows: Array<{ txt: string; col: [number, number, number]; div?: boolean; gap?: number }> = []
    sRows.push({ txt: item.setName || `${item.name} 套装`, col: [0.42, 0.90, 0.38], div: true, gap: 6 })
    let equippedCnt = 0
    for (const sp of item.setPieces) {
      const hasIt = wornIds.has(sp.itemId)
      if (hasIt) equippedCnt++
      sRows.push({ txt: sp.name, col: hasIt ? [0.42, 0.90, 0.38] : [0.58, 0.60, 0.62] })
    }
    sRows[sRows.length - 1].gap = 7
    for (const b of item.setBonuses) {
      const active = b.pieces === 0 ? equippedCnt >= item.setPieces.length : equippedCnt >= b.pieces
      if (b.pieces > 0) {
        sRows.push({ txt: `[${b.pieces}]套装效果`, col: active ? [0.72, 0.88, 0.78] : [0.56, 0.58, 0.60] })
      }
      for (const ln of b.lines) {
        sRows.push({ txt: ln, col: active ? [0.52, 0.84, 0.96] : [0.60, 0.62, 0.64] })
      }
    }
    let setH = 14
    for (const sr of sRows) setH += 15 + (sr.gap ?? 0)
    let sx = x - setW - 6
    if (sx < 4) sx = Math.min(636 - setW, x + boxW + 6)
    const sy = Math.max(4, Math.min(476 - setH, y))

    r.drawRect(sx, sy, setW, setH, 0.05, 0.07, 0.11, 0.84)
    r.drawOutline(sx, sy, setW, setH, 0.25, 0.30, 0.38, 0.88, 1)
    let scy = sy + 7
    for (const sr of sRows) {
      text.drawText(sr.txt, sx + 9, scy, { r: sr.col[0], g: sr.col[1], b: sr.col[2] })
      scy += 15
      if (sr.div) r.drawRect(sx + 9, scy + 2, setW - 18, 1, 0.36, 0.40, 0.46, 0.85)
      scy += sr.gap ?? 0
    }
  } else if (item.partSetIndex > 0) {
    const pset = engine.peekPartSet(item.partSetIndex)
    if (pset) {
      const setW = 216
      const sRows: Array<{ txt: string; col: [number, number, number]; div?: boolean; gap?: number }> = []
      sRows.push({ txt: pset.setName, col: [0.42, 0.90, 0.38], div: true, gap: 5 })
      let equippedCnt = 0
      for (const pc of pset.pieces) {
        const hasSlot = pc.wearSlot >= 0 && wornSlots.has(pc.wearSlot)
        if (hasSlot) equippedCnt++
        sRows.push({ txt: pc.name, col: hasSlot ? [0.42, 0.90, 0.38] : [0.62, 0.64, 0.66] })
      }
      sRows[sRows.length - 1].gap = 6
      for (const b of pset.bonuses) {
        const active = equippedCnt >= b.pieces
        sRows.push({ txt: `[${b.pieces}]套装效果`, col: active ? [0.74, 0.88, 0.78] : [0.58, 0.60, 0.62] })
        for (const ln of b.lines) {
          for (const wln of text.wrapLines(ln, setW - 18, 11, false)) {
            sRows.push({ txt: wln, col: active ? [0.88, 0.90, 0.92] : [0.62, 0.64, 0.66] })
          }
        }
      }
      let setH = 14
      for (const sr of sRows) setH += 14 + (sr.gap ?? 0)
      let sx = x + boxW + 6
      if (sx + setW > 636) sx = Math.max(4, x - setW - 6)
      const sy = Math.max(4, Math.min(476 - setH, y))

      r.drawRect(sx, sy, setW, setH, 0.05, 0.07, 0.11, 0.84)
      r.drawOutline(sx, sy, setW, setH, 0.25, 0.30, 0.38, 0.88, 1)
      let scy = sy + 7
      for (const sr of sRows) {
        text.drawText(sr.txt, sx + 9, scy, { size: 11, r: sr.col[0], g: sr.col[1], b: sr.col[2] })
        scy += 14
        if (sr.div) r.drawRect(sx + 9, scy + 2, setW - 18, 1, 0.36, 0.40, 0.46, 0.85)
        scy += sr.gap ?? 0
      }
    }
  }
}
