require = function()
	error("require is disabled", 0)
end

local __hexs = {}
for i = 0, 255 do __hexs[i] = string.format("%02x", i) end
local function __hex(s)
	local t = table.create(#s)
	for i = 1, #s do t[i] = __hexs[string.byte(s, i)] end
	return table.concat(t)
end
local function __num(n)
	if n ~= n then return "nan" end
	if n == math.huge then return "inf" end
	if n == -math.huge then return "-inf" end
	if n == math.floor(n) and math.abs(n) < 2^53 then return string.format("%d", n) end
	return string.format("%.17g", n)
end
function __MVDUMP(root, extra)
	local ids, order = {}, {}
	local fids = {}
	local nf = 0
	local function val(v)
		local tv = type(v)
		if tv == "nil" then return "z" end
		if tv == "boolean" then return v and "T" or "F" end
		if tv == "number" then return "n" .. __num(v) end
		if tv == "string" then return "s" .. __hex(v) end
		if tv == "table" then
			if not ids[v] then
				ids[v] = #order + 1
				order[#order + 1] = v
			end
			return "t" .. ids[v]
		end
		if tv == "function" then
			if not fids[v] then nf += 1; fids[v] = nf end
			return "f" .. fids[v]
		end
		return "u" .. tv
	end
	local out = {}
	out[#out + 1] = "R " .. val(root)
	if extra ~= nil then out[#out + 1] = "X " .. val(extra) end
	local i = 1
	while i <= #order do
		local t = order[i]
		local parts = {"T", tostring(i)}
		for k, v in pairs(t) do
			parts[#parts + 1] = val(k) .. "=" .. val(v)
		end
		out[#out + 1] = table.concat(parts, " ")
		i += 1
	end
	print("@@MVDUMP_BEGIN")
	print(table.concat(out, "\n"))
	print("@@MVDUMP_END")

end
local __mvcalls = 0
function __MVHOOK(md, pf, which)
	__mvcalls += 1
	print("@@MVCALL", __mvcalls, type(md))
	__MVDUMP(md, pf)
	if __mvcalls >= which then
		error("__MVDUMP_DONE", 0)
	end
end
