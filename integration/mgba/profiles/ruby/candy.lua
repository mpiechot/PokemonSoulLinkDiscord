-- Input-only automation for the original German Ruby Rare Candy menus.
local itemId, pocketSize = 68, 20
local selectedItem, itemUseType = 0x0203855E, 0x02038561
local partyMenu, choosePokemon, lastFieldSlot = 0x0806B21D, 0x0808B515, 0x03005CF0
local bagMenu, bagList, bagActions = 0x080A3269, 0x080A5219, 0x080A5565
local bagPocket, itemsCursor, bagItems = 0x02038559, 0x03005D20, 0x03005D34
local taskList, taskSize = 0x03004B30, 40
local levelUpTasks = {[0x08070AE1] = true, [0x08070B41] = true, [0x08070DE5] = true}
local firstLevelUpTask = 0x08070AE1
local code = {
    {0x0806B21C, 32, 0x7C6330DA}, {0x08070AE0, 100, 0x71CE2693}, {0x08070B40, 64, 0x832CDAC1},
    {0x08070DE4, 260, 0x29539D19}, {0x0808B3D4, 168, 0x5203406A}, {0x0808B514, 256, 0x00CF1317},
    {0x080A3268, 32, 0x9C99CC9C}, {0x080A5218, 392, 0x41BB1FF8}, {0x080A5564, 256, 0x27290F96},
}
local aButton, bButton, upButton, downButton = 1, 2, 0x40, 0x80

return function(core, profile, revision)
    if revision ~= 0 then return nil end
    for _, part in ipairs(code) do
        local bytes = core():readRange(part[1], part[2])
        if type(bytes) ~= "string" or #bytes ~= part[2] then return nil end
        local hash = 2166136261
        for i = 1, #bytes do hash = ((hash ~ bytes:byte(i)) * 16777619) & 0xFFFFFFFF end
        if hash ~= part[3] then return nil end
    end

    local batch, injected, lastTick, pressAgain = nil, nil, -1, 0
    local function task(id)
        local address = taskList + id * taskSize
        return core():read8(address + 4) == 1 and core():read32(address) or nil
    end

    local function inventory()
        local pocket, total = profile.save1 + 0x560, 0
        for index = 0, pocketSize - 1 do
            local slot = pocket + 4 * index
            if core():read16(slot) == itemId then total = total + core():read16(slot + 2) end
        end
        return total
    end

    local function partySlot(index)
        local size = core():read8(profile.partyCount)
        if index < 0 or index >= size or size > 6 then return nil end
        local mon = profile.party + index * 100
        return {id = core():readRange(mon, 8), level = core():read8(mon + 84)}
    end

    local function readyToChoose(callback)
        return callback == partyMenu and task(0) == choosePokemon and
            core():read16(selectedItem) == itemId and core():read8(itemUseType) == 0
    end

    local function bagButton()
        local pocket = profile.save1 + 0x560
        if core():read8(bagPocket) ~= 0 or core():read32(bagItems) ~= pocket then return nil end
        local index = core():read8(itemsCursor) + core():read8(itemsCursor + 1)
        local slots = core():read8(itemsCursor + 2)
        if slots > pocketSize or index > slots then return nil end
        local nearest
        for i = 0, slots - 1 do
            local slot = pocket + 4 * i
            if core():read16(slot) == itemId and core():read16(slot + 2) > 0 and
                (not nearest or math.abs(i - index) < math.abs(nearest - index)) then
                nearest = i
            end
        end
        if nearest == index then return aButton end
        if nearest then return nearest < index and upButton or downButton end
    end

    local function release()
        if injected then
            local key = injected
            injected = nil
            core():clearKeys(key)
        end
    end

    local function stop()
        release()
        batch = nil
    end

    local function start(count, tick)
        if batch then return "candy-busy" end
        if not readyToChoose(core():read32(profile.main + 4)) then return "candy-menu" end
        local total = inventory()
        if count == 0 then return "ok", total end
        if count > total then return "candy-stock", total end
        local party = {}
        for i = 0, 5 do party[i] = partySlot(i) end
        batch = {requested = count, used = 0, total = total, party = party, deadline = tick + 7200}
        return "ok", count
    end

    local function confirmUse(tick)
        local slot = core():read8(lastFieldSlot)
        local before, after = batch.party[slot], partySlot(slot)
        if not before or not after or (batch.target and slot ~= batch.target) or
            before.id ~= after.id or before.level + 1 ~= after.level or inventory() ~= batch.total - 1 then
            stop()
            return
        end
        batch.target, batch.party[slot] = slot, after
        batch.total, batch.used = batch.total - 1, batch.used + 1
        batch.confirmed, batch.deadline = true, tick + 7200
    end

    local function press(tick, keys, button)
        if keys ~= 0 or tick < pressAgain then return end
        button = button or aButton
        core():addKeys(button)
        injected, pressAgain = button, tick + 8
    end

    local function keys(tick)
        if not batch or tick == lastTick then return end
        lastTick = tick
        local callback = core():read32(profile.main + 4)
        if tick >= batch.deadline or (core():read8(profile.main + 0x43D) & 2) ~= 0 or profile.fieldCallbacks[callback & ~1] then
            stop()
            return
        end

        local input = core():getKeys()
        if readyToChoose(callback) then
            if batch.target then
                local mon = partySlot(batch.target)
                local expected = batch.party[batch.target]
                if input ~= 0 or not mon or core():read8(lastFieldSlot) ~= batch.target or
                    mon.id ~= expected.id or mon.level ~= expected.level then
                    stop()
                else
                    press(tick, input)
                end
            elseif (input & bButton) ~= 0 then
                stop()
            end
            return
        end

        if callback == partyMenu then
            for id = 1, 15 do
                local handler = task(id)
                if levelUpTasks[handler] then
                    if handler == firstLevelUpTask and not batch.confirmed then confirmUse(tick) end
                    if batch and batch.confirmed then
                        if (input & bButton) ~= 0 then stop() else press(tick, input) end
                    end
                    return
                end
            end
        elseif callback == bagMenu then
            local handler = task(0)
            if handler == bagList then
                local mon = batch.target and partySlot(batch.target)
                local button = batch.confirmed and batch.used < batch.requested and mon and mon.level < 100 and bagButton()
                if input ~= 0 or not button then
                    stop()
                else
                    press(tick, input, button)
                end
            elseif handler == bagActions then
                if not batch.confirmed or input ~= 0 or core():read16(selectedItem) ~= itemId then
                    stop()
                else
                    press(tick, input)
                end
            elseif batch.confirmed then
                -- Once the use action begins, wait for the next native level-up before counting another candy.
                batch.confirmed = false
            end
        end
    end

    return {start = start, keys = keys, release = release, stop = stop, running = function() return batch ~= nil end}
end
