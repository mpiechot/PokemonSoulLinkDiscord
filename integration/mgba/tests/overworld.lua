-- Run from the repository root with Lua 5.3 or later.
local install = dofile("integration/mgba/profiles/ruby/overworld.lua")
local memory, core = {}, {}

local function read(address, size)
    local value = 0
    for offset = 0, size - 1 do value = value | ((memory[address + offset] or 0) << (offset * 8)) end
    return value
end

local function write(address, size, value)
    for offset = 0, size - 1 do memory[address + offset] = (value >> (offset * 8)) & 255 end
end

function core:read8(address) return read(address, 1) end
function core:read16(address) return read(address, 2) end
function core:read32(address) return read(address, 4) end
function core:write8(address, value) write(address, 1, value) end
function core:write16(address, value) write(address, 2, value) end
function core:write32(address, value) write(address, 4, value) end

local profile = {
    main = 0x03001770, avatar = 0x0202E858, objects = 0x030048B0, mapHeader = 0x0202E828, save1 = 0x02025734,
    fieldCallbacks = {[0x080546E4] = true},
}
local sprite, spriteSize, tiles = 0x02020004, 0x44, 0x06010000
local graphics, images, animations, frames = 0x08001100, 0x08001400, 0x08001500, 0x08001600
core:write32(0x080000AC, 0x44565841)
core:write32(0x081EF830 + 0x1C, 0x08001345)
core:write32(profile.main + 4, 0x080546E5)
core:write32(profile.mapHeader, 0x08001000)
core:write32(0x08001000, 32)
core:write32(0x08001004, 32)
core:write16(profile.save1, 4)
core:write16(profile.save1 + 2, 4)
core:write8(profile.save1 + 5, 16)
core:write8(profile.objects, 1)
core:write8(profile.objects + 2, 1)
core:write8(sprite + 0x3E, 3)
core:write16(sprite + 0x20, 100)
core:write16(sprite + 0x22, 100)
core:write32(sprite + 8, animations)
core:write32(sprite + 0x0C, images)
core:write32(animations, frames)
core:write32(0x08379440, graphics)
core:write16(graphics + 2, 0x1100)
core:write16(graphics + 8, 16)
core:write16(graphics + 10, 32)
core:write32(graphics + 0x10, 0x08001200)
core:write32(graphics + 0x14, 0x08001300)
core:write32(graphics + 0x1C, images)
core:write32(images, 0x08002000)
core:write16(images + 4, 256)
core:write16(0x0837EF68, 0x1100)
core:write32(0x0837EF64, 0x08003000)
for slot = 1, 15 do core:write16(0x03000300 + slot * 2, 0xFFFF) end

local bridge = install(function() return core end, profile)
local live = bridge.step(1, true)
assert(live:find('"busy":false', 1, true), live)
core:write32(profile.main + 4, 0x08005001)
local menu = bridge.step(2, true)
assert(menu == live:gsub('"busy":false', '"busy":true'), menu)
core:write32(profile.main + 4, 0x080546E5)
core:write8(sprite + 0x3E, 7)
assert(bridge.step(3, true) == menu)
core:write8(sprite + 0x3E, 3)
assert(bridge.step(4, true) == live)

local partner = string.rep("a", 32)
local pose = ":0:16:44:52:0:0:0:0:0:0:0:0:-1:0:0:FFFFFF:4142"
local remoteSprite, badgeSprite = sprite + 63 * spriteSize, sprite + 62 * spriteSize
bridge.update(partner .. pose, 5)
bridge.step(5, false)
assert(core:read16(remoteSprite + 0x3A) == 0x534C and core:read16(badgeSprite + 0x3A) == 0x534C)
local badgeTile = tiles + 32 * core:read16(badgeSprite + 0x40)
local namePixels = core:read32(badgeTile + 8)

bridge.style(nil, false)
bridge.update(partner .. "!" .. pose, 6)
bridge.step(6, false)
local iconPixels = core:read32(badgeTile + 8)
assert(core:read16(remoteSprite + 0x3A) == 0x534C and core:read16(badgeSprite + 0x3A) == 0x534C)
assert(iconPixels ~= namePixels and ((iconPixels >> 8) & 0xFFF) == 0x111, "The menu badge has three horizontal strokes.")

bridge.update(partner .. pose, 7)
bridge.step(7, false)
assert(core:read16(remoteSprite + 0x3A) == 0x534C and core:read16(badgeSprite + 0x3A) == 0)
bridge.step(83, false)
assert(core:read16(remoteSprite + 0x3A) == 0)

core:write32(profile.main + 4, 0x08005001)
core:write8(profile.save1 + 5, 17)
assert(bridge.step(84, true) == "null")
core:write8(profile.save1 + 5, 16)
assert(bridge.step(85, true) == "null", "A stale pose must not be reused after a map transition.")
core:write32(profile.main + 4, 0x080546E5)
assert(bridge.step(86, true) == live)
bridge.reset()
core:write32(profile.main + 4, 0x08005001)
assert(bridge.step(87, true) == "null")
print("Ruby overworld menu presence passed.")
