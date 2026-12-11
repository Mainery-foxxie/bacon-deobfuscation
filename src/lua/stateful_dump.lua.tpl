-- Only reviewed data readers from the hash-pinned image are inserted here.
local require=nil
local loadstring=nil
%TRANSPORT%
local _F,_C=3470193745,40
%PAGE_READER%
local read_segment=_f
local function decode_module(_S,_R)
%HEADER%
assert(_F==0 and _y==0,"header integrity")
local _B=function() return bit32.bxor((2915923185+401222596)%4294967296,(2247959264+3689283053)%4294967296) end
local _Dw=function() return bit32.bxor((1176213640+1684524661)%4294967296,1013165328,3074895449,(1508022704+433524185)%4294967296,(1767527444+4212428623)%4294967296,(146535761+3004388682)%4294967296) end
local _Aw=0
%BUFFER_CHECK%
%METADATA%
return {protos=_ju,id=_du,init=_Mu,reader=_ku,key=_K,mask=_F,main=_Iu,patterns1=_fu,patterns2=_qu,micro=_P,micro_index=_f,mix=_J,page=_pu}
end
local image=decode_module({read_segment,35},{})
assert(image.mask==0,"unexpected register mask")
print("IMAGE",image.main,image.key,image.mask)
local function hex(s) return (s:gsub(".",function(c) return string.format("%02x",string.byte(c)) end)) end
local inverse={}
for st=0,65535 do
    local low=st%256
    local check=(2093*st+38144*((low*low)%256)+6419)%65536
    assert(inverse[check]==nil,"ambiguous state checksum")
    inverse[check]=st
end
for id=0,24 do
    local p=image.protos[image.id(id)]
    assert(p,"missing prototype")
    image.init(p)
    print("PROTO",id,p[77],p[14],p[75],p[78],p[65],p[69],p[55],p[37],p[6])
    local keys={}
    for cid in p[1] do keys[#keys+1]=cid end
    table.sort(keys)
    for _,cid in keys do
        local v=p[43](cid)
        if type(v)=="string" then print("CONST",id,cid,"s",hex(v))
        elseif type(v)=="number" then print("CONST",id,cid,"n",string.format("%.17g",v))
        elseif type(v)=="table" then
            local rows={};for _,kv in v[2] do rows[#rows+1]=kv[1]..":"..kv[2] end
            print("CONST",id,cid,"t",table.concat(rows,","))
        else error("unexpected constant") end
    end
    local kids={}
    for i=0,#p[19] do if p[19][i]~=nil then kids[#kids+1]=p[19][i] end end
    print("KIDS",id,table.concat(kids,","))
    local rd=image.reader[p]
    if rd then
        local pending={{p[65],p[69]}};local seen={};local cursor=1
        local function fields(r,st)
            return {bit32.bxor(r[4],p[13]),r[7],bit32.bxor(r[10],p[58],bit32.band(st,255)),bit32.bxor(r[8],p[58],bit32.band(st,255)),bit32.bxor(r[2],p[58],bit32.band(st,255)),r[9],r[3],bit32.bxor(r[5],p[36]),r[1],r[6]}
        end
        while cursor<=#pending do
            assert(cursor<10000,"record limit")
            local rid,st=unpack(pending[cursor]);cursor+=1
            if seen[rid]~=nil then assert(seen[rid]==st,"inconsistent incoming state");continue end
            seen[rid]=st
            local r=rd(rid,st)
            local f=fields(r,st)
            local parts={}
            for j=11,26 do if r[j]==nil then break end;parts[#parts+1]=table.concat(fields(r[j],0),",") end
            local nxt,alt=f[9],f[10]
            if f[1]==96 then nxt=bit32.bxor(nxt,image.mix(f[3],f[4],f[5],f[6],f[7],f[8])) end
            print("RECORD",id,rid,st,r[27],table.concat(f,","),table.concat(parts,";"),r[28],r[29],nxt,alt)
            for _,edge in {{nxt,r[28]},{alt,r[29]}} do
                if edge[1]~=4294967295 then
                    assert(p[50][edge[1]],"missing branch record")
                    pending[#pending+1]={edge[1],bit32.bxor(st,edge[2])}
                end
            end
        end
        local reached=0;for _ in seen do reached+=1 end
        local total=0
        for rid,desc in p[50] do
            total+=1
            if seen[rid]~=nil then continue end
            -- Field widths are unmasked, so the state checksum can be located without the state.
            local page=image.page(p,desc[1]);local pos=desc[2]
            local function byte(at) return p[32][buffer.readu8(page,at)] end
            local present,header=byte(pos),byte(pos+1)
            local width=bit32.band(bit32.rshift(header,4),3)+1
            local jump=bit32.rshift(header,6)+1
            local at=pos+3
            for field=0,7 do
                if bit32.band(present,bit32.lshift(1,field))~=0 then
                    at+=if field<3 then 1 elseif field<6 then width else jump+2
                end
            end
            assert(at+2<=pos+desc[3],"state checksum out of range")
            local check=bit32.bxor(byte(at)+256*byte(at+1),(75*desc[4]+6419)%65536)
            local st=inverse[check]
            assert(st~=nil,"state checksum not invertible")
            local r=rd(rid,st)
            print("UNREACHABLE",id,rid,st,bit32.bxor(r[4],p[13]))
        end
        assert(total==p[37],"record count mismatch")
        print("COVERAGE",id,reached,total)
    else
        local d=image.micro_index[bit32.bxor(id,1499415471,image.key)]
        assert(d,"missing compact stream")
        for pc=0,d[2]-1 do
            local k=bit32.bxor(d[3],image.key,(2654435761*pc)%4294967296)
            local k2=bit32.lrotate(bit32.bxor(k,d[4]),13)
            local word=bit32.bxor(buffer.readu32(image.micro,d[1]+8*pc),k)
            local aux=bit32.bxor(buffer.readu32(image.micro,d[1]+8*pc+4),k2)
            print("MICRO",id,pc,bit32.band(word,255),bit32.band(bit32.rshift(word,8),255),bit32.band(bit32.rshift(word,16),255),bit32.rshift(word,24),aux)
        end
    end
end
for k,v in image.patterns1 do print("PAT1",k,hex(v)) end
for k,v in image.patterns2 do print("PAT2",k,hex(v)) end
print("END")
