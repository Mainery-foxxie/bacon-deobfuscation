//! Lift the secondary packed interpreter using its decoder AST and verified handlers.
use crate::{
    astutil::{lkey, unparen, walk},
    classify::{Classifier, Runner},
    decode::{self, NONE},
    error::{Error, Result},
    loader::{array, const_num, eq_info, is_in, loc_of, numeric_member, ty},
    luavm::{Env, Interp, LuaValue as V, VmError},
    refspec,
};
use serde_json::{json, Map, Value};
use std::{
    collections::BTreeMap,
    time::{Duration, Instant},
};

fn err(s: impl Into<String>) -> Error {
    Error::new("packed", s)
}
fn vmerr(e: VmError) -> Error {
    err(e.to_string())
}
fn body(n: &Value) -> &[Value] {
    array(&n["body"]["body"])
}
fn local(n: &Value) -> Result<&Value> {
    loc_of(n).ok_or_else(|| err("expected local binding"))
}
fn number(n: f64) -> Value {
    json!({"type":"AstExprConstantNumber","value":n})
}
fn reference(l: &Value) -> Value {
    json!({"type":"AstExprLocal","local":l})
}
fn field(s: &str) -> Value {
    reference(&json!({"location":format!("packed:{s}"),"name":s}))
}
fn binary(op: &str, a: Value, b: Value) -> Value {
    json!({"type":"AstExprBinary","op":op,"left":a,"right":b})
}
fn bit(name: &str, a: Value, b: f64) -> Value {
    json!({"type":"AstExprCall","func":{"type":"AstExprIndexName","expr":{"type":"AstExprGlobal","global":"bit32"},"index":name},"args":[a,number(b)]})
}
fn function<'a>(layout: &'a Value, name: &Value) -> Result<&'a Value> {
    let key = lkey(name);
    if ty(&layout["funcs"][key]) == "AstExprFunction" {
        return Ok(&layout["funcs"][key]);
    }
    walk(&layout["MOD"])
        .into_iter()
        .find_map(|(n, _)| {
            (ty(n) == "AstStatAssign"
                && array(&n["vars"]).len() == 1
                && loc_of(&n["vars"][0]).map(lkey) == Some(key)
                && ty(&n["values"][0]) == "AstExprFunction")
                .then_some(&n["values"][0])
        })
        .ok_or_else(|| err("interpreter definition missing"))
}
fn value_of<'a>(layout: &'a Value, name: &Value) -> Result<&'a Value> {
    let s = &layout["local_decl"][lkey(name)][0];
    array(&s["vars"])
        .iter()
        .zip(array(&s["values"]))
        .find(|(v, _)| lkey(v) == lkey(name))
        .map(|(_, v)| unparen(v))
        .ok_or_else(|| err("packed buffer declaration missing"))
}

struct Frame {
    prefix: Vec<Value>,
    descriptors: Vec<(String, V)>,
    descriptor_locals: Vec<(Value, i64)>,
    raw: Vec<Value>,
    pc: Value,
    branches: BTreeMap<i64, Value>,
    classifier: Classifier,
    env: Env,
    vm: Interp,
}

fn find(program: &Value, layout: &Value, scalars: &Value) -> Result<Option<Frame>> {
    if layout["cached_frame"] != true {
        return Ok(None);
    }
    let mut env = Env::default();
    for (key, value) in scalars.as_object().into_iter().flatten() {
        env.declare(key.clone(), V::Num(crate::model::decode_number(value)?));
    }
    let mut vm = Interp::new(20000);
    vm.deadline = Some(Instant::now() + Duration::from_secs(120));
    let mk = &layout["MK"];
    let mut selected = None;
    for s in body(mk) {
        if ty(s) != "AstStatLocal" || array(&s["vars"]).len() != 1 {
            continue;
        }
        let lookup = unparen(&s["values"][0]);
        if ty(lookup) != "AstExprIndexExpr" || loc_of(&lookup["expr"]).is_none() {
            continue;
        }
        let desc = &s["vars"][0];
        let call = walk(mk).into_iter().find_map(|(n, _)| {
            (ty(n) == "AstExprCall"
                && array(&n["args"]).len() == 4
                && loc_of(&n["args"][1]).map(lkey) == Some(lkey(desc))
                && loc_of(&n["args"][0]).map(lkey) == Some(lkey(&mk["args"][0]))
                && loc_of(&n["args"][2]).map(lkey) == Some(lkey(&mk["args"][1]))
                && ty(&n["args"][3]) == "AstExprVarargs")
                .then_some(n)
        });
        let Some(call) = call else { continue };
        let f = function(layout, local(&call["func"])?)?;
        let loops = body(f)
            .iter()
            .filter(|n| ty(n) == "AstStatWhile")
            .collect::<Vec<_>>();
        let [lp] = loops.as_slice() else { continue };
        if !walk(lp)
            .iter()
            .any(|(n, _)| ty(n) == "AstExprCall" && is_in(&n["func"], "readu32"))
        {
            continue;
        }
        if selected.replace((lookup, f, *lp)).is_some() {
            return Err(err("ambiguous packed interpreter"));
        }
    }
    let Some((lookup, f, lp)) = selected else {
        return Ok(None);
    };
    let index = &lookup["index"];
    let fields = walk(index)
        .into_iter()
        .filter_map(|(n, _)| numeric_member(n, &mk["args"][0]))
        .collect::<Vec<_>>();
    let [id_field] = fields.as_slice() else {
        return Err(err("packed prototype key is ambiguous"));
    };
    let mut expected = BTreeMap::new();
    for (pid, p) in program["protos"]
        .as_object()
        .ok_or_else(|| err("missing prototypes"))?
    {
        if !p["decoded"].as_object().is_some_and(|d| d.is_empty()) {
            continue;
        }
        let proto = V::table();
        proto
            .set(
                V::Num(*id_field as f64),
                V::Num(
                    pid.parse::<u32>()
                        .map_err(|_| err("invalid prototype id"))? as f64,
                ),
            )
            .map_err(vmerr)?;
        env.declare(lkey(&mk["args"][0]).into(), proto);
        vm.steps = 0;
        let key = vm
            .eval(index, &mut env)
            .map_err(vmerr)?
            .integer()
            .map_err(vmerr)?;
        if expected.insert(key, pid.clone()).is_some() {
            return Err(err("packed prototype key collision"));
        }
    }
    let table_key = lkey(local(&lookup["expr"])?);
    let mut descriptors = BTreeMap::new();
    for (s, _) in walk(&layout["MOD"]) {
        if ty(s) != "AstStatAssign" || array(&s["vars"]).len() != 1 {
            continue;
        }
        let target = unparen(&s["vars"][0]);
        if ty(target) != "AstExprIndexExpr" || loc_of(&target["expr"]).map(lkey) != Some(table_key)
        {
            continue;
        }
        vm.steps = 0;
        let key = vm
            .eval(&target["index"], &mut env)
            .map_err(vmerr)?
            .integer()
            .map_err(vmerr)?;
        let Some(pid) = expected.get(&key) else {
            continue;
        };
        let desc = vm.eval(&s["values"][0], &mut env).map_err(vmerr)?;
        if descriptors.insert(pid.clone(), desc).is_some() {
            return Err(err("duplicate packed descriptor"));
        }
    }
    if descriptors.is_empty() {
        return Ok(None);
    }
    let statements = body(lp);
    let dispatch = statements
        .last()
        .ok_or_else(|| err("packed loop is empty"))?;
    let (op, _) = eq_info(&dispatch["condition"]).ok_or_else(|| err("packed dispatch missing"))?;
    let prefix = statements[..statements.len() - 1].to_vec();
    let mut raw = vec![Value::Null; 5];
    raw[0] = op.clone();
    let mut buffer = None;
    let mut reads = 0;
    for s in &prefix {
        if ty(s) != "AstStatLocal" {
            continue;
        }
        for (var, value) in array(&s["vars"]).iter().zip(array(&s["values"])) {
            let value = unparen(value);
            for (n, _) in walk(value) {
                if ty(n) == "AstExprCall" && is_in(&n["func"], "readu32") {
                    let name = local(&n["args"][0])?;
                    if buffer
                        .as_ref()
                        .is_some_and(|v: &Value| lkey(v) != lkey(name))
                    {
                        return Err(err("multiple packed buffers"));
                    }
                    buffer = Some(name.clone());
                    reads += 1;
                    raw[4] = var.clone();
                }
            }
            let shift = if ty(value) == "AstExprCall"
                && is_in(&value["func"], "band")
                && const_num(&value["args"][1]) == Some(255.0)
            {
                unparen(&value["args"][0])
            } else {
                value
            };
            if ty(shift) == "AstExprCall" && is_in(&shift["func"], "rshift") {
                if let Some(bits @ (8.0 | 16.0 | 24.0)) = const_num(&shift["args"][1]) {
                    raw[(bits as usize) / 8] = var.clone();
                }
            }
        }
    }
    if reads != 2 || raw.iter().any(Value::is_null) {
        return Err(err("packed word fields missing"));
    }
    let buffer = buffer.ok_or_else(|| err("packed buffer missing"))?;
    let initial = value_of(layout, &buffer)?;
    if ty(initial) != "AstExprCall"
        || !is_in(&initial["func"], "fromstring")
        || ty(unparen(&initial["args"][0])) != "AstExprConstantString"
    {
        return Err(err("packed buffer is not literal"));
    }
    let bytes = vm.eval(&initial["args"][0], &mut env).map_err(vmerr)?;
    env.declare(lkey(&buffer).into(), bytes);
    let lib = V::table();
    lib.set(
        V::bytes(b"readu32"),
        V::host("packed.readu32", |_, args| {
            let Some(V::Str(bytes)) = args.first() else {
                return Err(crate::luavm::unsupported("packed bytes missing"));
            };
            let at = args
                .get(1)
                .ok_or_else(|| crate::luavm::unsupported("packed offset missing"))?
                .integer()?;
            let at = usize::try_from(at)
                .map_err(|_| crate::luavm::unsupported("negative packed offset"))?;
            let end = at
                .checked_add(4)
                .ok_or_else(|| crate::luavm::unsupported("packed offset overflow"))?;
            let word = bytes
                .get(at..end)
                .ok_or_else(|| crate::luavm::unsupported("packed read outside buffer"))?;
            Ok(vec![V::Num(
                u32::from_le_bytes(word.try_into().unwrap()) as f64
            )])
        }),
    )
    .map_err(vmerr)?;
    vm.globals.set(V::bytes(b"buffer"), lib).map_err(vmerr)?;
    let mut roles = json!({"UP":f["args"][2],"ENV":layout["role_local"]["ENV"]});
    let mut descriptor_locals = vec![];
    let mut pc = None;
    for s in body(f) {
        if ty(s) != "AstStatLocal" {
            continue;
        }
        for (var, value) in array(&s["vars"]).iter().zip(array(&s["values"])) {
            let value = unparen(value);
            if let Some(field) = numeric_member(value, &f["args"][1]) {
                descriptor_locals.push((var.clone(), field));
            }
            for (role, field) in [("KGET", "constant_reader"), ("IMP", "import_reader")] {
                if numeric_member(value, &f["args"][0]) == layout["numeric_fields"][field].as_i64()
                {
                    roles[role] = var.clone();
                }
            }
            if ty(value) == "AstExprCall"
                && is_in(&value["func"], "create")
                && numeric_member(&value["args"][0], &f["args"][0])
                    == layout["numeric_fields"]["max_stack"].as_i64()
            {
                roles["REGS"] = var.clone();
            }
            if const_num(value) == Some(-1.0)
                || ty(value) == "AstExprUnary"
                    && value["op"] == "Minus"
                    && const_num(&value["expr"]) == Some(1.0)
            {
                roles["TOP"] = var.clone();
            }
            if const_num(value) == Some(0.0)
                && walk(&lp["condition"])
                    .into_iter()
                    .any(|(n, _)| loc_of(n).map(lkey) == Some(lkey(var)))
            {
                pc = Some(var.clone());
            }
        }
    }
    let pc = pc.ok_or_else(|| err("packed program counter missing"))?;
    roles["NXT"] = pc.clone();
    for role in ["REGS", "UP", "KGET", "IMP", "TOP"] {
        if roles[role].is_null() {
            return Err(err(format!("packed role {role} missing")));
        }
    }
    for role in ["A", "B", "C", "RF", "HF", "AUX", "ALT"] {
        roles[role] = json!({"name":role,"location":format!("packed:{role}")});
    }
    let mut branches = BTreeMap::new();
    let mut current = dispatch;
    loop {
        if ty(current) == "AstStatBlock" && array(&current["body"]).len() == 1 {
            current = &current["body"][0];
        }
        let Some((key, n)) = eq_info(&current["condition"]) else {
            break;
        };
        if lkey(key) != lkey(op) || n.fract() != 0.0 {
            return Err(err("packed opcode comparison changed"));
        }
        if branches
            .insert(n as i64, current["thenbody"].clone())
            .is_some()
        {
            return Err(err("duplicate packed opcode"));
        }
        current = &current["elsebody"];
    }
    let classifier = Classifier::new(
        &json!({"cached_frame":true,"packed_frame":true,"role_local":roles}),
        Default::default(),
        vm.deadline,
    );
    Ok(Some(Frame {
        prefix,
        descriptors: descriptors.into_iter().collect(),
        descriptor_locals,
        raw,
        pc,
        branches,
        classifier,
        env,
        vm,
    }))
}

// Propose an encoding from the reference operand contract; accept it only after
// the original handler matches the reference on varied values and side effects.
fn adapter(name: &str, raw: &[i64; 5]) -> Vec<Value> {
    let mut args = vec![field("A"), field("B"), field("C"), number(raw[4] as f64)];
    if matches!(name, "LOADK" | "NEWTABLE" | "DUPTABLE") {
        args[3] = field("RF");
    }
    if name == "LOADN" {
        args[3] = binary("Mod", field("RF"), number(4294967296.0));
    }
    if matches!(
        name,
        "GETIMPORT" | "GETGLOBAL" | "SETGLOBAL" | "GETTABLEKS" | "SETTABLEKS" | "SELF"
    ) {
        args[3] = field("AUX");
    }
    if matches!(name, "JUMP" | "JUMPIF" | "JUMPIFNOT" | "LOADB") {
        args[3] = field("ALT");
    }
    if matches!(name, "JUMPIF" | "JUMPIFNOT") {
        args[1] = number(raw[2] as f64);
    }
    if matches!(
        name,
        "JUMPIFEQ" | "JUMPIFNOTEQ" | "JUMPIFLE" | "JUMPIFLT" | "JUMPIFNOTLE" | "JUMPIFNOTLT"
    ) {
        args[1] = field("AUX");
        args[2] = number(raw[3] as f64);
        args[3] = field("ALT");
    }
    if matches!(name, "JUMPXEQK" | "JUMPXEQKB" | "JUMPXEQKNIL") {
        args[1] = number(raw[2] as f64);
        args[2] = binary(
            "Add",
            binary("Mul", bit("rshift", field("AUX"), 31.0), number(2.0)),
            if name == "JUMPXEQKB" {
                bit("band", field("AUX"), 1.0)
            } else {
                number(0.0)
            },
        );
        args[3] = binary(
            "Add",
            binary("Mul", field("ALT"), number(65536.0)),
            if name == "JUMPXEQK" {
                bit("band", field("AUX"), 65535.0)
            } else {
                number(0.0)
            },
        );
    }
    args
}

fn classify(
    frame: &mut Frame,
    raw: &[i64; 5],
    cache: &mut BTreeMap<Vec<i64>, String>,
) -> Result<String> {
    let branch = frame
        .branches
        .get(&raw[0])
        .ok_or_else(|| err(format!("unknown packed opcode {}", raw[0])))?;
    let mut key = vec![raw[0]];
    for i in 2..5 {
        if walk(branch)
            .into_iter()
            .any(|(n, _)| eq_info(n).is_some_and(|(l, _)| lkey(l) == lkey(&frame.raw[i])))
        {
            key.extend([i as i64, raw[i]]);
        }
    }
    if let Some(name) = cache.get(&key) {
        return Ok(name.clone());
    }
    let mut names = vec![];
    for name in refspec::specs()
        .into_iter()
        .filter(|n| n != "NOP" && !n.starts_with("CALL_") && n != "TAILCALL")
    {
        let mut statements =
            vec![json!({"type":"AstStatLocal","vars":frame.raw[1..],"values":adapter(&name,raw)})];
        statements.extend(array(&branch["body"]).iter().cloned());
        if frame.classifier.matches(
            &Runner::Block(json!({"type":"AstStatBlock","body":statements})),
            &name,
            None,
            None,
            true,
        )? {
            names.push(name);
        }
    }
    if names.len() != 1 {
        return Err(err(format!(
            "packed opcode {} fields {:?} matches {:?}",
            raw[0],
            &raw[1..],
            names
        )));
    }
    let name = names.pop().unwrap();
    cache.insert(key, name.clone());
    Ok(name)
}

fn instruction(name: &str, raw: &[i64; 5], rs: i64) -> Result<Value> {
    let mut a = json!({"A":raw[1],"B":raw[2],"C":raw[3],"rf":0,"Hf":0,"aux":0});
    match name {
        "LOADN" => a["rf"] = json!(raw[4] as i32),
        "LOADK" | "DUPTABLE" => a["rf"] = json!(raw[4]),
        "NEWTABLE" => a["aux"] = json!(raw[4]),
        "GETIMPORT" | "GETGLOBAL" | "SETGLOBAL" | "GETTABLEKS" | "SETTABLEKS" | "SELF" => {
            a["aux"] = json!(raw[4])
        }
        "LOADB" if !(0..=1).contains(&raw[2]) => return Err(err("invalid packed boolean operand")),
        "JUMPIFEQ" | "JUMPIFNOTEQ" | "JUMPIFLE" | "JUMPIFLT" | "JUMPIFNOTLE" | "JUMPIFNOTLT" => {
            a["aux"] = json!(raw[2])
        }
        "JUMPXEQK" | "JUMPXEQKB" | "JUMPXEQKNIL" => {
            a["aux"] = json!(
                ((raw[3] & 2) << 30)
                    | if name == "JUMPXEQK" {
                        raw[4] & 65535
                    } else if name == "JUMPXEQKB" {
                        raw[3] & 1
                    } else {
                        0
                    }
            )
        }
        _ => {}
    }
    Ok(json!([name, decode::unshift_args(name, &a, rs)?]))
}

pub fn attach(program: &mut Value, layout: &Value, scalars: &Value) -> Result<()> {
    if !program["protos"].as_object().is_some_and(|ps| {
        ps.values()
            .any(|p| p["decoded"].as_object().is_some_and(|d| d.is_empty()))
    }) {
        return Ok(());
    }
    let Some(mut frame) = find(program, layout, scalars)? else {
        return Ok(());
    };
    let mut cache = BTreeMap::new();
    let descriptors = std::mem::take(&mut frame.descriptors);
    let mut pending = vec![];
    for (pid, desc) in descriptors {
        let count = match desc.get(&V::Num(2.0)).map_err(vmerr)? {
            V::Num(n) if n.is_finite() && n.fract() == 0.0 && (1.0..=200000.0).contains(&n) => {
                n as i64
            }
            _ => return Err(err("invalid packed instruction count")),
        };
        for (var, index) in &frame.descriptor_locals {
            frame.env.declare(
                lkey(var).into(),
                desc.get(&V::Num(*index as f64)).map_err(vmerr)?,
            );
        }
        let rs = program["protos"][&pid]["rs"].as_i64().unwrap_or(0);
        let mut decoded = Map::new();
        let mut trace = vec![];
        for pc in 0..count {
            frame.env.declare(lkey(&frame.pc).into(), V::Num(pc as f64));
            frame.vm.steps = 0;
            for statement in &frame.prefix {
                frame
                    .vm
                    .exec_stat(statement, &mut frame.env)
                    .map_err(vmerr)?;
            }
            if frame
                .env
                .get(lkey(&frame.pc))
                .ok_or_else(|| err("packed counter missing"))?
                .integer()
                .map_err(vmerr)?
                != pc + 1
            {
                return Err(err("packed instruction stride changed"));
            }
            let mut raw = [0i64; 5];
            for (i, var) in frame.raw.iter().enumerate() {
                raw[i] = frame
                    .env
                    .get(lkey(var))
                    .ok_or_else(|| err("packed field missing"))?
                    .integer()
                    .map_err(vmerr)?;
            }
            if raw[..4].iter().any(|v| !(0..=255).contains(v))
                || !(0..=u32::MAX as i64).contains(&raw[4])
            {
                return Err(err("invalid packed word"));
            }
            let name = classify(&mut frame, &raw, &mut cache)?;
            let jump = name.starts_with("JUMP") || name == "LOADB" && raw[3] != 0;
            let alt = if jump {
                if name.starts_with("JUMPXEQ") {
                    raw[4] >> 16
                } else {
                    raw[4]
                }
            } else {
                i64::from(NONE as u32)
            };
            if jump && !(0..count).contains(&alt) {
                return Err(err(format!(
                    "prototype {pid}: packed jump {alt} outside 0..{count}"
                )));
            }
            let nxt = if pc + 1 < count {
                pc + 1
            } else {
                i64::from(NONE as u32)
            };
            if pc + 1 == count && !matches!(name.as_str(), "RETURN" | "JUMP") {
                return Err(err("packed fallthrough lacks explicit return"));
            }
            let ins = instruction(&name, &raw, rs)?;
            let control = name == "RETURN" || name.starts_with("JUMP");
            let node = json!({"kind":if control {name.as_str()} else {"SIMPLE"},"ins":if control {vec![]} else {vec![ins.clone()]},"ctrl":if control {ins} else if jump {json!(["JUMP",{"A":0,"B":0,"C":0,"rf":0,"Hf":0,"aux":0}])} else {Value::Null},"nxt":nxt,"alt":alt,"rid":pc});
            decoded.insert(pc.to_string(), node);
            trace.push(json!({"pc":pc,"raw":raw,"operation":name}));
        }
        pending.push((pid, decoded, trace));
    }
    program["packed_count"] = json!(pending.len());
    for (pid, decoded, trace) in pending {
        let p = &mut program["protos"][&pid];
        p["decoded"] = Value::Object(decoded);
        p["entry"] = json!(0);
        p["packed"] = json!(trace);
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fixture(bytes: &[u8]) -> (Value, Value) {
        let source = format!(
            r#"
local bytes=buffer.fromstring({})
local descriptors={{}}
descriptors[55]={{0,2,0,0}}
local function run(p,desc,up,...)
 local r=table.create(p[1])
 local kget,imp=p[2],p[3]
 local offset,count,key,salt=desc[1],desc[2],desc[3],desc[4]
 local pc,top=0,-1
 while pc<count do
  local word=buffer.readu32(bytes,offset+pc*8)
  local aux=buffer.readu32(bytes,offset+pc*8+4)
  pc+=1
  local op=bit32.band(word,255)
  local a=bit32.band(bit32.rshift(word,8),255)
  local b=bit32.band(bit32.rshift(word,16),255)
  local c=bit32.rshift(word,24)
  if op==19 then r[a]=if aux>=2147483648 then aux-4294967296 else aux
  elseif op==27 then
   if b==0 then return table.unpack(r,a,top)
   elseif b==1 then return
   else return table.unpack(r,a,a+b-2) end
  else error("unknown") end
 end
end
local function make(p,up)
 local desc=descriptors[bit32.bxor(p[6],55)]
 if desc then return function(...) return run(p,desc,up,...) end end
end
"#,
            crate::decomp::lua_str(bytes)
        );
        let mut l = crate::loader::index_source(source.as_bytes()).unwrap();
        l["cached_frame"] = json!(true);
        l["MOD"] = json!({"body":l["root"]});
        l["numeric_fields"] = json!({"max_stack":1,"constant_reader":2,"import_reader":3});
        l["MK"] = l["root"]["body"][4]["func"].clone();
        let p = json!({"main":0,"protos":{"0":{"idx":0,"np":0,"va":0,"nup":0,"ms":1,"entry":0,"rs":0,"kids":[],"consts":{},"decoded":{}}}});
        (p, l)
    }

    #[test]
    fn packed_reader_lifts_signed_words_and_rejects_truncation() {
        // Two little-endian words: LOADN r0,-1; RETURN r0,1 value.
        let bytes = [19, 0, 0, 0, 255, 255, 255, 255, 27, 0, 2, 0, 0, 0, 0, 0];
        let (mut p, l) = fixture(&bytes);
        attach(&mut p, &l, &json!({})).unwrap();
        let text = crate::render::render(&p, None, false).unwrap()["text"]
            .as_str()
            .unwrap()
            .to_owned();
        let probe = format!("print((function()\n{text}end)())");
        let out =
            crate::sandbox::run_luau(probe.as_bytes(), Duration::from_secs(10), 128, 1).unwrap();
        assert_eq!(crate::astutil::latin1(&out).trim(), "-1");
        let (mut p, l) = fixture(&bytes[..15]);
        let before = p.clone();
        assert!(attach(&mut p, &l, &json!({}))
            .unwrap_err()
            .message
            .contains("outside buffer"));
        assert_eq!(p, before);
    }

    #[test]
    fn packed_early_returns_and_invalid_operands_are_rejected() {
        let bytes = [19, 0, 0, 0, 255, 255, 255, 255, 27, 0, 2, 0, 0, 0, 0, 0];
        let mut accepted = vec![];
        for (mutation, expected) in [
            ("return", "matches"),
            ("string-count", "count"),
            ("fractional-count", "count"),
            ("boolean", "boolean"),
        ] {
            let words = if mutation == "boolean" {
                [19, 0, 2, 0, 0, 0, 0, 0, 27, 0, 2, 0, 0, 0, 0, 0]
            } else {
                bytes
            };
            let (mut p, l) = fixture(&words);
            let source = l["text"].as_str().unwrap();
            let changed = match mutation {
                "return" => source.replace("else aux\n", "else aux; return\n"),
                "string-count" => source.replace("{0,2,0,0}", "{0,\"2\",0,0}"),
                "fractional-count" => source.replace("{0,2,0,0}", "{0,2.5,0,0}"),
                _ => source.replace(
                    "r[a]=if aux>=2147483648 then aux-4294967296 else aux",
                    "r[a]=b~=0; if c~=0 then pc=aux end",
                ),
            };
            assert_ne!(changed, source);
            let mut changed_layout = crate::loader::index_source(changed.as_bytes()).unwrap();
            changed_layout["cached_frame"] = json!(true);
            changed_layout["numeric_fields"] = l["numeric_fields"].clone();
            changed_layout["MOD"] = json!({"body":changed_layout["root"]});
            changed_layout["MK"] = changed_layout["root"]["body"][4]["func"].clone();
            let before = p.clone();
            match attach(&mut p, &changed_layout, &json!({})) {
                Ok(()) => accepted.push(mutation),
                Err(e) => {
                    assert!(e.message.contains(expected), "{mutation}: {e}");
                    assert_eq!(p, before);
                }
            }
        }
        assert!(accepted.is_empty(), "unexpectedly accepted: {accepted:?}");
    }

    #[test]
    fn packed_global_read_is_not_lifted_as_nil() {
        let bytes = [19, 0, 0, 0, 0, 0, 0, 0, 27, 0, 2, 0, 0, 0, 0, 0];
        let (mut p, l) = fixture(&bytes);
        let source = l["text"]
            .as_str()
            .unwrap()
            .replace(
                "local descriptors={}",
                "local descriptors,environment={},{}",
            )
            .replace(
                "r[a]=if aux>=2147483648 then aux-4294967296 else aux",
                "r[a]=environment[kget(aux)]",
            );
        let mut layout = crate::loader::index_source(source.as_bytes()).unwrap();
        layout["cached_frame"] = json!(true);
        layout["numeric_fields"] = l["numeric_fields"].clone();
        layout["role_local"]["ENV"] = layout["root"]["body"][1]["vars"][1].clone();
        layout["MOD"] = json!({"body":layout["root"]});
        layout["MK"] = layout["root"]["body"][4]["func"].clone();
        p["protos"]["0"]["consts"] = json!({"0":["s",[112,114,105,110,116]]});
        attach(&mut p, &layout, &json!({})).unwrap();
        let text = crate::render::render(&p, None, false).unwrap()["text"]
            .as_str()
            .unwrap()
            .to_owned();
        let probe = format!("assert((function()\n{text}end)()==print);print('global retained')");
        let out =
            crate::sandbox::run_luau(probe.as_bytes(), Duration::from_secs(10), 128, 1).unwrap();
        assert_eq!(crate::astutil::latin1(&out).trim(), "global retained");
    }
}
