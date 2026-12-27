-- German Pokémon Ruby revisions 0 and 1. See docs/soullink/mgba.md.
local reference = {
    title = "POKEMON RUBY", revisions = {[0] = true, [1] = true},
    id = "ruby-axvd-reference-v2",
    party = 0x03004370, partyCount = 0x03004360, enemyParty = 0x030045CC,
    storage = 0x020300A0, save1 = 0x02025734, save2 = 0x02024EA4, main = 0x03001770,
    stats = 0x0820BBE8, trainers = 0x081FD478,
    mapHeader = 0x0202E828, avatar = 0x0202E858, objects = 0x030048B0,
    fieldCallbacks = {[0x080546D8] = true, [0x080546E4] = true},
    battle = {flags = 0x020239F8, outcome = 0x02024D26, count = 0x02024A68, slots = 0x02024A6A, sides = 0x02024A72,
        mons = 0x02024A80, lastMoves = 0x02024C3C, lastHitBy = 0x02024C5C, trainer = 0x0202FF5E,
        active = 0x02024A60, move = 0x02024BE6, damage = 0x02024BEC, dealt = 0x02024BF0,
        attacker = 0x02024C07, target = 0x02024C08, script = 0x02024C10, hitMarker = 0x02024C6C}
}

return function(readCore, extensions)
    local code = "AXVD"
    local revision = readCore():read8(0x080000BC)
    local function currentCartridge()
        return readCore():readRange(0x080000AC, 4) == code and readCore():read8(0x080000BC) == revision
    end
    local title = readCore():readRange(0x080000A0, 12):gsub("%z", ""):gsub("%s+$", "")
    if not reference.revisions[revision] or not currentCartridge() or title ~= reference.title then return nil end

    local profile = extensions.memoryLayout or reference
    local localActions = profile == reference
    local battleFaints, lastPosition = {}, "null"
    local faintDirty = false
    local canStartWild, wildBattle, wildResults, wildDirty = false, nil, {}, false
    local battleStarted, liveBattle, battleDirty = nil, "null", false
    local tutorialBattle = false
    local autosaveInBattle, autosavePending = false, false
    local nextHit
    local gymLineups, rubyTypes
    local saveSlot, report = extensions.saveSlot, extensions.report

    local function read8(address)
        return readCore():read8(address)
    end

    local function read16(address)
        return readCore():read16(address)
    end

    local function readRange(address, size)
        return readCore():readRange(address, size)
    end

    local function read32(address)
        return readCore():read32(address)
    end

    local function hex(address, size)
        return (readRange(address, size):gsub(".", function(c) return string.format("%02X", string.byte(c)) end))
    end

    local function readTypes(profile)
        if not profile.stats then return "" end
        local stats = readRange(profile.stats, 412 * 28)
        if #stats ~= 412 * 28 or stats:sub(1, 28) ~= string.rep("\0", 28) then return "" end
        local result = {}
        for species = 0, 411 do
            local one, two = stats:byte(species * 28 + 7, species * 28 + 8)
            local hp = stats:byte(species * 28 + 1)
            result[species + 1] = hp == 0 and "FFFF" or string.format("%02X%02X", one, two)
        end
        return table.concat(result)
    end

    local function readGym(profile, gym)
        if not profile.trainers then return "null" end
        local trainer = profile.trainers + (265 + gym) * 40
        local flags = read8(trainer)
        local count = read8(trainer + 0x20)
        local party = read32(trainer + 0x24)
        local stride = (flags & 1) == 0 and 8 or 16
        if flags > 3 or count < 1 or count > 6 or read8(trainer + 1) ~= 25 or
            read8(trainer + 3) ~= 71 + gym or party < 0x08000000 or party + count * stride > 0x0A000000 then
            return "null"
        end
        local levels = {}
        for slot = 0, count - 1 do
            local level = read16(party + slot * stride + 2)
            if level < 1 or level > 100 then return "null" end
            levels[slot + 1] = level
        end
        return "[" .. table.concat(levels, ",") .. "]"
    end

    local function readPosition(profile, group)
        if not profile.mapHeader or not profile.avatar or not profile.objects then return "null" end
        local layout = read32(profile.mapHeader)
        local avatar = read8(profile.avatar + 5)
        if layout < 0x08000000 or layout >= 0x0A000000 or avatar >= 16 then return "null" end
        local object = profile.objects + 36 * avatar
        if (read8(object) & 1) == 0 or (read8(object + 2) & 1) == 0 then return "null" end
        local x, y = read16(object + 0x10) - 7, read16(object + 0x12) - 7
        local width, height = read32(layout), read32(layout + 4)
        if width < 1 or width > 1024 or height < 1 or height > 1024 or x < 0 or x >= width or y < 0 or y >= height then return "null" end
        return string.format('{"x":%d,"y":%d,"width":%d,"height":%d,"outdoor":%s}', x, y, width, height, tostring(group == 0))
    end

    local function readTrainerId(profile)
        return read16(profile.save2 + 0x0A) | (read16(profile.save2 + 0x0C) << 16)
    end

    local function grantItem(profile, item, bag)
        local count = read8(profile.partyCount)
        if (read8(profile.main + 0x43D) & 2) ~= 0 or count < 1 or count > 6 or
            (bag and not profile.fieldCallbacks[read32(profile.main + 4) & ~1]) or
            read8(profile.avatar + 6) ~= 0 or readPosition(profile, read8(profile.save1 + 4)) == "null" then
            return "location"
        end

        -- Ruby stores these pockets as unencrypted {u16 id, u16 count} pairs.
        local offset, slots, stackLimit = 0x498, 50, 999
        if bag then
            offset, slots = 0x600, 16
            if item == 68 then offset, slots = 0x560, 20 end
            stackLimit = 99
        end
        -- Prepare the full grant before touching the live pocket.
        local remaining, free, changes, total = 99, nil, {}, 0
        for slot = 0, slots - 1 do
            local address = profile.save1 + offset + 4 * slot
            local id, quantity = read16(address), read16(address + 2)
            if id > 348 or (id == 0 and quantity ~= 0) or (id ~= 0 and (quantity == 0 or quantity > stackLimit)) then
                return "storage"
            end
            if id == 0 and not free then free = address end
            if id == item then total = total + quantity end
            if id == item and remaining > 0 and quantity < stackLimit then
                local added = math.min(remaining, stackLimit - quantity)
                changes[#changes + 1] = {address, item | ((quantity + added) << 16)}
                remaining = remaining - added
            end
        end
        if remaining > 0 then
            if not free then return "full" end
            changes[#changes + 1] = {free, item | (remaining << 16)}
        end
        for _, change in ipairs(changes) do readCore():write32(change[1], change[2]) end
        for _, change in ipairs(changes) do
            if read32(change[1]) ~= change[2] then return "changed" end
        end
        return "ok", total + 99
    end

    local function pendingDirectHit(a, count, frame)
        if not a.script then return nil end
        local script = read32(a.script)
        -- atk0C_datahpupdate with BS_TARGET and no passive HP update.
        if script < 0x08000000 or script >= 0x09FFFFFF or read8(script) ~= 0x0C or read8(script + 1) ~= 0 or
            (read32(a.hitMarker) & 0x100000) ~= 0 then return nil end
        local attacker, target, move = read8(a.attacker), read8(a.target), read16(a.move)
        if attacker >= count or target >= count or move < 1 or move > 354 or
            (read8(a.sides + attacker) & 1) == 0 or (read8(a.sides + target) & 1) ~= 0 then return nil end
        local mon = a.mons + target * 88
        local hp, damage = read16(mon + 0x28), read32(a.damage)
        local species = read16(a.mons + attacker * 88)
        if hp == 0 or damage < hp or damage > 0x7FFFFFFF or species == 0 then return nil end
        return {frame = frame, attacker = attacker, target = target, move = move, species = species,
            hp = hp, pid = read32(mon + 0x48), ot = read32(mon + 0x54)}
    end

    local function battleTrainer(profile)
        if profile.trainers and (read32(profile.battle.flags) & 8) ~= 0 then
            local id = read16(profile.battle.trainer)
            if id > 0 and id < 694 then return '"' .. hex(profile.trainers + id * 40 + 4, 12) .. '"' end
        end
        return "null"
    end

    local function captureBattle(profile, frame)
        local addresses = profile.battle
        local prior = nextHit
        nextHit = nil
        if not addresses or (read8(profile.main + 0x43D) & 2) == 0 then return end
        local count = read8(addresses.count)
        if count < 2 or count > 4 then return end
        nextHit = pendingDirectHit(addresses, count, frame)
        local trainer = battleTrainer(profile)
        for battler = 0, count - 1 do
            local partySlot = read16(addresses.slots + battler * 2)
            if (read8(addresses.sides + battler) & 1) == 0 and partySlot < 6 then
                local mon = addresses.mons + battler * 88
                local hp = read16(mon + 0x28)
                if hp == 0 and read16(mon + 0x2C) > 0 then
                    local attacker = read8(addresses.lastHitBy + battler)
                    local move = read16(addresses.lastMoves + battler * 2)
                    local species = 0
                    if attacker < count and (read8(addresses.sides + attacker) & 1) ~= 0 then
                        species = read16(addresses.mons + attacker * 88)
                    end
                    local pid, ot = read32(mon + 0x48), read32(mon + 0x54)
                    local finishing = prior and prior.frame + 1 == frame and prior.target == battler and prior.pid == pid and prior.ot == ot and
                        read8(addresses.active) == battler and read8(addresses.attacker) == prior.attacker and
                        read16(addresses.move) == prior.move and read32(addresses.dealt) == prior.hp
                    if finishing then species, move = prior.species, prior.move end
                    local earlier = battleFaints[partySlot]
                    if not earlier or earlier.pid ~= pid or earlier.ot ~= ot or (finishing and not earlier.finishing) or
                        (earlier.move == 0 and species > 0 and move > 0 and move < 355) then
                        battleFaints[partySlot] = {species = species, move = move > 0 and move < 355 and species > 0 and move or 0,
                            trainer = trainer, pid = pid, ot = ot, finishing = finishing == true, frame = frame}
                        faintDirty = true
                    end
                elseif hp > 0 then
                    battleFaints[partySlot] = nil
                end
            end
        end
    end

    local function observeLiveBattle(profile, frame)
        if profile ~= reference then return end
        local addresses = profile.battle
        local scene = "null"
        if (read8(profile.main + 0x43D) & 2) ~= 0 then
            if not battleStarted and read8(addresses.outcome) ~= 0 then return end
            local count = read8(addresses.count)
            battleStarted = battleStarted or (wildBattle and wildBattle.started) or frame
            if count == 2 or count == 4 then
                local combatants, seen = {}, {}
                for index = 0, count - 1 do
                    local position = read8(addresses.sides + index)
                    local mon = addresses.mons + index * 88
                    local species, hp, maxHp = read16(mon), read16(mon + 0x28), read16(mon + 0x2C)
                    local identityMatches = not wildBattle or (position & 1) == 0 or
                        (read32(mon + 0x48) == wildBattle.personality and read32(mon + 0x54) == wildBattle.trainerId)
                    if position < 4 and not seen[position] and identityMatches and species > 0 and species < 412 and maxHp > 0 and maxHp <= 999 and hp <= maxHp then
                        seen[position] = true
                        local level = read8(mon + 0x2A)
                        combatants[#combatants + 1] = string.format('{"position":%d,"species":%d,"hp":%d,"maxHp":%d,"personality":%d,"level":%s}',
                            position, species, hp, maxHp, read32(mon + 0x48), level >= 1 and level <= 100 and tostring(level) or "null")
                    end
                end
                if #combatants > 0 then
                    scene = string.format('{"started":%d,"trainerHex":%s,"catchEncounter":%s,"opponentHex":%s,"combatants":[%s]}',
                        battleStarted, battleTrainer(profile), tostring(wildBattle ~= nil), wildBattle and wildBattle.opponentHex or "null", table.concat(combatants, ","))
                end
            end
        else
            battleStarted = nil
        end
        if liveBattle ~= scene then liveBattle, battleDirty = scene, true end
    end

    local function hasBagBalls(profile)
        -- Ruby's 16 bag slots hold unencrypted {u16 id, u16 count} pairs.
        for slot = 0, 15 do
            local entry = read32(profile.save1 + 0x600 + 4 * slot)
            local id, quantity = entry & 0xFFFF, entry >> 16
            if id >= 1 and id <= 12 and quantity > 0 and quantity <= 999 then return true end
        end
        return false
    end

    local function observeWildBattle(profile, frame)
        if profile ~= reference then return end
        local outcome = read8(profile.battle.outcome)
        if (read8(profile.main + 0x43D) & 2) == 0 then
            if wildBattle and wildBattle.record and frame > wildBattle.started and outcome >= 1 and outcome <= 10 then
                wildResults[#wildResults + 1] = string.format('{"mapGroup":%d,"mapNumber":%d,"started":%d,"ended":%d,"outcome":%d,"opponentHex":%s}',
                    wildBattle.group, wildBattle.number, wildBattle.started, frame, outcome, wildBattle.opponentHex)
                if #wildResults > 16 then table.remove(wildResults, 1) end
                wildDirty = true
            end
            wildBattle = nil
            canStartWild = canStartWild or readPosition(profile, read8(profile.save1 + 4)) ~= "null"
            return
        end
        if battleStarted or wildBattle or outcome ~= 0 then return end

        local flags = read32(profile.battle.flags)
        -- Normal and roaming wild battles only. Starter and tutorial battles have their own flags.
        if (flags & ~0x404) == 0 and hasBagBalls(profile) then
            -- The enemy party is initialized before inBattle. The battle combatants can still contain the last opponent.
            local enemy = profile.enemyParty
            wildBattle = {group = read8(profile.save1 + 4), number = read8(profile.save1 + 5), started = frame, record = canStartWild,
                opponentHex = '"' .. hex(enemy, 80) .. '"', personality = read32(enemy), trainerId = read32(enemy + 4)}
        end
        canStartWild = false
    end

    local function autosaveAfterBattle(profile)
        if (read8(profile.main + 0x43D) & 2) ~= 0 then
            autosaveInBattle, autosavePending = true, false
            return
        end
        if autosaveInBattle then
            autosaveInBattle = false
            local outcome = read8(profile.battle.outcome)
            autosavePending = (outcome >= 1 and outcome <= 10) or (outcome & 0x80) ~= 0
        end
        -- Wait for the field callback so map loading and whiteouts have finished.
        if not autosavePending or not profile.fieldCallbacks[read32(profile.main + 4) & ~1] or
            readPosition(profile, read8(profile.save1 + 4)) == "null" then return end
        autosavePending = false
        local ok, saved = pcall(saveSlot, 2)
        if not ok or not saved then report("Automatisches Speichern auf Slot 2 fehlgeschlagen.") end
    end

    local function readBattlePartyHealth(profile, partyCount)
        local health = {}
        local addresses = profile.battle
        if not addresses then return health end
        local count = read8(addresses.count)
        if count < 2 or count > 4 then return health end
        for battler = 0, count - 1 do
            local slot = read16(addresses.slots + battler * 2)
            if (read8(addresses.sides + battler) & 1) == 0 and slot < partyCount then
                local mon = addresses.mons + battler * 88
                local party = profile.party + slot * 100
                local hp, max = read16(mon + 0x28), read16(mon + 0x2C)
                if max > 0 and max == read16(party + 88) and hp <= max and
                    read32(mon + 0x48) == read32(party) and read32(mon + 0x54) == read32(party + 4) then
                    health[slot] = hp
                end
            end
        end
        return health
    end

    local function snapshot(frame, epoch, itemSession)
        local count = read8(profile.partyCount)
        local currentBox = read8(profile.storage)
        local hours = read16(profile.save2 + 0x0E)
        local minutes = read8(profile.save2 + 0x10)
        local seconds = read8(profile.save2 + 0x11)
        local trainerId = readTrainerId(profile)
        local money = profile == reference and read32(profile.save1 + 0x490) or -1
        if count > 6 or currentBox > 13 or hours > 999 or minutes > 59 or seconds > 59 then
            error(string.format("Invalid %s memory layout: party=%d, box=%d, play time=%d:%02d:%02d.",
                code, count, currentBox, hours, minutes, seconds), 0)
        end
        local battle = (read8(profile.main + 0x43D) & 2) ~= 0
        local group, number = read8(profile.save1 + 4), read8(profile.save1 + 5)
        if not battle then
            local positionOk, currentPosition = pcall(readPosition, profile, group)
            lastPosition = positionOk and currentPosition or "null"
        end
        if count == 0 and (battle or lastPosition == "null") then
            error("Waiting for a loaded save or a new game on the field.", 0)
        end
        local pokemon = {}
        local battleHealth = battle and not tutorialBattle and readBattlePartyHealth(profile, count) or {}
        for slot = 0, count - 1 do
            table.insert(pokemon, string.format('{"hex":"%s","container":"Party","slot":%d,"liveHp":%s}',
                hex(profile.party + slot * 100, 100), slot, battleHealth[slot] or "null"))
        end
        -- Every snapshot covers all 14 boxes. A temporary partial read must never look like a release.
        for box = 0, 13 do
            for slot = 0, 29 do
                local address = profile.storage + 4 + (box * 30 + slot) * 80
                local flags = read8(address + 19)
                if (flags & 2) ~= 0 then
                    table.insert(pokemon, string.format('{"hex":"%s","container":"Box","slot":%d,"box":%d}', hex(address, 80), slot, box))
                end
            end
        end
        local faints = {}
        for slot = 0, count - 1 do
            local hp = read16(profile.party + slot * 100 + 86)
            if hp > 0 and not battle then battleFaints[slot] = nil end
            local faint = battleFaints[slot]
            if faint and (hp == 0 or (battle and frame - faint.frame < 120)) and
                read32(profile.party + slot * 100) == faint.pid and read32(profile.party + slot * 100 + 4) == faint.ot then
                faints[#faints + 1] = string.format('{"partySlot":%d,"opponentSpecies":%s,"move":%s,"trainerHex":%s,"finishingBlow":%s}',
                    slot, faint.species > 0 and faint.species or "null", faint.move > 0 and faint.move or "null", faint.trainer, tostring(faint.finishing))
            end
        end
        -- Badges are eight consecutive flags starting at FLAG_BADGE01_GET (0x807).
        local systemFlags = read16(profile.save1 + 0x1220 + 0x100)
        local badges = (systemFlags >> 7) & 0xFF
        -- The Route 101 starter script sets Pokémon Get before the lab awards the Pokédex.
        local starterWindow = profile == reference and (systemFlags & 3) == 1
        if not gymLineups then
            gymLineups = {}
            for index = 0, 7 do
                local ok, lineup = pcall(readGym, profile, index)
                gymLineups[index + 1] = ok and lineup or "null"
            end
        end
        local gym = "null"
        for index = 0, 7 do
            if (badges & (1 << index)) == 0 then gym = gymLineups[index + 1]; break end
        end
        if not rubyTypes then
            local typesOk, types = pcall(readTypes, profile)
            rubyTypes = typesOk and types or ""
        end
        local itemCapability = itemSession and profile == reference and '"' .. itemSession .. '"' or "null"
        local nav = itemSession and profile == reference and '"' .. hex(profile.save1 + 0x1320, 13) .. '"' or "null"
        return string.format('{"version":1,"type":"snapshot","gameCode":"%s","layoutId":"%s","epoch":"%s","frame":%d,"playSeconds":%d,"trainerId":%d,"money":%s,"itemSession":%s,"mapGroup":%d,"mapNumber":%d,"area":255,"position":%s,"inBattle":%s,"battle":%s,"faints":[%s],"wildBattles":[%s],"badgeMask":%d,"pokeNavFlagsHex":%s,"rubyStarterWindow":%s,"gymLevels":%s,"gymLineups":[%s],"rubyTypesHex":"%s","completeInventory":true,"pokemon":[%s]}\n',
            code, profile.id, epoch, frame, hours * 3600 + minutes * 60 + seconds, trainerId,
            money >= 0 and money <= 999999 and tostring(money) or "null", itemCapability,
            group, number, lastPosition, tostring(battle), liveBattle, table.concat(faints, ","), table.concat(wildResults, ","), badges, nav,
            tostring(starterWindow), gym, table.concat(gymLineups, ","), rubyTypes, table.concat(pokemon, ","))
    end

    local features = extensions.features.ruby or {}
    local overworld = localActions and features.overworld and features.overworld(readCore, reference)
    local candy = localActions and features.candy and features.candy(readCore, reference, revision)
    local trade = localActions and features.trade and features.trade(readCore, reference, extensions.checkpoint, function()
        if overworld then overworld.hide() end
    end)

    return {
        currentCartridge = currentCartridge,
        localActions = localActions,
        overworld = overworld,
        candy = candy,
        trade = trade,
        observe = function(frame, tick)
            local inBattle = (read8(profile.main + 0x43D) & 2) ~= 0
            if inBattle and profile == reference and (tutorialBattle or (read32(profile.battle.flags) & 0x0200) ~= 0) then
                -- Wally's scripted throw reports a caught outcome without giving the player a Pokémon.
                tutorialBattle = true
                canStartWild, wildBattle, battleStarted, nextHit = false, nil, nil, nil
                autosaveInBattle, autosavePending = false, false
                if liveBattle ~= "null" then liveBattle, battleDirty = "null", true end
                return
            end
            tutorialBattle = false
            pcall(captureBattle, profile, frame)
            pcall(observeWildBattle, profile, frame)
            if tick % 5 == 0 or battleStarted == nil or not inBattle then
                pcall(observeLiveBattle, profile, frame)
            end
        end,
        autosave = localActions and function() if not tutorialBattle then autosaveAfterBattle(profile) end end or nil,
        snapshot = snapshot,
        dirty = function() return faintDirty or wildDirty or battleDirty end,
        acknowledged = function() faintDirty, wildDirty, battleDirty = false, false, false end,
        trainerId = function() return readTrainerId(profile) end,
        grantItem = localActions and function(item, bag)
            if not item or not ((item >= 1 and item <= 12) or item == 68) then return "changed" end
            return grantItem(profile, item, bag)
        end or nil,
    }
end
