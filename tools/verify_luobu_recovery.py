"""Compare selected recovered functions with the reviewed, hash-pinned VM offline.

No application entrypoint, network operation, or Roblox client is run. The
callback's services and touch function are local logging doubles.
"""
import hashlib
import json
import os
import pathlib
import re
import subprocess
import sys
import tempfile

ROOT = pathlib.Path(__file__).resolve().parents[1]
HASH = "a76ace13e1d74925c243dfa6b68bf5bba36fd04e6cf44bf7cb272d1ef07e2c16"


def main():
    artifacts = pathlib.Path(sys.argv[1])
    source = (ROOT / "results/luobu-transformation-night/stage5_forge-vm.lua").read_bytes()
    if hashlib.sha256(source).hexdigest() != HASH:
        raise ValueError("unrecognized VM; reviewed spans cannot be used")
    recovered = (artifacts / "recovered.lua").read_bytes()
    ast = subprocess.run(
        [str(ROOT / "lua_bin/luau-ast.exe"), str(artifacts / "recovered.lua")],
        capture_output=True, check=True, timeout=15,
    )

    def walk(n):
        if isinstance(n, dict):
            if n.get("type") == "AstExprFunction":
                yield n
            for v in n.values():
                yield from walk(v)
        elif isinstance(n, list):
            for v in n:
                yield from walk(v)

    functions = list(walk(json.loads(ast.stdout.decode("latin1"))["root"]))
    assert len(functions) == 24
    starts = [0] + [i + 1 for i, b in enumerate(recovered) if b == 10]

    def function(i):
        begin, end = functions[i]["location"].split(" - ")
        line, col = map(int, begin.split(","))
        line2, col2 = map(int, end.split(","))
        text = recovered[starts[line] + col: starts[line2] + col2].decode("latin1")
        return re.sub(r"^local function [A-Za-z_]\w*", "function", text)

    template = (ROOT / "src/lua/stateful_dump.lua.tpl").read_text(encoding="utf8")
    template = template.split("local image=decode_module", 1)[0]
    for key, start, end in [
        ("TRANSPORT", 70043, 119200), ("PAGE_READER", 125289, 127432),
        ("HEADER", 54, 2237), ("BUFFER_CHECK", 3827, 4021), ("METADATA", 7172, 55004),
    ]:
        template = template.replace(f"%{key}%", source[start:end].decode("latin1"))
    template = template.replace("local function decode_module(_S,_R)",
                                "local function decode_module(_S,_R)\nlocal _Xw=0;local function _Vu() return 0 end")
    template = template.replace("return {protos=_ju", source[55004:66448].decode("latin1") + "\nreturn {make=_cu,protos=_ju")
    checks = r'''
local env={bit32=bit32,buffer=buffer,table=table,math=math,type=type,typeof=typeof,pcall=pcall,pairs=pairs,os={clock=os.clock}}
local image=decode_module({read_segment,35},env)
local function original(id,up)
    assert(id==7 or id==8 or id==22)
    return image.make(image.protos[image.id(id)],up)
end
local seed=bit32.bxor(5201,10269)
local function factory7(functionValue,bxor,bxor2) return %FN7% end
local function factory8(bxor2,functionValue) return %FN8% end
local helperCases=0
for _,fallback in {false,true} do
    local calls={}
    local function check(v)
        calls[#calls+1]=tostring(v)
        return not fallback and type(v)=="number" and v>=0 and v<=2147483647 and v%1==0
    end
    for _,id in {7,8} do
        local ref=original(id,if id==7 then {[0]=check,bit32.bxor,seed} else {[0]=seed,check})
        local out=if id==7 then factory7(check,bit32.bxor,seed) else factory8(seed,check)
        local a=ref();local trace=table.concat(calls,",");table.clear(calls)
        local b=out();assert(a==b and trace==table.concat(calls,","),"helper result or call order differs")
        table.clear(calls)
        assert(a==(if id==7 then "Players" else "LocalPlayer"),"unexpected helper result")
        helperCases+=1
    end
end
local log={}
local function touch(part,character,state) log[#log+1]="touch:"..part.Id..":"..character.Id..":"..state end
env.firetouchinterest=touch
local callbackCases=0
for _,case in {"empty","wrong-class","wrong-name","no-touch","wrong-ancestor","match"} do
    local leaf={ClassName=if case=="wrong-class" then "Frame" else "TextLabel",Name=if case=="wrong-name" then "other" else "CostLab"}
    local parent=leaf
    for i=1,6 do parent.Parent={Id=tostring(i)};parent=parent.Parent end
    parent.ClassName=if case=="wrong-ancestor" then "Model" else "Folder"
    function leaf.Parent.Parent:FindFirstChildWhichIsA(kind)
        log[#log+1]="find:"..kind;return case~="no-touch"
    end
    local world={}
    function world:GetDescendants() log[#log+1]="descendants";return if case=="empty" then {} else {leaf} end
    local players={LocalPlayer={Character={HumanoidRootPart={Id="character"}}}}
    local function provider(name) log[#log+1]="service:"..name;return if name=="Workspace" then world else players end
    local reference=original(22,{[0]=provider})
    local recovered=(function(functionValue5,firetouchinterest) return %FN22% end)(provider,touch)
    reference();local expected=table.concat(log,"|");table.clear(log)
    recovered();assert(table.concat(log,"|")==expected,"callback differs for "..case);table.clear(log)
    assert((string.find(expected,"touch:",1,true)~=nil)==(case=="match"),"callback branch missing")
    callbackCases+=1
end
print("verified helper cases",helperCases,"callback cases",callbackCases)
'''
    for i in (7, 8, 22):
        checks = checks.replace(f"%FN{i}%", function(i))
    script = (template + checks).encode("latin1")
    (artifacts / "differential-check.lua").write_bytes(script)
    temp_root = pathlib.Path(os.environ["LOCALAPPDATA"]) / "Temp/opencode"
    with tempfile.TemporaryDirectory(prefix="luobu-check-", dir=temp_root) as work:
        task = pathlib.Path(work) / "check.lua"
        task.write_bytes(script)
        result = subprocess.run([str(ROOT / "lua_bin/luau.exe"), str(task)],
                                cwd=work, capture_output=True, timeout=20)
    report = {
        "source_sha256": HASH, "recovered_sha256": hashlib.sha256(recovered).hexdigest(),
        "exit_code": result.returncode, "stdout": result.stdout.decode("utf8", "replace"),
        "stderr": result.stderr.decode("utf8", "replace"),
        "scope": "helpers 7/8: normal and fallback arithmetic; callback 22: six branch scenarios",
        "limitations": "sampled inputs; main application and closure allocation equivalence not tested",
    }
    (artifacts / "differential-check.json").write_text(json.dumps(report, indent=2), encoding="utf8")
    print(report["stdout"], end="")
    if result.returncode:
        print(report["stderr"])
        raise SystemExit(result.returncode)


if __name__ == "__main__":
    main()
