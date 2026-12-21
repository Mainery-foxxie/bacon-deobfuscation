local __TRACE = {}
local __NTRACE = 0


local __STREAMING = false
local __MAXTRACE = 20000
local __BUDGET = 400000
local __INVALID = {}
local __HALT = "__MOCK_HALT__"
local function __ishalt(e)
	return e == __HALT or (type(e) == "string" and string.find(e, "__MOCK_HALT__", 1, true) ~= nil)
end

local __realprint = print
local __realtostring = tostring


local __tsids = setmetatable({}, {__mode = "k"})
local __nexttsid = 0
local function __rawtostring(v)
	local s = __realtostring(v)
	local t = type(v)
	if t == "table" or t == "function" or t == "thread" or t == "userdata" then
		local kind = string.match(s, "^(%a+): 0x%x+$")
		if kind then
			local i = __tsids[v]
			if not i then
				__nexttsid += 1
				i = __nexttsid
				__tsids[v] = i
			end
			return string.format("%s: 0x%08x", kind, i)
		end
	end
	return s
end
local __type = type
local __select = select
local __pairs = pairs
local __next = next
local __concat = table.concat
local __format = string.format
local __sort = table.sort
local __error = error
local __pcall = pcall
local __newproxy = newproxy
local __getmt = getmetatable

local __ids = setmetatable({}, {__mode = "k"})
local __nextid = 0
local __idtx = nil
local function __idof(v)
	local i = __ids[v]
	if not i then
		__nextid += 1
		i = __nextid
		__ids[v] = i
		if __idtx then __idtx[#__idtx + 1] = v end
	end
	return i
end

local __ordids = setmetatable({}, {__mode = "k"})
local __nextord = 0
local function __ordof(v)
	local i = __ordids[v]
	if not i then
		__nextord += 1
		i = __nextord
		__ordids[v] = i
	end
	return i
end

local __instseq = 0

local __proxyinfo = setmetatable({}, {__mode = "k"})

local function __render(v, depth)
	depth = depth or 0
	local t = __type(v)
	if t == "string" then
		if #v > 200 then
			return __format("%q", v:sub(1, 200)) .. "..(" .. #v .. ")"
		end
		return __format("%q", v)
	elseif t == "number" then
		if v ~= v then return "nan" end
		if v == math.floor(v) and math.abs(v) < 1e15 then return __format("%d", v) end
		return __format("%.10g", v)
	elseif t == "boolean" or t == "nil" then
		return __rawtostring(v)
	elseif t == "userdata" then
		local info = __proxyinfo[v]
		if info then return "<" .. info.path .. ">" end
		return "<userdata#" .. __idof(v) .. ">"
	elseif t == "table" then
		local info = __proxyinfo[v]
		if info then return "<" .. info.path .. ">" end
		if depth > 1 then return "{table#" .. __idof(v) .. "}" end
		local keys = {}
		for k in __pairs(v) do keys[#keys + 1] = k end
		if #keys > 30 then return "{table#" .. __idof(v) .. " n=" .. #keys .. "}" end
		__sort(keys, function(a, b)
			local ta, tb = __type(a), __type(b)
			if ta ~= tb then return ta < tb end
			if ta == "number" or ta == "string" then return a < b end
			return __rawtostring(a) < __rawtostring(b)
		end)
		local parts = {}
		for _, k in ipairs(keys) do
			parts[#parts + 1] = __render(k, depth + 1) .. "=" .. __render(v[k], depth + 1)
		end
		return "{" .. __concat(parts, ",") .. "}"
	elseif t == "function" then
		return "<function#" .. __idof(v) .. ">"
	elseif t == "thread" then
		return "<thread#" .. __idof(v) .. ">"
	end
	return "<" .. t .. ">"
end

local __CAPPED = false


local __PUREQ = {FindFirstChild = true, FindFirstChildOfClass = true, FindFirstChildWhichIsA = true,
	FindFirstAncestor = true, FindFirstAncestorOfClass = true, FindFirstAncestorWhichIsA = true,
	WaitForChild = true, GetService = true, IsA = true, GetChildren = true, GetDescendants = true,
	GetPlayers = true, GetAttribute = true, GetMouse = true, IsLoaded = true, IsDescendantOf = true,
	IsAncestorOf = true, GetFullName = true}
local __seenreads = {}
local __SAFEREADS = {}
for _, pk in ipairs({{"game.Players", "LocalPlayer"}, {"game", "JobId"}, {"game", "PlaceId"}, {"game", "GameId"},
	{"game", "CreatorId"}, {"game", "PlaceVersion"}, {"game.UserInputService", "TouchEnabled"},
	{"game.UserInputService", "KeyboardEnabled"}, {"game.UserInputService", "MouseEnabled"},
	{"game.UserInputService", "GamepadEnabled"}, {"game.Workspace", "CurrentCamera"},
	{"game.RunService", "RenderStepped"}, {"game.RunService", "Heartbeat"}, {"game.RunService", "Stepped"},
	{"game.Players.LocalPlayer", "Name"}, {"game.Players.LocalPlayer", "DisplayName"},
	{"game.Players.LocalPlayer", "UserId"}}) do
	__SAFEREADS['"' .. pk[1] .. '" "' .. pk[2] .. '"'] = true
end
local __KNOWN_SERVICES = {["Workspace"] = true, ["Players"] = true, ["Lighting"] = true, ["ReplicatedStorage"] = true, ["ReplicatedFirst"] = true, ["ServerStorage"] = true, ["ServerScriptService"] = true, ["StarterGui"] = true, ["StarterPack"] = true, ["StarterPlayer"] = true, ["Teams"] = true, ["SoundService"] = true, ["Chat"] = true, ["TextChatService"] = true, ["LocalizationService"] = true, ["TestService"] = true, ["RunService"] = true, ["UserInputService"] = true, ["ContextActionService"] = true, ["TweenService"] = true, ["HttpService"] = true, ["MarketplaceService"] = true, ["TeleportService"] = true, ["Debris"] = true, ["CollectionService"] = true, ["PathfindingService"] = true, ["PhysicsService"] = true, ["GuiService"] = true, ["CoreGui"] = true, ["VirtualInputManager"] = true, ["VirtualUser"] = true, ["Stats"] = true, ["ProximityPromptService"] = true, ["BadgeService"] = true, ["GroupService"] = true, ["TextService"] = true, ["ContentProvider"] = true, ["AssetService"] = true, ["InsertService"] = true, ["PolicyService"] = true, ["SocialService"] = true, ["VRService"] = true, ["HapticService"] = true, ["GamePassService"] = true, ["DataStoreService"] = true, ["MessagingService"] = true, ["MemoryStoreService"] = true, ["AnalyticsService"] = true, ["AvatarEditorService"] = true, ["VoiceChatService"] = true, ["CaptureService"] = true, ["NetworkClient"] = true, ["RbxAnalyticsService"] = true, ["KeyframeSequenceProvider"] = true, ["Selection"] = true, ["ChangeHistoryService"] = true, ["LogService"] = true, ["ScriptContext"] = true, ["NotificationService"] = true, ["GeometryService"] = true, ["ExperienceNotificationService"] = true, ["UserService"] = true, ["AvatarCreationService"] = true, ["StudioService"] = true, ["MaterialService"] = true, ["ControllerService"] = true, ["GuidRegistryService"] = true, ["JointsService"] = true, ["Visit"] = true, ["FriendService"] = true, ["PermissionsService"] = true, ["ScriptService"] = true, ["TimerService"] = true, ["AdService"] = true, ["NetworkServer"] = true, ["NetworkSettings"] = true, ["PluginGuiService"] = true, ["CookiesService"] = true, ["ClusterPacketCache"] = true, ["AnimationClipProvider"] = true, ["ExperienceAuthService"] = true, ["RobloxReplicatedStorage"] = true, ["CorePackages"] = true, ["RobloxPluginGuiService"] = true, ["VideoCaptureService"] = true, ["OmniRecommendationsService"] = true, ["SafetyService"] = true, ["CommerceService"] = true}
local __UNCOUNTED = 0
local __halttoken = {}
local __managed = nil
local __costatus, __corunning, __coyield, __coyieldable = coroutine.status, coroutine.running, coroutine.yield,
	coroutine.isyieldable
local function __stop()
	local co = __corunning()
	if co and __managed and __managed[co] and __coyieldable() then
		__coyield(__halttoken)
	end
	__error(__HALT, 0)
end
local function __log(kind, ...)
	local n = __select("#", ...)
	local parts = {kind}
	local mark = __nextid
	__idtx = {}
	for i = 1, n do
		parts[#parts + 1] = __render((__select(i, ...)))
	end
	local newids = __idtx
	__idtx = nil
	local function undo_ids()
		for _, v in ipairs(newids) do __ids[v] = nil end
		__nextid = mark
	end
	local line = __concat(parts, " ")
	local counted = true
	if kind == "get" then
		local key = parts[3] and string.sub(parts[3], 2, -2)
		if key and __PUREQ[key] then
			counted = false
		elseif parts[3] and (__SAFEREADS[parts[2] .. " " .. parts[3]]
				or (parts[2] == '"game"' and key and __KNOWN_SERVICES[key])) then

			counted = false
		elseif __seenreads[line] then
			counted = false
		else
			__seenreads[line] = true
		end
	elseif kind == "new" and parts[2] and not string.match(parts[2], '^"Instance"') and not string.match(parts[2], '^"Drawing"') then
		if __seenreads[line] then counted = false else __seenreads[line] = true end
	elseif kind == "call" and parts[2] and __PUREQ[string.match(parts[2], "[:%.](%w+)\"$") or ""] then
		counted = false
	elseif kind == "call" and parts[2] and string.find(parts[2], "TweenService:Create", 1, true) then
		if __seenreads[line] then counted = false else __seenreads[line] = true end
	else
		__seenreads = {}
	end
	if not counted then


		__UNCOUNTED += 1
		undo_ids()
		if __UNCOUNTED > 20000 then
			__UNCOUNTED = 0
			__stop()
		end
		return
	else
		__UNCOUNTED = 0
	end
	if counted then
		__NTRACE += 1
		if __NTRACE > __MAXTRACE then
			__CAPPED = true
			__stop()
		end
		__BUDGET -= 1
		if __BUDGET <= 0 then
			__CAPPED = true
			__stop()
		end
	end
	__TRACE[#__TRACE + 1] = line
	if __STREAMING then
		__realprint(line)
	end
end

local function __normerr(e)
	local s = __rawtostring(e)
	s = s:gsub("^.*%.luau:%d+: ", "")
	if string.sub(s, 1, 9) == '[string "' then

		local _, b = string.find(s, '"%]:%d+: ')
		if b then
			s = string.sub(s, b + 1)
		end
	end
	return s
end

local function __tick()


end




local __callbacks = {}
local __G
local __env
local __KNOWN_CLASSES = {["Accessory"] = true, ["Actor"] = true, ["AdService"] = true, ["AlignOrientation"] = true, ["AlignPosition"] = true, ["AnalyticsService"] = true, ["AngularVelocity"] = true, ["Animation"] = true, ["AnimationClipProvider"] = true, ["AnimationController"] = true, ["AnimationTrack"] = true, ["Animator"] = true, ["ArcHandles"] = true, ["AssetService"] = true, ["Atmosphere"] = true, ["Attachment"] = true, ["Attachment2D"] = true, ["AudioDeviceInput"] = true, ["AudioDeviceOutput"] = true, ["AudioEmitter"] = true, ["AudioEqualizer"] = true, ["AudioFader"] = true, ["AudioListener"] = true, ["AudioPlayer"] = true, ["AudioReverb"] = true, ["AvatarCreationService"] = true, ["AvatarEditorService"] = true, ["Backpack"] = true, ["BadgeService"] = true, ["BallSocketConstraint"] = true, ["Beam"] = true, ["BillboardGui"] = true, ["BindableEvent"] = true, ["BindableFunction"] = true, ["BlockMesh"] = true, ["BloomEffect"] = true, ["BlurEffect"] = true, ["BodyAngularVelocity"] = true, ["BodyColors"] = true, ["BodyForce"] = true, ["BodyGyro"] = true, ["BodyPosition"] = true, ["BodyThrust"] = true, ["BodyVelocity"] = true, ["Bone"] = true, ["BoolValue"] = true, ["BoxHandleAdornment"] = true, ["BrickColorValue"] = true, ["BubbleChatConfiguration"] = true, ["CFrameValue"] = true, ["Camera"] = true, ["CanvasGroup"] = true, ["CaptureService"] = true, ["ChangeHistoryService"] = true, ["CharacterMesh"] = true, ["Chat"] = true, ["ChatInputBarConfiguration"] = true, ["ChatWindowConfiguration"] = true, ["ChorusSoundEffect"] = true, ["ClickDetector"] = true, ["Clouds"] = true, ["ClusterPacketCache"] = true, ["CollectionService"] = true, ["Color3Value"] = true, ["ColorCorrectionEffect"] = true, ["CompressorSoundEffect"] = true, ["ConeHandleAdornment"] = true, ["Configuration"] = true, ["ContentProvider"] = true, ["ContextActionService"] = true, ["ControllerService"] = true, ["CookiesService"] = true, ["CoreGui"] = true, ["CornerWedgePart"] = true, ["CylinderHandleAdornment"] = true, ["CylinderMesh"] = true, ["CylindricalConstraint"] = true, ["DataStoreService"] = true, ["Debris"] = true, ["Decal"] = true, ["DepthOfFieldEffect"] = true, ["Dialog"] = true, ["DialogChoice"] = true, ["DistortionSoundEffect"] = true, ["DoubleConstrainedValue"] = true, ["DragDetector"] = true, ["EchoSoundEffect"] = true, ["EditableImage"] = true, ["EditableMesh"] = true, ["EqualizerSoundEffect"] = true, ["ExperienceAuthService"] = true, ["ExperienceNotificationService"] = true, ["Explosion"] = true, ["FaceControls"] = true, ["FileMesh"] = true, ["Fire"] = true, ["Flag"] = true, ["FlagStand"] = true, ["FlangeSoundEffect"] = true, ["Folder"] = true, ["ForceField"] = true, ["Frame"] = true, ["FriendService"] = true, ["GamePassService"] = true, ["GeometryService"] = true, ["Glue"] = true, ["GroupService"] = true, ["GuiService"] = true, ["GuidRegistryService"] = true, ["Handles"] = true, ["HapticService"] = true, ["Hat"] = true, ["HiddenSurfaceRemovalAsset"] = true, ["Highlight"] = true, ["HingeConstraint"] = true, ["Hint"] = true, ["HttpService"] = true, ["Humanoid"] = true, ["HumanoidDescription"] = true, ["ImageButton"] = true, ["ImageHandleAdornment"] = true, ["ImageLabel"] = true, ["InputAction"] = true, ["InputBinding"] = true, ["InputContext"] = true, ["InsertService"] = true, ["IntConstrainedValue"] = true, ["IntValue"] = true, ["JointsService"] = true, ["Keyframe"] = true, ["KeyframeMarker"] = true, ["KeyframeSequence"] = true, ["KeyframeSequenceProvider"] = true, ["Lighting"] = true, ["LineForce"] = true, ["LineHandleAdornment"] = true, ["LinearVelocity"] = true, ["LocalScript"] = true, ["LocalizationService"] = true, ["LogService"] = true, ["ManualWeld"] = true, ["MarketplaceService"] = true, ["MaterialService"] = true, ["MaterialVariant"] = true, ["MemoryStoreService"] = true, ["MeshPart"] = true, ["Message"] = true, ["MessagingService"] = true, ["Model"] = true, ["ModuleScript"] = true, ["Motor"] = true, ["Motor6D"] = true, ["NetworkClient"] = true, ["NetworkServer"] = true, ["NetworkSettings"] = true, ["NoCollisionConstraint"] = true, ["NotificationService"] = true, ["NumberPose"] = true, ["NumberValue"] = true, ["ObjectValue"] = true, ["PackageLink"] = true, ["Pants"] = true, ["Part"] = true, ["ParticleEmitter"] = true, ["Path2D"] = true, ["PathfindingLink"] = true, ["PathfindingModifier"] = true, ["PathfindingService"] = true, ["PermissionsService"] = true, ["PhysicsService"] = true, ["PitchShiftSoundEffect"] = true, ["PlaneConstraint"] = true, ["PlayerGui"] = true, ["Players"] = true, ["PluginGuiService"] = true, ["PointLight"] = true, ["PolicyService"] = true, ["Pose"] = true, ["PrismaticConstraint"] = true, ["ProximityPrompt"] = true, ["ProximityPromptService"] = true, ["RayValue"] = true, ["RbxAnalyticsService"] = true, ["RemoteEvent"] = true, ["RemoteFunction"] = true, ["ReplicatedFirst"] = true, ["ReplicatedStorage"] = true, ["ReverbSoundEffect"] = true, ["RocketPropulsion"] = true, ["RodConstraint"] = true, ["RopeConstraint"] = true, ["RunService"] = true, ["ScreenGui"] = true, ["Script"] = true, ["ScriptContext"] = true, ["ScriptService"] = true, ["ScrollingFrame"] = true, ["Seat"] = true, ["Selection"] = true, ["SelectionBox"] = true, ["SelectionSphere"] = true, ["ServerScriptService"] = true, ["ServerStorage"] = true, ["Shirt"] = true, ["ShirtGraphic"] = true, ["Sky"] = true, ["Smoke"] = true, ["Snap"] = true, ["SocialService"] = true, ["Sound"] = true, ["SoundGroup"] = true, ["SoundService"] = true, ["Sparkles"] = true, ["SpawnLocation"] = true, ["SpecialMesh"] = true, ["SphereHandleAdornment"] = true, ["SpotLight"] = true, ["SpringConstraint"] = true, ["StarterCharacterScripts"] = true, ["StarterGear"] = true, ["StarterGui"] = true, ["StarterPack"] = true, ["StarterPlayer"] = true, ["StarterPlayerScripts"] = true, ["Stats"] = true, ["StringValue"] = true, ["StudioService"] = true, ["StyleLink"] = true, ["StyleRule"] = true, ["StyleSheet"] = true, ["SunRaysEffect"] = true, ["SurfaceAppearance"] = true, ["SurfaceGui"] = true, ["SurfaceLight"] = true, ["Team"] = true, ["Teams"] = true, ["TeleportService"] = true, ["Terrain"] = true, ["TestService"] = true, ["TextBox"] = true, ["TextButton"] = true, ["TextChannel"] = true, ["TextChatCommand"] = true, ["TextChatService"] = true, ["TextLabel"] = true, ["TextService"] = true, ["Texture"] = true, ["TimerService"] = true, ["Tool"] = true, ["Torque"] = true, ["Trail"] = true, ["TremoloSoundEffect"] = true, ["TrussPart"] = true, ["TweenBase"] = true, ["TweenService"] = true, ["UIAspectRatioConstraint"] = true, ["UICorner"] = true, ["UIDragDetector"] = true, ["UIFlexItem"] = true, ["UIGradient"] = true, ["UIGridLayout"] = true, ["UIListLayout"] = true, ["UIPadding"] = true, ["UIPageLayout"] = true, ["UIScale"] = true, ["UISizeConstraint"] = true, ["UIStroke"] = true, ["UITableLayout"] = true, ["UITextSizeConstraint"] = true, ["UnionOperation"] = true, ["UniversalConstraint"] = true, ["UnreliableRemoteEvent"] = true, ["UserInputService"] = true, ["UserService"] = true, ["VRService"] = true, ["Vector3Value"] = true, ["VectorForce"] = true, ["VehicleSeat"] = true, ["VideoFrame"] = true, ["ViewportFrame"] = true, ["VirtualInputManager"] = true, ["VirtualUser"] = true, ["Visit"] = true, ["VoiceChatService"] = true, ["WedgePart"] = true, ["Weld"] = true, ["WeldConstraint"] = true, ["Wire"] = true, ["WireframeHandleAdornment"] = true, ["Workspace"] = true, ["WrapLayer"] = true, ["WrapTarget"] = true}
local __services = {}
local __getservice
local __created = setmetatable({}, {__mode = "k"})
local __destroyed = setmetatable({}, {__mode = "k"})
local __READONLY = {PlaybackLoudness = true, TextBounds = true, AbsoluteSize = true, AbsolutePosition = true,
	AbsoluteRotation = true, ClassName = true, TimeLength = true, IsLoaded = true, TextFits = true}

local __makeobj
local __sigwait

local __ABSENT = false
function __MOCK_ABSENT() __ABSENT = true end

local __KEYS = {}
function __MOCK_KEYS(list) __KEYS = list end


local __contentcache = {}
local __contents
__contents = function(self)
	local info = __proxyinfo and __proxyinfo[self]
	if not info then return {} end
	if string.find(info.path, "Character$") then
		return {self.Head, self.HumanoidRootPart, self.Humanoid}
	end
	local c = __contentcache[info.path]
	if not c then
		c = __makeobj(info.path .. "[1]", "Instance", {Name = "Model"})
		__contentcache[info.path] = c
	end
	return {c}
end
local __otherplayer
local __worldobjs
local __instance_fwd

local function __worldobjects()
	if not __worldobjs then
		__worldobjs = {
			__instance_fwd("game.Workspace.Part1", "Part", {Name = "Part1"}),
			__instance_fwd("game.Workspace.Model1", "Model", {Name = "Model1"}),
		}
	end
	return {__worldobjs[1], __worldobjs[2]}
end

local function __signal(path)
	local sig = {}
	local obj = __makeobj(path, "RBXScriptSignal", sig)
	sig.Connect = function(self, fn)
		__log("connect", path)
		__callbacks[#__callbacks + 1] = {path = path, fn = fn}
		return __makeobj(path .. ":conn", "RBXScriptConnection", {
			Disconnect = function() __log("disconnect", path) end,
			Connected = true,
		})
	end
	sig.Once = sig.Connect
	sig.ConnectParallel = sig.Connect
	local sigwaits = 0
	sig.Wait = function(self)
		__tick()
		__log("wait", path)
		return __sigwait(path)
	end
	return obj
end

local __SIGNAL_NAMES = {
	Changed = true, ChildAdded = true, ChildRemoved = true, DescendantAdded = true, DescendantRemoving = true,
	Touched = true, TouchEnded = true, MouseButton1Click = true, MouseButton1Down = true, MouseButton1Up = true,
	MouseButton2Click = true, MouseEnter = true, MouseLeave = true, Activated = true, FocusLost = true,
	Heartbeat = true, RenderStepped = true, Stepped = true, PlayerAdded = true, PlayerRemoving = true,
	CharacterAdded = true, CharacterRemoving = true, Died = true, InputBegan = true, InputEnded = true,
	InputChanged = true, Event = true, OnClientEvent = true, OnServerEvent = true, Triggered = true,
	TextChanged = true, AncestryChanged = true, Idled = true, Chatted = true, HealthChanged = true,
	MouseClick = true, Completed = true, Played = true, Ended = true, MoveToFinished = true, StateChanged = true,
	JumpRequest = true, TouchStarted = true, Button1Down = true, Button1Up = true, KeyDown = true, Move = true,
	OnClose = true, Running = true, Seated = true, Destroying = true, PromptTriggered = true, TouchTap = true,
	WindowFocused = true, WindowFocusReleased = true, PreRender = true, PostSimulation = true, PreSimulation = true,
	SelectionChanged = true, PropertyChangedSignal = true, OnMessage = true,
}

local __DATATYPES = {}
local __match = string.match
local __DEFAULT_PROPS = {
	Name = "__NAME", DisplayName = "__NAME", UserId = 1, AccountAge = 365, Health = 100, MaxHealth = 100,
	WalkSpeed = 16, JumpPower = 50, JumpHeight = 7.2, HipHeight = 2, Transparency = 0,
	Text = "", Archivable = true, Team = nil, TeamColor = nil, Sit = false,
	FieldOfView = 70, Locked = false, Anchored = false, CanCollide = true, Disabled = false,
}


local function __vec(class, x, y, z)
	local name = class == "Vector2" and string.format("Vector2.new(%g,%g)", x, y)
		or string.format("Vector3.new(%g,%g,%g)", x, y, z)
	return __makeobj(name, class, class == "Vector2" and {X = x, Y = y} or {X = x, Y = y, Z = z})
end
local function __isvec(v)
	local i = v ~= nil and __type(v) == "userdata" and __proxyinfo[v]
	return i and (i.class == "Vector3" or i.class == "Vector2") and i or nil
end
local function __vecop(op, a, b)
	local ia, ib = __isvec(a), __isvec(b)
	local function comp(i, k) return i.props[k] or 0 end
	if ia and ib and ia.class == ib.class then
		local f = ({["+"] = function(x, y) return x + y end, ["-"] = function(x, y) return x - y end,
			["*"] = function(x, y) return x * y end, ["/"] = function(x, y) return x / y end})[op]
		return __vec(ia.class, f(comp(ia, "X"), comp(ib, "X")), f(comp(ia, "Y"), comp(ib, "Y")), f(comp(ia, "Z"), comp(ib, "Z")))
	end
	if ia and __type(b) == "number" and (op == "*" or op == "/") then
		local m = op == "*" and b or 1 / b
		return __vec(ia.class, comp(ia, "X") * m, comp(ia, "Y") * m, comp(ia, "Z") * m)
	end
	if ib and __type(a) == "number" and op == "*" then
		return __vec(ib.class, comp(ib, "X") * a, comp(ib, "Y") * a, comp(ib, "Z") * a)
	end
	return nil
end
local function __enumitem(p)
	return __makeobj("Enum." .. p, "EnumItem", {Name = __match(p, "[^%.]+$"), Value = 0})
end
local __TYPED_PROPS = {
	AmbientReverb = function() return __enumitem("ReverbType.NoReverb") end,
	RespectFilteringEnabled = function() return true end,
	DoubleSided = function() return false end,
	RenderFidelity = function() return __enumitem("RenderFidelity.Automatic") end,
	ClockTime = function() return 14 end,
	IgnoreWater = function() return false end,
	CollisionGroup = function() return "Default" end,
	FilteringEnabled = function() return true end,
	StreamingEnabled = function() return false end,
	ChatVersion = function() return __enumitem("ChatVersion.TextChatService") end,
	ViewportSize = function() return __vec("Vector2", 1920, 1080, 0) end,
	AbsoluteSize = function() return __vec("Vector2", 200, 100, 0) end,
	AbsolutePosition = function() return __vec("Vector2", 0, 0, 0) end,
	MoveDirection = function() return __vec("Vector3", 0, 0, 0) end,
	AssemblyLinearVelocity = function() return __vec("Vector3", 0, 0, 0) end,
	AssemblyAngularVelocity = function() return __vec("Vector3", 0, 0, 0) end,
	RotVelocity = function() return __vec("Vector3", 0, 0, 0) end,
	CFrame = function() return __makeobj("CFrame.new()", "CFrame", {X = 0, Y = 0, Z = 0}) end,
	AnchorPoint = function() return __vec("Vector2", 0, 0, 0) end,
	AbsoluteContentSize = function() return __vec("Vector2", 0, 0, 0) end,
	AbsoluteCanvasSize = function() return __vec("Vector2", 0, 0, 0) end,
	CanvasPosition = function() return __vec("Vector2", 0, 0, 0) end,
	TextBounds = function() return __vec("Vector2", 0, 0, 0) end,
	CanvasSize = function()
		return __makeobj("UDim2.new(0,0,0,0)", "UDim2", {
			X = __makeobj("UDim.new(0,0)", "UDim", {Scale = 0, Offset = 0}),
			Y = __makeobj("UDim.new(0,0)", "UDim", {Scale = 0, Offset = 0}),
		})
	end,
	BodyTypeScale = function() return 0.3 end,
	BodyProportionScale = function() return 1 end,
	HeadScale = function() return 1 end,
	HeightScale = function() return 1 end,
	WidthScale = function() return 1 end,
	DepthScale = function() return 1 end,
}
local __GUICLASSES = {Frame = true, ScrollingFrame = true, TextLabel = true, TextButton = true, TextBox = true,
	ImageLabel = true, ImageButton = true, ViewportFrame = true, VideoFrame = true, CanvasGroup = true,
	ScreenGui = true, BillboardGui = true, SurfaceGui = true}
local __FUNC_MEMBERS = {WriteVoxels = true, ReadVoxels = true, FillBlock = true, FillBall = true,
	FillRegion = true, FillWedge = true, FillCylinder = true}
local __METHOD_RESULTS = {
	GetMinutesAfterMidnight = function() return 840 end,
	GetChildren = function(self) return __contents(self) end,
	GetDescendants = function(self) return __contents(self) end,
	GetPlayers = function() return {} end,
	GetTags = function() return {} end,
	GetTouchingParts = function() return {} end,
	GetConnectedParts = function() return {} end,
	GetJoints = function() return {} end,
	GetPartsInPart = function() return {} end,
	GetPartBoundsInRadius = function() return {} end,
	GetPartBoundsInBox = function() return {} end,
	GetPlayingAnimationTracks = function() return {} end,
	GetAccessories = function() return {} end,
	GetTagged = function() return {} end,
	GetAttributes = function() return {} end,
	GetTeams = function() return {} end,
	GetState = function() return __enumitem("HumanoidStateType.Running") end,
	IsClient = function() return true end,
	IsServer = function() return false end,
	IsStudio = function() return false end,
	IsRunning = function() return true end,
	IsEdit = function() return false end,
	GetCollisionGroupId = function() return 0 end,
	GetUserCFrame = function() return __makeobj("CFrame.new()", "CFrame", {X = 0, Y = 0, Z = 0}) end,
	GetLastInputType = function() return __enumitem("UserInputType.MouseButton1") end,
	GetGuiInset = function() return __vec("Vector2", 0, 36, 0) end,
	IsTenFootInterface = function() return false end,
	GenerateGUID = function() return "0e984a2b-3c4d-4e5f-8a9b-0c1d2e3f4a5b" end,
	GetServerTimeNow = function() return 1000 end,
	ScreenPointToRay = function() return __makeobj("Ray.new()", "Ray", {}) end,
	ViewportPointToRay = function() return __makeobj("Ray.new()", "Ray", {}) end,
	GetFullName = function(self)
		local parts = {}
		local o = self
		local guard = 0
		while o ~= nil and guard < 50 do
			guard += 1
			local i = __proxyinfo[o]
			if not i then break end
			if i.path == "game" then break end
			local parent = i.props.Parent
			if parent == nil then
				local p = __match(i.path, "^(.*)%.[^%.]+$")
				local nm = __match(i.path, "([^%.]+)$")
				table.insert(parts, 1, i.props.Name or (i.class ~= "Instance" and i.class) or nm)
				if p and p ~= "game" then
					table.insert(parts, 1, (__match(p, "^game%.(.*)$") or p))
				end
				break
			end
			table.insert(parts, 1, i.props.Name or i.class)
			o = parent
		end
		return __concat(parts, ".")
	end,
}


local __CBVALUE = true
function __MOCK_CBVALUE(v) __CBVALUE = v end



local __JSONESC = {['"'] = '\\"', ['\\'] = '\\\\', ['\b'] = '\\b', ['\f'] = '\\f', ['\n'] = '\\n',
	['\r'] = '\\r', ['\t'] = '\\t'}
function __jsonenc(v, depth)
	depth = depth or 0
	if depth > 50 then __error("Can't convert to JSON", 0) end
	local t = __type(v)
	if v == nil then return "null" end
	if t == "boolean" then return v and "true" or "false" end
	if t == "number" then
		if v ~= v or v == math.huge or v == -math.huge then return "null" end
		if v == math.floor(v) and math.abs(v) < 1e15 then return string.format("%d", v) end
		return string.format("%.14g", v)
	end
	if t == "string" then
		return '"' .. (string.gsub(v, '[%c"\\]', function(c)
			return __JSONESC[c] or string.format("\\u%04x", string.byte(c))
		end)) .. '"'
	end
	if t == "table" then
		local n = #v
		local count = 0
		for _ in __next, v do count += 1 end
		if count == 0 then return "[]" end
		if n == count then
			local parts = {}
			for i = 1, n do parts[i] = __jsonenc(v[i], depth + 1) end
			return "[" .. __concat(parts, ",") .. "]"
		end
		local keys = {}
		for k in __next, v do
			if __type(k) == "string" then keys[#keys + 1] = k end
		end
		table.sort(keys)
		local parts = {}
		for _, k in ipairs(keys) do
			parts[#parts + 1] = __jsonenc(k, depth + 1) .. ":" .. __jsonenc(v[k], depth + 1)
		end
		return "{" .. __concat(parts, ",") .. "}"
	end
	return "null"
end
function __jsondec(str)
	if __type(str) ~= "string" then __error("Can't parse JSON", 0) end
	local pos = 1
	local function ws()
		pos = string.find(str, "[^ \t\r\n]", pos) or (#str + 1)
	end
	local value
	local function fail() __error("Can't parse JSON", 0) end
	local function parse_string()
		pos += 1
		local out = {}
		while true do
			local c = string.sub(str, pos, pos)
			if c == "" then fail() end
			if c == '"' then pos += 1 break end
			if c == "\\" then
				local e = string.sub(str, pos + 1, pos + 1)
				local map = {['"'] = '"', ["\\"] = "\\", ["/"] = "/", b = "\b", f = "\f", n = "\n", r = "\r", t = "\t"}
				if map[e] then
					out[#out + 1] = map[e]
					pos += 2
				elseif e == "u" then
					local hex = string.sub(str, pos + 2, pos + 5)
					out[#out + 1] = utf8.char(tonumber(hex, 16) or fail())
					pos += 6
				else
					fail()
				end
			else
				out[#out + 1] = c
				pos += 1
			end
		end
		return __concat(out)
	end
	function value()
		ws()
		local c = string.sub(str, pos, pos)
		if c == "{" then
			pos += 1
			local obj = {}
			ws()
			if string.sub(str, pos, pos) == "}" then pos += 1 return obj end
			while true do
				ws()
				if string.sub(str, pos, pos) ~= '"' then fail() end
				local k = parse_string()
				ws()
				if string.sub(str, pos, pos) ~= ":" then fail() end
				pos += 1
				obj[k] = value()
				ws()
				local d = string.sub(str, pos, pos)
				pos += 1
				if d == "}" then return obj end
				if d ~= "," then fail() end
			end
		elseif c == "[" then
			pos += 1
			local arr = {}
			local i = 0
			ws()
			if string.sub(str, pos, pos) == "]" then pos += 1 return arr end
			while true do
				i += 1
				arr[i] = value()
				ws()
				local d = string.sub(str, pos, pos)
				pos += 1
				if d == "]" then return arr end
				if d ~= "," then fail() end
			end
		elseif c == '"' then
			return parse_string()
		elseif string.sub(str, pos, pos + 3) == "true" then
			pos += 4
			return true
		elseif string.sub(str, pos, pos + 4) == "false" then
			pos += 5
			return false
		elseif string.sub(str, pos, pos + 3) == "null" then
			pos += 4
			return nil
		else
			local num = string.match(str, "^-?%d+%.?%d*[eE]?[-+]?%d*", pos)
			if not num or num == "" then fail() end
			pos += #num
			return tonumber(num) or fail()
		end
	end
	local r = value()
	ws()
	if pos <= #str then fail() end
	return r
end




local function __optvalue(path, a, key)
	local m = string.lower((__match(path, "([%w_]+)$") or "") .. " " .. __rawtostring(key))
	local function field(...)
		for i = 1, __select("#", ...) do
			local v = rawget(a, (__select(i, ...)))
			if v ~= nil then return v end
		end
		return nil
	end
	local d = field("Default", "Value", "CurrentValue", "CurrentOption", "Def", "default", "value")
	if string.find(m, "slider") then
		if __type(d) == "number" then return d end
		local mn = field("Min", "Minimum", "min", "MinValue")
		local r = field("Range")
		if __type(mn) == "number" then return mn end
		if __type(r) == "table" and __type(r[1]) == "number" then return r[1] end
		return 1
	end
	if string.find(m, "toggle") or string.find(m, "checkbox") then
		return true
	end
	if string.find(m, "keybind") or string.find(m, "bind") then
		if d ~= nil then return d end
		return __enumitem("KeyCode.E")
	end
	if string.find(m, "color") then
		if d ~= nil then return d end
		return __makeobj("Color3.new(1,1,1)", "Color3", {R = 1, G = 1, B = 1})
	end
	if __CBVALUE ~= true then return __CBVALUE end
	if string.find(m, "dropdown") or string.find(m, "list") or string.find(m, "select") then
		if d ~= nil and __type(d) ~= "boolean" then
			if __type(d) == "table" and d[1] ~= nil and rawget(a, "Multi") == nil and rawget(a, "MultiSelection") == nil then
				return d[1]
			end
			return d
		end
		local o = field("Options", "Values", "List", "Items", "options", "values", "list")
		if __type(o) == "table" and o[1] ~= nil then return o[1] end

		return "Default"
	end
	if string.find(m, "input") or string.find(m, "textbox") or string.find(m, "box") then
		if __type(d) == "string" then return d end
		return "1"
	end
	return true
end

local function __register_fns(path, ...)
	for i = 1, __select("#", ...) do
		local a = __select(i, ...)
		if __type(a) == "function" then
			__callbacks[#__callbacks + 1] = {path = path .. "#" .. i, fn = a}
		elseif __type(a) == "table" then
			local keys = {}
			for k, v in next, a do
				if __type(v) == "function" then
					keys[#keys + 1] = k
				end
			end
			table.sort(keys, function(x, y) return __rawtostring(x) < __rawtostring(y) end)
			for _, k in ipairs(keys) do


				local cbpath = path .. "#" .. i .. "." .. __rawtostring(k)
				local v = __optvalue(path, a, k)
				local d = rawget(a, "Default")
				if d == nil then d = rawget(a, "Value") end
				if d == nil then d = rawget(a, "CurrentValue") end
				if v == true and d == false then
					__callbacks[#__callbacks + 1] = {path = cbpath, fn = a[k], value = false}
				end
				__callbacks[#__callbacks + 1] = {path = cbpath, fn = a[k], value = v}
			end
		end
	end
end

function __makeobj(path, class, members)
	local obj = __newproxy(true)
	local mt = __getmt(obj)
	local props = members or {}
	local children = {}
	__proxyinfo[obj] = {path = path, class = class, props = props}
	mt.__index = function(self, k)
		__tick()
		if k == "Parent" and __destroyed[self] and props.Parent == nil then
			__log("get", path, k)
			return nil
		end
		if __type(k) == "string" and __INVALID[k] then
			__log("invalid", path, k)
			__error(k .. " is not a valid member of " .. class .. " \"" .. path .. "\"", 2)
		end
		local v = props[k]
		if v == nil then
			v = children[k]
		end
		if v ~= nil then
			if __type(v) ~= "function" then
				__log("get", path, k)
			end
			return v
		end
		if __type(k) ~= "string" then
			__log("get", path, k)
			return nil
		end
		if __SIGNAL_NAMES[k] then
			v = __signal(path .. "." .. k)
			children[k] = v
			__log("get", path, k)
			return v
		end

		if class == "Vector3" or class == "Vector2" then
			if k == "Magnitude" then
				local x, y, z = props.X or 0, props.Y or 0, props.Z or 0
				__log("get", path, k)
				return math.sqrt(x * x + y * y + z * z)
			elseif k == "Unit" then
				__log("get", path, k)
				local x, y, z = props.X or 0, props.Y or 0, props.Z or 0
				local m = math.sqrt(x * x + y * y + z * z)
				if m == 0 then m = 1 end
				return __vec(class, x / m, y / m, z / m)
			end
		elseif class == "CFrame" and (k == "LookVector" or k == "RightVector" or k == "UpVector") then
			__log("get", path, k)
			if k == "LookVector" then return __vec("Vector3", 0, 0, -1) end
			if k == "RightVector" then return __vec("Vector3", 1, 0, 0) end
			return __vec("Vector3", 0, 1, 0)
		elseif class == "CFrame" and (k == "Position" or k == "p") then
			__log("get", path, k)
			return __vec("Vector3", props.X or 0, props.Y or 0, props.Z or 0)
		elseif class == "Ray" and (k == "Origin" or k == "Direction") then
			__log("get", path, k)
			return __vec("Vector3", 0, 0, k == "Origin" and 0 or -1)
		end
		if __FUNC_MEMBERS[k] then

			local fn = function(self2, ...) __log("call", path .. ":" .. k, ...) return nil end
			children[k] = fn
			return fn
		end
		if (k == "Position" or k == "Size") and not __DATATYPES[class] and class ~= "EnumItem" then
			local d
			if __GUICLASSES[class] then
				d = __makeobj("UDim2.new(0,0,0,0)", "UDim2", {
					X = __makeobj("UDim.new(0,0)", "UDim", {Scale = 0, Offset = 0}),
					Y = __makeobj("UDim.new(0,0)", "UDim", {Scale = 0, Offset = 0}),
				})
			else
				d = k == "Size" and __vec("Vector3", 4, 1, 2) or __vec("Vector3", 0, 0, 0)
			end
			props[k] = d
			__log("get", path, k)
			return d
		end
		if __TYPED_PROPS[k] ~= nil then
			local d = __TYPED_PROPS[k]()
			props[k] = d
			__log("get", path, k)
			return d
		end

		if not __DATATYPES[class] then
			local d = __DEFAULT_PROPS[k]
			if d ~= nil then
				if d == "__NAME" then
					d = __match(path, "([^%.<>#]+)>?$") or path
				end
				props[k] = d
				__log("get", path, k)
				return d
			end
		end
		if path == "game" and __KNOWN_SERVICES[k] then
			local svc = __getservice(k)
			children[k] = svc
			__log("get", path, k)
			return svc
		end
		if __created[self] and string.find(k, "_", 1, true) then

			__error(k .. " is not a valid member of " .. class .. " \"" .. (props.Name or class) .. "\"", 2)
		end
		if k == "Value" and __type(__CBVALUE) == "string" and not __DATATYPES[class] then

			__log("get", path, k)
			return __CBVALUE
		end
		if k == "Parent" then


			__log("get", path, k)
			if path == "game" or __created[self] then
				return nil
			end
			return __env.workspace
		end

		local child = __makeobj(path .. "." .. k, "Instance", {Parent = self})
		children[k] = child
		__log("get", path, k)
		return child
	end
	mt.__newindex = function(self, k, v)
		__tick()
		if __READONLY[k] and not __DATATYPES[class] then
			__error("Unable to assign property " .. __rawtostring(k) .. ". Property is read only", 2)
		end
		__log("set", path, k, v)
		props[k] = v
		if __type(v) == "function" then
			__callbacks[#__callbacks + 1] = {path = path .. "." .. __rawtostring(k), fn = v}
		end
	end
	mt.__call = function(self, ...)
		__tick()
		local first = ...
		if first ~= nil and __proxyinfo[first] then

			__log("call", path, __select(2, ...))
		else
			__log("call", path, ...)
		end
		__register_fns(path, ...)
		local mname = __match(path, "([%w_]+)$")
		local self0 = first
		local sinfo = self0 ~= nil and __proxyinfo[self0]
		if sinfo and sinfo.class == "CFrame" and (mname == "PointToWorldSpace" or mname == "PointToObjectSpace") then
			local v = __select(2, ...)
			local vi = v ~= nil and __proxyinfo[v]
			if vi then
				local sgn = mname == "PointToWorldSpace" and 1 or -1
				local p, q = sinfo.props, vi.props
				return __vec("Vector3", (q.X or 0) + sgn * (p.X or 0), (q.Y or 0) + sgn * (p.Y or 0), (q.Z or 0) + sgn * (p.Z or 0))
			end
		end
		if __ABSENT and (mname == "FindFirstChild" or mname == "FindFirstChildOfClass"
				or mname == "FindFirstChildWhichIsA") then
			return nil
		end
		local f = mname and __METHOD_RESULTS[mname]
		if f then
			return f(...)
		end
		if mname and __match(mname, "^Get%u%w*[^su]s$") then

			return {}
		end
		return __makeobj(path .. "()", "Instance")
	end
	mt.__tostring = function()
		return props.Name or path
	end


	mt.__iter = function()
		if string.sub(path, -2) == "()" then
			return __next, {}
		end
		__error("attempt to iterate over a userdata value", 2)
	end
	if class ~= "Instance" and __env and __env[class] ~= nil and class ~= "Instance" then

		local function ar(op)
			return function(a, b)
				__log("arith", op, a, b)
				local r = __vecop(op, a, b)
				if r ~= nil then return r end
				return __makeobj("(" .. __render(a) .. op .. __render(b) .. ")", class, {})
			end
		end
		mt.__add = ar("+")
		mt.__sub = ar("-")
		mt.__mul = ar("*")
		mt.__div = ar("/")
		mt.__unm = function(a)
			local r = __vecop("*", a, -1)
			if r ~= nil then return r end
			return a
		end
	end
	return obj
end


local __instance
function __instance(path, class, extra)
	local m = extra or {}
	m.ClassName = m.ClassName or class
	m.Name = m.Name or path:match("[^%.]+$") or path
	local obj
	local function method(name, fn)
		if m[name] == nil then
			m[name] = fn
		end
	end
	method("GetService", function(self, name)
		__log("call", path .. ":GetService", name)
		return __getservice(name)
	end)
	method("FindFirstChild", function(self, name)
		__log("call", path .. ":FindFirstChild", name)
		if __ABSENT then return nil end
		return __instance(path .. "." .. __rawtostring(name), "Instance", {Parent = self})
	end)
	method("FindFirstChildOfClass", function(self, name)
		__log("call", path .. ":FindFirstChildOfClass", name)
		if __ABSENT then return nil end
		return __instance(path .. ".<" .. __rawtostring(name) .. ">", __rawtostring(name), {Parent = self})
	end)
	method("FindFirstChildWhichIsA", function(self, name)
		__log("call", path .. ":FindFirstChildWhichIsA", name)
		if __ABSENT then return nil end
		return __instance(path .. ".<" .. __rawtostring(name) .. ">", __rawtostring(name), {Parent = self})
	end)
	method("FindFirstAncestor", function(self, name)
		__log("call", path .. ":FindFirstAncestor", name)
		return nil
	end)
	method("WaitForChild", function(self, name, timeout)
		__log("call", path .. ":WaitForChild", name)
		if __ABSENT and timeout ~= nil then return nil end
		return __instance(path .. "." .. __rawtostring(name), "Instance", {Parent = self})
	end)
	method("GetChildren", function(self)
		__log("call", path .. ":GetChildren")
		if path == "game" then
			local out = {}
			for _, nm in ipairs({"Workspace", "Players", "Lighting", "ReplicatedStorage", "StarterGui", "CoreGui",
				"RunService", "SoundService"}) do
				out[#out + 1] = __getservice(nm)
			end
			return out
		end
		if path == "game.Workspace" then
			return __worldobjects()
		end
		return {}
	end)
	method("GetObjects", function(self, id)
		__log("call", path .. ":GetObjects", id)

		return {__instance(path .. ":GetObjects(" .. __rawtostring(id) .. ")[1]", "ScreenGui")}
	end)
	method("GetDescendants", function(self)
		__log("call", path .. ":GetDescendants")
		if path == "game.Workspace" then
			return __worldobjects()
		end
		return {}
	end)
	method("GetPlayers", function(self)
		__log("call", path .. ":GetPlayers")
		if path == "game.Players" then

			if not __otherplayer then
				__otherplayer = __instance("game.Players.Player2", "Player",
					{Name = "Player2", DisplayName = "Player2", UserId = 2})
			end
			return {self.LocalPlayer, __otherplayer}
		end
		return {}
	end)
	method("IsA", function(self, name)
		__log("call", path .. ":IsA", name)

		return name == class or name == "Instance" or (class == "Tween" and name == "TweenBase")
			or (class == "Part" and (name == "BasePart" or name == "PVInstance"))
	end)
	method("Destroy", function(self)
		__log("call", path .. ":Destroy")

		local function detach(o)
			local info = __proxyinfo[o]
			if info and info.props then info.props.Parent = nil end
			__destroyed[o] = true
			for c in __next, __created do
				local ci = __proxyinfo[c]
				if c ~= o and ci and ci.props and ci.props.Parent == o then detach(c) end
			end
		end
		detach(self)
	end)
	method("Clone", function(self)
		__log("call", path .. ":Clone")
		return __instance(path .. ":Clone()", class)
	end)
	local attrs = {}
	method("GetAttribute", function(self, name)
		__log("call", path .. ":GetAttribute", name)
		return attrs[name]
	end)
	method("SetAttribute", function(self, name, v)
		__log("call", path .. ":SetAttribute", name, v)
		attrs[name] = v
	end)
	method("GetAttributes", function(self)
		__log("call", path .. ":GetAttributes")
		local t = {}
		for k, v in next, attrs do t[k] = v end
		return t
	end)
	method("GetPropertyChangedSignal", function(self, name)
		__log("call", path .. ":GetPropertyChangedSignal", name)
		return __signal(path .. ".Changed(" .. __rawtostring(name) .. ")")
	end)
	method("HttpGet", function(self, url, ...)
		__log("call", path .. ":HttpGet", url, ...)
		local u = string.lower(__rawtostring(url))
		if string.find(u, "%.json") or string.find(u, "/api/") or string.find(u, "://api%.") then

			return "{}"
		end
		return "-- remote:" .. __rawtostring(url)
	end)
	method("HttpGetAsync", m.HttpGet)
	method("JSONEncode", function(self, v)
		__log("call", path .. ":JSONEncode", v)
		return __jsonenc(v)
	end)
	method("JSONDecode", function(self, s)
		__log("call", path .. ":JSONDecode", s)
		return __jsondec(s)
	end)
	method("IsLoaded", function(self) __log("call", path .. ":IsLoaded") return true end)
	method("GetMouse", function(self)
		__log("call", path .. ":GetMouse")
		return __instance(path .. ".Mouse", "Mouse")
	end)
	method("Kick", function(self, ...) __log("call", path .. ":Kick", ...) __stop() end)
	method("Create", function(self, ...)
		__log("call", path .. ":Create", ...)
		return __instance(path .. ":Create()", "Tween")
	end)
	method("Play", function(self) __log("call", path .. ":Play") end)
	method("FireServer", function(self, ...) __log("call", path .. ":FireServer", ...) end)
	method("InvokeServer", function(self, ...) __log("call", path .. ":InvokeServer", ...) return nil end)
	method("SetCore", function(self, ...) __log("call", path .. ":SetCore", ...) end)
	obj = __makeobj(path, class, m)
	return obj
end




local function __datatype(name, fields)
	__DATATYPES[name] = true
	local lib = {}
	local function ctor(cname)
		return function(...)
			__log("new", name .. "." .. cname, ...)
			local args = {...}
			local o = {}
			for i, f in ipairs(fields) do
				o[f] = __type(args[i]) == "number" and args[i] or 0
			end
			local function num(i) return __type(args[i]) == "number" and args[i] or 0 end
			if name == "UDim2" then
				local xs, xo, ys, yo = num(1), num(2), num(3), num(4)
				if cname == "fromScale" then
					xs, xo, ys, yo = num(1), 0, num(2), 0
				elseif cname == "fromOffset" then
					xs, xo, ys, yo = 0, num(1), 0, num(2)
				end
				local ux, uy = args[1], args[2]
				if __type(ux) == "userdata" and __proxyinfo[ux] and __proxyinfo[ux].class == "UDim" then
					o.X, o.Y = ux, uy
				else
					o.X = __makeobj(__format("UDim.new(%g,%g)", xs, xo), "UDim", {Scale = xs, Offset = xo})
					o.Y = __makeobj(__format("UDim.new(%g,%g)", ys, yo), "UDim", {Scale = ys, Offset = yo})
				end
				o.Width, o.Height = o.X, o.Y
			elseif name == "Color3" and cname == "fromRGB" then
				o.R, o.G, o.B = num(1) / 255, num(2) / 255, num(3) / 255
			elseif name == "Color3" and cname == "fromHex" and __type(args[1]) == "string" then
				local h = string.gsub(args[1], "#", "")
				o.R = (tonumber(string.sub(h, 1, 2), 16) or 0) / 255
				o.G = (tonumber(string.sub(h, 3, 4), 16) or 0) / 255
				o.B = (tonumber(string.sub(h, 5, 6), 16) or 0) / 255
			end
			local p = {}
			for i = 1, __select("#", ...) do p[i] = __render(args[i]) end
			return __makeobj(name .. "." .. cname .. "(" .. __concat(p, ",") .. ")", name, o)
		end
	end
	setmetatable(lib, {__index = function(t, k)
		local f = ctor(k)
		rawset(t, k, f)
		return f
	end})
	return lib
end

__env = {}
__env.Vector3 = __datatype("Vector3", {"X", "Y", "Z"})
__env.Vector2 = __datatype("Vector2", {"X", "Y"})
__env.CFrame = __datatype("CFrame", {"X", "Y", "Z"})
__env.Color3 = __datatype("Color3", {"R", "G", "B"})
__env.UDim2 = __datatype("UDim2", {"X", "Y"})
__env.UDim = __datatype("UDim", {"Scale", "Offset"})
__env.TweenInfo = __datatype("TweenInfo", {"Time"})
__env.BrickColor = __datatype("BrickColor", {"Number"})
__env.NumberRange = __datatype("NumberRange", {"Min", "Max"})
__env.NumberSequence = __datatype("NumberSequence", {})
__env.ColorSequence = __datatype("ColorSequence", {})
__env.NumberSequenceKeypoint = __datatype("NumberSequenceKeypoint", {})
__env.ColorSequenceKeypoint = __datatype("ColorSequenceKeypoint", {})
__env.Ray = __datatype("Ray", {})
__env.RaycastParams = __datatype("RaycastParams", {})
__env.OverlapParams = __datatype("OverlapParams", {})
__env.Rect = __datatype("Rect", {})
__env.Region3 = __datatype("Region3", {})
__env.PhysicalProperties = __datatype("PhysicalProperties", {})
__env.Font = __datatype("Font", {})
__env.DateTime = __datatype("DateTime", {"UnixTimestamp"})
__env.Region3int16 = __datatype("Region3int16", {})
__env.Vector3int16 = __datatype("Vector3int16", {"X", "Y", "Z"})
__env.Vector2int16 = __datatype("Vector2int16", {"X", "Y"})
__env.Random = __datatype("Random", {})
__env.Axes = __datatype("Axes", {})
__env.Faces = __datatype("Faces", {})
__env.CatalogSearchParams = __datatype("CatalogSearchParams", {})
__env.PathWaypoint = __datatype("PathWaypoint", {})
__env.SharedTable = __datatype("SharedTable", {})
__env.Content = __datatype("Content", {})
__env.FloatCurveKey = __datatype("FloatCurveKey", {})
__env.Path2DControlPoint = __datatype("Path2DControlPoint", {})
__env.DockWidgetPluginGuiInfo = __datatype("DockWidgetPluginGuiInfo", {})

__env.Instance = {
	new = function(class, parent)
		__log("new", "Instance", class, parent)
		if not __KNOWN_CLASSES[class] then
			__error("Unable to create an Instance of type \"" .. __rawtostring(class) .. "\"", 2)
		end
		__instseq += 1
		local o = __instance("Instance<" .. __rawtostring(class) .. "#" .. __instseq .. ">", __rawtostring(class))
		__created[o] = true
		if parent ~= nil then
			o.Parent = parent
		end
		return o
	end,
}


local __ENUMVALUES = {
	["Enum.Material.Plastic"] = 256, ["Enum.Material.SmoothPlastic"] = 272, ["Enum.Material.Neon"] = 288,
	["Enum.Material.Wood"] = 512, ["Enum.Material.WoodPlanks"] = 528, ["Enum.Material.Marble"] = 784,
	["Enum.Material.Slate"] = 800, ["Enum.Material.Concrete"] = 816, ["Enum.Material.Granite"] = 832,
	["Enum.Material.Brick"] = 848, ["Enum.Material.Pebble"] = 864, ["Enum.Material.Cobblestone"] = 880,
	["Enum.Material.CorrodedMetal"] = 1040, ["Enum.Material.DiamondPlate"] = 1056, ["Enum.Material.Foil"] = 1072,
	["Enum.Material.Metal"] = 1088, ["Enum.Material.Grass"] = 1280, ["Enum.Material.Sand"] = 1296,
	["Enum.Material.Fabric"] = 1312, ["Enum.Material.Ice"] = 1536, ["Enum.Material.Glass"] = 1568,
	["Enum.Material.ForceField"] = 1584, ["Enum.Material.Air"] = 1792, ["Enum.Material.Water"] = 2048,
	["Enum.HumanoidStateType.Running"] = 8, ["Enum.HumanoidStateType.Jumping"] = 3,
	["Enum.HumanoidStateType.Freefall"] = 5, ["Enum.HumanoidStateType.Dead"] = 15,
	["Enum.HumanoidStateType.Physics"] = 16, ["Enum.HumanoidStateType.Seated"] = 13,
	["Enum.KeyCode.E"] = 101, ["Enum.KeyCode.F"] = 102, ["Enum.KeyCode.Q"] = 113, ["Enum.KeyCode.Space"] = 32,
	["Enum.UserInputType.MouseButton1"] = 0, ["Enum.UserInputType.MouseButton2"] = 1,
	["Enum.UserInputType.Keyboard"] = 8, ["Enum.UserInputType.Touch"] = 7,
}
local function __enumitem(path)
	return __makeobj(path, "EnumItem", {Name = path:match("[^%.]+$"), Value = __ENUMVALUES[path] or 0})
end
local __enumcache = {}
local __Enum = __newproxy(true)
do
	local mt = __getmt(__Enum)
	__proxyinfo[__Enum] = {path = "Enum", class = "Enums"}
	mt.__index = function(_, k)
		__tick()
		if __type(k) == "string" and __INVALID[k] then
			__log("invalid", "Enum", k)
			__error(k .. " is not a valid member of \"Enum\"", 2)
		end
		local e = __enumcache[k]
		if not e then
			local items = {}
			e = __newproxy(true)
			local emt = __getmt(e)
			__proxyinfo[e] = {path = "Enum." .. __rawtostring(k), class = "Enum"}
			emt.__index = function(_, k2)
				if __type(k2) == "string" and __INVALID[k2] then
					__error(k2 .. " is not a valid member of \"Enum." .. __rawtostring(k) .. "\"", 2)
				end
				if k2 == "GetEnumItems" then
					return function() return {} end
				end
				local it = items[k2]
				if not it then
					it = __enumitem("Enum." .. __rawtostring(k) .. "." .. __rawtostring(k2))
					items[k2] = it
				end
				return it
			end
			emt.__tostring = function() return __rawtostring(k) end
			__enumcache[k] = e
		end
		return e
	end
	mt.__call = function()
		__error("attempt to call a userdata value", 2)
	end
	mt.__tostring = function() return "Enum" end
end
__env.Enum = __Enum


local __game = __instance("game", "DataModel", {
	PlaceId = 0, GameId = 0, JobId = "mock-job", CreatorId = 0, PlaceVersion = 1,
})
do
	local mt = __getmt(__game)
	mt.__call = function()
		__error("attempt to call a Instance value", 2)
	end
end
__getservice = function(name)
	if not __KNOWN_SERVICES[name] then
		__error("'" .. __rawtostring(name) .. "' is not a valid Service name", 3)
	end
	local svc = __services[name]
	if svc == nil then
		if name == "Workspace" and __env.workspace then
			svc = __env.workspace
		else
			svc = __instance("game." .. name, name, {Parent = __game})
		end
		__services[name] = svc
	end
	return svc
end
__instance_fwd = __instance
local __players = __game:GetService("Players")
__TRACE = {}
__NTRACE = 0
__env.game = __game
__env.Game = __game
__env.workspace = __instance("game.Workspace", "Workspace", {Parent = __game})
__env.Workspace = __env.workspace
__env.script = __instance("script", "LocalScript")


local __queue = {}
local __waits = 0


local __incb = false
local __firedcb = setmetatable({}, {__mode = "k"})
local __fire_new

local __vclock = 0
local __tonum = tonumber



local __sleepq = {}
local __sleepseq = 0
local __threadrec = setmetatable({}, {__mode = "k"})
__managed = __threadrec
local __sleeping = setmetatable({}, {__mode = "k"})
local __cancelled = setmetatable({}, {__mode = "k"})
local __STOPPED = false
local __SPAWN_WAITS, __SPAWN_BUDGET = 100, 30000

local function __step(co, ...)
	local rec = __threadrec[co]
	local sw, sb = __waits, __BUDGET
	if rec then __waits, __BUDGET = rec.waits, rec.budget end
	local ok, err = coroutine.resume(co, ...)
	if rec then rec.waits, rec.budget = __waits, __BUDGET end
	__waits, __BUDGET = sw, sb
	if ok and err == __halttoken then
		ok, err = false, __HALT
	end
	if not ok then
		if __ishalt(err) then
			if __NTRACE > __MAXTRACE then

				__STOPPED = true
				__error(__HALT, 0)
			end
			__log("halt")
		else
			__log("error", __normerr(err))
		end
	end
	return ok, err
end

local function __newthread(f, waits, budget)
	local co = __type(f) == "thread" and f or coroutine.create(f)
	if __threadrec[co] == nil then
		__threadrec[co] = {waits = waits or __SPAWN_WAITS, budget = budget or __SPAWN_BUDGET}
	end
	return co
end

local function __sleep(dt)
	local co = coroutine.running()
	local start = __vclock
	if co == nil or not coroutine.isyieldable() then
		__vclock += dt
		return dt, 10 + __vclock
	end
	if __threadrec[co] == nil then

		__threadrec[co] = {waits = __waits, budget = __BUDGET}
	end
	__sleepseq += 1
	local id = __sleepseq
	__sleeping[co] = id
	__sleepq[#__sleepq + 1] = {co = co, wake = __vclock + dt, seq = id}
	coroutine.yield()
	__sleeping[co] = nil
	return __vclock - start, 10 + __vclock
end

local function __schedule(dt, f, args)
	__sleepseq += 1
	__sleepq[#__sleepq + 1] = {fn = f, args = args, wake = __vclock + dt, seq = __sleepseq}
end

local function __drain(maxresumes)
	local n = 0
	while #__sleepq > 0 and not __STOPPED and n < maxresumes do
		local bi = 1
		for i = 2, #__sleepq do
			local a, b = __sleepq[i], __sleepq[bi]
			if a.wake < b.wake or (a.wake == b.wake and a.seq < b.seq) then bi = i end
		end
		local e = table.remove(__sleepq, bi)
		if e.wake > __vclock then __vclock = e.wake end
		if e.fn ~= nil then
			if __type(e.fn) == "function" or __type(e.fn) == "thread" then
				n += 1
				local co = __newthread(e.fn)
				if coroutine.status(co) == "suspended" and not __cancelled[co] then
					__step(co, table.unpack(e.args, 1, e.args.n))
				end
			end
		elseif __sleeping[e.co] == e.seq and coroutine.status(e.co) == "suspended" then
			n += 1
			__step(e.co)
		end
	end
	table.clear(__sleepq)
	__STOPPED = false
end

local function __wait(t)
	__tick()
	__waits += 1
	__log("wait", t)
	if __waits > 200 then
		__stop()
	end
	if __waits % 25 == 0 and __fire_new then
		__fire_new()
	end
	local d = __tonum(t) or 0
	if d ~= d or d < 0 then d = 0 end
	if d > 1e6 then d = 1e6 end

	return __sleep((math.floor(d * 60) + 1) / 60)
end

local __FRAME_SIGNALS = {Heartbeat = true, RenderStepped = true, Stepped = true, PreRender = true,
	PreSimulation = true, PostSimulation = true, PreAnimation = true}
__sigwait = function(path)
	__waits += 1
	if __waits > 200 then
		__stop()
	end
	if __waits % 25 == 0 and __fire_new then
		__fire_new()
	end
	local dt = __sleep(1 / 60)
	local nm = __match(path, "([%w_]+)$")
	if __FRAME_SIGNALS[nm] then
		if nm == "Stepped" then return 10 + __vclock, dt end
		return dt
	end
	return __instance(path .. ".arg1", "Instance"), __instance(path .. ".arg2", "Instance")
end

__env.task = {
	wait = __wait,
	spawn = function(f, ...)
		__log("task.spawn", f)
		local co = __newthread(f)
		__step(co, ...)
		return co
	end,
	defer = function(f, ...)
		__log("task.defer", f)
		local co = __newthread(f)
		__schedule(0, co, table.pack(...))
		return co
	end,
	delay = function(t, f, ...)
		__log("task.delay", t, f)
		local co = __newthread(f)
		local d = __tonum(t) or 0
		if d ~= d or d < 0 then d = 0 end
		__schedule(d, co, table.pack(...))
		return co
	end,
	cancel = function(co)
		__log("task.cancel")
		if __type(co) == "thread" then
			__sleeping[co] = nil
			__cancelled[co] = true
		end
	end,
	synchronize = function() end,
	desynchronize = function() end,
}
__env.wait = __wait
__env.delay = function(t, f)
	__log("delay", t, f)
	__schedule(__tonum(t) or 0, f, table.pack())
end
__env.spawn = function(f)
	__log("spawn", f)
	__schedule(0, f, table.pack())
end
__env.tick = function() __vclock += 1e-4 return 1000 + __vclock end
__env.time = function() return 10 + __vclock end
__env.elapsedTime = function() return 10 + __vclock end
do
	local ros = os
	__env.os = {

		clock = function() __vclock += 1e-4 return 10 + __vclock end,
		time = function(t)
			if t ~= nil then return ros.time(t) end
			return 1700000000 + math.floor(__vclock)
		end,
		date = function(f, t) return ros.date(f, t or (1700000000 + math.floor(__vclock))) end,
		difftime = ros.difftime,
	}
end
__env.warn = function(...) __log("warn", ...) end
__env.print = function(...) __log("print", ...) end

do
	local m = {}
	for k, v in __next, math do m[k] = v end
	local rnd = math.random
	m.random = function(...)
		__UNCOUNTED += 1
		if __UNCOUNTED > 20000 then
			__UNCOUNTED = 0
			__stop()
		end
		return rnd(...)
	end
	__env.math = m
end
__env.tostring = function(v) return __rawtostring(v) end
__env.printidentity = function() __log("printidentity") end
__env.typeof = function(v)
	local t = __type(v)
	if t == "userdata" then
		local info = __proxyinfo[v]
		if info then
			if info.class == "EnumItem" or info.class == "Enum" or info.class == "Enums"
				or info.class == "RBXScriptSignal" or info.class == "RBXScriptConnection" then return info.class end
			if __env[info.class] ~= nil and info.class ~= "Instance" then return info.class end
			return "Instance"
		end
	end
	return t
end


local __genv = {}
__env.getgenv = function() return __G end
__env.getrenv = function() return __G end
__env.getsenv = function() return __G end
__env.delfile = function(p) __log("call", "delfile", p) end
__env.delfolder = function(p) __log("call", "delfolder", p) end
__env.appendfile = function(p, c) __log("call", "appendfile", p, c) end
__env.sethiddenproperty = function(o, k, v) __log("call", "sethiddenproperty", o, k, v) end
__env.gethiddenproperty = function(o, k) __log("call", "gethiddenproperty", o, k) return nil end
__env.gethwid = function() __log("call", "gethwid") return "MOCK-HWID" end
__env.getsynasset = function(p) __log("call", "getsynasset", p) return "rbxasset://" .. __rawtostring(p) end
__env.base64decode = function(s) __log("call", "base64decode", s) return s end
__env.base64encode = function(s) __log("call", "base64encode", s) return s end
__env.mouse1click = function(...) __log("call", "mouse1click", ...) end
__env.mouse1press = function(...) __log("call", "mouse1press", ...) end
__env.mouse1release = function(...) __log("call", "mouse1release", ...) end
__env.mousemoverel = function(...) __log("call", "mousemoverel", ...) end
__env.mousemoveabs = function(...) __log("call", "mousemoveabs", ...) end
__env.keypress = function(...) __log("call", "keypress", ...) end
__env.keyrelease = function(...) __log("call", "keyrelease", ...) end
__env.toclipboard = function(...) __log("call", "toclipboard", ...) end
__env.isfunctionhooked = function(f) return false end
__env.iskrnlclosure = function(f) return false end
__env.isexecutorclosure = function(f) return false end
__env.islclosure = function(f) return true end
__env.getcallingscript = function() __log("call", "getcallingscript") return nil end
__env.firesignal = function(...) __log("call", "firesignal", ...) end
__env.setthreadidentity = function(...) end
__env.getthreadidentity = function() return 8 end
__env.setidentity = __env.setthreadidentity
__env.getidentity = __env.getthreadidentity
__env.settings = function() __log("call", "settings") return __instance("settings()", "GlobalSettings") end
__env.UserSettings = function() __log("call", "UserSettings") return __instance("UserSettings()", "UserSettings") end
__env.getreg = function() return {} end
__env.getgc = function() return {} end
__env.identifyexecutor = function() __log("call", "identifyexecutor") return "MockExecutor", "1.0" end
__env.getexecutorname = __env.identifyexecutor
__env.setclipboard = function(...) __log("call", "setclipboard", ...) end
__env.setfpscap = function(...) __log("call", "setfpscap", ...) end
__env.queue_on_teleport = function(...) __log("call", "queue_on_teleport", ...) end
__env.request = function(t) __log("call", "request", t) return {StatusCode = 200, Body = "{}", Success = true} end
__env.http_request = __env.request
__env.syn = nil
__env.gethui = function() __log("call", "gethui") return __instance("gethui()", "ScreenGui") end
__env.hookfunction = function(f, g) __log("call", "hookfunction") return f end
__env.hookmetamethod = function(o, m, f) __log("call", "hookmetamethod", m) return function() end end
__env.newcclosure = function(f) return f end
__env.checkcaller = function() return false end
__env.isfile = function(p) __log("call", "isfile", p) return false end
__env.readfile = function(p) __log("call", "readfile", p) return "" end
__env.writefile = function(p, c) __log("call", "writefile", p, c) end
__env.makefolder = function(p) __log("call", "makefolder", p) end
__env.isfolder = function(p) __log("call", "isfolder", p) return false end
__env.listfiles = function(p) __log("call", "listfiles", p) return {} end
__env.fireclickdetector = function(...) __log("call", "fireclickdetector", ...) end
__env.firetouchinterest = function(...) __log("call", "firetouchinterest", ...) end
__env.fireproximityprompt = function(...) __log("call", "fireproximityprompt", ...) end
__env.getconnections = function(...) __log("call", "getconnections") return {} end
__env.getnamecallmethod = function() return "" end

local __rostate = setmetatable({}, {__mode = "k"})
__env.setreadonly = function(t, b) if __type(t) == "table" then __rostate[t] = not not b end end
__env.make_writeable = function(t) if __type(t) == "table" then __rostate[t] = false end end
__env.make_readonly = function(t) if __type(t) == "table" then __rostate[t] = true end end
__env.isreadonly = function(t)
	if __type(t) ~= "table" then __error("invalid argument #1 to 'isreadonly' (table expected)", 2) end
	local r = __rostate[t]
	if r == nil then return table.isfrozen(t) end
	return r
end

__env.iscclosure = function(f)
	if __type(f) ~= "function" then __error("invalid argument #1 to 'iscclosure' (function expected)", 2) end
	if debug.info(f, "s") == "[C]" then return true end
	return (debug.info(f, "l") or 0) <= (__MOCK_END_LINE or 0)
end
__env.islclosure = function(f) return not __env.iscclosure(f) end
local __fakemts = setmetatable({}, {__mode = "k"})
__env.getrawmetatable = function(o)
	__log("call", "getrawmetatable", o)
	local m = __fakemts[o]
	if not m then
		m = {
			__index = function(self, k) return nil end,
			__newindex = function(self, k, v) end,
			__namecall = function(self, ...) return nil end,
			__tostring = function(self) return "" end,
		}
		__fakemts[o] = m
		__rostate[m] = true
	end
	return m
end

do
	local u = {}
	for k, v in next, utf8 do u[k] = v end
	u.graphemes = function(s, i, j)
		local n = utf8.len(s) or 0
		local k = 0
		return function()
			k += 1
			if k > n then return nil end
			local a = utf8.offset(s, k)
			local b = utf8.offset(s, k + 1)
			return a, (b or (#s + 1)) - 1
		end
	end
	u.nfcnormalize = function(s) return s end
	u.nfdnormalize = function(s) return s end
	__env.utf8 = u
end

local __fuzz = nil
local __fuzzreg = {}
local __fuzzwraps = 0
function __MOCK_FUZZ(key, ids, layers)
	__fuzz = {key = key, allowed = {}, layers = layers}
	for _, i in ipairs(ids) do __fuzz.allowed[i] = true end
end
__env.__MVREGF = function(id, f)
	if __fuzz and __fuzz.allowed[id] and __fuzzreg[id] == nil and __type(f) == "function" then
		__fuzzreg[id] = f
	end
	return f
end
function __MVWRAPF(factory, root)
	if not __fuzz then return factory end
	__fuzzwraps += 1
	if __fuzzwraps ~= __fuzz.layers then return factory end
	local ids = {}
	local n = 0
	local function visit(p)
		ids[p] = n
		n += 1
		local kids = __type(p) == "table" and rawget(p, __fuzz.key)
		if __type(kids) == "table" then
			for j = 1, #kids do visit(kids[j]) end
		end
	end
	visit(root)
	local reg = __env.__MVREGF
	return function(p, ...)
		local c = factory(p, ...)
		local id = ids[p]
		if id ~= nil then reg(id, c) end
		return c
	end
end
local function __fuzzrun()
	if not __fuzz then return end
	local done = {}
	for sweep = 1, 5 do
		local ids = {}
		for id in __next, __fuzzreg do
			if not done[id] then ids[#ids + 1] = id end
		end
		if #ids == 0 then break end
		table.sort(ids)
		for _, id in ipairs(ids) do
			done[id] = true
			__log("fuzz", id)
			local co = __newthread(__fuzzreg[id], 170, 20000)
			__step(co, __instance("fuzz" .. id .. ".arg1", "Instance"), __instance("fuzz" .. id .. ".arg2", "Instance"))
		end
	end
	__drain(3000)

	local ids = {}
	for id in __next, done do ids[#ids + 1] = id end
	table.sort(ids)
	local variants = {
		function() return true, "1" end,
		function() return 1, false end,
		function() return "", {} end,
		function() return false, nil end,
	}
	for vi, mk in ipairs(variants) do
		for _, id in ipairs(ids) do
			local f = __fuzzreg[id]
			if f then
				__log("fuzz", id, vi)
				local co = __newthread(f, 170, 8000)
				__step(co, mk())
			end
		end
		__drain(1500)
	end
end


local __covered = {}
__env.__COV = function(i)
	if not __covered[i] then
		__covered[i] = true
		__realprint("@@C " .. i)
	end
end

local __REMOTE_FUNC = false
function __MOCK_REMOTE_FUNC() __REMOTE_FUNC = true end
__env.cloneref = function(o) return o end
__env.clonefunction = function(f) return f end
__env.getcustomasset = function(p) __log("call", "getcustomasset", p) return "rbxasset://" .. __rawtostring(p) end
__env.WebSocket = {connect = function(url)
	__log("call", "WebSocket.connect", url)
	return __instance("WebSocket<" .. __rawtostring(url) .. ">", "WebSocket")
end}
__env.Drawing = {new = function(k) __log("new", "Drawing", k) return __instance("Drawing<" .. __rawtostring(k) .. ">", "Drawing") end}
local __realload = loadstring
local __realsetfenv = setfenv
__env.loadstring = function(src, name)


	if __type(src) == "string" and string.sub(src, 1, 10) ~= "-- remote:" then
		local f, err = __realload(src, name)
		if f then
			__realsetfenv(f, __G)
			return f
		end
		return nil, err
	end
	__log("loadstring", src)
	return function(...)
		__log("call", "loadstring-chunk", ...)
		if __REMOTE_FUNC then
			return function(...)
				__log("call", "loaded-result", ...)
				__register_fns("loaded-result", ...)
				return __instance("loaded-result()", "Module")
			end
		end
		return __instance("loaded-result", "Module")
	end
end

local function __moduletable(path)
	local t = {}
	setmetatable(t, {
		__index = function(self, k)
			__log("get", path, k)
			local v = __moduletable(path .. "." .. __rawtostring(k))
			rawset(self, k, v)
			return v
		end,
		__call = function(self, ...)
			__log("call", path, ...)
			__register_fns(path, ...)
			return __moduletable(path .. "()")
		end,

		__iter = function(self)
			return next, self
		end,
	})
	return t
end
__env.require = function(m) __log("require", m) return __moduletable("required") end


local __INPUT_SIGNALS = {InputBegan = true, InputEnded = true, InputChanged = true}
local function __startcb(cb)
	local co = __newthread(cb.fn, 170, 20000)
	if cb.value ~= nil then
		__step(co, cb.value)
		return
	end
	local nm = __match(cb.path, "([%w_]+)$") or ""
	if nm == "Stepped" then
		__step(co, 10 + __vclock, 1 / 60)
	elseif __FRAME_SIGNALS[nm] then
		__step(co, 1 / 60)
	elseif __INPUT_SIGNALS[nm] then

		local function input(kind, key, n)
			return __instance(cb.path .. ".input" .. n, "InputObject", {
				UserInputType = __Enum.UserInputType[kind], KeyCode = __Enum.KeyCode[key],
				UserInputState = __Enum.UserInputState.Begin,
				Position = __vec("Vector3", 0, 0, 0), Delta = __vec("Vector3", 0, 0, 0)})
		end
		__step(co, input("MouseButton1", "Unknown", 1), false)
		for i, key in ipairs(__KEYS) do
			local co2 = __newthread(cb.fn, 170, 20000)
			__step(co2, input("Keyboard", key, i + 1), false)
		end
	elseif nm == "HealthChanged" then
		__step(co, 100)
	elseif nm == "FocusLost" then
		__step(co, true)
	elseif __type(__CBVALUE) == "string" and (nm == "OnClientEvent" or nm == "OnClientInvoke" or nm == "Event"
			or nm == "OnInvoke") then

		local data = setmetatable({}, {__index = function(_, k)
			if __type(k) == "string" then return __CBVALUE end
			return nil
		end})
		__step(co, data, __instance(cb.path .. ".arg2", "Instance"))
	elseif nm == "OnMessage" or nm == "Chatted" or nm == "MessageReceived" then

		__step(co, __type(__CBVALUE) == "string" and __CBVALUE or "")
	else
		__step(co, __instance(cb.path .. ".arg1", "Instance"), __instance(cb.path .. ".arg2", "Instance"))
	end
end

__fire_new = function()
	if __incb then return end
	__incb = true
	local i = 1
	while i <= #__callbacks and i <= 150 do
		local cb = __callbacks[i]
		if not __firedcb[cb] then
			__firedcb[cb] = true
			__log("fire", cb.path)
			local ok, err = __pcall(__startcb, cb)
			if not ok then
				__incb = false
				__error(err, 0)
			end
		end
		i += 1
	end
	__incb = false
end

local function __runpending()
	local fired = 0
	local i = 1
	while i <= #__callbacks and fired < 150 do
		local cb = __callbacks[i]
		if __firedcb[cb] then
			i += 1
			continue
		end
		__firedcb[cb] = true
		fired += 1
		__log("fire", cb.path)

		__startcb(cb)
		i += 1
	end
	__drain(3000)
	local j = 1
	while j <= #__queue and j < 60 do
		local q = __queue[j]
		if __type(q[1]) == "function" then
			local co = coroutine.create(q[1])
			local ok, err = coroutine.resume(co, table.unpack(q[2]))
			if not ok then
				if __ishalt(err) then return end
				__log("error", __normerr(err))
			end
		end
		j += 1
	end
end


local function __keyless(a, b)
	local ta, tb = __type(a), __type(b)
	if ta ~= tb then return ta < tb end
	if ta == "number" or ta == "string" then return a < b end
	if ta == "boolean" then return (a and 1 or 0) < (b and 1 or 0) end

	local ia, ib = ta == "userdata" and __proxyinfo[a], tb == "userdata" and __proxyinfo[b]
	if ia and ib and ia.path ~= ib.path then
		return ia.path < ib.path
	end
	return __ordof(a) < __ordof(b)
end
__env.pairs = function(t)
	if __type(t) ~= "table" then
		return __pairs(t)
	end
	local keys = {}
	for k in __next, t do keys[#keys + 1] = k end
	__sort(keys, __keyless)
	local i = 0
	return function()
		while true do
			i += 1
			local k = keys[i]
			if k == nil then return nil end
			local v = rawget(t, k)
			if v ~= nil then return k, v end
		end
	end, t, nil
end


local __nextcache = setmetatable({}, {__mode = "k"})
__env.next = function(t, k)
	if __type(t) ~= "table" then
		return __next(t, k)
	end

	local c = __nextcache[t]
	if k == nil or c == nil then
		local keys = {}
		for kk in __next, t do keys[#keys + 1] = kk end
		__sort(keys, __keyless)
		local pos = {}
		for i2, kk in ipairs(keys) do pos[kk] = i2 end
		c = {keys = keys, pos = pos}
		__nextcache[t] = c
	end
	local idx = 0
	if k ~= nil then
		idx = c.pos[k]
		if idx == nil then
			return __next(t, k)
		end
	end
	local keys = c.keys
	while true do
		idx += 1
		local nk = keys[idx]
		if nk == nil then return nil end
		local v = rawget(t, nk)
		if v ~= nil then return nk, v end
	end
end
local __rdebug = debug
__env.debug = setmetatable({
	traceback = function(msg, level)
		local tb = __rdebug.traceback(msg, (level or 1) + 1)
		local out = {}
		local first = true
		local NL = string.char(10)
		for line in (tb .. NL):gmatch("([^" .. NL .. "]*)" .. NL) do
			if first then
				out[#out + 1] = line
				first = false
			elseif line ~= "" then
				out[#out + 1] = line
			end
		end
		return __concat(out, NL) .. NL
	end,
	profilebegin = function() end,
	profileend = function() end,
	setmemorycategory = function() end,
	resetmemorycategory = function() end,
}, {__index = __rdebug})

local __cnames = {}
local function __markc(t, prefix, depth)
	for k, v in __next, t do
		if __type(v) == "function" and __type(k) == "string" and __cnames[v] == nil then
			__cnames[v] = k
		elseif __type(v) == "table" and depth < 1 and __type(k) == "string" then
			__markc(v, prefix .. k .. ".", depth + 1)
		end
	end
end
local __rinfo = __rdebug.info
rawset(__env.debug, "info", function(f, a, b)
	local fn, opts = f, a
	if __type(f) == "number" then

		return __rinfo(f + 1, a)
	end
	if __type(f) == "thread" then
		return __rinfo(f, a, b)
	end
	if __type(f) == "function" and __cnames[f] then
		local name = __cnames[f]
		local out = {}
		for i = 1, #opts do
			local c = string.sub(opts, i, i)
			if c == "n" then out[#out + 1] = name
			elseif c == "s" then out[#out + 1] = "[C]"
			elseif c == "l" then out[#out + 1] = -1
			elseif c == "a" then out[#out + 1] = 0; out[#out + 1] = true
			elseif c == "f" then out[#out + 1] = f
			end
		end
		return table.unpack(out)
	end
	return __rinfo(f, a, b)
end)
__ENV_MARKC = function() __markc(__env, "", 0) end

for k, v in __next, __rdebug do
	if rawget(__env.debug, k) == nil then
		rawset(__env.debug, k, v)
	end
end
__env._G = {}
__env.shared = {}

function __MOCK_OPAQUE_SHARED()
	for _, nm in ipairs({"shared", "_G"}) do
		local t = __G[nm]
		setmetatable(t, {__index = function(self, k)
			if __type(k) ~= "string" then return nil end
			__log("get", nm, k)
			local v = __instance(nm .. "." .. k, "Instance")
			rawset(self, k, v)
			return v
		end})
	end
end
__ENV_MARKC()
__G = getfenv()
for k, v in __pairs(__env) do
	__G[k] = v
end

local __hidden = {}
local __layer = 0
local __mocklayers = 0
function __MOCK_HIDE(names, layers)
	__mocklayers = layers
	for _, n in ipairs(names) do
		__hidden[n] = __G[n]
		__G[n] = nil
	end
end
local __reseed = math.randomseed
function __MVHOOK(md, pf, which)
	__reseed(1234)


	__MAXTRACE = __NTRACE + 20000
	__BUDGET = 400000
	__waits = 0
	__layer += 1
	__log("@@layer")
	if __layer == __mocklayers then
		for k, v in __pairs(__hidden) do
			__G[k] = v
		end
	end
end

function __MOCK_SET_PLACE(id)
	local p = __proxyinfo[__game].props
	p.PlaceId = id
	p.GameId = id
end


function __MOCK_BARE()
	for _, n in ipairs({"request", "http_request", "syn", "http", "fluxus", "identifyexecutor", "getexecutorname",
		"hookfunction", "hookmetamethod", "getrawmetatable", "setreadonly", "make_writeable", "newcclosure",
		"checkcaller", "getgc", "getconnections", "firesignal", "fireclickdetector", "firetouchinterest",
		"fireproximityprompt", "setclipboard", "toclipboard", "writefile", "readfile", "isfile", "isfolder",
		"makefolder", "listfiles", "delfile", "delfolder", "appendfile", "getcustomasset", "getsynasset",
		"gethui", "cloneref", "clonefunction", "queue_on_teleport", "getnamecallmethod", "setfpscap",
		"gethwid", "WebSocket", "Drawing", "getsenv", "getrenv", "getreg", "setthreadidentity",
		"getthreadidentity", "setidentity", "getidentity", "isexecutorclosure", "iskrnlclosure",
		"islclosure", "iscclosure", "isreadonly", "make_readonly", "isfunctionhooked", "mouse1click", "mouse1press", "mouse1release", "mousemoverel",
		"mousemoveabs", "keypress", "keyrelease", "base64decode", "base64encode", "getcallingscript"}) do
		__G[n] = nil
	end
end

function __MOCK_SET_INVALID(list)
	for _, n in ipairs(list) do __INVALID[n] = true end
end

function __MOCK_RUN(main)
	__realprint("@@TRACE_BEGIN")
	for _, l in ipairs(__TRACE) do
		__realprint(l)
	end
	__STREAMING = true
	__reseed(1234)
	local co = __newthread(main, 0, __BUDGET)
	local ok, err = __pcall(function()
		__step(co)
		__drain(4000)
	end)
	table.clear(__sleepq)
	__STOPPED = false
	__MAXTRACE = __NTRACE + 100000
	if not ok then
		if not __ishalt(err) then
			__log("error", __normerr(err))
		else
			__log("halt")
		end
	end
	__BUDGET = 200000
	__MAXTRACE = __NTRACE + 20000
	local ok2, err2 = __pcall(__runpending)
	__MAXTRACE = __NTRACE + 100000
	if not ok2 and not __ishalt(err2) then
		__log("error", __normerr(err2))
	end
	if __fuzz then
		__BUDGET = 200000
		__MAXTRACE = __NTRACE + 20000
		local ok3, err3 = __pcall(__fuzzrun)
		__MAXTRACE = __NTRACE + 100000
		if not ok3 and not __ishalt(err3) then
			__log("error", __normerr(err3))
		end
	end
	__STREAMING = false
	if __CAPPED then
		__TRACE[#__TRACE + 1] = "@@capped"
		__realprint("@@capped")
	end
	__realprint("@@TRACE_END")
	if __fuzz then
		local ks = {}
		for k in __next, __fuzzreg do ks[#ks + 1] = k end
		table.sort(ks)
		__realprint("@@FUZZREG " .. __concat(ks, ","))
	end
	do
		local ks = {}
		for k in next, __covered do ks[#ks + 1] = k end
		table.sort(ks)
		__realprint("@@COV " .. __concat(ks, ","))
	end
end
__MOCK_END_LINE = debug.info(1, "l")
