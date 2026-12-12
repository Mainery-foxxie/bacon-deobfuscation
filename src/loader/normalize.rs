//! Resolve immutable primitive aliases for analysis; every node keeps its source span.
use super::*;

#[cfg(test)]
mod tests {
    #[test]
    fn implicit_assignment_values_invalidate_primitive_aliases() {
        use crate::luavm::{Env, Interp, VmError};
        for rhs in ["0", "(function() return 0,nil end)()"] {
            let source = format!("local f=bit32.bxor;local sink;sink,f={rhs};return f(1,2)");
            let root = crate::astutil::parse_ast(source.as_bytes()).unwrap();
            let normalized = super::cached(&root);
            for node in [&root, &normalized] {
                let result = Interp::new(1000).exec_block(node, &mut Env::default());
                assert!(
                    matches!(result, Err(VmError::Lua(_))),
                    "{source}: {result:?}"
                );
            }
        }
    }

    #[test]
    fn native_source_retains_module_primitive_aliases() {
        use serde_json::{json, Value};
        let source="local bx=bit32.bxor;local protos={};local function map(id) return id end;local make,env,init;do local function run(k,imp,e,up,x) return 1,bx(x,3) end;protos[0][42]=run;protos[0][39]=true end";
        let root = super::cached(&crate::astutil::parse_ast(source.as_bytes()).unwrap());
        let (funcs, decl) = super::super::index(&root);
        let funcs: serde_json::Map<String, Value> =
            funcs.into_iter().map(|(k, v)| (k, v.clone())).collect();
        let decl: serde_json::Map<String, Value> = decl
            .into_iter()
            .map(|(k, (v, t))| (k, json!([v, t])))
            .collect();
        let body = &root["body"];
        let layout = json!({"text":source,"root":root,"funcs":funcs,"local_decl":decl,
            "role_local":{"PROTOMAP":body[2]["name"],"PROTOS":body[1]["vars"][0],"MK":body[3]["vars"][0],"ENV":body[3]["vars"][1],"PROTOINIT":body[3]["vars"][2]},
            "numeric_fields":{"native_handler":42,"native_direct":39},"native_bodies":{"0":{"block":body[4]}}});
        let mut program =
            json!({"main":0,"protos":{"0":{"np":1,"rs":0,"ms":2,"consts":{},"decoded":{}}}});
        crate::native::attach(&mut program, &layout).unwrap();
        let probe=format!("local __bg_native_tag={{}}\n{}\nassert(__bg_native_factory(0,{{}})(6)==5);print('alias preserved')",program["native_prelude"].as_str().unwrap());
        let output =
            crate::sandbox::run_luau(probe.as_bytes(), std::time::Duration::from_secs(10), 256, 1)
                .unwrap();
        assert_eq!(crate::astutil::latin1(&output).trim(), "alias preserved");
    }
}

pub(super) fn cached(root: &Value) -> Value {
    let mut definitions: HashMap<String, Vec<&Value>> = HashMap::new();
    let mut mutated = BTreeSet::new();
    for (n, _) in walk(root) {
        if matches!(ty(n), "AstStatLocal" | "AstStatAssign") {
            for (i, local) in array(&n["vars"]).iter().enumerate() {
                let local = if ty(n) == "AstStatLocal" {
                    Some(local)
                } else {
                    loc_of(local)
                };
                if let Some(local) = local {
                    let Some(value) = array(&n["values"]).get(i) else {
                        // Empty declarations may be initialized later; assignments still write nil or a return tail.
                        if ty(n) == "AstStatAssign" {
                            mutated.insert(lkey(local).to_owned());
                        }
                        continue;
                    };
                    definitions
                        .entry(lkey(local).into())
                        .or_default()
                        .push(unparen(value));
                }
            }
        }
        for target in match ty(n) {
            "AstStatAssign" => array(&n["vars"]).iter().collect(),
            "AstStatCompoundAssign" => vec![&n["var"]],
            _ => Vec::new(),
        } {
            let mut base = unparen(target);
            if ty(base) == "AstExprLocal" && ty(n) != "AstStatCompoundAssign" {
                continue;
            }
            while matches!(ty(base), "AstExprIndexExpr" | "AstExprIndexName") {
                base = unparen(&base["expr"]);
            }
            if let Some(local) = loc_of(base) {
                mutated.insert(lkey(local).to_owned());
            }
        }
    }
    fn resolve(
        n: &Value,
        defs: &HashMap<String, Vec<&Value>>,
        mutated: &BTreeSet<String>,
        depth: usize,
    ) -> Option<Value> {
        if depth > 16 {
            return None;
        }
        let n = unparen(n);
        match ty(n) {
            "AstExprLocal" => {
                let key = lkey(&n["local"]);
                if mutated.contains(key) {
                    return None;
                }
                let values = defs.get(key)?;
                if values.len() != 1 {
                    return None;
                }
                resolve(values[0], defs, mutated, depth + 1)
            }
            "AstExprGlobal"
                if matches!(
                    n["global"].as_str(),
                    Some(
                        "bit32"
                            | "table"
                            | "string"
                            | "buffer"
                            | "math"
                            | "rawget"
                            | "type"
                            | "tonumber"
                    )
                ) =>
            {
                Some(n.clone())
            }
            "AstExprTable" | "AstExprConstantNumber" | "AstExprConstantString" => Some(n.clone()),
            "AstExprIndexName" | "AstExprIndexExpr" => {
                let base = resolve(&n["expr"], defs, mutated, depth + 1)?;
                let key = if ty(n) == "AstExprIndexName" {
                    json!(n["index"])
                } else {
                    unparen(&n["index"])["value"].clone()
                };
                if ty(&base) == "AstExprTable" {
                    let mut sequence = 0;
                    for item in array(&base["items"]) {
                        let at = if item["key"].is_null() {
                            sequence += 1;
                            json!(sequence)
                        } else {
                            unparen(&item["key"])["value"].clone()
                        };
                        if at == key {
                            return resolve(&item["value"], defs, mutated, depth + 1);
                        }
                    }
                    None
                } else if let Some(key) = key.as_str() {
                    Some(
                        json!({"type":"AstExprIndexName","expr":base,"index":key,"location":n["location"]}),
                    )
                } else {
                    None
                }
            }
            _ => None,
        }
    }
    fn visit(
        n: &Value,
        defs: &HashMap<String, Vec<&Value>>,
        mutated: &BTreeSet<String>,
        vm: &mut crate::luavm::Interp,
    ) -> Value {
        if let Some(values) = n.as_array() {
            return json!(values
                .iter()
                .map(|n| visit(n, defs, mutated, vm))
                .collect::<Vec<_>>());
        }
        let Some(object) = n.as_object() else {
            return n.clone();
        };
        if ty(n) == "AstLocal" {
            return n.clone();
        }
        let mut v: Value = object
            .iter()
            .map(|(k, child)| {
                let value = if k == "vars" && ty(n) == "AstStatAssign" {
                    json!(array(child)
                        .iter()
                        .map(|target| {
                            if ty(unparen(target)) == "AstExprLocal" {
                                target.clone()
                            } else {
                                visit(target, defs, mutated, vm)
                            }
                        })
                        .collect::<Vec<_>>())
                } else {
                    visit(child, defs, mutated, vm)
                };
                (k.clone(), value)
            })
            .collect();
        if ty(n) == "AstStatReturn" {
            for (value, original) in v["list"]
                .as_array_mut()
                .into_iter()
                .flatten()
                .zip(array(&n["list"]))
            {
                if ty(original) == "AstExprGroup"
                    && matches!(ty(unparen(original)), "AstExprCall" | "AstExprVarargs")
                {
                    // A grouped returned call or vararg is adjusted to one result.
                    let expression = value.take();
                    *value = original.clone();
                    value["expr"] = expression;
                }
            }
        }
        if ty(&v) == "AstStatBlock" {
            let mut statements = array(&v["body"]).to_vec();
            let mut i = 0;
            while i + 1 < statements.len() {
                let (local, assign) = (&statements[i], &statements[i + 1]);
                if ty(local) == "AstStatLocal"
                    && array(&local["values"]).is_empty()
                    && array(&local["vars"]).len() != 10
                    && ty(assign) == "AstStatAssign"
                    && array(&local["vars"]).len() == array(&assign["vars"]).len()
                    && array(&local["vars"])
                        .iter()
                        .zip(array(&assign["vars"]))
                        .all(|(l, r)| loc_of(r).map(lkey) == Some(lkey(l)))
                {
                    let mut merged = local.clone();
                    merged["values"] = assign["values"].clone();
                    merged["location"] = json!(format!(
                        "{} - {}",
                        local["location"]
                            .as_str()
                            .unwrap()
                            .split(" - ")
                            .next()
                            .unwrap(),
                        assign["location"]
                            .as_str()
                            .unwrap()
                            .split(" - ")
                            .last()
                            .unwrap()
                    ));
                    statements[i] = merged;
                    statements.remove(i + 1);
                }
                i += 1;
            }
            v["body"] = json!(statements);
        }
        if ty(&v) == "AstExprGroup" {
            let mut inner = v["expr"].take();
            inner["location"] = n["location"].clone();
            return inner;
        }
        let original_location = n["location"].clone();
        if matches!(
            ty(&v),
            "AstExprLocal" | "AstExprIndexName" | "AstExprIndexExpr"
        ) {
            if let Some(mut primitive) = resolve(&v, defs, mutated, 0) {
                if matches!(ty(&primitive), "AstExprGlobal" | "AstExprIndexName") {
                    primitive["location"] = original_location.clone();
                    v = primitive;
                }
            }
        }
        let numeric = |v: &Value| ty(v) == "AstExprConstantNumber";
        let evaluable = match ty(&v) {
            "AstExprBinary" => {
                numeric(&v["left"])
                    && numeric(&v["right"])
                    && matches!(v["op"].as_str(), Some("Add" | "Sub" | "Mul" | "Mod"))
            }
            "AstExprUnary" => v["op"] == "Minus" && numeric(&v["expr"]),
            "AstExprCall" => {
                ty(&v["func"]) == "AstExprIndexName"
                    && v["func"]["expr"]["global"] == "bit32"
                    && array(&v["args"]).iter().all(numeric)
            }
            _ => false,
        };
        if evaluable {
            vm.steps = 0;
            if let Ok(crate::luavm::LuaValue::Num(number)) =
                vm.eval(&v, &mut crate::luavm::Env::default())
            {
                if number.is_finite() {
                    v = json!({"type":"AstExprConstantNumber","value":number,"location":original_location});
                }
            }
        }
        if ty(&v) == "AstExprBinary"
            && v["op"] == "Or"
            && loc_of(&v["left"])
                .map(lkey)
                .is_some_and(|key| loc_of(&v["right"]).map(lkey) == Some(key))
        {
            let mut left = v["left"].take();
            left["location"] = original_location;
            v = left;
        }
        if ty(&v) == "AstExprBinary"
            && matches!(
                v["op"].as_str(),
                Some(
                    "CompareEq"
                        | "CompareNe"
                        | "CompareGt"
                        | "CompareGe"
                        | "CompareLt"
                        | "CompareLe"
                )
            )
            && numeric(&v["left"])
            && !numeric(&v["right"])
        {
            let left = v["left"].take();
            v["left"] = v["right"].take();
            v["right"] = left;
            v["op"] = json!(match v["op"].as_str().unwrap() {
                "CompareGt" => "CompareLt",
                "CompareGe" => "CompareLe",
                "CompareLt" => "CompareGt",
                "CompareLe" => "CompareGe",
                op => op,
            });
        }
        if ty(&v) == "AstStatIf" {
            while v["condition"]["type"] == "AstExprUnary" && v["condition"]["op"] == "Not" {
                let inner = &v["condition"]["expr"];
                if ty(inner) == "AstExprBinary" {
                    let op = match inner["op"].as_str() {
                        Some("CompareEq") => Some("CompareNe"),
                        Some("CompareNe") => Some("CompareEq"),
                        Some("CompareLe") => Some("CompareGt"),
                        Some("CompareGt") => Some("CompareLe"),
                        _ => None,
                    };
                    if let Some(op) = op {
                        let mut c = inner.clone();
                        c["op"] = json!(op);
                        v["condition"] = c;
                    } else {
                        break;
                    }
                } else if ty(inner) == "AstExprUnary" && inner["op"] == "Not" {
                    v["condition"] = inner["expr"].clone();
                } else {
                    break;
                }
            }
            if numeric(&v["condition"]["right"])
                && matches!(
                    v["condition"]["op"].as_str(),
                    Some("CompareNe" | "CompareGt")
                )
            {
                let mut other = v["elsebody"].take();
                if ty(&other) != "AstStatBlock" {
                    other = json!({"type":"AstStatBlock","location":v["location"],"body":if other.is_null(){vec![]}else{vec![other]}});
                }
                v["elsebody"] = v["thenbody"].take();
                v["thenbody"] = other;
                v["condition"]["op"] = json!(if v["condition"]["op"] == "CompareNe" {
                    "CompareEq"
                } else {
                    "CompareLe"
                });
            }
            if ty(&v["elsebody"]) == "AstStatBlock"
                && array(&v["elsebody"]["body"]).len() == 1
                && ty(&v["elsebody"]["body"][0]) == "AstStatIf"
            {
                v["elsebody"] = v["elsebody"]["body"][0].take();
            }
        }
        v
    }
    let normalized = visit(
        root,
        &definitions,
        &mutated,
        &mut crate::luavm::Interp::new(100),
    );
    expand_partitioned_controllers(&normalized)
}

fn expand_partitioned_controllers(root: &Value) -> Value {
    let (functions, declarations) = index(root);
    let mut references = BTreeMap::<String, usize>::new();
    for (n, _) in walk(root) {
        if let Some(local) = loc_of(n).filter(|_| ty(n) == "AstExprLocal") {
            *references.entry(lkey(local).to_owned()).or_default() += 1;
        }
    }
    fn substitute(n: &Value, args: &BTreeMap<String, Value>) -> Value {
        if ty(n) == "AstLocal" {
            return args.get(lkey(n)).cloned().unwrap_or_else(|| n.clone());
        }
        match n {
            Value::Object(m) => m
                .iter()
                .map(|(k, v)| (k.clone(), substitute(v, args)))
                .collect(),
            Value::Array(a) => json!(a.iter().map(|v| substitute(v, args)).collect::<Vec<_>>()),
            _ => n.clone(),
        }
    }
    let expand = |f: &Value| -> Option<Value> {
        let statements = body(f);
        if statements.len() != 3 || array(&f["args"]).len() < 16 || f["vararg"] != false {
            return None;
        }
        let fetch = &statements[0];
        let result = &statements[2];
        let value = unparen(first(&fetch["values"]));
        let call = first(&result["list"]);
        if ty(fetch) != "AstStatLocal"
            || array(&fetch["vars"]).len() != 1
            || array(&fetch["values"]).len() != 1
            || ty(value) != "AstExprIndexExpr"
            || ty(result) != "AstStatReturn"
            || array(&result["list"]).len() != 1
            || ty(call) != "AstExprCall"
            || loc_of(&call["func"]).map(lkey) != Some(lkey(first(&fetch["vars"])))
        {
            return None;
        }
        let params = array(&f["args"]);
        if array(&call["args"]).len() != params.len()
            || !params
                .iter()
                .zip(array(&call["args"]))
                .all(|(p, v)| loc_of(v).map(lkey) == Some(lkey(p)))
        {
            return None;
        }
        // Only a nil guard on the private, nonnil helper is unreachable for a matched opcode.
        let guard = &statements[1];
        let condition = unparen(&guard["condition"]);
        if ty(guard) != "AstStatIf"
            || nil_eq(condition).map(lkey) != Some(lkey(first(&fetch["vars"])))
            || !guard["elsebody"].is_null()
        {
            return None;
        }
        let selector = unparen(&value["index"]);
        let modulo = ty(selector) == "AstExprBinary"
            && selector["op"] == "Mod"
            && loc_of(&selector["left"]).map(lkey) == Some(lkey(&params[0]))
            && const_num(&selector["right"]) == Some(3.0);
        let band = ty(selector) == "AstExprCall"
            && selector["self"] == false
            && is_in(&selector["func"], "band")
            && ty(&selector["func"]["expr"]) == "AstExprGlobal"
            && selector["func"]["expr"]["global"] == "bit32"
            && array(&selector["args"]).len() == 2
            && const_num(nth(&selector["args"], 1)) == Some(3.0)
            && loc_of(first(&selector["args"])).map(lkey) == Some(lkey(&params[0]));
        if !modulo && !band {
            return None;
        }
        let count = if modulo { 3 } else { 4 };
        let table_local = loc_of(&value["expr"])?;
        // A sole read forbids writes, aliases, escapes and metatable changes to this constructor.
        if references.get(lkey(table_local)) != Some(&1) {
            return None;
        }
        let (decl, _) = declarations.get(lkey(table_local))?;
        if ty(decl) != "AstStatLocal" || array(&decl["vars"]).len() != array(&decl["values"]).len()
        {
            return None;
        }
        let table = array(&decl["vars"])
            .iter()
            .zip(array(&decl["values"]))
            .find(|(p, _)| lkey(p) == lkey(table_local))?
            .1;
        let table = unparen(table);
        let entries = table_items(table);
        if ty(table) != "AstExprTable"
            || entries.len() != count
            || array(&table["items"]).len() != count
        {
            return None;
        }
        let mut partitions = BTreeSet::new();
        let mut handlers = BTreeMap::new();
        for entry in entries {
            let partition = entry[0].as_i64()?;
            if !(0..count as i64).contains(&partition) || !partitions.insert(partition) {
                return None;
            }
            let helper = if ty(unparen(&entry[1])) == "AstExprFunction" {
                unparen(&entry[1])
            } else {
                let local = loc_of(&entry[1])?;
                if references.get(lkey(local)) != Some(&1) {
                    return None;
                }
                *functions.get(lkey(local))?
            };
            if array(&helper["args"]).len() != params.len() || helper["vararg"] != false {
                return None;
            }
            let body = body(helper);
            let dispatch = body.first()?;
            let chain = handler_chain(dispatch, first(&helper["args"])).ok()?;
            if chain.is_empty() || body[1..].iter().any(|n| ty(n) != "AstStatReturn") {
                return None;
            }
            let args = array(&helper["args"])
                .iter()
                .zip(params)
                .map(|(p, v)| (lkey(p).to_owned(), v.clone()))
                .collect();
            for branch in chain {
                let op = branch[0].as_i64()?;
                if !(0..=u32::MAX as i64).contains(&op)
                    || (if modulo { op % 3 } else { op & 3 }) != partition
                {
                    return None;
                }
                let mut block = substitute(&branch[1], &args);
                for statement in &body[1..] {
                    block["body"]
                        .as_array_mut()?
                        .push(substitute(statement, &args));
                }
                if handlers.insert(op, block).is_some() {
                    return None;
                }
            }
        }
        // Retain the complete original wrapper for unknown, fractional and negative opcodes.
        let mut tail = f["body"].clone();
        for (op, block) in handlers.into_iter().rev() {
            tail = json!({"type":"AstStatIf","location":f["location"],"condition":{"type":"AstExprBinary","op":"CompareEq","left":{"type":"AstExprLocal","local":params[0],"location":params[0]["location"]},"right":{"type":"AstExprConstantNumber","value":op,"location":params[0]["location"]}},"thenbody":block,"elsebody":tail});
        }
        let mut updated = f.clone();
        updated["body"]["body"] = json!([tail]);
        Some(updated)
    };
    fn visit(n: &Value, expand: &impl Fn(&Value) -> Option<Value>) -> Value {
        if ty(n) == "AstExprFunction" {
            if let Some(v) = expand(n) {
                return v;
            }
        }
        match n {
            Value::Object(m) => m
                .iter()
                .map(|(k, v)| (k.clone(), visit(v, expand)))
                .collect(),
            Value::Array(a) => json!(a.iter().map(|v| visit(v, expand)).collect::<Vec<_>>()),
            _ => n.clone(),
        }
    }
    visit(root, &expand)
}
