-- API 5 behavior and tactics adapters. Only data crosses
-- this boundary; game actions are proposals, never applied inside a callback.
local source, tactics = ...
local clock, hook = os.clock, debug.sethook
local function bounded(f, ...)
    local deadline, remaining = clock() + (tactics and 0.016 or 0.050), tactics and 40000 or 50000
    hook(function()
        remaining = remaining - 500
        if remaining <= 0 or clock() > deadline then error("callback budget exceeded") end
    end, "", 500)
    local ok, first, second = pcall(f, ...)
    hook()
    if not ok then error(type(first) == "string" and first or "callback failed") end
    assert(clock() <= deadline, "callback timeout")
    return first, second
end

local function readonly(value)
    if type(value) ~= "table" then return value end
    local data = {}
    for k,v in pairs(value) do data[k] = readonly(v) end
    return setmetatable({}, {
        __index=data, __len=function() return #data end,
        __pairs=function() return function(_, k) return next(data,k) end end,
        __newindex=function() error("read-only data") end
    })
end

local function subset(lib, names)
    local out = {}
    for key in names:gmatch("%S+") do out[key] = lib[key] end
    return out
end

local util = {}
function util.trim(s)
    local normalized = string.gsub(s,"　"," ")
    return string.match(normalized, "^%s*(.-)%s*$")
end
function util.words(s)
    local list = {}
    for w in string.gmatch(string.gsub(s,"　"," "), "%S+") do list[#list+1] = w end
    return list
end
function util.startsWith(s,p) return s:sub(1,#p) == p end
function util.endsWith(s,p) return p == "" or s:sub(-#p) == p end
function util.contains(s,p) return s:find(p,1,true) ~= nil end
function util.clamp(n,lo,hi) return math.max(lo,math.min(n,hi)) end
function util.distance(x,y,a,b) return math.sqrt((x-a)^2 + (y-b)^2) end
function util.formatTime(n) return ("%d分%d秒"):format(n//60,math.floor(n)%60) end
util.join = table.concat

local env = subset(_G,"assert error ipairs next pairs select tonumber tostring type")
env.math = subset(math,"abs ceil floor fmod huge max min modf pi sqrt tointeger type")
env.table = subset(table,"concat insert move pack remove sort unpack")
env.utf8 = subset(utf8,"char charpattern codepoint codes len offset")
if not tactics then env.util = util end
local strings = subset(string,"byte char format len lower rep reverse sub upper")
strings.find = function(s,p,start) return string.find(s,p,start or 1,true) end
env.string = strings
-- Method calls on string literals must see the same restricted functions.
getmetatable("").__index = readonly(strings)

local robot = bounded(assert(load(source, tactics and "@tactics" or "@behavior", "t", env)))
assert(type(robot) == "table", "expected a behavior table")
if tactics then
    assert(robot.tacticsApi == 2 and type(robot.Think) == "function", "expected tacticsApi 2")
    local started, memory, ready, active, notes = false, {}
    local brain = {}
    function brain:Ready(id) return ready[id] == true end
    function brain:SkillOn(id) return active[id] end
    function brain:Note(text) if #notes < 8 then notes[#notes+1] = text end end
    setmetatable(robot, {__index=brain})
    local function think(frame, available, buffs)
        ready, active, notes = available, buffs, {}
        frame.memory, frame.config = memory, readonly(frame.config)
        if not started then
            if robot.Start then robot:Start(frame) end
            started = true
        end
        local decision = robot:Think(frame)
        return decision, notes
    end
    return function(...) return bounded(think, ...) end, math.max(100, math.min(2000, robot.thinkInterval or 100))
end
local ctx, actions
local function emit(kind, args)
    assert(#actions < 8, "action limit")
    args = args or {}
    args.kind = kind
    actions[#actions+1] = args
end
local api = {}
function api:GetHome() return ctx.home end
function api:GetVisit() return ctx.visit end
function api:GetParty() return ctx.party or {} end
function api:GetDungeon() return ctx.dungeon end
function api:InDungeon() return ctx.inDungeon == true end
function api:GetOnlinePlayers() return ctx.online end
function api:GetPlayer(actor)
    for _,p in ipairs(ctx.online) do if p.actor == actor then return p end end
end
function api:Load(k) return ctx.store[k] end
function api:Save(k,v) emit("save",{key=k,value=v}) end
function api:SetTimer(name,seconds,repeating)
    emit("timer",{name=name,seconds=seconds,repeating=repeating == true})
end
function api:CancelTimer(name) emit("cancel-timer",{name=name}) end
function api:Chat(text) emit("chat",{text=text}) end
function api:Say(fmt,...) self:Chat(string.format(fmt,...)) end
function api:PartyChat(text) emit("party-chat",{text=text}) end
function api:Log(text) emit("log",{text=text}) end
function api:SendTactics(text) emit("tactics-message",{text=text}) end
function api:Follow(target) emit("follow",{target=target}) end
function api:Idle() emit("idle") end
function api:ReturnHome() emit("return-home") end
function api:StopVisit() emit("stop-visit") end
local function trip(target,o)
    return {target=target,distance=o.distance or 60,closeStall=o.closeStall == true,
        closeShop=o.closeShop == true,changeChannel=o.changeChannel == true}
end
function api:Visit(target,opts)
    local o = opts or {}
    local args = trip(target,o)
    args.timeout,args.stay = o.timeout or 120,o.stay or 0
    emit("visit",args)
end
function api:Escort(target,opts)
    local o = opts or {}
    local args = trip(target,o)
    args.maxSeconds,args.waitDungeon = o.maxSeconds or 1800,o.waitDungeon or 300
    emit("escort",args)
end
function api:SetSkillPage(page) emit("combat-page",{page=page}) end
function api:SetSkillPolicy(opts) emit("combat-policy",{deny=opts.deny or {}}) end
setmetatable(robot,{__index=api})

local function dispatch(name, snapshot)
    ctx, actions = snapshot, {}
    ctx.profile,ctx.config = readonly(ctx.profile),readonly(ctx.config)
    local f = robot[name]
    if not f and name == "OnPlayerChat" then f = robot.OnPlayerEvent end
    local result
    if f then result = f(robot, ctx) end
    return result, actions
end
return function(name, snapshot) return bounded(dispatch, name, snapshot) end
