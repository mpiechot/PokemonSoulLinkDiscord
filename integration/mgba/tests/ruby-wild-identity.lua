-- Run from the repository root with Lua 5.3 or later.
local memory, core = {}, {}

local function write(address, size, value)
    for offset = 0, size - 1 do memory[address + offset] = (value >> (offset * 8)) & 255 end
end

local function read(address, size)
    local value = 0
    for offset = 0, size - 1 do value = value | ((memory[address + offset] or 0) << (offset * 8)) end
    return value
end

function core:read8(address) return read(address, 1) end
function core:read16(address) return read(address, 2) end
function core:read32(address) return read(address, 4) end
function core:readRange(address, size)
    local bytes = {}
    for offset = 0, size - 1 do bytes[#bytes + 1] = string.char(memory[address + offset] or 0) end
    return table.concat(bytes)
end

local function raw(address, bytes)
    for index = 1, #bytes do memory[address + index - 1] = bytes:byte(index) end
end

local field, enemy, old = 0x03001BAD, 0x030045CC, 0x02024AD8
raw(0x080000A0, "POKEMON RUBYAXVD")
write(0x0202E828, 4, 0x08001000)
write(0x08001000, 4, 32)
write(0x08001004, 4, 32)
write(0x030048B0, 4, 0x00010001)
write(0x030048C0, 4, 0x000C000C)
write(0x03004360, 1, 1)
write(0x02025739, 1, 24)
write(0x02025D34, 4, 0x00010004)

-- PID 0 and OT 7 give a GAEM record with each 32-bit substructure word XORed with 7.
write(enemy + 4, 4, 7)
write(enemy + 19, 1, 2)
write(enemy + 28, 2, 67)
for offset = 32, 76, 4 do write(enemy + offset, 4, offset == 32 and (67 ~ 7) or 7) end
local expected = (core:readRange(enemy, 80):gsub(".", function(byte) return string.format("%02X", byte:byte()) end))

local bridge = assert(dofile(arg[1] or "integration/mgba/profiles/ruby.lua")(function() return core end, {features = {}}))
bridge.observe(1, 1)
write(field, 1, 2)
write(0x02024A68, 1, 2)
write(0x02024A73, 1, 1)
write(old, 2, 162)
write(old + 0x28, 2, 12)
write(old + 0x2C, 2, 18)
write(old + 0x48, 4, 9)
bridge.observe(2, 2)
assert(not bridge.snapshot(2, "fixture"):find('"species":162', 1, true), "The previous combatant must not appear in the new battle.")

write(old, 2, 67)
write(old + 0x48, 4, 0)
write(old + 0x54, 4, 7)
bridge.observe(5, 5)
local live = bridge.snapshot(5, "fixture")
assert(live:find('"species":67', 1, true) and live:find('"opponentHex":"' .. expected, 1, true))

-- The combatant can change after the start. Only the original enemy party record belongs to this encounter.
write(old, 2, 162)
write(field, 1, 0)
write(0x02024D26, 1, 4)
bridge.observe(6, 6)
local finished = bridge.snapshot(6, "fixture")
assert(finished:find('"mapNumber":24,"started":2,"ended":6,"outcome":4,"opponentHex":"' .. expected, 1, true), finished)
print("Ruby wild enemy-party identity passed.")
