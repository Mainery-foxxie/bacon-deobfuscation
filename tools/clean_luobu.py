"""Reproduce the readable delivery from the pinned recovery; never run its entrypoint."""
import hashlib
import json
import pathlib
import re
import subprocess

ROOT = pathlib.Path(__file__).resolve().parents[1]
ART = ROOT / "results/luobu-transformation-night"
RAW = ART / "recovery-current/recovered.lua"
OUTPUT = ART / "luobutransformationnight.clean.lua"
EXPECTED = "35a43df07ba13afb7b4c84007ee58b3c110cfe3607fa85c0ecc453d4ad70fdba"


def walk(n):
    if isinstance(n, dict):
        if "type" in n:
            yield n
        for value in n.values():
            yield from walk(value)
    elif isinstance(n, list):
        for value in n:
            yield from walk(value)


def unparen(n):
    while n.get("type") == "AstExprGroup":
        n = n["expr"]
    return n


def parse(path):
    result = subprocess.run([str(ROOT / "lua_bin/luau-ast.exe"), str(path)],
                            capture_output=True, check=True, timeout=15)
    return json.loads(result.stdout.decode("latin1"))["root"]


def spans(source):
    starts = [0] + [i+1 for i, b in enumerate(source) if b == 10]

    def span(n):
        a, b = n["location"].split(" - ")
        line, col = map(int, a.split(","))
        endline, endcol = map(int, b.split(","))
        return starts[line]+col, starts[endline]+endcol
    return span


def apply(source, edits):
    boundary = len(source)
    for (a, b), replacement in sorted(edits.items(), reverse=True):
        assert 0 <= a <= b <= boundary, "overlapping source edits"
        source = source[:a] + replacement + source[b:]
        boundary = a
    return source


def quoted(value):
    return b'"' + b"".join(
        bytes([b]) if 32 <= b < 127 and b not in (34, 92)
        else b'\\"' if b == 34 else b'\\\\' if b == 92
        else f"\\{b:03d}".encode() for b in value
    ) + b'"'


def main():
    source = RAW.read_bytes()
    assert hashlib.sha256(source).hexdigest() == EXPECTED, "recovery changed; review before cleaning"
    root = parse(RAW)
    span = spans(source)
    text = lambda n: source[slice(*span(n))]
    definitions = {n["name"]["name"]: n for n in walk(root) if n["type"] == "AstStatLocalFunction"}
    key = definitions["functionValue7"]["name"]["location"]
    edits, checks, cache, evidence = {}, [], {}, []
    for n in walk(root):
        if n["type"] != "AstExprCall":
            continue
        fn = unparen(n["func"])
        if fn.get("type") != "AstExprLocal" or fn["local"]["location"] != key:
            continue
        args = [unparen(a) for a in n["args"]]
        assert len(args) == 3 and args[0]["type"] == "AstExprConstantString"
        assert all(a["type"] == "AstExprConstantNumber" for a in args[1:])
        encoded, xor, cid = args[0]["value"].encode("latin1"), int(args[1]["value"]), int(args[2]["value"])
        decoded = bytes(b ^ xor ^ (i % 256) for i, b in enumerate(encoded))
        assert cid not in cache or cache[cid] == decoded, "cache key reused with different data"
        cache[cid] = decoded
        edits[span(n)] = quoted(decoded)
        checks.append(b"assert(" + text(n) + b"==" + quoted(decoded) + b")")
        evidence.append({"span": list(span(n)), "kind": "xor_string", "decoded": decoded.decode("latin1")})
    # Only the four reviewed pure IIFEs are evaluated. Their output is hex, never code.
    iifes = [n for n in walk(root) if n["type"] == "AstExprCall"
             and unparen(n["func"]).get("type") == "AstExprFunction"]
    assert len(iifes) == 4
    preludes = [text(n) for n in root["body"] if n["type"] == "AstStatLocal"
                and any(v["name"] in {"buffer2", "create", "readu8", "writeu8", "bxor3", "items"} for v in n["vars"])]
    harness = b"local bxor=bit32.bxor\nlocal bxor2=15436\n" + text(definitions["functionValue"]) + b"\n"
    harness += b"\n".join(preludes) + b"\n" + text(definitions["functionValue7"]) + b"\n"
    harness += b"\n".join(checks) + b"\n"
    for i, n in enumerate(iifes):
        harness += b"do local s=" + text(n) + b";print(" + str(i).encode() + b",(s:gsub('.',function(c)return string.format('%02x',string.byte(c))end))) end\n"
    checkfile = ART / "recovery-current/clean-strings-check.lua"
    checkfile.write_bytes(harness)
    result = subprocess.run([str(ROOT / "lua_bin/luau.exe"), str(checkfile)],
                            capture_output=True, check=True, timeout=10, cwd=ART)
    values = dict(line.split(b"\t", 1) for line in result.stdout.splitlines() if line)
    assert len(values) == 4
    for i, n in enumerate(iifes):
        value = bytes.fromhex(values[str(i).encode()].decode())
        edits[span(n)] = quoted(value)
        evidence.append({"span": list(span(n)), "kind": "constant_helper", "decoded": value.decode("latin1")})

    # Flatten only the three visited dispatcher arms. Preserve the inner conditions and returns.
    drag = definitions["functionValue9"]["func"]
    loop = next(n for n in drag["body"]["body"] if n["type"] == "AstStatWhile")
    ladder = next(n for n in loop["body"]["body"] if n["type"] == "AstStatIf")
    arms = {}
    while ladder:
        condition = unparen(ladder["condition"])
        assert condition["op"] == "CompareEq"
        arms[int(unparen(condition["right"])["value"])] = ladder["thenbody"]["body"]
        other = ladder.get("elsebody")
        ladder = other if other and other.get("type") == "AstStatIf" else None
    assert set(arms) == {30217, 17608, 29941, 22478}
    body = b"\n\n".join(b"\t" + re.sub(rb"(?m)^\t{2}", b"", text(s)) for k in (29941, 30217, 22478) for s in arms[k]
                      if s["type"] != "AstStatAssign" or not any(
                          unparen(v).get("type") == "AstExprLocal" and unparen(v)["local"]["name"] == "number"
                          for v in s["vars"]))
    edits[span(definitions["functionValue9"])] = b"local function functionValue9(argument)\n" + body + b"\nend"

    # Remove helpers and closed-over decoding state only after all call sites have been replaced.
    for name in ("functionValue", "functionValue7"):
        edits[span(definitions[name])] = b""
    for n in root["body"]:
        if n["type"] == "AstStatLocal" and any(v["name"] in {
            "bxor", "bxor2", "buffer2", "create", "readu8", "writeu8", "bxor3", "items"
        } for v in n["vars"]):
            edits[span(n)] = b""
    cleaned = apply(source, edits)
    OUTPUT.write_bytes(cleaned)
    root = parse(OUTPUT)
    span = spans(cleaned)
    names = {
        "functionValue2": "checkRuntime", "functionValue3": "callMethod",
        "functionValue4": "readProperty", "functionValue5": "getService", "functionValue6": "checkClock",
        "functionValue8": "updateDrag", "functionValue9": "beginDrag", "functionValue10": "updateDragInput",
        "functionValue11": "endDrag", "functionValue12": "resizeCanvas", "functionValue13": "showMainWindow",
        "functionValue14": "hideMainWindow", "functionValue15": "toggleAutoFarm", "functionValue16": "claimEventBadge",
        "functionValue17": "addWood", "functionValue18": "activateBuildPads", "functionValue19": "teleportToEvent",
        "setmetatable2": "serviceCache", "instance": "screenGui", "instance2": "mainFrame",
        "instance3": "listLayout", "instance4": "mainCorner", "instance5": "mainStroke",
        "instance6": "toggleButton", "instance7": "toggleCorner", "instance8": "toggleBorder",
        "instance9": "toggleTextStroke", "instance10": "rowTemplate", "instance11": "rowLabel",
        "instance12": "executeButton", "instance13": "executeCorner", "instance14": "executeBorder",
        "instance15": "executeTextStroke", "instance10Clone": "hideRow", "instance10Clone2": "farmRow",
        "instance10Clone3": "badgeRow", "instance10Clone4": "woodRow", "instance10Clone5": "buildRow",
        "instance10Clone6": "teleportRow", "flag": "dragging", "flag2": "autoFarmEnabled",
        "position": "dragStart", "position2": "startPosition", "value": "dragInput",
    }
    # Bind names by declaration identity. An inner `value` or `instance3` remains independent.
    bindings = {}
    for n in walk(root):
        if n["type"] == "AstStatLocalFunction" and n["name"]["name"] in names:
            bindings[n["name"]["location"]] = names[n["name"]["name"]]
    for n in root["body"]:
        if n["type"] == "AstStatLocal":
            for v in n["vars"]:
                if v["name"] in names:
                    bindings[v["location"]] = names[v["name"]]
    for n in walk(root):
        if n["type"] == "AstStatLocal":
            for v in n["vars"]:
                if v["name"] in {"flag2", "instance10Clone2", "instance10Clone3", "instance10Clone4", "instance10Clone5", "instance10Clone6"}:
                    bindings[v["location"]] = names[v["name"]]
    edits = {}
    for n in walk(root):
        v = n["local"] if n["type"] == "AstExprLocal" else n if n["type"] == "AstLocal" else None
        if v and v["location"] in bindings:
            edits[span(n)] = bindings[v["location"]].encode()
    cleaned = apply(cleaned, edits)
    cleaned = re.sub(rb"\n(?:[ \t]*\n){2,}", b"\n\n", cleaned).lstrip()
    header = b"-- LuoBu Transformation Night: recovered and cleaned Luau.\n-- External whitelist and original game actions are retained.\n\n"
    OUTPUT.write_bytes(header + cleaned)
    final_ast = parse(OUTPUT)
    assert not any(n["type"] == "AstExprCall" and unparen(n["func"]).get("type") == "AstExprFunction" for n in walk(final_ast))
    (ART / "cleaning-evidence.json").write_text(json.dumps({
        "input_sha256": EXPECTED, "output_sha256": hashlib.sha256(OUTPUT.read_bytes()).hexdigest(),
        "strings": evidence, "literal_checks": len(checks), "constant_helpers": len(iifes),
        "drag_dispatcher": [29941, 30217, 22478], "runtime": "standard Luau clock and built-ins",
    }, indent=2), encoding="utf8")
    compiled = subprocess.run([str(ROOT / "lua_bin/luau-compile.exe"), str(OUTPUT)], capture_output=True, timeout=15)
    assert compiled.returncode == 0, compiled.stderr.decode("utf8", "replace")
    print(f"Cleaned {len(checks)} literal calls and {len(iifes)} constant helpers; {len(OUTPUT.read_bytes().splitlines())} lines; compilation passed")


if __name__ == "__main__":
    main()
