// DNF 2011 CN A12 — 100% PVF-Driven Select Dungeon (`CSelectDungeon::Render` + `worldmappatterntable.tbl`),
// PVF Room Construction (`[pathgate object]`, `breakableobject`, `[monster]` coords, `MiniMap.img` + `Act1.img`),
// 60Hz 2.5D Gunner / Launcher Hold-to-Charge (`蓄力`) Heavy Weapons, Projectiles, Grab/Juggle & `.atk` Physics,
// Ground Chest/Coin Loot (`FieldImage.img`), Clear Score (`result2.img`), and 4-Card Reward Flip (`reward.img`).

import type {
  A12Client,
  CardSelectState,
  DungeonClearInfo,
  DungeonMonsterSpawn,
  GroundDropEntry,
} from './a12Client'
import type { GameAudio } from './audio'
import { BlendMode, GL2SpriteRenderer } from './glRenderer'
import type { FrameInputSnapshot } from './input'
import {
  PvfCatalog,
  type IconRef,
  type LoadedTownMap,
  type MapBreakableDef,
  type PaperdollMotion,
  type PaperdollRig,
  type PvfDungeonDef,
  type PvfMonsterDef,
  type PvfPathGateDef,
  type PvfWorldMapDef,
} from './pvfCatalog'
import {
  PvfTooltipEngine,
  drawPvfItemIcon,
  rarityColor,
  type TooltipItemInstance,
} from './pvfTooltip'
import type { GpuSpriteFrame, ResourceManager } from './resourceManager'
import type { WebGLTextAtlas } from './textAtlas'
import { INPUT } from './types'
import type { PanelBagCell, PanelButtonRect } from './pvfPanels'

const DIFF_LABELS = ['普通级', '冒险级', '勇士级', '王者级'] as const

const DUNGEON_UI_IMGS = {
  selDg: 'interface/selectdungeon.img',
  selDg2: 'interface/selectdungeon02.img',
  minimap: 'interface/minimap.img',
  result2: 'interface/newresult/result2.img',
  reward: 'interface/newresult/reward.img',
  rankLetter: 'interface/newresult/result2_rank_letter.img',
  clearReward: 'interface/clearreward.img',
  winCommon: 'interface/windowcommon.img',
  fieldImage: 'item/fieldimage.img',
  fieldWeapon: 'item/field_weapon.img',
} as const

// Verbatim Gunner / Launcher PVF .ani paths from Script.pvf
const GUNNER_COMBAT_ANIS = [
  // Normal Shot Muzzle Flashes, Bullets & Hit Effects
  'character/gunner/effect/animation/shooteffect/uphandcannon.ani',
  'character/gunner/effect/animation/shooteffect/downhandcannon.ani',
  'character/gunner/effect/animation/shooteffect/jumphandcannon.ani',
  'character/gunner/effect/animation/shooteffect/uppistol.ani',
  'character/gunner/effect/animation/shooteffect/upmusket.ani',
  'character/gunner/effect/animation/shooteffect/upbowgun.ani',
  'character/gunner/effect/animation/shooteffect/steyrshoot.ani',
  'character/gunner/effect/animation/shooteffect/treadhandcannon.ani',
  'passiveobject/character/gunner/animation/upbullethandcannon.ani',
  'passiveobject/character/gunner/animation/downbullethandcannon.ani',
  'passiveobject/character/gunner/animation/jumpbullethandcannon.ani',
  'passiveobject/character/gunner/animation/bulletpistol.ani',
  'passiveobject/character/gunner/animation/bulletmusket.ani',
  'passiveobject/character/gunner/animation/bulletbowgun.ani',
  'character/gunner/effect/animation/hiteffect/updefault.ani',
  'character/gunner/effect/animation/hiteffect/downdefault.ani',
  'character/gunner/effect/animation/hiteffect/gatlingup.ani',
  'character/gunner/effect/animation/hiteffect/steyrhit.ani',
  'character/gunner/effect/animation/dashattackdust1.ani',
  'character/gunner/effect/animation/dashattackdust2.ani',
  'character/gunner/effect/animation/hitonsubweapon.ani',
  // Laser Rifle & Charge Laser Rifle (#39 & #41)
  'character/gunner/effect/animation/subweapon/laserrifleeffect/frontrapid1a.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/frontrapid1b.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/frontrapid2a.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/frontrapid2b.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/chargingeffect.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/charge_part.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/fullcharge_change.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/fullcharge_charge.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/chargefulleffect.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/laserriflefullcharge1.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/laserriflefullcharge2.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/frontonce2a.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/frontonce2b.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/firechargeeffect.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/firechargespark.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/fireonceeffect.ani',
  'character/gunner/effect/animation/subweapon/laserrifleeffect/firering.ani',
  'passiveobject/character/gunner/animation/laserrifle/laserfire.ani',
  'passiveobject/character/gunner/animation/laserrifle/lasertile.ani',
  'passiveobject/character/gunner/animation/laserrifle/laserend.ani',
  'passiveobject/character/gunner/animation/laserrifle/chargedlaserfire3.ani',
  'passiveobject/character/gunner/animation/laserrifle/chargedlasertile3.ani',
  'passiveobject/character/gunner/animation/laserrifle/chargedlaserend3.ani',
  // Gatling Gun & BBQ (#12 & #14)
  'character/gunner/effect/animation/aerialkneekick.ani',
  'character/gunner/effect/animation/subweapon/gatling/frontrapid1a.ani',
  'character/gunner/effect/animation/subweapon/gatling/frontrapid1b.ani',
  'character/gunner/effect/animation/subweapon/gatling/frontrapid2a.ani',
  'character/gunner/effect/animation/subweapon/gatling/frontrapid2b.ani',
  'character/gunner/effect/animation/subweapon/gatling/uprapid1a.ani',
  'character/gunner/effect/animation/subweapon/gatling/uprapid1b.ani',
  'character/gunner/effect/animation/subweapon/gatling/uprapid2a.ani',
  'character/gunner/effect/animation/subweapon/gatling/uprapid2b.ani',
  'character/gunner/effect/animation/gatlinggunshootfront.ani',
  'character/gunner/effect/animation/gatlinggunshootup.ani',
  'character/gunner/effect/animation/gatlingshell.ani',
  'passiveobject/character/gunner/animation/subweaponbulletgatlingfront.ani',
  'passiveobject/character/gunner/animation/subweaponbulletgatlingup.ani',
  // M-3 Flamethrower & Flame Pillar (#13 & #36)
  'character/gunner/effect/animation/subweapon/flamethrower/frontrapid1a.ani',
  'character/gunner/effect/animation/subweapon/flamethrower/frontrapid1b.ani',
  'character/gunner/effect/animation/subweapon/flamethrower/frontrapid2a.ani',
  'character/gunner/effect/animation/subweapon/flamethrower/frontrapid2b.ani',
  'character/gunner/effect/animation/subweapon/flamethrower/weapon_glow.ani',
  'character/gunner/effect/animation/subweapon/flamethrower/fire_start.ani',
  'character/gunner/effect/animation/subweapon/flamethrower/fire_loop.ani',
  'character/gunner/effect/animation/subweapon/flamethrower/fire_glow_loop.ani',
  'character/gunner/effect/animation/subweapon/flamethrower/fire_end.ani',
  'character/gunner/effect/animation/subweapon/flamethrowerboost/frontrapid1a.ani',
  'character/gunner/effect/animation/subweapon/flamethrowerboost/frontrapid1b.ani',
  'character/gunner/effect/animation/subweapon/flamethrowerboost/frontrapid2a.ani',
  'character/gunner/effect/animation/subweapon/flamethrowerboost/frontrapid2b.ani',
  'character/gunner/effect/animation/subweapon/flamethrowerboost/weapon_glow.ani',
  'character/gunner/effect/animation/subweapon/flamethrowerboost/fire_start.ani',
  'character/gunner/effect/animation/subweapon/flamethrowerboost/fire_loop.ani',
  'character/gunner/effect/animation/subweapon/flamethrowerboost/fire_glow_loop.ani',
  'character/gunner/effect/animation/subweapon/flamethrowerboost/fire_end.ani',
  // Steyr AMR (#40)
  'character/gunner/effect/animation/subweapon/steyrheavyrifle/frontonce1a.ani',
  'character/gunner/effect/animation/subweapon/steyrheavyrifle/frontonce1b.ani',
  'character/gunner/effect/animation/subweapon/steyrheavyrifle/frontonce2a.ani',
  'character/gunner/effect/animation/subweapon/steyrheavyrifle/frontonce2b.ani',
  'passiveobject/character/gunner/animation/subweaponbulletsteyr.ani',
  'passiveobject/character/gunner/animation/subweaponbulletsteyreffect.ani',
  'passiveobject/character/gunner/animation/subweaponbulletsteyrhit.ani',
  'passiveobject/common/animation/fireexplosion.ani',
  'passiveobject/common/animation/fireexplosionparticle1.ani',
  // Quantum Bomb (#45)
  'passiveobject/common/animation/gunnertargetwarningterriblenormal.ani',
  'passiveobject/common/animation/gunnertargetwarningterribledodge.ani',
  'passiveobject/character/gunner/animation/uraniumbomb/missile.ani',
  'passiveobject/character/gunner/animation/uraniumbomb/middle_exp.ani',
  'passiveobject/character/gunner/animation/uraniumbomb/cloud_normal.ani',
  'passiveobject/character/gunner/animation/uraniumbomb/cloud_dodge.ani',
  'passiveobject/character/gunner/animation/uraniumbomb/floor_normal.ani',
  'passiveobject/character/gunner/animation/uraniumbomb/floor_dodge.ani',
  'character/gunner/effect/animation/empstorm/effect_emp_lightning_hit.ani',
  // X-1 Extruder (#71)
  'character/gunner/effect/animation/extruder/bodyready1.ani',
  'character/gunner/effect/animation/extruder/bodyready2.ani',
  'character/gunner/effect/animation/extruder/glowready.ani',
  'character/gunner/effect/animation/extruder/bodycharge.ani',
  'character/gunner/effect/animation/extruder/bodyfullcharge.ani',
  'character/gunner/effect/animation/extruder/glowcharge.ani',
  'character/gunner/effect/animation/extruder/glowfullcharge.ani',
  'character/gunner/effect/animation/extruder/bodyshoot1.ani',
  'character/gunner/effect/animation/extruder/bodyshoot2.ani',
  'character/gunner/effect/animation/extruder/glowshoot1.ani',
  'passiveobject/character/gunner/animation/extruder/ball1.ani',
  'passiveobject/character/gunner/animation/extruder/ball3.ani',
  'passiveobject/character/gunner/animation/extruder/ball5.ani',
  'passiveobject/character/gunner/animation/extruder/charge3.ani',
  'passiveobject/character/gunner/animation/extruder/charge5.ani',
  'passiveobject/character/gunner/animation/extruder/exp1.ani',
  'passiveobject/character/gunner/animation/extruder/exp2.ani',
  'passiveobject/character/gunner/animation/extruder/exp3.ani',
  // FM-92 Stinger (#75) & Cannonball (#73)
  'character/gunner/effect/animation/subweapon/stinger/uponce1a.ani',
  'character/gunner/effect/animation/subweapon/stinger/uponce1b.ani',
  'character/gunner/effect/animation/subweapon/stinger/uponce2a.ani',
  'character/gunner/effect/animation/subweapon/stinger/uponce2b.ani',
  'character/gunner/effect/animation/subweapon/stinger/shoot1.ani',
  'character/gunner/effect/animation/subweapon/stinger/shoot2normal.ani',
  'passiveobject/character/gunner/animation/stinger/mainnormal.ani',
  'passiveobject/character/gunner/animation/stinger/maindodge.ani',
  'passiveobject/character/gunner/animation/stinger/maindisjointeffect.ani',
  'passiveobject/character/gunner/animation/stinger/subnormal.ani',
  'passiveobject/character/gunner/animation/stinger/subdodge.ani',
  'passiveobject/character/gunner/animation/stinger/expnormal.ani',
  'passiveobject/character/gunner/animation/stinger/expdodge.ani',
  'passiveobject/character/gunner/animation/stinger/expfloornormal.ani',
  'character/gunner/effect/animation/cannonball/charge1.ani',
  'character/gunner/effect/animation/cannonball/charge2.ani',
  'character/gunner/effect/animation/cannonball/shoot1.ani',
  'character/gunner/effect/animation/cannonball/shoot2.ani',
  'passiveobject/character/gunner/animation/cannonball/normal.ani',
  'passiveobject/character/gunner/animation/cannonball/fullcharge.ani',
  // Miracle Vision (#62) & Satellite Beam (#54)
  'character/gunner/effect/animation/subweaponstuckdown.ani',
  'character/gunner/effect/animation/subweaponstuckdown/eye_effect.ani',
  'character/gunner/effect/animation/subweaponstuckdown/hand_effect.ani',
  'character/gunner/effect/animation/satelaser/cast1.ani',
  'character/gunner/effect/animation/satelaser/cast2.ani',
  'passiveobject/character/gunner/animation/satelaserwarningfloor.ani',
  'passiveobject/character/gunner/animation/satelasermove.ani',
  'passiveobject/character/gunner/animation/satelasertile.ani',
  'passiveobject/character/gunner/animation/satelaserfloor.ani',
  'passiveobject/character/gunner/animation/satelasercrashfloor.ani',
  'passiveobject/character/gunner/animation/satelaserburndodge.ani',
  // Common Gunner Kicks, Punisher & Grenades (#3, #4, #6, #7, #47, #56..#58)
  'character/gunner/effect/animation/fastknee.ani',
  'character/gunner/effect/animation/liftshotup.ani',
  'character/gunner/effect/animation/bullet/liftshot.ani',
  'character/gunner/effect/animation/turningshoot.ani',
  'character/gunner/effect/animation/trytread.ani',
  'character/gunner/effect/animation/tread.ani',
  'character/gunner/effect/animation/windmilldodge.ani',
  'character/gunner/effect/animation/windmilldust1.ani',
  'passiveobject/character/gunner/animation/grenadenone.ani',
  'passiveobject/character/gunner/animation/grenadelight.ani',
  'passiveobject/character/gunner/animation/grenadewater.ani',
  'passiveobject/character/gunner/animation/grenadenonebombairnormal.ani',
  'passiveobject/character/gunner/animation/grenadenonebombairdodge.ani',
  'passiveobject/character/gunner/animation/grenadelightbombairnormal.ani',
  'passiveobject/character/gunner/animation/grenadelightbombairdodge.ani',
  'passiveobject/character/gunner/animation/grenadeicebombairnormal.ani',
  'passiveobject/character/gunner/animation/grenadeicebombairdodge.ani',
]

interface LiveMonster {
  objId: number
  monsterId: number
  level: number
  role: number // 0 normal, 1..3 champion, 4/5 boss
  def: PvfMonsterDef | null
  x: number
  y: number
  z: number
  vz: number
  facingLeft: boolean
  hp: number
  hpMax: number
  state: 'stay' | 'move' | 'attack' | 'damage' | 'damage2' | 'down' | 'dead'
  stateMs: number
  hitstunMs: number
  aiCooldownMs: number
  attackDidHit: boolean
  deadSent: boolean
  fadeMs: number
  // Authentic PVF Status Abnormalities & Grab Lock
  stunMs: number
  freezeMs: number
  electroMs: number
  electroBonusDmg: number
  grabbedByPlayer: boolean
}

interface LiveBreakable extends MapBreakableDef {
  state: 'intact' | 'shaking' | 'destroyed'
  stateMs: number
}

interface LiveGroundDrop {
  objId: number
  itemId: number // 0 = gold
  count: number
  x: number
  y: number
  z: number
  vz: number
  pickedSent: boolean
}

interface LiveAniVfx {
  anis: string[]
  x: number
  y: number
  z: number
  flipX: boolean
  elapsedMs: number
  maxLifeMs: number
  followPlayer?: boolean
  offX?: number
  offY?: number
}

interface LiveLaserBeam {
  x: number
  y: number
  z: number
  dir: 1 | -1
  length: number
  charged: boolean
  elapsedMs: number
  maxLifeMs: number
}

interface LiveProjectile {
  kind:
    | 'bullet'
    | 'gatling'
    | 'steyr'
    | 'steyr_stuck'
    | 'cannon'
    | 'extruder_ball'
    | 'grenade'
    | 'quantum_reticle'
    | 'quantum_warhead'
    | 'stinger_main'
    | 'stinger_sub'
    | 'satellite_beam'
  anis: string[]
  x: number
  y: number
  z: number
  vx: number
  vy: number
  vz: number
  dir: 1 | -1
  elapsedMs: number
  maxLifeMs: number
  damage: number
  knockbackX: number
  launchVz: number
  reaction: 'damage' | 'down' | 'none'
  pierceLeft: number
  hitMobIds: Set<number>
  stuckMob?: LiveMonster | null
  holdKey?: string
  splitDone?: boolean
  tickAccumMs?: number
  statusKind?: 'electro' | 'freeze' | 'stun'
}

interface ActiveSkillAction {
  kind:
    | 'normal_shot'
    | 'dash_attack'
    | 'laser'
    | 'flamethrower'
    | 'gatling'
    | 'bbq'
    | 'punisher'
    | 'steyr'
    | 'quantum'
    | 'extruder'
    | 'stinger'
    | 'cannon'
    | 'melee'
    | 'grenade'
    | 'buff'
  skillId: number
  level: number
  holdKey: string
  phase: 'draw' | 'charge' | 'loop' | 'fire' | 'end'
  phaseMs: number
  chargeMs: number
  fullChargeMs: number
  maxHoldMs: number
  canCharge: boolean
  allowWalk: boolean
  aimUp: boolean
  isBoostFlame: boolean
  baseDamage: number
  tickAccumMs: number
  shotsFired: number
  grabTarget: LiveMonster | null
  underAnis: string[]
  overAnis: string[]
}

interface FloatingDmgText {
  x: number
  y: number
  text: string
  crit: boolean
  isHeal?: boolean
  isElectro?: boolean
  lifeMs: number
}

export interface DungeonPlayerContext {
  selfActorId: number
  selfName: string
  selfJob: number
  selfGrowType: number
  selfAwakening: number
  selfLevel: number
  selfMoveSpeed: number
  selfRig: PaperdollRig | null
  physAtk: number
  magAtk: number
  hpCur: number
  hpMax: number
  mpCur: number
  mpMax: number
  gold: number
  coins: number
  fatigueUsed: number
  fatigueMax: number
  bagItems: Map<number, PanelBagCell>
  quickSkills: Map<number, { skillId: number; level: number; icon: IconRef | null }>
  allSkillSlots?: Map<number, { slot: number; skillId: number; level: number; icon: IconRef | null }>
  activeQuests: Set<number>
  onModifyHpMp: (hp: number, mp: number) => void
  onToast: (msg: string, ticks?: number) => void
  onHoverTooltip?: (tip: { kind: 'item'; x: number; y: number; inst: TooltipItemInstance }) => void
}

function pad2(n: number): string {
  return n < 10 ? `0${n}` : String(n)
}

export class PvfDungeonEngine {
  public unlockedDungeons = new Map<number, number>()

  // Dungeon Select Screen state
  public currentWorldMapId = 1
  public availableWorldIds: number[] = [1, 2]
  public worldMapDef: PvfWorldMapDef | null = null
  public worldDungeons: PvfDungeonDef[] = []
  public selectedDungeonId = 1
  public selectedDifficulty = 0

  // Active Dungeon Run state
  public activeDungeonId = 0
  public activeDifficulty = 0
  public activeDungeonDef: PvfDungeonDef | null = null
  public bossX = 0
  public bossY = 0
  public roomX = 0
  public roomY = 0
  private prevRoomX = -1
  private prevRoomY = -1
  public visitedRooms = new Set<string>()
  public clearedRooms = new Set<string>()
  public roomMap: LoadedTownMap | null = null
  public roomLoading = false
  private roomDoorCooldownTicks = 0
  public playStarted = false

  // Player 2.5D Combat Physics
  public px = 200
  public py = 250
  public pz = 0
  public pvz = 0
  private recoilVx = 0
  public pFacingLeft = false
  public pMotion: PaperdollMotion = 'stay'
  public pMotionMs = 0
  public pDashing = false
  public pAlive = true
  private comboStep = 0
  private comboResetMs = 0
  private hitstopTicks = 0
  private invulnMs = 0
  private shakeMs = 0
  private shakeAmp = 0
  public miracleVisionMs = 0 // #62 潜能爆发 buff timer
  private auraSparkTimerMs = 0
  private auraSparks: Array<{ ox: number; oy: number; lifeMs: number }> = []
  private activeAction: ActiveSkillAction | null = null
  public activeSkillCallout = ''
  private skillCalloutMs = 0
  public skillCooldownsMs = new Map<number, number>()

  // Camera
  public camX = 0
  public camY = -120

  // Live Room Entities & PVF Projectiles / Animations
  public monsters: LiveMonster[] = []
  public breakables: LiveBreakable[] = []
  public targetMonster: LiveMonster | null = null
  public drops: LiveGroundDrop[] = []
  private projectiles: LiveProjectile[] = []
  private beams: LiveLaserBeam[] = []
  private aniVfxs: LiveAniVfx[] = []
  private dmgTexts: FloatingDmgText[] = []

  // Run Score & Clear / Card Flip Settlement
  public comboCount = 0
  public maxCombo = 0
  private comboExpireMs = 0
  public totalHitsDealt = 0
  public bonusTechHits = 0 // aerial / back / multi-hit combo hits -> 连击杀伤率%
  public killCount = 0
  public hitTakenCount = 0
  public clearPhase: 'fighting' | 'boss_dying' | 'summary' | 'cards' = 'fighting'
  public computedRankIdx = 0 // 0=SSS, 1=SS, 2=S, 3=A, 4=B, 5=C, 6=D, 7=E, 8=F
  public clearInfo: DungeonClearInfo | null = null
  public cardState: CardSelectState = {
    freeIdx: 0xff,
    goldIdx: 0xff,
    goldBonusGold: 0,
    goldItemId: 0,
    goldCount: 0,
  }
  private autoFlipTimerMs = 0
  private titleBannerMs = 0
  private preloadedCombatAssets = false

  constructor(
    private renderer: GL2SpriteRenderer,
    private text: WebGLTextAtlas,
    private res: ResourceManager,
    private catalog: PvfCatalog,
    private tooltipEngine: PvfTooltipEngine,
    private audio: GameAudio,
    private client: A12Client,
  ) {}

  async preloadResultSprites(): Promise<void> {
    await Promise.all(Object.values(DUNGEON_UI_IMGS).map((im) => this.res.loadImg(im)))
    if (!this.preloadedCombatAssets) {
      this.preloadedCombatAssets = true
      void this.catalog.preloadEffectAnis(GUNNER_COMBAT_ANIS)
    }
  }

  /** Map town village & gate worldmapId to selectable WorldMap IDs. */
  async openDungeonSelect(village: number, gateWorldMapId: number | undefined, activeQuests: Set<number>): Promise<void> {
    void this.preloadResultSprites()
    const byVillage: Record<number, number[]> = {
      1: [1, 2],           // 艾尔文防线: 洛兰(1), 格兰之森(2)
      2: [2, 8, 7, 100],   // 赫顿玛尔: 格兰之森(2), 月光酒馆(8), 诺斯玛尔(7), 亡者峡谷(100)
      3: [3, 4],           // 西海岸: 天空之城(3), 天帷巨兽(4)
      4: [5],              // 阿法利亚: 暗黑城/诺伊佩拉(5)
      5: [6],              // 斯顿雪域: 万年雪山(6)
      6: [9, 10],          // 根特: 安特贝鲁峡谷(9/10)
    }
    const list = byVillage[village] ? [...byVillage[village]] : [1, 2]
    const initial = gateWorldMapId && gateWorldMapId > 0 ? gateWorldMapId : list[0]
    if (!list.includes(initial)) list.unshift(initial)
    this.availableWorldIds = list
    await this.selectWorldMapRegion(initial, activeQuests)
  }

  async selectWorldMapRegion(worldId: number, activeQuests: Set<number>): Promise<void> {
    this.currentWorldMapId = worldId
    await this.res.loadImg(DUNGEON_UI_IMGS.selDg2)
    await this.catalog.loadWorldMapPatternTable()
    const wm = await this.catalog.loadWorldMap(worldId)
    this.worldMapDef = wm
    const dgs: PvfDungeonDef[] = []
    if (wm) {
      for (const entry of wm.dungeonEntries) {
        if (entry.questCond > 0 && !activeQuests.has(entry.questCond) && !this.unlockedDungeons.has(entry.dungeonId)) {
          continue
        }
        const def = await this.catalog.loadDungeonDef(entry.dungeonId)
        if (def) dgs.push(def)
      }
      if (dgs.length === 0) {
        for (const did of wm.dungeonIds) {
          const def = await this.catalog.loadDungeonDef(did)
          if (def) dgs.push(def)
        }
      }
    }
    this.worldDungeons = dgs
    if (dgs.length > 0) {
      if (!dgs.some((d) => d.dungeonId === this.selectedDungeonId)) {
        this.selectedDungeonId = dgs[0].dungeonId
      }
      const maxD = this.getMaxUnlockedDifficulty(this.selectedDungeonId)
      if (this.selectedDifficulty > maxD) this.selectedDifficulty = 0
    }
  }

  cycleSelectedDungeon(delta: -1 | 1): void {
    const list = this.worldDungeons
    if (list.length <= 1) return
    const idx = Math.max(0, list.findIndex((d) => d.dungeonId === this.selectedDungeonId))
    const next = list[(idx + delta + list.length) % list.length]
    this.selectedDungeonId = next.dungeonId
    const maxD = this.getMaxUnlockedDifficulty(next.dungeonId)
    if (this.selectedDifficulty > maxD) this.selectedDifficulty = maxD
  }

  cycleSelectedDifficulty(delta: -1 | 1): void {
    const maxD = this.getMaxUnlockedDifficulty(this.selectedDungeonId)
    this.selectedDifficulty = Math.max(0, Math.min(maxD, this.selectedDifficulty + delta))
  }

  getMaxUnlockedDifficulty(dungeonId: number): number {
    return Math.max(0, Math.min(3, this.unlockedDungeons.get(dungeonId) ?? 0))
  }

  requestEnterSelectedDungeon(pctx: DungeonPlayerContext): void {
    const dg = this.worldDungeons.find((d) => d.dungeonId === this.selectedDungeonId)
    if (!dg) return
    if (pctx.fatigueUsed >= pctx.fatigueMax && dg.dungeonId < 1000) {
      pctx.onToast('今日疲劳值已耗尽，无法进入地下城', 150)
      return
    }
    this.client.sendSelectDungeon(dg.dungeonId, this.selectedDifficulty, 0)
  }

  // ---- S2C Protocol Event Handlers ----
  onDungeonInfo(info: { dungeonId: number; difficulty: number; bossX: number; bossY: number }): void {
    this.activeDungeonId = info.dungeonId
    this.activeDifficulty = info.difficulty
    this.bossX = info.bossX
    this.bossY = info.bossY
    this.prevRoomX = -1
    this.prevRoomY = -1
    this.visitedRooms.clear()
    this.clearedRooms.clear()
    this.monsters = []
    this.breakables = []
    this.targetMonster = null
    this.drops = []
    this.projectiles = []
    this.beams = []
    this.aniVfxs = []
    this.dmgTexts = []
    this.activeAction = null
    this.recoilVx = 0
    this.miracleVisionMs = 0
    this.comboCount = 0
    this.maxCombo = 0
    this.totalHitsDealt = 0
    this.bonusTechHits = 0
    this.killCount = 0
    this.hitTakenCount = 0
    this.pAlive = true
    this.pz = 0
    this.pvz = 0
    this.clearPhase = 'fighting'
    this.clearInfo = null
    this.cardState = { freeIdx: 0xff, goldIdx: 0xff, goldBonusGold: 0, goldItemId: 0, goldCount: 0 }
    this.skillCooldownsMs.clear()
    void this.preloadResultSprites()
    void this.catalog.loadDungeonDef(info.dungeonId).then((def) => {
      this.activeDungeonDef = def
      if (def?.enteringTitleAni) {
        this.titleBannerMs = 2400
      }
    })
  }

  async onDungeonRoom(
    room: { x: number; y: number; cleared: boolean; mapId: number; monsters: DungeonMonsterSpawn[] },
    playerLevel: number,
  ): Promise<void> {
    const dx = this.prevRoomX >= 0 ? room.x - this.prevRoomX : 0
    const dy = this.prevRoomY >= 0 ? room.y - this.prevRoomY : 0
    this.prevRoomX = room.x
    this.prevRoomY = room.y
    this.roomX = room.x
    this.roomY = room.y
    const rKey = `${room.x},${room.y}`
    this.visitedRooms.add(rKey)
    if (room.cleared || room.monsters.length === 0) {
      this.clearedRooms.add(rKey)
    }

    this.roomLoading = true
    this.roomDoorCooldownTicks = 45
    this.monsters = []
    this.breakables = []
    this.targetMonster = null
    this.drops = []
    this.projectiles = []
    this.beams = []
    this.aniVfxs = []
    this.activeAction = null
    this.recoilVx = 0
    this.pz = 0
    this.pvz = 0

    try {
      const map = await this.catalog.loadDungeonRoomMap(room.mapId)
      this.roomMap = map
      if (map?.sounds.length) {
        void this.audio.playBgmTag(map.sounds[0])
      }

      // Instantiate destructible PVF passive objects (barrels, bushes, Lorien grass, ActionTrees)
      if (map?.breakables.length) {
        this.breakables = map.breakables.map((b) => ({
          ...b,
          state: 'intact',
          stateMs: 0,
        }))
      }

      const mapW = map?.width ?? 896
      const wr = map?.walkRects[0] ?? { x: 16, y: 156, w: mapW - 32, h: 184 }
      const minX = wr.x + 28
      const maxX = wr.x + wr.w - 28
      const minY = wr.y + 12
      const maxY = wr.y + wr.h - 10
      const midY = Math.round((minY + maxY) * 0.5)
      const pg = map?.pathgatePos ?? []

      if (dx > 0) {
        this.px = (pg[0]?.[0] ?? minX) + 56
        this.py = Math.max(minY, Math.min(maxY, pg[0]?.[1] ?? midY))
        this.pFacingLeft = false
      } else if (dx < 0) {
        this.px = (pg[1]?.[0] ?? maxX) - 56
        this.py = Math.max(minY, Math.min(maxY, pg[1]?.[1] ?? midY))
        this.pFacingLeft = true
      } else if (dy > 0) {
        this.px = Math.max(minX, Math.min(maxX, pg[2]?.[0] ?? Math.round((minX + maxX) * 0.5)))
        this.py = Math.max(minY + 26, (pg[2]?.[1] ?? minY) + 32)
      } else if (dy < 0) {
        this.px = Math.max(minX, Math.min(maxX, pg[3]?.[0] ?? Math.round((minX + maxX) * 0.5)))
        this.py = Math.min(maxY - 22, (pg[3]?.[1] ?? maxY) - 32)
      } else {
        this.px = minX + 92
        this.py = midY
        this.pFacingLeft = false
      }
      this.snapCamera()

      // Spawn live monsters using authentic PVF `.map` `[monster]` placements!
      if (!room.cleared && room.monsters.length > 0) {
        const mobDefs = await Promise.all(room.monsters.map((m) => this.catalog.loadMonsterDef(m.monsterId)))
        const pvfSpots = map?.pvfMonsters ? [...map.pvfMonsters] : []
        const usedSpot = new Set<number>()
        const spanX = Math.max(180, maxX - minX - 180)

        for (let i = 0; i < room.monsters.length; i++) {
          const sp = room.monsters[i]
          const def = mobDefs[i]
          const isBoss = sp.role >= 4 || (room.x === this.bossX && room.y === this.bossY && i === room.monsters.length - 1)
          const isChamp = !isBoss && sp.role >= 1

          // Match exact PVF `[monster]` placement by mobId or boss flag first, then unused PVF slot!
          let spotIdx = pvfSpots.findIndex((p, idx) => !usedSpot.has(idx) && ((isBoss && p.isBoss) || p.mobId === sp.monsterId))
          if (spotIdx < 0) {
            spotIdx = pvfSpots.findIndex((_, idx) => !usedSpot.has(idx))
          }
          let mx: number
          let my: number
          if (spotIdx >= 0) {
            usedSpot.add(spotIdx)
            mx = pvfSpots[spotIdx].x
            my = pvfSpots[spotIdx].y
          } else if (pvfSpots.length > 0) {
            const base = pvfSpots[i % pvfSpots.length]
            mx = base.x + ((i % 3) - 1) * 42
            my = base.y + ((i % 2 === 0 ? 1 : -1) * 18)
          } else {
            const t = (i + 1) / (room.monsters.length + 1)
            mx = Math.round(minX + 140 + spanX * t + ((i % 3) - 1) * 32)
            my = Math.round(minY + ((i * 41) % Math.max(24, maxY - minY)))
          }

          const lv = Math.max(1, sp.level || 1)
          const diffMul = 1 + this.activeDifficulty * 0.35
          const roleMul = isBoss ? 3.8 : isChamp ? 1.85 : 1.0
          const baseHp = Math.round((95 + lv * lv * 7.5 + lv * 38) * diffMul * roleMul)
          const effLevelScale = playerLevel > lv + 15 ? 1.35 : 1.0
          const hpMax = Math.max(60, Math.round(baseHp * effLevelScale))

          const live: LiveMonster = {
            objId: sp.objId,
            monsterId: sp.monsterId,
            level: lv,
            role: isBoss ? 4 : sp.role,
            def,
            x: Math.max(minX + 48, Math.min(maxX - 20, mx)),
            y: Math.max(minY, Math.min(maxY, my)),
            z: 0,
            vz: 0,
            facingLeft: mx >= this.px,
            hp: hpMax,
            hpMax,
            state: 'stay',
            stateMs: (i * 170) % 600,
            hitstunMs: 0,
            aiCooldownMs: 650 + (i % 4) * 260,
            attackDidHit: false,
            deadSent: false,
            fadeMs: 500,
            stunMs: 0,
            freezeMs: 0,
            electroMs: 0,
            electroBonusDmg: 0,
            grabbedByPlayer: false,
          }
          this.monsters.push(live)
          if (isBoss) this.targetMonster = live
        }
        if (!this.targetMonster && this.monsters.length > 0) {
          this.targetMonster = this.monsters[0]
        }
      }
    } finally {
      this.roomLoading = false
      this.client.sendFinishLoading()
    }
  }

  onMonsterDiedPacket(objId: number, drops: GroundDropEntry[]): void {
    const mob = this.monsters.find((m) => m.objId === objId)
    const bx = mob?.x ?? this.px + (this.pFacingLeft ? -48 : 48)
    const by = mob?.y ?? this.py
    if (mob && mob.state !== 'dead') {
      mob.hp = 0
      mob.state = 'dead'
      mob.grabbedByPlayer = false
      mob.deadSent = true
    }

    for (let i = 0; i < drops.length; i++) {
      const d = drops[i]
      if (d.itemId > 0) {
        void this.tooltipEngine.loadItem(d.itemId)
        void this.catalog.getItemIcon(d.itemId)
      }
      const spreadX = ((i % 5) - 2) * 28 + ((i * 7) % 13)
      const spreadY = ((i % 3) - 1) * 12
      this.drops.push({
        objId: d.objId,
        itemId: d.itemId,
        count: d.count,
        x: Math.round(bx + spreadX),
        y: Math.round(by + spreadY),
        z: 6,
        vz: 4.8 + (i % 3) * 0.8,
        pickedSent: false,
      })
    }

    if (this.aliveMonsterCount() === 0) {
      this.clearedRooms.add(`${this.roomX},${this.roomY}`)
      if (this.activeDungeonId === 10000 && this.roomX === this.bossX && this.roomY === this.bossY) {
        setTimeout(() => {
          if (this.activeDungeonId === 10000) this.client.sendTutorialFlag(31, 1)
        }, 900)
      }
    }
  }

  onItemPickedUpPacket(objId: number, isGold: boolean, goldAmount: number): void {
    const idx = this.drops.findIndex((d) => d.objId === objId)
    if (idx >= 0) {
      const d = this.drops[idx]
      this.drops.splice(idx, 1)
      if (isGold || d.itemId === 0) {
        this.dmgTexts.push({
          x: d.x,
          y: d.y - 24,
          text: `+${(goldAmount || d.count).toLocaleString()} 金币`,
          crit: true,
          lifeMs: 950,
        })
      } else {
        const det = this.tooltipEngine.peekItem(d.itemId)
        this.dmgTexts.push({
          x: d.x,
          y: d.y - 28,
          text: `获得 [${det?.name ?? '#' + d.itemId}]`,
          crit: false,
          isHeal: true,
          lifeMs: 1100,
        })
      }
    }
  }

  onBossDiedRankReq(): void {
    this.clearPhase = 'boss_dying'
    const techRate = this.getTechHitRatePct()
    const rawScore = Math.max(
      2600,
      this.killCount * 420 + this.maxCombo * 185 + techRate * 42 - this.hitTakenCount * 140 + 3200,
    )
    let rankCode = 85
    this.computedRankIdx = 2
    if (rawScore >= 8000) { rankCode = 105; this.computedRankIdx = 0 }      // SSS
    else if (rawScore >= 6000) { rankCode = 95; this.computedRankIdx = 1 }  // SS
    else if (rawScore >= 4500) { rankCode = 85; this.computedRankIdx = 2 }  // S
    else if (rawScore >= 3000) { rankCode = 70; this.computedRankIdx = 3 }  // A
    else { rankCode = 55; this.computedRankIdx = 4 }                        // B
    this.client.sendPlayResult(rawScore, rankCode)
  }

  onDungeonClearReward(info: DungeonClearInfo): void {
    this.clearInfo = info
    if (info.freeItemId > 0) {
      void this.tooltipEngine.loadItem(info.freeItemId)
      void this.catalog.getItemIcon(info.freeItemId)
    }
    this.clearPhase = 'summary'
    this.autoFlipTimerMs = 1500
    this.client.sendScoreScrollState()
  }

  enterCardFlipPhase(): void {
    if (this.clearPhase === 'cards') return
    this.clearPhase = 'cards'
    this.client.sendCardSelectRightState()
  }

  onCardState(st: CardSelectState): void {
    this.cardState = st
    if (st.goldItemId > 0) {
      void this.tooltipEngine.loadItem(st.goldItemId)
      void this.catalog.getItemIcon(st.goldItemId)
    }
  }

  onCharacterLiveState(alive: boolean, pctx: DungeonPlayerContext): void {
    this.pAlive = alive
    if (alive) {
      pctx.onModifyHpMp(pctx.hpMax, pctx.mpMax)
      this.invulnMs = 2000
    }
  }

  aliveMonsterCount(): number {
    let n = 0
    for (const m of this.monsters) {
      if (m.state !== 'dead' && m.hp > 0) n++
    }
    return n
  }

  private getTechHitRatePct(): number {
    if (this.totalHitsDealt <= 0) return 0
    return Math.min(99, Math.round((this.bonusTechHits * 100) / Math.max(1, this.totalHitsDealt)))
  }

  /** Live in-dungeon score rank index (0=SSS .. 8=F) matching bottom-right `评分` in native screenshots. */
  private getLiveRankIdx(): number {
    if (this.totalHitsDealt === 0 && this.killCount === 0) return 8 // F
    const score = this.killCount * 360 + this.maxCombo * 165 + this.getTechHitRatePct() * 36 - this.hitTakenCount * 110
    if (score >= 6200) return 0 // SSS
    if (score >= 4600) return 1 // SS
    if (score >= 3400) return 2 // S
    if (score >= 2400) return 3 // A
    if (score >= 1600) return 4 // B
    if (score >= 1000) return 5 // C
    if (score >= 550) return 6  // D
    if (score >= 220) return 7  // E
    return 8                    // F
  }

  private getLearnedSkillLevel(skillId: number, pctx: DungeonPlayerContext): number {
    if (pctx.allSkillSlots) {
      for (const entry of pctx.allSkillSlots.values()) {
        if (entry.skillId === skillId && entry.level > 0) return entry.level
      }
    }
    for (const entry of pctx.quickSkills.values()) {
      if (entry.skillId === skillId && entry.level > 0) return entry.level
    }
    // Lv.30+ Launchers (growType === 2) inherently know Charge Laser Rifle (#41) & Subweapon Hit (#34)
    if ((pctx.selfJob === 2 || pctx.selfJob === 5) && pctx.selfGrowType === 2) {
      if (skillId === 41 && pctx.selfLevel >= 25) return 1
      if (skillId === 34 && pctx.selfLevel >= 18) return 1
    }
    return 0
  }

  // ============================================================================
  // Fixed 60Hz Dungeon Logic Step
  // ============================================================================
  stepDungeon(dtMs: number, snap: FrameInputSnapshot, pctx: DungeonPlayerContext): void {
    if (this.titleBannerMs > 0) this.titleBannerMs = Math.max(0, this.titleBannerMs - dtMs)
    if (this.roomDoorCooldownTicks > 0) this.roomDoorCooldownTicks--
    if (this.invulnMs > 0) this.invulnMs = Math.max(0, this.invulnMs - dtMs)
    if (this.skillCalloutMs > 0) this.skillCalloutMs = Math.max(0, this.skillCalloutMs - dtMs)
    if (this.shakeMs > 0) this.shakeMs = Math.max(0, this.shakeMs - dtMs)
    if (this.miracleVisionMs > 0) {
      this.miracleVisionMs = Math.max(0, this.miracleVisionMs - dtMs)
      this.auraSparkTimerMs -= dtMs
      if (this.auraSparkTimerMs <= 0) {
        this.auraSparkTimerMs = 110
        this.auraSparks.push({
          ox: Math.round((Math.random() - 0.5) * 52),
          oy: -Math.round(8 + Math.random() * 44),
          lifeMs: 520,
        })
      }
    }
    for (let i = this.auraSparks.length - 1; i >= 0; i--) {
      this.auraSparks[i].oy -= 0.65
      this.auraSparks[i].lifeMs -= dtMs
      if (this.auraSparks[i].lifeMs <= 0) this.auraSparks.splice(i, 1)
    }

    for (const [sid, rem] of this.skillCooldownsMs.entries()) {
      if (rem <= dtMs) this.skillCooldownsMs.delete(sid)
      else this.skillCooldownsMs.set(sid, rem - dtMs)
    }

    // Clear Summary -> 4-Card Flip transition & Card Hotkeys 1..8 (matching `reward.img #82`!)
    if (this.clearPhase === 'summary') {
      this.autoFlipTimerMs -= dtMs
      if (this.autoFlipTimerMs <= 0 || snap.justPressedCodes.has('Space') || snap.justPressedCodes.has('Enter')) {
        this.enterCardFlipPhase()
      }
    } else if (this.clearPhase === 'cards') {
      for (let i = 0; i < 4; i++) {
        if (snap.justPressedCodes.has(`Digit${i + 1}`) && this.cardState.freeIdx === 0xff) {
          this.client.sendSelectCard(0, i)
        }
        if (
          snap.justPressedCodes.has(`Digit${i + 5}`) &&
          this.cardState.goldIdx === 0xff &&
          pctx.gold >= (this.clearInfo?.goldCardCost ?? 0)
        ) {
          this.client.sendSelectCard(1, i)
        }
      }
    }

    // Advance PVF .ani VFX, Laser Beams, Projectiles & Floating Damage Numbers
    for (let i = this.aniVfxs.length - 1; i >= 0; i--) {
      this.aniVfxs[i].elapsedMs += dtMs
      if (this.aniVfxs[i].elapsedMs >= this.aniVfxs[i].maxLifeMs) this.aniVfxs.splice(i, 1)
    }
    for (let i = this.beams.length - 1; i >= 0; i--) {
      this.beams[i].elapsedMs += dtMs
      if (this.beams[i].elapsedMs >= this.beams[i].maxLifeMs) this.beams.splice(i, 1)
    }
    for (let i = this.dmgTexts.length - 1; i >= 0; i--) {
      this.dmgTexts[i].y -= 0.48
      this.dmgTexts[i].lifeMs -= dtMs
      if (this.dmgTexts[i].lifeMs <= 0) this.dmgTexts.splice(i, 1)
    }
    for (const br of this.breakables) {
      if (br.state !== 'intact') {
        br.stateMs += dtMs
        if (br.state === 'shaking' && br.stateMs >= 420) {
          br.state = 'intact'
          br.stateMs = 0
        }
      }
    }

    // Bounce ground drops & auto-pickup gold on touch
    for (const d of this.drops) {
      if (d.z > 0 || d.vz !== 0) {
        d.z += d.vz
        d.vz -= 0.55
        if (d.z <= 0) { d.z = 0; d.vz = 0 }
      }
      if (!d.pickedSent && d.itemId === 0 && this.pAlive && Math.hypot(d.x - this.px, d.y - this.py) <= 44) {
        d.pickedSent = true
        this.client.sendGetItem(d.objId, d.x, d.y)
      }
    }

    // Step live PVF projectiles (bullets, Steyr sticky warhead, Quantum reticle/missile, Stinger cluster, Satellite beams)
    this.stepProjectiles(dtMs, snap, pctx)

    if (this.hitstopTicks > 0) {
      this.hitstopTicks--
      return
    }

    if (this.comboExpireMs > 0) {
      this.comboExpireMs -= dtMs
      if (this.comboExpireMs <= 0) this.comboCount = 0
    }
    if (this.comboResetMs > 0) {
      this.comboResetMs -= dtMs
      if (this.comboResetMs <= 0) this.comboStep = 0
    }

    if (this.roomLoading || !this.roomMap) return

    if (!this.pAlive) {
      if (snap.justPressedCodes.has('KeyC') && pctx.coins > 0) {
        this.client.sendUseCoin(pctx.selfActorId)
      }
      return
    }

    // Apply heavy-weapon firing recoil slide
    if (Math.abs(this.recoilVx) > 0.1) {
      this.moveWithinRoom(this.recoilVx, 0)
      this.recoilVx *= 0.82
      if (Math.abs(this.recoilVx) <= 0.1) this.recoilVx = 0
    }

    // Consumable Quickslots 1..6 (Digit1..Digit6 -> bag slots 3..8, active during fighting)
    if (this.clearPhase === 'fighting') {
      for (let i = 0; i < 6; i++) {
        if (snap.justPressedCodes.has(`Digit${i + 1}`)) {
          const bSlot = 3 + i
          if (pctx.bagItems.has(bSlot)) {
            this.client.sendUseStackable(bSlot, 0)
            const healHp = Math.round(pctx.hpMax * 0.35)
            const healMp = Math.round(pctx.mpMax * 0.35)
            pctx.onModifyHpMp(Math.min(pctx.hpMax, pctx.hpCur + healHp), Math.min(pctx.mpMax, pctx.mpCur + healMp))
            this.dmgTexts.push({ x: this.px, y: this.py - 88, text: `+${healHp} HP`, crit: false, isHeal: true, lifeMs: 850 })
          }
        }
      }
    }

    // Jump physics (C key) & Backstep (↓ + C if #169 learned)
    if (snap.justPressedCodes.has('KeyC') && this.pz === 0 && !this.activeAction) {
      if ((snap.mask & INPUT.DOWN) !== 0 && this.getLearnedSkillLevel(169, pctx) > 0) {
        const dir = this.pFacingLeft ? -1 : 1
        this.recoilVx = -dir * 4.4
        this.pvz = 4.2
        this.pMotion = 'jump'
      } else {
        this.pvz = 8.4
      }
    }
    if (this.pz > 0 || this.pvz !== 0) {
      this.pz += this.pvz
      this.pvz -= 0.46
      if (this.pz <= 0) {
        this.pz = 0
        this.pvz = 0
      }
    }

    // Skill Hotkeys: A S D F G H (0..5), F1..F6 (216..221), and Z
    // Cancelable during normal_shot / dash_attack (authentic `强制` cancel passive feel!)
    const canCastSkill =
      this.clearPhase === 'fighting' &&
      (!this.activeAction || this.activeAction.kind === 'normal_shot' || this.activeAction.kind === 'dash_attack')
    if (canCastSkill) {
      const aCodes = ['KeyA', 'KeyS', 'KeyD', 'KeyF', 'KeyG', 'KeyH']
      for (let i = 0; i < 6; i++) {
        if (snap.justPressedCodes.has(aCodes[i])) {
          const sk = pctx.quickSkills.get(i)
          if (sk) this.castPlayerSkill(sk.skillId, sk.level, aCodes[i], pctx)
          break
        }
      }
      for (let i = 0; i < 6; i++) {
        const fCode = `F${i + 1}`
        if (snap.justPressedCodes.has(fCode)) {
          const sk = pctx.quickSkills.get(216 + i)
          if (sk) this.castPlayerSkill(sk.skillId, sk.level, fCode, pctx)
          break
        }
      }
      if (snap.justPressedCodes.has('KeyZ')) {
        const firstSk =
          pctx.quickSkills.get(0) ??
          Array.from(pctx.quickSkills.values())[0] ??
          { skillId: pctx.selfJob === 2 || pctx.selfJob === 5 ? 4 : 1, level: 1, icon: null }
        this.castPlayerSkill(firstSk.skillId, firstSk.level, 'KeyZ', pctx)
      }
    }

    // X key: Pick up nearest ground item if standing on it, else Normal Shot / Aerial Shot / Dash Tackle!
    if (this.clearPhase === 'fighting' && snap.justPressedCodes.has('KeyX')) {
      const nearDrop = this.pz === 0 && !this.activeAction ? this.findNearestItemDrop(54) : null
      if (nearDrop) {
        nearDrop.pickedSent = true
        this.client.sendGetItem(nearDrop.objId, nearDrop.x, nearDrop.y)
      } else if (
        !this.activeAction ||
        (this.activeAction.kind === 'normal_shot' && this.activeAction.phaseMs >= 165)
      ) {
        this.performNormalAttack(pctx)
      }
    }

    // Step Active Multi-Phase Skill / Hold-to-Charge / Spray / Grab Action
    if (this.activeAction) {
      this.stepActiveSkillAction(dtMs, snap, pctx)
    }

    // Player 2.5D movement (allowed when idle, mid-air, OR walking with Flame Pillar `#36`!)
    const mask = snap.mask
    let dx = 0
    let dy = 0
    if (mask & INPUT.LEFT) dx -= 1
    if (mask & INPUT.RIGHT) dx += 1
    if (mask & INPUT.UP) dy -= 1
    if (mask & INPUT.DOWN) dy += 1

    const actionWalk = this.activeAction?.allowWalk ?? false
    const steeringQuantum = this.projectiles.some((p) => p.kind === 'quantum_reticle')
    const canMove = (!this.activeAction && !steeringQuantum) || (this.pz > 0 && !this.activeAction) || actionWalk

    if (canMove && (dx !== 0 || dy !== 0)) {
      if (!actionWalk) {
        if (dx < 0) this.pFacingLeft = true
        else if (dx > 0) this.pFacingLeft = false
      }
      const isDash = !actionWalk && (mask & INPUT.DASH) !== 0
      this.pDashing = isDash
      const spd = Math.max(0.9, Math.min(1.5, pctx.selfMoveSpeed / 85)) * (actionWalk ? 0.78 : 1.0)
      const vx = (isDash ? 4.3 : 2.5) * spd * dx
      const vy = (isDash ? 2.5 : 1.65) * spd * dy
      this.moveWithinRoom(vx, vy)
      if (!this.activeAction) {
        this.pMotion = this.pz > 0 ? 'jump' : isDash ? 'dash' : 'move'
        this.pMotionMs += dtMs
      }
    } else {
      this.pDashing = false
      if (!this.activeAction) {
        this.pMotion = this.pz > 0 ? 'jump' : 'stay'
        this.pMotionMs += dtMs
      }
    }

    // Step Monster AI & Physics
    this.stepMonsters(dtMs, pctx)

    // Check Open Room Gate Transition (`1:48 MOVE_MAP`) when room is cleared!
    if (
      this.clearPhase === 'fighting' &&
      this.roomDoorCooldownTicks <= 0 &&
      this.aliveMonsterCount() === 0 &&
      this.pz === 0 &&
      !this.activeAction
    ) {
      this.checkOpenDoorPortal()
    }

    this.updateCamera()
  }

  private moveWithinRoom(vx: number, vy: number): void {
    const map = this.roomMap
    if (!map) return
    const wr = map.walkRects[0]
    const minX = wr ? wr.x + 12 : 20
    const maxX = wr ? wr.x + wr.w - 12 : map.width - 20
    const minY = wr ? wr.y : 144
    const maxY = wr ? wr.y + wr.h : 348
    this.px = Math.max(minX, Math.min(maxX, this.px + vx))
    this.py = Math.max(minY, Math.min(maxY, this.py + vy))
  }

  private findNearestItemDrop(radius: number): LiveGroundDrop | null {
    let best: LiveGroundDrop | null = null
    let bestD = radius
    for (const d of this.drops) {
      if (d.pickedSent) continue
      const dist = Math.hypot(d.x - this.px, (d.y - this.py) * 1.4)
      if (dist < bestD) {
        bestD = dist
        best = d
      }
    }
    return best
  }

  // ============================================================================
  // 100% PVF-Driven Normal Attack, Heavy Weapons (`蓄力` / Spray / Grab) & Projectiles
  // ============================================================================
  private resolveGunnerBulletAssets(pctx: DungeonPlayerContext, shotMode: 'up' | 'down' | 'jump'): {
    muzzleAni: string
    bulletAni: string
    speed: number
    rangePx: number
    pierce: number
  } {
    const wk = pctx.selfRig?.weaponKey || 'hcan'
    if (wk.includes('hcan')) {
      return {
        muzzleAni:
          shotMode === 'jump'
            ? 'character/gunner/effect/animation/shooteffect/jumphandcannon.ani'
            : shotMode === 'down'
              ? 'character/gunner/effect/animation/shooteffect/downhandcannon.ani'
              : 'character/gunner/effect/animation/shooteffect/uphandcannon.ani',
        bulletAni:
          shotMode === 'jump'
            ? 'passiveobject/character/gunner/animation/jumpbullethandcannon.ani'
            : shotMode === 'down'
              ? 'passiveobject/character/gunner/animation/downbullethandcannon.ani'
              : 'passiveobject/character/gunner/animation/upbullethandcannon.ani',
        speed: 10.5,
        rangePx: 390,
        pierce: 3,
      }
    }
    if (wk.includes('musket')) {
      return {
        muzzleAni: 'character/gunner/effect/animation/shooteffect/upmusket.ani',
        bulletAni: 'passiveobject/character/gunner/animation/bulletmusket.ani',
        speed: 16.5,
        rangePx: 540,
        pierce: 2,
      }
    }
    if (wk.includes('bowgun')) {
      return {
        muzzleAni: 'character/gunner/effect/animation/shooteffect/upbowgun.ani',
        bulletAni: 'passiveobject/character/gunner/animation/bulletbowgun.ani',
        speed: 14.0,
        rangePx: 440,
        pierce: 1,
      }
    }
    return {
      muzzleAni: 'character/gunner/effect/animation/shooteffect/uppistol.ani',
      bulletAni: 'passiveobject/character/gunner/animation/bulletpistol.ani',
      speed: 15.0,
      rangePx: 470,
      pierce: 1,
    }
  }

  private performNormalAttack(pctx: DungeonPlayerContext): void {
    const isGunner = pctx.selfJob === 2 || pctx.selfJob === 5
    const dir: 1 | -1 = this.pFacingLeft ? -1 : 1
    const baseAtk = Math.max(pctx.physAtk, pctx.magAtk, 45 + pctx.selfLevel * 18)

    // 1. Dash Slide Attack (`dashattack` + `dashattackdust1/2.ani`)
    if (this.pDashing && this.pz === 0) {
      this.pDashing = false
      this.recoilVx = dir * 5.2
      this.pMotion = 'dashattack'
      this.pMotionMs = 0
      this.activeAction = {
        kind: 'dash_attack',
        skillId: 0,
        level: 1,
        holdKey: 'KeyX',
        phase: 'fire',
        phaseMs: 0,
        chargeMs: 0,
        fullChargeMs: 0,
        maxHoldMs: 320,
        canCharge: false,
        allowWalk: false,
        aimUp: false,
        isBoostFlame: false,
        baseDamage: Math.round(baseAtk * 1.25),
        tickAccumMs: 0,
        shotsFired: 0,
        grabTarget: null,
        underAnis: [],
        overAnis: isGunner ? ['character/gunner/effect/animation/dashattackdust1.ani'] : [],
      }
      this.applyHitboxDamage(
        this.px + (dir > 0 ? -12 : -96),
        this.px + (dir > 0 ? 96 : 12),
        this.py - 34,
        this.py + 34,
        Math.round(baseAtk * 1.25),
        22,
        3.8,
        'down',
        pctx,
      )
      return
    }

    // 2. Aerial Jump Attack (`jumpattack`)
    if (this.pz > 0) {
      this.pMotion = 'jumpattack'
      this.pMotionMs = 0
      if (isGunner) {
        const bSpec = this.resolveGunnerBulletAssets(pctx, 'jump')
        this.pvz = Math.max(this.pvz, 2.5) // authentic Hand Cannon aerial shot hover recoil!
        this.recoilVx = -dir * 1.6
        this.aniVfxs.push({
          anis: [bSpec.muzzleAni],
          x: this.px,
          y: this.py,
          z: this.pz,
          flipX: this.pFacingLeft,
          elapsedMs: 0,
          maxLifeMs: 220,
          followPlayer: true,
        })
        this.projectiles.push({
          kind: 'bullet',
          anis: [bSpec.bulletAni],
          x: this.px + dir * 42,
          y: this.py,
          z: Math.max(12, this.pz + 42),
          vx: dir * bSpec.speed * 0.86,
          vy: 0,
          vz: -4.6,
          dir,
          elapsedMs: 0,
          maxLifeMs: 420,
          damage: Math.round(baseAtk * 1.15),
          knockbackX: 16,
          launchVz: 2.2,
          reaction: 'damage',
          pierceLeft: bSpec.pierce,
          hitMobIds: new Set(),
        })
      } else {
        this.applyHitboxDamage(
          this.px + (dir > 0 ? -16 : -110),
          this.px + (dir > 0 ? 110 : 16),
          this.py - 38,
          this.py + 38,
          Math.round(baseAtk * 1.2),
          16,
          0,
          'damage',
          pctx,
        )
      }
      return
    }

    // 3. Ground Combo (`attack1` -> `attack2` -> `attack1shootdown` / `attack3`)
    this.comboStep = (this.comboStep % 3) + 1
    this.comboResetMs = 700
    const motion: PaperdollMotion =
      isGunner
        ? this.comboStep === 1
          ? 'attack1'
          : this.comboStep === 2
            ? 'attack2'
            : 'attack1shootdown'
        : this.comboStep === 1
          ? 'attack1'
          : this.comboStep === 2
            ? 'attack2'
            : 'attack3'
    this.pMotion = motion
    this.pMotionMs = 0

    const mult = this.comboStep === 3 ? 1.42 : this.comboStep === 2 ? 1.16 : 1.0
    this.activeAction = {
      kind: 'normal_shot',
      skillId: 0,
      level: 1,
      holdKey: 'KeyX',
      phase: 'fire',
      phaseMs: 0,
      chargeMs: 0,
      fullChargeMs: 0,
      maxHoldMs: isGunner && (pctx.selfRig?.weaponKey || '').includes('hcan') ? 310 : 240,
      canCharge: false,
      allowWalk: false,
      aimUp: false,
      isBoostFlame: false,
      baseDamage: Math.round(baseAtk * mult),
      tickAccumMs: 0,
      shotsFired: 1,
      grabTarget: null,
      underAnis: [],
      overAnis: [],
    }

    if (isGunner) {
      const shotMode = this.comboStep === 3 ? 'down' : 'up'
      const bSpec = this.resolveGunnerBulletAssets(pctx, shotMode)
      const isHandCannon = (pctx.selfRig?.weaponKey || 'hcan').includes('hcan')
      if (isHandCannon) this.recoilVx = -dir * 1.4
      this.aniVfxs.push({
        anis: [bSpec.muzzleAni],
        x: this.px,
        y: this.py,
        z: 0,
        flipX: this.pFacingLeft,
        elapsedMs: 0,
        maxLifeMs: 220,
        followPlayer: true,
      })
      this.projectiles.push({
        kind: 'bullet',
        anis: [bSpec.bulletAni],
        x: this.px + dir * 48,
        y: this.py,
        z: shotMode === 'down' ? 28 : 54,
        vx: dir * bSpec.speed,
        vy: 0,
        vz: shotMode === 'down' ? -1.4 : 0,
        dir,
        elapsedMs: 0,
        maxLifeMs: Math.round((bSpec.rangePx / bSpec.speed) * 16.67),
        damage: Math.round(baseAtk * mult),
        knockbackX: isHandCannon ? 22 : 10,
        launchVz: isHandCannon && this.comboStep === 3 ? 3.8 : 0,
        reaction: isHandCannon && this.comboStep === 3 ? 'down' : 'damage',
        pierceLeft: bSpec.pierce,
        hitMobIds: new Set(),
      })
    } else {
      this.applyHitboxDamage(
        this.px + (dir > 0 ? -10 : -130),
        this.px + (dir > 0 ? 130 : 10),
        this.py - 42,
        this.py + 42,
        Math.round(baseAtk * mult),
        this.comboStep === 3 ? 28 : 12,
        this.comboStep === 3 ? 4.4 : 0,
        this.comboStep === 3 ? 'down' : 'damage',
        pctx,
      )
    }
  }

  private castPlayerSkill(skillId: number, level: number, holdKey: string, pctx: DungeonPlayerContext): void {
    const remCd = this.skillCooldownsMs.get(skillId) ?? 0
    if (remCd > 0) {
      pctx.onToast(`技能冷却中 (${(remCd / 1000).toFixed(1)}s)`, 65)
      return
    }
    const det = this.tooltipEngine.peekSkill(pctx.selfJob, skillId)
    void this.catalog.loadSkillCombatSpec(pctx.selfJob, skillId)
    const lvIdx = Math.max(0, level - 1)
    const mpCost = det?.mpValues[Math.min(lvIdx, (det.mpValues.length || 1) - 1)] ?? (16 + level * 3)
    const cdMs = Math.max(700, Math.min(25000, det?.cdValuesMs[Math.min(lvIdx, (det?.cdValuesMs.length || 1) - 1)] || 2400))

    if (pctx.mpCur < mpCost) {
      pctx.onToast('MP 不足，无法施放技能', 85)
      return
    }

    pctx.onModifyHpMp(pctx.hpCur, Math.max(0, pctx.mpCur - mpCost))
    this.skillCooldownsMs.set(skillId, cdMs)
    const skName = det?.name ?? `技能 #${skillId}`
    this.activeSkillCallout = skName
    this.skillCalloutMs = 950

    const isGunner = pctx.selfJob === 2 || pctx.selfJob === 5
    const buffMul = this.miracleVisionMs > 0 ? 1.26 : 1.0
    const rawAtk = Math.max(pctx.physAtk, pctx.magAtk, 65 + pctx.selfLevel * 22)
    const baseSkillDmg = Math.round(rawAtk * (1.65 + level * 0.13) * buffMul)
    const dir: 1 | -1 = this.pFacingLeft ? -1 : 1

    if (isGunner) {
      // 1. #62 潜能爆发 (Miracle Vision Buff)
      if (skillId === 62 || skName.includes('潜能爆发')) {
        this.miracleVisionMs = 35000
        this.pMotion = 'buff'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'buff',
          skillId,
          level,
          holdKey,
          phase: 'fire',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: 520,
          canCharge: false,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: 0,
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: [],
          overAnis: [
            'character/gunner/effect/animation/subweaponstuckdown.ani',
            'character/gunner/effect/animation/subweaponstuckdown/eye_effect.ani',
            'character/gunner/effect/animation/subweaponstuckdown/hand_effect.ani',
          ],
        }
        return
      }

      // 2. #39 激光炮 (+ #41 蓄电激光炮 Hold-to-Charge!) — Matches `media_1798301456841_8c72e1ce.jpg`
      if (skillId === 39 || skName.includes('激光炮')) {
        const hasCharge = this.getLearnedSkillLevel(41, pctx) > 0
        this.triggerSubweaponDrawHit(pctx, rawAtk)
        this.pMotion = 'subweaponfrontrapid1'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'laser',
          skillId,
          level,
          holdKey,
          phase: 'draw',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 600,
          maxHoldMs: 2400,
          canCharge: hasCharge,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 2.25),
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: ['character/gunner/effect/animation/subweapon/laserrifleeffect/frontrapid1a.ani'],
          overAnis: ['character/gunner/effect/animation/subweapon/laserrifleeffect/frontrapid1b.ani'],
        }
        return
      }

      // 3. #13 M-3喷火器 & #36 聚焦喷火器 (Hold to spray, #36 walks while spraying!)
      if (skillId === 13 || skillId === 36 || skName.includes('喷火器')) {
        const isBoost = skillId === 36 || skName.includes('聚焦')
        const subDir = isBoost ? 'flamethrowerboost' : 'flamethrower'
        this.triggerSubweaponDrawHit(pctx, rawAtk)
        this.pMotion = 'subweaponfrontrapid1'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'flamethrower',
          skillId,
          level,
          holdKey,
          phase: 'draw',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: isBoost ? 4200 : 2600,
          canCharge: false,
          allowWalk: isBoost,
          aimUp: false,
          isBoostFlame: isBoost,
          baseDamage: Math.round(baseSkillDmg * (isBoost ? 0.44 : 0.36)),
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: [`character/gunner/effect/animation/subweapon/${subDir}/frontrapid1a.ani`],
          overAnis: [
            `character/gunner/effect/animation/subweapon/${subDir}/frontrapid1b.ani`,
            `character/gunner/effect/animation/subweapon/${subDir}/fire_start.ani`,
          ],
        }
        return
      }

      // 4. #12 M-137格林机枪 (Hold rapid-fire + ↑ upward aim!)
      if (skillId === 12 || skName.includes('格林机枪')) {
        this.triggerSubweaponDrawHit(pctx, rawAtk)
        this.pMotion = 'subweaponfrontrapid1'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'gatling',
          skillId,
          level,
          holdKey,
          phase: 'draw',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: 2000,
          canCharge: false,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 0.28),
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: ['character/gunner/effect/animation/subweapon/gatling/frontrapid1a.ani'],
          overAnis: ['character/gunner/effect/animation/subweapon/gatling/frontrapid1b.ani'],
        }
        return
      }

      // 5. #14 BBQ (Knee Grab + Invuln + 10-shot Aerial Gatling Juggle!)
      if (skillId === 14 || skName.toUpperCase().includes('BBQ')) {
        this.pMotion = 'aerialknee'
        this.pMotionMs = 0
        this.recoilVx = dir * 3.2
        this.activeAction = {
          kind: 'bbq',
          skillId,
          level,
          holdKey,
          phase: 'draw',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: 1350,
          canCharge: false,
          allowWalk: false,
          aimUp: true,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 0.34),
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: [],
          overAnis: ['character/gunner/effect/animation/aerialkneekick.ani'],
        }
        return
      }

      // 6. #40 反坦克炮 (Steyr AMR Sticky Delayed Explosion!)
      if (skillId === 40 || skName.includes('反坦克炮')) {
        this.triggerSubweaponDrawHit(pctx, rawAtk)
        this.pMotion = 'subweaponfrontonce1'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'steyr',
          skillId,
          level,
          holdKey,
          phase: 'draw',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: 560,
          canCharge: false,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 2.15),
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: ['character/gunner/effect/animation/subweapon/steyrheavyrifle/frontonce1a.ani'],
          overAnis: ['character/gunner/effect/animation/subweapon/steyrheavyrifle/frontonce1b.ani'],
        }
        return
      }

      // 7. #45 量子爆弹 (Steerable Ground Reticle -> Falling Nuclear Warhead -> Mushroom Cloud + Electrocution!)
      if (skillId === 45 || skName.includes('量子爆弹')) {
        this.pMotion = 'subweaponuponce1'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'quantum',
          skillId,
          level,
          holdKey,
          phase: 'fire',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: 520,
          canCharge: false,
          allowWalk: false,
          aimUp: true,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 3.1),
          tickAccumMs: 0,
          shotsFired: 1,
          grabTarget: null,
          underAnis: [],
          overAnis: [],
        }
        const wr = this.roomMap?.walkRects[0]
        const tx = Math.max(wr ? wr.x + 40 : 40, Math.min(wr ? wr.x + wr.w - 40 : 840, this.px + dir * 220))
        this.projectiles.push({
          kind: 'quantum_reticle',
          anis: [
            'passiveobject/common/animation/gunnertargetwarningterriblenormal.ani',
            'passiveobject/common/animation/gunnertargetwarningterribledodge.ani',
          ],
          x: tx,
          y: this.py,
          z: 0,
          vx: 0,
          vy: 0,
          vz: 0,
          dir,
          elapsedMs: 0,
          maxLifeMs: 580,
          damage: Math.round(baseSkillDmg * 3.1),
          knockbackX: 36,
          launchVz: 6.2,
          reaction: 'down',
          pierceLeft: 99,
          hitMobIds: new Set(),
          statusKind: 'electro',
        })
        return
      }

      // 8. #71 X-1压缩量子炮 (Hold-to-Charge + Monster Vacuum Suction + Dark Sphere Blast!)
      if (skillId === 71 || skName.includes('压缩量子')) {
        this.triggerSubweaponDrawHit(pctx, rawAtk)
        this.pMotion = 'extruderready'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'extruder',
          skillId,
          level,
          holdKey,
          phase: 'draw',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 800,
          maxHoldMs: 2200,
          canCharge: true,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 3.45),
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: ['character/gunner/effect/animation/extruder/bodyready1.ani'],
          overAnis: [
            'character/gunner/effect/animation/extruder/bodyready2.ani',
            'character/gunner/effect/animation/extruder/glowready.ani',
          ],
        }
        return
      }

      // 9. #75 FM-92刺弹炮 (Upward Carrier Rocket -> Hold-Delay Split -> 4 Homing Cluster Warheads!)
      if (skillId === 75 || skillId === 80 || skName.includes('刺弹')) {
        this.triggerSubweaponDrawHit(pctx, rawAtk)
        this.pMotion = 'subweaponuponce1'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'stinger',
          skillId,
          level,
          holdKey,
          phase: 'draw',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: 560,
          canCharge: false,
          allowWalk: false,
          aimUp: true,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 0.92),
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: ['character/gunner/effect/animation/subweapon/stinger/uponce1a.ani'],
          overAnis: ['character/gunner/effect/animation/subweapon/stinger/uponce1b.ani'],
        }
        return
      }

      // 10. #73 加农炮 (Hold-to-Charge Heavy Cannonball!)
      if (skillId === 73 || skName.includes('加农炮')) {
        this.pMotion = 'subweaponfrontrapid2'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'cannon',
          skillId,
          level,
          holdKey,
          phase: 'charge',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 450,
          maxHoldMs: 1200,
          canCharge: true,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 2.1),
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: [],
          overAnis: [
            'character/gunner/effect/animation/cannonball/charge1.ani',
            'character/gunner/effect/animation/cannonball/charge2.ani',
          ],
        }
        return
      }

      // 11. #54 卫星射线 (狂暴者 Awakening — 5 Autonomous Tracking Satellite Beams!)
      if (skillId === 54 || skName.includes('卫星射线')) {
        this.pMotion = 'buff'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'buff',
          skillId,
          level,
          holdKey,
          phase: 'fire',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: 560,
          canCharge: false,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: 0,
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: [],
          overAnis: [
            'character/gunner/effect/animation/satelaser/cast1.ani',
            'character/gunner/effect/animation/satelaser/cast2.ani',
          ],
        }
        for (let b = 0; b < 5; b++) {
          const ang = (b / 5) * Math.PI * 2
          this.projectiles.push({
            kind: 'satellite_beam',
            anis: [
              'passiveobject/character/gunner/animation/satelasermove.ani',
              'passiveobject/character/gunner/animation/satelasertile.ani',
              'passiveobject/character/gunner/animation/satelasercrashfloor.ani',
              'passiveobject/character/gunner/animation/satelaserburndodge.ani',
            ],
            x: this.px + dir * 130 + Math.cos(ang) * 48,
            y: this.py + Math.sin(ang) * 28,
            z: 0,
            vx: 0,
            vy: 0,
            vz: 0,
            dir,
            elapsedMs: b * 90,
            maxLifeMs: 8500,
            damage: Math.round(baseSkillDmg * 0.42),
            knockbackX: 4,
            launchVz: 0,
            reaction: 'damage',
            pierceLeft: 999,
            hitMobIds: new Set(),
            tickAccumMs: b * 45,
          })
        }
        return
      }

      // 12. #6 踏射 (Punisher Grab + 5 Downward Shots + Shockwave!)
      if (skillId === 6 || skName.includes('踏射')) {
        this.pMotion = 'trytread'
        this.pMotionMs = 0
        this.recoilVx = dir * 2.6
        this.activeAction = {
          kind: 'punisher',
          skillId,
          level,
          holdKey,
          phase: 'draw',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: 1150,
          canCharge: false,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 0.36),
          tickAccumMs: 0,
          shotsFired: 0,
          grabTarget: null,
          underAnis: [],
          overAnis: ['character/gunner/effect/animation/trytread.ani'],
        }
        return
      }

      // 13. #56 G-14手雷 / #57 感电手雷 / #58 冰冻手雷
      if (skillId === 56 || skillId === 57 || skillId === 58 || skName.includes('手雷')) {
        const isElectro = skillId === 57 || skName.includes('感电')
        const isFreeze = skillId === 58 || skName.includes('冰冻')
        this.pMotion = 'throw2'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'grenade',
          skillId,
          level,
          holdKey,
          phase: 'fire',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: 320,
          canCharge: false,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 1.75),
          tickAccumMs: 0,
          shotsFired: 1,
          grabTarget: null,
          underAnis: [],
          overAnis: [],
        }
        const gAni = isElectro
          ? 'passiveobject/character/gunner/animation/grenadelight.ani'
          : isFreeze
            ? 'passiveobject/character/gunner/animation/grenadewater.ani'
            : 'passiveobject/character/gunner/animation/grenadenone.ani'
        this.projectiles.push({
          kind: 'grenade',
          anis: [gAni],
          x: this.px + dir * 26,
          y: this.py,
          z: 58 + this.pz,
          vx: dir * 6.4,
          vy: 0,
          vz: 4.8,
          dir,
          elapsedMs: 0,
          maxLifeMs: 900,
          damage: Math.round(baseSkillDmg * 1.85),
          knockbackX: 24,
          launchVz: 4.8,
          reaction: 'down',
          pierceLeft: 99,
          hitMobIds: new Set(),
          statusKind: isElectro ? 'electro' : isFreeze ? 'freeze' : undefined,
        })
        return
      }

      // 14. #47 浮空弹 (Rising Shot)
      if (skillId === 47 || skName.includes('浮空弹')) {
        this.pMotion = 'attack1'
        this.pMotionMs = 0
        this.activeAction = {
          kind: 'normal_shot',
          skillId,
          level,
          holdKey,
          phase: 'fire',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: 280,
          canCharge: false,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: baseSkillDmg,
          tickAccumMs: 0,
          shotsFired: 1,
          grabTarget: null,
          underAnis: [],
          overAnis: ['character/gunner/effect/animation/liftshotup.ani'],
        }
        this.projectiles.push({
          kind: 'bullet',
          anis: ['character/gunner/effect/animation/bullet/liftshot.ani'],
          x: this.px + dir * 46,
          y: this.py,
          z: 48,
          vx: dir * 13.5,
          vy: 0,
          vz: 0,
          dir,
          elapsedMs: 0,
          maxLifeMs: 420,
          damage: Math.round(baseSkillDmg * 1.45),
          knockbackX: 14,
          launchVz: 6.8,
          reaction: 'down',
          pierceLeft: 2,
          hitMobIds: new Set(),
        })
        return
      }

      // 15. #4 膝撞 / #7 瞬踢 (Stun!) / #3 回旋踢
      if (skillId === 4 || skillId === 7 || skillId === 3 || skName.includes('膝撞') || skName.includes('瞬踢') || skName.includes('回旋踢')) {
        const isMach = skillId === 7 || skName.includes('瞬踢')
        const isWindmill = skillId === 3 || skName.includes('回旋踢')
        this.pMotion = isWindmill ? 'windmillroll' : 'fastknee'
        this.pMotionMs = 0
        if (!isMach && !isWindmill) this.recoilVx = dir * 2.8
        const effAni = isWindmill
          ? 'character/gunner/effect/animation/windmilldodge.ani'
          : isMach
            ? 'character/gunner/effect/animation/turningshoot.ani'
            : 'character/gunner/effect/animation/fastknee.ani'
        this.activeAction = {
          kind: 'melee',
          skillId,
          level,
          holdKey,
          phase: 'fire',
          phaseMs: 0,
          chargeMs: 0,
          fullChargeMs: 0,
          maxHoldMs: isWindmill ? 440 : 320,
          canCharge: false,
          allowWalk: false,
          aimUp: false,
          isBoostFlame: false,
          baseDamage: Math.round(baseSkillDmg * 1.55),
          tickAccumMs: 0,
          shotsFired: 1,
          grabTarget: null,
          underAnis: isWindmill ? ['character/gunner/effect/animation/windmilldust1.ani'] : [],
          overAnis: [effAni],
        }
        this.applyHitboxDamage(
          this.px + (isWindmill ? -105 : dir > 0 ? -16 : -108),
          this.px + (isWindmill ? 105 : dir > 0 ? 108 : 16),
          this.py - 44,
          this.py + 44,
          Math.round(baseSkillDmg * 1.55),
          isMach ? 54 : 18,
          isMach ? 1.8 : isWindmill ? 2.4 : 6.0,
          isMach ? 'damage' : 'down',
          pctx,
          isMach ? 'stun' : undefined,
        )
        return
      }
    }

    // Generic PVF class skill execution (uses real paperdoll attack/skill motion + PVF explosion/slash .ani!)
    this.pMotion = 'attack2'
    this.pMotionMs = 0
    this.activeAction = {
      kind: 'melee',
      skillId,
      level,
      holdKey,
      phase: 'fire',
      phaseMs: 0,
      chargeMs: 0,
      fullChargeMs: 0,
      maxHoldMs: 360,
      canCharge: false,
      allowWalk: false,
      aimUp: false,
      isBoostFlame: false,
      baseDamage: Math.round(baseSkillDmg * 2.1),
      tickAccumMs: 0,
      shotsFired: 1,
      grabTarget: null,
      underAnis: [],
      overAnis: ['passiveobject/common/animation/fireexplosion.ani'],
    }
    this.applyHitboxDamage(
      this.px + (dir > 0 ? -30 : -260),
      this.px + (dir > 0 ? 260 : 30),
      this.py - 64,
      this.py + 64,
      Math.round(baseSkillDmg * 2.1),
      32,
      4.8,
      'down',
      pctx,
    )
  }

  /** #34 重火器拔击 (Subweapon Draw Hit): close-range knockback swing when drawing a heavy weapon! */
  private triggerSubweaponDrawHit(pctx: DungeonPlayerContext, rawAtk: number): void {
    const lv = this.getLearnedSkillLevel(34, pctx)
    if (lv <= 0) return
    const dir = this.pFacingLeft ? -1 : 1
    this.aniVfxs.push({
      anis: ['character/gunner/effect/animation/hitonsubweapon.ani'],
      x: this.px,
      y: this.py,
      z: 0,
      flipX: this.pFacingLeft,
      elapsedMs: 0,
      maxLifeMs: 260,
      followPlayer: true,
    })
    this.applyHitboxDamage(
      this.px + (dir > 0 ? -8 : -92),
      this.px + (dir > 0 ? 92 : 8),
      this.py - 36,
      this.py + 36,
      Math.round(rawAtk * (0.75 + lv * 0.12)),
      42,
      0,
      'damage',
      pctx,
    )
  }

  private stepActiveSkillAction(dtMs: number, snap: FrameInputSnapshot, pctx: DungeonPlayerContext): void {
    const act = this.activeAction
    if (!act) return
    act.phaseMs += dtMs
    this.pMotionMs += dtMs
    const dir: 1 | -1 = this.pFacingLeft ? -1 : 1
    const isHeld = snap.heldCodes.has(act.holdKey)

    // 1. Simple single-phase actions (normal_shot, dash_attack, melee, grenade, buff, quantum)
    if (
      act.kind === 'normal_shot' ||
      act.kind === 'dash_attack' ||
      act.kind === 'melee' ||
      act.kind === 'grenade' ||
      act.kind === 'buff' ||
      act.kind === 'quantum'
    ) {
      if (act.kind === 'quantum' && act.phaseMs >= 240) this.pMotion = 'subweaponuponce2'
      if (act.phaseMs >= act.maxHoldMs) {
        this.activeAction = null
      }
      return
    }

    // 2. #39 激光炮 + #41 蓄电激光炮 (`draw` -> `charge` while held -> `fire` tiled beam!)
    if (act.kind === 'laser') {
      if (act.phase === 'draw' && act.phaseMs >= 240) {
        if (act.canCharge && isHeld) {
          act.phase = 'charge'
          act.phaseMs = 0
          act.chargeMs = 0
          this.pMotion = 'subweaponfrontrapid2'
          this.pMotionMs = 0
        } else {
          this.fireLaserRifle(act, false, pctx)
        }
        return
      }
      if (act.phase === 'charge') {
        act.chargeMs += dtMs
        if (act.chargeMs < act.fullChargeMs) {
          act.underAnis = ['character/gunner/effect/animation/subweapon/laserrifleeffect/frontrapid2a.ani']
          act.overAnis = [
            'character/gunner/effect/animation/subweapon/laserrifleeffect/frontrapid2b.ani',
            'character/gunner/effect/animation/subweapon/laserrifleeffect/chargingeffect.ani',
            'character/gunner/effect/animation/subweapon/laserrifleeffect/charge_part.ani',
          ]
        } else if (act.chargeMs < act.fullChargeMs + 180) {
          act.underAnis = ['character/gunner/effect/animation/subweapon/laserrifleeffect/frontrapid2a.ani']
          act.overAnis = [
            'character/gunner/effect/animation/subweapon/laserrifleeffect/fullcharge_change.ani',
            'character/gunner/effect/animation/subweapon/laserrifleeffect/chargefulleffect.ani',
            'character/gunner/effect/animation/subweapon/laserrifleeffect/charge_part.ani',
          ]
        } else {
          act.underAnis = ['character/gunner/effect/animation/subweapon/laserrifleeffect/frontrapid2a.ani']
          act.overAnis = [
            'character/gunner/effect/animation/subweapon/laserrifleeffect/fullcharge_charge.ani',
            'character/gunner/effect/animation/subweapon/laserrifleeffect/laserriflefullcharge1.ani',
            'character/gunner/effect/animation/subweapon/laserrifleeffect/laserriflefullcharge2.ani',
            'character/gunner/effect/animation/subweapon/laserrifleeffect/charge_part.ani',
          ]
        }
        if (!isHeld || act.chargeMs >= act.maxHoldMs) {
          this.fireLaserRifle(act, act.chargeMs >= act.fullChargeMs, pctx)
        }
        return
      }
      if (act.phase === 'fire' && act.phaseMs >= 380) {
        this.activeAction = null
      }
      return
    }

    // 3. #13 M-3喷火器 & #36 聚焦喷火器 (`draw` -> `loop` while held -> `end`)
    if (act.kind === 'flamethrower') {
      const subDir = act.isBoostFlame ? 'flamethrowerboost' : 'flamethrower'
      if (act.phase === 'draw' && act.phaseMs >= 220) {
        act.phase = 'loop'
        act.phaseMs = 0
        act.tickAccumMs = 180
        this.pMotion = 'subweaponfrontrapid2'
        this.pMotionMs = 0
        act.underAnis = [`character/gunner/effect/animation/subweapon/${subDir}/frontrapid2a.ani`]
        act.overAnis = [
          `character/gunner/effect/animation/subweapon/${subDir}/frontrapid2b.ani`,
          `character/gunner/effect/animation/subweapon/${subDir}/weapon_glow.ani`,
          `character/gunner/effect/animation/subweapon/${subDir}/fire_loop.ani`,
          `character/gunner/effect/animation/subweapon/${subDir}/fire_glow_loop.ani`,
        ]
        return
      }
      if (act.phase === 'loop') {
        act.tickAccumMs += dtMs
        const tickInterval = act.isBoostFlame ? 170 : 220
        const reachX = act.isBoostFlame ? 410 : 290
        if (act.tickAccumMs >= tickInterval) {
          act.tickAccumMs -= tickInterval
          this.applyHitboxDamage(
            this.px + (dir > 0 ? 18 : -reachX),
            this.px + (dir > 0 ? reachX : -18),
            this.py - 48,
            this.py + 48,
            act.baseDamage,
            7,
            0,
            'damage',
            pctx,
          )
        }
        if ((!isHeld && act.phaseMs >= 620) || act.phaseMs >= act.maxHoldMs) {
          act.phase = 'end'
          act.phaseMs = 0
          act.allowWalk = false
          act.overAnis = [
            `character/gunner/effect/animation/subweapon/${subDir}/frontrapid2b.ani`,
            `character/gunner/effect/animation/subweapon/${subDir}/fire_end.ani`,
          ]
        }
        return
      }
      if (act.phase === 'end' && act.phaseMs >= 220) {
        this.activeAction = null
      }
      return
    }

    // 4. #12 M-137格林机枪 (Hold rapid-fire + ArrowUp toggles upward stream!)
    if (act.kind === 'gatling') {
      if (act.phase === 'draw' && act.phaseMs >= 180) {
        act.phase = 'loop'
        act.phaseMs = 0
        act.tickAccumMs = 100
      }
      if (act.phase === 'loop') {
        const upNow = (snap.mask & INPUT.UP) !== 0
        act.aimUp = upNow
        this.pMotion = upNow ? 'subweaponuprapid2' : 'subweaponfrontrapid2'
        act.underAnis = [
          upNow
            ? 'character/gunner/effect/animation/subweapon/gatling/uprapid2a.ani'
            : 'character/gunner/effect/animation/subweapon/gatling/frontrapid2a.ani',
        ]
        act.overAnis = upNow
          ? [
              'character/gunner/effect/animation/subweapon/gatling/uprapid2b.ani',
              'character/gunner/effect/animation/gatlinggunshootup.ani',
              'character/gunner/effect/animation/gatlingshell.ani',
            ]
          : [
              'character/gunner/effect/animation/subweapon/gatling/frontrapid2b.ani',
              'character/gunner/effect/animation/gatlinggunshootfront.ani',
              'character/gunner/effect/animation/gatlingshell.ani',
            ]
        act.tickAccumMs += dtMs
        if (act.tickAccumMs >= 95 && act.shotsFired < 20) {
          act.tickAccumMs -= 95
          act.shotsFired++
          this.projectiles.push({
            kind: 'gatling',
            anis: [
              upNow
                ? 'passiveobject/character/gunner/animation/subweaponbulletgatlingup.ani'
                : 'passiveobject/character/gunner/animation/subweaponbulletgatlingfront.ani',
            ],
            x: this.px + dir * 56,
            y: this.py + ((act.shotsFired % 3) - 1) * 5,
            z: upNow ? 64 : 46,
            vx: dir * (upNow ? 12.5 : 16.5),
            vy: 0,
            vz: upNow ? 6.5 : 0,
            dir,
            elapsedMs: 0,
            maxLifeMs: 420,
            damage: act.baseDamage,
            knockbackX: 8,
            launchVz: upNow ? 2.4 : 0,
            reaction: 'damage',
            pierceLeft: 2,
            hitMobIds: new Set(),
          })
        }
        if ((!isHeld && act.phaseMs >= 550) || act.phaseMs >= act.maxHoldMs || act.shotsFired >= 20) {
          this.activeAction = null
        }
      }
      return
    }

    // 5. #14 BBQ (Knee Grab -> 10-shot Aerial Gatling Juggle!)
    if (act.kind === 'bbq') {
      if (act.phase === 'draw') {
        if (!act.grabTarget && act.phaseMs >= 80 && act.phaseMs <= 240) {
          const hit = this.findGrabbableMonsterInBox(
            this.px + (dir > 0 ? -16 : -88),
            this.px + (dir > 0 ? 88 : 16),
            this.py - 38,
            this.py + 38,
          )
          if (hit) {
            act.grabTarget = hit
            hit.grabbedByPlayer = true
            hit.x = this.px + dir * 56
            hit.y = this.py
            hit.z = 115
            hit.vz = 4.2
            this.invulnMs = 1500
            this.damageSingleMonster(hit, Math.round(act.baseDamage * 1.4), 0, 4.5, 'down', pctx)
            act.phase = 'loop'
            act.phaseMs = 0
            act.tickAccumMs = 90
            this.pMotion = 'subweaponuprapid2'
            this.pMotionMs = 0
            act.underAnis = ['character/gunner/effect/animation/subweapon/gatling/uprapid2a.ani']
            act.overAnis = [
              'character/gunner/effect/animation/subweapon/gatling/uprapid2b.ani',
              'character/gunner/effect/animation/gatlinggunshootup.ani',
              'character/gunner/effect/animation/gatlingshell.ani',
            ]
            return
          }
        }
        if (act.phaseMs >= 300) {
          this.activeAction = null
        }
        return
      }
      if (act.phase === 'loop') {
        const gt = act.grabTarget
        act.tickAccumMs += dtMs
        if (gt && gt.state !== 'dead') {
          gt.x = this.px + dir * 56
          gt.y = this.py
          gt.z = Math.max(122, Math.min(162, gt.z))
        }
        if (act.tickAccumMs >= 92 && act.shotsFired < 10) {
          act.tickAccumMs -= 92
          act.shotsFired++
          const isLast = act.shotsFired === 10
          if (gt && gt.hp > 0) {
            if (isLast) gt.grabbedByPlayer = false
            this.aniVfxs.push({
              anis: ['character/gunner/effect/animation/hiteffect/gatlingup.ani'],
              x: gt.x,
              y: gt.y,
              z: gt.z + 24,
              flipX: this.pFacingLeft,
              elapsedMs: 0,
              maxLifeMs: 220,
            })
            this.damageSingleMonster(
              gt,
              isLast ? Math.round(act.baseDamage * 1.8) : act.baseDamage,
              isLast ? 56 : 0,
              isLast ? 5.8 : 2.8,
              'down',
              pctx,
            )
          }
        }
        if (act.shotsFired >= 10 && act.phaseMs >= 1020) {
          if (gt) gt.grabbedByPlayer = false
          this.activeAction = null
        }
      }
      return
    }

    // 6. #6 踏射 (Punisher Grab -> 5 Rapid Ground Shots + Splash!)
    if (act.kind === 'punisher') {
      if (act.phase === 'draw') {
        if (!act.grabTarget && act.phaseMs >= 60 && act.phaseMs <= 230) {
          const hit = this.findGrabbableMonsterInBox(
            this.px + (dir > 0 ? -16 : -78),
            this.px + (dir > 0 ? 78 : 16),
            this.py - 36,
            this.py + 36,
          )
          if (hit) {
            act.grabTarget = hit
            hit.grabbedByPlayer = true
            hit.x = this.px + dir * 24
            hit.y = this.py
            hit.z = 0
            hit.state = 'down'
            this.invulnMs = 1300
            act.phase = 'loop'
            act.phaseMs = 0
            act.tickAccumMs = 120
            this.pMotion = 'treadshoot'
            this.pMotionMs = 0
            act.overAnis = [
              'character/gunner/effect/animation/tread.ani',
              'character/gunner/effect/animation/shooteffect/treadhandcannon.ani',
            ]
            return
          }
        }
        if (act.phaseMs >= 280) this.activeAction = null
        return
      }
      if (act.phase === 'loop') {
        const gt = act.grabTarget
        act.tickAccumMs += dtMs
        if (act.tickAccumMs >= 145 && act.shotsFired < 5) {
          act.tickAccumMs -= 145
          act.shotsFired++
          const isLast = act.shotsFired === 5
          if (gt && gt.hp > 0) {
            if (isLast) gt.grabbedByPlayer = false
            this.damageSingleMonster(gt, act.baseDamage, isLast ? 44 : 0, isLast ? 3.5 : 0, 'down', pctx)
          }
          if (isLast) {
            this.applyHitboxDamage(
              this.px - 96,
              this.px + 96,
              this.py - 48,
              this.py + 48,
              Math.round(act.baseDamage * 1.5),
              36,
              3.4,
              'down',
              pctx,
            )
          }
        }
        if (act.shotsFired >= 5 && act.phaseMs >= 840) {
          if (gt) gt.grabbedByPlayer = false
          this.activeAction = null
        }
      }
      return
    }

    // 7. #40 反坦克炮 (Steyr AMR Shot)
    if (act.kind === 'steyr') {
      if (act.phase === 'draw' && act.phaseMs >= 200) {
        act.phase = 'fire'
        act.phaseMs = 0
        this.pMotion = 'subweaponfrontonce2'
        this.pMotionMs = 0
        this.recoilVx = -dir * 2.8
        act.underAnis = ['character/gunner/effect/animation/subweapon/steyrheavyrifle/frontonce2a.ani']
        act.overAnis = [
          'character/gunner/effect/animation/subweapon/steyrheavyrifle/frontonce2b.ani',
          'character/gunner/effect/animation/shooteffect/steyrshoot.ani',
        ]
        this.projectiles.push({
          kind: 'steyr',
          anis: [
            'passiveobject/character/gunner/animation/subweaponbulletsteyr.ani',
            'passiveobject/character/gunner/animation/subweaponbulletsteyreffect.ani',
          ],
          x: this.px + dir * 72,
          y: this.py,
          z: 48,
          vx: dir * 18.0,
          vy: 0,
          vz: 0,
          dir,
          elapsedMs: 0,
          maxLifeMs: 520,
          damage: act.baseDamage,
          knockbackX: 24,
          launchVz: 5.0,
          reaction: 'down',
          pierceLeft: 1,
          hitMobIds: new Set(),
        })
      } else if (act.phase === 'fire' && act.phaseMs >= 340) {
        this.activeAction = null
      }
      return
    }

    // 8. #71 X-1压缩量子炮 (Charge + Vacuum Suction -> Launch Dark Sphere!)
    if (act.kind === 'extruder') {
      if (act.phase === 'draw' && act.phaseMs >= 250) {
        act.phase = 'charge'
        act.phaseMs = 0
        act.chargeMs = 0
        this.pMotion = 'extrudercharge'
        this.pMotionMs = 0
        return
      }
      if (act.phase === 'charge') {
        act.chargeMs += dtMs
        const full = act.chargeMs >= act.fullChargeMs
        act.underAnis = [
          full
            ? 'character/gunner/effect/animation/extruder/bodyfullcharge.ani'
            : 'character/gunner/effect/animation/extruder/bodycharge.ani',
        ]
        act.overAnis = full
          ? [
              'character/gunner/effect/animation/extruder/glowfullcharge.ani',
              'passiveobject/character/gunner/animation/extruder/ball5.ani',
              'passiveobject/character/gunner/animation/extruder/charge5.ani',
            ]
          : [
              'character/gunner/effect/animation/extruder/glowcharge.ani',
              'passiveobject/character/gunner/animation/extruder/ball3.ani',
              'passiveobject/character/gunner/animation/extruder/charge3.ani',
            ]

        // Vacuum suction: pull all alive monsters within 460x240px toward the charging quantum sphere!
        const sphereX = this.px + dir * 82
        const sphereY = this.py
        for (const mob of this.monsters) {
          if (mob.state === 'dead' || mob.hp <= 0) continue
          const mdx = sphereX - mob.x
          const mdy = sphereY - mob.y
          if (Math.abs(mdx) <= 460 && Math.abs(mdy) <= 220) {
            mob.x += Math.sign(mdx) * Math.min(Math.abs(mdx), 3.4)
            mob.y += Math.sign(mdy) * Math.min(Math.abs(mdy), 2.1)
          }
        }
        if ((snap.mask & INPUT.UP) !== 0) this.moveWithinRoom(0, -1.1)
        if ((snap.mask & INPUT.DOWN) !== 0) this.moveWithinRoom(0, 1.1)

        if (!isHeld || act.chargeMs >= act.maxHoldMs) {
          act.phase = 'fire'
          act.phaseMs = 0
          this.pMotion = 'extrudershoot'
          this.pMotionMs = 0
          this.recoilVx = -dir * 4.8
          this.shakeMs = 480
          this.shakeAmp = 3.5
          act.underAnis = ['character/gunner/effect/animation/extruder/bodyshoot1.ani']
          act.overAnis = [
            'character/gunner/effect/animation/extruder/bodyshoot2.ani',
            'character/gunner/effect/animation/extruder/glowshoot1.ani',
          ]
          const mul = full ? 1.38 : 1.0
          this.projectiles.push({
            kind: 'extruder_ball',
            anis: ['passiveobject/character/gunner/animation/extruder/ball5.ani'],
            x: this.px + dir * 84,
            y: this.py,
            z: 44,
            vx: dir * 9.2,
            vy: 0,
            vz: 0,
            dir,
            elapsedMs: 0,
            maxLifeMs: 360,
            damage: Math.round(act.baseDamage * mul),
            knockbackX: 48,
            launchVz: 6.4,
            reaction: 'down',
            pierceLeft: 99,
            hitMobIds: new Set(),
          })
        }
        return
      }
      if (act.phase === 'fire' && act.phaseMs >= 380) {
        this.activeAction = null
      }
      return
    }

    // 9. #75 FM-92刺弹炮 (Launch Carrier Rocket Upward)
    if (act.kind === 'stinger') {
      if (act.phase === 'draw' && act.phaseMs >= 210) {
        act.phase = 'fire'
        act.phaseMs = 0
        this.pMotion = 'subweaponuponce2'
        this.pMotionMs = 0
        act.underAnis = ['character/gunner/effect/animation/subweapon/stinger/uponce2a.ani']
        act.overAnis = [
          'character/gunner/effect/animation/subweapon/stinger/uponce2b.ani',
          'character/gunner/effect/animation/subweapon/stinger/shoot1.ani',
          'character/gunner/effect/animation/subweapon/stinger/shoot2normal.ani',
        ]
        this.projectiles.push({
          kind: 'stinger_main',
          anis: [
            'passiveobject/character/gunner/animation/stinger/mainnormal.ani',
            'passiveobject/character/gunner/animation/stinger/maindodge.ani',
          ],
          x: this.px + dir * 32,
          y: this.py,
          z: 76,
          vx: dir * 3.8,
          vy: 0,
          vz: 11.5,
          dir,
          elapsedMs: 0,
          maxLifeMs: 560,
          damage: act.baseDamage,
          knockbackX: 22,
          launchVz: 5.6,
          reaction: 'down',
          pierceLeft: 99,
          hitMobIds: new Set(),
          holdKey: act.holdKey,
          splitDone: false,
        })
      } else if (act.phase === 'fire' && act.phaseMs >= 350) {
        this.activeAction = null
      }
      return
    }

    // 10. #73 加农炮 (Hold-to-Charge -> Fire Heavy Cannonball)
    if (act.kind === 'cannon') {
      if (act.phase === 'charge') {
        act.chargeMs += dtMs
        if (!isHeld || act.chargeMs >= act.maxHoldMs) {
          const full = act.chargeMs >= act.fullChargeMs
          act.phase = 'fire'
          act.phaseMs = 0
          this.pMotion = 'subweaponfrontonce2'
          this.pMotionMs = 0
          this.recoilVx = -dir * (full ? 3.8 : 2.2)
          act.overAnis = [
            'character/gunner/effect/animation/cannonball/shoot1.ani',
            'character/gunner/effect/animation/cannonball/shoot2.ani',
          ]
          this.projectiles.push({
            kind: 'cannon',
            anis: [
              full
                ? 'passiveobject/character/gunner/animation/cannonball/fullcharge.ani'
                : 'passiveobject/character/gunner/animation/cannonball/normal.ani',
            ],
            x: this.px + dir * 64,
            y: this.py,
            z: 48,
            vx: dir * 13.0,
            vy: 0,
            vz: -0.6,
            dir,
            elapsedMs: 0,
            maxLifeMs: 420,
            damage: Math.round(act.baseDamage * (full ? 1.35 : 1.0)),
            knockbackX: 38,
            launchVz: 5.2,
            reaction: 'down',
            pierceLeft: 1,
            hitMobIds: new Set(),
          })
        }
        return
      }
      if (act.phase === 'fire' && act.phaseMs >= 320) {
        this.activeAction = null
      }
    }
  }

  private fireLaserRifle(act: ActiveSkillAction, isFullCharge: boolean, pctx: DungeonPlayerContext): void {
    const dir: 1 | -1 = this.pFacingLeft ? -1 : 1
    act.phase = 'fire'
    act.phaseMs = 0
    this.pMotion = 'subweaponfrontonce2'
    this.pMotionMs = 0
    this.recoilVx = -dir * (isFullCharge ? 5.6 : 2.8)
    this.shakeMs = isFullCharge ? 460 : 240
    this.shakeAmp = isFullCharge ? 3.2 : 1.6

    act.underAnis = ['character/gunner/effect/animation/subweapon/laserrifleeffect/frontonce2a.ani']
    act.overAnis = isFullCharge
      ? [
          'character/gunner/effect/animation/subweapon/laserrifleeffect/frontonce2b.ani',
          'character/gunner/effect/animation/subweapon/laserrifleeffect/firechargeeffect.ani',
          'character/gunner/effect/animation/subweapon/laserrifleeffect/firechargespark.ani',
          'character/gunner/effect/animation/subweapon/laserrifleeffect/firering.ani',
        ]
      : [
          'character/gunner/effect/animation/subweapon/laserrifleeffect/frontonce2b.ani',
          'character/gunner/effect/animation/subweapon/laserrifleeffect/fireonceeffect.ani',
        ]

    const beamLen = isFullCharge ? 1040 : 820
    this.beams.push({
      x: this.px + dir * 74,
      y: this.py,
      z: 48,
      dir,
      length: beamLen,
      charged: isFullCharge,
      elapsedMs: 0,
      maxLifeMs: isFullCharge ? 420 : 320,
    })

    const dmg = Math.round(act.baseDamage * (isFullCharge ? 1.42 : 1.0))
    const halfY = isFullCharge ? 62 : 42
    this.applyHitboxDamage(
      dir > 0 ? this.px + 10 : this.px - beamLen,
      dir > 0 ? this.px + beamLen : this.px - 10,
      this.py - halfY,
      this.py + halfY,
      dmg,
      isFullCharge ? 46 : 28,
      isFullCharge ? 5.4 : 3.2,
      isFullCharge ? 'down' : 'damage',
      pctx,
    )
  }

  private stepProjectiles(dtMs: number, snap: FrameInputSnapshot, pctx: DungeonPlayerContext): void {
    const wr = this.roomMap?.walkRects[0]
    const minX = wr ? wr.x + 16 : 20
    const maxX = wr ? wr.x + wr.w - 16 : (this.roomMap?.width ?? 896) - 20
    const minY = wr ? wr.y : 144
    const maxY = wr ? wr.y + wr.h : 348

    for (let i = this.projectiles.length - 1; i >= 0; i--) {
      const p = this.projectiles[i]
      p.elapsedMs += dtMs

      // 1. Steerable Quantum Bomb Ground Reticle -> spawns falling Nuclear Warhead!
      if (p.kind === 'quantum_reticle') {
        if (snap.mask & INPUT.LEFT) p.x = Math.max(minX, p.x - 6.8)
        if (snap.mask & INPUT.RIGHT) p.x = Math.min(maxX, p.x + 6.8)
        if (snap.mask & INPUT.UP) p.y = Math.max(minY, p.y - 3.8)
        if (snap.mask & INPUT.DOWN) p.y = Math.min(maxY, p.y + 3.8)
        if (p.elapsedMs >= p.maxLifeMs) {
          this.projectiles.splice(i, 1)
          this.projectiles.push({
            kind: 'quantum_warhead',
            anis: ['passiveobject/character/gunner/animation/uraniumbomb/missile.ani'],
            x: p.x,
            y: p.y,
            z: 420,
            vx: 0,
            vy: 0,
            vz: -18.5,
            dir: p.dir,
            elapsedMs: 0,
            maxLifeMs: 900,
            damage: p.damage,
            knockbackX: p.knockbackX,
            launchVz: p.launchVz,
            reaction: 'down',
            pierceLeft: 99,
            hitMobIds: new Set(),
            statusKind: 'electro',
          })
        }
        continue
      }

      // 2. Falling Quantum Warhead -> Nuclear Mushroom Cloud Explosion!
      if (p.kind === 'quantum_warhead') {
        p.z += p.vz
        if (p.z <= 0) {
          this.projectiles.splice(i, 1)
          this.shakeMs = 560
          this.shakeAmp = 4.5
          this.aniVfxs.push({
            anis: [
              'passiveobject/character/gunner/animation/uraniumbomb/floor_normal.ani',
              'passiveobject/character/gunner/animation/uraniumbomb/floor_dodge.ani',
              'passiveobject/character/gunner/animation/uraniumbomb/middle_exp.ani',
              'passiveobject/character/gunner/animation/uraniumbomb/cloud_normal.ani',
              'passiveobject/character/gunner/animation/uraniumbomb/cloud_dodge.ani',
            ],
            x: p.x,
            y: p.y,
            z: 0,
            flipX: false,
            elapsedMs: 0,
            maxLifeMs: 780,
          })
          this.applyHitboxDamage(
            p.x - 195,
            p.x + 195,
            p.y - 110,
            p.y + 110,
            p.damage,
            p.knockbackX,
            p.launchVz,
            'down',
            pctx,
            'electro',
          )
        }
        continue
      }

      // 3. Steyr Sticky Warhead embedded in monster -> Delayed Fire Explosion!
      if (p.kind === 'steyr_stuck') {
        if (p.stuckMob && p.stuckMob.state !== 'dead') {
          p.x = p.stuckMob.x
          p.y = p.stuckMob.y
          p.z = p.stuckMob.z + 38
        }
        if (p.elapsedMs >= p.maxLifeMs) {
          this.projectiles.splice(i, 1)
          this.shakeMs = 260
          this.shakeAmp = 2.2
          this.aniVfxs.push({
            anis: [
              'passiveobject/common/animation/fireexplosion.ani',
              'passiveobject/common/animation/fireexplosionparticle1.ani',
            ],
            x: p.x,
            y: p.y,
            z: Math.max(18, p.z),
            flipX: false,
            elapsedMs: 0,
            maxLifeMs: 460,
          })
          this.applyHitboxDamage(
            p.x - 115,
            p.x + 115,
            p.y - 62,
            p.y + 62,
            p.damage,
            34,
            5.4,
            'down',
            pctx,
          )
        }
        continue
      }

      // 4. FM-92 Stinger Main Carrier -> Splits into 4 Homing Cluster Warheads!
      if (p.kind === 'stinger_main') {
        p.x += p.vx
        p.z += p.vz
        p.vz -= 0.25
        const holdStill = p.holdKey ? snap.heldCodes.has(p.holdKey) : false
        if ((p.elapsedMs >= 220 && !holdStill) || p.elapsedMs >= p.maxLifeMs) {
          this.projectiles.splice(i, 1)
          this.aniVfxs.push({
            anis: ['passiveobject/character/gunner/animation/stinger/maindisjointeffect.ani'],
            x: p.x,
            y: p.y,
            z: p.z,
            flipX: p.dir < 0,
            elapsedMs: 0,
            maxLifeMs: 340,
          })
          const aliveMobs = this.monsters.filter((m) => m.state !== 'dead' && m.hp > 0)
          for (let s = 0; s < 4; s++) {
            const tgt = aliveMobs.length > 0 ? aliveMobs[s % aliveMobs.length] : null
            const dstX = tgt ? tgt.x + (s - 1.5) * 26 : Math.min(maxX, Math.max(minX, p.x + p.dir * (110 + s * 68)))
            const dstY = tgt ? tgt.y + ((s % 2 === 0 ? 1 : -1) * 14) : p.y + (s - 1.5) * 24
            const travelTicks = 24 + s * 3
            this.projectiles.push({
              kind: 'stinger_sub',
              anis: [
                'passiveobject/character/gunner/animation/stinger/subnormal.ani',
                'passiveobject/character/gunner/animation/stinger/subdodge.ani',
              ],
              x: p.x,
              y: p.y,
              z: p.z,
              vx: (dstX - p.x) / travelTicks,
              vy: (dstY - p.y) / travelTicks,
              vz: -p.z / travelTicks,
              dir: p.dir,
              elapsedMs: 0,
              maxLifeMs: 900,
              damage: p.damage,
              knockbackX: p.knockbackX,
              launchVz: p.launchVz,
              reaction: 'down',
              pierceLeft: 99,
              hitMobIds: new Set(),
            })
          }
        }
        continue
      }

      // 5. FM-92 Stinger Homing Sub-Warhead -> Ground Explosion!
      if (p.kind === 'stinger_sub') {
        p.x += p.vx
        p.y += p.vy
        p.z += p.vz
        if (p.z <= 0 || p.elapsedMs >= p.maxLifeMs) {
          this.projectiles.splice(i, 1)
          this.shakeMs = 240
          this.shakeAmp = 2.0
          this.aniVfxs.push({
            anis: [
              'passiveobject/character/gunner/animation/stinger/expfloornormal.ani',
              'passiveobject/character/gunner/animation/stinger/expnormal.ani',
              'passiveobject/character/gunner/animation/stinger/expdodge.ani',
            ],
            x: p.x,
            y: p.y,
            z: 0,
            flipX: false,
            elapsedMs: 0,
            maxLifeMs: 460,
          })
          this.applyHitboxDamage(p.x - 95, p.x + 95, p.y - 54, p.y + 54, p.damage, p.knockbackX, p.launchVz, 'down', pctx)
        }
        continue
      }

      // 6. Awakening #54 Satellite Beam -> Autonomous Monster Tracking & Multi-Hit!
      if (p.kind === 'satellite_beam') {
        let nearest: LiveMonster | null = null
        let bestD = 99999
        for (const m of this.monsters) {
          if (m.state === 'dead' || m.hp <= 0) continue
          const d = Math.hypot(m.x - p.x, m.y - p.y)
          if (d < bestD) { bestD = d; nearest = m }
        }
        if (nearest) {
          const dx = nearest.x - p.x
          const dy = nearest.y - p.y
          if (Math.abs(dx) > 4) p.x += Math.sign(dx) * Math.min(Math.abs(dx), 2.8)
          if (Math.abs(dy) > 3) p.y += Math.sign(dy) * Math.min(Math.abs(dy), 1.9)
        }
        p.tickAccumMs = (p.tickAccumMs ?? 0) + dtMs
        if (p.tickAccumMs >= 240) {
          p.tickAccumMs -= 240
          this.applyHitboxDamage(p.x - 52, p.x + 52, p.y - 34, p.y + 34, p.damage, 3, 0, 'damage', pctx)
        }
        if (p.elapsedMs >= p.maxLifeMs) this.projectiles.splice(i, 1)
        continue
      }

      // 7. Arcing Grenades (#56/#57/#58)
      if (p.kind === 'grenade') {
        p.x += p.vx
        p.z += p.vz
        p.vz -= 0.42
        const hitMob = this.monsters.find(
          (m) => m.state !== 'dead' && m.hp > 0 && Math.abs(m.x - p.x) <= 36 && Math.abs(m.y - p.y) <= 32 && Math.abs(m.z + 36 - p.z) <= 44,
        )
        if (hitMob || p.z <= 0 || p.elapsedMs >= p.maxLifeMs) {
          this.projectiles.splice(i, 1)
          const expAnis =
            p.statusKind === 'electro'
              ? [
                  'passiveobject/character/gunner/animation/grenadelightbombairnormal.ani',
                  'passiveobject/character/gunner/animation/grenadelightbombairdodge.ani',
                ]
              : p.statusKind === 'freeze'
                ? [
                    'passiveobject/character/gunner/animation/grenadeicebombairnormal.ani',
                    'passiveobject/character/gunner/animation/grenadeicebombairdodge.ani',
                  ]
                : [
                    'passiveobject/character/gunner/animation/grenadenonebombairnormal.ani',
                    'passiveobject/character/gunner/animation/grenadenonebombairdodge.ani',
                  ]
          this.aniVfxs.push({
            anis: expAnis,
            x: p.x,
            y: p.y,
            z: Math.max(12, p.z),
            flipX: false,
            elapsedMs: 0,
            maxLifeMs: 420,
          })
          this.applyHitboxDamage(
            p.x - 108,
            p.x + 108,
            p.y - 62,
            p.y + 62,
            p.damage,
            p.knockbackX,
            p.launchVz,
            'down',
            pctx,
            p.statusKind,
          )
        }
        continue
      }

      // 8. Linear Projectiles: Normal Bullets, Gatling, Steyr Shell, Cannonball, X-1 Extruder Sphere
      p.x += p.vx
      p.y += p.vy
      p.z = Math.max(0, p.z + p.vz)

      // Check destructible room objects along trajectory
      this.damageBreakablesInBox(p.x - 24, p.x + 24, p.y - 24, p.y + 24)

      // X-1 Extruder Sphere drags hit monsters along with it until detonation!
      if (p.kind === 'extruder_ball') {
        for (const m of this.monsters) {
          if (m.state !== 'dead' && m.hp > 0 && Math.abs(m.x - p.x) <= 78 && Math.abs(m.y - p.y) <= 58) {
            m.x = Math.max(minX, Math.min(maxX, p.x + p.dir * 18))
            m.y = p.y
          }
        }
        if (p.elapsedMs >= p.maxLifeMs || p.x <= minX || p.x >= maxX) {
          this.projectiles.splice(i, 1)
          this.shakeMs = 520
          this.shakeAmp = 4.2
          this.aniVfxs.push({
            anis: [
              'passiveobject/character/gunner/animation/extruder/exp1.ani',
              'passiveobject/character/gunner/animation/extruder/exp2.ani',
              'passiveobject/character/gunner/animation/extruder/exp3.ani',
            ],
            x: p.x,
            y: p.y,
            z: 24,
            flipX: p.dir < 0,
            elapsedMs: 0,
            maxLifeMs: 620,
          })
          this.applyHitboxDamage(p.x - 180, p.x + 180, p.y - 96, p.y + 96, p.damage, p.knockbackX, p.launchVz, 'down', pctx)
        }
        continue
      }

      // Check monster collision
      let consumed = false
      for (const mob of this.monsters) {
        if (mob.state === 'dead' || mob.hp <= 0 || p.hitMobIds.has(mob.objId)) continue
        if (Math.abs(mob.x - p.x) <= 36 && Math.abs(mob.y - p.y) <= 34 && p.z <= mob.z + 96) {
          p.hitMobIds.add(mob.objId)
          if (p.kind === 'steyr') {
            // Initial penetration hit + embed sticky delayed warhead!
            this.aniVfxs.push({
              anis: ['character/gunner/effect/animation/hiteffect/steyrhit.ani'],
              x: mob.x,
              y: mob.y,
              z: mob.z + 42,
              flipX: p.dir < 0,
              elapsedMs: 0,
              maxLifeMs: 240,
            })
            this.damageSingleMonster(mob, Math.round(p.damage * 0.35), 14, 0, 'damage', pctx)
            this.projectiles.push({
              kind: 'steyr_stuck',
              anis: ['passiveobject/character/gunner/animation/subweaponbulletsteyrhit.ani'],
              x: mob.x,
              y: mob.y,
              z: mob.z + 38,
              vx: 0,
              vy: 0,
              vz: 0,
              dir: p.dir,
              elapsedMs: 0,
              maxLifeMs: 760,
              damage: Math.round(p.damage * 0.85),
              knockbackX: 34,
              launchVz: 5.2,
              reaction: 'down',
              pierceLeft: 1,
              hitMobIds: new Set(),
              stuckMob: mob,
            })
            consumed = true
            break
          }
          if (p.kind === 'cannon') {
            consumed = true
            break
          }
          // Normal / Gatling bullet impact spark
          this.aniVfxs.push({
            anis: ['character/gunner/effect/animation/hiteffect/updefault.ani'],
            x: mob.x,
            y: mob.y,
            z: Math.max(24, p.z),
            flipX: p.dir < 0,
            elapsedMs: 0,
            maxLifeMs: 180,
          })
          this.damageSingleMonster(mob, p.damage, p.knockbackX, p.launchVz, p.reaction, pctx)
          p.pierceLeft--
          if (p.pierceLeft <= 0) {
            consumed = true
            break
          }
        }
      }

      if (consumed || p.elapsedMs >= p.maxLifeMs || p.z <= 0 || p.x < minX - 40 || p.x > maxX + 40) {
        if (p.kind === 'cannon') {
          this.aniVfxs.push({
            anis: [
              'passiveobject/common/animation/fireexplosion.ani',
              'passiveobject/common/animation/fireexplosionparticle1.ani',
            ],
            x: p.x,
            y: p.y,
            z: Math.max(16, p.z),
            flipX: false,
            elapsedMs: 0,
            maxLifeMs: 420,
          })
          this.applyHitboxDamage(p.x - 120, p.x + 120, p.y - 64, p.y + 64, p.damage, p.knockbackX, p.launchVz, 'down', pctx)
        }
        this.projectiles.splice(i, 1)
      }
    }
  }

  private findGrabbableMonsterInBox(minX: number, maxX: number, minY: number, maxY: number): LiveMonster | null {
    for (const mob of this.monsters) {
      if (mob.state === 'dead' || mob.hp <= 0) continue
      if (mob.x >= minX && mob.x <= maxX && mob.y >= minY && mob.y <= maxY) {
        return mob
      }
    }
    return null
  }

  private damageBreakablesInBox(minX: number, maxX: number, minY: number, maxY: number): void {
    for (const br of this.breakables) {
      if (br.state === 'destroyed') continue
      if (
        br.x + br.widthX * 0.5 >= minX &&
        br.x - br.widthX * 0.5 <= maxX &&
        br.y + br.widthY >= minY &&
        br.y - br.widthY <= maxY
      ) {
        if (br.canDestroy) {
          br.state = 'destroyed'
          br.stateMs = 0
          if (br.destroyWav) void this.audio.playSfxTag(br.destroyWav)
        } else if (br.state === 'intact') {
          br.state = 'shaking'
          br.stateMs = 0
          if (br.hitWav) void this.audio.playSfxTag(br.hitWav)
        }
      }
    }
  }

  private applyHitboxDamage(
    minX: number,
    maxX: number,
    minY: number,
    maxY: number,
    baseDamage: number,
    knockbackX: number,
    launchVz: number,
    reaction: 'damage' | 'down' | 'none',
    pctx: DungeonPlayerContext,
    statusKind?: 'electro' | 'freeze' | 'stun',
  ): void {
    this.damageBreakablesInBox(minX, maxX, minY, maxY)
    let hitAny = false
    for (const mob of this.monsters) {
      if (mob.state === 'dead' || mob.hp <= 0) continue
      if (mob.x >= minX && mob.x <= maxX && mob.y >= minY && mob.y <= maxY) {
        hitAny = true
        this.damageSingleMonster(mob, baseDamage, knockbackX, launchVz, reaction, pctx, statusKind)
      }
    }
    if (hitAny) {
      this.hitstopTicks = Math.max(this.hitstopTicks, 2)
    }
  }

  private damageSingleMonster(
    mob: LiveMonster,
    baseDamage: number,
    knockbackX: number,
    launchVz: number,
    reaction: 'damage' | 'down' | 'none',
    pctx: DungeonPlayerContext,
    statusKind?: 'electro' | 'freeze' | 'stun',
  ): void {
    if (mob.state === 'dead' || mob.hp <= 0) return
    const dir = this.pFacingLeft ? -1 : 1
    const isAerialHit = mob.z > 12
    const isBackHit = (dir > 0 && !mob.facingLeft) || (dir < 0 && mob.facingLeft)
    const crit = Math.random() < 0.28
    const variance = 0.92 + Math.random() * 0.16
    let dmg = Math.max(1, Math.round(baseDamage * variance * (crit ? 1.5 : 1.0) * (isBackHit ? 1.08 : 1.0)))

    // Trigger Electrocution (`感电`) bonus lightning damage on hit!
    if (mob.electroMs > 0 && mob.electroBonusDmg > 0) {
      const eDmg = mob.electroBonusDmg
      dmg += eDmg
      this.aniVfxs.push({
        anis: ['character/gunner/effect/animation/empstorm/effect_emp_lightning_hit.ani'],
        x: mob.x,
        y: mob.y,
        z: mob.z + 40,
        flipX: false,
        elapsedMs: 0,
        maxLifeMs: 220,
      })
      this.dmgTexts.push({
        x: mob.x + 18,
        y: mob.y - 96 - mob.z,
        text: `+${eDmg}`,
        crit: false,
        isElectro: true,
        lifeMs: 720,
      })
    }

    if (statusKind === 'electro') {
      mob.electroMs = 8000
      mob.electroBonusDmg = Math.max(12, Math.round(baseDamage * 0.24))
    } else if (statusKind === 'freeze') {
      mob.freezeMs = 3500
    } else if (statusKind === 'stun') {
      mob.stunMs = 2400
    }

    mob.hp = Math.max(0, mob.hp - dmg)
    this.targetMonster = mob

    this.totalHitsDealt++
    if (isAerialHit || isBackHit || this.comboCount >= 2) {
      this.bonusTechHits++
    }
    this.comboCount++
    this.maxCombo = Math.max(this.maxCombo, this.comboCount)
    this.comboExpireMs = 2800

    this.dmgTexts.push({
      x: mob.x + Math.round((Math.random() - 0.5) * 24),
      y: mob.y - 78 - mob.z,
      text: String(dmg),
      crit,
      lifeMs: 820,
    })

    // Weight-scaled PVF knockback & launch physics (`.mob` `[weight]` + `[hit recovery]`)
    const weightScale = Math.max(0.45, Math.min(1.25, 45000 / Math.max(20000, mob.def?.weight ?? 45000)))
    const wr = this.roomMap?.walkRects[0]
    const rMinX = wr ? wr.x + 18 : 24
    const rMaxX = wr ? wr.x + wr.w - 18 : (this.roomMap?.width ?? 896) - 24
    if (!mob.grabbedByPlayer && mob.freezeMs <= 0) {
      mob.x = Math.max(rMinX, Math.min(rMaxX, mob.x + dir * knockbackX * weightScale))
      if (launchVz > 0) {
        const effVz = launchVz * (mob.z > 0 ? 0.82 : weightScale)
        mob.vz = Math.max(mob.vz, effVz)
      }
    }

    if (mob.hp <= 0 && !mob.deadSent) {
      mob.deadSent = true
      mob.grabbedByPlayer = false
      mob.state = 'dead'
      mob.stateMs = 0
      this.killCount++
      this.client.sendDieMonster(mob.objId, pctx.selfActorId, false)
    } else if (reaction !== 'none' && mob.freezeMs <= 0) {
      if (reaction === 'down' || launchVz > 2.6 || mob.z > 8) {
        mob.state = 'down'
      } else {
        mob.state = mob.state === 'damage' ? 'damage2' : 'damage'
      }
      mob.stateMs = 0
      const recov = mob.def?.hitRecovery ?? 500
      mob.hitstunMs = Math.max(220, Math.min(560, Math.round(520 - recov * 0.22)))
      mob.aiCooldownMs = Math.max(mob.aiCooldownMs, 460)
    }
  }

  private stepMonsters(dtMs: number, pctx: DungeonPlayerContext): void {
    for (const m of this.monsters) {
      m.stateMs += dtMs
      if (m.stunMs > 0) m.stunMs = Math.max(0, m.stunMs - dtMs)
      if (m.freezeMs > 0) m.freezeMs = Math.max(0, m.freezeMs - dtMs)
      if (m.electroMs > 0) m.electroMs = Math.max(0, m.electroMs - dtMs)

      if (!m.grabbedByPlayer && (m.z > 0 || m.vz !== 0)) {
        m.z += m.vz
        m.vz -= 0.42
        if (m.z <= 0) {
          // Small authentic ground bounce after high launch
          if (m.vz < -5.2) {
            m.z = 1
            m.vz = -m.vz * 0.28
          } else {
            m.z = 0
            m.vz = 0
          }
        }
      }

      if (m.state === 'dead') {
        m.fadeMs = Math.max(0, m.fadeMs - dtMs)
        continue
      }
      if (m.grabbedByPlayer || m.freezeMs > 0 || m.stunMs > 0) {
        continue
      }

      if (m.state === 'damage' || m.state === 'damage2' || m.state === 'down') {
        const minWait = m.state === 'down' ? 620 : m.hitstunMs || 320
        if (m.stateMs >= minWait && m.z === 0) {
          m.state = 'stay'
          m.stateMs = 0
        }
        continue
      }

      if (m.state === 'attack') {
        if (!m.attackDidHit && m.stateMs >= 220) {
          m.attackDidHit = true
          const distX = Math.abs(m.x - this.px)
          const distY = Math.abs(m.y - this.py)
          const reach = m.def?.isRanged ? 180 : 72
          if (this.invulnMs <= 0 && this.pz < 28 && distX <= reach && distY <= 34) {
            const rawMobDmg = Math.max(6, Math.round((12 + m.level * 4.5) * (1 + this.activeDifficulty * 0.25)))
            const nextHp = Math.max(0, pctx.hpCur - rawMobDmg)
            pctx.onModifyHpMp(nextHp, pctx.mpCur)
            this.hitTakenCount++
            this.invulnMs = 650
            this.dmgTexts.push({ x: this.px, y: this.py - 92, text: `-${rawMobDmg}`, crit: false, lifeMs: 780 })
            if (nextHp <= 0 && this.pAlive) {
              this.pAlive = false
              this.activeAction = null
              this.client.sendDieCharacter(this.px, this.py)
            }
          }
        }
        if (m.stateMs >= 520) {
          m.state = 'stay'
          m.stateMs = 0
          m.aiCooldownMs = (m.def?.attackDelayMs ?? 1300) * (0.75 + Math.random() * 0.35)
        }
        continue
      }

      const dx = this.px - m.x
      const dy = this.py - m.y
      m.facingLeft = dx < 0
      m.aiCooldownMs = Math.max(0, m.aiCooldownMs - dtMs)
      const atkRange = m.def?.isRanged ? 160 : 62

      if (Math.abs(dx) <= atkRange && Math.abs(dy) <= 28 && m.aiCooldownMs <= 0) {
        m.state = 'attack'
        m.stateMs = 0
        m.attackDidHit = false
      } else if (Math.abs(dx) > atkRange * 0.85 || Math.abs(dy) > 20) {
        m.state = 'move'
        const baseSpd = Math.max(0.85, Math.min(2.1, (m.def?.moveSpeed ?? 300) / 260))
        const spd = m.role >= 4 ? baseSpd * 1.2 : baseSpd
        if (Math.abs(dx) > 12) m.x += Math.sign(dx) * spd
        if (Math.abs(dy) > 6) m.y += Math.sign(dy) * spd * 0.65
      } else {
        m.state = 'stay'
      }
    }
  }

  private getCurrentRoomDoorMask(): number {
    const dg = this.activeDungeonDef
    if (!dg || !dg.doorGrid.length) return 0
    return dg.doorGrid[this.roomY]?.[this.roomX] ?? 0
  }

  /** Compute active PathGate placements (Left/Right/Up/Down doors + Left/Right non-door walls) from PVF! */
  private getRoomPathGatePlacements(): Array<{
    side: 'left' | 'right' | 'up' | 'down'
    isDoor: boolean
    nx: number
    ny: number
    x: number
    y: number
    gateDef: PvfPathGateDef | undefined
  }> {
    const map = this.roomMap
    if (!map) return []
    const dg = this.activeDungeonDef
    const mask = this.getCurrentRoomDoorMask()
    const wr = map.walkRects[0] ?? { x: 16, y: 156, w: map.width - 32, h: 184 }
    const midX = Math.round(wr.x + wr.w * 0.5)
    const midY = Math.round(wr.y + wr.h * 0.5)
    const pg = map.pathgatePos
    const leftPos = pg[0] ?? [16, midY]
    const rightPos = pg[1] ?? [map.width - 16, midY]
    const upPos = pg[2] ?? [midX, wr.y]
    const downPos = pg[3] ?? [midX, wr.y + wr.h]
    const po = dg?.pathgateObjects ?? []

    const canGo = (nx: number, ny: number) => !dg || (nx >= 0 && ny >= 0 && ny < dg.mazeH && nx < dg.mazeW)
    const isBossRoom = (nx: number, ny: number) => nx === this.bossX && ny === this.bossY
    const peekPo = (id: number | undefined) => (id && id > 0 ? this.catalog.peekPathGateDef(id) : undefined)

    const out: Array<{
      side: 'left' | 'right' | 'up' | 'down'
      isDoor: boolean
      nx: number
      ny: number
      x: number
      y: number
      gateDef: PvfPathGateDef | undefined
    }> = []

    // Left (mask bit 4) -> po[0]=LeftNormal, po[1]=LeftBoss, po[2]=LeftWall
    const hasLeft = (mask & 4) !== 0 && canGo(this.roomX - 1, this.roomY)
    out.push({
      side: 'left',
      isDoor: hasLeft,
      nx: this.roomX - 1,
      ny: this.roomY,
      x: leftPos[0],
      y: leftPos[1],
      gateDef: hasLeft ? peekPo(isBossRoom(this.roomX - 1, this.roomY) ? po[1] : po[0]) : peekPo(po[2]),
    })

    // Right (mask bit 1) -> po[3]=RightNormal, po[4]=RightBoss, po[5]=RightWall
    const hasRight = (mask & 1) !== 0 && canGo(this.roomX + 1, this.roomY)
    out.push({
      side: 'right',
      isDoor: hasRight,
      nx: this.roomX + 1,
      ny: this.roomY,
      x: rightPos[0],
      y: rightPos[1],
      gateDef: hasRight ? peekPo(isBossRoom(this.roomX + 1, this.roomY) ? po[4] : po[3]) : peekPo(po[5]),
    })

    // Up (mask bit 2) -> po[6]=UpNormal, po[7]=UpBoss
    if ((mask & 2) !== 0 && canGo(this.roomX, this.roomY - 1)) {
      out.push({
        side: 'up',
        isDoor: true,
        nx: this.roomX,
        ny: this.roomY - 1,
        x: upPos[0],
        y: upPos[1],
        gateDef: peekPo(isBossRoom(this.roomX, this.roomY - 1) ? po[7] : po[6]),
      })
    }

    // Down (mask bit 8) -> po[8]=DownNormal, po[9]=DownBoss
    if ((mask & 8) !== 0 && canGo(this.roomX, this.roomY + 1)) {
      out.push({
        side: 'down',
        isDoor: true,
        nx: this.roomX,
        ny: this.roomY + 1,
        x: downPos[0],
        y: downPos[1],
        gateDef: peekPo(isBossRoom(this.roomX, this.roomY + 1) ? po[9] : po[8]),
      })
    }
    return out
  }

  private checkOpenDoorPortal(): void {
    for (const g of this.getRoomPathGatePlacements()) {
      if (!g.isDoor) continue
      const hitX = g.side === 'left' || g.side === 'right' ? Math.abs(this.px - g.x) <= 46 : Math.abs(this.px - g.x) <= 52
      const hitY = g.side === 'up' || g.side === 'down' ? Math.abs(this.py - g.y) <= 28 : Math.abs(this.py - g.y) <= 46
      if (hitX && hitY) {
        this.roomDoorCooldownTicks = 60
        this.client.sendMoveMap(g.nx, g.ny)
        return
      }
    }
  }

  private snapCamera(): void {
    const map = this.roomMap
    if (!map) return
    this.camX = Math.max(0, Math.min(Math.max(0, map.width - 640), this.px - 320))
    const maxCamY = Math.max(map.minY, map.maxY - 480)
    this.camY = Math.max(map.minY, Math.min(maxCamY, this.py - 260))
  }

  private updateCamera(): void {
    const map = this.roomMap
    if (!map) return
    const tx = Math.max(0, Math.min(Math.max(0, map.width - 640), this.px - 320))
    const maxCamY = Math.max(map.minY, map.maxY - 480)
    const ty = Math.max(map.minY, Math.min(maxCamY, this.py - 260))
    this.camX += (tx - this.camX) * 0.24
    this.camY += (ty - this.camY) * 0.24
  }

  private getFrame(imgPath: string, idx: number): GpuSpriteFrame | null {
    return this.res.ensureImg(imgPath)?.frames[idx] ?? null
  }

  private drawFrame(
    imgPath: string,
    idx: number,
    x: number,
    y: number,
    useKey = false,
    w?: number,
    h?: number,
    alpha = 1,
    blend: BlendMode = BlendMode.Normal,
  ): GpuSpriteFrame | null {
    const f = this.getFrame(imgPath, idx)
    if (!f) return null
    const dx = useKey ? x + f.keyX : x
    const dy = useKey ? y + f.keyY : y
    this.renderer.drawSprite(f.gpu, f.sx, f.sy, f.w, f.h, dx, dy, w ?? f.w, h ?? f.h, false, 1, 1, 1, alpha, blend)
    return f
  }

  // ============================================================================
  // Render 1: Authentic Native Select Dungeon (`CSelectDungeon::Render`)
  //           Matches `media_1798301155182_704a6d8c.jpg` 1:1
  // ============================================================================
  renderDungeonSelect(
    mouseX: number,
    mouseY: number,
    mouseDown: boolean,
    pctx: DungeonPlayerContext,
    buttons: PanelButtonRect[],
  ): void {
    const r = this.renderer
    r.drawRect(0, 0, 640, 480, 0.08, 0.06, 0.04, 1)

    // 1. Full-bleed 640x480 PVF WorldMap parchment (`WorldMap/Arad.img #0`, alpha 1.0!)
    if (this.worldMapDef?.mapImg) {
      this.drawFrame(this.worldMapDef.mapImg, this.worldMapDef.mapFrame, 0, 0, false, 640, 480, 1.0)
    }

    // Subtle region switcher at top-left only when >1 world region is accessible from current town gate
    if (this.availableWorldIds.length > 1) {
      const regNames: Record<number, string> = {
        1: '洛兰',
        2: '格兰之森',
        3: '天空之城',
        4: '天帷巨兽',
        5: '暗黑城',
        6: '万年雪山',
        7: '诺斯玛尔',
        8: '月光酒馆',
        9: '安特贝鲁',
        10: '海上列车',
        100: '亡者峡谷',
      }
      let rx = 12
      for (const wid of this.availableWorldIds) {
        const active = wid === this.currentWorldMapId
        const lbl = regNames[wid] ?? `区域#${wid}`
        this.drawBtn(mouseX, mouseY, mouseDown, buttons, `dgsel:world:${wid}`, rx, 8, 64, 20, lbl, active)
        rx += 68
      }
    }

    // 2. Position every PVF dungeon card via `worldmappatterntable.tbl`!
    const tbl = this.catalog.peekWorldMapPatternTable()
    const cards = this.worldDungeons
    const resolveCoords = (dg: PvfDungeonDef, idx: number) => {
      const pType = Math.max(1, dg.patternType || 1)
      const pIdx = Math.max(1, (dg.patternIndex || idx + 1))
      const row = tbl?.get(pType)?.[pIdx - 1]
      if (row) {
        return { ...row, balloonFrame: 30 + (pType - 1) * 8 + (pIdx - 1) }
      }
      const col = idx % 3
      const rIdx = Math.floor(idx / 3)
      const ux = 48 + col * 176
      const uy = 290 - rIdx * 96
      return {
        unselX: ux,
        unselY: uy,
        selX: Math.max(16, ux - 20),
        selY: Math.max(24, uy - 12),
        balloonX: ux + 36,
        balloonY: uy - 36,
        balloonFrame: 30 + (idx % 8),
      }
    }

    // Pass A: Render all UNSELECTED dungeon cards (118x51 scaled card + black callout balloon + crossed swords!)
    for (let i = 0; i < cards.length; i++) {
      const dg = cards[i]
      if (dg.dungeonId === this.selectedDungeonId) continue
      const pos = resolveCoords(dg, i)
      // Black callout balloon + crossed swords (`selectdungeon02.img #30..#47`)
      this.drawFrame(DUNGEON_UI_IMGS.selDg2, pos.balloonFrame, pos.balloonX, pos.balloonY)

      const uw = 118
      const uh = 51
      const hov = mouseX >= pos.unselX && mouseX <= pos.unselX + uw && mouseY >= pos.unselY && mouseY <= pos.unselY + uh
      if (dg.slotImg) {
        this.drawFrame(dg.slotImg, dg.slotFrame ?? 0, pos.unselX, pos.unselY, false, uw, uh)
      } else {
        r.drawRect(pos.unselX, pos.unselY, uw, uh, 0.08, 0.14, 0.22, 0.95)
        this.text.drawText(dg.name, pos.unselX + 8, pos.unselY + 8, { bold: true, size: 11, r: 1, g: 0.92, b: 0.65 })
      }
      r.drawOutline(pos.unselX, pos.unselY, uw, uh, 0.06, 0.05, 0.04, 0.95, 1)
      if (hov) {
        this.drawFrame(DUNGEON_UI_IMGS.selDg2, 22, pos.unselX + 1, pos.unselY + 1, false, 116, 49, 0.9, BlendMode.Additive)
      }
      buttons.push({ id: `dgsel:pick:${dg.dungeonId}`, x: pos.unselX, y: pos.unselY, w: uw, h: uh })
    }

    // Pass B: Render SELECTED dungeon card on top (`168x73` full card + `Lv. 01~02` + difficulty pill/arrows/bars!)
    const selIdx = cards.findIndex((d) => d.dungeonId === this.selectedDungeonId)
    if (selIdx >= 0) {
      const dg = cards[selIdx]
      const pos = resolveCoords(dg, selIdx)
      this.drawFrame(DUNGEON_UI_IMGS.selDg2, pos.balloonFrame, pos.balloonX, pos.balloonY)

      const sx = pos.selX
      const sy = pos.selY
      if (dg.slotImg) {
        this.drawFrame(dg.slotImg, dg.slotFrame ?? 0, sx, sy, false, 168, 73)
      } else {
        r.drawRect(sx, sy, 168, 73, 0.10, 0.20, 0.34, 0.96)
        this.text.drawText(dg.name, sx + 10, sy + 8, { bold: true, size: 13, r: 1, g: 0.92, b: 0.55 })
      }

      // Level range under baked-in dungeon title (`Lv. 01~02` matching `media_1798301155182_704a6d8c.jpg`)
      const lvLo = Math.max(1, dg.minLevel)
      const lvHi = Math.max(lvLo + 1, dg.basisLevel + 1)
      const lvStr = `Lv. ${pad2(lvLo)}~${pad2(lvHi)}`
      this.text.drawText(lvStr, sx + 9, sy + 25, { size: 11, bold: true, r: 0.03, g: 0.05, b: 0.08 })
      this.text.drawText(lvStr, sx + 8, sy + 24, { size: 11, bold: true, r: 0.96, g: 0.98, b: 1.0 })

      // Additive cyan inner highlight (`#23` 164x69) + outer black-gold frame (`#0` 174x79)
      this.drawFrame(DUNGEON_UI_IMGS.selDg2, 23, sx + 2, sy + 2, false, 164, 69, 0.9, BlendMode.Additive)
      this.drawFrame(DUNGEON_UI_IMGS.selDg2, 0, sx - 3, sy - 3)

      // Clicking the selected card image enters the dungeon!
      buttons.push({ id: 'dgsel:enter', x: sx, y: sy, w: 168, h: 58 })

      // Difficulty Selector Pill (`selectdungeon02.img #24` 119x27 at `sx + 24, sy + 60`)
      const px = sx + 24
      const py = sy + 60
      this.drawFrame(DUNGEON_UI_IMGS.selDg2, 24, px, py)

      const maxUnlocked = this.getMaxUnlockedDifficulty(dg.dungeonId)
      const curDiff = Math.max(0, Math.min(3, this.selectedDifficulty))

      // Left arrow (`#6` disabled grey, `#3/#4/#5` active cyan)
      const canLeft = curDiff > 0
      const lx = px + 1
      const ly = py + 2
      const lHov = canLeft && mouseX >= lx && mouseX <= lx + 20 && mouseY >= ly && mouseY <= ly + 19
      this.drawFrame(DUNGEON_UI_IMGS.selDg2, !canLeft ? 6 : lHov ? (mouseDown ? 5 : 4) : 3, lx, ly)
      if (canLeft) buttons.push({ id: `dgsel:diff:${curDiff - 1}`, x: lx, y: ly, w: 20, h: 19 })

      // Right arrow (`#10` disabled grey, `#7/#8/#9` active cyan)
      const canRight = curDiff < maxUnlocked
      const rx = px + 98
      const ry = py + 2
      const rHov = canRight && mouseX >= rx && mouseX <= rx + 20 && mouseY >= ry && mouseY <= ry + 19
      this.drawFrame(DUNGEON_UI_IMGS.selDg2, !canRight ? 10 : rHov ? (mouseDown ? 9 : 8) : 7, rx, ry)
      if (canRight) buttons.push({ id: `dgsel:diff:${curDiff + 1}`, x: rx, y: ry, w: 20, h: 19 })

      // Difficulty Chinese Sprite (`#11` 普通级, `#12` 冒险级, `#13` 勇士级, `#14` 王者级)
      if (!this.drawFrame(DUNGEON_UI_IMGS.selDg2, 11 + curDiff, px + 36, py + 2, true)) {
        this.text.drawText(DIFF_LABELS[curDiff], px + 59, py + 5, { align: 'center', size: 11, bold: true, r: 0.55, g: 1, b: 0.45 })
      }

      // Bottom difficulty indicator slots inside `#24` (`#25..#28` colored bars + `#72` active glow)
      for (let d = 0; d <= maxUnlocked; d++) {
        this.drawFrame(DUNGEON_UI_IMGS.selDg2, 25 + d, px + 26 + d * 14, py + 17, true)
      }
      this.drawFrame(DUNGEON_UI_IMGS.selDg2, 72, px + 25 + curDiff * 14, py + 16)
    }

    // 3. Bottom-Right Native Blue Buttons (`挑战深渊派对` & `返回城镇`) + Bottom Legend Bar (`#76`)
    this.drawBtn(mouseX, mouseY, mouseDown, buttons, 'dgsel:hell_noop', 478, 412, 76, 24, '挑战深渊派对', false, true)
    this.drawBtn(mouseX, mouseY, mouseDown, buttons, 'dgsel:leave', 558, 412, 68, 24, '返回城镇', false, false)

    if (!this.drawFrame(DUNGEON_UI_IMGS.selDg2, 76, 86, 447)) {
      this.text.drawText('↑ ↓ 选择地下城   ← → 选择难度   Space 进入地下城', 320, 456, {
        align: 'center',
        size: 11,
        r: 0.92,
        g: 0.90,
        b: 0.80,
      })
    }
  }

  // ============================================================================
  // Render 2: Authentic Live Dungeon Room, PVF PathGates, Breakables, Loot,
  //           Heavy Weapon `.ani`s, Clipped `MiniMap.img` & `连击杀伤率 / 评分`
  // ============================================================================
  renderDungeonWorld(
    elapsedMs: number,
    mouseX: number,
    mouseY: number,
    mouseDown: boolean,
    pctx: DungeonPlayerContext,
    buttons: PanelButtonRect[],
  ): void {
    const r = this.renderer
    const map = this.roomMap
    if (!map) {
      r.drawRect(0, 0, 640, 480, 0.03, 0.04, 0.07, 1)
      this.text.drawText('正在从 PVF 加载地下城房间与怪物动画…', 320, 210, { align: 'center', r: 0.95, g: 0.86, b: 0.58 })
      return
    }

    const shkX = this.shakeMs > 0 ? Math.round((Math.random() - 0.5) * 2 * this.shakeAmp) : 0
    const shkY = this.shakeMs > 0 ? Math.round((Math.random() - 0.5) * 2 * this.shakeAmp) : 0
    const cx = Math.round(this.camX) + shkX
    const cy = Math.round(this.camY) + shkY
    const roomCleared = this.aliveMonsterCount() === 0
    const gates = this.getRoomPathGatePlacements()

    // 1. Parallax backgrounds
    for (const layerName of ['distantback', 'middleback'] as const) {
      const rate = (layerName === 'distantback' ? map.farScroll : map.midScroll) / 100
      const scrollX = Math.round(cx * rate)
      const scrollY = cy + 120
      for (const a of map.anims) {
        if (a.layer !== layerName) continue
        if (a.isBackground) {
          this.drawTiledBackgroundAni(a.aniPath, scrollX, scrollY)
        } else {
          this.catalog.drawAniAt(r, a.aniPath, a.x - scrollX, a.y - a.z - scrollY, elapsedMs)
        }
      }
    }

    // 2. Base Floor Tiles & Extended Multi-Row Tiles
    const baseTileTopY = map.basicEndY - 480
    for (let col = 0; col < map.tiles.length; col++) {
      const tr = map.tiles[col]
      const wx = col * 224
      if (wx + 224 < cx - 32 || wx > cx + 672) continue
      for (const ly of tr.layers) {
        this.drawFrame(ly.imgPath, ly.frameIndex, wx - cx, baseTileTopY - cy, true)
      }
    }
    const extRowH = map.extRowHeight || 120
    for (let idx = 0; idx < map.extTiles.length; idx++) {
      const tr = map.extTiles[idx]
      if (!tr.layers.length) continue
      const col = idx % map.cols
      const row = Math.floor(idx / map.cols)
      const wx = col * 224
      const wy = map.basicEndY + row * extRowH
      for (const ly of tr.layers) {
        this.drawFrame(ly.imgPath, ly.frameIndex, wx - cx, wy - cy, true)
      }
    }

    // 3. [closeback] & [bottom] map animations + back-layer PVF PathGates (e.g. Up gate on top grass edge)
    for (const layerName of ['closeback', 'bottom'] as const) {
      for (const a of map.anims) {
        if (a.layer === layerName) {
          this.catalog.drawAniAt(r, a.aniPath, a.x - cx, a.y - a.z - cy, elapsedMs)
        }
      }
      for (const g of gates) {
        if (g.gateDef && g.gateDef.layer === layerName) {
          this.renderSinglePathGate(g.gateDef, g.x - cx, g.y - cy, roomCleared, elapsedMs)
        }
      }
    }

    // 4. Ground Targeting Reticles (Quantum Bomb, Satellite Warning)
    for (const p of this.projectiles) {
      if (p.kind === 'quantum_reticle') {
        for (const ani of p.anis) {
          this.catalog.drawAniAt(r, ani, Math.round(p.x - cx), Math.round(p.y - cy), p.elapsedMs)
        }
      }
    }

    // 5. Y-Sorted Normal Map Anims + PVF PathGates + Breakables + Drops + Monsters + Player + Projectiles + Beams
    const yDraw: Array<{ y: number; fn: () => void }> = []

    for (const a of map.anims) {
      if (a.layer === 'normal') {
        yDraw.push({
          y: a.y,
          fn: () => { this.catalog.drawAniAt(r, a.aniPath, a.x - cx, a.y - a.z - cy, elapsedMs) },
        })
      }
    }

    for (const g of gates) {
      if (g.gateDef && g.gateDef.layer !== 'closeback' && g.gateDef.layer !== 'bottom' && g.gateDef.layer !== 'close') {
        yDraw.push({
          y: g.y,
          fn: () => this.renderSinglePathGate(g.gateDef!, g.x - cx, g.y - cy, roomCleared, elapsedMs),
        })
      } else if (!g.gateDef && g.isDoor) {
        // Fallback portal glow while PVF PathGate .img streams on first frame
        yDraw.push({
          y: g.y,
          fn: () => {
            const sx = Math.round(g.x - cx)
            const sy = Math.round(g.y - cy)
            r.drawRect(sx - 20, sy - 6, 40, 12, roomCleared ? 0.25 : 0.75, roomCleared ? 0.92 : 0.2, 0.55, 0.55, BlendMode.Additive)
          },
        })
      }
    }

    // Destructible PVF Passive Objects (Barrels, Bushes, ActionTrees)
    for (const br of this.breakables) {
      yDraw.push({
        y: br.y,
        fn: () => {
          const sx = Math.round(br.x - cx)
          const sy = Math.round(br.y - br.z - cy)
          if (sx < -160 || sx > 800) return
          if (br.state === 'destroyed') {
            if (br.destroyAni && br.stateMs < 900) {
              const fade = br.stateMs > 550 ? Math.max(0, 1 - (br.stateMs - 550) / 350) : 1
              this.catalog.drawAniAt(r, br.destroyAni, sx, sy, br.stateMs, false, 0, 0, fade)
            }
          } else if (br.state === 'shaking') {
            this.catalog.drawAniAt(r, br.hitAni || br.basicAni, sx, sy, br.stateMs)
          } else {
            this.catalog.drawAniAt(r, br.basicAni, sx, sy, elapsedMs)
          }
        },
      })
    }

    // Ground Drops (`FieldImage.img #30` chest / coins + dark-teal pill!)
    for (const d of this.drops) {
      yDraw.push({
        y: d.y - 0.2,
        fn: () => this.renderGroundDrop(d, cx, cy, buttons),
      })
    }

    // Monsters
    for (const m of this.monsters) {
      if (m.state === 'dead' && m.fadeMs <= 0) continue
      yDraw.push({
        y: m.y,
        fn: () => this.renderMonster(m, cx, cy, elapsedMs),
      })
    }

    // Self Player + Active Heavy Weapon Under/Over `.ani`s + Miracle Vision Sparks!
    yDraw.push({
      y: this.py + 0.1,
      fn: () => {
        const sx = Math.round(this.px - cx)
        const sy = Math.round(this.py - cy)
        const act = this.activeAction
        if (pctx.selfRig && this.pAlive) {
          // Subtle Miracle Vision (#62 潜能爆发) rising orange aura sparks matching `media_1798301456841_8c72e1ce.jpg`
          for (const sp of this.auraSparks) {
            const a = Math.max(0, Math.min(1, sp.lifeMs / 520))
            r.drawRect(sx + sp.ox - 1, sy + Math.round(sp.oy) - 10, 3, 18, 1.0, 0.55, 0.14, a * 0.65, BlendMode.Additive)
            r.drawRect(sx + sp.ox, sy + Math.round(sp.oy) - 6, 1, 10, 1.0, 0.92, 0.45, a * 0.85, BlendMode.Additive)
          }

          if (act) {
            for (const ua of act.underAnis) {
              this.catalog.drawAniAt(r, ua, sx, sy - Math.round(this.pz), act.phaseMs, this.pFacingLeft)
            }
          }

          const animClock = this.pDashing ? this.pMotionMs * 1.55 : this.pMotionMs
          const topY = this.catalog.drawPaperdoll(
            r,
            pctx.selfRig,
            this.pMotion,
            sx,
            sy,
            animClock,
            this.pFacingLeft,
            this.pz,
          )

          if (act) {
            for (const oa of act.overAnis) {
              this.catalog.drawAniAt(r, oa, sx, sy - Math.round(this.pz), act.phaseMs, this.pFacingLeft)
            }
          }

          // Overhead Title + `60级 大枪` Name matching `media_1798301226844_08eacc02.jpg` & `media_1798301456841_8c72e1ce.jpg`
          if (pctx.selfRig.titleName) {
            this.text.drawText(pctx.selfRig.titleName, sx, topY - 30, {
              align: 'center',
              bold: true,
              r: 1.0,
              g: 0.76,
              b: 0.22,
            })
          }
          this.text.drawText(`${pctx.selfLevel}级 ${pctx.selfName}`, sx, topY - 15, {
            align: 'center',
            r: 0.36,
            g: 0.86,
            b: 1.0,
            bold: true,
          })
        } else if (!this.pAlive) {
          r.drawShadow(sx, sy, 28, 10, 0.7)
          this.text.drawText('角色已阵亡', sx, sy - 28, { align: 'center', bold: true, r: 1, g: 0.38, b: 0.38 })
        }
      },
    })

    // Live PVF Projectiles
    for (const p of this.projectiles) {
      if (p.kind === 'quantum_reticle') continue
      yDraw.push({
        y: p.y + 0.4,
        fn: () => {
          const sx = Math.round(p.x - cx)
          const sy = Math.round(p.y - p.z - cy)
          if (p.kind === 'satellite_beam') {
            // Vertical golden orbital pillar from sky to ground crash
            const gy = Math.round(p.y - cy)
            for (let ty = gy - 64; ty > -80; ty -= 64) {
              this.catalog.drawAniAt(r, 'passiveobject/character/gunner/animation/satelasertile.ani', sx, ty, p.elapsedMs)
            }
            this.catalog.drawAniAt(r, 'passiveobject/character/gunner/animation/satelasermove.ani', sx, gy, p.elapsedMs)
            this.catalog.drawAniAt(r, 'passiveobject/character/gunner/animation/satelasercrashfloor.ani', sx, gy, p.elapsedMs)
            this.catalog.drawAniAt(r, 'passiveobject/character/gunner/animation/satelaserburndodge.ani', sx, gy, p.elapsedMs)
            return
          }
          for (const ani of p.anis) {
            this.catalog.drawAniAt(r, ani, sx, sy, p.elapsedMs, p.dir < 0)
          }
        },
      })
    }

    // Tiled PVF Laser Rifle Beams (`chargedlaserfire3 / chargedlasertile3 / chargedlaserend3`)
    for (const b of this.beams) {
      yDraw.push({
        y: b.y + 0.8,
        fn: () => {
          const sx = Math.round(b.x - cx)
          const sy = Math.round(b.y - b.z - cy)
          const fade = Math.max(0.2, 1 - b.elapsedMs / b.maxLifeMs)
          const fireAni = b.charged
            ? 'passiveobject/character/gunner/animation/laserrifle/chargedlaserfire3.ani'
            : 'passiveobject/character/gunner/animation/laserrifle/laserfire.ani'
          const tileAni = b.charged
            ? 'passiveobject/character/gunner/animation/laserrifle/chargedlasertile3.ani'
            : 'passiveobject/character/gunner/animation/laserrifle/lasertile.ani'
          const endAni = b.charged
            ? 'passiveobject/character/gunner/animation/laserrifle/chargedlaserend3.ani'
            : 'passiveobject/character/gunner/animation/laserrifle/laserend.ani'
          const flip = b.dir < 0
          const stepPx = 64
          for (let off = stepPx; off < b.length - stepPx; off += stepPx) {
            const tx = sx + b.dir * off
            if (tx >= -160 && tx <= 800) {
              this.catalog.drawAniAt(r, tileAni, tx, sy, b.elapsedMs, flip, 0, 0, fade)
            }
          }
          this.catalog.drawAniAt(r, fireAni, sx, sy, b.elapsedMs, flip, 0, 0, fade)
          this.catalog.drawAniAt(r, endAni, sx + b.dir * b.length, sy, b.elapsedMs, flip, 0, 0, fade)
        },
      })
    }

    // Standalone PVF .ani VFX (Explosions, Muzzle Flashes, Hit Sparks)
    for (const v of this.aniVfxs) {
      const wx = v.followPlayer ? this.px + (v.offX ?? 0) : v.x
      const wy = v.followPlayer ? this.py + (v.offY ?? 0) : v.y
      const wz = v.followPlayer ? this.pz : v.z
      yDraw.push({
        y: wy + 1.2,
        fn: () => {
          const sx = Math.round(wx - cx)
          const sy = Math.round(wy - wz - cy)
          for (const ani of v.anis) {
            this.catalog.drawAniAt(r, ani, sx, sy, v.elapsedMs, v.flipX)
          }
        },
      })
    }

    yDraw.sort((a, b) => a.y - b.y)
    for (const item of yDraw) item.fn()

    // 6. Foreground [close] map animations + [close] PathGates
    for (const a of map.anims) {
      if (a.layer === 'close') {
        this.catalog.drawAniAt(r, a.aniPath, a.x - cx, a.y - a.z - cy, elapsedMs)
      }
    }
    for (const g of gates) {
      if (g.gateDef && g.gateDef.layer === 'close') {
        this.renderSinglePathGate(g.gateDef, g.x - cx, g.y - cy, roomCleared, elapsedMs)
      }
    }

    // 7. Floating Damage & Loot Numbers
    for (const dt of this.dmgTexts) {
      const sx = Math.round(dt.x - cx)
      const sy = Math.round(dt.y - cy)
      this.text.drawText(dt.text, sx, sy, {
        align: 'center',
        size: dt.crit ? 15 : 13,
        bold: true,
        r: dt.isElectro ? 0.55 : dt.isHeal ? 0.42 : dt.crit ? 1.0 : 0.98,
        g: dt.isElectro ? 0.94 : dt.isHeal ? 1.0 : dt.crit ? 0.84 : 0.95,
        b: dt.isElectro ? 1.0 : dt.isHeal ? 0.62 : dt.crit ? 0.18 : 0.78,
      })
    }

    // 8. Authentic Dungeon HUD Overlays (Target Monster HP, Top-Right `MiniMap.img`, Bottom-Right `连击杀伤率 / 评分`)
    this.renderDungeonTopOverlays(pctx, mouseX, mouseY, mouseDown, buttons)

    // 9. Entering Title Cut-in Animation
    if (this.titleBannerMs > 0 && this.activeDungeonDef?.enteringTitleAni) {
      const alpha = Math.min(1, this.titleBannerMs / 500)
      this.catalog.drawAniAt(
        r,
        this.activeDungeonDef.enteringTitleAni,
        320,
        145,
        2400 - this.titleBannerMs,
        false,
        0,
        0,
        alpha,
      )
    }

    // 10. Death / Revive Coin Prompt OR Clear Summary & 4-Card Reward Flip!
    if (!this.pAlive) {
      r.drawRect(170, 145, 300, 110, 0.04, 0.06, 0.11, 0.95)
      r.drawOutline(170, 145, 300, 110, 0.85, 0.36, 0.36, 1, 1)
      this.text.drawText('角色已倒下，是否使用复活币？', 320, 162, { align: 'center', bold: true, r: 1, g: 0.86, b: 0.55 })
      this.text.drawText(`剩余复活币：${pctx.coins} 个 (快捷键 C)`, 320, 184, { align: 'center', size: 11, r: 0.88, g: 0.92, b: 0.96 })
      if (pctx.coins > 0) {
        this.drawBtn(mouseX, mouseY, mouseDown, buttons, 'dg:use_coin', 206, 214, 106, 26, '使用复活币 (C)', true)
      }
      this.drawBtn(mouseX, mouseY, mouseDown, buttons, 'dg:giveup', 328, 214, 106, 26, '返回城镇')
    } else if (this.clearPhase === 'summary' || this.clearPhase === 'cards') {
      this.renderClearAndCardFlipOverlay(mouseX, mouseY, mouseDown, pctx, buttons)
    }
  }

  private renderSinglePathGate(
    gateDef: PvfPathGateDef,
    sx: number,
    sy: number,
    roomCleared: boolean,
    elapsedMs: number,
  ): void {
    const r = this.renderer
    for (const e of gateDef.entries) {
      const show =
        e.animType === 0 ||
        (e.animType === 1 && !roomCleared) ||
        (e.animType === 2 && roomCleared)
      if (show) {
        this.catalog.drawAniAt(r, e.aniPath, sx, sy, elapsedMs, false, e.varA, e.varB)
      }
    }
  }

  private drawTiledBackgroundAni(aniPath: string, scrollX: number, scrollY: number): void {
    const ani = this.res.getCachedAni(aniPath)
    if (!ani || !ani.frames.length) return
    const f = ani.frames[0]
    if (f.imageIndex < 0 || f.imageIndex >= ani.images.length) return
    const sh = this.res.ensureImg(ani.images[f.imageIndex])
    const spr = sh?.frames[f.spriteIndex]
    if (!spr || spr.w <= 0) return

    const startX = -(((scrollX % spr.w) + spr.w) % spr.w)
    const rawDy = f.posY + spr.keyY - scrollY
    const dy = spr.h >= 480 ? Math.max(400 - spr.h, rawDy) : rawDy
    for (let dx = startX; dx < 640; dx += spr.w) {
      this.renderer.drawSprite(spr.gpu, spr.sx, spr.sy, spr.w, spr.h, dx, dy, spr.w, spr.h)
    }
  }

  private renderMonster(m: LiveMonster, cx: number, cy: number, elapsedMs: number): void {
    const r = this.renderer
    const sx = Math.round(m.x - cx)
    const sy = Math.round(m.y - cy)
    if (sx < -160 || sx > 800) return

    const alpha = m.state === 'dead' ? Math.max(0, m.fadeMs / 500) : 1
    r.drawShadow(sx, sy, m.role >= 4 ? 34 : 24, 9, 0.55 * alpha)

    const drawY = Math.round(sy - m.z - (m.def?.floatingHeight ?? 0))
    const aniKey = m.state === 'dead' ? 'down' : m.state
    const aniPath = m.def?.anis[aniKey] || m.def?.anis.stay || ''
    let topY = drawY - 78
    const animClock = m.freezeMs > 0 ? 0 : m.stateMs
    if (aniPath) {
      const res = this.catalog.drawAniAt(r, aniPath, sx, drawY, animClock, !m.facingLeft, 0, 0, alpha)
      if (res.drawn) topY = res.topY
      else r.drawRect(sx - 18, drawY - 64, 36, 64, m.role >= 4 ? 0.75 : 0.45, 0.22, 0.28, alpha)
    } else {
      r.drawRect(sx - 18, drawY - 64, 36, 64, m.role >= 4 ? 0.75 : 0.45, 0.22, 0.28, alpha)
    }

    // Visual status indicators (Stun stars / Freeze ice tint / Electrocution sparks)
    if (m.state !== 'dead') {
      if (m.freezeMs > 0) {
        r.drawRect(sx - 18, topY, 36, Math.max(24, drawY - topY), 0.35, 0.82, 1.0, 0.32, BlendMode.Additive)
      }
      if (m.stunMs > 0) {
        this.text.drawText('★ 眩晕 ★', sx, Math.max(14, topY - 14), { align: 'center', size: 10, bold: true, r: 1, g: 0.92, b: 0.28 })
      } else if (m.electroMs > 0 && Math.floor(elapsedMs / 120) % 2 === 0) {
        r.drawRect(sx - 12, topY + 12, 24, 3, 0.55, 0.92, 1.0, 0.7, BlendMode.Additive)
      }
    }
  }

  /** Authentic Ground Drop: `FieldImage.img #30` brown treasure chest / `#25..#27` coins + dark-teal rounded pill (`media_1798301260856_1abf4570.jpg`). */
  private renderGroundDrop(d: LiveGroundDrop, cx: number, cy: number, buttons: PanelButtonRect[]): void {
    const r = this.renderer
    const sx = Math.round(d.x - cx)
    const sy = Math.round(d.y - d.z - cy)
    if (sx < -80 || sx > 720) return

    r.drawShadow(Math.round(d.x - cx), Math.round(d.y - cy), 14, 5, 0.5)
    if (d.itemId === 0) {
      const coinFrame = d.count >= 200 ? 25 : d.count >= 30 ? 27 : 26
      const f = this.getFrame(DUNGEON_UI_IMGS.fieldImage, coinFrame)
      if (f) {
        this.drawFrame(DUNGEON_UI_IMGS.fieldImage, coinFrame, Math.round(sx - f.w * 0.5), sy - f.h)
      } else {
        r.drawRect(sx - 8, sy - 10, 16, 10, 1.0, 0.82, 0.18, 0.95)
      }
      const lbl = `${d.count} 金币`
      const lw = this.text.measureWidth(lbl, 11, false) + 12
      const px = Math.round(sx - lw * 0.5)
      const py = sy - 34
      r.drawRect(px, py, lw, 16, 0.05, 0.19, 0.22, 0.84)
      r.drawOutline(px, py, lw, 16, 0.43, 0.61, 0.63, 0.9, 1)
      this.text.drawText(lbl, sx, py + 3, { align: 'center', size: 11, r: 1, g: 0.92, b: 0.52 })
    } else {
      const det = this.tooltipEngine.peekItem(d.itemId)
      const rc = det ? rarityColor(det.rarity, det.kind === 'avatar') : [0.96, 0.98, 0.98]
      // Authentic PVF [field image], defaulting to `item/fieldimage.img #30` (24x20 brown treasure chest!)
      const fieldRef = det?.fieldIcon ?? { img: DUNGEON_UI_IMGS.fieldImage, frame: 30 }
      const f = this.getFrame(fieldRef.img, fieldRef.frame) ?? this.getFrame(DUNGEON_UI_IMGS.fieldImage, 30)
      if (f) {
        this.renderer.drawSprite(
          f.gpu,
          f.sx,
          f.sy,
          f.w,
          f.h,
          Math.round(sx - f.w * 0.5),
          sy - f.h,
          f.w,
          f.h,
        )
      } else {
        r.drawRect(sx - 12, sy - 20, 24, 20, 0.48, 0.32, 0.14, 0.96)
      }
      const label = det?.name ?? `物品 #${d.itemId}`
      const lw = this.text.measureWidth(label, 11, false) + 14
      const px = Math.round(sx - lw * 0.5)
      const py = sy - (f ? f.h : 20) - 19
      // Exact dark-teal rounded pill matching `media_1798301260856_1abf4570.jpg` ("生锈的铁片")
      r.drawRect(px, py, lw, 17, 0.05, 0.19, 0.22, 0.84)
      r.drawOutline(px, py, lw, 17, 0.43, 0.61, 0.63, 0.92, 1)
      this.text.drawText(label, sx, py + 3, { align: 'center', size: 11, r: rc[0], g: rc[1], b: rc[2] })
    }
    buttons.push({ id: `dg:pickup:${d.objId}`, x: sx - 26, y: sy - 44, w: 52, h: 46 })
  }

  private renderDungeonTopOverlays(
    _pctx: DungeonPlayerContext,
    _mouseX: number,
    _mouseY: number,
    _mouseDown: boolean,
    _buttons: PanelButtonRect[],
  ): void {
    const r = this.renderer

    // 1. Top-Left Target Monster HP Bar (shown cleanly after player engages a monster!)
    const tm = this.targetMonster
    if (tm && tm.hp > 0 && this.totalHitsDealt > 0) {
      r.drawRect(8, 6, 248, 34, 0.03, 0.06, 0.11, 0.86)
      r.drawOutline(8, 6, 248, 34, 0.40, 0.50, 0.64, 0.9, 1)
      if (tm.def?.faceIcon) {
        this.drawFrame(tm.def.faceIcon.img, tm.def.faceIcon.frame, 12, 9, false, 26, 26)
      } else {
        r.drawRect(12, 9, 26, 26, 0.35, 0.16, 0.22, 0.95)
      }
      const prefix = tm.role >= 4 ? '[领主] ' : tm.role >= 1 ? '[精英] ' : ''
      this.text.drawText(`${prefix}Lv.${tm.level} ${tm.def?.name ?? '#' + tm.monsterId}`, 44, 10, {
        size: 11,
        bold: true,
        r: tm.role >= 4 ? 1.0 : 0.95,
        g: tm.role >= 4 ? 0.72 : 0.92,
        b: tm.role >= 4 ? 0.88 : 0.82,
      })
      const ratio = Math.max(0, Math.min(1, tm.hp / Math.max(1, tm.hpMax)))
      r.drawRect(44, 25, 204, 9, 0.10, 0.06, 0.08, 0.95)
      r.drawRect(44, 25, Math.round(204 * ratio), 9, tm.role >= 4 ? 0.96 : 0.88, 0.26, tm.role >= 4 ? 0.55 : 0.22, 0.96)
    }

    // 2. Authentic Top-Right `MiniMap.img` + `dg.minimapImg` (`map/minimap/act1.img`) Radar & Room Grid!
    //    Matches `media_1798301226844_08eacc02.jpg` & `media_1798301260856_1abf4570.jpg` 1:1:
    //    - Behind: `minimap.img #2` top maroon title banner (at x=432, y=3) + left-protruding circular radar ring (at x=398, y=18)
    //    - In front: `78x94` rectangular minimap box `(554, 22, 78, 94)` with `"地图"` header + `74x74` `Act1.img` room grid!
    const dg = this.activeDungeonDef
    const dgTitle = dg?.name ?? '洛兰'

    const f2 = this.getFrame(DUNGEON_UI_IMGS.minimap, 2)
    if (f2) {
      // Top maroon dungeon title banner + gold filigree swirl (`srcY = 0..19`) flush to top-right `x = 634`
      this.renderer.drawSprite(f2.gpu, f2.sx, f2.sy, f2.w, Math.min(19, f2.h), 432, 3, f2.w, Math.min(19, f2.h))
      // Circular radar ring (`srcY = 19..f2.h`) protruding on the left of `(554, 22)` (`x = 496..556`)!
      if (f2.h > 19) {
        this.renderer.drawSprite(f2.gpu, f2.sx, f2.sy + 19, f2.w, f2.h - 19, 398, 20, f2.w, f2.h - 19)
      }
    }
    this.text.drawText(dgTitle, 594, 6, { align: 'center', size: 12, bold: true, r: 0.04, g: 0.03, b: 0.02 })
    this.text.drawText(dgTitle, 593, 5, { align: 'center', size: 12, bold: true, r: 0.96, g: 0.92, b: 0.80 })

    // Rectangular `78x94` minimap panel drawn ON TOP of the right half of the circular radar ring
    r.drawRect(554, 22, 78, 94, 0.11, 0.10, 0.07, 0.96)
    r.drawRect(555, 23, 76, 16, 0.17, 0.15, 0.10, 0.98)
    this.drawFrame(DUNGEON_UI_IMGS.minimap, 36, 581, 25) // "地图"
    r.drawOutline(616, 25, 11, 11, 0.62, 0.56, 0.42, 0.95, 1)
    this.text.drawText('N', 621, 26, { align: 'center', size: 9, r: 0.86, g: 0.80, b: 0.64 })

    const boxX = 556
    const boxY = 40
    this.drawFrame(DUNGEON_UI_IMGS.minimap, 1, boxX, boxY)
    r.drawOutline(554, 22, 78, 94, 0.62, 0.55, 0.38, 0.98, 1)
    r.drawRect(555, 39, 76, 1, 0.52, 0.46, 0.32, 0.95)

    const mw = dg ? Math.max(1, dg.mazeW) : 3
    const mh = dg ? Math.max(1, dg.mazeH) : 3
    const minimapTilesImg = dg?.minimapImg || 'map/minimap/act1.img'

    const isAdjacentToVisited = (tx: number, ty: number): boolean => {
      const dirs: Array<[number, number, number]> = [
        [-1, 0, 1],
        [1, 0, 4],
        [0, -1, 8],
        [0, 1, 2],
      ]
      for (const [ox, oy, needBit] of dirs) {
        const vx = tx + ox
        const vy = ty + oy
        if (this.visitedRooms.has(`${vx},${vy}`)) {
          const vMask = dg?.doorGrid[vy]?.[vx] ?? 0
          if ((vMask & needBit) !== 0) return true
        }
      }
      return false
    }

    r.setScissor(boxX, boxY, 74, 74)
    const startRx = mw <= 4 ? 0 : this.roomX - 2
    const startRy = mh <= 4 ? 0 : this.roomY - 2
    const colsToDraw = mw <= 4 ? mw : 5
    const rowsToDraw = mh <= 4 ? mh : 5
    const gx0 = mw <= 4 ? boxX + 74 - mw * 18 - 2 : boxX + 1
    const gy0 = mh <= 4 ? boxY + 2 : boxY + 1

    for (let dy = 0; dy < rowsToDraw; dy++) {
      for (let dx = 0; dx < colsToDraw; dx++) {
        const rx = startRx + dx
        const ry = startRy + dy
        if (rx < 0 || ry < 0 || rx >= mw || ry >= mh) continue
        const mask = dg?.doorGrid[ry]?.[rx] ?? 0
        if (mask === 0 && !(rx === this.roomX && ry === this.roomY)) continue

        const cx = gx0 + dx * 18
        const cy = gy0 + dy * 18
        const isCur = rx === this.roomX && ry === this.roomY
        const isBoss = rx === this.bossX && ry === this.bossY
        const isVis = this.visitedRooms.has(`${rx},${ry}`)

        if (isVis && mask > 0) {
          this.drawFrame(DUNGEON_UI_IMGS.minimap, 0, cx - 2, cy - 2)
          const tileFrame = ((Math.abs(rx * 3 + ry)) & 3) + (mask - 1) * 8 + (isCur ? 4 : 0)
          if (!this.drawFrame(minimapTilesImg, tileFrame, cx, cy)) {
            r.drawRect(cx + 1, cy + 1, 16, 16, 0.16, isCur ? 0.65 : 0.34, 0.16, 0.95)
          }
          if (!isCur && !isBoss) {
            this.drawFrame(DUNGEON_UI_IMGS.minimap, 25, cx + 5, cy + 5, false, 8, 8, 0.7)
          }
        } else if (!isVis && isAdjacentToVisited(rx, ry)) {
          if (!this.drawFrame(minimapTilesImg, 120, cx, cy)) {
            r.drawRect(cx + 1, cy + 1, 16, 16, 0.34, 0.68, 0.18, 0.95)
          }
          this.text.drawText('?', cx + 9, cy + 3, { align: 'center', size: 11, bold: true, r: 0.10, g: 0.28, b: 0.08 })
        } else if (isBoss) {
          this.drawFrame(DUNGEON_UI_IMGS.minimap, 0, cx - 2, cy - 2)
        }

        if (isBoss) {
          this.drawFrame(DUNGEON_UI_IMGS.minimap, 37, cx + 1, cy + 2)
        }
        if (isCur) {
          this.drawFrame(DUNGEON_UI_IMGS.minimap, 3, cx + 6, cy + 3)
        }
      }
    }
    r.setScissor(0, 0, 640, 480)

    // 3. Combo Counter above Score on Right
    if (this.comboCount >= 2) {
      this.text.drawText(`${this.comboCount} Combo`, 630, 304, {
        align: 'right',
        size: 16,
        bold: true,
        r: 1.0,
        g: 0.84,
        b: 0.26,
      })
    }

    // 4. Bottom-Right `X% 连击杀伤率` & `F..SSS 评分` above MP orb!
    //    Matches `media_1798301226844_08eacc02.jpg` (`0% 连击杀伤率 / F 评分` -> `50% 连击杀伤率 / F 评分`)
    const techPct = this.getTechHitRatePct()
    const rankNames = ['SSS', 'SS', 'S', 'A', 'B', 'C', 'D', 'E', 'F']
    const rankLabel = `${rankNames[this.getLiveRankIdx()]} 评分`
    const rateLabel = `${techPct}% 连击杀伤率`
    this.text.drawText(rateLabel, 631, 336, { align: 'right', size: 13, bold: true, r: 0.02, g: 0.03, b: 0.05 })
    this.text.drawText(rateLabel, 630, 335, { align: 'right', size: 13, bold: true, r: 0.90, g: 0.93, b: 0.96 })
    this.text.drawText(rankLabel, 631, 355, { align: 'right', size: 13, bold: true, r: 0.02, g: 0.03, b: 0.05 })
    this.text.drawText(rankLabel, 630, 354, { align: 'right', size: 13, bold: true, r: 0.90, g: 0.93, b: 0.96 })
  }

  // ============================================================================
  // Render 3: Authentic Clear Rank Summary (`result2.img`) & 4-Card Reward Flip (`reward.img`)
  // ============================================================================
  private renderClearAndCardFlipOverlay(
    mouseX: number,
    mouseY: number,
    mouseDown: boolean,
    pctx: DungeonPlayerContext,
    buttons: PanelButtonRect[],
  ): void {
    const r = this.renderer
    const info = this.clearInfo
    const totalExp = (info?.baseExp ?? 0) + (info?.rankExp ?? 0)
    const sec = Math.max(1, Math.round((info?.clearMs ?? 12000) / 1000))

    if (this.clearPhase === 'summary') {
      // Authentic right-aligned `result2.img` dark blue vignette (#0 372x480 at x=268) + #4 teal magic circle + Chinese labels!
      if (!this.drawFrame(DUNGEON_UI_IMGS.result2, 0, 268, 0)) {
        r.drawRect(268, 0, 372, 392, 0.02, 0.06, 0.14, 0.88)
      }
      this.drawFrame(DUNGEON_UI_IMGS.result2, 4, 340, 62, false, undefined, undefined, 0.45, BlendMode.Additive)
      this.drawFrame(DUNGEON_UI_IMGS.result2, 6, 312, 24, true) // 成绩
      this.drawFrame(DUNGEON_UI_IMGS.result2, 2, 318, 72)       // 连击杀伤率 / 最高连击点数
      this.drawFrame(DUNGEON_UI_IMGS.result2, 3, 318, 166)      // 通关时间
      this.drawFrame(DUNGEON_UI_IMGS.result2, 9, 318, 204)      // 评分
      // Rank letter sprite (`result2.img #18` = SSS .. `#26` = F)
      this.drawFrame(DUNGEON_UI_IMGS.result2, 18 + Math.min(8, this.computedRankIdx), 516, 224, true)
      this.drawFrame(DUNGEON_UI_IMGS.result2, 7, 318, 286)      // 经验值

      this.text.drawText(`${this.getTechHitRatePct()}%`, 598, 79, { align: 'right', size: 13, bold: true, r: 1, g: 0.92, b: 0.55 })
      this.text.drawText(`${this.maxCombo}`, 598, 134, { align: 'right', size: 13, bold: true, r: 0.65, g: 0.94, b: 1 })
      this.text.drawText(`${Math.floor(sec / 60)}分 ${sec % 60}秒`, 598, 174, { align: 'right', size: 12, bold: true, r: 0.95, g: 0.95, b: 0.92 })
      this.text.drawText(`+${totalExp.toLocaleString()}`, 598, 298, { align: 'right', size: 15, bold: true, r: 0.52, g: 1.0, b: 0.64 })

      this.drawBtn(mouseX, mouseY, mouseDown, buttons, 'dg:to_cards', 462, 352, 136, 24, '翻开通关奖励牌 →', true)
      return
    }

    // Authentic 4-Card Reward Flip (`reward.img #33, #84, #82, #36/#37, #41/#42, #94, #101, #124/#135, #95..97`)
    if (!this.drawFrame(DUNGEON_UI_IMGS.reward, 33, 0, 0, false, 640, 392, 0.88)) {
      r.drawRect(0, 0, 640, 392, 0.02, 0.05, 0.12, 0.84)
    }
    this.drawFrame(DUNGEON_UI_IMGS.reward, 84, 0, 0, true) // "奖励" at k=(283, 6)
    this.drawFrame(DUNGEON_UI_IMGS.reward, 82, 0, 0, true) // "请选择奖励卡牌 (快捷键 1-8)" at k=(177, 67)

    const startX = 10
    const gapX = 156

    // Top Row: 4 Free Cards (type = 0, idx = 0..3, hotkeys 1..4)
    const freePicked = this.cardState.freeIdx !== 0xff
    for (let i = 0; i < 4; i++) {
      const cx = startX + i * gapX
      const cy = 92
      const isChosen = this.cardState.freeIdx === i
      const hov = !freePicked && mouseX >= cx && mouseX <= cx + 153 && mouseY >= cy && mouseY <= cy + 97

      if (isChosen) {
        this.drawFrame(DUNGEON_UI_IMGS.reward, 42, cx + 6, cy + 18)
        this.drawFrame(DUNGEON_UI_IMGS.reward, 41, cx, cy)
        this.renderFlippedCardContent(
          cx,
          cy,
          mouseX,
          mouseY,
          info?.freeItemId ?? 0,
          info?.freeCount ?? 1,
          info?.freeBonusGold ?? 0,
          pctx,
        )
      } else if (freePicked) {
        this.drawFrame(DUNGEON_UI_IMGS.reward, 42, cx + 6, cy + 18, false, undefined, undefined, 0.45)
        this.drawFrame(DUNGEON_UI_IMGS.reward, 94, cx, cy, false, undefined, undefined, 0.65)
      } else {
        this.drawFrame(DUNGEON_UI_IMGS.reward, hov ? 37 : 36, cx, cy)
        this.drawFrame(DUNGEON_UI_IMGS.reward, 73 + i, cx + 62, cy + 28, true) // blue number 1..4
        buttons.push({ id: `dg:card:0:${i}`, x: cx, y: cy, w: 153, h: 97 })
      }
    }

    // Middle gold card prompt (`reward.img #101` "支付金币，可额外翻开黄金卡牌")
    this.drawFrame(DUNGEON_UI_IMGS.reward, 101, 139, 196)

    // Bottom Row: 4 Gold Cards (type = 1, idx = 0..3, hotkeys 5..8)
    const goldCost = info?.goldCardCost ?? 0
    const goldPicked = this.cardState.goldIdx !== 0xff
    const canAffordGold = pctx.gold >= goldCost
    for (let i = 0; i < 4; i++) {
      const cx = startX + i * gapX
      const cy = 224
      const isChosen = this.cardState.goldIdx === i
      const hov = !goldPicked && canAffordGold && mouseX >= cx && mouseX <= cx + 153 && mouseY >= cy && mouseY <= cy + 97

      if (isChosen) {
        this.drawFrame(DUNGEON_UI_IMGS.reward, 42, cx + 6, cy + 18)
        this.drawFrame(DUNGEON_UI_IMGS.reward, 138, cx, cy)
        this.renderFlippedCardContent(
          cx,
          cy,
          mouseX,
          mouseY,
          this.cardState.goldItemId,
          this.cardState.goldCount || 1,
          this.cardState.goldBonusGold,
          pctx,
        )
      } else if (goldPicked) {
        this.drawFrame(DUNGEON_UI_IMGS.reward, 135, cx, cy, false, undefined, undefined, 0.55)
      } else if (!canAffordGold) {
        // Native Chinese `#135` ("黄金卡牌 / 金币余额不足")!
        this.drawFrame(DUNGEON_UI_IMGS.reward, 135, cx, cy)
      } else {
        // Native Chinese `#124` ("黄金卡牌 / 金币") + gold cost + gold number 5..8!
        this.drawFrame(DUNGEON_UI_IMGS.reward, 124, cx, cy)
        if (hov) r.drawOutline(cx, cy, 153, 97, 1.0, 0.88, 0.32, 1, 2)
        this.text.drawText(goldCost.toLocaleString(), cx + 76, cy + 62, {
          align: 'center',
          size: 11,
          bold: true,
          r: 1.0,
          g: 0.90,
          b: 0.36,
        })
        buttons.push({ id: `dg:card:1:${i}`, x: cx, y: cy, w: 153, h: 97 })
      }
    }

    // Bottom 3 Post-Clear Action Buttons (`1:75 EPLP_COMMAND` cmd = 0, 1, 2)
    this.drawBtn(mouseX, mouseY, mouseDown, buttons, 'dg:eplp:0', 118, 344, 124, 26, '再次挑战地下城', true)
    this.drawBtn(mouseX, mouseY, mouseDown, buttons, 'dg:eplp:1', 258, 344, 124, 26, '选择其他地下城')
    this.drawBtn(mouseX, mouseY, mouseDown, buttons, 'dg:eplp:2', 398, 344, 124, 26, '返回城镇 (ESC)')
  }

  private renderFlippedCardContent(
    x: number,
    y: number,
    mouseX: number,
    mouseY: number,
    itemId: number,
    count: number,
    bonusGold: number,
    pctx: DungeonPlayerContext,
  ): void {
    const r = this.renderer
    if (itemId > 0) {
      const det = this.tooltipEngine.peekItem(itemId)
      const rc = det ? rarityColor(det.rarity, det.kind === 'avatar') : [1, 1, 1]
      const ix = x + 14
      const iy = y + 32
      this.drawFrame(DUNGEON_UI_IMGS.winCommon, 57, ix - 1, iy - 1, false, 30, 30)
      drawPvfItemIcon(r, this.res, det?.icon ?? null, det, ix, iy, { w: 28, h: 28 })
      if (det?.kind === 'stackable' && count > 1) {
        this.text.drawText(String(count), ix + 27, iy + 1, { align: 'right', size: 10, r: 1, g: 1, b: 1 })
      }
      const nm = det?.name ?? `物品 #${itemId}`
      this.text.drawText(nm.length > 9 ? nm.slice(0, 9) + '…' : nm, x + 48, y + 36, {
        size: 11,
        bold: true,
        r: rc[0],
        g: rc[1],
        b: rc[2],
      })
      if (mouseX >= ix && mouseX <= ix + 28 && mouseY >= iy && mouseY <= iy + 28 && pctx.onHoverTooltip) {
        pctx.onHoverTooltip({
          kind: 'item',
          x: ix + 14,
          y: iy + 14,
          inst: {
            itemId,
            countOrSeed: det && det.kind !== 'stackable' ? 999 : Math.max(1, count),
            upgrade: 0,
            durability: det?.maxDurability ?? 0,
            seal: 0,
            isAvatarTab: det?.kind === 'avatar',
            isEquipped: false,
          },
        })
      }
    }
    if (bonusGold > 0) {
      this.text.drawText(`+${bonusGold.toLocaleString()} 金币`, x + 48, y + 58, {
        size: 11,
        bold: true,
        r: 1.0,
        g: 0.88,
        b: 0.35,
      })
    }
  }

  private drawBtn(
    mx: number,
    my: number,
    mDown: boolean,
    buttons: PanelButtonRect[],
    id: string,
    x: number,
    y: number,
    w: number,
    h: number,
    label: string,
    goldAccent = false,
    disabled = false,
  ): void {
    const hov = !disabled && mx >= x && mx <= x + w && my >= y && my <= y + h
    const down = hov && mDown
    const r = this.renderer

    if (!goldAccent && w <= 90 && h <= 26) {
      const fIdx = disabled ? 15 : hov ? (down ? 14 : 13) : 12
      if (this.drawFrame(DUNGEON_UI_IMGS.winCommon, fIdx, x, y, false, w, h, disabled ? 0.55 : 1)) {
        this.text.drawText(label, x + Math.round(w * 0.5), y + Math.floor((h - 11) * 0.5) + (down ? 1 : 0), {
          align: 'center',
          size: 11,
          r: disabled ? 0.55 : 0.96,
          g: disabled ? 0.58 : 0.94,
          b: disabled ? 0.62 : 0.88,
        })
        if (!disabled) buttons.push({ id, x, y, w, h })
        return
      }
    }

    r.drawRect(
      x,
      y + (down ? 1 : 0),
      w,
      h,
      disabled ? 0.08 : goldAccent ? (hov ? 0.44 : 0.30) : hov ? 0.16 : 0.09,
      disabled ? 0.10 : goldAccent ? (hov ? 0.32 : 0.22) : hov ? 0.34 : 0.20,
      disabled ? 0.13 : goldAccent ? 0.10 : hov ? 0.58 : 0.36,
      0.96,
    )
    r.drawOutline(
      x,
      y + (down ? 1 : 0),
      w,
      h,
      disabled ? 0.28 : goldAccent ? 0.96 : 0.46,
      disabled ? 0.32 : goldAccent ? 0.78 : 0.68,
      disabled ? 0.38 : goldAccent ? 0.30 : 0.94,
      1,
      1,
    )
    this.text.drawText(label, x + Math.round(w * 0.5), y + Math.floor((h - 12) * 0.5) + (down ? 1 : 0), {
      align: 'center',
      size: 11,
      bold: goldAccent,
      r: disabled ? 0.52 : 0.96,
      g: disabled ? 0.54 : 0.92,
      b: disabled ? 0.58 : 0.80,
    })
    if (!disabled) buttons.push({ id, x, y, w, h })
  }
}
