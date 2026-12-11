"""Check the cleaned drag callbacks against the original recovered callbacks offline."""
import hashlib
import json
import re
import subprocess
from clean_luobu import ROOT, ART, RAW, OUTPUT, parse, spans, walk


def functions(path):
    data = path.read_bytes()
    span = spans(data)
    return {n["name"]["name"]: data[slice(*span(n))]
            for n in walk(parse(path)) if n["type"] == "AstStatLocalFunction"}


def main():
    original, clean = functions(RAW), functions(OUTPUT)
    harness = b'''local Enum={UserInputType={MouseButton1="mouse",Touch="touch",MouseMovement="move",Other="other"}}
local function vector(x,y) return setmetatable({X=x,Y=y},{__sub=function(a,b)return vector(a.X-b.X,a.Y-b.Y)end}) end
local UDim2={new=function(xs,xo,ys,yo)return {X={Scale=xs,Offset=xo},Y={Scale=ys,Offset=yo}}end}
local function initialPosition()return UDim2.new(0.5,0,0.5,0)end
'''
    for label, definitions, names, state in [
        ("original", original, ["functionValue8", "functionValue9", "functionValue10", "functionValue11"],
         b"local flag=false;local position,position2,value;local instance2={Position=initialPosition()}"),
        ("clean", clean, ["updateDrag", "beginDrag", "updateDragInput", "endDrag"],
         b"local dragging=false;local dragStart,startPosition,dragInput;local mainFrame={Position=initialPosition()}"),
    ]:
        harness += f"local function {label}()\n".encode() + state + b"\n"
        harness += b"\n".join(definitions[name] for name in names) + b"\n"
        if label == "original":
            result = f"return {names[1]},{names[2]},{names[3]},function()return flag,position,position2,value,instance2.Position end end\n"
        else:
            result = f"return {names[1]},{names[2]},{names[3]},function()return dragging,dragStart,startPosition,dragInput,mainFrame.Position end end\n"
        harness += result.encode()
    harness += b'''
local function encoded(v)
    if type(v)~="table"then return tostring(v)end
    local keys={};for k in v do keys[#keys+1]=k end;table.sort(keys,function(a,b)return tostring(a)<tostring(b)end)
    local out={};for _,k in keys do out[#out+1]=k..":"..encoded(v[k])end
    return "{"..table.concat(out,",").."}"
end
local cases=0
for _,kind in {"mouse","touch","other"} do
    for _,initialDrag in {false,true} do
        local a={original()};local b={clean()}
        local events={
            {UserInputType=kind,Position=vector(10,20)},
            {UserInputType="move",Position=vector(30,40)},
            {UserInputType="touch",Position=vector(50,60)},
        }
        local function snapshot(f) return encoded(table.pack(f()))end
        local function step(i,e)
            a[i](e);b[i](e)
            assert(snapshot(a[4])==snapshot(b[4]),"drag differs: "..kind.." step "..i)
        end
        if initialDrag then step(1,events[3])end
        step(1,events[1]);step(2,events[2]);step(2,events[1]);step(3,events[1]);step(3,events[3]);step(1,events[3])
        cases+=1
    end
end
print("drag sequences matched",cases)
'''
    target = ART / "recovery-current/clean-drag-check.lua"
    target.write_bytes(harness)
    result = subprocess.run([str(ROOT / "lua_bin/luau.exe"), str(target)], capture_output=True, timeout=10, cwd=ART)
    report = {"clean_sha256": hashlib.sha256(OUTPUT.read_bytes()).hexdigest(),
              "exit_code": result.returncode, "stdout": result.stdout.decode("utf8", "replace"),
              "stderr": result.stderr.decode("utf8", "replace"), "scope": "six drag event sequences"}
    (ART / "clean-behavior-check.json").write_text(json.dumps(report, indent=2), encoding="utf8")
    print(report["stdout"], end="")
    if result.returncode:
        print(report["stderr"])
        raise SystemExit(result.returncode)


if __name__ == "__main__":
    main()
