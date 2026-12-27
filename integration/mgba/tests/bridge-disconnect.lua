-- Run from the repository root with Lua 5.3 or later.
local frame, handlers, opened, closed = 0, {}, 0, 0
local nextReceive, sent = nil, {}
SOULLINK_PORT = 5091
SOULLINK_ITEM_SESSION = "ABCD"
SOULLINK_GAMES = {function()
    return {
        localActions = true,
        observe = function() end,
        currentCartridge = function() return true end,
        dirty = function() return false end,
        snapshot = function() return "snapshot\n" end,
        acknowledged = function() end,
        overworld = {step = function(_, capture) if capture then return "null" end end, reset = function() end},
    }
end}
emu = {currentFrame = function() return frame end}
console = {log = function() end}
callbacks = {
    add = function(_, name, callback) handlers[name] = callback; return name end,
    remove = function(_, name) handlers[name] = nil end,
}
socket = {
    ERRORS = {AGAIN = "again"},
    tcp = function()
        return {
            connect = function(_, host, port)
                assert(host == "127.0.0.1" and port == 5091)
                opened = opened + 1
                return true
            end,
            add = function() end,
            close = function() closed = closed + 1 end,
            hasdata = function() return nextReceive ~= nil end,
            receive = function()
                local err = nextReceive
                nextReceive = nil
                return nil, err
            end,
            send = function(_, data) sent[#sent + 1] = data; return #data end,
        }
    end,
}

dofile("integration/mgba/soullink.lua")
local function advance(count)
    for _ = 1, count do frame = frame + 1; handlers.frame() end
end

advance(32)
assert(opened == 1 and closed == 0)
assert(sent[#sent]:find('"emulatorFrame":32', 1, true), "Raw frame progress should not depend on a valid inventory.")
nextReceive = "again"
advance(1)
assert(closed == 0, "A temporary read miss must retain the bridge.")
nextReceive = "disconnected"
advance(1)
assert(closed == 1, "A clean remote close must release the bridge immediately.")
advance(26)
assert(opened == 2, "The running emulator should reconnect without a restart.")
print("Ruby bridge disconnect recovery passed.")
