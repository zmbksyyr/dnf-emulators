// 100% PVF-Driven Catalog, Character Paperdoll Rig, Town/Area Map Scene, and NPC Engine.
// Zero hardcoded map geometry, zero guessed NPC coordinates, zero guessed avatar sprites:
// Every town, area, tile, parallax layer, portal, NPC, dialog, item icon, skill icon, and avatar layer
// is parsed dynamically from Script.pvf via ResourceManager!

import type { WornEquipEntry } from './a12Client'
import { BlendMode, GL2SpriteRenderer } from './glRenderer'
import { normalizeImgPath, normalizePvfPath, resolveRelativePvfPath, type AniDef, type AniFrameDef } from './pvfFormat'
import type { GpuSpriteFrame, ResourceManager } from './resourceManager'

export interface TownAreaDef {
  areaId: number
  mapPath: string // normalized PVF path e.g. map/elvengard/gate.map
  areaType: string // 'normal' | 'gate' | 'dungeon gate' | 'pub' | ...
  minimapRect?: [number, number, number, number]
  gateSpawnX: number
  gateSpawnY: number
  worldmapId?: number // e.g. 1=GranFloris1, 2=GranFloris2, 3=SkyCastle, 4=Behemoth, 100=Towers
}

export interface TownDef {
  village: number
  name: string
  path: string
  enteringTitleAni?: string
  cutsceneImg?: string
  gateAreaId: number
  gateX: number
  gateY: number
  areas: TownAreaDef[]
}

export interface RegionDef {
  id: number
  name: string
  englishName: string
  towns: number[]
}

export interface NpcDialogEntry {
  index: number
  minLv: number
  maxLv: number
  text: string
}

export interface NpcDef {
  id: number
  path: string
  name: string
  fieldName: string
  fieldAniPath: string
  storageDiamondAniPath?: string
  smallFace?: { img: string; frame: number }
  bigFace?: { img: string; frame: number }
  popupFace?: { img: string; frame: number }
  fieldWav?: string
  talkWav?: string
  farewellWav?: string
  roles: Array<{ role: string; arg: number }>
  skillJobTags: string[] // e.g. ['gunner', 'at gunner', 'common'] from PVF [skill] blocks
  hasQuest: boolean      // true iff NPC is a quest giver/finisher in PVF quest/quest.lst
  hasFavor: boolean      // true iff NPC has [favorable relationship] in PVF
  directObjectRole: 'storage' | 'guild_storage' | 'postbox' | 'vending' | 'board' | null
  questSpeech: string
  dialogs: NpcDialogEntry[]
}

export interface MapTileLayer {
  imgPath: string
  frameIndex: number
}

export interface MapTileRef {
  layers: MapTileLayer[]
}

export interface MapAnimPlacement {
  aniPath: string
  layer: 'distantback' | 'middleback' | 'closeback' | 'bottom' | 'normal' | 'close'
  x: number
  y: number
  z: number
  isBackground?: boolean
}

export interface MapNpcPlacement {
  npcId: number
  flipLeft: boolean
  x: number
  y: number
  z: number
  def: NpcDef
}

export interface MapPortal {
  x: number
  y: number
  w: number
  h: number
  targetVillage: number // -1 = dungeon gate, -2 = guild agit
  targetArea: number
}

export interface WalkRect {
  x: number
  y: number
  w: number
  h: number
}

export interface MapMonsterPlacement {
  mobId: number
  champType: number
  x: number
  y: number
  z: number
  isBoss: boolean
}

export interface MapBreakableDef {
  poId: number
  x: number
  y: number
  z: number
  widthX: number
  widthY: number
  hp: number
  canDestroy: boolean
  basicAni: string
  hitAni: string
  destroyAni: string
  hitWav: string
  destroyWav: string
}

export interface LoadedTownMap {
  village: number
  area: number
  townName: string
  mapName: string
  mapPath: string
  areaType: string
  cols: number
  width: number
  height: number
  basicEndY: number
  extRowHeight: number
  minY: number
  maxY: number
  farScroll: number
  midScroll: number
  nearScroll: number
  tiles: MapTileRef[]
  extTiles: MapTileRef[]
  anims: MapAnimPlacement[]
  npcs: MapNpcPlacement[]
  portals: MapPortal[]
  walkRects: WalkRect[]
  sounds: string[]
  pathgatePos: Array<[number, number]> // [Left, Right, Up, Down] from [pathgate pos]
  pvfMonsters: MapMonsterPlacement[]   // exact [monster] placements from .map
  breakables: MapBreakableDef[]        // destructible barrels/trees/bushes from [special passive object] & breakableobject
}

export interface JobClassMeta {
  job: number
  chrPath: string
  tag: string
  baseName: string
  growTypeNames: string[]
  awakeningNames: Record<number, string>
  bodyImageTemplate: string
  aniDir: string
  equipDir: string
  isAtSubdir: boolean
  defaultWeaponPath: string
  explanation: string
}

export type PaperdollMotion = string

export interface PaperdollLayer {
  order: number
  partType: string
  layerDir: string
  anis: Record<string, string> // motion stem -> normalized PVF .ani path
  varCode: number  // V * 100 + S
  varA: number     // V
  varB: number     // S
}

export interface PaperdollRig {
  key: string
  job: number
  titleName: string
  weaponKey: string
  layers: PaperdollLayer[]
  loadedMotions: Set<string>
  readyMotions: Set<string>
}

export interface TownMapAreaNode {
  village: number
  area: number
  type: number // 0 normal, 1 gate, 3 pub, 4 dungeon gate
  realRect: [number, number, number, number] // x1, y1, x2, y2
  projRect: [number, number, number, number] // x1, y1, x2, y2 on 640x480 map
  npcs: Array<{ npcId: number; wx: number; wy: number }>
}

export interface TownMapWorldMarker {
  worldId: number
  minLv: number
  maxLv: number
  x: number
  y: number
}

export interface TownMapSheetDef {
  key: 'arad' | 'heaven' | 'warfare'
  mapImg: string
  mapFrame: number
  bgImg: string
  bgFrame: number
  areas: TownMapAreaNode[]
  worlds: TownMapWorldMarker[]
}

export interface PvfQuestDef {
  id: number
  path: string
  name: string
  grade: string // '[epic]' | '[normal]' | '[repeat]' | '[achievement]' | '[urgent]' | '[daily]' | '[training]'
  startNpc: number
  completeNpc: number
  jobTag: string
  growType: number
  minLevel: number
  maxLevel: number
  questType: string // '[hunt monster]' | '[seeking]' | '[meet npc]' | '[clear dungeon]' | ...
  intData: number[]
  dependMsg: string
  conditionMsg: string
  solveMsg: string
  rewardType: string
  rewards: Array<{ itemId: number; count: number }>
  selectRewards: Array<{ itemId: number; count: number }>
}

export interface PvfShopDef {
  shopId: number
  npcId: number
  shopType: string
  itemIds: number[]
}

export interface PvfRecipeDef {
  recipeId: number
  gold: number
  materials: Array<{ itemId: number; count: number }>
  products: Array<{ itemId: number; count: number }>
}

export interface PvfWorldMapDef {
  worldId: number
  name: string
  mapImg: string
  mapFrame: number
  dungeonIds: number[]
  dungeonEntries: Array<{ dungeonId: number; questCond: number }>
}

export interface WorldMapPatternSlot {
  unselX: number
  unselY: number
  selX: number
  selY: number
  balloonX: number
  balloonY: number
}

export interface PathGateLayerEntry {
  aniPath: string
  animType: number // 0 = always, 1 = closed only, 2 = open only
  varA: number
  varB: number
}

export interface PvfPathGateDef {
  poId: number
  name: string
  layer: MapAnimPlacement['layer']
  entries: PathGateLayerEntry[]
}

export interface PvfDungeonDef {
  dungeonId: number
  path: string
  name: string
  explain: string
  minLevel: number
  basisLevel: number
  patternType: number  // 1=[A], 2=[B] from [worldmap pattern info]
  patternIndex: number // 1..10 from [worldmap pattern info]
  enteringTitleAni?: string
  cutsceneImg?: string
  cutsceneFrame?: number
  minimapImg: string
  slotImg?: string
  slotFrame?: number
  pathgateObjects: number[] // [LeftNorm, LeftBoss, LeftWall, RightNorm, RightBoss, RightWall, UpNorm, UpBoss, DownNorm, DownBoss]
  startRooms: Array<[number, number]>
  bossRooms: Array<[number, number]>
  mazeW: number
  mazeH: number
  doorGrid: number[][] // [y][x] 4-bit mask: 1=Right, 2=Up, 4=Left, 8=Down
}

export interface PvfMonsterDef {
  monsterId: number
  name: string
  width: number
  floatingHeight: number
  isRanged: boolean
  weight: number
  hitRecovery: number
  moveSpeed: number
  attackDelayMs: number
  sight: number
  faceIcon: IconRef | null
  anis: {
    stay: string
    move: string
    attack: string
    damage: string
    damage2: string
    down: string
    overturn: string
  }
}

export interface PvfSkillCombatSpec {
  job: number
  skillId: number
  staticData: number[]
  levelInfoCols: number
  levelInfoRows: number[][]
  shakeIntensity: number
  shakeMs: number
}

export interface PvfAtkDef {
  path: string
  attackType: 'physic' | 'magic'
  element: 'none' | 'fire' | 'water' | 'light' | 'dark'
  damageReaction: 'none' | 'damage' | 'down'
  pushAside: number
  liftUp: number
  hitWav: string
}

export interface IconRef {
  img: string
  frame: number
  name: string
}

const JOB_CONFIG: Record<
  number,
  {
    baseName: string
    aniDir: string
    equipDir: string
    isAt: boolean
    defaultWeapon: string
  }
> = {
  0: {
    baseName: '鬼剑士',
    aniDir: 'character/swordman/animation',
    equipDir: 'equipment/character/swordman',
    isAt: false,
    defaultWeapon: 'equipment/character/swordman/weapon/club/club_default.equ',
  },
  1: {
    baseName: '格斗家',
    aniDir: 'character/fighter/animation',
    equipDir: 'equipment/character/fighter',
    isAt: false,
    defaultWeapon: 'equipment/character/fighter/weapon/knuckle/glove_default.equ',
  },
  2: {
    baseName: '神枪手',
    aniDir: 'character/gunner/animation',
    equipDir: 'equipment/character/gunner',
    isAt: false,
    defaultWeapon: 'equipment/character/gunner/weapon/revolver/rev_default.equ',
  },
  3: {
    baseName: '魔法师',
    aniDir: 'character/mage/animation',
    equipDir: 'equipment/character/mage',
    isAt: false,
    defaultWeapon: 'equipment/character/mage/weapon/staff/staff_default.equ',
  },
  4: {
    baseName: '圣职者',
    aniDir: 'character/priest/animation',
    equipDir: 'equipment/character/priest',
    isAt: false,
    defaultWeapon: 'equipment/character/priest/weapon/cross/cross_default.equ',
  },
  5: {
    baseName: '神枪手(女)',
    aniDir: 'character/gunner/atanimation',
    equipDir: 'equipment/character/gunner',
    isAt: true,
    defaultWeapon: 'equipment/character/gunner/weapon/revolver/rev_default.equ',
  },
  6: {
    baseName: '暗夜使者',
    aniDir: 'character/thief/animation',
    equipDir: 'equipment/character/thief',
    isAt: false,
    defaultWeapon: 'equipment/character/thief/weapon/dagger/dagger_default.equ',
  },
  7: {
    baseName: '格斗家(男)',
    aniDir: 'character/fighter/atanimation',
    equipDir: 'equipment/character/fighter',
    isAt: true,
    defaultWeapon: 'equipment/character/fighter/weapon/knuckle/glove_default.equ',
  },
}

const GROWTYPE_EQU_BY_JOB: Record<number, Record<number, string>> = {
  0: {
    1: 'equipment/character/swordman/growtype/weaponmaster.equ',
    3: 'equipment/character/swordman/growtype/berserker.equ',
    4: 'equipment/character/swordman/growtype/asura.equ',
  },
  1: {
    2: 'equipment/character/fighter/growtype/striker.equ',
    3: 'equipment/character/fighter/growtype/streetfighter.equ',
    4: 'equipment/character/fighter/growtype/grabbler.equ',
  },
  2: {
    1: 'equipment/character/gunner/growtype/ranger.equ',
    2: 'equipment/character/gunner/growtype/launcher.equ',
    4: 'equipment/character/gunner/growtype/spitfire.equ',
  },
  3: {
    2: 'equipment/character/mage/growtype/summoner.equ',
    3: 'equipment/character/mage/growtype/battlemage.equ',
    4: 'equipment/character/mage/growtype/witch.equ',
  },
  4: {
    2: 'equipment/character/priest/growtype/infighter.equ',
  },
  5: {
    1: 'equipment/character/gunner/growtype/ranger.equ',
    2: 'equipment/character/gunner/growtype/launcher.equ',
    4: 'equipment/character/gunner/growtype/spitfire.equ',
  },
  6: {
    1: 'equipment/character/thief/growtype/rogue.equ',
  },
  7: {
    2: 'equipment/character/fighter/growtype/striker.equ',
    3: 'equipment/character/fighter/growtype/streetfighter.equ',
    4: 'equipment/character/fighter/growtype/grabbler.equ',
  },
}

const AVATAR_DEFAULT_PARTS = ['hair', 'cap', 'face', 'neck', 'coat', 'pants', 'belt', 'shoes', 'skin'] as const

// Exact set of NPC IDs referenced by [npc index] / [complete npc index] across Script.pvf quest/quest.lst
const PVF_QUEST_NPC_IDS = new Set<number>([
  1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 15, 17, 18, 19, 20, 21, 23, 24, 25,
  26, 27, 28, 29, 30, 36, 38, 39, 40, 41, 42, 45, 56, 57, 58, 59, 60, 62, 64, 65, 66, 1000,
])

function stripComments(line: string): string {
  const idx = line.indexOf('//')
  return (idx >= 0 ? line.slice(0, idx) : line).trim()
}

function unquote(s: string): string {
  return s.trim().replace(/^`|`$/g, '').replace(/^"|"$/g, '').trim()
}

/** Format C printf image template inside .ani (e.g. `gn_body%04d.img` or `gn_coat%02d%02da.img`). */
export function formatAniImageTemplate(template: string, varA: number, varB: number): string {
  if (!template.includes('%')) return normalizeImgPath(template)
  const varCode = varA * 100 + varB
  let specCount = 0
  const formatted = template.replace(/%0?(\d*)d/g, (_m, widthStr) => {
    specCount++
    const w = parseInt(widthStr || '0', 10)
    if (w >= 4) return String(varCode).padStart(w, '0')
    const val = specCount === 1 ? varA : varB
    return w > 0 ? String(val).padStart(w, '0') : String(val)
  })
  return normalizeImgPath(formatted)
}

/** Advance or sample an AniDef at elapsedMs, returning active frame index + AniFrameDef. */
export function sampleAniFrame(ani: AniDef, elapsedMs: number): { frameIdx: number; frame: AniFrameDef } | null {
  if (!ani.frames.length) return null
  if (ani.frames.length === 1) return { frameIdx: 0, frame: ani.frames[0] }
  let t = elapsedMs
  if (ani.loop || ani.totalMs > 0) {
    t = ((elapsedMs % ani.totalMs) + ani.totalMs) % ani.totalMs
  } else if (elapsedMs >= ani.totalMs) {
    const last = ani.frames.length - 1
    return { frameIdx: last, frame: ani.frames[last] }
  }
  let acc = 0
  for (let i = 0; i < ani.frames.length; i++) {
    acc += ani.frames[i].delayMs
    if (t < acc) return { frameIdx: i, frame: ani.frames[i] }
  }
  const last = ani.frames.length - 1
  return { frameIdx: last, frame: ani.frames[last] }
}

export class PvfCatalog {
  public towns = new Map<number, TownDef>()
  public regions: RegionDef[] = []
  public jobs = new Map<number, JobClassMeta>()

  private npcPaths = new Map<number, string>()
  private npcDefs = new Map<number, NpcDef>()
  private passivePaths = new Map<number, string>()
  private equipPaths: Map<number, string> | null = null
  private stackPaths: Map<number, string> | null = null
  private questPaths: Map<number, string> | null = null
  private shopPaths: Map<number, string> | null = null
  private worldmapPaths: Map<number, string> | null = null
  private dungeonPaths: Map<number, string> | null = null
  private rawMapPaths: Map<number, string> | null = null
  private monsterPaths: Map<number, string> | null = null
  private skillLists = new Map<number, Map<number, string>>()

  private rigCache = new Map<string, Promise<PaperdollRig>>()
  private itemIconCache = new Map<number, Promise<IconRef | null>>()
  private skillIconCache = new Map<string, Promise<IconRef | null>>()
  private mapCache = new Map<string, Promise<LoadedTownMap>>()
  private townMapSheetCache = new Map<string, Promise<TownMapSheetDef>>()
  private questCache = new Map<number, Promise<PvfQuestDef | null>>()
  private questReady = new Map<number, PvfQuestDef>()
  private shopCache = new Map<number, Promise<PvfShopDef | null>>()
  private recipeCache = new Map<number, Promise<PvfRecipeDef | null>>()
  private worldmapCache = new Map<number, Promise<PvfWorldMapDef | null>>()
  private patternTablePromise: Promise<Map<number, WorldMapPatternSlot[]>> | null = null
  private patternTableReady: Map<number, WorldMapPatternSlot[]> | null = null
  private pathGateCache = new Map<number, Promise<PvfPathGateDef | null>>()
  private pathGateReady = new Map<number, PvfPathGateDef>()
  private dungeonCache = new Map<number, Promise<PvfDungeonDef | null>>()
  private monsterCache = new Map<number, Promise<PvfMonsterDef | null>>()
  private skillCombatCache = new Map<string, Promise<PvfSkillCombatSpec | null>>()
  private skillCombatReady = new Map<string, PvfSkillCombatSpec>()
  private atkCache = new Map<string, Promise<PvfAtkDef | null>>()
  private atkReady = new Map<string, PvfAtkDef>()

  constructor(public res: ResourceManager) {}

  async init(): Promise<void> {
    const [townLst, regionLst, npcLst, poLst, charLst, jobExpTxt] = await Promise.all([
      this.res.readLst('town/town.lst'),
      this.res.readLst('region/region.lst'),
      this.res.readLst('npc/npc.lst'),
      this.res.readLst('passiveobject/passiveobject.lst'),
      this.res.readLst('character/character.lst'),
      this.res.readPvfText('etc/jobexplanation.etc', true),
    ])

    this.npcPaths = npcLst
    this.passivePaths = poLst

    // 1. Parse all towns
    const townPaths = Array.from(townLst.values())
    const townTexts = await this.res.readPvfTexts(townPaths, true)
    for (const [vid, tpath] of townLst.entries()) {
      if (vid <= 0 || vid > 255) continue
      const txt = townTexts.get(tpath)
      if (!txt) continue
      this.towns.set(vid, this.parseTown(vid, tpath, txt))
    }

    // 2. Parse regions
    const rgnPaths = Array.from(regionLst.values())
    const rgnTexts = await this.res.readPvfTexts(rgnPaths, true)
    for (const [rid, rpath] of regionLst.entries()) {
      const txt = rgnTexts.get(rpath)
      if (!txt) continue
      this.regions.push(this.parseRegion(rid, txt))
    }

    // 3. Parse job explanations & .chr files
    const explanations = new Map<number, string>()
    if (jobExpTxt) {
      const blocks = jobExpTxt.split(/\[job info\]/i).slice(1)
      for (const blk of blocks) {
        const endIdx = blk.toLowerCase().indexOf('[/job info]')
        const body = endIdx >= 0 ? blk.slice(0, endIdx) : blk
        const lines = body.split(/\r?\n/).map(stripComments).filter(Boolean)
        if (lines.length >= 2) {
          const jid = parseInt(lines[0], 10)
          if (!Number.isNaN(jid)) {
            explanations.set(jid, lines.slice(1).join('\n').trim())
          }
        }
      }
    }

    const chrPaths = Array.from(charLst.values())
    const chrTexts = await this.res.readPvfTexts(chrPaths, true)
    for (const [jid, cpath] of charLst.entries()) {
      const cfg = JOB_CONFIG[jid]
      if (!cfg) continue
      const txt = chrTexts.get(cpath) || ''
      const growNames: string[] = []
      const awakeNames: Record<number, string> = {}
      let bodyTpl = ''
      let tag = ''
      let curGrow = 0

      for (const raw of txt.split(/\r?\n/)) {
        const s = stripComments(raw)
        if (!s) continue
        const low = s.toLowerCase()
        if (low.startsWith('[job]')) {
          tag = unquote(s.slice(5)).replace(/^\[|\]$/g, '')
        } else if (low.startsWith('[growtype name]')) {
          const rest = s.slice(15).trim()
          for (const tok of rest.split(/\s+/)) {
            const clean = unquote(tok)
            if (clean) growNames.push(clean)
          }
        } else if (low.startsWith('[growtype ')) {
          const m = low.match(/\[growtype\s+(\d+)\]/)
          if (m) curGrow = parseInt(m[1], 10)
        } else if (low.startsWith('[awakening name]')) {
          const first = unquote(s.slice(16).trim().split(/\s+/)[0] || '')
          if (first && curGrow >= 1) awakeNames[curGrow - 1] = first
        } else if (low.startsWith('[body image path]')) {
          bodyTpl = unquote(s.slice(17))
        }
      }

      this.jobs.set(jid, {
        job: jid,
        chrPath: cpath,
        tag,
        baseName: cfg.baseName,
        growTypeNames: growNames,
        awakeningNames: awakeNames,
        bodyImageTemplate: bodyTpl,
        aniDir: cfg.aniDir,
        equipDir: cfg.equipDir,
        isAtSubdir: cfg.isAt,
        defaultWeaponPath: cfg.defaultWeapon,
        explanation: explanations.get(jid) || cfg.baseName,
      })
    }
  }

  getSubclassDisplayName(job: number, growType: number, awakening: number): string {
    const meta = this.jobs.get(job)
    if (!meta) return JOB_CONFIG[job]?.baseName ?? '冒险家'
    if (awakening > 0 && meta.awakeningNames[growType]) {
      return meta.awakeningNames[growType]
    }
    if (growType > 0 && meta.growTypeNames[growType]) {
      return meta.growTypeNames[growType]
    }
    return meta.baseName
  }

  private parseTown(village: number, path: string, text: string): TownDef {
    let name = `城镇 ${village}`
    let enteringTitleAni: string | undefined
    let cutsceneImg: string | undefined
    let gateAreaId = 1
    let gateX = 474
    let gateY = 234
    const areas: TownAreaDef[] = []

    const lines = text.split(/\r?\n/).map(stripComments).filter(Boolean)
    let inArea = false
    let inMini = false
    let stage = 0
    let cur: TownAreaDef | null = null
    let miniNums: number[] = []

    for (let i = 0; i < lines.length; i++) {
      const line = lines[i]
      const low = line.toLowerCase()
      if (low === '[area]') {
        inArea = true
        inMini = false
        stage = 0
        miniNums = []
        cur = { areaId: 0, mapPath: '', areaType: 'normal', gateSpawnX: 474, gateSpawnY: 234 }
        continue
      }
      if (low === '[/area]') {
        if (inArea && cur && cur.mapPath) {
          if (miniNums.length >= 4) {
            cur.minimapRect = [miniNums[0], miniNums[1], miniNums[2], miniNums[3]]
          }
          if (cur.areaType === 'gate') {
            gateAreaId = cur.areaId
            gateX = cur.gateSpawnX
            gateY = cur.gateSpawnY
          }
          const idx = areas.findIndex((a) => a.areaId === cur!.areaId)
          if (idx >= 0) areas[idx] = cur
          else areas.push(cur)
        }
        inArea = false
        cur = null
        continue
      }
      if (!inArea || !cur) {
        if (low.startsWith('[name]')) {
          const rest = unquote(line.slice(6))
          if (rest && !rest.startsWith('<')) name = rest
        } else if (low.startsWith('[entering title]')) {
          const rel = unquote(line.slice(16))
          if (rel) enteringTitleAni = resolveRelativePvfPath(path, rel)
        } else if (low.startsWith('[cutscene image]')) {
          const toks = line.slice(16).trim().split(/\s+/)
          if (toks[0]) cutsceneImg = normalizeImgPath(unquote(toks[0]))
        }
        continue
      }

      if (low.includes('[minimap rect]')) { inMini = true; continue }
      if (low.includes('[/minimap rect]')) { inMini = false; continue }
      if (inMini) {
        for (const t of line.split(/\s+/)) {
          const n = parseInt(t, 10)
          if (!Number.isNaN(n)) miniNums.push(n)
        }
        continue
      }

      if (stage === 0) {
        const aid = parseInt(line, 10)
        if (!Number.isNaN(aid)) { cur.areaId = aid; stage = 1 }
      } else if (stage === 1) {
        const mp = unquote(line).replace(/\\/g, '/')
        if (mp) {
          cur.mapPath = normalizePvfPath(mp.toLowerCase().startsWith('map/') ? mp : 'map/' + mp)
          stage = 2
        }
      } else if (stage === 2) {
        cur.areaType = unquote(line).replace(/^\[|\]$/g, '').toLowerCase()
        stage = 3
      } else if (stage === 3 && cur.areaType === 'gate') {
        const nums = line.split(/\s+/).map((x) => parseInt(x, 10)).filter((x) => !Number.isNaN(x))
        if (nums.length >= 2) {
          cur.gateSpawnX = nums[0]
          cur.gateSpawnY = nums[1]
        }
      } else if (stage === 3 && cur.areaType === 'dungeon gate') {
        const wid = parseInt(line.trim(), 10)
        if (!Number.isNaN(wid) && wid > 0 && cur.worldmapId === undefined) {
          cur.worldmapId = wid
        }
      }
    }

    areas.sort((a, b) => a.areaId - b.areaId)
    if (village === 7 && (name.startsWith('<') || name === '城镇 7')) name = '势力战城镇'
    return { village, name, path, enteringTitleAni, cutsceneImg, gateAreaId, gateX, gateY, areas }
  }

  private parseRegion(id: number, text: string): RegionDef {
    let name = `大陆 ${id}`
    let englishName = ''
    const towns: number[] = []
    let inTowns = false
    for (const raw of text.split(/\r?\n/)) {
      const s = stripComments(raw)
      if (!s) continue
      const low = s.toLowerCase()
      if (low.startsWith('[towns]')) { inTowns = true; continue }
      if (low.startsWith('[/towns]')) { inTowns = false; continue }
      if (inTowns) {
        const v = parseInt(s, 10)
        if (!Number.isNaN(v)) towns.push(v)
      } else if (low.startsWith('[name]')) {
        const n = unquote(s.slice(6))
        if (n) name = n
      } else if (low.startsWith('[english name]')) {
        englishName = unquote(s.slice(14))
      }
    }
    return { id, name, englishName, towns }
  }

  // ---- NPC Loader ----
  async getNpc(npcId: number): Promise<NpcDef | null> {
    const hit = this.npcDefs.get(npcId)
    if (hit) return hit
    const np = this.npcPaths.get(npcId)
    if (!np) return null
    const txt = await this.res.readPvfText(np, true)
    if (!txt) return null
    const def = this.parseNpc(npcId, np, txt)
    this.npcDefs.set(npcId, def)
    return def
  }

  private parseNpc(id: number, path: string, text: string): NpcDef {
    let name = `NPC #${id}`
    let fieldName = ''
    let fieldAniPath = ''
    let storageDiamondAniPath: string | undefined
    let smallFace: { img: string; frame: number } | undefined
    let bigFace: { img: string; frame: number } | undefined
    let popupFace: { img: string; frame: number } | undefined
    let fieldWav: string | undefined
    let talkWav: string | undefined
    let farewellWav: string | undefined
    let questSpeech = ''
    const roles: Array<{ role: string; arg: number }> = []
    const skillJobTags: string[] = []
    let hasFavor = false
    const dialogs: NpcDialogEntry[] = []

    const parseFace = (rest: string): { img: string; frame: number } | undefined => {
      const m = rest.match(/`([^`]+)`\s*(\d+)?/)
      if (!m) return undefined
      return { img: normalizeImgPath(m[1]), frame: m[2] ? parseInt(m[2], 10) : 0 }
    }

    const lines = text.split(/\r?\n/)
    let i = 0
    while (i < lines.length) {
      const s = stripComments(lines[i])
      i++
      if (!s) continue
      const low = s.toLowerCase()

      if (low.startsWith('[name]')) {
        const v = unquote(s.slice(6))
        if (v) name = v
      } else if (low.startsWith('[field name]')) {
        const v = unquote(s.slice(12))
        if (v.toLowerCase().endsWith('.ani')) {
          storageDiamondAniPath = resolveRelativePvfPath(path, v)
          fieldName = '坚固的金刚石金库'
          name = '金库'
        } else if (v) {
          fieldName = v
        }
      } else if (low.startsWith('[field animation]')) {
        const v = unquote(s.slice(17))
        if (v) fieldAniPath = resolveRelativePvfPath(path, v)
      } else if (low.startsWith('[small face]')) {
        smallFace = parseFace(s.slice(12))
      } else if (low.startsWith('[big face]')) {
        bigFace = parseFace(s.slice(10))
      } else if (low.startsWith('[popup face]')) {
        popupFace = parseFace(s.slice(12))
      } else if (low.startsWith('[field wav]')) {
        fieldWav = unquote(s.slice(11))
      } else if (low.startsWith('[popup wav]')) {
        const matches = Array.from(s.slice(11).matchAll(/`([^`]+)`/g)).map((m) => m[1])
        if (matches[0]) talkWav = matches[0]
        if (matches[1]) farewellWav = matches[1]
      } else if (low === '[favorable relationship]') {
        hasFavor = true
      } else if (low === '[skill]') {
        while (i < lines.length) {
          const sl = stripComments(lines[i++])
          if (!sl) continue
          if (sl.toLowerCase() === '[/skill]') break
          const sm = sl.match(/`?\[([^\]]+)\]`?/)
          if (sm) {
            const jTag = sm[1].toLowerCase().trim()
            if (!skillJobTags.includes(jTag)) skillJobTags.push(jTag)
          }
        }
      } else if (low === '[role]') {
        while (i < lines.length) {
          const rl = stripComments(lines[i++])
          if (!rl) continue
          if (rl.toLowerCase() === '[/role]') break
          const m = rl.match(/`?\[([^\]]+)\]`?\s*(-?\d+)?/)
          if (m) roles.push({ role: m[1].toLowerCase().trim(), arg: m[2] ? parseInt(m[2], 10) : 0 })
        }
      } else if (low.startsWith('[quest speech]')) {
        const inline = s.slice(14).trim()
        if (inline) questSpeech = unquote(inline)
        else if (i < lines.length) questSpeech = stripComments(lines[i++])
      } else if (low === '[dialog]') {
        const dlgLines: string[] = []
        while (i < lines.length) {
          const dl = stripComments(lines[i++])
          if (dl.toLowerCase() === '[/dialog]') break
          if (dl) dlgLines.push(dl)
        }
        if (dlgLines.length >= 6) {
          const idx = parseInt(dlgLines[0], 10) || (dialogs.length + 1)
          const lvParts = dlgLines[1].split(/\s+/).map(Number)
          const rawSpeech = dlgLines[5].replace(/<npc::\d+>/gi, '')
          if (rawSpeech && !rawSpeech.startsWith('<')) {
            dialogs.push({
              index: idx,
              minLv: lvParts[0] || 1,
              maxLv: lvParts[1] || 99,
              text: rawSpeech,
            })
          }
        }
      }
    }

    if (id === 32 && (!fieldName || fieldName.startsWith('['))) {
      name = '邮件箱'
      fieldName = '邮件箱'
    }
    if (id === 99 && (!fieldName || fieldName.startsWith('['))) {
      name = '公会金库'
      fieldName = '公会金库'
    }
    if (!fieldName) fieldName = name

    const roleNames = roles.map((r) => r.role)
    let directObjectRole: NpcDef['directObjectRole'] = null
    if (id === 22 || roleNames.includes('item storage')) directObjectRole = 'storage'
    else if (id === 99 || roleNames.includes('guild storage')) directObjectRole = 'guild_storage'
    else if (id === 32 || roleNames.includes('post box')) directObjectRole = 'postbox'
    else if (roleNames.some((rn) => rn.includes('vending') || rn.includes('cera shop inventory'))) directObjectRole = 'vending'
    else if (
      id === 15 ||
      roleNames.some((rn) => rn.includes('board') || rn.includes('statue') || rn.includes('just a cake'))
    ) {
      directObjectRole = 'board'
    }

    return {
      id,
      path,
      name,
      fieldName,
      fieldAniPath,
      storageDiamondAniPath,
      smallFace,
      bigFace,
      popupFace,
      fieldWav,
      talkWav,
      farewellWav,
      roles,
      skillJobTags,
      hasQuest: PVF_QUEST_NPC_IDS.has(id) && directObjectRole === null,
      hasFavor,
      directObjectRole,
      questSpeech,
      dialogs,
    }
  }

  // ---- Town / Room .map Loader ----
  loadTownMap(village: number, area: number): Promise<LoadedTownMap> {
    const normV = this.towns.has(village) ? village : 1
    const town = this.towns.get(normV)!
    const areaDef = town.areas.find((a) => a.areaId === area) ?? town.areas[0]
    const key = `${normV}:${areaDef.areaId}`
    const hit = this.mapCache.get(key)
    if (hit) return hit

    const p = this.buildTownMap(town, areaDef)
    this.mapCache.set(key, p)
    return p
  }

  private async buildTownMap(town: TownDef, areaDef: TownAreaDef): Promise<LoadedTownMap> {
    const mapPath = areaDef.mapPath
    const txt = (await this.res.readPvfText(mapPath, true)) || ''

    let mapName = town.name
    let farScroll = 50
    let midScroll = 90
    let nearScroll = 110
    const rawTilPaths: string[] = []
    const rawExtTilPaths: string[] = []
    const anims: MapAnimPlacement[] = []
    const rawPoRows: Array<{ id: number; x: number; y: number; z: number }> = []
    const rawNpcRows: Array<{ id: number; flipLeft: boolean; x: number; y: number; z: number }> = []
    const portals: MapPortal[] = []
    const walkRects: WalkRect[] = []
    const sounds: string[] = []
    const pathgatePos: Array<[number, number]> = []
    const pvfMonsters: MapMonsterPlacement[] = []
    const rawSpecialPoRows: Array<{ id: number; x: number; y: number; z: number }> = []

    let sec = ''
    for (const rawLine of txt.split(/\r?\n/)) {
      const s = stripComments(rawLine)
      if (!s) continue
      const low = s.toLowerCase()

      if (low.startsWith('[') && low.includes(']')) {
        const endB = low.indexOf(']')
        const tag = low.slice(0, endB + 1)
        const rest = s.slice(endB + 1).trim()
        if (tag.startsWith('[/')) {
          sec = ''
          continue
        }
        if (tag === '[far sight scroll]') { farScroll = parseInt(rest, 10) || 50; continue }
        if (tag === '[middle sight scroll]') { midScroll = parseInt(rest, 10) || 90; continue }
        if (tag === '[near sight scroll]') { nearScroll = parseInt(rest, 10) || 110; continue }
        if (tag === '[map name]') {
          const mn = unquote(rest)
          if (mn && !mn.startsWith('<') && mn !== 'PVP无名') mapName = mn
          continue
        }
        if (
          tag === '[tile]' ||
          tag === '[extended tile]' ||
          tag === '[background animation]' ||
          tag === '[animation]' ||
          tag === '[passive object]' ||
          tag === '[special passive object]' ||
          tag === '[pathgate pos]' ||
          tag === '[monster]' ||
          tag === '[npc]' ||
          tag === '[town movable area]' ||
          tag === '[guild agit entrance info]' ||
          tag === '[virtual movable area]' ||
          tag === '[sound]'
        ) {
          sec = tag
          continue
        }
        sec = ''
        continue
      }

      if (sec === '[tile]') {
        const rel = unquote(s)
        if (rel) rawTilPaths.push(this.resolveMapSubPath(mapPath, rel))
      } else if (sec === '[extended tile]') {
        const rel = unquote(s)
        if (rel) rawExtTilPaths.push(this.resolveMapSubPath(mapPath, rel))
      } else if (sec === '[background animation]') {
        const m = s.match(/`([^`]+)`\s*`?\[([^\]]+)\]`?/)
        if (m) {
          const layer = this.normLayer(m[2])
          anims.push({
            aniPath: this.resolveMapSubPath(mapPath, m[1]),
            layer,
            x: 0,
            y: 0,
            z: 0,
            isBackground: true,
          })
        }
      } else if (sec === '[animation]') {
        const m = s.match(/`([^`]+)`\s*`?\[([^\]]+)\]`?\s*(-?\d+)\s+(-?\d+)(?:\s+(-?\d+))?/)
        if (m) {
          anims.push({
            aniPath: this.resolveMapSubPath(mapPath, m[1]),
            layer: this.normLayer(m[2]),
            x: parseInt(m[3], 10),
            y: parseInt(m[4], 10),
            z: m[5] ? parseInt(m[5], 10) : 0,
          })
        }
      } else if (sec === '[passive object]') {
        const nums = s.split(/\s+/).map((v) => parseInt(v, 10))
        if (nums.length >= 3 && !Number.isNaN(nums[0])) {
          rawPoRows.push({ id: nums[0], x: nums[1], y: nums[2], z: nums[3] || 0 })
        }
      } else if (sec === '[special passive object]') {
        if (!s.startsWith('`') && !s.startsWith('[')) {
          const nums = s.split(/\s+/).map((v) => parseInt(v, 10))
          if (nums.length >= 3 && !Number.isNaN(nums[0]) && nums[0] > 10) {
            rawSpecialPoRows.push({ id: nums[0], x: nums[1], y: nums[2], z: nums[3] || 0 })
          }
        }
      } else if (sec === '[pathgate pos]') {
        const nums = s.split(/\s+/).map((v) => parseInt(v, 10)).filter((v) => !Number.isNaN(v))
        if (nums.length >= 2 && pathgatePos.length < 4) {
          pathgatePos.push([nums[0], nums[1]])
        }
      } else if (sec === '[monster]') {
        const nums = s.split(/\s+/).map((v) => parseInt(v, 10))
        if (nums.length >= 5 && !Number.isNaN(nums[0]) && nums[0] > 0) {
          pvfMonsters.push({
            mobId: nums[0],
            champType: Number.isNaN(nums[2]) ? 0 : nums[2],
            x: nums[3],
            y: nums[4],
            z: Number.isNaN(nums[5]) ? 0 : nums[5],
            isBoss: low.includes('[boss]'),
          })
        }
      } else if (sec === '[npc]') {
        const m = s.match(/^(\d+)\s+`?\[([^\]]+)\]`?\s+(-?\d+)\s+(-?\d+)(?:\s+(-?\d+))?/)
        if (m) {
          rawNpcRows.push({
            id: parseInt(m[1], 10),
            flipLeft: m[2].toLowerCase() === 'left',
            x: parseInt(m[3], 10),
            y: parseInt(m[4], 10),
            z: m[5] ? parseInt(m[5], 10) : 0,
          })
        }
      } else if (sec === '[town movable area]' || sec === '[guild agit entrance info]') {
        const nums = s.split(/\s+/).map((v) => parseInt(v, 10)).filter((v) => !Number.isNaN(v))
        if (nums.length >= 6) {
          const dup = portals.some(
            (p) => p.x === nums[0] && p.y === nums[1] && p.targetVillage === nums[4] && p.targetArea === nums[5],
          )
          if (!dup) {
            portals.push({
              x: nums[0],
              y: nums[1],
              w: nums[2],
              h: nums[3],
              targetVillage: nums[4],
              targetArea: nums[5],
            })
          }
        }
      } else if (sec === '[virtual movable area]') {
        const nums = s.split(/\s+/).map((v) => parseInt(v, 10)).filter((v) => !Number.isNaN(v))
        if (nums.length >= 4) {
          walkRects.push({ x: nums[0], y: nums[1], w: nums[2], h: nums[3] })
        }
      } else if (sec === '[sound]') {
        const tag = unquote(s)
        if (tag) sounds.push(tag)
      }
    }

    // Batch-read all .til scripts & passiveobject .obj scripts
    const uniqueTils = Array.from(new Set([...rawTilPaths, ...rawExtTilPaths]))
    const allPoIds = Array.from(new Set([...rawPoRows.map((r) => r.id), ...rawSpecialPoRows.map((r) => r.id)]))
    const poPathsToLoad = Array.from(new Set(allPoIds.map((id) => this.passivePaths.get(id)).filter(Boolean) as string[]))
    const [tilTexts, poTexts, npcDefsList] = await Promise.all([
      this.res.readPvfTexts(uniqueTils, false),
      this.res.readPvfTexts(poPathsToLoad, false),
      Promise.all(rawNpcRows.map((r) => this.getNpc(r.id))),
    ])

    // Parse all [IMAGE] layers in each .til + count [pass type] rows of basic [tile] & [extended tile]
    // (Standard: basic=30*12=360px, ext=10*12=120px; StormPass: basic=20*12=240px; Ghent warfare: ext=30*12=360px; Lufthafen platform: basic=40*12=480px!)
    const countTilPassRows = (tilPath: string, fallback: number): number => {
      const t = tilTexts.get(tilPath) || ''
      let rows = 0
      for (const rawL of t.split(/\r?\n/)) {
        const cleanL = stripComments(rawL)
        if (cleanL && cleanL[0] >= '0' && cleanL[0] <= '9') rows++
      }
      return rows >= 5 && rows <= 80 ? rows : fallback
    }
    const basicPassRows = rawTilPaths.length > 0 ? countTilPassRows(rawTilPaths[0], 30) : 30
    const extPassRows = rawExtTilPaths.length > 0 ? countTilPassRows(rawExtTilPaths[0], 10) : 10

    const parseTilRef = (tilPath: string): MapTileRef => {
      const t = tilTexts.get(tilPath) || ''
      const layers: MapTileLayer[] = []
      const re = /\[image\]\s*`([^`]*)`\s*(\d+)?/gi
      let m: RegExpExecArray | null
      while ((m = re.exec(t)) !== null) {
        const rawImg = m[1].trim()
        if (!rawImg || rawImg.toLowerCase().includes('dummy')) continue
        layers.push({
          imgPath: normalizeImgPath(rawImg),
          frameIndex: m[2] ? parseInt(m[2], 10) : 0,
        })
      }
      return { layers }
    }

    const tiles = rawTilPaths.map(parseTilRef)
    const extTiles = rawExtTilPaths.map(parseTilRef)

    // Passive objects with [basic motion]:
    // - In dungeon rooms (town.village === 0), breakableobject/*.obj & [special passive object] become interactive destructibles!
    // - Non-breakable obstacle/decor POs remain standard map animations.
    const breakables: MapBreakableDef[] = []
    const parseBreakableRow = (po: { id: number; x: number; y: number; z: number }): boolean => {
      const pp = this.passivePaths.get(po.id)
      if (!pp || !pp.includes('breakableobject/')) return false
      const ptxt = poTexts.get(pp)
      if (!ptxt) return false
      const bm = ptxt.match(/\[basic motion\]\s*`([^`]*)`/i)
      if (!bm || !bm[1].trim()) return false
      const basicAni = resolveRelativePvfPath(pp, bm[1])
      const etcBlock = ptxt.match(/\[etc motion\]([\s\S]*?)\[\/etc motion\]/i)
      const etcAnis: string[] = []
      if (etcBlock) {
        for (const m of etcBlock[1].matchAll(/`([^`]+\.ani)`/gi)) {
          etcAnis.push(resolveRelativePvfPath(pp, m[1]))
        }
      }
      const wm = ptxt.match(/\[width\]\s*(\d+)\s+(\d+)/i)
      const widthX = wm ? Math.max(20, parseInt(wm[1], 10)) : 44
      const widthY = wm ? Math.max(14, parseInt(wm[2], 10)) : 20
      const canDestroy = !pp.includes('actiontree')
      let hitWav = ''
      let destroyWav = ''
      const strBlock = ptxt.match(/\[string data\]([\s\S]*?)\[\/string data\]/i)
      if (strBlock) {
        const wavs = Array.from(strBlock[1].matchAll(/`([A-Z0-9_]{3,})`/g)).map((m) => m[1])
        hitWav = wavs[0] || ''
        destroyWav = wavs[1] || wavs[0] || ''
      }
      breakables.push({
        poId: po.id,
        x: po.x,
        y: po.y,
        z: po.z,
        widthX,
        widthY,
        hp: canDestroy ? 1 : 999999,
        canDestroy,
        basicAni,
        hitAni: etcAnis[0] || basicAni,
        destroyAni: etcAnis[0] || '',
        hitWav,
        destroyWav,
      })
      return true
    }

    for (const spo of rawSpecialPoRows) {
      parseBreakableRow(spo)
    }
    for (const po of rawPoRows) {
      if (town.village === 0 && parseBreakableRow(po)) continue
      const pp = this.passivePaths.get(po.id)
      if (!pp) continue
      const ptxt = poTexts.get(pp)
      if (!ptxt) continue
      const bm = ptxt.match(/\[basic motion\]\s*`([^`]+)`/i)
      if (bm) {
        const lm = ptxt.match(/\[layer\]\s*`?\[([^\]]+)\]`?/i)
        anims.push({
          aniPath: resolveRelativePvfPath(pp, bm[1]),
          layer: lm ? this.normLayer(lm[1]) : 'normal',
          x: po.x,
          y: po.y,
          z: po.z,
        })
      }
    }

    const npcs: MapNpcPlacement[] = []
    for (let i = 0; i < rawNpcRows.length; i++) {
      const row = rawNpcRows[i]
      const def = npcDefsList[i]
      if (def) {
        npcs.push({ npcId: row.id, flipLeft: row.flipLeft, x: row.x, y: row.y, z: row.z, def })
      }
    }

    // Batch-load all .ani files for this map + breakables + its NPCs + town title .ani!
    const aniPathsToLoad = new Set<string>()
    for (const a of anims) if (a.aniPath) aniPathsToLoad.add(a.aniPath)
    for (const b of breakables) {
      if (b.basicAni) aniPathsToLoad.add(b.basicAni)
      if (b.hitAni) aniPathsToLoad.add(b.hitAni)
      if (b.destroyAni) aniPathsToLoad.add(b.destroyAni)
    }
    for (const n of npcs) {
      if (n.def.fieldAniPath) aniPathsToLoad.add(n.def.fieldAniPath)
      if (n.def.storageDiamondAniPath) aniPathsToLoad.add(n.def.storageDiamondAniPath)
    }
    if (town.enteringTitleAni) aniPathsToLoad.add(town.enteringTitleAni)
    const loadedAnis = await this.res.readAnis(Array.from(aniPathsToLoad))

    // Trigger parallel pre-fetch of all .img sheets referenced by tiles & map/NPC .anis
    const imgsToLoad = new Set<string>()
    for (const tr of tiles) for (const ly of tr.layers) if (ly.imgPath) imgsToLoad.add(ly.imgPath)
    for (const tr of extTiles) for (const ly of tr.layers) if (ly.imgPath) imgsToLoad.add(ly.imgPath)
    for (const ad of loadedAnis.values()) {
      for (const im of ad.images) if (im && !im.includes('%')) imgsToLoad.add(normalizeImgPath(im))
    }
    await Promise.all(Array.from(imgsToLoad).map((im) => this.res.loadImg(im)))

    // Compute exact map dimensions in DNF world coordinates:
    // Non-gate maps strictly span [0 .. cols * 224] horizontally and [-120 .. basicEndY + extRows * extRowHeight] vertically!
    // Never inflate width/maxY past the tile grid via walkRects, otherwise the camera scrolls into black void past the tiles!
    const cols = Math.max(1, tiles.length)
    let width = cols * 224
    const extRows = extTiles.length > 0 ? Math.ceil(extTiles.length / cols) : 0
    const basicEndY = basicPassRows * 12
    const extRowHeight = extPassRows * 12
    const minY = -120
    let maxY = basicEndY + extRows * extRowHeight

    // Derive exact walkable floor rectangle from PVF .til [pass type] 0-rows when [virtual movable area] is absent (all dungeon rooms!)
    if (walkRects.length === 0 && rawTilPaths.length > 0) {
      let firstZero = -1
      let lastZero = -1
      let rIdx = 0
      const t0 = tilTexts.get(rawTilPaths[0]) || ''
      for (const rawL of t0.split(/\r?\n/)) {
        const cleanL = stripComments(rawL)
        if (cleanL && cleanL[0] >= '0' && cleanL[0] <= '9') {
          if (/\b0\b/.test(cleanL)) {
            if (firstZero < 0) firstZero = rIdx
            lastZero = rIdx
          }
          rIdx++
        }
      }
      let extraBottomY = 0
      if (rawExtTilPaths.length > 0) {
        for (let er = 0; er < extRows; er++) {
          const etPath = rawExtTilPaths[er * cols]
          const etTxt = etPath ? tilTexts.get(etPath) || '' : ''
          let erIdx = 0
          for (const rawL of etTxt.split(/\r?\n/)) {
            const cleanL = stripComments(rawL)
            if (cleanL && cleanL[0] >= '0' && cleanL[0] <= '9') {
              if (/\b0\b/.test(cleanL)) {
                extraBottomY = Math.max(extraBottomY, basicEndY + er * extRowHeight + (erIdx + 1) * 12)
              }
              erIdx++
            }
          }
        }
      }
      const wy0 = firstZero >= 0 ? firstZero * 12 : Math.round(basicEndY * 0.42)
      const wy1 = Math.max(extraBottomY, lastZero >= 0 ? (lastZero + 1) * 12 : basicEndY - 12)
      walkRects.push({
        x: 16,
        y: wy0,
        w: Math.max(120, width - 32),
        h: Math.max(60, wy1 - wy0),
      })
    }

    if (tiles.length === 0) {
      for (const wr of walkRects) {
        width = Math.max(width, wr.x + wr.w)
        maxY = Math.max(maxY, wr.y + wr.h)
      }
    }
    // Gate rooms (Seria's Room) use dummy tiles and GateBack.ani (954px wide, worldY -120..360)
    if (areaDef.areaType === 'gate') {
      width = 954
      maxY = 360
    }
    width = Math.max(640, width)
    const height = Math.max(480, maxY - minY)

    if (areaDef.areaType === 'gate') {
      mapName = `${town.name} · 赛丽亚房间`
    } else if (mapName === town.name || mapName === 'PVP无名') {
      const stem = mapPath.split('/').pop()?.replace(/\.map$/i, '').toLowerCase() ?? ''
      const suffix = this.friendlyAreaSuffix(stem, areaDef.areaType)
      mapName = suffix ? `${town.name} · ${suffix}` : town.name
    }

    return {
      village: town.village,
      area: areaDef.areaId,
      townName: town.name,
      mapName,
      mapPath,
      areaType: areaDef.areaType,
      cols,
      width,
      height,
      basicEndY,
      extRowHeight,
      minY,
      maxY,
      farScroll,
      midScroll,
      nearScroll,
      tiles,
      extTiles,
      anims,
      npcs,
      portals,
      walkRects,
      sounds,
      pathgatePos,
      pvfMonsters,
      breakables,
    }
  }

  private friendlyAreaSuffix(stem: string, areaType: string): string {
    if (areaType === 'dungeon gate') return '地下城入口'
    if (stem.includes('pub')) return '月光酒馆'
    if (stem.includes('city')) return '市政厅街'
    if (stem.includes('auction')) return '赫顿玛尔广场'
    if (stem.includes('ura2') || stem.includes('oldcity')) return '旧街区'
    if (stem.includes('ura')) return '后街'
    if (stem.includes('magic')) return '魔法师公会路'
    if (stem.includes('dead')) return '暗黑城入口大道'
    if (stem.includes('workshop')) return '皇宫外围工坊街'
    if (stem.includes('market')) return '海港集市'
    if (stem.includes('platform')) return '海上列车站台'
    if (stem.includes('guildagit')) return '公会大厅内部'
    return ''
  }

  private resolveMapSubPath(mapPath: string, rel: string): string {
    const clean = rel.trim().replace(/^`|`$/g, '').replace(/\\/g, '/')
    if (clean.toLowerCase().startsWith('map/')) return normalizePvfPath(clean)
    return resolveRelativePvfPath(mapPath, clean)
  }

  private normLayer(raw: string): MapAnimPlacement['layer'] {
    const s = raw.toLowerCase().trim()
    if (s === 'distantback') return 'distantback'
    if (s === 'middleback') return 'middleback'
    if (s === 'closeback') return 'closeback'
    if (s === 'bottom') return 'bottom'
    if (s === 'close') return 'close'
    return 'normal'
  }

  /** Compute authentic reciprocal spawn point in dstMap when walking from (srcV, srcA) -> (dstV, dstA). */
  computePortalSpawn(dstMap: LoadedTownMap, srcV: number, srcA: number): { x: number; y: number; dir: number } {
    const town = this.towns.get(dstMap.village)
    const areaDef = town?.areas.find((a) => a.areaId === dstMap.area)

    // Look for reciprocal portal in dstMap pointing back to (srcV, srcA)
    const recip = dstMap.portals.find((p) => p.targetVillage === srcV && p.targetArea === srcA)
    if (recip) {
      const pcx = recip.x + recip.w * 0.5
      const pcy = recip.y + recip.h * 0.5
      let sx = pcx
      let sy = pcy
      let dir = 5 // right

      if (recip.w > recip.h * 1.4) {
        // Horizontal doorway (top wall or bottom exit)
        // Step inside walkable floor away from the doorway trigger rect!
        const tryDown = this.clampToWalkable(dstMap, pcx, recip.y + recip.h + 26)
        const tryUp = this.clampToWalkable(dstMap, pcx, recip.y - 26)
        const dDown = Math.hypot(tryDown.x - pcx, tryDown.y - (recip.y + recip.h + 26))
        const dUp = Math.hypot(tryUp.x - pcx, tryUp.y - (recip.y - 26))
        if (dDown <= dUp && !this.hitsPortal(recip, tryDown.x, tryDown.y)) {
          sx = tryDown.x; sy = tryDown.y
        } else {
          sx = tryUp.x; sy = tryUp.y
        }
      } else {
        // Left or right border portal
        if (pcx < dstMap.width * 0.5) {
          sx = recip.x + recip.w + 38
          dir = 5
        } else {
          sx = recip.x - 38
          dir = 3
        }
        const cl = this.clampToWalkable(dstMap, sx, pcy)
        sx = cl.x; sy = cl.y
      }
      return { x: Math.round(sx), y: Math.round(sy), dir }
    }

    if (areaDef?.areaType === 'gate') {
      return { x: areaDef.gateSpawnX, y: areaDef.gateSpawnY, dir: 5 }
    }
    if (dstMap.walkRects.length > 0) {
      const w0 = dstMap.walkRects[0]
      return { x: Math.round(w0.x + Math.min(180, w0.w * 0.5)), y: Math.round(w0.y + w0.h * 0.5), dir: 5 }
    }
    return { x: 474, y: 234, dir: 5 }
  }

  private hitsPortal(p: MapPortal, x: number, y: number): boolean {
    return x >= p.x - 4 && x <= p.x + p.w + 4 && y >= p.y - 4 && y <= p.y + p.h + 4
  }

  isWalkable(map: LoadedTownMap, x: number, y: number): boolean {
    if (map.walkRects.length === 0) {
      return x >= 20 && x <= map.width - 20 && y >= 140 && y <= map.maxY - 12
    }
    for (const r of map.walkRects) {
      if (x >= r.x && x <= r.x + r.w && y >= r.y && y <= r.y + r.h) return true
    }
    return false
  }

  clampToWalkable(map: LoadedTownMap, x: number, y: number): { x: number; y: number } {
    if (this.isWalkable(map, x, y) || map.walkRects.length === 0) {
      return {
        x: Math.max(16, Math.min(map.width - 16, x)),
        y: Math.max(130, Math.min(map.maxY - 10, y)),
      }
    }
    let bestX = x
    let bestY = y
    let bestDist = Infinity
    for (const r of map.walkRects) {
      const cx = Math.max(r.x + 2, Math.min(r.x + r.w - 2, x))
      const cy = Math.max(r.y + 2, Math.min(r.y + r.h - 2, y))
      const d = (cx - x) * (cx - x) + (cy - y) * (cy - y)
      if (d < bestDist) {
        bestDist = d
        bestX = cx
        bestY = cy
      }
    }
    return { x: bestX, y: bestY }
  }

  // ---- Equipment / Item / Skill Icon & Paperdoll Rig Builder ----
  async ensureEquipIndex(): Promise<Map<number, string>> {
    if (!this.equipPaths) this.equipPaths = await this.res.readLst('equipment/equipment.lst')
    return this.equipPaths
  }

  async ensureStackIndex(): Promise<Map<number, string>> {
    if (!this.stackPaths) this.stackPaths = await this.res.readLst('stackable/stackable.lst')
    return this.stackPaths
  }

  async ensureSkillIndex(job: number): Promise<Map<number, string>> {
    if (!this.skillLists.has(job)) {
      const skillLstFiles: Record<number, string> = {
        0: 'skill/swordmanskill.lst',
        1: 'skill/fighterskill.lst',
        2: 'skill/gunnerskill.lst',
        3: 'skill/mageskill.lst',
        4: 'skill/priestskill.lst',
        5: 'skill/atgunnerskill.lst',
        6: 'skill/thiefskill.lst',
        7: 'skill/atfighterskill.lst',
      }
      const lp = skillLstFiles[job] || 'skill/swordmanskill.lst'
      this.skillLists.set(job, await this.res.readLst(lp))
    }
    return this.skillLists.get(job)!
  }

  getItemIcon(itemId: number): Promise<IconRef | null> {
    const hit = this.itemIconCache.get(itemId)
    if (hit) return hit
    const p = (async (): Promise<IconRef | null> => {
      if (itemId <= 0) return null
      const [eqIdx, stkIdx] = await Promise.all([this.ensureEquipIndex(), this.ensureStackIndex()])
      const path = eqIdx.get(itemId) ?? stkIdx.get(itemId)
      if (!path) return null
      const txt = await this.res.readPvfText(path, true)
      if (!txt) return null
      let name = `#${itemId}`
      const nm = txt.match(/\[name\]\s*([^\r\n]+)/i)
      if (nm) name = unquote(stripComments(nm[1]))
      const ic = txt.match(/\[icon\]\s*`([^`]+)`\s*(\d+)/i)
      if (!ic) return null
      const img = normalizeImgPath(ic[1])
      await this.res.loadImg(img)
      return { img, frame: parseInt(ic[2], 10), name }
    })()
    this.itemIconCache.set(itemId, p)
    return p
  }

  getSkillIcon(job: number, skillId: number): Promise<IconRef | null> {
    const key = `${job}:${skillId}`
    const hit = this.skillIconCache.get(key)
    if (hit) return hit
    const p = (async (): Promise<IconRef | null> => {
      if (!this.skillLists.has(job)) {
        const skillLstFiles: Record<number, string> = {
          0: 'skill/swordmanskill.lst',
          1: 'skill/fighterskill.lst',
          2: 'skill/gunnerskill.lst',
          3: 'skill/mageskill.lst',
          4: 'skill/priestskill.lst',
          5: 'skill/atgunnerskill.lst',
          6: 'skill/thiefskill.lst',
          7: 'skill/atfighterskill.lst',
        }
        const lp = skillLstFiles[job] || 'skill/swordmanskill.lst'
        this.skillLists.set(job, await this.res.readLst(lp))
      }
      const m = this.skillLists.get(job)!
      const sp = m.get(skillId)
      if (!sp) return null
      const txt = await this.res.readPvfText(sp, true)
      if (!txt) return null
      let name = `Skill ${skillId}`
      const nm = txt.match(/\[name\]\s*([^\r\n]+)/i)
      if (nm) name = unquote(stripComments(nm[1]))
      const ic = txt.match(/\[icon\]\s*`([^`]+)`\s*(\d+)/i)
      if (!ic) return null
      const img = normalizeImgPath(ic[1])
      await this.res.loadImg(img)
      return { img, frame: parseInt(ic[2], 10), name }
    })()
    this.skillIconCache.set(key, p)
    return p
  }

  getPaperdollRig(job: number, worn: WornEquipEntry[], showWeapon: boolean, growType = 0): Promise<PaperdollRig> {
    const sortedWorn = [...worn].sort((a, b) => a.slot - b.slot)
    const key = `${job}:${growType}|${showWeapon ? 1 : 0}|` + sortedWorn.map((w) => `${w.slot}:${w.itemId}`).join(',')
    const hit = this.rigCache.get(key)
    if (hit) return hit
    const p = this.buildPaperdollRig(key, job, growType, sortedWorn, showWeapon)
    this.rigCache.set(key, p)
    return p
  }

  private async buildPaperdollRig(
    key: string,
    job: number,
    growType: number,
    worn: WornEquipEntry[],
    showWeapon: boolean,
  ): Promise<PaperdollRig> {
    const cfg = JOB_CONFIG[job] ?? JOB_CONFIG[0]
    const meta = this.jobs.get(job)
    const eqIdx = await this.ensureEquipIndex()

    // Collect .equ files to inspect: worn items + default avatar parts + default weapon + subclass growtype effect
    const avatarSub = cfg.isAt ? 'at_avatar' : 'avatar'
    const defaultPaths: string[] = []
    for (const part of AVATAR_DEFAULT_PARTS) {
      defaultPaths.push(`${cfg.equipDir}/${avatarSub}/${part}/a${part}_default.equ`)
    }
    if (showWeapon) defaultPaths.push(cfg.defaultWeapon)
    const growEquPath = GROWTYPE_EQU_BY_JOB[job]?.[growType]

    const wornPaths: Array<{ entry: WornEquipEntry; path: string }> = []
    for (const w of worn) {
      const p = eqIdx.get(w.itemId)
      if (p) wornPaths.push({ entry: w, path: p })
    }

    const toRead = [...defaultPaths, ...wornPaths.map((x) => x.path)]
    if (growEquPath) toRead.push(growEquPath)
    const texts = await this.res.readPvfTexts(toRead, true)

    interface ParsedEquVisual {
      equPath: string
      name: string
      equipType: string
      varA: number
      varB: number
      layers: Array<{ order: number; subDir: string }>
    }

    const targetJobTag = meta?.tag || ''
    const parseEqu = (equPath: string, txt: string): ParsedEquVisual => {
      let name = ''
      let equipType = ''
      let varA = 0
      let varB = 0
      const layers: Array<{ order: number; subDir: string }> = []
      let activeJobMatch = true

      for (const raw of txt.split(/\r?\n/)) {
        const s = stripComments(raw)
        if (!s) continue
        const low = s.toLowerCase()
        if (low.startsWith('[name]')) {
          name = unquote(s.slice(6))
        } else if (low.startsWith('[equipment type]')) {
          const m = s.slice(16).match(/`?\[([^\]]+)\]`?/)
          if (m) equipType = m[1].toLowerCase()
        } else if (low.startsWith('[animation job]')) {
          const m = s.slice(15).match(/`?\[([^\]]+)\]`?/)
          if (m && targetJobTag) {
            activeJobMatch = m[1].toLowerCase() === targetJobTag.toLowerCase()
          }
        } else if (activeJobMatch && low.startsWith('[variation]')) {
          const nums = s.slice(11).trim().split(/\s+/).map(Number)
          varA = nums[0] || 0
          varB = nums[1] || 0
        } else if (activeJobMatch && low.startsWith('[layer variation]')) {
          const m = s.slice(17).trim().match(/^(\d+)\s+`?([^`\s"]+)`?/)
          if (m) {
            layers.push({ order: parseInt(m[1], 10), subDir: m[2] })
          }
        }
      }
      return { equPath, name, equipType, varA, varB, layers }
    }

    // Part bucket map: avatar parts override defaults; weapon overrides default weapon
    const activeByPart = new Map<string, ParsedEquVisual>()
    let titleName = ''

    const mapEquipTypeToBucket = (et: string): string | null => {
      if (et.includes('hair avatar')) return 'hair'
      if (et.includes('hat avatar')) return 'cap'
      if (et.includes('face avatar')) return 'face'
      if (et.includes('breast avatar')) return 'neck'
      if (et.includes('coat avatar')) return 'coat'
      if (et.includes('pants avatar')) return 'pants'
      if (et.includes('waist avatar')) return 'belt'
      if (et.includes('shoes avatar')) return 'shoes'
      if (et.includes('skin avatar')) return 'skin'
      if (et === 'weapon') return showWeapon ? 'weapon' : null
      if (et.includes('title')) return 'title'
      return null
    }

    // 1. Seed defaults
    for (const dp of defaultPaths) {
      const t = texts.get(dp)
      if (!t) continue
      const parsed = parseEqu(dp, t)
      const bucket = mapEquipTypeToBucket(parsed.equipType)
      if (bucket && bucket !== 'title') activeByPart.set(bucket, parsed)
    }

    // 2. Apply worn overrides
    for (const { path } of wornPaths) {
      const t = texts.get(path)
      if (!t) continue
      const parsed = parseEqu(path, t)
      const bucket = mapEquipTypeToBucket(parsed.equipType)
      if (bucket === 'title') {
        if (parsed.name && !parsed.name.startsWith('<')) titleName = parsed.name
      } else if (bucket) {
        activeByPart.set(bucket, parsed)
      }
    }

    // 2.5. Apply subclass visual effect layers (e.g. Launcher heavy cannon pack, Berserker blood arm, Asura runes)
    if (growEquPath) {
      const gt = texts.get(growEquPath)
      if (gt) {
        const parsedGrow = parseEqu(growEquPath, gt)
        if (parsedGrow.layers.length > 0) {
          activeByPart.set('growtype', parsedGrow)
        }
      }
    }

    // 3. Build concrete PaperdollLayer list (base skin body at order 1050 + all [layer variation]s)
    const skinEqu = activeByPart.get('skin')
    const skinA = skinEqu?.varA ?? 0
    const skinB = skinEqu?.varB ?? 0
    const weaponEqu = activeByPart.get('weapon')
    let weaponKey = ''
    if (weaponEqu) {
      const m = weaponEqu.equPath.match(/\/weapon\/([^/]+)\//i)
      if (m) weaponKey = m[1].toLowerCase()
    }

    const baseStems = ['stay', 'move', 'dash', 'rest', 'attack1', 'jump']
    const makeInitialAnis = (dir: string): Record<string, string> => ({
      stay: `${dir}/stay.ani`,
      move: `${dir}/move.ani`,
      dash: `${dir}/dash.ani`,
      rest: `${dir}/rest.ani`,
      attack: `${dir}/attack1.ani`,
      attack1: `${dir}/attack1.ani`,
      jump: `${dir}/jump.ani`,
    })

    const layers: PaperdollLayer[] = [
      {
        order: 1050,
        partType: 'body',
        layerDir: cfg.aniDir,
        varCode: skinA * 100 + skinB,
        varA: skinA,
        varB: skinB,
        anis: makeInitialAnis(cfg.aniDir),
      },
    ]

    for (const [bucket, eq] of activeByPart.entries()) {
      if (bucket === 'skin') continue
      const slash = eq.equPath.lastIndexOf('/')
      const baseDir = slash >= 0 ? eq.equPath.slice(0, slash) : ''
      for (const lv of eq.layers) {
        const layerDir = `${baseDir}/${lv.subDir}`.toLowerCase()
        layers.push({
          order: lv.order,
          partType: bucket,
          layerDir,
          varCode: eq.varA * 100 + eq.varB,
          varA: eq.varA,
          varB: eq.varB,
          anis: makeInitialAnis(layerDir),
        })
      }
    }

    layers.sort((a, b) => a.order - b.order)

    // Preload initial Stay/Move/Dash/Rest/Attack1/Jump .ani files and their resolved .img sprite sheets
    const aniList: string[] = []
    for (const l of layers) {
      for (const st of baseStems) aniList.push(l.anis[st])
    }
    const anisMap = await this.res.readAnis(aniList)
    const imgsToLoad = new Set<string>()
    for (const l of layers) {
      for (const st of baseStems) {
        const ad = anisMap.get(l.anis[st])
        if (!ad) continue
        for (const tpl of ad.images) {
          imgsToLoad.add(formatAniImageTemplate(tpl, l.varA, l.varB))
        }
      }
    }
    await Promise.all(Array.from(imgsToLoad).map((im) => this.res.loadImg(im)))

    const rig: PaperdollRig = {
      key,
      job,
      titleName,
      weaponKey,
      layers,
      loadedMotions: new Set([...baseStems, 'attack']),
      readyMotions: new Set([...baseStems, 'attack']),
    }

    if (showWeapon) {
      void this.preloadCombatMotions(rig)
    }
    return rig
  }

  /** Lazily or eagerly load any PVF motion stem (e.g. `subweaponfrontrapid2`, `aerialknee`, `extrudercharge`) across all paperdoll layers. */
  async ensurePaperdollMotion(rig: PaperdollRig, motion: string): Promise<void> {
    const stem = (motion === 'attack' ? 'attack1' : motion).toLowerCase().replace(/\.ani$/i, '')
    if (!stem || rig.loadedMotions.has(stem)) return
    rig.loadedMotions.add(stem)
    rig.loadedMotions.add(motion)

    const aniPaths: string[] = []
    for (const l of rig.layers) {
      const p = `${l.layerDir}/${stem}.ani`
      l.anis[stem] = p
      l.anis[motion] = p
      aniPaths.push(p)
    }
    const anisMap = await this.res.readAnis(aniPaths)
    const imgsToLoad = new Set<string>()
    for (const l of rig.layers) {
      const ad = anisMap.get(l.anis[stem])
      if (!ad) continue
      for (const tpl of ad.images) {
        imgsToLoad.add(formatAniImageTemplate(tpl, l.varA, l.varB))
      }
    }
    if (imgsToLoad.size > 0) {
      await Promise.all(Array.from(imgsToLoad).map((im) => this.res.loadImg(im)))
    }
    rig.readyMotions.add(stem)
    rig.readyMotions.add(motion)
  }

  private async preloadCombatMotions(rig: PaperdollRig): Promise<void> {
    const stems =
      rig.job === 2 || rig.job === 5
        ? [
            'attack2',
            'attack1shootup',
            'attack1shootdown',
            'attack2shootup',
            'attack2shootdown',
            'dashattack',
            'jumpattack',
            'buff',
            'throw1',
            'throw2',
            'damage1',
            'damage2',
            'down',
            'aerialknee',
            'fastknee',
            'trytread',
            'treadshoot',
            'windmillroll',
            'windmillstand',
            'subweaponfrontonce1',
            'subweaponfrontonce2',
            'subweaponfrontrapid1',
            'subweaponfrontrapid2',
            'subweaponuponce1',
            'subweaponuponce2',
            'subweaponuprapid1',
            'subweaponuprapid2',
            'extruderready',
            'extrudercharge',
            'extrudershoot',
          ]
        : ['attack2', 'attack3', 'dashattack', 'jumpattack', 'buff', 'damage1', 'down']
    await Promise.all(stems.map((s) => this.ensurePaperdollMotion(rig, s)))
  }

  // ---- Generic PVF .ani & Paperdoll Drawing Helpers ----
  drawAniAt(
    renderer: GL2SpriteRenderer,
    aniPath: string,
    worldX: number,
    worldY: number,
    elapsedMs: number,
    flipX = false,
    varA = 0,
    varB = 0,
    alphaMul = 1,
  ): { topY: number; drawn: boolean } {
    const ani = this.res.getCachedAni(aniPath)
    if (!ani) return { topY: worldY - 90, drawn: false }
    const sampled = sampleAniFrame(ani, elapsedMs)
    if (!sampled) return { topY: worldY - 90, drawn: false }
    const f = sampled.frame
    if (f.imageIndex < 0 || f.imageIndex >= ani.images.length) return { topY: worldY - 90, drawn: false }

    const imgPath = formatAniImageTemplate(ani.images[f.imageIndex], varA, varB)
    const sheet = this.res.ensureImg(imgPath)
    const spr: GpuSpriteFrame | null | undefined = sheet?.frames[f.spriteIndex]
    if (!spr) return { topY: worldY - 90, drawn: false }

    const blend = f.graphicEffect === 1 || f.graphicEffect === 2 ? BlendMode.Additive : BlendMode.Normal
    const r = f.r / 255
    const g = f.g / 255
    const b = f.b / 255
    const a = (f.a / 255) * alphaMul
    const effFlipX = flipX !== f.flipH
    const offX = f.posX + spr.keyX
    const offY = f.posY + spr.keyY

    if (Math.abs(f.rotation) > 0.001 || Math.abs(f.scaleX - 1) > 0.001 || Math.abs(f.scaleY - 1) > 0.001) {
      const sx = flipX ? -f.scaleX : f.scaleX
      renderer.drawSpriteRotated(
        spr.gpu, spr.sx, spr.sy, spr.w, spr.h,
        worldX, worldY, offX, offY, sx, f.scaleY,
        flipX ? -f.rotation : f.rotation,
        f.flipH, f.flipV, r, g, b, a, blend,
      )
      return { topY: worldY + offY * Math.abs(f.scaleY), drawn: true }
    }

    const dx = effFlipX ? worldX - offX - spr.w : worldX + offX
    const dy = worldY + offY
    renderer.drawSprite(spr.gpu, spr.sx, spr.sy, spr.w, spr.h, dx, dy, spr.w, spr.h, effFlipX, r, g, b, a, blend, f.flipV)
    return { topY: dy, drawn: true }
  }

  drawPaperdoll(
    renderer: GL2SpriteRenderer,
    rig: PaperdollRig,
    motion: PaperdollMotion,
    screenX: number,
    screenY: number,
    elapsedMs: number,
    flipX = false,
    zHeight = 0,
  ): number {
    renderer.drawShadow(screenX, screenY, 26, 9, 0.62)
    const drawY = Math.round(screenY - zHeight)
    const headHeightByJob: Record<number, number> = {
      0: 104, // 鬼剑士
      1: 110, // 格斗家
      2: 106, // 神枪手(男)
      3: 92,  // 魔法师
      4: 118, // 圣职者
      5: 108, // 神枪手(女)
      6: 100, // 暗夜使者
      7: 108, // 格斗家(男)
    }
    const steadyTopY = drawY - (headHeightByJob[rig.job] ?? 104)
    const stem = (motion === 'attack' ? 'attack1' : motion).toLowerCase()
    if (!rig.loadedMotions.has(stem)) {
      void this.ensurePaperdollMotion(rig, stem)
    }
    const motionIsReady = rig.readyMotions.has(stem)

    const bodyLayer = rig.layers.find((l) => l.partType === 'body') ?? rig.layers[0]
    const bodyAniPath = bodyLayer ? (bodyLayer.anis[stem] ?? `${bodyLayer.layerDir}/${stem}.ani`) : ''
    const bodyAni = bodyLayer
      ? this.res.getCachedAni(bodyAniPath) ?? this.res.getCachedAni(bodyLayer.anis.stay)
      : undefined
    const bodySample = bodyAni ? sampleAniFrame(bodyAni, elapsedMs) : null
    const syncedFrameIdx = bodySample?.frameIdx ?? 0

    for (const layer of rig.layers) {
      const targetPath = layer.anis[stem] ?? `${layer.layerDir}/${stem}.ani`
      const directAni = this.res.getCachedAni(targetPath)
      const ani =
        directAni ??
        (stem === 'dash' ? this.res.getCachedAni(layer.anis.move) : undefined) ??
        (!motionIsReady ? this.res.getCachedAni(layer.anis.stay) : undefined)
      if (!ani || !ani.frames.length) continue
      const f = ani.frames[Math.min(syncedFrameIdx, ani.frames.length - 1)]
      if (f.imageIndex < 0 || f.imageIndex >= ani.images.length) continue
      const imgPath = formatAniImageTemplate(ani.images[f.imageIndex], layer.varA, layer.varB)
      const sheet = this.res.ensureImg(imgPath)
      const spr = sheet?.frames[f.spriteIndex]
      if (!spr) continue

      const effFlipX = flipX !== f.flipH
      const offX = f.posX + spr.keyX
      const offY = f.posY + spr.keyY
      const blend = f.graphicEffect === 1 || f.graphicEffect === 2 ? BlendMode.Additive : BlendMode.Normal

      if (Math.abs(f.rotation) > 0.001 || Math.abs(f.scaleX - 1) > 0.001 || Math.abs(f.scaleY - 1) > 0.001) {
        const sx = flipX ? -f.scaleX : f.scaleX
        renderer.drawSpriteRotated(
          spr.gpu, spr.sx, spr.sy, spr.w, spr.h,
          screenX, drawY, offX, offY, sx, f.scaleY,
          flipX ? -f.rotation : f.rotation,
          f.flipH, f.flipV, f.r / 255, f.g / 255, f.b / 255, f.a / 255, blend,
        )
        continue
      }

      const dx = effFlipX ? screenX - offX - spr.w : screenX + offX
      const dy = drawY + offY
      renderer.drawSprite(
        spr.gpu, spr.sx, spr.sy, spr.w, spr.h,
        dx, dy, spr.w, spr.h,
        effFlipX, f.r / 255, f.g / 255, f.b / 255, f.a / 255, blend, f.flipV,
      )
    }
    return steadyTopY
  }

  // ============================================================================
  // PVF-Driven N-Key Town Map (`region/minimap/arad.mm`, `heaven.mm`, `warfare.mm`)
  // ============================================================================
  loadTownMapSheet(key: 'arad' | 'heaven' | 'warfare'): Promise<TownMapSheetDef> {
    const hit = this.townMapSheetCache.get(key)
    if (hit) return hit
    const p = (async (): Promise<TownMapSheetDef> => {
      const mmPath = `region/minimap/${key}.mm`
      const txt = (await this.res.readPvfText(mmPath, true)) || ''
      let mapImg = 'interface/minimap_minimap_town.img'
      let mapFrame = key === 'heaven' ? 21 : key === 'warfare' ? 23 : 0
      let bgImg = 'interface/minimap_minimap_town.img'
      let bgFrame = 11
      const areas: TownMapAreaNode[] = []
      const worlds: TownMapWorldMarker[] = []

      const lines = txt.split(/\r?\n/).map(stripComments).filter(Boolean)
      let inTown = false
      let curVillage = 0
      let inArea = false
      let curArea: TownMapAreaNode | null = null
      let inWorld = false
      let curWorld: TownMapWorldMarker | null = null

      for (const ln of lines) {
        const low = ln.toLowerCase()
        if (low.startsWith('[map]')) {
          const m = ln.match(/`([^`]+)`\s*(\d+)/)
          if (m) { mapImg = normalizeImgPath(m[1]); mapFrame = parseInt(m[2], 10) }
        } else if (low.startsWith('[background]')) {
          const m = ln.match(/`([^`]+)`\s*(\d+)/)
          if (m) { bgImg = normalizeImgPath(m[1]); bgFrame = parseInt(m[2], 10) }
        } else if (low === '[town]') {
          inTown = true; curVillage = 0
        } else if (low === '[/town]') {
          inTown = false; inArea = false; curArea = null
        } else if (inTown && low === '[area]') {
          inArea = true
          curArea = {
            village: curVillage,
            area: 0,
            type: 0,
            realRect: [0, 150, 900, 350],
            projRect: [200, 200, 250, 230],
            npcs: [],
          }
        } else if (inTown && low === '[/area]') {
          if (curArea) areas.push(curArea)
          inArea = false; curArea = null
        } else if (inTown && !inArea && low.startsWith('[index]')) {
          curVillage = parseInt(ln.slice(7).trim(), 10) || 0
        } else if (inArea && curArea) {
          if (low.startsWith('[index]')) curArea.area = parseInt(ln.slice(7).trim(), 10) || 0
          else if (low.startsWith('[type]')) curArea.type = parseInt(ln.slice(6).trim(), 10) || 0
          else if (low.startsWith('[real rect]')) {
            const ns = ln.slice(11).trim().split(/\s+/).map(Number)
            if (ns.length >= 4) curArea.realRect = [ns[0], ns[1], ns[2], ns[3]]
          } else if (low.startsWith('[project rect]')) {
            const ns = ln.slice(14).trim().split(/\s+/).map(Number)
            if (ns.length >= 4) curArea.projRect = [ns[0], ns[1], ns[2], ns[3]]
          } else if (low.startsWith('[npc]')) {
            const ns = ln.slice(5).trim().split(/\s+/).map(Number)
            if (ns.length >= 3 && ns[0] > 0) {
              curArea.npcs.push({ npcId: ns[0], wx: ns[1], wy: ns[2] })
              void this.getNpc(ns[0])
            }
          }
        } else if (low === '[world]') {
          inWorld = true
          curWorld = { worldId: 0, minLv: 1, maxLv: 60, x: 0, y: 0 }
        } else if (low === '[/world]') {
          if (curWorld && curWorld.worldId > 0) worlds.push(curWorld)
          inWorld = false; curWorld = null
        } else if (inWorld && curWorld) {
          if (low.startsWith('[index]')) curWorld.worldId = parseInt(ln.slice(7).trim(), 10) || 0
          else if (low.startsWith('[level]')) {
            const ns = ln.slice(7).trim().split(/\s+/).map(Number)
            if (ns.length >= 2) { curWorld.minLv = ns[0]; curWorld.maxLv = ns[1] }
          } else if (low.startsWith('[point]')) {
            const ns = ln.slice(7).trim().split(/\s+/).map(Number)
            if (ns.length >= 2) { curWorld.x = ns[0]; curWorld.y = ns[1] }
          }
        }
      }

      await Promise.all([
        this.res.loadImg(mapImg),
        this.res.loadImg(bgImg),
        this.res.loadImg('interface/minimap_minimap_npc_icon.img'),
      ])
      return { key, mapImg, mapFrame, bgImg, bgFrame, areas, worlds }
    })()
    this.townMapSheetCache.set(key, p)
    return p
  }

  // ============================================================================
  // PVF Quest System (`quest/quest.lst` & `.qst`)
  // ============================================================================
  async ensureQuestIndex(): Promise<Map<number, string>> {
    if (!this.questPaths) this.questPaths = await this.res.readLst('quest/quest.lst')
    return this.questPaths
  }

  peekQuest(questId: number): PvfQuestDef | undefined {
    return this.questReady.get(questId)
  }

  async loadQuests(questIds: number[]): Promise<PvfQuestDef[]> {
    const qIdx = await this.ensureQuestIndex()
    const missingPaths: string[] = []
    for (const qid of questIds) {
      if (!this.questCache.has(qid)) {
        const qp = qIdx.get(qid)
        if (qp) missingPaths.push(qp)
      }
    }
    if (missingPaths.length > 0) {
      await this.res.readPvfTexts(missingPaths, true)
    }
    const res = await Promise.all(questIds.map((qid) => this.loadQuest(qid)))
    return res.filter((q): q is PvfQuestDef => q !== null)
  }

  loadQuest(questId: number): Promise<PvfQuestDef | null> {
    const hit = this.questCache.get(questId)
    if (hit) return hit
    const p = (async (): Promise<PvfQuestDef | null> => {
      const qIdx = await this.ensureQuestIndex()
      const qp = qIdx.get(questId)
      if (!qp) return null
      const txt = await this.res.readPvfText(qp, true)
      if (!txt) return null

      let name = `任务 #${questId}`
      let grade = '[normal]'
      let startNpc = -1
      let completeNpc = -1
      let jobTag = '[all]'
      let growType = -1
      let minLevel = 1
      let maxLevel = 99
      let questType = ''
      let rewardType = '[item]'

      const readBlockNums = (tag: string): number[] => {
        const esc = tag.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
        const m = txt.match(new RegExp(`\\[${esc}\\]([\\s\\S]*?)\\[\\/${esc}\\]`, 'i'))
        if (!m) return []
        const out: number[] = []
        for (const t of m[1].split(/\r?\n/).map(stripComments).join(' ').split(/\s+/)) {
          const n = parseInt(t, 10)
          if (!Number.isNaN(n)) out.push(n)
        }
        return out
      }

      const readMsg = (tag: string): string => {
        const lines = txt.split(/\r?\n/)
        for (let i = 0; i < lines.length; i++) {
          const s = stripComments(lines[i])
          if (s.toLowerCase().startsWith(`[${tag}]`)) {
            const inline = unquote(s.slice(tag.length + 2))
            if (inline) return inline
            const parts: string[] = []
            for (let j = i + 1; j < lines.length; j++) {
              const sj = stripComments(lines[j])
              if (!sj) continue
              if (sj.startsWith('[')) break
              parts.push(unquote(sj))
            }
            return parts.join('\n')
          }
        }
        return ''
      }

      for (const raw of txt.split(/\r?\n/)) {
        const s = stripComments(raw)
        if (!s) continue
        const low = s.toLowerCase()
        if (low.startsWith('[name]')) name = unquote(s.slice(6)) || name
        else if (low.startsWith('[grade]')) grade = unquote(s.slice(7)).toLowerCase()
        else if (low.startsWith('[npc index]')) startNpc = parseInt(s.slice(11).trim(), 10)
        else if (low.startsWith('[complete npc index]')) completeNpc = parseInt(s.slice(20).trim(), 10)
        else if (low.startsWith('[job]')) jobTag = unquote(s.slice(5)).toLowerCase()
        else if (low.startsWith('[grow type]')) growType = parseInt(s.slice(11).trim(), 10)
        else if (low.startsWith('[level]')) {
          const ns = s.slice(7).trim().split(/\s+/).map(Number)
          if (ns.length >= 2) { minLevel = ns[0] || 1; maxLevel = ns[1] || 99 }
        } else if (low.startsWith('[type]')) questType = unquote(s.slice(6)).toLowerCase()
        else if (low.startsWith('[reward type]')) rewardType = unquote(s.slice(13)).toLowerCase()
      }

      if (completeNpc < 0) completeNpc = startNpc
      const intData = readBlockNums('int data')
      const rwNums = readBlockNums('reward int data')
      const selNums = readBlockNums('reward selection int data')
      const rewards: Array<{ itemId: number; count: number }> = []
      for (let i = 0; i + 1 < rwNums.length; i += 2) {
        if (rwNums[i] >= 0 && rwNums[i + 1] > 0) rewards.push({ itemId: rwNums[i], count: rwNums[i + 1] })
      }
      const selectRewards: Array<{ itemId: number; count: number }> = []
      for (let i = 0; i + 1 < selNums.length; i += 2) {
        if (selNums[i] > 0 && selNums[i + 1] > 0) selectRewards.push({ itemId: selNums[i], count: selNums[i + 1] })
      }

      const qDef: PvfQuestDef = {
        id: questId,
        path: qp,
        name,
        grade,
        startNpc,
        completeNpc,
        jobTag,
        growType,
        minLevel,
        maxLevel,
        questType,
        intData,
        dependMsg: readMsg('depend message'),
        conditionMsg: readMsg('condition message'),
        solveMsg: readMsg('solve message'),
        rewardType,
        rewards,
        selectRewards,
      }
      this.questReady.set(questId, qDef)
      return qDef
    })()
    this.questCache.set(questId, p)
    return p
  }

  // ============================================================================
  // PVF NPC Shop (`itemshop/itemshop.lst` & `.shp`) & Recipe (`.stk` `[recipe]`)
  // ============================================================================
  async ensureShopIndex(): Promise<Map<number, string>> {
    if (!this.shopPaths) this.shopPaths = await this.res.readLst('itemshop/itemshop.lst')
    return this.shopPaths
  }

  loadShop(shopId: number): Promise<PvfShopDef | null> {
    const hit = this.shopCache.get(shopId)
    if (hit) return hit
    const p = (async (): Promise<PvfShopDef | null> => {
      const idx = await this.ensureShopIndex()
      const sp = idx.get(shopId)
      if (!sp) return null
      const txt = await this.res.readPvfText(sp, true)
      if (!txt) return null

      let npcId = 0
      let shopType = '[etc shop]'
      const itemIds: number[] = []
      let inSell = false

      for (const raw of txt.split(/\r?\n/)) {
        const s = stripComments(raw)
        if (!s) continue
        const low = s.toLowerCase()
        if (low.startsWith('[npc]')) npcId = parseInt(s.slice(5).trim(), 10) || 0
        else if (low.startsWith('[type]')) shopType = unquote(s.slice(6)).toLowerCase()
        else if (low.startsWith('[sell item]')) inSell = true
        else if (low.startsWith('[/sell item]')) inSell = false
        else if (low.startsWith('[')) inSell = false
        else if (inSell) {
          for (const t of s.split(/\s+/)) {
            const id = parseInt(t, 10)
            if (!Number.isNaN(id) && id > 0 && !itemIds.includes(id)) {
              itemIds.push(id)
            }
          }
        }
      }
      return { shopId, npcId, shopType, itemIds }
    })()
    this.shopCache.set(shopId, p)
    return p
  }

  loadRecipe(recipeId: number): Promise<PvfRecipeDef | null> {
    const hit = this.recipeCache.get(recipeId)
    if (hit) return hit
    const p = (async (): Promise<PvfRecipeDef | null> => {
      const stkIdx = await this.ensureStackIndex()
      const sp = stkIdx.get(recipeId)
      if (!sp) return null
      const txt = await this.res.readPvfText(sp, true)
      if (!txt || !txt.toLowerCase().includes('recipe')) return null
      const m = txt.match(/\[int data\]([\s\S]*?)\[\/int data\]/i)
      if (!m) return null
      const nums: number[] = []
      for (const t of m[1].split(/\r?\n/).map(stripComments).join(' ').split(/\s+/)) {
        const n = parseInt(t, 10)
        if (!Number.isNaN(n)) nums.push(n)
      }
      let c = 0
      let gold = 0
      const materials: Array<{ itemId: number; count: number }> = []
      const products: Array<{ itemId: number; count: number }> = []
      if (c < nums.length) {
        const matCnt = nums[c++]
        for (let i = 0; i < matCnt && c + 1 < nums.length; i++) {
          const id = nums[c++]
          const cnt = nums[c++]
          if (id === 0) gold += cnt
          else if (id > 0 && cnt > 0) materials.push({ itemId: id, count: cnt })
        }
      }
      if (c < nums.length) {
        const prodCnt = nums[c++]
        for (let i = 0; i < prodCnt && c + 1 < nums.length; i++) {
          const id = nums[c++]
          const cnt = nums[c++]
          if (id > 0 && cnt > 0) products.push({ itemId: id, count: cnt })
        }
      }
      return products.length > 0 ? { recipeId, gold, materials, products } : null
    })()
    this.recipeCache.set(recipeId, p)
    return p
  }

  // ============================================================================
  // PVF WorldMap (`.wdm`), Dungeon (`.dgn`), Dungeon Room (`.map`), Monster (`.mob`)
  // ============================================================================
  async ensureWorldMapIndex(): Promise<Map<number, string>> {
    if (!this.worldmapPaths) this.worldmapPaths = await this.res.readLst('worldmap/worldmap.lst')
    return this.worldmapPaths
  }

  async ensureDungeonIndex(): Promise<Map<number, string>> {
    if (!this.dungeonPaths) this.dungeonPaths = await this.res.readLst('dungeon/dungeon.lst')
    return this.dungeonPaths
  }

  async ensureRawMapIndex(): Promise<Map<number, string>> {
    if (!this.rawMapPaths) this.rawMapPaths = await this.res.readLst('map/map.lst')
    return this.rawMapPaths
  }

  async ensureMonsterIndex(): Promise<Map<number, string>> {
    if (!this.monsterPaths) this.monsterPaths = await this.res.readLst('monster/monster.lst')
    return this.monsterPaths
  }

  loadWorldMap(worldId: number): Promise<PvfWorldMapDef | null> {
    const hit = this.worldmapCache.get(worldId)
    if (hit) return hit
    const p = (async (): Promise<PvfWorldMapDef | null> => {
      const idx = await this.ensureWorldMapIndex()
      const wp = idx.get(worldId)
      if (!wp) return null
      const txt = await this.res.readPvfText(wp, true)
      if (!txt) return null

      let name = `地下城区域 #${worldId}`
      let mapImg = ''
      let mapFrame = 0
      const dungeonIds: number[] = []
      const dungeonEntries: Array<{ dungeonId: number; questCond: number }> = []
      let inDg = false

      for (const raw of txt.split(/\r?\n/)) {
        const s = stripComments(raw)
        if (!s) continue
        const low = s.toLowerCase()
        if (low.startsWith('[name]')) name = unquote(s.slice(6)) || name
        else if (low.startsWith('[map image]')) {
          const m = s.match(/`([^`]+)`\s*(\d+)/)
          if (m) { mapImg = normalizeImgPath(m[1]); mapFrame = parseInt(m[2], 10) }
        } else if (low.startsWith('[dungeon]')) inDg = true
        else if (low.startsWith('[/dungeon]')) inDg = false
        else if (inDg) {
          const ns = s.split(/\s+/).map(Number)
          if (ns.length >= 1 && ns[0] > 0 && !dungeonIds.includes(ns[0])) {
            dungeonIds.push(ns[0])
            dungeonEntries.push({ dungeonId: ns[0], questCond: ns.length >= 2 && !Number.isNaN(ns[1]) ? ns[1] : -1 })
          }
        }
      }
      if (mapImg) await this.res.loadImg(mapImg)
      await Promise.all([
        this.loadWorldMapPatternTable(),
        ...dungeonIds.map((did) => this.loadDungeonDef(did)),
      ])
      return { worldId, name, mapImg, mapFrame, dungeonIds, dungeonEntries }
    })()
    this.worldmapCache.set(worldId, p)
    return p
  }

  peekWorldMapPatternTable(): Map<number, WorldMapPatternSlot[]> | null {
    if (this.patternTableReady) return this.patternTableReady
    void this.loadWorldMapPatternTable()
    return null
  }

  loadWorldMapPatternTable(): Promise<Map<number, WorldMapPatternSlot[]>> {
    if (this.patternTablePromise) return this.patternTablePromise
    this.patternTablePromise = (async () => {
      const map = new Map<number, WorldMapPatternSlot[]>()
      const txt = await this.res.readPvfText('worldmap/worldmappatterntable.tbl', true)
      if (!txt) {
        this.patternTableReady = map
        return map
      }
      let curType = 0
      let curNums: number[] = []
      const flushSection = () => {
        if (curType <= 0 || curNums.length < 6) return
        const slots: WorldMapPatternSlot[] = []
        for (let i = 0; i + 5 < curNums.length; i += 6) {
          slots.push({
            unselX: curNums[i],
            unselY: curNums[i + 1],
            selX: curNums[i + 2],
            selY: curNums[i + 3],
            balloonX: curNums[i + 4],
            balloonY: curNums[i + 5],
          })
        }
        map.set(curType, slots)
      }
      for (const raw of txt.split(/\r?\n/)) {
        const s = stripComments(raw)
        if (!s) continue
        const secM = s.match(/^\[([A-Za-z])\]$/)
        if (secM) {
          flushSection()
          curType = secM[1].toUpperCase().charCodeAt(0) - 64 // A=1, B=2, ...
          curNums = []
          continue
        }
        for (const tok of s.split(/\s+/)) {
          const n = parseInt(tok, 10)
          if (!Number.isNaN(n)) curNums.push(n)
        }
      }
      flushSection()
      this.patternTableReady = map
      return map
    })()
    return this.patternTablePromise
  }

  peekPathGateDef(poId: number): PvfPathGateDef | undefined {
    return this.pathGateReady.get(poId)
  }

  loadPathGateDef(poId: number): Promise<PvfPathGateDef | null> {
    if (poId <= 0) return Promise.resolve(null)
    const hit = this.pathGateCache.get(poId)
    if (hit) return hit
    const p = (async (): Promise<PvfPathGateDef | null> => {
      const pp = this.passivePaths.get(poId)
      if (!pp) return null
      const txt = await this.res.readPvfText(pp, true)
      if (!txt) return null

      let name = `Gate #${poId}`
      let layer: MapAnimPlacement['layer'] = 'normal'
      const strItems: string[] = []
      const intPairs: Array<[number, number]> = []
      let sec = ''

      for (const raw of txt.split(/\r?\n/)) {
        const s = stripComments(raw)
        if (!s) continue
        const low = s.toLowerCase()
        if (low.startsWith('[/')) { sec = ''; continue }
        if (low.startsWith('[string data]')) { sec = 'str'; continue }
        if (low.startsWith('[int data]')) { sec = 'int'; continue }
        if (low.startsWith('[name]')) {
          name = unquote(s.slice(6)) || name
          continue
        }
        if (low.startsWith('[layer]')) {
          const m = s.match(/`?\[([^\]]+)\]`?/)
          if (m) layer = this.normLayer(m[1])
          continue
        }
        if (sec === 'str') {
          const m = s.match(/`([^`]*)`/)
          strItems.push(m ? m[1].trim() : unquote(s))
        } else if (sec === 'int') {
          const ns = s.split(/\s+/).map((x) => parseInt(x, 10)).filter((x) => !Number.isNaN(x))
          if (ns.length >= 2) intPairs.push([ns[0], ns[1]])
        }
      }

      const entries: PathGateLayerEntry[] = []
      for (let i = 0; i < strItems.length; i++) {
        const rel = strItems[i]
        if (!rel || !rel.toLowerCase().endsWith('.ani')) continue
        const pair = intPairs[i] ?? [0, 1]
        const animType = pair[0]
        const variation = pair[1]
        const varA = variation > 0 ? Math.floor(variation / 10) : 0
        const varB = variation > 0 ? variation % 10 : 0
        entries.push({
          aniPath: resolveRelativePvfPath(pp, rel),
          animType,
          varA,
          varB,
        })
      }

      if (entries.length > 0) {
        const am = await this.res.readAnis(entries.map((e) => e.aniPath))
        const imgs = new Set<string>()
        for (const e of entries) {
          const ad = am.get(e.aniPath)
          if (!ad) continue
          for (const tpl of ad.images) {
            imgs.add(formatAniImageTemplate(tpl, e.varA, e.varB))
          }
        }
        await Promise.all(Array.from(imgs).map((im) => this.res.loadImg(im)))
      }

      const def: PvfPathGateDef = { poId, name, layer, entries }
      this.pathGateReady.set(poId, def)
      return def
    })()
    this.pathGateCache.set(poId, p)
    return p
  }

  loadDungeonDef(dungeonId: number): Promise<PvfDungeonDef | null> {
    const hit = this.dungeonCache.get(dungeonId)
    if (hit) return hit
    const p = (async (): Promise<PvfDungeonDef | null> => {
      const idx = await this.ensureDungeonIndex()
      const dp = idx.get(dungeonId)
      if (!dp) return null
      const txt = await this.res.readPvfText(dp, true)
      if (!txt) return null

      let name = `地下城 #${dungeonId}`
      let explain = ''
      let minLevel = 1
      let basisLevel = 1
      let patternType = 1
      let patternIndex = 1
      let enteringTitleAni: string | undefined
      let cutsceneImg: string | undefined
      let cutsceneFrame: number | undefined
      let minimapImg = 'map/minimap/act1.img'
      let slotImg: string | undefined
      let slotFrame: number | undefined
      const pathgateObjects: number[] = []
      const startRooms: Array<[number, number]> = []
      const bossRooms: Array<[number, number]> = []
      let mazeW = 1
      let mazeH = 1
      let greedStr = ''
      let inGreed = false
      let inPathGate = false
      let inStartMap = false
      let inBossMap = false

      const lines = txt.split(/\r?\n/)
      for (let i = 0; i < lines.length; i++) {
        const s = stripComments(lines[i])
        if (!s) continue
        const low = s.toLowerCase()
        if (low.startsWith('[')) {
          inPathGate = false
          if (low.startsWith('[/start map]')) { inStartMap = false; continue }
          if (low.startsWith('[/boss map]')) { inBossMap = false; continue }
        }
        if (low.startsWith('[name]')) name = unquote(s.slice(6)) || name
        else if (low.startsWith('[explain]')) {
          const inline = unquote(s.slice(9))
          if (inline) explain = inline
          else if (i + 1 < lines.length) explain = unquote(stripComments(lines[i + 1]))
        } else if (low.startsWith('[minimum required level]')) {
          minLevel = Math.max(1, parseInt(s.slice(24).trim(), 10) || 1)
        } else if (low.startsWith('[basis level]')) {
          basisLevel = Math.max(1, parseInt(s.slice(13).trim(), 10) || minLevel)
        } else if (low.startsWith('[entering title]')) {
          const rel = unquote(s.slice(16))
          if (rel) enteringTitleAni = resolveRelativePvfPath(dp, rel)
        } else if (low.startsWith('[cutscene image]')) {
          const cm = s.match(/`([^`]+\.img)`\s*(\d+)?/i)
          if (cm) {
            cutsceneImg = normalizeImgPath(cm[1])
            cutsceneFrame = parseInt(cm[2] || '0', 10)
          }
        } else if (low.startsWith('[minimap image]')) {
          const mm = s.match(/`([^`]+\.img)`/i)
          if (mm) minimapImg = normalizeImgPath(mm[1])
        } else if (low.startsWith('[worldmap pattern info]') || low.startsWith('[worldmap info]')) {
          const pNums = s.replace(/^\[[^\]]+\]/, '').trim().split(/\s+/).map((x) => parseInt(x, 10)).filter((x) => !Number.isNaN(x))
          if (pNums.length >= 2) {
            patternType = Math.max(1, pNums[0])
            patternIndex = Math.max(1, pNums[1])
          }
          for (let j = i + 1; j < Math.min(lines.length, i + 5); j++) {
            const sj = stripComments(lines[j])
            const m = sj.match(/`([^`]+\.img)`\s*(\d+)?/i)
            if (m) {
              slotImg = normalizeImgPath(m[1])
              slotFrame = parseInt(m[2] || '0', 10)
              break
            }
          }
        } else if (low.startsWith('[pathgate object]')) {
          inPathGate = true
          const inlineNums = s.slice(17).trim().split(/\s+/).map((x) => parseInt(x, 10)).filter((x) => !Number.isNaN(x))
          for (const n of inlineNums) pathgateObjects.push(n)
        } else if (inPathGate) {
          for (const tok of s.split(/\s+/)) {
            const n = parseInt(tok, 10)
            if (!Number.isNaN(n)) pathgateObjects.push(n)
          }
        } else if (low.startsWith('[start map]')) {
          inStartMap = true
        } else if (inStartMap) {
          const ns = s.split(/\s+/).map((x) => parseInt(x, 10)).filter((x) => !Number.isNaN(x))
          for (let k = 0; k + 1 < ns.length; k += 2) startRooms.push([ns[k], ns[k + 1]])
        } else if (low.startsWith('[boss map]')) {
          inBossMap = true
        } else if (inBossMap) {
          const ns = s.split(/\s+/).map((x) => parseInt(x, 10)).filter((x) => !Number.isNaN(x))
          for (let k = 0; k + 1 < ns.length; k += 2) bossRooms.push([ns[k], ns[k + 1]])
        } else if (low.startsWith('[size]')) {
          const ns = s.slice(6).trim().split(/\s+/).map(Number)
          if (ns.length >= 2) { mazeW = Math.max(1, ns[0]); mazeH = Math.max(1, ns[1]) }
        } else if (low.startsWith('[greed]')) {
          inGreed = true
        } else if (inGreed) {
          greedStr += ' ' + s.replace(/`/g, '')
          if (s.includes('`') && greedStr.trim().length >= mazeW * mazeH * 2) inGreed = false
          if (s.startsWith('[')) inGreed = false
        }
      }

      const tokens = greedStr.replace(/\s+/g, '')
      const doorGrid: number[][] = []
      for (let ry = 0; ry < mazeH; ry++) {
        const row: number[] = []
        for (let rx = 0; rx < mazeW; rx++) {
          const off = (ry * mazeW + rx) * 2
          const ch = tokens[off] ?? '@'
          const code = ch >= 'A' && ch <= 'P' ? ch.charCodeAt(0) - 65 : 0
          row.push(code)
        }
        doorGrid.push(row)
      }

      const normMinimap = normalizeImgPath(minimapImg)
      void this.res.loadImg(normMinimap)
      if (slotImg) void this.res.loadImg(slotImg)
      if (cutsceneImg) void this.res.loadImg(cutsceneImg)
      for (const poId of new Set(pathgateObjects)) {
        if (poId > 0) void this.loadPathGateDef(poId)
      }
      if (enteringTitleAni) {
        const am = await this.res.readAnis([enteringTitleAni])
        const ad = am.get(enteringTitleAni)
        if (ad) for (const im of ad.images) void this.res.loadImg(normalizeImgPath(im))
      }
      return {
        dungeonId,
        path: dp,
        name,
        explain,
        minLevel,
        basisLevel,
        patternType,
        patternIndex,
        enteringTitleAni,
        cutsceneImg,
        cutsceneFrame,
        minimapImg: normMinimap,
        slotImg,
        slotFrame,
        pathgateObjects,
        startRooms,
        bossRooms,
        mazeW,
        mazeH,
        doorGrid,
      }
    })()
    this.dungeonCache.set(dungeonId, p)
    return p
  }

  async loadDungeonRoomMap(mapId: number): Promise<LoadedTownMap | null> {
    const key = `dgmap:${mapId}`
    const hit = this.mapCache.get(key)
    if (hit) return hit
    const rawIdx = await this.ensureRawMapIndex()
    const mp = rawIdx.get(mapId)
    if (!mp) return null
    const fakeTown: TownDef = {
      village: 0,
      name: '地下城',
      path: mp,
      gateAreaId: 0,
      gateX: 200,
      gateY: 260,
      areas: [{ areaId: mapId, mapPath: mp, areaType: 'normal', gateSpawnX: 200, gateSpawnY: 260 }],
    }
    const p = this.buildTownMap(fakeTown, fakeTown.areas[0])
    this.mapCache.set(key, p)
    return p
  }

  loadMonsterDef(monsterId: number): Promise<PvfMonsterDef | null> {
    const hit = this.monsterCache.get(monsterId)
    if (hit) return hit
    const p = (async (): Promise<PvfMonsterDef | null> => {
      const mIdx = await this.ensureMonsterIndex()
      const mp = mIdx.get(monsterId)
      if (!mp) return null
      const txt = await this.res.readPvfText(mp, true)
      if (!txt) return null

      let name = `怪物 #${monsterId}`
      let width = 36
      let floatingHeight = 0
      let isRanged = false
      let weight = 45000
      let hitRecovery = 500
      let moveSpeed = 300
      let attackDelayMs = 1500
      let sight = 300
      let faceIcon: IconRef | null = null
      let stayRel = ''
      let moveRel = ''
      let atkRel = ''
      let dmgRel = ''
      let dmg2Rel = ''
      let downRel = ''
      let overturnRel = ''
      let inAtk = false

      for (const raw of txt.split(/\r?\n/)) {
        const s = stripComments(raw)
        if (!s) continue
        const low = s.toLowerCase()
        if (low.startsWith('[name]')) name = unquote(s.slice(6)) || name
        else if (low.startsWith('[width]')) width = Math.max(20, parseInt(s.slice(7).trim(), 10) || 36)
        else if (low.startsWith('[floating height]')) floatingHeight = Math.max(0, parseInt(s.slice(17).trim(), 10) || 0)
        else if (low.startsWith('[weight]')) weight = Math.max(15000, parseInt(s.slice(8).trim(), 10) || 45000)
        else if (low.startsWith('[hit recovery]')) hitRecovery = Math.max(100, parseInt(s.slice(14).trim(), 10) || 500)
        else if (low.startsWith('[move speed]')) moveSpeed = Math.max(80, parseInt(s.slice(12).trim(), 10) || 300)
        else if (low.startsWith('[attack delay]')) attackDelayMs = Math.max(400, parseInt(s.slice(14).trim(), 10) || 1500)
        else if (low.startsWith('[sight]')) sight = Math.max(120, parseInt(s.slice(7).trim(), 10) || 300)
        else if (low.includes('range combat')) isRanged = true
        else if (low.startsWith('[face image]')) {
          const m = s.match(/`([^`]+)`\s*(\d+)/)
          if (m) {
            const img = normalizeImgPath(m[1])
            void this.res.loadImg(img)
            faceIcon = { img, frame: parseInt(m[2], 10), name }
          }
        } else if (low.startsWith('[waiting motion]')) stayRel = unquote(s.slice(16))
        else if (low.startsWith('[move motion]')) moveRel = unquote(s.slice(13))
        else if (low.startsWith('[damage motion 1]')) dmgRel = unquote(s.slice(17))
        else if (low.startsWith('[damage motion 2]')) dmg2Rel = unquote(s.slice(17))
        else if (low.startsWith('[down motion]')) downRel = unquote(s.slice(13))
        else if (low.startsWith('[overturn motion]')) overturnRel = unquote(s.slice(17))
        else if (low === '[attack motion]') inAtk = true
        else if (low === '[/attack motion]') inAtk = false
        else if (inAtk && !atkRel && s.includes('.ani')) atkRel = unquote(s)
      }

      const resolveM = (rel: string, fallback: string) =>
        rel ? resolveRelativePvfPath(mp, rel) : fallback
      const stay = stayRel ? resolveRelativePvfPath(mp, stayRel) : ''
      const move = resolveM(moveRel, stay)
      const attack = resolveM(atkRel, stay)
      const damage = resolveM(dmgRel, stay)
      const damage2 = resolveM(dmg2Rel, damage)
      const down = resolveM(downRel, damage)
      const overturn = resolveM(overturnRel, down)

      const aniPaths = Array.from(new Set([stay, move, attack, damage, damage2, down, overturn].filter(Boolean)))
      if (aniPaths.length > 0) {
        const am = await this.res.readAnis(aniPaths)
        const imgs = new Set<string>()
        for (const ad of am.values()) {
          for (const im of ad.images) imgs.add(normalizeImgPath(im))
        }
        await Promise.all(Array.from(imgs).map((im) => this.res.loadImg(im)))
      }

      return {
        monsterId,
        name,
        width,
        floatingHeight,
        isRanged,
        weight,
        hitRecovery,
        moveSpeed,
        attackDelayMs,
        sight,
        faceIcon,
        anis: { stay, move, attack, damage, damage2, down, overturn },
      }
    })()
    this.monsterCache.set(monsterId, p)
    return p
  }

  // ============================================================================
  // PVF Skill Combat Table (`.skl` `[static data]` & `[level info]`) & `.atk` Loader
  // ============================================================================
  peekSkillCombatSpec(job: number, skillId: number): PvfSkillCombatSpec | null {
    const key = `${job}:${skillId}`
    const hit = this.skillCombatReady.get(key)
    if (hit) return hit
    void this.loadSkillCombatSpec(job, skillId)
    return null
  }

  loadSkillCombatSpec(job: number, skillId: number): Promise<PvfSkillCombatSpec | null> {
    const key = `${job}:${skillId}`
    const hit = this.skillCombatCache.get(key)
    if (hit) return hit
    const p = (async (): Promise<PvfSkillCombatSpec | null> => {
      const skMap = await this.ensureSkillIndex(job)
      const sp = skMap.get(skillId)
      if (!sp) return null
      const txt = await this.res.readPvfText(sp, true)
      if (!txt) return null

      // Prefer [dungeon] section if present, else top-level
      const dgMatch = txt.match(/\[dungeon\]([\s\S]*?)\[\/dungeon\]/i)
      const scope = dgMatch ? dgMatch[1] : txt

      const staticData: number[] = []
      const stMatch = ( scope.match(/\[static data\]([\s\S]*?)\[\/static data\]/i) ??
                        txt.match(/\[static data\]([\s\S]*?)\[\/static data\]/i) )
      if (stMatch) {
        for (const raw of stMatch[1].split(/\r?\n/)) {
          const s = stripComments(raw)
          for (const tok of s.split(/\s+/)) {
            if (!tok) continue
            const n = Number(tok)
            if (!Number.isNaN(n)) staticData.push(n)
          }
        }
      }

      let levelInfoCols = 0
      const levelInfoRows: number[][] = []
      const lvMatch = ( scope.match(/\[level info\]([\s\S]*?)\[\/level info\]/i) ??
                        txt.match(/\[level info\]([\s\S]*?)\[\/level info\]/i) )
      if (lvMatch) {
        const nums: number[] = []
        for (const raw of lvMatch[1].split(/\r?\n/)) {
          const s = stripComments(raw)
          for (const tok of s.split(/\s+/)) {
            if (!tok) continue
            const n = Number(tok)
            if (!Number.isNaN(n)) nums.push(n)
          }
        }
        if (nums.length >= 1 && nums[0] > 0 && nums[0] <= 32) {
          levelInfoCols = nums[0]
          for (let i = 1; i + levelInfoCols <= nums.length; i += levelInfoCols) {
            levelInfoRows.push(nums.slice(i, i + levelInfoCols))
          }
        }
      }

      let shakeIntensity = 0
      let shakeMs = 0
      const shk = txt.match(/\[shake screen\]\s*(\d+)\s+(\d+)/i)
      if (shk) {
        shakeIntensity = parseInt(shk[1], 10) || 0
        shakeMs = parseInt(shk[2], 10) || 0
      }

      const spec: PvfSkillCombatSpec = {
        job,
        skillId,
        staticData,
        levelInfoCols,
        levelInfoRows,
        shakeIntensity,
        shakeMs,
      }
      this.skillCombatReady.set(key, spec)
      return spec
    })()
    this.skillCombatCache.set(key, p)
    return p
  }

  getSkillLevelRow(job: number, skillId: number, level: number): number[] | null {
    const spec = this.peekSkillCombatSpec(job, skillId)
    if (!spec || !spec.levelInfoRows.length) return null
    const idx = Math.max(0, Math.min(spec.levelInfoRows.length - 1, level - 1))
    return spec.levelInfoRows[idx]
  }

  peekPvfAtk(atkPath: string): PvfAtkDef | null {
    const norm = normalizePvfPath(atkPath)
    const hit = this.atkReady.get(norm)
    if (hit) return hit
    void this.loadPvfAtk(norm)
    return null
  }

  loadPvfAtk(atkPath: string): Promise<PvfAtkDef | null> {
    const norm = normalizePvfPath(atkPath)
    const hit = this.atkCache.get(norm)
    if (hit) return hit
    const p = (async (): Promise<PvfAtkDef | null> => {
      const txt = await this.res.readPvfText(norm, false)
      if (!txt) return null
      let attackType: PvfAtkDef['attackType'] = 'physic'
      let element: PvfAtkDef['element'] = 'none'
      let damageReaction: PvfAtkDef['damageReaction'] = 'damage'
      let pushAside = 100
      let liftUp = 0
      let hitWav = ''

      for (const raw of txt.split(/\r?\n/)) {
        const s = stripComments(raw)
        if (!s) continue
        const low = s.toLowerCase()
        if (low.startsWith('[pvp]')) break
        if (low.startsWith('[attack type]')) {
          attackType = low.includes('magic') ? 'magic' : 'physic'
        } else if (low.startsWith('[elemental property]')) {
          if (low.includes('fire')) element = 'fire'
          else if (low.includes('water')) element = 'water'
          else if (low.includes('light')) element = 'light'
          else if (low.includes('dark')) element = 'dark'
        } else if (low.startsWith('[damage reaction]')) {
          if (low.includes('down')) damageReaction = 'down'
          else if (low.includes('none')) damageReaction = 'none'
          else damageReaction = 'damage'
        } else if (low.startsWith('[push aside]')) {
          pushAside = parseInt(s.slice(12).trim(), 10) || 0
        } else if (low.startsWith('[lift up]')) {
          liftUp = parseInt(s.slice(9).trim(), 10) || 0
        } else if (low.startsWith('[hit wav]')) {
          hitWav = unquote(s.slice(9))
        }
      }

      const def: PvfAtkDef = { path: norm, attackType, element, damageReaction, pushAside, liftUp, hitWav }
      this.atkReady.set(norm, def)
      return def
    })()
    this.atkCache.set(norm, p)
    return p
  }

  /** Preload an array of PVF .ani paths and all non-templated .img sprite sheets they reference. */
  async preloadEffectAnis(aniPaths: string[]): Promise<void> {
    const clean = Array.from(new Set(aniPaths.filter(Boolean).map(normalizePvfPath)))
    if (!clean.length) return
    const am = await this.res.readAnis(clean)
    const imgs = new Set<string>()
    for (const ad of am.values()) {
      for (const im of ad.images) {
        if (im && !im.includes('%')) imgs.add(normalizeImgPath(im))
      }
    }
    if (imgs.size > 0) {
      await Promise.all(Array.from(imgs).map((im) => this.res.loadImg(im)))
    }
  }
}
