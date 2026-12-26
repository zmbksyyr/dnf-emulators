-- DNF115CN AI v4: Full 71-subclass + zero-command autonomous dungeon learning brain (Lua 5.4.9 tacticsApi=2).
-- Strict DLL sandbox compliance: pure Lua 5.4, no regex/os/io/protected-call/metatable, O(N) < 2ms/tick.
local T = { tacticsApi = 2, thinkInterval = 60 }
local SKIP_SKILLS = { [169]=true, [175]=true, [190]=true, [452]=true, [504]=true, [505]=true }
local PB = type(PLAYBOOK) == "table" and PLAYBOOK or {}

local function abs(n) if n < 0 then return -n end return n end
local function roomKeyOf(r) return r and ((r.x or 0) * 1000 + (r.y or 0)) or 0 end
local function sep2(a, b)
    local x, y = abs((a.x or 0) - (b.x or 0)), abs((a.y or 0) - (b.y or 0))
    return x * x + y * y, x, y
end
local function hpPct(a)
    if not a or not a.hp or not a.maxHp or a.maxHp <= 0 then return 100 end
    return (a.hp * 100) / a.maxHp
end

-- Parse space-delimited auto-event from server SSE -> CNRTI001 inbox (pure byte scan, sandbox-safe)
local function splitTwo(s)
    local sp = string.find(s, " ", 1, true)
    if not sp then return s, nil end
    return string.sub(s, 1, sp - 1), tonumber(string.sub(s, sp + 1))
end

local function ensureTeam(ctx, room, now)
    local team = ctx.team
    if type(team) ~= "table" then
        team = ctx.memory._team
        if type(team) ~= "table" then team = {}; ctx.memory._team = team end
    end
    if team.room ~= room or (team.lastTime and now + 5000 < team.lastTime) then
        team.room = room
        team.entered = now
        team.members = {}
        team.mobTrack = {}
        team.invulMobs = {}
        team.focusMobs = {}
        team.ignoreMobs = {}
        team.bossTrack = nil
        team.burstUntil = 0
        team.sunOrderUntil = 0
        team.holdUntil = 0
        team.retreatUntil = 0
        team.sunActiveUntil = 0
        team.allyLowUntil = 0
        team.allyDeadUntil = 0
        team.probeNext = 0
        team.reportedInvul = {}
        team.reportedBreak = false
        team.lastTime = now
    elseif not team.lastTime or now > team.lastTime then
        team.lastTime = now
    end
    return team
end

function T:Start(ctx)
    local m = ctx.memory
    m.fails, m.backoff, m.stuckTargets, m.buffs, m.auras, m.heals, m.shields, m.revives, m.holdMap = {}, {}, {}, {}, {}, {}, {}, {}, {}
    local c = ctx.config or {}
    for _, id in ipairs(c.buffs or {}) do m.buffs[id] = true end
    for _, id in ipairs(c.subBuffs or {}) do m.buffs[id] = true end
    for _, id in ipairs(c.auras or {}) do m.auras[id] = true end
    for _, id in ipairs(c.heals or {}) do m.heals[id] = true end
    for _, id in ipairs(c.shields or {}) do m.shields[id] = true end
    for _, id in ipairs(c.revives or {}) do m.revives[id] = true end
    if type(c.holdMs) == "table" then
        for k, v in pairs(c.holdMs) do m.holdMap[k] = v end
    end
    m.room, m.pending, m.approach, m.lastTime = nil, nil, nil, nil
    m.reported = false
    m.prevHp = nil
    m.dmgWindowStart, m.dmgAccum = 0, 0
    m.escape = 0
    m.creatorBurstTicks = 0
    m.auraCastRoom = {}
    m.skillScore = {}
    m.skillEffRange = {}
    m.sunTryStart = nil
end

local function isReady(self, m, id, now)
    return id and id > 0 and not SKIP_SKILLS[id] and now >= (m.backoff[id] or 0) and self:Ready(id)
end

local function byStage(map, stage)
    if not map then return nil end
    local v = map[stage]
    if v == nil then v = map[tostring(stage)] end
    return v
end

-- Consume fully automatic server combat signals from CNRTI001 inbox (burst/sun/hold/retreat/focus/ignore/ally_low/ally_dead)
local function consumeAutoMessages(ctx, team, now)
    local msgs = ctx.messages
    if not msgs then return end
    for _, raw in ipairs(msgs) do
        if type(raw) == "string" and #raw > 0 then
            local cmd, val = splitTwo(raw)
            if cmd == "burst" then
                local dur = (val or 12) * 1000
                if now + dur > team.burstUntil then team.burstUntil = now + dur end
                team.holdUntil = 0
            elseif cmd == "sun" then
                local dur = (val or 12) * 1000
                if now + dur > team.sunOrderUntil then team.sunOrderUntil = now + dur end
                if now + dur > team.burstUntil then team.burstUntil = now + dur end
                team.holdUntil = 0
            elseif cmd == "hold" then
                local dur = (val or 5) * 1000
                if now + dur > team.holdUntil then team.holdUntil = now + dur end
            elseif cmd == "retreat" then
                local dur = (val or 4) * 1000
                if now + dur > team.retreatUntil then team.retreatUntil = now + dur end
            elseif cmd == "focus" and val and val > 0 then
                team.focusMobs[val] = now + 20000
            elseif cmd == "ignore" and val and val > 0 then
                team.ignoreMobs[val] = now + 20000
            elseif cmd == "ally_low" then
                team.allyLowUntil = now + 4500
            elseif cmd == "ally_dead" then
                team.allyDeadUntil = now + 8000
            end
        end
    end
end

local function enemyKey(e)
    if not e then return nil end
    if e.handle and e.handle ~= 0 then return e.handle end
    return e.id and (e.id * 10 + (e.isBoss and 1 or 0)) or nil
end

-- Track enemies for dynamic invulnerability, HP-lock, and Boss groggy DPS acceleration (shared via ctx.team)
local function updateEnemyIntelligence(self, ctx, team, pb, now)
    local enemies = ctx.enemies or {}
    local hpLock = pb and pb.hl or 0
    local rk = team.room or 0
    for _, e in ipairs(enemies) do
        if e and e.id and e.hp and e.hp > 0 then
            local key = enemyKey(e)
            local tr = team.mobTrack[key]
            if not tr then
                tr = {
                    lastHp = e.hp,
                    maxHp = e.maxHp or e.hp,
                    lastDrop = now,
                    hitsSinceDrop = 0,
                    wasInvul = false,
                    invulUntil = 0,
                    sampleTime = now,
                    sampleHp = e.hp,
                    dpsBase = 0,
                    isBoss = e.isBoss and true or false,
                }
                team.mobTrack[key] = tr
            else
                if e.hp < tr.lastHp then
                    local drop = tr.lastHp - e.hp
                    local dt = now - tr.sampleTime
                    if dt >= 700 then
                        local shortDps = (tr.sampleHp - e.hp) * 1000 / dt
                        if shortDps > 0 then
                            if e.isBoss then
                                -- Groggy / break window detection: either recovering from invuln OR DPS spikes >= 2.3x EMA baseline!
                                if tr.wasInvul and drop > 0 then
                                    team.burstUntil = now + 12000
                                    team.holdUntil = 0
                                    if not team.reportedBreak then
                                        team.reportedBreak = true
                                        self:Note("@L|brk|" .. tostring(e.id) .. "|" .. tostring(rk))
                                    end
                                elseif tr.dpsBase > 0 and shortDps >= tr.dpsBase * 2.3 and (now - team.entered) >= 2500 then
                                    team.burstUntil = now + 12000
                                    if not team.reportedBreak then
                                        team.reportedBreak = true
                                        self:Note("@L|brk|" .. tostring(e.id) .. "|" .. tostring(rk))
                                    end
                                end
                                if tr.dpsBase <= 0 then
                                    tr.dpsBase = shortDps
                                else
                                    tr.dpsBase = tr.dpsBase * 0.78 + shortDps * 0.22
                                end
                            end
                        end
                        tr.sampleTime = now
                        tr.sampleHp = e.hp
                    end
                    tr.lastHp = e.hp
                    tr.lastDrop = now
                    tr.hitsSinceDrop = 0
                    tr.wasInvul = false
                    tr.invulUntil = 0
                elseif now >= (tr.invulUntil or 0) then
                    -- Only evaluate invulnerability when NOT already inside a hold window;
                    -- reset hitsSinceDrop/lastDrop on trigger so the hold window always expires cleanly!
                    local pct = hpPct(e)
                    local lockedByRule = (e.isBoss and hpLock > 0 and pct <= hpLock + 1 and tr.hitsSinceDrop >= 2 and (now - tr.lastDrop) >= 1600)
                    local stalledByHits = (tr.hitsSinceDrop >= 3 and (now - tr.lastDrop) >= 1800)
                    if lockedByRule or stalledByHits then
                        tr.wasInvul = true
                        tr.invulUntil = now + 3200
                        tr.hitsSinceDrop = 0
                        tr.lastDrop = now
                        if not e.isBoss and not team.reportedInvul[e.id] then
                            team.reportedInvul[e.id] = true
                            self:Note("@L|inv|" .. tostring(e.id) .. "|" .. tostring(rk))
                        end
                    end
                end
            end
            if e.isBoss then team.bossTrack = tr end
        end
    end
end

local function recordPendingFeedback(m, team, now, skillId, succeeded)
    local sc = m.skillScore[skillId] or 1.0
    if succeeded then
        m.skillScore[skillId] = sc * 0.8 + 1.0 * 0.2
        if m.pendingTargetKey and team.mobTrack[m.pendingTargetKey] then
            team.mobTrack[m.pendingTargetKey].hitsSinceDrop = team.mobTrack[m.pendingTargetKey].hitsSinceDrop + 1
        end
    else
        m.skillScore[skillId] = sc * 0.7
    end
end

-- Ready -> cooldown is the 115 API's observable acknowledgement. Never resend every frame.
local function observe(self, m, team, now)
    local skillId = m.pending
    if not skillId then return end
    local confirmWindow = m.pendingWindow or 760
    if not self:Ready(skillId) or (m.buffs[skillId] and self:SkillOn(skillId)) then
        m.fails[skillId] = 0
        m.backoff[skillId] = now + (m.buffs[skillId] and 2400 or 90)
        if m.auras[skillId] or m.buffs[skillId] then m.auraCastRoom[skillId] = true end
        recordPendingFeedback(m, team, now, skillId, true)
        if m.pendingIsSun then
            team.sunActiveUntil = now + 22000
            m.sunTryStart = nil
        end
        if not m.reported then
            self:Note("v4 技能生效 id=" .. tostring(skillId))
            m.reported = true
        end
    elseif now - m.sent < confirmWindow then
        return
    else
        local f = (m.fails[skillId] or 0) + 1
        m.fails[skillId] = f
        m.backoff[skillId] = now + (f == 1 and 1500 or f == 2 and 6000 or 30000)
        recordPendingFeedback(m, team, now, skillId, false)
        -- Online range contraction for skills that keep failing to confirm at edge of range
        if m.pendingDist and m.pendingDist > 160 then
            local cur = m.skillEffRange[skillId] or m.pendingDist
            m.skillEffRange[skillId] = math.max(150, math.floor(cur * 0.82))
        end
        if f == 2 then self:Note("v4 技能退避 id=" .. tostring(skillId)) end
    end
    m.pending = nil
    m.pendingTargetKey = nil
    m.pendingIsSun = false
    m.pendingDist = nil
end

local function cast(m, now, id, target, key, isSun, dist)
    m.pending = id
    m.sent = now
    m.approach = nil
    m.pendingIsSun = isSun and true or false
    m.pendingDist = dist
    m.pendingTargetKey = enemyKey(target)
    local hold = m.holdMap[id] or 0
    m.pendingWindow = hold > 760 and hold or 760
    local dec = { target = target, action = { skill = id, key = key }, dest = target and "target" or "stay", move = "walk" }
    if hold > 0 and hold <= 3000 then dec.hold = hold end
    return dec
end

local function follow(run, hold)
    local dec = { action = "none", dest = "leader", move = run and "run" or "walk" }
    if hold and hold > 0 then dec.hold = hold end
    return dec
end

local function isMobIgnored(e, team, pb, now)
    if not e or not e.id then return false end
    if pb and pb.ig and pb.ig[e.id] and not e.isBoss then return true end
    if team.ignoreMobs[e.id] and now < team.ignoreMobs[e.id] and not e.isBoss then return true end
    return false
end

local function isMobInvuln(e, team, now)
    local key = enemyKey(e)
    if not key then return false end
    local tr = team.mobTrack[key]
    return tr and now < (tr.invulUntil or 0)
end

local function isMobFocused(e, team, pb, now)
    if not e or not e.id then return false end
    if pb and pb.fc and pb.fc[e.id] then return true end
    if team.focusMobs[e.id] and now < team.focusMobs[e.id] then return true end
    return false
end

local function pickTarget(ctx, m, team, pb, now)
    local best, bestScore
    local anyAttackable = false
    local bossRef = nil
    local function consider(e)
        if not e or (e.hp and e.hp <= 0) then return end
        if isMobIgnored(e, team, pb, now) then return end
        if e.isBoss then bossRef = e end
        local inv = isMobInvuln(e, team, now)
        if not inv then anyAttackable = true end
        local d = sep2(ctx.me, e)
        if e.distance then d = e.distance * e.distance end
        if ctx.leader then d = d + 0.22 * sep2(ctx.leader, e) end
        if isMobFocused(e, team, pb, now) and not inv then d = d - 3e9 end
        if e.isBoss and not inv then d = d - 1e9 end
        if inv then d = d + 4e9 end
        if e.handle and now < (m.stuckTargets[e.handle] or 0) then d = d + 2e9 end
        if not bestScore or d < bestScore then best, bestScore = e, d end
    end
    for _, e in ipairs(ctx.enemies or {}) do consider(e) end
    if not best and ctx.target and (not ctx.target.hp or ctx.target.hp > 0) then consider(ctx.target) end
    return best, anyAttackable, bossRef
end

local function chase(me, e, m, now, leader)
    local a = m.approach
    if not a or a.handle ~= e.handle or sep2(me, a) > 16 then
        m.approach = { x = me.x, y = me.y, handle = e.handle, start = now }
    elseif leader and now - a.start >= 1100 then
        if e.handle then m.stuckTargets[e.handle] = now + 3500 end
        m.approach, m.escape = nil, now + 850
        return follow(true)
    end
    return { target = e, action = "none", dest = "target", move = "run" }
end

local function tryCastAwakeningStage(self, ctx, m, c, team, now, stage, targetEnemy, isBufferSun)
    local aw = ctx.me.awakenings
    local id = (isBufferSun and c.suns and byStage(c.suns, stage)) or (aw and aw[stage])
    if not id or not isReady(self, m, id, now) then return nil end
    -- Check 3A shared cooldown link (prevents 760ms freeze loop when linked 1A/2A is on cooldown!)
    local linkStage = byStage(c.linked, stage)
    if linkStage and aw and aw[linkStage] and not self:Ready(aw[linkStage]) then
        return nil
    end
    local key = stage == 1 and "awaken1" or "awaken2"
    if isBufferSun then
        -- Reserve team Sun immediately for 2.2s so a second buffer in the same tick never overlaps before cooldown confirms.
        if team.sunActiveUntil < now + 2200 then team.sunActiveUntil = now + 2200 end
        -- 1A sun casts reliably in-place; 3A needs a target (boss/enemy, or ctx.leader fallback in empty room!)
        if stage == 1 then
            return cast(m, now, id, nil, "awaken1", true, 0)
        end
        if targetEnemy then
            return cast(m, now, id, targetEnemy, "awaken2", true, 0)
        end
        if ctx.leader then
            if not m.sunTryStart then m.sunTryStart = now end
            if now - m.sunTryStart < 3500 then
                local d2 = sep2(ctx.me, ctx.leader)
                return { target = ctx.leader, action = { skill = id, key = "awaken2" }, dest = d2 > 640000 and "target" or "stay", move = "walk" }
            end
            m.sunTryStart = nil
        end
        return cast(m, now, id, nil, "awaken1", true, 0)
    end
    -- DPS awakening: ensure reasonable distance to boss/target
    if not targetEnemy then return nil end
    local _, x, y = sep2(ctx.me, targetEnemy)
    if not targetEnemy.x or not ctx.me.x then x = targetEnemy.distance or 0; y = 0 end
    local awRangeX = (c.archetype == "ranged" or c.archetype == "creator" or c.archetype == "summoner") and 520 or 360
    local awRangeY = (c.archetype == "ranged" or c.archetype == "creator") and 200 or 160
    if x > awRangeX or y > awRangeY then
        return chase(ctx.me, targetEnemy, m, now, ctx.leader)
    end
    return cast(m, now, id, targetEnemy, key, false, x)
end

function T:Think(ctx)
    local me, m, c, now = ctx.me, ctx.memory, ctx.config or {}, ctx.time or 0
    if not me or c.mode == "native" then return nil end
    if not m.fails or (m.lastTime and now < m.lastTime) then T:Start(ctx) end
    m.lastTime = now

    local room = roomKeyOf(ctx.room)
    local team = ensureTeam(ctx, room, now)
    local pb = ctx.dungeon and PB[ctx.dungeon] or nil

    if room ~= m.room then
        m.room, m.entered, m.escape, m.stuckTargets = room, now, 0, {}
        m.pending, m.approach, m.sunTryStart = nil, nil, nil
        m.auraCastRoom = {}
        m.creatorBurstTicks = 0
        m.prevHp = me.hp
        m.dmgWindowStart, m.dmgAccum = now, 0
        for id in pairs(m.backoff) do
            if not m.buffs[id] and (m.fails[id] or 0) < 2 then m.backoff[id] = nil end
        end
    end

    -- Report self HP/position into shared ctx.team so buffers can heal ALL companions, not just leader!
    if ctx.slot then
        team.members[ctx.slot] = { hp = me.hp, maxHp = me.maxHp, x = me.x, y = me.y, role = c.role, time = now }
    end

    consumeAutoMessages(ctx, team, now)
    observe(self, m, team, now)
    updateEnemyIntelligence(self, ctx, team, pb, now)

    local leader = ctx.leader
    local myHpPct = hpPct(me)
    local leaderHpPct = hpPct(leader)
    local retreatPct = (pb and pb.rh) or c.retreatHp or 30

    -- Sudden damage & hazard tracking (triggers native backstep i-frame or retreat to leader!)
    local suddenHitPct = 0
    if me.hp and me.maxHp and me.maxHp > 0 then
        if m.prevHp and me.hp < m.prevHp then
            local lost = m.prevHp - me.hp
            m.lastHitTime = now
            suddenHitPct = (lost * 100) / me.maxHp
            if now - m.dmgWindowStart > 1500 then
                m.dmgWindowStart = now
                m.dmgAccum = lost
            else
                m.dmgAccum = m.dmgAccum + lost
            end
        end
        m.prevHp = me.hp
    end

    -- 1. If a skill action is still awaiting cooldown confirmation, wait cleanly (never spam every tick)
    if m.pending then return { action = "none", dest = "stay" } end

    -- 2. Emergency backstep i-frame when taking sudden heavy melee hit (>= 10% maxHP in 1 tick)
    if suddenHitPct >= 10 and myHpPct < 80 and now >= (m.backstepCd or 0) then
        m.backstepCd = now + 2200
        return { action = "backstep", dest = "leader", move = "run" }
    end

    -- 3. Emergency survival retreat (bounded window + cooldown so unhealed DPS never permanently AFKs at low HP!)
    local heavySustained = (me.maxHp and me.maxHp > 0 and (m.dmgAccum * 100 / me.maxHp) >= 22)
    local recentHit = (now - (m.lastHitTime or -99999)) <= 2600
    if leader and (now < team.retreatUntil or heavySustained or (myHpPct < retreatPct and recentHit and (now < (m.retreatActiveUntil or 0) or now >= (m.retreatCd or 0)))) then
        if heavySustained then m.dmgAccum = 0; m.escape = now + 1000 end
        if myHpPct < retreatPct and now >= (m.retreatCd or 0) then
            m.retreatActiveUntil = now + 1600
            m.retreatCd = now + 5200
        end
        if c.role == "buffer" then
            -- Buffer tries instant shield/heal while retreating!
            for _, id in ipairs(c.shields or {}) do
                if isReady(self, m, id, now) then return cast(m, now, id) end
            end
            for _, id in ipairs(c.heals or {}) do
                if isReady(self, m, id, now) then return cast(m, now, id) end
            end
        end
        m.approach = nil
        return follow(true, 400)
    end

    -- 4. Leash to leader when far away or recovering from wall-stuck escape
    local leash = c.leash or 680
    if leader and (now < m.escape or sep2(me, leader) > leash * leash) then
        m.approach = nil
        return follow(true)
    end

    -- 5. Party-wide Critical Rescue & Core buffs (Critical Rescue <=45% -> Main Blessing -> Urgent Rescue <=55% -> Sub-buffs -> Routine Heal/Shield)
    local lowestAllyPct = myHpPct < leaderHpPct and myHpPct or leaderHpPct
    for _, mem in pairs(team.members) do
        if mem and (now - (mem.time or 0)) < 2500 then
            local p = hpPct(mem)
            if p < lowestAllyPct then lowestAllyPct = p end
        end
    end
    if lowestAllyPct <= 45 or now < team.allyDeadUntil then
        for _, id in ipairs(c.revives or {}) do
            if isReady(self, m, id, now) and self:SkillOn(id) ~= true then
                return cast(m, now, id)
            end
        end
        for _, id in ipairs(c.heals or {}) do
            if isReady(self, m, id, now) then return cast(m, now, id) end
        end
        for _, id in ipairs(c.shields or {}) do
            if isReady(self, m, id, now) then return cast(m, now, id) end
        end
    end

    for _, id in ipairs(c.buffs or {}) do
        if isReady(self, m, id, now) then
            local on = self:SkillOn(id)
            if on == false or (on == nil and m.auras[id] and not m.auraCastRoom[id]) then
                return cast(m, now, id)
            end
        end
    end

    local highDanger = retreatPct >= 40
    local healThresh = highDanger and 84 or 74
    local shieldThresh = highDanger and 90 or 80

    -- 5b. Pre-emptive Revive / Urgent Rescue (<=55% HP or server ally-low alert) takes priority over secondary sub-buffs!
    if c.role == "buffer" and (c.job == 4 or c.job == 5) and (now - m.entered) < 4000 then
        for _, id in ipairs(c.revives or {}) do
            if isReady(self, m, id, now) and self:SkillOn(id) ~= true then
                return cast(m, now, id)
            end
        end
    end
    if lowestAllyPct <= 55 or now < team.allyLowUntil then
        for _, id in ipairs(c.heals or {}) do
            if isReady(self, m, id, now) then return cast(m, now, id) end
        end
        for _, id in ipairs(c.shields or {}) do
            if isReady(self, m, id, now) then return cast(m, now, id) end
        end
    end

    -- 5c. Authoritative secondary sub-buffs (defer during active groggy Sun order so buffers pop Sun immediately!)
    if not (c.role == "buffer" and now < team.sunOrderUntil and now >= team.sunActiveUntil) then
        for _, id in ipairs(c.subBuffs or {}) do
            if isReady(self, m, id, now) then
                local on = self:SkillOn(id)
                if on == false or (on == nil and not m.auraCastRoom[id]) then
                    return cast(m, now, id)
                end
            end
        end
    end

    -- 6. Routine Heal / Shield protection
    if lowestAllyPct < shieldThresh or suddenHitPct >= 8 then
        for _, id in ipairs(c.shields or {}) do
            if isReady(self, m, id, now) then return cast(m, now, id) end
        end
    end
    if lowestAllyPct < healThresh then
        for _, id in ipairs(c.heals or {}) do
            if isReady(self, m, id, now) then return cast(m, now, id) end
        end
    end

    -- 7. Server-signaled mechanic hold (e.g. phase invulnerability / mechanic stop)
    if now < team.holdUntil then
        m.approach = nil
        return leader and follow(sep2(me, leader) > 220 * 220) or { action = "none", dest = "stay" }
    end

    -- 8. Target selection (focus > attackable boss > nearest attackable > invuln fallback)
    local e, anyAttackable, bossRef = pickTarget(ctx, m, team, pb, now)
    if not e then
        m.approach = nil
        if not leader then return { action = "none", dest = "stay" } end
        local dist = c.followDist or 185
        return follow(sep2(me, leader) > dist * dist)
    end

    -- If EVERY enemy in the room is currently invulnerable / HP-locked:
    -- hold all big skills & awakenings, hug leader to dodge mechanics, and send a single light basic-attack probe every 2.4s!
    if not anyAttackable then
        if (ctx.slot or 1) == 1 and now >= team.probeNext then
            team.probeNext = now + 2400
            local _, px, py = sep2(me, e)
            if px <= 160 and py <= 70 then
                return { target = e, action = "attack", dest = "target", move = "walk" }
            end
        end
        return leader and follow(sep2(me, leader) > 200 * 200) or { action = "none", dest = "stay" }
    end

    local _, x, y = sep2(me, e)
    if not e.x or not me.x then x = e.distance or 0; y = 0 end
    local roomSettled = (now - m.entered) >= 1500
    local isBossRoom = (bossRef ~= nil) or (e.isBoss and true or false)
    local bossHpPct = bossRef and hpPct(bossRef) or (e.isBoss and hpPct(e) or 100)
    local inBurstWindow = (now < team.burstUntil) or (now < team.sunOrderUntil)
    local waitGroggy = (pb and pb.wg == 1) and (c.mode ~= "aggressive")
    local burstOnSight = (pb and pb.bs == 1) or (c.mode == "aggressive")

    -- 9. Awakening & Buffer Sun Orchestration
    if isBossRoom or not c.saveAwakenForBoss then
        if c.role == "buffer" then
            -- Buffer Sun policy: cast ONLY true Sun (3A -> 1A, never 2A attack ahead of Sun!),
            -- avoid overlapping another buffer's active Sun, save Sun if Boss < 15% HP unless ordered.
            local wantSun = now >= team.sunActiveUntil and (
                (now < team.sunOrderUntil)
                or (isBossRoom and bossHpPct >= 15
                    and (inBurstWindow or burstOnSight or (not waitGroggy and roomSettled))))
            if wantSun then
                local sunTarget = bossRef or e
                local d3 = tryCastAwakeningStage(self, ctx, m, c, team, now, 3, sunTarget, true)
                if d3 then return d3 end
                local d1 = tryCastAwakeningStage(self, ctx, m, c, team, now, 1, sunTarget, true)
                if d1 then return d1 end
            end
        else
            -- DPS Awakening policy: unleash 3A -> 2A -> 1A when Boss is in burst/groggy window or normal non-hold boss
            local wantAwaken = (not isMobInvuln(e, team, now))
                and (inBurstWindow
                    or (burstOnSight and (now - m.entered) >= 600)
                    or (not waitGroggy and roomSettled and (isBossRoom or not c.saveAwakenForBoss)))
            if wantAwaken and (not isBossRoom or bossHpPct >= 8) then
                local awTarget = (bossRef and not isMobInvuln(bossRef, team, now)) and bossRef or e
                for stage = 3, 1, -1 do
                    local dAw = tryCastAwakeningStage(self, ctx, m, c, team, now, stage, awTarget, false)
                    if dAw then return dAw end
                end
            end
        end
    end

    -- 10. Creator specialized execution: after activating a series skill, fire combo_creator clicks for 3 ticks!
    if c.archetype == "creator" and m.creatorBurstTicks > 0 then
        m.creatorBurstTicks = m.creatorBurstTicks - 1
        return { target = e, action = "combo_creator", dest = "stay", move = "walk" }
    end

    -- 11. Combat skill rotation (strictly bound quickbar keys 0..11 + PVF calibrated range + online Bandit scoring)
    local baseRange = c.skillRange or 280
    local yLimit = c.yAlign or 72
    if x <= baseRange and y <= yLimit then
        local bound = {}
        for _, s in ipairs(me.skills or {}) do
            if s.id and s.key and (not s.slot or s.slot < 12) and not m.buffs[s.id] and not m.heals[s.id] and not m.shields[s.id] and not m.revives[s.id] then
                bound[s.id] = true
            end
        end

        -- Pick highest-priority ready skill whose effective learned range covers current distance
        local chosenId, chosenWeight = nil, -1
        local list = c.skills or {}
        local n = #list
        for idx = 1, n do
            local id = list[idx]
            if bound[id] and isReady(self, m, id, now) then
                local effR = m.skillEffRange[id] or baseRange
                if x <= effR then
                    local tierWeight = (n - idx + 1) * 10
                    local bandit = m.skillScore[id] or 1.0
                    local w = tierWeight * (0.45 + 0.55 * bandit)
                    if w > chosenWeight then
                        chosenId, chosenWeight = id, w
                    end
                end
            end
        end
        if chosenId then
            if c.archetype == "creator" then m.creatorBurstTicks = 3 end
            return cast(m, now, chosenId, e, nil, false, x)
        end

        -- Fallback: any remaining bound non-awakening quickbar skill ready within its effective learned range
        for _, s in ipairs(me.skills or {}) do
            if bound[s.id] and not s.awakening and isReady(self, m, s.id, now) then
                local effR = m.skillEffRange[s.id] or baseRange
                if x <= effR then
                    if c.archetype == "creator" then m.creatorBurstTicks = 2 end
                    return cast(m, now, s.id, e, nil, false, x)
                end
            end
        end

        -- Archetype-aware basic attack / combo filler while skills are on cooldown
        if c.archetype == "creator" then
            return { target = e, action = "combo_creator", dest = "stay", move = "walk" }
        end
        if c.archetype == "darkknight" and x <= (c.meleeRange or 145) + 40 and y <= 70 then
            m.approach = nil
            return { target = e, action = "combo", dest = "target", move = "walk" }
        end
        if x <= (c.meleeRange or 130) and y <= 60 then
            m.approach = nil
            return { target = e, action = "attack", dest = "target", move = "walk" }
        end
    end

    return chase(me, e, m, now, leader)
end

return T
