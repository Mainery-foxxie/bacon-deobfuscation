-- Reviewed public crypto profile; synthetic slug/token, no application entrypoint.
local su="https://paste-web.baconbossscripts.workers.dev/api/stream/fixture";
local st="fixture-token";
local _sb,_sc,_ss,_sr,_tc,_mf=string.byte,string.char,string.sub,string.rep,table.concat,math.floor
local _bx,_ba,_bo,_lr,_rr,_ls,_rs=bit32.bxor,bit32.band,bit32.bor,bit32.lrotate,bit32.rrotate,bit32.lshift,bit32.rshift
local _B64="ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"
local _B64D={};for _i=1,64 do _B64D[_sb(_B64,_i)]=_i-1 end
local function _b64e(s)
  local n=#s;if n==0 then return"" end
  local o={};local p=1
  while p<=n do
    local a,b,c=_sb(s,p),p+1<=n and _sb(s,p+1) or 0,p+2<=n and _sb(s,p+2) or 0
    local v=_bo(_ls(a,16),_ls(b,8),c)
    local rem=n-p
    o[#o+1]=_sc(_sb(_B64,_ba(_rs(v,18),63)+1),_sb(_B64,_ba(_rs(v,12),63)+1),rem>=1 and _sb(_B64,_ba(_rs(v,6),63)+1) or 61,rem>=2 and _sb(_B64,_ba(v,63)+1) or 61)
    p=p+3
  end
  return _tc(o)
end
local function _b64d(s)
  local o={};local v=0;local b=0
  for i=1,#s do
    local ch=_sb(s,i)
    local d=_B64D[ch]
    if d then v=v*64+d;b=b+6;if b>=8 then b=b-8;o[#o+1]=_sc(_ba(_rs(v,b),255));v=_ba(v,_ls(1,b)-1) end end
  end
  return _tc(o)
end
local _HX="0123456789abcdef"
local function _hex(s) local o={} for i=1,#s do local x=_sb(s,i);o[i]=_sc(_sb(_HX,_rs(x,4)+1),_sb(_HX,_ba(x,15)+1)) end return _tc(o) end
local function _unhex(s) if type(s)~="string" or #s%2~=0 then return nil end local o={} for i=1,#s,2 do local v=tonumber(_ss(s,i,i+1),16);if not v then return nil end;o[#o+1]=_sc(v) end return _tc(o) end
local function _xr(a,b) local o={} for i=1,#a do o[i]=_sc(_bx(_sb(a,i),_sb(b,i))) end return _tc(o) end
local _SK={0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2}
local function _u32s(w) return _sc(_ba(_rs(w,24),255),_ba(_rs(w,16),255),_ba(_rs(w,8),255),_ba(w,255)) end
local function _sha256(msg)
  local ml=#msg;local bits=ml*8;local pad=msg.."\128".._sr("\0",(55-ml)%64).._u32s(_mf(bits/4294967296)).._u32s(bits%4294967296)
  local h0,h1,h2,h3,h4,h5,h6,h7=0x6a09e667,0xbb67ae85,0x3c6ef372,0xa54ff53a,0x510e527f,0x9b05688c,0x1f83d9ab,0x5be0cd19
  local w={}
  for i=1,#pad,64 do
    for t=0,15 do local p=i+t*4;local a,b,c,d=_sb(pad,p,p+3);w[t+1]=_bo(_ls(a,24),_ls(b,16),_ls(c,8),d) end
    for t=17,64 do local w15,w2=w[t-15],w[t-2];local s0=_bx(_rr(w15,7),_rr(w15,18),_rs(w15,3));local s1=_bx(_rr(w2,17),_rr(w2,19),_rs(w2,10));w[t]=(w[t-16]+s0+w[t-7]+s1)%4294967296 end
    local a,b,c,d,e,f,g,h=h0,h1,h2,h3,h4,h5,h6,h7
    for t=1,64 do
      local S1=_bx(_rr(e,6),_rr(e,11),_rr(e,25));local ch=_bx(_ba(e,f),_ba(bit32.bnot(e),g))
      local t1=(h+S1+ch+_SK[t]+w[t])%4294967296
      local S0=_bx(_rr(a,2),_rr(a,13),_rr(a,22));local mj=_bx(_ba(a,b),_ba(a,c),_ba(b,c))
      local t2=(S0+mj)%4294967296
      h=g;g=f;f=e;e=(d+t1)%4294967296;d=c;c=b;b=a;a=(t1+t2)%4294967296
    end
    h0=(h0+a)%4294967296;h1=(h1+b)%4294967296;h2=(h2+c)%4294967296;h3=(h3+d)%4294967296
    h4=(h4+e)%4294967296;h5=(h5+f)%4294967296;h6=(h6+g)%4294967296;h7=(h7+h)%4294967296
  end
  return _u32s(h0).._u32s(h1).._u32s(h2).._u32s(h3).._u32s(h4).._u32s(h5).._u32s(h6).._u32s(h7)
end
local function _hmac(k,m)
  if #k>64 then k=_sha256(k) end;if #k<64 then k=k.._sr("\0",64-#k) end
  local ip,op={},{}
  for i=1,64 do local kb=_sb(k,i);ip[i]=_sc(_bx(kb,0x36));op[i]=_sc(_bx(kb,0x5c)) end
  return _sha256(_tc(op).._sha256(_tc(ip)..m))
end
local _LH=_sha256("")
local function _mgf1(seed,len) local o={};local c=0;while c*32<len do o[c+1]=_sha256(seed.._u32s(c));c=c+1 end return _ss(_tc(o),1,len) end
local function _b2l(s) local L={} for i=1,128 do local idx=257-i*2;L[i]=_sb(s,idx)*256+_sb(s,idx+1) end return L end
local function _l2b(L) local o={} for i=128,1,-1 do local v=L[i];local hi=_mf(v/256);o[#o+1]=_sc(hi,v-hi*256) end return _tc(o) end
local _RN,_RR2,_RN0I=_b2l(_b64d("pcnSqXY3IRAyIE3KqmeOyNy4UvpRSONdEyK5Tn14zkcpFWNifaDZ/q0VINKYlX/7s9nCoryMqR5LsMiR0CILE/E6ja1RC/8haIKdBLmOltp06PvjSO4SL4nodmLxQ/scElSr8S/L8q3C8yTPyVID2ETR0qV9Bd+BPt7CwVHxgZ1/8UQFyVVfYmRrSGJ9tH7XJ4V4AQ2uxXVET5xV+NRdZJbJLmXCoWkeE4tbThkL+9QsUnHQn+9zfIWYsXFUAnNJnd4YP2TjPKnUFM4gyWUAQ+ueTzL65+cKnYNR0kU8OjjxmT7XQzqyY3s1kHVEdnBg++TTt6H1xkSGe1bxhTrCvQ==")),_b2l(_b64d("QG/ftVodd2TIq7sEou0oDTpGimjZdVY5As1Sq0jich+VttRwamYX211IE+TYASfS7FPTfM4tR6Fgllft5RBfXk/IcPmFLWCaBH7dIqMwPIWt37ie+H/1CnUCboP9ghQinQIhB4aOUOAchHG0wHo4vm140whTFFb22bCWIq0aWdkSOfyGb2R5Lmkp7t8+VTCnF+QepUXfDwI7XoA4sGHQ+x5SEN5FlHM6dWSukKcLXBSdEraO7igCK1rx4QPYosFS5LgAv2Lw1PR2oPNot1H+OOLzedgZmRR4VoQHaGM5p4HikwkPz/SJ8duzeDDxr6lGHzQyimnZ+y8iJqPBlqt/YA==")),14187
local _RONE={1};for i=2,128 do _RONE[i]=0 end
local function _mm(a,b)
  local t={};for i=1,130 do t[i]=0 end
  for i=1,128 do
    local ai=a[i];local c=0
    for j=1,128 do local s=t[j]+ai*b[j]+c;c=_mf(s/65536);t[j]=s-c*65536 end
    local s=t[129]+c;local c2=_mf(s/65536);t[129]=s-c2*65536;t[130]=c2
    local m=(t[1]*_RN0I)%65536
    local s0=t[1]+m*_RN[1];c=_mf(s0/65536)
    for j=2,128 do local sj=t[j]+m*_RN[j]+c;c=_mf(sj/65536);t[j-1]=sj-c*65536 end
    local s129=t[129]+c;c=_mf(s129/65536);t[128]=s129-c*65536;t[129]=t[130]+c;t[130]=0
  end
  local ge=t[129]>0
  if not ge then ge=true for i=128,1,-1 do if t[i]~=_RN[i] then ge=t[i]>_RN[i] break end end end
  if ge then local br=0 for i=1,128 do local d=t[i]-_RN[i]-br;if d<0 then d=d+65536;br=1 else br=0 end;t[i]=d end end
  local r={} for i=1,128 do r[i]=t[i] end return r
end
local function _rsaEnc(pt32,seed32)
  local db=_LH.._sr("\0",158).."\1"..pt32
  local mdb=_xr(db,_mgf1(seed32,223))
  local msd=_xr(seed32,_mgf1(mdb,32))
  local m=_b2l("\0"..msd..mdb)
  local mR=_mm(m,_RR2);local x=mR
  for _=1,16 do x=_mm(x,x) end
  return _b64e(_l2b(_mm(_mm(x,mR),_RONE)))
end
local _AS,_AT0,_AT1,_AT2,_AT3={},{},{},{},{}
do
  local function _xt(x) x=_ls(x,1);if x>=256 then x=_bx(x,0x11b) end return x end
  local function _r8(v,n) return _ba(_bo(_ls(v,n),_rs(v,8-n)),255) end
  local p,q=1,1
  _AS[0]=0x63
  for _=1,255 do
    p=_bx(p,_ls(p,1));if _ba(p,0x100)~=0 then p=_bx(p,0x11b) end
    q=_ba(_bx(q,_ls(q,1)),255);q=_ba(_bx(q,_ls(q,2)),255);q=_ba(_bx(q,_ls(q,4)),255);if _ba(q,0x80)~=0 then q=_bx(q,0x09) end
    _AS[p]=_bx(q,_r8(q,1),_r8(q,2),_r8(q,3),_r8(q,4),0x63)
  end
  for i=0,255 do
    local s=_AS[i];local s2=_xt(s);local s3=_bx(s2,s)
    local t0=_bo(_ls(s2,24),_ls(s,16),_ls(s,8),s3)
    _AT0[i]=t0;_AT1[i]=_rr(t0,8);_AT2[i]=_rr(t0,16);_AT3[i]=_rr(t0,24)
  end
end
local _ARC={0x01000000,0x02000000,0x04000000,0x08000000,0x10000000,0x20000000,0x40000000,0x80000000,0x1b000000,0x36000000}
local function _aesCtr(key16,iv16,data)
  local rk={}
  for i=0,3 do local p=i*4+1;local a,b,c,d=_sb(key16,p,p+3);rk[i]=_bo(_ls(a,24),_ls(b,16),_ls(c,8),d) end
  for i=4,43 do
    local tm=rk[i-1]
    if i%4==0 then tm=_bx(_bo(_ls(_AS[_ba(_rs(tm,16),255)],24),_ls(_AS[_ba(_rs(tm,8),255)],16),_ls(_AS[_ba(tm,255)],8),_AS[_ba(_rs(tm,24),255)]),_ARC[i/4]) end
    rk[i]=_bx(rk[i-4],tm)
  end
  local cb={};for i=1,16 do cb[i]=_sb(iv16,i) end
  local n=#data;local hasBuf=type(buffer)=="table" and type(buffer.create)=="function" and type(buffer.writeu8)=="function" and type(buffer.tostring)=="function"
  local outBuf=hasBuf and buffer.create(n) or nil;local outTbl=hasBuf and nil or {}
  local pos=1
  while pos<=n do
    local s0=_bx(_bo(_ls(cb[1],24),_ls(cb[2],16),_ls(cb[3],8),cb[4]),rk[0])
    local s1=_bx(_bo(_ls(cb[5],24),_ls(cb[6],16),_ls(cb[7],8),cb[8]),rk[1])
    local s2=_bx(_bo(_ls(cb[9],24),_ls(cb[10],16),_ls(cb[11],8),cb[12]),rk[2])
    local s3=_bx(_bo(_ls(cb[13],24),_ls(cb[14],16),_ls(cb[15],8),cb[16]),rk[3])
    local rki=4
    for _=1,9 do
      local t0=_bx(_AT0[_rs(s0,24)],_AT1[_ba(_rs(s1,16),255)],_AT2[_ba(_rs(s2,8),255)],_AT3[_ba(s3,255)],rk[rki])
      local t1=_bx(_AT0[_rs(s1,24)],_AT1[_ba(_rs(s2,16),255)],_AT2[_ba(_rs(s3,8),255)],_AT3[_ba(s0,255)],rk[rki+1])
      local t2=_bx(_AT0[_rs(s2,24)],_AT1[_ba(_rs(s3,16),255)],_AT2[_ba(_rs(s0,8),255)],_AT3[_ba(s1,255)],rk[rki+2])
      local t3=_bx(_AT0[_rs(s3,24)],_AT1[_ba(_rs(s0,16),255)],_AT2[_ba(_rs(s1,8),255)],_AT3[_ba(s2,255)],rk[rki+3])
      s0,s1,s2,s3=t0,t1,t2,t3;rki=rki+4
    end
    local u0=_bx(_bo(_ls(_AS[_rs(s0,24)],24),_ls(_AS[_ba(_rs(s1,16),255)],16),_ls(_AS[_ba(_rs(s2,8),255)],8),_AS[_ba(s3,255)]),rk[40])
    local u1=_bx(_bo(_ls(_AS[_rs(s1,24)],24),_ls(_AS[_ba(_rs(s2,16),255)],16),_ls(_AS[_ba(_rs(s3,8),255)],8),_AS[_ba(s0,255)]),rk[41])
    local u2=_bx(_bo(_ls(_AS[_rs(s2,24)],24),_ls(_AS[_ba(_rs(s3,16),255)],16),_ls(_AS[_ba(_rs(s0,8),255)],8),_AS[_ba(s1,255)]),rk[42])
    local u3=_bx(_bo(_ls(_AS[_rs(s3,24)],24),_ls(_AS[_ba(_rs(s0,16),255)],16),_ls(_AS[_ba(_rs(s1,8),255)],8),_AS[_ba(s2,255)]),rk[43])
    local rem=n-pos+1;local blk=rem<16 and rem or 16
    local ks={_ba(_rs(u0,24),255),_ba(_rs(u0,16),255),_ba(_rs(u0,8),255),_ba(u0,255),_ba(_rs(u1,24),255),_ba(_rs(u1,16),255),_ba(_rs(u1,8),255),_ba(u1,255),_ba(_rs(u2,24),255),_ba(_rs(u2,16),255),_ba(_rs(u2,8),255),_ba(u2,255),_ba(_rs(u3,24),255),_ba(_rs(u3,16),255),_ba(_rs(u3,8),255),_ba(u3,255)}
    if hasBuf then for j=1,blk do buffer.writeu8(outBuf,pos+j-2,_bx(_sb(data,pos+j-1),ks[j])) end else for j=1,blk do outTbl[pos+j-1]=_sc(_bx(_sb(data,pos+j-1),ks[j])) end end
    pos=pos+16
    for ci=16,9,-1 do cb[ci]=(cb[ci]+1)%256;if cb[ci]~=0 then break end end
  end
  return hasBuf and buffer.tostring(outBuf) or _tc(outTbl)
end
local function _ctEq(a,b) if type(a)~="string" or type(b)~="string" or #a~=#b then return false end local d=0 for i=1,#a do d=_bo(d,_bx(_sb(a,i),_sb(b,i))) end return d==0 end
local function _aEnc(kAes,kMac,plain,iv16) local ct=_aesCtr(kAes,iv16,plain);return{iv=_hex(iv16),tag=_hex(_hmac(kMac,iv16..ct)),ct=_b64e(ct)} end
local function _aDec(kAes,kMac,ivHex,tagHex,ctB64)
  local iv=_unhex(ivHex);local tg=_unhex(tagHex);if not iv or #iv~=16 or not tg or #tg~=32 or type(ctB64)~="string" then return nil end
  local ct=_b64d(ctB64);if not _ctEq(_hmac(kMac,iv..ct),tg) then return nil end
  return _aesCtr(kAes,iv,ct)
end
local _rc=0;
local _RN,_RR2,_RN0I=_b2l(_b64d("pcnSqXY3IRAyIE3KqmeOyNy4UvpRSONdEyK5Tn14zkcpFWNifaDZ/q0VINKYlX/7s9nCoryMqR5LsMiR0CILE/E6ja1RC/8haIKdBLmOltp06PvjSO4SL4nodmLxQ/scElSr8S/L8q3C8yTPyVID2ETR0qV9Bd+BPt7CwVHxgZ1/8UQFyVVfYmRrSGJ9tH7XJ4V4AQ2uxXVET5xV+NRdZJbJLmXCoWkeE4tbThkL+9QsUnHQn+9zfIWYsXFUAnNJnd4YP2TjPKnUFM4gyWUAQ+ueTzL65+cKnYNR0kU8OjjxmT7XQzqyY3s1kHVEdnBg++TTt6H1xkSGe1bxhTrCvQ==")),nil,nil
