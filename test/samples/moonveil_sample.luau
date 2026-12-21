local LIB_URL = "https://raw.githubusercontent.com/Religius-Star/Main/refs/heads/main/ui%20libary/arod.luau"
local KAWAI_URL = "https://raw.githubusercontent.com/Mainery-foxxie/Main/refs/heads/main/UI%20Libary/Kawai%20Lib/Source.luau"
local DISCORD_LINK = "https://discord.gg/mJm4etTYjk"

local Players = game:GetService("Players")
local ReplicatedStorage = game:GetService("ReplicatedStorage")
local RunService = game:GetService("RunService")
local UserInputService = game:GetService("UserInputService")
local VirtualUser = game:GetService("VirtualUser")
local BadgeService = game:GetService("BadgeService")
local StarterGui = game:GetService("StarterGui")
local GuiService = game:GetService("GuiService")
local LocalPlayer = Players.LocalPlayer

local LIB_OK, Library = pcall(function()
	return loadstring(game:HttpGet(LIB_URL))()
end)
if not LIB_OK or not Library then
	warn("[CatchRabbit] UI library load failed: " .. tostring(Library))
	return
end

local Kawai
pcall(function()
	local source = game:HttpGet(KAWAI_URL, true)
	local func = loadstring(source)
	if func then Kawai = func() end
end)

local RUN_ID = (getgenv().RabbitRunID or 0) + 1
getgenv().RabbitRunID = RUN_ID
getgenv().FarmKillAll = true
getgenv().LanternFarm = false
getgenv().FarmGen = (getgenv().FarmGen or 0) + 1
getgenv().WantLantern = false
getgenv().WantTeam = false
getgenv().WantLotus = false
getgenv().WantCoin = false
getgenv().WantBuy = false
if getgenv().LanternFarmStop then pcall(getgenv().LanternFarmStop) end
task.delay(1, function()
	getgenv().FarmKillAll = false
end)

local State = { on = {} :: { [string]: boolean }, gen = {} :: { [string]: number } }

--!mv:omit
local function alive(name, gen)
	return getgenv().RabbitRunID == RUN_ID and State.on[name] == true and State.gen[name] == gen
end

local apply

--!mv:omit
local function getChar()
	local char = LocalPlayer.Character
	if char and char.Parent and char:FindFirstChild("HumanoidRootPart") then
		return char
	end
	local waited = 0
	while waited < 5 do
		task.wait(0.1)
		waited += 0.1
		char = LocalPlayer.Character
		if char and char.Parent and char:FindFirstChild("HumanoidRootPart") then
			return char
		end
	end
	return char
end

--!mv:omit
local function getHRP()
	local char = getChar()
	return char and char:FindFirstChild("HumanoidRootPart") or nil
end

--!mv:omit
local function teleportTo(hrp, pos, offsetY)
	if not (hrp and pos) then return end
	hrp.AssemblyLinearVelocity = Vector3.zero
	hrp.AssemblyAngularVelocity = Vector3.zero
	hrp.CFrame = CFrame.new(pos + Vector3.new(0, offsetY or 0, 0))
	hrp.AssemblyLinearVelocity = Vector3.zero
	hrp.AssemblyAngularVelocity = Vector3.zero
end

--!mv:omit
local function touchPart(hrp, part)
	if not (hrp and part and part:IsA("BasePart")) then return end
	pcall(function()
		firetouchinterest(hrp, part, 0)
		task.wait(0.03)
		firetouchinterest(hrp, part, 1)
	end)
end

local function touchTree(hrp, part)
	touchPart(hrp, part)
	for _, child in ipairs(part:GetChildren()) do
		if child:IsA("BasePart") then
			touchPart(hrp, child)
		end
	end
end

local function deliverTo(hrp, endline)
	if not (hrp and endline) then return end
	teleportTo(hrp, endline.Position, 8)
	task.wait(0.2)
	touchTree(hrp, endline)
	task.wait(0.6)
end

--!mv:omit
local function pivotPos(object)
	local ok, pivot = pcall(function() return object:GetPivot() end)
	if ok then return pivot.Position end
	return nil
end

--!mv:omit
local function prop(name, default)
	local folder = LocalPlayer:FindFirstChild("Property")
	local value = folder and folder:FindFirstChild(name)
	if value and value.Value ~= nil then return value.Value end
	return default
end

--!mv:omit
local function coinCount()
	local value = prop("Coin")
	if type(value) == "number" then return value end
	local ok, text = pcall(function()
		return LocalPlayer.PlayerGui.System.CashFrame.CoinsFrame.Label.Text
	end)
	if ok then return tonumber(text) or 0 end
	return 0
end

--!mv:omit
local function hasTool(name)
	local char = LocalPlayer.Character
	return char ~= nil and char:FindFirstChild(name) ~= nil
end

--!mv:omit
local function hasRabbit()
	return hasTool("WhiteRabbit") or hasTool("GoldenRabbit")
end

local function pickRabbit(folder)
	local kids = folder:GetChildren()
	for _, child in ipairs(kids) do
		if string.find(string.lower(child.Name), "gold") then return child end
	end
	return kids[1]
end

local function ensureWeapon(hrp)
	local char = LocalPlayer.Character
	local weapon = char and char:FindFirstChild("Weapon")
	if weapon then return weapon end
	local backpack = LocalPlayer:FindFirstChild("Backpack")
	weapon = backpack and backpack:FindFirstChild("Weapon")
	if weapon then
		local humanoid = char and char:FindFirstChildOfClass("Humanoid")
		if humanoid then pcall(function() humanoid:EquipTool(weapon) end) end
		task.wait(0.2)
		char = LocalPlayer.Character
		return (char and char:FindFirstChild("Weapon")) or weapon
	end
	local areaPart = workspace:FindFirstChild("AreaPart")
	local pad = areaPart and areaPart:FindFirstChild("Game1")
	for _ = 1, 3 do
		char = LocalPlayer.Character
		weapon = char and char:FindFirstChild("Weapon")
		if weapon then return weapon end
		if pad and pad:IsA("BasePart") and hrp then
			teleportTo(hrp, pad.Position, 6)
			task.wait(0.6)
			touchPart(hrp, pad)
			task.wait(0.8)
		else
			task.wait(0.6)
		end
	end
	char = LocalPlayer.Character
	weapon = char and char:FindFirstChild("Weapon")
	if weapon then return weapon end
	backpack = LocalPlayer:FindFirstChild("Backpack")
	return backpack and backpack:FindFirstChild("Weapon") or nil
end

local function shotRemote(weapon)
	if not weapon then return nil end
	return weapon:FindFirstChild("RocketDamageEvent") or weapon:FindFirstChild("FireEvent")
end

local function flyingLanternsLowFirst()
	local out = {}
	local folder = workspace:FindFirstChild("Game1DebisFolder")
	if folder then
		for _, child in ipairs(folder:GetChildren()) do
			local pos = pivotPos(child)
			if pos and pos.Y > 30 then
				table.insert(out, { model = child, pos = pos })
			end
		end
		table.sort(out, function(a, b) return a.pos.Y < b.pos.Y end)
	end
	return out
end

local AREAS = {
	lantern = { c = Vector3.new(620, 20, -40), r = 130, entry = Vector3.new(630, 20, -60) },
	lotus = { c = Vector3.new(250, 20, -617), r = 280, entry = Vector3.new(477, 39, -617) },
	arena = { c = Vector3.new(432, 20, 314), r = 260, entry = Vector3.new(78, 16, 312) },
	lobby = { c = Vector3.new(78, 14, 312), r = 80, entry = Vector3.new(78, 16, 312) },
}

local function detectArea(pos)
	if not pos then return "unknown" end
	local p = Vector3.new(pos.X, 0, pos.Z)
	for name, area in pairs(AREAS) do
		local c = Vector3.new(area.c.X, 0, area.c.Z)
		if (p - c).Magnitude <= area.r then return name end
	end
	return "unknown"
end

local PORTAL_OF = { lantern = "Game1", team = "ReadlyGame", lotus = "Game2" }

local function enterViaPortal(name)
	local hrp = getHRP()
	if not hrp then return end
	local current = detectArea(hrp.Position)
	if current == name or (name == "team" and (current == "arena" or current == "lobby")) then return end
	local areaPart = workspace:FindFirstChild("AreaPart")
	local pad = areaPart and areaPart:FindFirstChild(PORTAL_OF[name])
	if pad and pad:IsA("BasePart") then
		teleportTo(hrp, pad.Position, 6)
		task.wait(0.6)
		touchPart(hrp, pad)
		task.wait(1.2)
	elseif AREAS[name] then
		hrp.CFrame = CFrame.new(AREAS[name].entry)
		task.wait(0.5)
	end
end

local BACK_OF = { lantern = "GameScenes1", lotus = "GameScenes2" }

local function leaveArea(name)
	task.wait(0.5)
	local hrp = getHRP()
	if not hrp then return end
	local scene = workspace:FindFirstChild(BACK_OF[name] or "")
	local back = scene and scene:FindFirstChild("Back")
	if back and back:IsA("BasePart") then
		teleportTo(hrp, back.Position, 6)
		task.wait(0.6)
		touchPart(hrp, back)
		task.wait(1.0)
	end
	local spawn = workspace:FindFirstChild("SpawnLocation")
	hrp = getHRP()
	if spawn and spawn:IsA("BasePart") and hrp then
		hrp.CFrame = CFrame.new(spawn.Position + Vector3.new(0, 5, 0))
	end
end

local function Notify(title, text, duration)
	pcall(function()
		if Kawai and Kawai.Notify then
			Kawai.Notify({
				Title = tostring(title or "CatchRabbit"),
				Desc = tostring(text or ""),
				Type = "info",
				Duration = duration or 3,
				Icon = "88708020645655",
				Color = { Color3.fromRGB(255, 105, 180), Color3.fromRGB(128, 0, 128) },
			})
		else
			StarterGui:SetCore("SendNotification", {
				Title = tostring(title or "CatchRabbit"),
				Text = tostring(text or ""),
				Duration = duration or 3,
			})
		end
	end)
end

local glowList = {}

local function ownsGlow(name)
	local backpack = LocalPlayer:FindFirstChild("MyBackpack")
	local support = backpack and backpack:FindFirstChild("Support")
	local item = support and support:FindFirstChild(name)
	return item ~= nil and item.Value ~= nil and item.Value > 0
end

local function buyGlow(name)
	local support = ReplicatedStorage:FindFirstChild("Store") and ReplicatedStorage.Store:FindFirstChild("Support")
	local buyFn = ReplicatedStorage:FindFirstChild("RemoteFunction") and ReplicatedStorage.RemoteFunction:FindFirstChild("BuyPropsFunction")
	local item = support and support:FindFirstChild(name)
	if not (item and buyFn) then return false end
	local price = item:GetAttribute("Price") or 0
	if coinCount() < price then return false end
	local ok = pcall(function() buyFn:InvokeServer(item) end)
	return ok
end

local function useGlow(name)
	local useFn = ReplicatedStorage:FindFirstChild("RemoteFunction") and ReplicatedStorage.RemoteFunction:FindFirstChild("UseToolFunction")
	if useFn then
		pcall(function() useFn:InvokeServer(name or "荧光棒1") end)
	end
end

local UGC = {
	hat = { id = 2124826953, label = "Mr. Moon Hat" },
	shirt = { id = 2124826955, label = "White Shirt" },
	pants = { id = 2124826954, label = "White Pants" },
}
local ugcOwned = { hat = false, shirt = false, pants = false }
local ugcChecking = false
local lastBadgeCheck = 0

local function refreshUGC(force)
	if ugcChecking then return end
	if not force and os.clock() - lastBadgeCheck < 10 then return end
	lastBadgeCheck = os.clock()
	ugcChecking = true
	task.spawn(function()
		for key, info in pairs(UGC) do
			local ok, owns = pcall(function()
				return BadgeService:UserHasBadgeAsync(LocalPlayer.UserId, info.id)
			end)
			if ok then ugcOwned[key] = owns and true or false end
		end
		ugcChecking = false
	end)
end

local function claimStand(standName)
	local district = workspace:FindFirstChild("ZhanShiQu")
	local stand = district and district:FindFirstChild(standName)
	local deatel = stand and stand:FindFirstChild("Deatel")
	local prompt = deatel and deatel:FindFirstChildOfClass("ProximityPrompt")
	if not (prompt and prompt.Enabled) then return false end
	local hrp = getHRP()
	if not hrp then return false end
	hrp.CFrame = deatel.CFrame + Vector3.new(0, 1.5, 2)
	task.wait(0.25)
	pcall(fireproximityprompt, prompt)
	task.wait(1.2)
	lastBadgeCheck = 0
	refreshUGC(false)
	return true
end

--!mv:cff
local function lanternLoop(gen)
	while alive("lantern", gen) do
		local ok, err = pcall(function()
			local hrp = getHRP()
			if not hrp then task.wait(0.5); return end
			local rabbitFolder = workspace:FindFirstChild("Game1RabbitFolder")
			local scenes = workspace:FindFirstChild("GameScenes1")
			local endline = scenes and scenes:FindFirstChild("EndLine")
			if not rabbitFolder or not endline then task.wait(2); return end

			if hasRabbit() then
				deliverTo(hrp, endline)
			end

			local debris = workspace:FindFirstChild("Game1DebisFolder")
			if debris then
				for _, child in ipairs(debris:GetChildren()) do
					if not alive("lantern", gen) then break end
					local prompt = child:FindFirstChildOfClass("ProximityPrompt")
					if prompt and prompt.Enabled then
						local pos = pivotPos(child)
						if pos and (pos - hrp.Position).Magnitude > 8 then
							teleportTo(hrp, pos, 5)
							task.wait(0.15)
						end
						pcall(fireproximityprompt, prompt)
					end
				end
				task.wait(0.4)
			end

			local weapon = ensureWeapon(hrp)
			local remote = shotRemote(weapon)
			if not remote then task.wait(2); return end

			local shots = 0
			for _ = 1, 60 do
				if not alive("lantern", gen) then break end
				if #rabbitFolder:GetChildren() > 0 then break end
				local list = flyingLanternsLowFirst()
				if #list == 0 then break end
				local target = list[(shots % #list) + 1]
				if target and target.model.Parent then
					teleportTo(hrp, target.pos, -10)
					remote:FireServer(CFrame.new(target.pos))
					shots += 1
					task.wait(0.1)
				else
					break
				end
			end

			local rabbit = #rabbitFolder:GetChildren() > 0 and pickRabbit(rabbitFolder) or nil
			if rabbit then
				for _ = 1, 80 do
					if not alive("lantern", gen) then break end
					if hasRabbit() then break end
					rabbit = #rabbitFolder:GetChildren() > 0 and pickRabbit(rabbitFolder) or nil
					if not rabbit then break end
					local pos = pivotPos(rabbit)
					if pos then teleportTo(hrp, pos, 4) end
					for _, part in ipairs(rabbit:GetDescendants()) do
						if part:IsA("BasePart") then
							touchPart(hrp, part)
							break
						end
					end
					task.wait()
				end
			end

			if hasTool("GoldenRabbit") then
				Notify("Catch The Rabbit", "Golden rabbit caught!", 3)
			end
			if hasRabbit() then
				deliverTo(hrp, endline)
			end
			task.wait(0.4)
		end)
		if not ok then
			warn("[CatchRabbit][Lantern] " .. tostring(err))
			task.wait(2)
		end
	end
end

local function pickBunny(folder, hrpPos)
	local best, bestGold = nil, nil
	local bestDist, bestGoldDist = math.huge, math.huge
	for _, child in ipairs(folder:GetChildren()) do
		local pos = pivotPos(child)
		if pos then
			local dist = (pos - hrpPos).Magnitude
			if string.find(string.lower(child.Name), "gold") then
				if dist < bestGoldDist then
					bestGoldDist = dist
					bestGold = child
				end
			elseif dist < bestDist then
				bestDist = dist
				best = child
			end
		end
	end
	return bestGold or best
end

local function catchBunny(hrp, model)
	local part = model and (model:FindFirstChild("HumanoidRootPart") or model:FindFirstChildWhichIsA("BasePart"))
	if not part then return false end
	teleportTo(hrp, part.Position, 2)
	task.wait(0.05)
	touchPart(hrp, part)
	local waited = 0
	while waited < 0.5 do
		if hasRabbit() then return true end
		task.wait(0.02)
		waited += 0.02
	end
	return hasRabbit()
end

--!mv:cff
local function lotusLoop(gen)
	while alive("lotus", gen) do
		local ok, err = pcall(function()
			local hrp = getHRP()
			if not hrp then task.wait(0.5); return end
			local folder = workspace:FindFirstChild("Game2DebisFolder")
			local scenes = workspace:FindFirstChild("GameScenes2")
			local endline = scenes and scenes:FindFirstChild("EndLine")
			local areaPart = workspace:FindFirstChild("AreaPart")
			local pad = areaPart and areaPart:FindFirstChild("Game2")
			if not folder or not endline then task.wait(2); return end

			if (hrp.Position - endline.Position).Magnitude > 500 and pad and pad:IsA("BasePart") then
				teleportTo(hrp, pad.Position, 2)
				task.wait(0.3)
				touchPart(hrp, pad)
				task.wait(0.8)
			end

			if hasRabbit() then
				deliverTo(hrp, endline)
			else
				local target = pickBunny(folder, hrp.Position)
				if target then
					catchBunny(hrp, target)
					if hasRabbit() then
						if hasTool("GoldenRabbit") then
							Notify("Catch The Rabbit", "Golden rabbit caught!", 3)
						end
						deliverTo(hrp, endline)
					end
				end
			end
			task.wait(0.15)
		end)
		if not ok then
			warn("[CatchRabbit][Lotus] " .. tostring(err))
			task.wait(2)
		end
	end
end

--!mv:cff
local function coinLoop(gen)
	while alive("coins", gen) do
		local ok, err = pcall(function()
			if (prop("TodayGetCoinsNum", 0) or 0) >= 100 then
				task.wait(5)
				return
			end
			local hrp = getHRP()
			local folder = workspace:FindFirstChild("CoinsFolder")
			if not (hrp and folder) then task.wait(1); return end
			for _, coin in ipairs(folder:GetChildren()) do
				if not alive("coins", gen) then break end
				if (prop("TodayGetCoinsNum", 0) or 0) >= 100 then break end
				if coin:IsA("BasePart") then
					if (coin.Position - hrp.Position).Magnitude > 8 then
						teleportTo(hrp, coin.Position, 4)
						task.wait(0.15)
					end
					touchPart(hrp, coin)
					task.wait(0.05)
				end
			end
			task.wait(1.5)
		end)
		if not ok then
			warn("[CatchRabbit][Coins] " .. tostring(err))
			task.wait(2)
		end
	end
end

--!mv:cff
local function buyLoop(gen)
	while alive("buy", gen) do
		local ok, err = pcall(function()
			local support = ReplicatedStorage:FindFirstChild("Store") and ReplicatedStorage.Store:FindFirstChild("Support")
			local buyFn = ReplicatedStorage:FindFirstChild("RemoteFunction") and ReplicatedStorage.RemoteFunction:FindFirstChild("BuyPropsFunction")
			if not (support and buyFn) then task.wait(2); return end
			for _, name in ipairs(glowList) do
				if not alive("buy", gen) then return end
				if not ownsGlow(name) then
					local item = support:FindFirstChild(name)
					local price = item and item:GetAttribute("Price") or 0
					if item and coinCount() >= price then
						pcall(function() buyFn:InvokeServer(item) end)
						task.wait(0.6)
					end
				end
			end
			local quest3 = LocalPlayer:FindFirstChild("Quests") and LocalPlayer.Quests:FindFirstChild("Quests3")
			local needsUse = quest3 and not quest3:GetAttribute("Completed") and (quest3:GetAttribute("Progress") or 0) < (quest3:GetAttribute("Target") or 1)
			if needsUse and #glowList > 0 then
				useGlow(glowList[1])
			end
			task.wait(2)
		end)
		if not ok then
			warn("[CatchRabbit][Shop] " .. tostring(err))
			task.wait(2)
		end
	end
end

local claimCooldown = {}
local claimDone = {}
local autoStatus = "off"

local function questBox()
	local pg = LocalPlayer:FindFirstChild("PlayerGui")
	local list = pg and pg:FindFirstChild("QuestsList")
	local frame = list and list:FindFirstChild("Frame")
	return frame and frame:FindFirstChild("SelectionBox")
end

--!mv:cff
local function claimReadyQuests()
	local claimFn = ReplicatedStorage:FindFirstChild("RemoteFunction") and ReplicatedStorage.RemoteFunction:FindFirstChild("Woyaowanchengrenwu")
	local quests = LocalPlayer:FindFirstChild("Quests")
	if not (claimFn and quests) then return 0 end
	local box = questBox()
	local claimed = 0
	local now = os.clock()
	for _, quest in ipairs(quests:GetChildren()) do
		local name = quest.Name
		local progress = quest:GetAttribute("Progress") or 0
		local target = quest:GetAttribute("Target") or math.huge
		local row = box and box:FindFirstChild(name)
		local btn = row and row:FindFirstChild("ClaimBtn")
		if progress < target then claimDone[name] = nil end
		if target <= progress and btn and btn.Visible and not claimDone[name] and (claimCooldown[name] or 0) <= now then
			local ok, result = pcall(function() return claimFn:InvokeServer(name) end)
			if ok and result then
				claimed += 1
				claimDone[name] = true
				claimCooldown[name] = now + 5
				row:Destroy()
			else
				claimCooldown[name] = now + 15
			end
			task.wait(0.4)
		end
	end
	if claimed > 0 then
		lastBadgeCheck = 0
		refreshUGC(true)
	end
	return claimed
end

local QUEST_ACTION = {
	Quests1 = "lantern",
	Quests2 = "lotus",
	Quests3 = "glow",
	Quests5 = "team",
	Quests7 = "time",
}
local ACTION_ORDER = { lantern = 1, lotus = 1, glow = 1, team = 2, time = 3 }

local function questAction(quest)
	local known = QUEST_ACTION[quest.Name]
	if known then return known end
	local work = tostring(quest:GetAttribute("Work") or "")
	if string.find(work, "荧光棒") then return "glow" end
	if string.find(work, "团队") then return "team" end
	if string.find(work, "在线") then return "time" end
	if string.find(work, "荷花") then return "lotus" end
	if string.find(work, "宫灯") then return "lantern" end
	return nil
end

local function nextWorkQuest()
	local quests = LocalPlayer:FindFirstChild("Quests")
	if not quests then return nil end
	local best, bestRank, bestLay = nil, math.huge, math.huge
	for _, quest in ipairs(quests:GetChildren()) do
		if quest:GetAttribute("Completed") ~= true then
			local progress = quest:GetAttribute("Progress") or 0
			local target = quest:GetAttribute("Target") or 0
			if progress < target then
				local rank = ACTION_ORDER[questAction(quest)] or 4
				local lay = quest:GetAttribute("Lay") or 99
				if rank < bestRank or (rank == bestRank and lay < bestLay) then
					best, bestRank, bestLay = quest, rank, lay
				end
			end
		end
	end
	return best
end

local function questNotDone(quest)
	if not quest or not quest.Parent then return false end
	if quest:GetAttribute("Completed") == true then return false end
	local progress = quest:GetAttribute("Progress") or 0
	local target = quest:GetAttribute("Target") or 0
	return progress < target
end

--!mv:cff
local function autoQuestLoop(gen)
	while alive("autoquest", gen) do
		local ok, err = pcall(function()
			local claims = claimReadyQuests()
			if claims > 0 then
				autoStatus = "claimed " .. claims
				task.wait(0.5)
			end
			refreshUGC(false)
			local score = prop("TotalGameScore", 0) or 0
			local friendScore = prop("TotalFriendScore", 0) or 0
			local friendValue = LocalPlayer:FindFirstChild("friendsNum")
			local friendCount = friendValue and friendValue.Value or 0
			if not ugcOwned.shirt and score >= 450 then
				claimStand("ZhanShiTai04")
			end
			if not ugcOwned.pants and friendScore >= 100 and friendCount >= 1 then
				claimStand("ZhanShiTai05")
			end
			local quest = nextWorkQuest()
			if not quest then
				autoStatus = "idle - all quests done"
				task.wait(5)
				return
			end
			local action = questAction(quest)
			if action == "lantern" or action == "lotus" then
				autoStatus = "doing " .. action .. " (" .. quest.Name .. ")"
				if not State.on[action] then apply(action, true, true) end
				local started = os.clock()
				while alive("autoquest", gen) and questNotDone(quest) and os.clock() - started < 300 do
					task.wait(1)
				end
				if State.on[action] then apply(action, false, true) end
			elseif action == "glow" then
				autoStatus = "doing glow (" .. quest.Name .. ")"
				local item = "荧光棒1"
				local started = os.clock()
				while alive("autoquest", gen) and questNotDone(quest) and os.clock() - started < 30 do
					if not ownsGlow(item) then
						buyGlow(item)
					else
						useGlow(item)
					end
					task.wait(1.5)
				end
			elseif action == "team" then
				autoStatus = "doing team (" .. quest.Name .. ")"
				if not State.on.team then apply("team", true, true) end
				local started = os.clock()
				while alive("autoquest", gen) and questNotDone(quest) and os.clock() - started < 600 do
					task.wait(2)
				end
				if State.on.team then apply("team", false, true) end
			elseif action == "time" then
				autoStatus = "waiting for playtime (" .. quest.Name .. ")"
				task.wait(10)
			else
				autoStatus = "unsupported work (" .. quest.Name .. ")"
				task.wait(10)
			end
			autoStatus = "checking"
			claimReadyQuests()
			task.wait(1)
		end)
		if not ok then
			autoStatus = "error"
			warn("[CatchRabbit][AutoQuest] " .. tostring(err))
			task.wait(2)
		end
	end
	autoStatus = "off"
end

--!mv:cff
local function questLoop(gen)
	while alive("quests", gen) do
		local ok, err = pcall(function()
			claimReadyQuests()
			task.wait(2)
		end)
		if not ok then
			warn("[CatchRabbit][Quests] " .. tostring(err))
			task.wait(2)
		end
	end
end

--!mv:cff
local function ugcLoop(gen)
	while alive("ugc", gen) do
		local ok, err = pcall(function()
			refreshUGC(false)
			local score = prop("TotalGameScore", 0) or 0
			local friendScore = prop("TotalFriendScore", 0) or 0
			local friendValue = LocalPlayer:FindFirstChild("friendsNum")
			local friendCount = friendValue and friendValue.Value or 0
			if not ugcOwned.shirt and score >= 450 then
				claimStand("ZhanShiTai04")
			end
			if not ugcOwned.pants and friendScore >= 100 and friendCount >= 1 then
				claimStand("ZhanShiTai05")
			end
			task.wait(3)
		end)
		if not ok then
			warn("[CatchRabbit][UGC] " .. tostring(err))
			task.wait(2)
		end
	end
end

local CIRCLES = {
	Red = Vector3.new(308.8, 26.2, 521.4),
	Blue = Vector3.new(670.3, 26.4, 330.2),
	Purple = Vector3.new(318.2, 26.5, 92.9),
}
local ARENA_CENTER = Vector3.new(432, 20, 314)
local ARENA_RADIUS = 260

local function myCircle()
	local team = LocalPlayer.Team and LocalPlayer.Team.Name
	if team and CIRCLES[team] then return CIRCLES[team] end
	local scenes = workspace:FindFirstChild("GameScenes")
	local folder = scenes and scenes:FindFirstChild("EndLine")
	local hrp = getHRP()
	if folder and hrp then
		local best, bestDist = nil, math.huge
		for _, child in ipairs(folder:GetChildren()) do
			if child:IsA("BasePart") then
				local dist = (child.Position - hrp.Position).Magnitude
				if dist < bestDist then
					bestDist = dist
					best = child.Position
				end
			end
		end
		return best
	end
	return nil
end

local function wildRabbitsSorted(hrpPos)
	local function contested(pos)
		for _, player in ipairs(Players:GetPlayers()) do
			if player ~= LocalPlayer and player.Character then
				local hrp = player.Character:FindFirstChild("HumanoidRootPart")
				if hrp and (hrp.Position - pos).Magnitude < 14 then return true end
			end
		end
		return false
	end
	local safe, risky = {}, {}
	for _, object in ipairs(workspace:GetDescendants()) do
		if object:IsA("Model") and (object.Name == "WhiteRabbit" or object.Name == "GoldenRabbit") then
			local pos = pivotPos(object)
			if pos and (pos - ARENA_CENTER).Magnitude <= ARENA_RADIUS then
				local entry = {
					m = object,
					d = (pos - hrpPos).Magnitude,
					gold = string.find(string.lower(object.Name), "gold") ~= nil,
				}
				if contested(pos) then
					table.insert(risky, entry)
				else
					table.insert(safe, entry)
				end
			end
		end
	end
	local function rank(a, b)
		if a.gold ~= b.gold then return a.gold end
		return a.d < b.d
	end
	table.sort(safe, rank)
	table.sort(risky, rank)
	for _, entry in ipairs(risky) do
		table.insert(safe, entry)
	end
	return safe
end

local function nearestWildRabbit(hrpPos)
	local sorted = wildRabbitsSorted(hrpPos)
	return sorted[1] and sorted[1].m or nil
end

local function touchRabbitOnce(hrp, model, reps)
	for _, part in ipairs(model:GetDescendants()) do
		if part:IsA("BasePart") then
			pcall(function()
				for _ = 1, reps or 1 do
					firetouchinterest(hrp, part, 0)
					firetouchinterest(hrp, part, 1)
				end
			end)
			break
		end
	end
end

--!mv:cff
local function teamLoop(gen)
	local delivered = 0
	local hadTeam = false
	while alive("team", gen) do
		local ok, err = pcall(function()
			local hrp = getHRP()
			if not hrp then task.wait(0.5); return end
			local hasTeam = LocalPlayer.Team ~= nil and CIRCLES[LocalPlayer.Team.Name] ~= nil
			if not hasTeam then
				local areaPart = workspace:FindFirstChild("AreaPart")
				local pad = areaPart and areaPart:FindFirstChild("ReadlyGame")
				if pad and pad:IsA("BasePart") then
					if (hrp.Position - pad.Position).Magnitude > 6 then
						teleportTo(hrp, pad.Position, 4)
						task.wait(0.5)
					end
					pcall(function() firetouchinterest(hrp, pad, 0) end)
				end
				task.wait(1.5)
				return
			end
			if not hadTeam then
				hadTeam = true
				Notify("Team Game", (LocalPlayer.Team and LocalPlayer.Team.Name or "") .. " team assigned - delivering rabbits.", 4)
			end
			if hasRabbit() then
				local golden = hasTool("GoldenRabbit")
				local circle = myCircle()
				if not circle then task.wait(1); return end
				teleportTo(hrp, circle, 8)
				task.wait(0.2)
				local scenes = workspace:FindFirstChild("GameScenes")
				local folder = scenes and scenes:FindFirstChild("EndLine")
				if folder then
					for _, child in ipairs(folder:GetChildren()) do
						if child:IsA("BasePart") and (child.Position - circle).Magnitude < 8 then
							touchPart(hrp, child)
							for _, sub in ipairs(child:GetChildren()) do
								if sub:IsA("BasePart") then touchPart(hrp, sub) end
							end
						end
					end
				end
				task.wait(0.6)
				if not hasRabbit() then
					delivered += 1
					if golden then
						Notify("Team Game", "Golden rabbit delivered! Total: " .. delivered, 4)
					else
						Notify("Team Game", "Rabbit delivered! Total: " .. delivered, 2)
					end
				end
			else
				local bunny = nearestWildRabbit(hrp.Position)
				if not bunny then task.wait(1); return end
				for tick = 1, 120 do
					if not alive("team", gen) then break end
					if hasRabbit() then break end
					if tick % 30 == 1 or not bunny.Parent then
						bunny = nearestWildRabbit(hrp.Position)
					end
					if not bunny then break end
					local pos = pivotPos(bunny)
					if pos then teleportTo(hrp, pos, 4) end
					touchRabbitOnce(hrp, bunny, 3)
					if tick % 10 == 0 then
						local all = wildRabbitsSorted(hrp.Position)
						local count = 0
						for _, entry in ipairs(all) do
							if entry.m ~= bunny and entry.m.Parent then
								touchRabbitOnce(hrp, entry.m, 1)
								count += 1
								if count >= 4 then break end
							end
						end
					end
					task.wait()
				end
			end
		end)
		if not ok then
			warn("[CatchRabbit][Team] " .. tostring(err))
			task.wait(2)
		end
	end
end

local antiAfkConn = nil

local function setAntiAfk(on)
	if on and not antiAfkConn then
		antiAfkConn = LocalPlayer.Idled:Connect(function()
			if not State.on.antiAfk then return end
			pcall(function()
				VirtualUser:CaptureController()
				VirtualUser:ClickButton2(Vector2.new(0, 0))
			end)
		end)
	elseif not on and antiAfkConn then
		antiAfkConn:Disconnect()
		antiAfkConn = nil
	end
end

local antiFlingConn = nil

local function setAntiFling(on)
	if on and not antiFlingConn then
		local acc = 0
		antiFlingConn = RunService.Stepped:Connect(function(_, dt)
			acc += dt
			if acc < 0.25 then return end
			acc = 0
			if not State.on.antiFling then return end
			for _, player in ipairs(Players:GetPlayers()) do
				if player ~= LocalPlayer and player.Character then
					for _, part in ipairs(player.Character:GetDescendants()) do
						if part:IsA("BasePart") then
							part.CanCollide = false
						end
					end
				end
			end
		end)
	elseif not on and antiFlingConn then
		antiFlingConn:Disconnect()
		antiFlingConn = nil
	end
end

local antiPauseThread = nil

local function setAntiPause(on)
	if on and not antiPauseThread then
		antiPauseThread = task.spawn(function()
			while State.on.antiPause and getgenv().RabbitRunID == RUN_ID do
				pcall(function()
					GuiService:SetGameplayPausedNotificationEnabled(false)
					LocalPlayer.GameplayPaused = false
				end)
				task.wait(0.1)
			end
			antiPauseThread = nil
		end)
	elseif not on and antiPauseThread then
		task.cancel(antiPauseThread)
		antiPauseThread = nil
	end
end

local LoopHandlers = {
	lantern = lanternLoop,
	team = teamLoop,
	lotus = lotusLoop,
	coins = coinLoop,
	buy = buyLoop,
	quests = questLoop,
	autoquest = autoQuestLoop,
	ugc = ugcLoop,
}
local AntiStart = { antiAfk = setAntiAfk, antiFling = setAntiFling, antiPause = setAntiPause }
local FARM = { lantern = true, team = true, lotus = true, coins = true }
local ALL_NAMES = { "lantern", "team", "lotus", "coins", "buy", "quests", "autoquest", "ugc", "antiAfk", "antiFling", "antiPause" }
local toggleRefs = {}

--!mv:omit
local function setToggleState(name, value)
	local ref = toggleRefs[name]
	if ref then pcall(function() ref:Set(value) end) end
end

local function stopFeature(name, updateUI)
	State.on[name] = false
	State.gen[name] = (State.gen[name] or 0) + 1
	if AntiStart[name] then AntiStart[name](false) end
	if updateUI then setToggleState(name, false) end
end

apply = function(name, value, updateUI)
	value = value and true or false
	if value then
		if FARM[name] then
			for other in pairs(FARM) do
				if other ~= name and State.on[other] then
					stopFeature(other, true)
				end
			end
		end
		if State.on[name] then
			if updateUI then setToggleState(name, true) end
			return
		end
		State.on[name] = true
		State.gen[name] = (State.gen[name] or 0) + 1
		local gen = State.gen[name]
		if AntiStart[name] then AntiStart[name](true) end
		if LoopHandlers[name] then task.spawn(LoopHandlers[name], gen) end
		if name == "team" then
			task.spawn(function() pcall(enterViaPortal, "team") end)
		elseif name == "lantern" or name == "lotus" then
			task.spawn(function()
				local hrp = getHRP()
				if hrp then hrp.CFrame = CFrame.new(AREAS[name].entry) end
			end)
		end
		if updateUI then setToggleState(name, true) end
	else
		stopFeature(name, updateUI)
	end
end

local Cfg = Library:CreateConfig("455Hub", "catch_rabbit.json")

local Win1 = Library:CreateWindow("Catch The Rabbit", "zap")
local Win2 = Library:CreateWindow("Quests & Rewards", "trophy")
local Win3 = Library:CreateWindow("Status & UGC", "activity")

Win1:Section("Auto Farm")

toggleRefs.lantern = Win1:Toggle("Auto Lantern Shooting", false, function(value)
	apply("lantern", value, true)
	Cfg:Save()
end, "zap")

toggleRefs.team = Win1:Toggle("Auto Win Team Game", false, function(value)
	apply("team", value, true)
	Cfg:Save()
end, "trophy")

toggleRefs.lotus = Win1:Toggle("Auto Lotus Pond", false, function(value)
	apply("lotus", value, true)
	Cfg:Save()
end, "flower")

toggleRefs.coins = Win1:Toggle("Auto Collect Coins", false, function(value)
	apply("coins", value, true)
	Cfg:Save()
end, "coins")

Win1:Button("Stop All Farming", function()
	for _, name in ipairs(ALL_NAMES) do
		stopFeature(name, true)
	end
end, "log-out")

Win1:Section("Shop")

local glowDrop = Win1:Dropdown("Glow Stick", { "荧光棒1", "荧光棒2", "荧光棒3" }, function(list)
	glowList = list or {}
end, "shopping-bag", true, 3)

toggleRefs.buy = Win1:Toggle("Auto Buy Glow Stick", false, function(value)
	apply("buy", value, true)
	Cfg:Save()
end, "shopping-cart")

Win1:Button("Complete Glowstick Quest", function()
	task.spawn(function()
		if not ownsGlow("荧光棒1") then
			buyGlow("荧光棒1")
			task.wait(0.8)
		end
		useGlow("荧光棒1")
		Notify("Glowstick", "Bought and used 荧光棒1 for Quest 3.", 4)
	end)
end, "zap")

Win1:Section("Anti")

toggleRefs.antiAfk = Win1:Toggle("Anti AFK", false, function(value)
	apply("antiAfk", value, true)
	Cfg:Save()
end, "shield")

toggleRefs.antiFling = Win1:Toggle("Anti Fling", false, function(value)
	apply("antiFling", value, true)
	Cfg:Save()
end, "wind")

toggleRefs.antiPause = Win1:Toggle("Anti Gameplay Pause", false, function(value)
	apply("antiPause", value, true)
	Cfg:Save()
end, "play")

Win3:Section("Status")

local lblCoins = Win3:Label("Coins: ...")
local lblScore = Win3:Label("Score: ...")
local lblFriend = Win3:Label("Friend score: ...")
local lblHat = Win3:Label("Mr. Moon Hat: ...")
local lblHatReq = Win3:Label("Hat req: 600s online")
local lblShirt = Win3:Label("White Shirt: ...")
local lblShirtReq = Win3:Label("Shirt req: 450 score")
local lblPants = Win3:Label("White Pants: ...")
local lblPantsReq = Win3:Label("Pants req: 1 friend + 100 score")
local lblQuests = Win3:Label("Quests: ...")

local function hatRequirement()
	local quests = LocalPlayer:FindFirstChild("Quests")
	local quest = quests and quests:FindFirstChild("Quests7")
	local progress = quest and (quest:GetAttribute("Progress") or 0) or 0
	local target = quest and (quest:GetAttribute("Target") or 600) or 600
	if ugcOwned.hat then return "req done - OWNED" end
	if (quest and quest:GetAttribute("Completed") == true) or progress >= target then
		return "req met - claim Quests7"
	end
	return string.format("req %ds online (%ds/%ds)", target, progress, target)
end

local function shirtRequirement(score)
	if ugcOwned.shirt then return "req done - OWNED" end
	if score >= 450 then return "req met - claim stand 04" end
	return string.format("req 450 score (%d/450)", score)
end

local function pantsRequirement(friendScore, friendCount)
	if ugcOwned.pants then return "req done - OWNED" end
	if friendCount < 1 then
		return string.format("req 1 friend in server + 100 score (%d/100)", friendScore)
	end
	if friendScore >= 100 then return "req met - claim stand 05" end
	return string.format("req 100 friend score (%d/100, 1 friend in server)", friendScore)
end

Win2:Section("Auto Claim")

toggleRefs.autoquest = Win2:Toggle("Auto Do Quests", false, function(value)
	apply("autoquest", value, true)
	Cfg:Save()
end, "zap")

local lblAuto = Win2:Label("Auto Do: off")

toggleRefs.quests = Win2:Toggle("Auto Claim Quests", false, function(value)
	apply("quests", value, true)
	Cfg:Save()
end, "trophy")

toggleRefs.ugc = Win2:Toggle("Auto Claim Free UGC", false, function(value)
	apply("ugc", value, true)
	Cfg:Save()
end, "gift")

Win2:Button("Refresh Status", function()
	refreshUGC(true)
end, "shield")

Win2:Button("Claim Quests Now", function()
	local claimed = claimReadyQuests()
	if claimed > 0 then
		Notify("Quests", "Claimed " .. claimed .. " quest reward(s).", 4)
	else
		Notify("Quests", "No quests are ready to claim yet.", 4)
	end
end, "trophy")

Win3:Section("Config")

Win3:Button("Save Config", function()
	Cfg:Save()
	Notify("Config", "Saved to 455Hub/catch_rabbit.json", 3)
end, "log-out")

Win3:Button("Load Config", function()
	Cfg:Load()
	for name, ref in pairs(toggleRefs) do
		local ok, value = pcall(function() return ref:Get() end)
		if ok then apply(name, value, true) end
	end
	local ok, list = pcall(function() return glowDrop:Get() end)
	if ok and type(list) == "table" then glowList = list end
	Notify("Config", "Loaded from 455Hub/catch_rabbit.json", 3)
end, "log-out")

Win3:Button("Copy Discord Invite", function()
	pcall(function() setclipboard(DISCORD_LINK) end)
	Notify("Discord", "Invite copied: " .. DISCORD_LINK, 4)
end, "log-out")

Win3:Section("Area")

Win3:Button("Leave Area (Lotus / Lantern)", function()
	for _, name in ipairs(ALL_NAMES) do
		stopFeature(name, true)
	end
	local hrp = getHRP()
	local current = hrp and detectArea(hrp.Position) or "unknown"
	if current == "lantern" or current == "lotus" then
		task.spawn(function() pcall(leaveArea, current) end)
	end
end, "log-out")

task.spawn(function()
	while getgenv().RabbitRunID == RUN_ID do
		pcall(function()
			local coins = prop("Coin", 0) or 0
			local today = prop("TodayGetCoinsNum", 0) or 0
			local score = prop("TotalGameScore", 0) or 0
			local friendScore = prop("TotalFriendScore", 0) or 0
			local friendsValue = LocalPlayer:FindFirstChild("friendsNum")
			local friendCount = friendsValue and friendsValue.Value or 0
			lblCoins:Set(string.format("Coins: %d (today %d/100)", coins, today))
			lblScore:Set(string.format("Score: %d / 450", score))
			lblFriend:Set(string.format("Friend score: %d / 100 (%d online)", friendScore, friendCount))
			refreshUGC(false)
			lblHat:Set("Mr. Moon Hat: " .. (ugcOwned.hat and "OWNED" or "LOCKED"))
			lblHatReq:Set(hatRequirement())
			lblShirt:Set("White Shirt: " .. (ugcOwned.shirt and "OWNED" or "LOCKED"))
			lblShirtReq:Set(shirtRequirement(score))
			lblPants:Set("White Pants: " .. (ugcOwned.pants and "OWNED" or "LOCKED"))
			lblPantsReq:Set(pantsRequirement(friendScore, friendCount))
			local completed, total = 0, 0
			local quests = LocalPlayer:FindFirstChild("Quests")
			if quests then
				for _, quest in ipairs(quests:GetChildren()) do
					total += 1
					if quest:GetAttribute("Completed") then completed += 1 end
				end
			end
			lblQuests:Set(string.format("Quests: %d / %d completed", completed, total))
			lblAuto:Set("Auto Do: " .. autoStatus)
		end)
		task.wait(1)
	end
end)

for name, ref in pairs(toggleRefs) do
	Cfg:Register(name, ref, false)
end
Cfg:Register("Glow Stick", glowDrop, {})
Cfg:Load()
for name, ref in pairs(toggleRefs) do
	local ok, value = pcall(function() return ref:Get() end)
	if ok and value then apply(name, true, true) end
end
local okGlow, savedGlow = pcall(function() return glowDrop:Get() end)
if okGlow and type(savedGlow) == "table" then glowList = savedGlow end

if getgenv().RabbitChatConn then
	pcall(function() getgenv().RabbitChatConn:Disconnect() end)
end
getgenv().RabbitChatConn = LocalPlayer.Chatted:Connect(function(message)
	message = string.lower(tostring(message))
	if message == "/lantern" then
		apply("lantern", true, true)
	elseif message == "/team" then
		apply("team", true, true)
	elseif message == "/lotus" then
		apply("lotus", true, true)
	elseif message == "/coins" then
		apply("coins", true, true)
	elseif message == "/quest" then
		apply("autoquest", not State.on.autoquest, true)
	elseif message == "/stop" then
		for _, name in ipairs(ALL_NAMES) do
			stopFeature(name, true)
		end
	end
end)

getgenv().CatchRabbit = {
	Apply = apply,
	Stop = stopFeature,
	State = State,
	ClaimQuests = claimReadyQuests,
	Notify = Notify,
	StopAll = function()
		for _, name in ipairs(ALL_NAMES) do
			stopFeature(name, true)
		end
	end,
}

Library:Start()
