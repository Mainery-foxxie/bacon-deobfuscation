//! Preserve native-only prototype bodies with decoded constants and explicit capture adapters.
use crate::{
    astutil::{self, lkey, unparen, walk, Src},
    error::{Error, Result},
    loader::{array, const_num, loc_of, ty},
    luavm::{Env, Interp, LuaValue},
};
use serde_json::{json, Value};
use std::collections::{BTreeMap, BTreeSet};

fn err(message: impl Into<String>) -> Error {
    Error::new("native", message)
}
fn integer(n: &Value) -> Option<i64> {
    const_num(n).filter(|v| v.fract() == 0.0).map(|v| v as i64)
}

pub fn attach(program: &mut Value, layout: &Value) -> Result<()> {
    let Some(bodies) = layout["native_bodies"].as_object() else {
        return Ok(());
    };
    let source = Src::new(
        layout["text"]
            .as_str()
            .ok_or_else(|| err("native source missing"))?,
    )?;
    let mapper = &layout["funcs"][lkey(&layout["role_local"]["PROTOMAP"])];
    let mut vm = Interp::new(1000);
    let mut mapped = BTreeMap::new();
    for pid in program["protos"]
        .as_object()
        .ok_or_else(|| err("prototype table missing"))?
        .keys()
    {
        vm.steps = 0;
        let id = pid
            .parse::<i64>()
            .map_err(|_| err("invalid prototype id"))?;
        let result = vm
            .call(
                LuaValue::function(mapper.clone(), Env::default().cells),
                vec![LuaValue::Num(id as f64)],
            )
            .map_err(|e| err(e.to_string()))?;
        let key = result
            .first()
            .ok_or_else(|| err("prototype map returned nothing"))?
            .integer()
            .map_err(|e| err(e.to_string()))?;
        if mapped.insert(key, id).is_some() {
            return Err(err("prototype mapping collision"));
        }
    }
    let mut selected = BTreeMap::new();
    for (key, row) in bodies {
        let key = key.parse::<i64>().map_err(|_| err("invalid native key"))?;
        let pid = *mapped
            .get(&key)
            .ok_or_else(|| err("native implementation has no prototype"))?;
        if program["protos"][pid.to_string()]["decoded"]
            .as_object()
            .is_some_and(|d| d.is_empty())
        {
            selected.insert(pid, row);
        }
    }
    if selected.is_empty() {
        return Ok(());
    }
    // Dependency names must match the original bytes copied into the output.
    let original = astutil::parse_ast(&source.bytes)?;
    let original_nodes = walk(&original)
        .into_iter()
        .map(|(n, _)| n)
        .collect::<Vec<_>>();
    let mut needed = BTreeMap::<String, Value>::new();
    let mut names = BTreeMap::<String, String>::new();
    for (role, name) in [
        ("PROTOS", "__bg_nativeProtos"),
        ("MK", "__bg_native_make"),
        ("ENV", "__bg_native_env"),
    ] {
        names.insert(lkey(&layout["role_local"][role]).to_owned(), name.into());
    }
    let init = lkey(&layout["role_local"]["PROTOINIT"]);
    let mut pending = selected
        .values()
        .map(|r| r["block"].clone())
        .collect::<Vec<_>>();
    while let Some(node) = pending.pop() {
        let (a, b) = source.span(&node)?;
        for &n in &original_nodes {
            if ty(n) != "AstExprLocal" {
                continue;
            }
            let span = source.span(n)?;
            if span.0 < a || span.1 > b {
                continue;
            }
            let local = &n["local"];
            let key = lkey(local);
            let at = source.span(local)?.0;
            if (a..b).contains(&at)
                || names.contains_key(key)
                || key == init
                || needed.contains_key(key)
            {
                continue;
            }
            let statement = &layout["local_decl"][key][0];
            if !matches!(ty(statement), "AstStatLocal" | "AstStatLocalFunction") {
                return Err(err(format!(
                    "native dependency {} is unresolved",
                    local["name"]
                )));
            }
            let name = format!("__bg_helper{}", needed.len());
            names.insert(key.to_owned(), name);
            needed.insert(key.to_owned(), statement.clone());
            pending.push(statement.clone());
        }
    }
    let mut tag = None;
    let mut template_tag = None;
    for statement in needed.values() {
        for (n, _) in walk(statement) {
            if ty(n) != "AstExprBinary" || n["op"] != "CompareEq" {
                continue;
            }
            for (test, value) in [(&n["left"], &n["right"]), (&n["right"], &n["left"])] {
                let Some(local) = loc_of(value) else {
                    continue;
                };
                let test = unparen(test);
                if ty(test) == "AstExprCall"
                    && unparen(&test["func"])["global"] == "rawget"
                    && integer(&test["args"][1]) == Some(4)
                {
                    tag = Some(lkey(local).to_owned());
                }
                if ty(test) == "AstExprIndexExpr" && integer(&test["index"]) == Some(1) {
                    template_tag = Some(lkey(local).to_owned());
                }
            }
        }
    }
    if let Some(key) = &tag {
        names.insert(key.clone(), "__bg_native_tag".into());
    }
    if let Some(key) = &template_tag {
        names.insert(key.clone(), "__bg_template_tag".into());
    }
    let handler = layout["numeric_fields"]["native_handler"]
        .as_i64()
        .ok_or_else(|| err("native handler field missing"))?;
    let direct = layout["numeric_fields"]["native_direct"].as_i64();
    let proto_key = lkey(&layout["role_local"]["PROTOS"]);
    let rewrite = |node: &Value| -> Result<String> {
        let (start, end) = source.span(node)?;
        let mut edits = Vec::new();
        for (n, _) in walk(node) {
            if ty(n) == "AstStatExpr" {
                let c = unparen(&n["expr"]);
                if ty(c) == "AstExprCall" && loc_of(&c["func"]).map(lkey) == Some(init) {
                    edits.push((source.span(n)?, String::new()));
                    continue;
                }
            }
            if ty(n) == "AstExprIndexExpr" {
                let base = unparen(&n["expr"]);
                if loc_of(&base["expr"]).map(lkey) == Some(proto_key)
                    && ty(base) == "AstExprIndexExpr"
                {
                    if let Some(id) = integer(&base["index"]).and_then(|k| mapped.get(&k)) {
                        let slot = integer(&n["index"]);
                        if slot == Some(handler) || slot == direct {
                            edits.push((
                                source.span(n)?,
                                format!(
                                    "__bg_nativeProtos[{id}].{}",
                                    if slot == Some(handler) {
                                        "run"
                                    } else {
                                        "direct"
                                    }
                                ),
                            ));
                            continue;
                        }
                    }
                }
                if loc_of(&n["expr"]).map(lkey) == Some(proto_key) {
                    let id = integer(&n["index"])
                        .and_then(|k| mapped.get(&k))
                        .ok_or_else(|| err("dynamic native child prototype"))?;
                    if !selected.contains_key(id) {
                        return Err(err(format!("native body refers to record-only child {id}; a closure capture and return adapter is required")));
                    }
                    edits.push((source.span(n)?, format!("__bg_nativeProtos[{id}]")));
                    continue;
                }
            }
            let local = if ty(n) == "AstExprLocal" {
                Some(&n["local"])
            } else if ty(n) == "AstLocal" {
                Some(n)
            } else {
                None
            };
            if let Some(new) = local.and_then(|l| names.get(lkey(l))) {
                let span = source.span(n)?;
                if span.0 >= start && span.1 <= end {
                    edits.push((span, new.clone()));
                }
            }
        }
        for &n in &original_nodes {
            let local = if ty(n) == "AstExprLocal" {
                Some(&n["local"])
            } else if ty(n) == "AstLocal" {
                Some(n)
            } else {
                None
            };
            if let Some(new) = local.and_then(|l| names.get(lkey(l))) {
                let span = source.span(n)?;
                if span.0 >= start && span.1 <= end {
                    edits.push((span, new.clone()));
                }
            }
        }
        edits.sort_by_key(|((a, b), _)| (*a, std::cmp::Reverse(*b)));
        edits.dedup();
        let mut kept = Vec::new();
        let mut boundary = start;
        for edit in edits {
            if edit.0 .0 >= boundary {
                boundary = edit.0 .1;
                kept.push(edit);
            }
        }
        let mut bytes = source.bytes[start..end].to_vec();
        for ((a, b), text) in kept.into_iter().rev() {
            bytes.splice(a - start..b - start, astutil::unlatin1(&text)?);
        }
        Ok(astutil::latin1(&bytes))
    };
    let mut text=String::from("-- Native bodies retained where the image contains no VM records.\nlocal __bg_nativeProtos = {}\nlocal __bg_native_env = getfenv()\nlocal __bg_template_tag, __bg_import_tag, __bg_nil = {}, {}, {}\n");
    let mut helpers = needed
        .iter()
        .filter(|(k, _)| Some(*k) != tag.as_ref() && Some(*k) != template_tag.as_ref())
        .map(|(_, v)| v)
        .collect::<Vec<_>>();
    helpers.sort_by_key(|n| source.span(n).map(|p| p.0).unwrap_or(usize::MAX));
    helpers.dedup_by(|a, b| a["location"] == b["location"]);
    for helper in helpers {
        text.push_str(&rewrite(helper)?);
        text.push('\n');
    }
    for (pid, _) in &selected {
        let p = &program["protos"][pid.to_string()];
        let mut constants = Vec::new();
        for (id, c) in p["consts"]
            .as_object()
            .ok_or_else(|| err("native constants missing"))?
        {
            constants.push(format!("[{id}]={}", literal(c)?));
        }
        text.push_str(&format!("__bg_nativeProtos[{pid}]={{parameters={},registerBase={},stackSize={},constants={{{}}},imports={{}}}}\n",p["np"],p["rs"],p["ms"],constants.join(",")));
    }
    text.push_str(r#"
local function __bg_constant(p, index)
    local value = p.constants[index]
    assert(value ~= nil, "missing decoded native constant")
    if value == __bg_nil then return nil end
    return value
end
local function __bg_import(p, aux)
    local cached = p.imports[aux]
    if cached ~= nil then return cached end
    local count = bit32.rshift(aux, 30)
    local value = __bg_native_env[__bg_constant(p, bit32.band(bit32.rshift(aux, 20), 1023))]
    if count >= 2 and value ~= nil then value = value[__bg_constant(p, bit32.band(bit32.rshift(aux, 10), 1023))] end
    if count >= 3 and value ~= nil then value = value[__bg_constant(p, bit32.band(aux, 1023))] end
    if value ~= nil then p.imports[aux] = value end
    return value
end
local function __bg_native_make(p, captures)
    assert(p and p.run, "missing native prototype implementation")
    local function constant(index) return __bg_constant(p, index) end
    local function import(aux) return __bg_import(p, aux) end
    return function(...)
        local results
        if p.direct then
            results = table.pack(p.run(constant, import, __bg_native_env, captures, ...))
        else
            local registers = p.registers or table.create(p.stackSize)
            p.registers = nil
            for i = 0, p.parameters - 1 do registers[p.registerBase + i] = select(i + 1, ...) end
            results = table.pack(p.run(registers, constant, import, __bg_native_env, captures, ...))
            assert(results[6] == nil, "native function signalled an invalid result")
            p.registers = registers
        end
        local count = results[1]
        if count == 0 then return end
        if count == -1 and not p.direct then return table.unpack(results[2], 1, results[2].n) end
        assert(type(count) == "number" and count >= 1 and count <= 4, "invalid native return count")
        return table.unpack(results, 2, count + 1)
    end
end
local function __bg_native_factory(id, captures)
    return __bg_native_make(__bg_nativeProtos[id], captures)
end
"#);
    let mut emitted = BTreeSet::new();
    for (pid, row) in &selected {
        let block = &row["block"];
        if emitted.insert(block["location"].as_str().unwrap_or_default()) {
            text.push_str(&rewrite(block)?);
            text.push('\n');
        }
        program["protos"][pid.to_string()]["native"] = json!(true);
    }
    program["native_prelude"] = json!(text);
    program["native_count"] = json!(selected.len());
    Ok(())
}

fn literal(c: &Value) -> Result<String> {
    Ok(match c[0].as_str() {
        Some("s") => crate::decomp::lua_str(&crate::ir::bytes(&c[1])?),
        Some("n") => crate::decomp::fmt_num(crate::model::decode_number(&c[1])?),
        Some("b") => c[1].to_string(),
        Some("z") => "__bg_nil".into(),
        Some("t") => format!(
            "{{__bg_template_tag,{{{}}}}}",
            array(&c[1])
                .iter()
                .map(|p| format!("{{{},{}}}", p[0], p[1]))
                .collect::<Vec<_>>()
                .join(",")
        ),
        Some("i") => format!(
            "{{__bg_import_tag,{{{}}}}}",
            array(&c[1])
                .iter()
                .map(Value::to_string)
                .collect::<Vec<_>>()
                .join(",")
        ),
        _ => return Err(err("unsupported decoded native constant")),
    })
}

#[cfg(test)]
mod output_native_tests {
    use super::*;

    #[test]
    fn record_child_requires_an_explicit_native_capture_and_return_adapter() {
        for expression in ["make(protos[2], {})", "protos[2][1]", "protos[2][2]"] {
            let source = format!("local protos, make, env\nlocal function map(id) return id end\nprotos[1] = function() return {expression} end\n");
            let root = astutil::parse_ast(source.as_bytes()).unwrap();
            let mapper = &root["body"][1];
            let mut layout = json!({
                "text": source,
                "role_local": {
                    "PROTOS": root["body"][0]["vars"][0],
                    "MK": root["body"][0]["vars"][1],
                    "ENV": root["body"][0]["vars"][2],
                    "PROTOMAP": mapper["name"],
                },
                "funcs": {},
                "native_bodies": {"1": {"block": root["body"][2]}},
                "numeric_fields": {"native_handler": 1, "native_direct": 2},
            });
            layout["funcs"][lkey(&mapper["name"])] = mapper["func"].clone();
            let mut program = json!({"protos": {
                "1": {"decoded": {}, "consts": {}, "np": 0, "rs": 0, "ms": 1},
                "2": {"decoded": {"0": {}}},
            }});
            let error = attach(&mut program, &layout).unwrap_err().to_string();
            assert!(error.contains("record-only child"), "{error}");
            assert!(program["native_prelude"].is_null());
            assert!(program["protos"]["1"]["native"].is_null());
        }
    }
}
