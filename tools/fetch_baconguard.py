#!/usr/bin/env python3
"""Fetch a BaconGuard raw script end-to-end (static decode only, no Lua execution).

Chain: raw loader (hex URL) -> /api/boot/<slug>?k=JWT (20s TTL)
     -> stage2 ASCII85+LCG envelope -> stage3 key loader
     -> GET /api/v1/keys/verify (free scripts: empty key) -> stream_url + handshake
     -> stage4 handshake-keyed ASCII85/ARX envelope -> FORGE VM script (tag-verified)

Usage: python fetch_baconguard.py <slug> [place_id] [out_prefix]
"""
import base64, json, os, pathlib, re, struct, subprocess, sys, time, urllib.parse

UA = "Roblox/WinInet"
M = 0xFFFFFFFF

def curl(url, out=None, data=None):
    cmd = ["curl.exe" if os.name == "nt" else "curl", "-s", "-L", "-A", UA, "-H", "Cache-Control: no-cache"]
    inp = None
    if data is not None:
        cmd += ["-H", "Content-Type: application/json", "--data-binary", "@-"]
        inp = data.encode()
    if out: cmd += ["-o", str(out)]
    cmd.append(url)
    r = subprocess.run(cmd, input=inp, capture_output=True)
    if out:
        p = pathlib.Path(out)
        return p.read_bytes() if p.exists() else b""
    return r.stdout

# --- att token (stage3 _am32/_ah32/_afld/_ach32/_aarx/_am128) ---
def lr(x, n): return ((x << n) | (x >> (32 - n))) & M
def am32(st, vv):
    x = (((st ^ vv) & M) * 40503 + 2531011) & M
    x ^= (x << 13) & M; x &= M
    x ^= x >> 17
    x ^= (x << 5) & M; x &= M
    return x
def ah32(s, sd):
    b = s.encode() if isinstance(s, str) else s
    st = sd & M
    for i, byte in enumerate(b, 1): st = am32(st, byte + i)
    return 2654435769 if st == 0 else st
def afld(v):
    if not isinstance(v, (int, float)) or v <= 0 or v != v: return 0
    iv = int(v); r = am32(iv & M, iv >> 32)
    return 1 if r == 0 else r
def ach32(s):
    if isinstance(s, (int, float)):
        iv = int(s) & M
        return 0 if s <= 0 else (iv or 1)
    t = str(s).strip()
    if not t: return 0
    hx = re.fullmatch(r"0[xX]([0-9a-fA-F]+)", t) or re.fullmatch(r"([0-9a-fA-F]+)", t)
    if hx and len(hx.group(1)) <= 8: return int(hx.group(1), 16)
    return ah32(t, 1128811571)
def aarx(a, b, c1, d):
    a = (a + b) & M; d = lr(d ^ a, 16); c1 = (c1 + d) & M
    b = lr(b ^ c1, 12); a = (a + b) & M; d = lr(d ^ a, 8); c1 = (c1 + d) & M
    return a, lr(b ^ c1, 7), c1, d
def am128(a, b, c1, d):
    a, b, c1, d = aarx(a, b, c1, d)
    return aarx(a ^ 1634760805, b, c1 ^ 2036477234, d)
def att_token(nonce, challenge, salt, uid, pid):
    a0, a1, _, _ = am128(1369949145 ^ ach32(challenge), ach32(salt or challenge) ^ afld(uid),
                         ah32(nonce, 608135816), afld(pid) ^ 2246822507)
    return f"{a0:08x}.{a1:08x}"

# --- stage4 handshake decode (zs/Wg) ---
def Wg(v):
    if v <= 0: return 0
    iv = int(v); r = am32(iv & M, iv >> 32)
    return 1 if r == 0 else r
def zs(a, b, c, d):
    a &= M; b &= M; c &= M; d &= M
    for r in (1, 2):
        a = (a + b) & M; d = lr(d ^ a, 16); c = (c + d) & M
        b = lr(b ^ c, 12); a = (a + b) & M; d = lr(d ^ a, 8); c = (c + d) & M
        b = lr(b ^ c, 7)
        if r == 1: a ^= 1634760805; c ^= 2036477234
    return a, b, c, d

def lua_unescape(s):
    out = bytearray(); j = 0
    mp = {'n':10,'t':9,'r':13,'\\':92,'"':34,"'":39,'a':7,'b':8,'f':12,'v':11}
    while j < len(s):
        if s[j] == '\\' and j + 1 < len(s):
            nxt = s[j+1]
            if nxt.isdigit():
                num = ""; k = j+1
                while k < len(s) and s[k].isdigit() and len(num) < 3: num += s[k]; k += 1
                out.append(int(num) % 256); j = k
            else:
                out.append(mp.get(nxt, ord(nxt))); j += 2
        else:
            out.extend(s[j].encode()); j += 1
    return bytes(out)

def main():
    slug = sys.argv[1]
    pid = int(sys.argv[2]) if len(sys.argv) > 2 and sys.argv[2] != "0" else 0
    outdir = pathlib.Path(sys.argv[3]) if len(sys.argv) > 3 else pathlib.Path(slug)
    outdir.mkdir(parents=True, exist_ok=True)

    raw = curl(f"https://baconguard.com/raw/{slug}", outdir/"stage1.lua").decode("utf-8", "replace")
    if raw.strip().startswith("<"):
        sys.exit("raw fetch blocked (need Roblox UA)")
    m = re.search(r'local g,p,k,i,t,c,h=game,pcall,(\d+),0,\{\},string\.char,"([0-9a-fA-F]+)"', raw)
    k = int(m.group(1)); h = m.group(2)
    step = int(re.search(r"h:gsub\(\"\.\.\",function\(x\)t\[i\+1\]=c\(\(tonumber\(x,16\)-\(k\+i\*(\d+)\)\)%256\)", raw).group(1))
    boot = bytes((int(h[i:i+2],16)-(k+(i//2)*step)) % 256 for i in range(0, len(h), 2)).decode()
    print("[*] boot url:", boot[:100])

    s2 = curl(boot, outdir/"stage2.lua").decode("utf-8", "replace")
    if "403" in s2[:80]:
        sys.exit(f"boot fetch failed (expired?): {s2[:120]}")
    mm = re.search(r'local [A-Za-z0-9_,]+="', s2)
    start = mm.end(); i = start; buf = bytearray()
    while i < len(s2):
        ch = s2[i]
        if ch == '\\':
            nxt = s2[i+1]; mp = {'n':10,'t':9,'r':13,'\\':92,'"':34,"'":39}
            if nxt.isdigit():
                num = ""; j = i+1
                while j < len(s2) and s2[j].isdigit() and len(num) < 3: num += s2[j]; j += 1
                buf.append(int(num) % 256); i = j
            else:
                buf.append(mp.get(nxt, ord(nxt))); i += 2
            continue
        if ch == '"': break
        buf.extend(ch.encode()); i += 1
    seed = int(re.search(r'",(\d+),\{\},string\.byte,string\.char,bit32\.bxor', s2).group(1))
    lm = re.search(r'\((_\w+)>(\d+) and _\w+-(\d+) or _\w+-(\d+)\)', s2)
    thr, shi, slo = int(lm.group(2)), int(lm.group(3)), int(lm.group(4))
    lcg = re.search(r'\*\s*(\d+)\s*\+\s*(\d+)\)\s*%\s*4294967296', s2)
    lmul, ladd = int(lcg.group(1)), int(lcg.group(2))
    out = bytearray(); state = seed
    for p in range(0, len(buf)-4, 5):
        Y = 0
        for f in range(5):
            o = buf[p+f]; Y = Y*85 + (o-shi if o > thr else o-slo)
        for shift in (24,16,8,0):
            state = (state*lmul + ladd) % 4294967296
            out.append(((Y >> shift) & 255) ^ (state >> 24))
    subn = int(re.search(r':sub\(1,(\d+)\)', s2).group(1))
    stage3 = bytes(out[:subn])
    (outdir/"stage3.lua").write_bytes(stage3)
    t3 = stage3.decode("utf-8", "replace")
    ogm = re.search(r'"(https://baconguard\.com)"', t3)
    og = ogm.group(1) if ogm else "https://baconguard.com"
    script = re.search(r'script\s*=\s*"([^"]*)"', t3).group(1)
    project = re.search(r'project\s*=\s*"([^"]*)"', t3).group(1)
    print(f"[*] stage3: og={og} project={project} script={script} len={len(stage3)}")

    nd = json.loads(curl(f"{og}/api/v1/keys/verify/nonce",
                         data=json.dumps({"project": project, "script": script})))
    nonce, challenge, salt = nd["nonce"], str(nd.get("challenge") or ""), str(nd.get("attSalt") or "")
    att = att_token(nonce, challenge, salt, 0, pid)
    q = (f"{og}/api/v1/keys/verify?" + urllib.parse.urlencode({
        "key": "", "script": script, "project": project, "place_id": pid,
        "game_id": "", "hwid": "", "user_id": 0, "executor": "",
        "nonce": nonce, "challenge": challenge, "att": att, "att_v": 2}))
    r = curl(q)
    d = json.loads(r)
    (outdir/"verify.json").write_text(r.decode("utf-8", "replace"), encoding="utf-8")
    print("[*] verify:", d.get("status"), d.get("ok"), d.get("message", ""))
    if not (d.get("ok") or d.get("valid")):
        sys.exit("verify denied (key required?) - stopping, not bypassing")
    su = d["stream_url"]
    # stream token may carry the real pid; use it for handshake decode if ours differs
    try:
        tok = su.split("k=")[1].split(".")[0]; tok += "=" * (-len(tok) % 4)
        claims = json.loads(base64.urlsafe_b64decode(tok))
        if claims.get("pid"): pid = int(claims["pid"])
        print("[*] stream token pid:", pid)
    except Exception as e:
        print("[!] token parse:", e)
    s4 = curl(su, outdir/"stage4.lua").decode("utf-8", "replace")
    print("[*] stage4 len:", len(s4), s4[:80].replace("\n", " "))
    if s4.startswith("BGAES1."):
        sys.exit("stream is AES-encrypted (POST-verify path) - GET path expected plain; stopping")

    hs = d["handshake_token"]
    parts = hs[len("BGH2."):].split(".")
    n0, n1, e, s_, m_, wm, m0, m1, f = parts
    n0v, n1v, ev = int(n0,16), int(n1,16), int(e,16)
    w0v, w1v = int(wm[:8],16), int(wm[8:],16)
    m0v, m1v, fv = int(m0,16), int(m1,16), int(f,16)
    # uid required only if flag bit1 set; we verified as uid=0
    u = Wg(0) if (fv & 1) else 0
    p_ = Wg(pid) if (fv & 2) else 0
    js = [int(x) for x in re.search(r'local \w+=\{(\d+(?:,\d+){7})\}', s4).group(1).split(",")]
    # alphabet map built as: for _i=1,85 do MAP[string.byte(PG,_i)]=_i-1 end
    mm = re.search(r'for _i=1,85 do \w+\[string\.byte\((\w+),_i\)\]=_i-1 end', s4)
    pg = re.search(r'local ' + mm.group(1) + r'="([^"]+)"', s4).group(1)
    # blob var from the length check: if #BLOB~=WORDS*5 then
    bvar = re.search(r'if #(\w+)~=\w+\*5 then', s4).group(1)
    blob = re.search(r'local ' + bvar + r'=\[=\[(.*)\]=]', s4, re.S).group(1)
    # base-85 weights from the _cv assignment (fallback: standard powers)
    wline = re.search(r'local _cv=([^\n]+)', s4)
    weights = [int(x) for x in re.findall(r'\]\*(\d+)', wline.group(1))] if wline else []
    if len(weights) != 4:
        weights = [52200625, 614125, 7225, 85]
    wM = {ch: i for i, ch in enumerate(pg)}
    c0,c1,c2,c3 = zs(n0v ^ ev, n1v ^ fv, u ^ 2654435769, p_ ^ 2246822507)
    k0,k1,k2,k3 = zs(c0 ^ m0v ^ js[0], c1 ^ m1v ^ js[1], c2 ^ w0v, c3 ^ w1v)
    plain_len = js[6]; xs = (plain_len + 3)//4 if plain_len else 0
    if len(blob) != xs*5:
        sys.exit(f"stage4 blob size mismatch: {len(blob)} vs {xs*5}")
    words = []
    for blk in range((xs+3)//4):
        ks = zs(k0 ^ blk, (k1+blk) & M, k2, k3)
        for j in range(4):
            wi = blk*4+j
            if wi >= xs: break
            chunk = blob[wi*5:wi*5+5]
            cv = (wM[chunk[0]]*weights[0] + wM[chunk[1]]*weights[1] + wM[chunk[2]]*weights[2]
                  + wM[chunk[3]]*weights[3] + wM[chunk[4]])
            words.append((cv ^ ks[j]) & M)
    tg = zs(k0 ^ js[6], k1 ^ words[0], k2 ^ words[-1], k3 ^ xs)[0] if xs else 0
    print(f"[*] stage4 tag: computed={tg} expected={js[7]} match={tg==js[7]} flags={fv} u={u} p={p_}")
    if tg != js[7]:
        sys.exit("stage4 tag MISMATCH (wrong pid/uid binding?) - not writing unverified output")
    data = b"".join(struct.pack("<I", w) for w in words)[:plain_len]
    (outdir/"stage5.lua").write_bytes(data)
    print(f"[+] stage5 (FORGE VM) written: {outdir/'stage5.lua'} ({len(data)} bytes)")

if __name__ == "__main__":
    main()
