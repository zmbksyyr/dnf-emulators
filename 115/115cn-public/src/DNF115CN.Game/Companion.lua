-- DNF115CN AI v5: Full 71-subclass + zero-command autonomous dungeon learning brain (Lua 5.4.9 tacticsApi=2).
-- Strict DLL sandbox compliance: pure Lua 5.4, no regex/os/io/protected-call/metatable, O(N) < 2ms/tick.
local T = { tacticsApi = 2, thinkInterval = 60 }
local SKIP_SKILLS = { [169]=true, [175]=true, [190]=true, [452]=true, [504]=true, [505]=true }
local PB = type(PLAYBOOK) == "table" and PLAYBOOK or {}

local function abs(n) if n < 0 then return -n end return n end
local function min(a, b) if a < b then return a end return b end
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

-- The module starts ctx.time at zero separately for every robot, but all robots
-- share ctx.team. Put them on one clock before storing any deadline in it.
local function teamClock(ctx, m)
    local team, raw = ctx.team, ctx.time or 0
    if type(team) ~= "table" then return raw end
    if not m.clockOffset then m.clockOffset = (team.clock or raw) - raw end
    local now = raw + m.clockOffset
    if not team.clock or now > team.clock then team.clock = now end
    return now
end

local function ensureTeam(ctx, room, now)
    local team = ctx.team
    if type(team) ~= "table" then
        team = ctx.memory._team
        if type(team) ~= "table" then team = {}; ctx.memory._team = team end
    end
    if team.room ~= room or team.dungeon ~= ctx.dungeon or (team.lastTime and now + 5000 < team.lastTime) then
        team.room = room
        if not team.duds or team.dungeon ~= ctx.dungeon then team.duds, team.hurt, team.swings = {}, {}, {} end
        team.dungeon = ctx.dungeon
        team.claims = {}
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
    m.busyUntil = 0
    m.reported = false
    m.prevHp = nil
    m.dmgWindowStart, m.dmgAccum = 0, 0
    m.escape = 0
    m.creatorBurstTicks = 0
    m.auraCastRoom = {}
    m.skillScore = {}
    m.skillReach = {}
    m.clockOffset, m.track, m.following, m.alignSince, m.shot = nil, nil, false, nil, nil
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

-- e.handle is only this Think's index in a distance-sorted list: it names another
-- monster as soon as anybody moves. Recognise monsters by template, max HP, HP
-- (which practically never rises) and the distance they can have walked.
local function identify(team, enemies, now)
    local tracks = team.mobTrack
    for key, t in pairs(tracks) do
        if now - t.seen > 4000 then tracks[key] = nil end
    end
    local taken = {}
    for _, e in ipairs(enemies) do
        e.track = nil
        if e.hp and e.hp > 0 then
            local best, bestScore
            for key, t in pairs(tracks) do
                if not taken[key] and t.id == (e.id or 0) and t.maxHp == (e.maxHp or 0) and t.isBoss == (e.isBoss and true or false) then
                    local healed = e.hp - t.lastHp
                    local _, dx, dy = sep2(e, t)
                    local d = dx + dy
                    if healed <= t.maxHp * 0.02 and d <= 110 + 0.7 * (now - t.seen) then
                        local score = d + (t.maxHp > 0 and abs(healed) * 160 / t.maxHp or 0)
                        if not bestScore or score < bestScore then best, bestScore = key, score end
                    end
                end
            end
            if not best then
                team.nextTrack = (team.nextTrack or 0) + 1
                best = team.nextTrack
                tracks[best] = {
                    id = e.id or 0, maxHp = e.maxHp or 0, isBoss = e.isBoss and true or false,
                    lastHp = e.hp, lastDrop = now, hitsSinceDrop = 0, wasInvul = false, invulUntil = 0,
                    sampleTime = now, sampleHp = e.hp, dpsBase = 0,
                }
            end
            taken[best] = true
            local t = tracks[best]
            t.x, t.y, t.seen = e.x or 0, e.y or 0, now
            e.track = best
        end
    end
end

local function enemyKey(e) return e and e.track or nil end

-- Some objects are listed as enemies but never lose HP. Count aimed attacks per template,
-- not per track, so one without HP or one that keeps being replaced is caught as well.
-- Once enough attacks did nothing, leave it alone for the rest of the dungeon. The first
-- HP it loses to anybody takes that back.
local function noteSwing(team, e, now)
    if not e or e.isBoss or not e.id or team.hurt[e.id] then return end
    local w = team.swings[e.id]
    if not w then w = { n = 0, first = now }; team.swings[e.id] = w end
    w.n = w.n + 1
    if w.n >= 5 and now - w.first >= 2500 then team.duds[e.id] = true end
end

-- Track enemies for dynamic invulnerability, HP-lock, and Boss groggy DPS acceleration (shared via ctx.team)
local function updateEnemyIntelligence(self, ctx, team, pb, now)
    local enemies = ctx.enemies or {}
    local hpLock = pb and pb.hl or 0
    local rk = team.room or 0
    identify(team, enemies, now)
    for _, e in ipairs(enemies) do
        if e and e.id and e.hp and e.hp > 0 then
            local key = enemyKey(e)
            local tr = team.mobTrack[key]
            if tr then
                if e.hp < tr.lastHp then
                    team.hurt[tr.id], team.duds[tr.id] = true, nil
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
                    local stalledByHits = (tr.hitsSinceDrop >= 4 and (now - tr.lastDrop) >= 3500)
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

-- Did the previous confirmed attack hurt what it was aimed at? Shorten the reach of a
-- skill that keeps missing. Whether a key press registered says nothing about reach.
local function judgeShot(m, team, now)
    local shot = m.shot
    if not shot then return end
    local tr = team.mobTrack[shot.track]
    local score = m.skillScore[shot.id] or 1.0
    if not tr or tr.lastHp < shot.hp then
        m.skillScore[shot.id] = score * 0.7 + 0.3
        if m.skillReach[shot.id] then m.skillReach[shot.id] = min(1, m.skillReach[shot.id] + 0.1) end
        m.shot = nil
    elseif now >= shot.due then
        if tr.seen >= shot.due - 1500 then
            m.skillScore[shot.id] = score * 0.75
            m.skillReach[shot.id] = math.max(0.55, (m.skillReach[shot.id] or 1) * 0.8)
        end
        m.shot = nil
    end
end

local function clearPending(m)
    m.pending, m.pendingTrack, m.pendingKey, m.pendingReach, m.pendingEnemy = nil, nil, nil, nil, nil
    m.pendingIsSun = false
end

-- Ready -> cooldown is the 115 API's observable acknowledgement.
local function observe(self, m, team, now)
    judgeShot(m, team, now)
    local skillId = m.pending
    if not skillId then return end
    if not self:Ready(skillId) or (m.buffs[skillId] and self:SkillOn(skillId)) then
        m.fails[skillId] = 0
        m.backoff[skillId] = now + (m.buffs[skillId] and 2400 or 90)
        if m.auras[skillId] or m.buffs[skillId] then m.auraCastRoom[skillId] = true end
        m.busyUntil = now + min(m.holdMap[skillId] or 0, 1800)
        local tr = m.pendingTrack and team.mobTrack[m.pendingTrack]
        if tr then
            tr.hitsSinceDrop = tr.hitsSinceDrop + 1
            noteSwing(team, m.pendingEnemy, now)
            m.shot = { id = skillId, track = m.pendingTrack, hp = tr.lastHp, due = m.busyUntil + 1800 }
        end
        if m.pendingIsSun then
            team.sunActiveUntil = now + 22000
            m.sunTryStart = nil
        end
        if not m.reported then
            self:Note("v5 技能生效 id=" .. tostring(skillId))
            m.reported = true
        end
        clearPending(m)
    elseif now - m.sent >= m.pendingWindow then
        -- Often just the tail of a long animation, so retry attacks soon. A toggle or
        -- buff that never confirms is worth much longer pauses.
        local f = (m.fails[skillId] or 0) + 1
        m.fails[skillId] = f
        local buff = m.buffs[skillId] or m.pendingIsSun
        m.backoff[skillId] = now + (f == 1 and 1500 or f == 2 and (buff and 6000 or 3000) or (buff and 30000 or 8000))
        if f == 3 then self:Note("v5 技能退避 id=" .. tostring(skillId)) end
        clearPending(m)
    end
end

local function cast(m, now, id, target, key, isSun, reach)
    m.pending = id
    m.sent, m.pressed = now, now
    m.approach, m.alignSince = nil, nil
    m.pendingIsSun = isSun and true or false
    m.pendingKey = key
    m.pendingTrack, m.pendingEnemy = enemyKey(target), target
    m.pendingReach = reach
    m.pendingWindow = (m.buffs[id] or isSun) and 1100 or 1800
    return { target = target, action = { skill = id, key = key }, dest = target and "target" or "stay", move = "walk" }
end

-- An action is a single key press, and one that lands inside the previous animation
-- is lost. Press again until the cooldown shows up; drop it when the target is gone.
local function repress(ctx, m, now)
    local target
    if m.pendingTrack then
        for _, e in ipairs(ctx.enemies or {}) do
            if e.track == m.pendingTrack then target = e end
        end
        if not target then clearPending(m) return nil end
        local r = m.pendingReach
        if r and target.x and ctx.me.x then
            local _, x, y = sep2(ctx.me, target)
            if x > r[1] * 1.25 + 30 or y > r[2] * 1.25 + 15 then clearPending(m) return nil end
        end
    end
    local dec = { target = target, action = "none", dest = target and "target" or "stay", move = "walk" }
    -- A second press can switch a toggle back off, so give those time to register.
    if now - m.pressed >= ((m.buffs[m.pending] or m.pendingIsSun) and 450 or 100) then
        m.pressed = now
        dec.action = { skill = m.pending, key = m.pendingKey }
    end
    return dec
end

local function follow(run, hold)
    local dec = { action = "none", dest = "leader", move = run and "run" or "walk" }
    if hold and hold > 0 then dec.hold = hold end
    return dec
end

-- Walk up to the leader, then stop at a personal distance instead of piling onto the
-- leader's feet. Two thresholds, so a small step does not start everybody moving.
local function gather(ctx, m, c)
    local leader = ctx.leader
    if not leader then return { action = "none", dest = "stay" } end
    local far = (c.followDist or 185) + 45 * ((ctx.slot or 1) - 1)
    local d2 = sep2(ctx.me, leader)
    if d2 > far * far then m.following = true
    elseif d2 < far * far * 0.64 then m.following = false end
    if not m.following then return { action = "none", dest = "stay" } end
    return follow(d2 > far * far * 1.7)
end

local function isMobIgnored(e, team, pb, now)
    if not e or not e.id then return false end
    if pb and pb.ig and pb.ig[e.id] and not e.isBoss then return true end
    if team.duds[e.id] and not e.isBoss then return true end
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

-- Scores are roughly pixels to walk, plus preferences expressed in pixels.
local function pickTarget(ctx, m, team, pb, now, reachable)
    local best, bestScore
    local anyAttackable = false
    local bossRef = nil
    local function consider(e)
        if not e or (e.hp and e.hp <= 0) then return end
        if isMobIgnored(e, team, pb, now) then return end
        if e.isBoss then bossRef = e end
        local inv = isMobInvuln(e, team, now)
        if ctx.leader and e.x and sep2(ctx.leader, e) > reachable * reachable then return end
        if not inv then anyAttackable = true end
        local _, x, y = sep2(ctx.me, e)
        local d = x + 1.6 * y -- depth is walked much slower
        if not e.x or not ctx.me.x then d = e.distance or 0 end
        if ctx.leader and e.x then
            local _, lx, ly = sep2(ctx.leader, e)
            d = d + 0.15 * (lx + ly)
        end
        if isMobFocused(e, team, pb, now) and not inv then d = d - 1e5 end
        if e.isBoss and not inv then d = d - 700 end
        if inv then d = d + 4e5 end
        if e.track then
            if now < (m.stuckTargets[e.track] or 0) then d = d + 2e5 end
            if e.track == m.track then d = d - 140 end -- finish what we started
            if not e.isBoss then
                d = d - 90 * (1 - hpPct(e) / 100)
                -- Spread over a pack; everybody still joins on the last one.
                for slot, claim in pairs(team.claims) do
                    if slot ~= ctx.slot and claim.track == e.track and now - claim.time < 900 then d = d + 260 end
                end
            end
        end
        if not bestScore or d < bestScore then best, bestScore = e, d end
    end
    for _, e in ipairs(ctx.enemies or {}) do consider(e) end
    if not best and ctx.target and (not ctx.target.hp or ctx.target.hp > 0) then consider(ctx.target) end
    m.track = best and best.track or nil
    if ctx.slot then team.claims[ctx.slot] = { track = m.track, time = now } end
    return best, anyAttackable, bossRef
end

local function chase(me, e, m, now, leader)
    local a = m.approach
    local key = enemyKey(e)
    if not a or a.key ~= key or sep2(me, a) > 16 then
        m.approach = { x = me.x, y = me.y, key = key, start = now }
    elseif now - a.start >= 1100 then
        m.approach = nil
        local _, x, y = sep2(me, e)
        if e.x and x <= 230 and y <= 60 then
            -- As close as native walking gets us. Swing rather than run away.
            m.contactUntil = now + 1500
            return { target = e, action = "attack", dest = "target", move = "walk" }
        end
        if key then m.stuckTargets[key] = now + 3500 end
        if leader then
            m.escape = now + 850
            return follow(true)
        end
    end
    local _, x = sep2(me, e)
    return { target = e, action = "none", dest = "target", move = x > 110 and "run" or "walk" }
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
            return cast(m, now, id, nil, "awaken1", true)
        end
        if targetEnemy then
            return cast(m, now, id, targetEnemy, "awaken2", true)
        end
        if ctx.leader then
            if not m.sunTryStart then m.sunTryStart = now end
            if now - m.sunTryStart < 3500 then
                local d2 = sep2(ctx.me, ctx.leader)
                return { target = ctx.leader, action = { skill = id, key = "awaken2" }, dest = d2 > 640000 and "target" or "stay", move = "walk" }
            end
            m.sunTryStart = nil
        end
        return cast(m, now, id, nil, "awaken1", true)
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
    return cast(m, now, id, targetEnemy, key, false, { awRangeX, awRangeY })
end

function T:Think(ctx)
    local me, m, c = ctx.me, ctx.memory, ctx.config or {}
    if not me or c.mode == "native" then return nil end
    local raw = ctx.time or 0
    if not m.fails or (m.lastTime and raw < m.lastTime) then T:Start(ctx) end
    m.lastTime = raw
    local now = teamClock(ctx, m)

    local room = roomKeyOf(ctx.room)
    local team = ensureTeam(ctx, room, now)
    local pb = ctx.dungeon and PB[ctx.dungeon] or nil
    -- Every dungeon the server has seen gets an entry. Only scripted raids want formation play.
    local raid = pb and pb.raid == 1

    if room ~= m.room then
        m.room, m.entered, m.escape, m.stuckTargets = room, now, 0, {}
        clearPending(m)
        m.approach, m.sunTryStart, m.shot, m.track, m.alignSince, m.contactUntil = nil, nil, nil, nil, nil, nil
        m.busyUntil, m.following = 0, false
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
    updateEnemyIntelligence(self, ctx, team, pb, now)
    observe(self, m, team, now)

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

    -- 1. Keep pressing the chosen skill until it registers, and let a channelled one play out.
    if m.pending then
        local again = repress(ctx, m, now)
        if again then return again end
    end
    if now < m.busyUntil then return { action = "none", dest = "stay" } end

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
    -- Raids with a playbook keep the tight formation. In an ordinary room the enemy list
    -- is bounded by the room itself, so clear it even while the leader stands still.
    local leash = c.leash or 680
    local reachable = raid and leash or math.max(leash, 2400)
    if leader and (now < m.escape or sep2(me, leader) > reachable * reachable) then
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
    local e, anyAttackable, bossRef = pickTarget(ctx, m, team, pb, now, reachable)
    if not e then
        m.approach = nil
        return gather(ctx, m, c)
    end
    m.following = false

    -- If EVERY enemy in the room is currently invulnerable / HP-locked:
    -- hold all big skills & awakenings, hug leader to dodge mechanics, and send a single light basic-attack probe every 2.4s!
    -- (Bosses and scripted raids only: ordinary monsters that seem to shrug off hits are still attacked.)
    if not anyAttackable and (raid or bossRef) then
        if (ctx.slot or 1) == 1 and now >= team.probeNext then
            team.probeNext = now + 2400
            local _, px, py = sep2(me, e)
            if px <= 160 and py <= 70 then
                return { target = e, action = "attack", dest = "target", move = "walk" }
            end
        end
        return gather(ctx, m, c)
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

    -- 11. Combat rotation: bound quickbar skills within their own PVF reach, basic attacks in between.
    local baseRange = c.skillRange or 280
    local yLimit = c.yAlign or 72
    local function reachOf(id)
        local r = c.reach and c.reach[id]
        local k = m.skillReach[id] or 1
        return (r and r[1] or baseRange) * k, r and r[2] or yLimit
    end
    local bound = {}
    for _, s in ipairs(me.skills or {}) do
        if s.id and s.key and not s.awakening and (not s.slot or s.slot < 12) and not m.buffs[s.id] and not m.heals[s.id] and not m.shields[s.id] and not m.revives[s.id] then
            bound[s.id] = true
        end
    end
    -- Leave long cooldowns for a pack or a boss when something shorter is up.
    local crowd = 0
    for _, o in ipairs(ctx.enemies or {}) do
        if o.x and e.x and o.hp and o.hp > 0 then
            local _, ox, oy = sep2(o, e)
            if ox <= 260 and oy <= 100 then crowd = crowd + 1 end
        end
    end
    local thrifty = c.saveAwakenForBoss and not isBossRoom and crowd < 3
    local chosenId, chosenWeight
    local closer = false -- a skill is ready, only the distance is missing
    local function weigh(id, w)
        if not bound[id] or not isReady(self, m, id, now) then return end
        local long = thrifty and c.cd and (c.cd[id] or 0) >= 30000
        local rx, ry = reachOf(id)
        if x > rx or y > ry then closer = closer or not long return end
        w = w * (0.45 + 0.55 * (m.skillScore[id] or 1.0))
        if long then w = w * 0.1 end
        if not chosenWeight or w > chosenWeight then chosenId, chosenWeight = id, w end
    end
    local list = c.skills or {}
    for idx = 1, #list do weigh(list[idx], (#list - idx + 2) * 10) end
    if not chosenId then
        for _, s in ipairs(me.skills or {}) do weigh(s.id, 1) end
    end
    if chosenId then
        if c.archetype == "creator" then m.creatorBurstTicks = 3 end
        return cast(m, now, chosenId, e, nil, false, { reachOf(chosenId) })
    end

    if c.archetype == "creator" and x <= baseRange and y <= yLimit then
        return { target = e, action = "combo_creator", dest = "stay", move = "walk" }
    end
    local basic = c.archetype == "darkknight" and "combo" or "attack"
    local bx = c.basicRange or ((c.meleeRange or 130) + (basic == "combo" and 40 or 0))
    local by = c.basicY or 34
    -- Shooters fire between skills, not instead of closing in to use them.
    if closer and c.basicRange and x > (c.meleeRange or 130) then bx = 0 end
    if x <= bx and y <= 60 then
        -- Line up in depth first, but never stand waiting for a perfect line.
        if y > by and now >= (m.contactUntil or 0) then
            m.alignSince = m.alignSince or now
            if now - m.alignSince < (c.basicRange and 1800 or 700) then -- a bullet flies on one line
                return { target = e, action = "none", dest = "target", move = "walk" }
            end
        else
            m.alignSince = nil
        end
        m.approach = nil
        if y <= by then noteSwing(team, e, now) end
        return { target = e, action = basic, dest = y > by and "target" or c.basicRange and "stay" or "target", move = "walk" }
    end
    m.alignSince = nil
    if now < (m.contactUntil or 0) and x <= 230 and y <= 60 then
        return { target = e, action = basic, dest = "target", move = "walk" }
    end
    return chase(me, e, m, now, leader)
end

return T
