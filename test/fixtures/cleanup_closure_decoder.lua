local buffers = buffer
local allocate = buffer
if allocate then allocate = buffer.create end
local readByte = buffer
if readByte then readByte = buffer.readu8 end
local writeByte = buffer
if writeByte then writeByte = buffer.writeu8 end
local xorByte = bit32
if xorByte then xorByte = bit32.bxor end
local cache = {}
local decode
do
    local api = buffers
    local make = allocate
    local write = writeByte
    local xor = xorByte
    local read = readByte
    decode = function(input, key, cacheId)
        if cacheId and cache[cacheId] then return cache[cacheId] end
        local data
        if type(input) == "string" then data = api.fromstring(input) else data = input end
        local size = api.len(data)
        local output = make(size)
        for offset = 0, size - 1 do
            write(output, offset, xor(read(data, offset), key, offset % 256))
        end
        local result = api.tostring(output)
        if api.fill then api.fill(output, 0, 0) end
        if cacheId then cache[cacheId] = result end
        return result
    end
end
