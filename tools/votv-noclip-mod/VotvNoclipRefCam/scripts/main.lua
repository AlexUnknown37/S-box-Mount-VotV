local function log(message)
    print("[VotvNoclipRefCam] " .. message .. "\n")
end

local function valid(object)
    return object ~= nil and object:IsValid()
end

local function guarded(action)
    local ok, err = pcall(action)
    if not ok then log(tostring(err)) end
end

local abortTour
local function later(ms, action)
    ExecuteWithDelay(ms, function()
        ExecuteInGameThread(function()
            local ok, err = pcall(action)
            if ok then return end
            log(tostring(err))
            if abortTour then guarded(abortTour) end
        end)
    end)
end

local function system()
    return StaticFindObject("/Script/Engine.Default__KismetSystemLibrary")
end

local function gameplay()
    return StaticFindObject("/Script/Engine.Default__GameplayStatics")
end

local function levelActor(class, name)
    for _, actor in ipairs(FindAllOf(class) or {}) do
        local path = actor:GetFullName()
        if path:find("/Game/maps/untitled_1.", 1, true)
            and (not name or path:sub(-#name - 1) == "." .. name) then
            return actor
        end
    end
end

local function player()
    for _, pawn in ipairs(FindAllOf("mainPlayer_C") or {}) do
        local controller = pawn.Controller
        if valid(controller) and controller:IsLocalController() then
            return pawn, controller
        end
    end
end

local function vector(x, y, z)
    return { X = x, Y = y, Z = z }
end

local function relative(origin, offset)
    return vector(origin.X + offset[1], origin.Y + offset[2], origin.Z + offset[3])
end

local function lookAt(camera, target)
    local x, y, z = target.X - camera.X, target.Y - camera.Y, target.Z - camera.Z
    return { Pitch = math.deg(math.atan(z, math.sqrt(x*x + y*y))),
             Yaw = math.deg(math.atan(y, x)), Roll = 0 }
end

local speeds = {600, 2200, 6500}
local speed = 1
local flight
local function isFlying(pawn)
    return flight and valid(flight.pawn) and flight.pawn:GetAddress() == pawn:GetAddress()
end

local function enableFlight(pawn)
    local movement = pawn.CharacterMovement
    flight = {
        pawn = pawn,
        collision = pawn:GetActorEnableCollision(),
        mode = movement.MovementMode,
        customMode = movement.CustomMovementMode,
        maxFlySpeed = movement.MaxFlySpeed,
    }
    pawn:SetActorEnableCollision(false)
    movement:StopMovementImmediately()
    movement.MaxFlySpeed = speeds[speed]
    movement:SetMovementMode(5, 0)
    assert(movement.MovementMode == 5 and not pawn:GetActorEnableCollision(), "Could not enable flying")
end

local function disableFlight()
    local state = flight
    flight = nil
    if not valid(state.pawn) then return end
    local movement = state.pawn.CharacterMovement
    movement:StopMovementImmediately()
    movement.MaxFlySpeed = state.maxFlySpeed
    state.pawn:SetActorEnableCollision(state.collision)
    movement:SetMovementMode(state.mode, state.customMode)
end

local function teleport(pawn, controller, position, rotation)
    pawn.CharacterMovement:StopMovementImmediately()
    pawn:K2_SetActorLocation(position, false, {}, true)
    controller:SetControlRotation(rotation)
end

local hiddenHud
local function toggleHud(controller)
    if hiddenHud then
        for _, item in ipairs(hiddenHud) do
            if valid(item.object) then
                if item.widget then item.object:SetVisibility(item.visibility)
                else item.object.bShowHUD = item.visibility end
            end
        end
        hiddenHud = nil
        return
    end
    hiddenHud = {}
    local hud = controller.MyHUD
    if valid(hud) then
        table.insert(hiddenHud, {object = hud, visibility = hud.bShowHUD})
        hud.bShowHUD = false
    end
    for _, widget in ipairs(FindAllOf("ui_UI_C") or {}) do
        if widget:IsInViewport() then
            table.insert(hiddenHud, {object = widget, widget = true, visibility = widget:GetVisibility()})
            widget:SetVisibility(2)
        end
    end
end

local modDir = os.getenv("VOTV_REFCAM_MOD_DIR") or "Mods/VotvNoclipRefCam"
local trigger = io.open(modDir .. "/autotour.txt", "r")
if not trigger then
    local function bind(key, action)
        RegisterKeyBind(key, function()
            ExecuteInGameThread(function()
                guarded(function()
                    local pawn, controller = player()
                    if pawn then action(pawn, controller) end
                end)
            end)
        end)
    end

    bind(Key.F7, function(pawn, controller)
        local desk = levelActor("analogDScreenTest_C")
        if not desk then return end
        local origin = desk:K2_GetActorLocation()
        local position = relative(origin, {-340, 0, 86})
        teleport(pawn, controller, position, lookAt(position, relative(origin, {0, 0, 100})))
    end)
    bind(Key.F8, function(pawn)
        if isFlying(pawn) then
            disableFlight()
            log("Noclip off")
        else
            enableFlight(pawn)
            log("Noclip on")
        end
    end)
    bind(Key.F9, function(pawn)
        speed = speed % #speeds + 1
        if isFlying(pawn) then
            pawn.CharacterMovement.MaxFlySpeed = speeds[speed]
        end
        log("Fly speed " .. speeds[speed] .. " cm/s")
    end)
    bind(Key.F10, function(_, controller) toggleHud(controller) end)
    bind(Key.F11, function(pawn, controller) system():ExecuteConsoleCommand(pawn, "shot", controller) end)

    local up = {KeyName = FName("SpaceBar")}
    local down = {KeyName = FName("LeftControl")}
    LoopAsync(20, function()
        if not flight then return false end
        ExecuteInGameThread(function()
            if not flight or not valid(flight.pawn) then return end
            local pawn = flight.pawn
            local controller = pawn.Controller
            if not valid(controller) then return end
            local climb = controller:IsInputKeyDown(up) and 1 or 0
            local descend = controller:IsInputKeyDown(down) and 1 or 0
            if climb ~= descend then
                pawn:AddMovementInput(vector(0, 0, 1), climb - descend, false)
            end
        end)
        return false
    end)
    log("Interactive mode: F7 base, F8 noclip, F9 speed, F10 HUD, F11 screenshot")
    return
end
trigger:close()

-- Each shot is anchored to live geometry. Offsets are world-space Unreal centimetres.
local stops = {
    -- File, class, instance (optional), component (optional), camera offset, target offset, FOV
    {"01-signal-room", "analogDScreenTest_C", false, false, {-510,-120,206}, {0,-30,104}, 102},
    {"02-download-console", "analogDScreenTest_C", false, "screen_download", {-118,47,40}, {0,0,-22}, 77},
    {"03-coordinates-console", "analogDScreenTest_C", false, "screen_coords", {40,146,36}, {0,0,-22}, 76},
    {"04-processing-console", "analogDScreenTest_C", false, "screen_comp", {46,-141,42}, {0,0,-23}, 75},
    {"05-playback-console", "analogDScreenTest_C", false, "screen_play", {-54,-125,42}, {0,0,-26}, 78},
    {"06-radar-console", "panel_radar_C", false, "radarScreenMesh", {12,153,28}, {0,0,-27}, 75},
    {"07-laptop-os", "laptop_C", "laptop_3", "screen", {-112,3,20}, {0,0,-16}, 67},
    {"08-root-sat-terminal", "panel_SATconsole_C", "panel_SATconsole_2", "radarScreenMesh", {-96,105,22}, {0,0,-12}, 76},
    {"09-server-room", "serverBox_C", "serverBox10_47", false, {462,118,156}, {-330,116,92}, 96},
    {"10-wall-log-tape-unit", "wallunit_tapes_C", false, false, {1,-215,159}, {0,0,147}, 72},
    {"11-garage-atv", "ATV_C", "car1_2", false, {330,315,135}, {0,0,34}, 90},
    {"12-drone-pad", "droneSellLocation_C", "droneSellBox_5", false, {460,-580,270}, {0,50,80}, 88},
    {"13-alpha-root-base", "analogDScreenTest_C", false, false, {2210,-2450,1850}, {-810,-20,405}, 86},
    {"14-radio-tower", "radiotower_C", false, false, {8350,6700,4650}, {0,0,5050}, 91},
    {"15-radio-fuse-panel", "radiotower_C", false, "fusesRoot", {8,204,63}, {-12,0,34}, 78},
    {"16-coordinate-tower", "coordRadarDish_C", "coordRadarDish_2", false, {-3100,4200,2300}, {0,0,1900}, 80},
    {"17-coordinate-panel", "coordRadarDish_C", "coordRadarDish_2", "fusesRoot", {-182,5,32}, {55,8,15}, 78},
    {"18-satellite-dish-hut", "dish_C", "dish8", false, {3870,-4530,2860}, {0,0,1840}, 89},
    {"19-satellite-hut-terminal", "panel_SATconsole_C", "server_GEN_VARIABLE_panel_SATconsole_C_CAT_1834", "radarScreenMesh", {120,10,27}, {0,0,-18}, 76},
    {"20-transformer-building", "generator_C", "eelecPoleRoot_0", false, {-1320,-1600,660}, {0,40,110}, 74},
    {"21-transformer-minigame", "transformerMGPanel_C", "panel_GEN_VARIABLE_transformerMGPanel_C_CAT_19", false, {0,132,32}, {0,0,-6}, 70},
    {"22-base-roof-lightning-rod", "baseLightningRod_C", "baseLightningRod_2", false, {600,670,490}, {0,0,175}, 75},
    {"23-main-desk-overview", "analogDScreenTest_C", false, false, {-282,0,226}, {25,0,100}, 109},
    {"24-drone-console", "droneConsole_C", "droneConsole_2", false, {170,45,45}, {0,0,0}, 72},
    {"25-download-buttons-and-knobs", "analogDScreenTest_C", false, "screen_download", {-108,112,48}, {-56,66,-62}, 69},
    {"26-coordinates-keypad", "analogDScreenTest_C", false, "screen_coords", {39,115,42}, {29,61,-61}, 69},
    {"27-processing-buttons-and-knobs", "analogDScreenTest_C", false, "screen_comp", {44,-143,46}, {49,-84,-62}, 71},
    {"28-playback-buttons-and-knobs", "analogDScreenTest_C", false, "screen_play", {-59,-112,45}, {-46,-70,-60}, 68},
    {"29-radar-keypad-and-switches", "panel_radar_C", false, "buttonsRoot", {0,119,120}, {0,0,8}, 66},
    {"30-root-sat-keyboard", "panel_SATconsole_C", "panel_SATconsole_2", "buttonsRoot", {0,108,125}, {0,0,8}, 66},
    {"31-alpha-grass-eye-level", "d_window_C", "newbaseWindow_2", false, {4507,506,-75}, {13000,470,-180}, 85, 3400},
    {"32-alpha-grass-elevated", "d_window_C", "newbaseWindow_2", false, {2100,6,1560}, {10500,500,-300}, 87, 3000},
    {"33-signal-room-window-contrast", "d_window_C", "newbaseWindow_2", false, {-318,-52,161}, {5600,-35,69}, 83, 2000},
    {"34-river-bank-forest", "sedanRiver_C", "sedanRiver_5", false, {1291,-350,721}, {-3509,6200,20}, 78, 3700},
}

local function exists(path)
    local file = io.open(path, "rb")
    if not file then return false end
    local size = file:seek("end")
    file:close()
    return size > 0
end

local filenamePrefix = os.date("%Y%m%d-%H%M%S")
local screenshotDir
local function capture(pawn, controller, name, done)
    local index = 0
    local path
    repeat
        path = screenshotDir .. string.format("ScreenShot%05d.png", index)
        index = index + 1
    until not exists(path)
    system():ExecuteConsoleCommand(pawn, "shot", controller)
    local function waitForPng(remaining)
        if exists(path) then
            local output = screenshotDir .. filenamePrefix .. "-" .. name .. ".png"
            assert(os.rename(path, output))
            log("Captured " .. output)
            done()
        elseif remaining > 0 then
            later(200, function() waitForPng(remaining - 1) end)
        else
            error("UE shot did not produce " .. path)
        end
    end
    later(250, function() waitForPng(35) end)
end

local function openSwingDoor(door)
    if not valid(door) then return end
    if valid(door.ChildActor) then door = door.ChildActor end
    if valid(door.open) and not door.opened then door:open(false) end
end

local function dumpFoliage()
    local function value(number)
        if type(number) == "number" then return tostring(number) end
        local ok, default = pcall(function() return number.Default end)
        return ok and type(default) == "number" and tostring(default) or "unavailable"
    end
    for _, grass in ipairs(FindAllOf("LandscapeGrassType") or {}) do
        local name = grass:GetFullName()
        if name:find("/Game/", 1, true) then
            grass.GrassVarieties:ForEach(function(index, item)
                local variety = item:get()
                local mesh = variety.GrassMesh
                log(string.format("[Foliage] %s variety %d | mesh=%s | GrassDensity=%s | StartCullDistance=%s | EndCullDistance=%s",
                    name, index, valid(mesh) and mesh:GetFullName() or "none", value(variety.GrassDensity),
                    value(variety.StartCullDistance), value(variety.EndCullDistance)))
            end)
        end
    end
    local foliageActors = FindAllOf("InstancedFoliageActor") or {}
    log("[Foliage] InstancedFoliageActor count=" .. #foliageActors)
    for _, foliage in ipairs(FindAllOf("FoliageType_InstancedStaticMesh") or {}) do
        local name = foliage:GetFullName()
        if name:find("/Game/", 1, true) then
            local cull = foliage.CullDistance
            log(string.format("[Foliage] %s | Density=%s | CullDistance=%s..%s",
                name, value(foliage.Density), value(cull.Min), value(cull.Max)))
        end
    end
    for _, cvar in ipairs({"grass.DensityScale", "grass.CullDistanceScale", "foliage.DensityScale"}) do
        log("[Foliage] " .. cvar .. "=" .. system():GetConsoleVariableFloatValue(cvar))
    end
end

local function runTour(pawn, controller)
    abortTour = function() system():QuitGame(pawn, controller, 0, false) end
    enableFlight(pawn)
    toggleHud(controller)
    pawn:SetActorHiddenInGame(true)

    local sky = assert(levelActor("daynightCycle_C"), "Day-night cycle missing")
    sky.day = sky.maxTime / 2
    guarded(dumpFoliage)

    for _, name in ipairs({"trigger_lightRoot_signalroom", "trigger_lightRoot_garage",
                           "lightroot_GEN_VARIABLE_trigger_lightRoot_C_CAT_21",
                           "lightroot_GEN_VARIABLE_trigger_lightRoot_C_CAT_147"}) do
        local lights = levelActor("trigger_lightRoot_C", name)
        if lights and not lights.isActive then lights:setActive(true) end
    end

    -- In this disposable world, expose the controls that normally start closed.
    guarded(function()
        local laptop = levelActor("laptop_C", "laptop_3")
        if laptop and laptop.powered and not laptop.isOpened then
            laptop:actionOptionIndex(pawn, {}, 8, laptop.boxScreen)
        end
    end)
    guarded(function()
        for _, name in ipairs({"door_R1_GEN_VARIABLE_prop_swinger_C_CAT_20073",
                               "door_R_GEN_VARIABLE_prop_swinger_C_CAT_20049"}) do
            local door = levelActor("prop_swinger_C", name)
            if door then door:SetActorHiddenInGame(true) end
        end
    end)
    guarded(function()
        local coordinate = levelActor("coordRadarDish_C", "coordRadarDish_2")
        if coordinate and not coordinate.opened then
            coordinate.isLookAtRetract = true
            coordinate:actionOptionIndex(pawn, {}, 4, coordinate.button_retract2)
        end
    end)
    guarded(function()
        openSwingDoor(levelActor("prop_swinger_transformerDoor_C", "door_GEN_VARIABLE_prop_swinger_transformerDoor_C_CAT_0"))
        local generator = levelActor("generator_C", "eelecPoleRoot_0")
        if generator then generator.doorAnim_TL:PlayFromStart() end
    end)
    guarded(function()
        local drone = levelActor("drone_C")
        local console = levelActor("droneConsole_C")
        if drone and console then drone:triggerFly(console) end
    end)

    local cameraClass = StaticFindObject("/Script/Engine.CameraActor")
    local camera = pawn:GetWorld():SpawnActor(cameraClass, pawn:K2_GetActorLocation(), lookAt(vector(0,0,0), vector(1,0,0)))
    assert(valid(camera), "Could not spawn reference camera")
    controller:SetViewTargetWithBlend(camera, 0, 0, 0, false)
    local function visit(i)
        local stop = stops[i]
        if not stop then
            log("Tour complete")
            abortTour()
            return
        end
        local name, class, instance, component, offset, aim, fov, settle = table.unpack(stop)
        local anchor = levelActor(class, instance)
        if not anchor then
            log("Skipped " .. name .. ": actor missing")
            visit(i + 1)
            return
        end
        local origin = anchor:K2_GetActorLocation()
        if component then
            local part = anchor[component]
            if valid(part) then origin = part:K2_GetComponentLocation() end
        end
        local position = relative(origin, offset)
        local rotation = lookAt(position, relative(origin, aim))
        teleport(pawn, controller, position, rotation)
        camera:K2_SetActorLocationAndRotation(position, rotation, false, {}, true)
        camera.CameraComponent:SetFieldOfView(fov)
        controller:SetViewTargetWithBlend(camera, 0, 0, 0, false)
        log(string.format("Framed %s at %.1f %.1f %.1f yaw %.1f pitch %.1f", name, position.X, position.Y, position.Z, rotation.Yaw, rotation.Pitch))
        later(settle or 1400, function()
            capture(pawn, controller, name, function() visit(i + 1) end)
        end)
    end
    later(4600, function() visit(1) end)
end

local function awaitWorld(remaining)
    local pawn, controller = player()
    if pawn and pawn:GetFullName():find("/Game/maps/untitled_1.", 1, true) then
        later(2200, function() runTour(pawn, controller) end)
    elseif remaining > 0 then
        later(1000, function() awaitWorld(remaining - 1) end)
    else
        error("Timed out waiting for the local untitled_1 player")
    end
end

local function awaitMenu(remaining)
    local controller = FindFirstOf("PlayerController")
    if valid(controller) then
        local expectedUserDir = os.getenv("VOTV_REFCAM_TOUR_USER_DIR")
        local savedDir = system():GetProjectSavedDirectory():ToString()
        assert(expectedUserDir and savedDir:lower() == expectedUserDir:gsub("\\", "/"):lower() .. "/saved/",
               "Launch the tour with launch_votv_noclip.ps1 and its isolated Unreal user directory")
        abortTour = function()
            local current = FindFirstOf("PlayerController")
            if valid(current) then system():QuitGame(current, current, 0, false) end
        end
        screenshotDir = savedDir .. "Screenshots/WindowsNoEditor/"
        log("Opening untitled_1; Unreal screenshots are in " .. screenshotDir)
        gameplay():OpenLevel(controller, FName("/Game/maps/untitled_1"), true, "")
        later(1000, function() awaitWorld(90) end)
    elseif remaining > 0 then
        later(1000, function() awaitMenu(remaining - 1) end)
    else
        error("Timed out waiting for the menu player controller")
    end
end

later(2000, function() awaitMenu(90) end)


