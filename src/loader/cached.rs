//! Numeric VMs whose interpreter and reader initializer are sibling functions.
use super::*;

fn dispatch_loop(node: &Value) -> bool {
    if matches!(ty(node), "AstStatWhile" | "AstStatRepeat") {
        return true;
    }
    ty(node) == "AstStatFor"
        && const_num(&node["from"]) == Some(1.0)
        && const_num(&node["to"])
            .and_then(int)
            .is_some_and(|limit| limit > 0)
        && (node["step"].is_null() || const_num(&node["step"]) == Some(1.0))
        && !walk(&node["body"])
            .into_iter()
            .any(|(n, _)| loc_of(n).map(lkey) == Some(lkey(&node["var"])))
}

pub(super) fn find(root: &Value) -> Option<&Value> {
    let mut found = vec![];
    for (f, _) in walk(root) {
        if ty(f) != "AstExprFunction" || f["vararg"] != true || array(&f["args"]).len() != 2 {
            continue;
        }
        if walk(&f["body"]).into_iter().any(|(n, _)| {
            dispatch_loop(n)
                && body(n).windows(4).any(|w| {
                    ty(&w[0]) == "AstStatLocal"
                        && array(&w[0]["vars"]).len() == 2
                        && array(&w[0]["values"]).is_empty()
                        && ty(&w[1]) == "AstStatIf"
                        && ty(&w[2]) == "AstStatLocal"
                        && array(&w[2]["vars"]).len() == 10
                        && array(&w[2]["values"]).is_empty()
                        && matches!(ty(&w[3]), "AstStatIf" | "AstStatAssign")
                })
        }) {
            found.push(f);
        }
    }
    match found.as_slice() {
        [f] => Some(*f),
        _ => None,
    }
}

fn defining_function<'a>(a: &Analyzer<'a>, local: &Value) -> Result<&'a Value> {
    a.funcs
        .get(lkey(local))
        .copied()
        .or_else(|| a.assigned_function(local, a.module))
        .ok_or_else(|| err("cached frame: function definition missing"))
}

fn value_of<'a>(a: &Analyzer<'a>, local: &Value) -> Option<&'a Value> {
    let (s, _) = a.decl.get(lkey(local))?;
    array(&s["vars"])
        .iter()
        .zip(array(&s["values"]))
        .find(|(v, _)| lkey(v) == lkey(local))
        .map(|(_, v)| unparen(v))
}

fn field_alias(a: &Analyzer<'_>, v: &Value, proto: &Value) -> Option<i64> {
    numeric_member(v, proto).or_else(|| numeric_member(value_of(a, loc_of(v)?)?, proto))
}

fn put_role(a: &mut Analyzer<'_>, local: &Value, role: &str) -> Result<()> {
    a.out["roles"][lkey(local)] = json!(role);
    a.out["role_aliases"][lkey(local)] = json!(role);
    Ok(())
}

fn native_bodies(a: &mut Analyzer<'_>) -> Result<()> {
    let mut bodies = serde_json::Map::new();
    let mut handlers = BTreeSet::new();
    let mut flags = BTreeSet::new();
    let mut direct = BTreeSet::new();
    for block in body(a.module) {
        if ty(block) != "AstStatBlock" {
            continue;
        }
        for statement in array(&block["body"]) {
            if ty(statement) != "AstStatAssign" || array(&statement["vars"]).len() != 1 {
                continue;
            }
            let target = unparen(first(&statement["vars"]));
            if ty(target) != "AstExprIndexExpr" {
                continue;
            }
            let base = unparen(&target["expr"]);
            if ty(base) != "AstExprIndexExpr"
                || loc_of(&base["expr"]).map(lkey) != Some(lkey(a.local("PROTOS")))
            {
                continue;
            }
            let Some(key) = const_num(&base["index"]).and_then(int) else {
                continue;
            };
            let Some(slot) = const_num(&target["index"]).and_then(int) else {
                continue;
            };
            let value = unparen(first(&statement["values"]));
            if value["type"] == "AstExprConstantBool" && value["value"] == true {
                direct.insert(key);
                flags.insert(slot);
                continue;
            }
            let Some(local) = loc_of(value) else {
                continue;
            };
            let function = defining_function(a, local)?;
            if !function["vararg"].as_bool().unwrap_or(false) {
                continue;
            }
            handlers.insert(slot);
            if bodies
                .insert(
                    key.to_string(),
                    json!({"function":function,"local":local,"block":block,"assignment":statement}),
                )
                .is_some()
            {
                return Err(err("cached frame: duplicate native implementation"));
            }
        }
    }
    if bodies.is_empty() {
        return Ok(());
    }
    if handlers.len() != 1 || flags.len() > 1 {
        return Err(err("cached frame: ambiguous native slots"));
    }
    a.field("native_handler", *handlers.first().unwrap());
    if let Some(slot) = flags.first() {
        a.field("native_direct", *slot);
    }
    for (key, value) in &mut bodies {
        value["direct"] =
            json!(direct.contains(&key.parse::<i64>().map_err(|_| err("invalid native key"))?));
    }
    a.out["native_bodies"] = Value::Object(bodies);
    Ok(())
}

fn state_deltas(a: &mut Analyzer<'_>) -> Result<()> {
    let role_pair = |n: &Value, op: &str, left: &str, right: &str| {
        let n = unparen(n);
        ty(n) == "AstExprBinary"
            && n["op"] == op
            && ((a.role(&n["left"]) == Some(left) && a.role(&n["right"]) == Some(right))
                || (a.role(&n["left"]) == Some(right) && a.role(&n["right"]) == Some(left)))
    };
    let delta = |n: &Value| -> Option<i64> {
        let n = unparen(n);
        let function = unparen(&n["func"]);
        if ty(n) != "AstExprCall"
            || !is_in(function, "bxor")
            || function["expr"]["global"] != "bit32"
            || array(&n["args"]).len() != 2
            || a.role(first(&n["args"])) != Some("STATE")
        {
            return None;
        }
        let mut field = unparen(nth(&n["args"], 1));
        if ty(field) == "AstExprBinary"
            && field["op"] == "Or"
            && const_num(&field["right"]) == Some(0.0)
        {
            field = unparen(&field["left"]);
        }
        numeric_member(field, a.local("REC")).filter(|slot| *slot > 10)
    };
    let mut pairs = BTreeSet::new();
    for (statement, _) in walk(a.loop_node) {
        if ty(statement) != "AstStatAssign"
            || array(&statement["vars"]).len() != 1
            || array(&statement["values"]).len() != 1
            || a.role(first(&statement["vars"])) != Some("STATE")
        {
            continue;
        }
        let mut value = unparen(first(&statement["values"]));
        while ty(value) == "AstExprIfElse" {
            let n = value;
            value = unparen(&n["falseExpr"]);
            let condition = unparen(&n["condition"]);
            if ty(condition) != "AstExprBinary" || condition["op"] != "And" {
                continue;
            }
            let terms = [unparen(&condition["left"]), unparen(&condition["right"])];
            let valid_alt = |term: &Value| {
                ty(term) == "AstExprBinary"
                    && term["op"] == "CompareNe"
                    && ((a.role(&term["left"]) == Some("ALT")
                        && const_num(&term["right"]) == Some(4294967295.0))
                        || (a.role(&term["right"]) == Some("ALT")
                            && const_num(&term["left"]) == Some(4294967295.0)))
            };
            if !terms.iter().any(|term| valid_alt(term))
                || !terms
                    .iter()
                    .any(|term| role_pair(term, "CompareEq", "NXT", "ALT"))
            {
                continue;
            }
            let next = delta(&n["falseExpr"])
                .ok_or_else(|| err("cached frame: unsupported next-state delta"))?;
            let alt = delta(&n["trueExpr"])
                .ok_or_else(|| err("cached frame: unsupported alternate-state delta"))?;
            if next == alt
                || [next, alt].iter().any(|slot| {
                    Some(*slot) == a.out["sem_index"].as_i64()
                        || Some(*slot) == a.out["part_base"].as_i64()
                })
            {
                return Err(err("cached frame: overlapping state delta fields"));
            }
            pairs.insert((next, alt));
        }
    }
    if pairs.len() != 1 {
        return Err(err(
            "cached frame: no unique next/alternate state delta fields",
        ));
    }
    let (next, alt) = *pairs.first().unwrap();
    a.field("next_state_delta", next);
    a.field("alt_state_delta", alt);
    Ok(())
}

pub(super) fn analyze<'a>(mut a: Analyzer<'a>, frame: &'a Value) -> Result<Value> {
    let module = a
        .enclosing(frame)
        .ok_or_else(|| err("cached frame: module missing"))?;
    if array(&module["args"]).len() != 2 {
        return Err(err("cached frame: module parameters"));
    }
    a.frame = frame;
    a.module = module;
    a.out["FRAME"] = frame.clone();
    a.out["MOD"] = module.clone();
    a.out["frame_body"] = json!(body(frame));
    a.out["layout"] = json!("numeric");
    a.out["cached_frame"] = json!(true);
    let proto = first(&frame["args"]);
    a.set(proto, "PROTO")?;
    a.set(nth(&frame["args"], 1), "UP")?;
    a.set(nth(&module["args"], 1), "ENV")?;
    let tail = body(module)
        .last()
        .ok_or_else(|| err("cached frame: module tail"))?;
    let call = unparen(first(&tail["list"]));
    if ty(call) != "AstExprCall" {
        return Err(err("cached frame: factory call"));
    }
    let mk_local = loc_of(&call["func"]).ok_or_else(|| err("cached frame: factory name"))?;
    let mk = defining_function(&a, mk_local)?;
    a.mk = mk;
    a.out["MK"] = mk.clone();
    a.set(mk_local, "MK")?;
    let init_call = walk(body(mk).first().unwrap_or(&NIL))
        .into_iter()
        .find_map(|(n, _)| {
            (ty(n) == "AstExprCall"
                && array(&n["args"]).len() == 1
                && loc_of(first(&n["args"])).map(lkey) == Some(lkey(first(&mk["args"]))))
            .then(|| loc_of(&n["func"]))
            .flatten()
        })
        .ok_or_else(|| err("cached frame: reader initializer call"))?;
    let init = defining_function(&a, init_call)?;
    let ip = first(&init["args"]);
    a.set(init_call, "READERINIT")?;
    put_role(&mut a, ip, "PROTO")?;
    let init_proto_call = unparen(&body(init).first().unwrap_or(&NIL)["expr"]);
    let proto_init = loc_of(&init_proto_call["func"])
        .ok_or_else(|| err("cached frame: metadata initializer"))?;
    let metadata = defining_function(&a, proto_init)?;
    a.set(proto_init, "PROTOINIT")?;

    let mut loops = vec![];
    for (n, _) in walk(&frame["body"]) {
        if a.enclosing(n).is_none_or(|f| !same(f, frame)) || !dispatch_loop(n) {
            continue;
        }
        for w in body(n).windows(4) {
            if ty(&w[0]) == "AstStatLocal"
                && array(&w[0]["vars"]).len() == 2
                && array(&w[0]["values"]).is_empty()
                && ty(&w[1]) == "AstStatIf"
                && ty(&w[2]) == "AstStatLocal"
                && array(&w[2]["vars"]).len() == 10
            {
                loops.push((n, &w[0], &w[1], &w[2], &w[3]));
            }
        }
    }
    let [(loop_node, fetch, fetch_branch, fields, permutation)] = loops.as_slice() else {
        return Err(err("cached frame: ambiguous dispatch loop"));
    };
    a.loop_node = loop_node;
    a.set(first(&fetch["vars"]), "REC")?;
    a.set(nth(&fetch["vars"], 1), "CLR")?;
    for (v, role) in array(&fields["vars"])
        .iter()
        .zip(["OP", "EF", "A", "B", "C", "RF", "HF", "AUX", "NXT", "ALT"])
    {
        a.set(v, role)?;
    }
    let mut candidates = vec![];
    for (n, _) in walk(fetch_branch) {
        if ty(n) == "AstExprCall" && loc_of(&n["func"]).is_some() && !array(&n["args"]).is_empty() {
            if let Some(slot) = loc_of(first(&n["args"]))
                .and_then(|p| value_of(&a, p))
                .and_then(|v| {
                    numeric_member(v, proto).or_else(|| {
                        (ty(v) == "AstExprCall" && is_in(&v["func"], "bxor"))
                            .then(|| numeric_member(first(&v["args"]), proto))
                            .flatten()
                    })
                })
            {
                candidates.push((first(&n["args"]), slot));
            }
        }
    }
    let (pc, entry) = candidates
        .first()
        .copied()
        .ok_or_else(|| err("cached frame: entry register"))?;
    if candidates.iter().any(|(_, f)| *f != entry) {
        return Err(err("cached frame: inconsistent entry register"));
    }
    a.set(loc_of(pc).unwrap(), "PC")?;
    a.field("entry", entry);
    let stateful = ty(permutation) == "AstStatAssign";
    a.out["stateful_records"] = json!(stateful);
    let format = if stateful {
        None
    } else {
        Some(
            field_alias(&a, &unparen(&permutation["condition"])["left"], proto)
                .ok_or_else(|| err("cached frame: format field"))?,
        )
    };
    if let Some(format) = format {
        a.field("dispatch_format", format);
    }
    let mut perms = json!({});
    let mut masks = json!({});
    let formats = if stateful {
        (0..4).map(|df| (df, *permutation)).collect::<Vec<_>>()
    } else {
        if_chain(permutation)
            .0
            .into_iter()
            .map(|(c, b, _)| {
                let c = unparen(c);
                if c["op"] != "CompareEq" || field_alias(&a, &c["left"], proto) != format {
                    return Err(err("cached frame: inconsistent format"));
                }
                Ok((
                    const_num(&c["right"])
                        .and_then(int)
                        .ok_or_else(|| err("cached frame: format value"))?,
                    first(&b["body"]),
                ))
            })
            .collect::<Result<Vec<_>>>()?
    };
    for (df, assignment) in formats {
        let mut p = vec![];
        let mut ms = json!({});
        for expression in array(&assignment["values"]) {
            let mut v = unparen(expression);
            let mask = if ty(v) == "AstExprCall"
                && is_in(unparen(&v["func"]), "bxor")
                && matches!(array(&v["args"]).len(), 2 | 3)
            {
                let mask = field_alias(&a, nth(&v["args"], 1), proto)
                    .ok_or_else(|| err("cached frame: mask field"))?;
                if array(&v["args"]).len() == 3 {
                    let band = unparen(nth(&v["args"], 2));
                    if !stateful
                        || ty(band) != "AstExprCall"
                        || !is_in(&band["func"], "band")
                        || const_num(nth(&band["args"], 1)) != Some(255.0)
                    {
                        return Err(err("cached frame: state mask"));
                    }
                    let state = loc_of(first(&band["args"]))
                        .ok_or_else(|| err("cached frame: state local"))?;
                    if !a.local("STATE").is_null() && lkey(a.local("STATE")) != lkey(state) {
                        return Err(err("cached frame: inconsistent state local"));
                    }
                    a.set(state, "STATE")?;
                }
                v = unparen(first(&v["args"]));
                Some(mask)
            } else {
                None
            };
            let index = numeric_member(v, a.local("REC"))
                .ok_or_else(|| err("cached frame: non-record field"))?;
            p.push(index);
            if let Some(mask) = mask {
                ms[index.to_string()] = json!(mask);
            }
        }
        if p.len() != 10 || p.iter().copied().collect::<BTreeSet<_>>() != (1..=10).collect() {
            return Err(err("cached frame: invalid permutation"));
        }
        perms[df.to_string()] = json!(p);
        masks[df.to_string()] = ms;
    }
    if perms.as_object().unwrap().len() != 4 {
        return Err(err("cached frame: incomplete formats"));
    }
    a.out["perm"] = perms;
    a.out["record_masks"] = masks;
    if stateful {
        let state_value =
            value_of(&a, a.local("STATE")).ok_or_else(|| err("cached frame: initial state"))?;
        let field = numeric_member(first(&state_value["args"]), proto)
            .ok_or_else(|| err("cached frame: state field"))?;
        a.field("entry_state", field);
    }

    // The initializer creates the constant reader, fused reader, capture reader and controller.
    let mut functions = BTreeMap::new();
    for (n, _) in walk(init) {
        if ty(n) != "AstStatAssign"
            || array(&n["vars"]).len() != 1
            || array(&n["values"]).len() != 1
        {
            continue;
        }
        let Some(slot) = numeric_member(first(&n["vars"]), ip) else {
            continue;
        };
        let Some(local) = loc_of(first(&n["values"])) else {
            continue;
        };
        let Some(f) = a.assigned_function(local, init) else {
            continue;
        };
        functions.insert(slot, (local, f));
    }
    let constants = functions
        .iter()
        .filter(|(_, (_, f))| {
            array(&f["args"]).len() == 1
                && body(f)
                    .iter()
                    .take(4)
                    .filter(|s| {
                        ty(s) == "AstStatLocal"
                            && Analyzer::nested_numeric(first(&s["values"]), ip).is_some()
                    })
                    .count()
                    == 2
        })
        .collect::<Vec<_>>();
    let [(constant_slot, (constant_local, constant))] = constants.as_slice() else {
        return Err(err("cached frame: constant reader"));
    };
    let (constant_slot, constant_local, constant) = (**constant_slot, *constant_local, *constant);
    a.field("constant_reader", constant_slot);
    put_role(&mut a, constant_local, "KGET")?;
    let (ctrl_slot, ctrl_local, ctrl) = functions
        .iter()
        .find_map(|(slot, (local, f))| {
            (array(&f["args"]).len() >= 10).then_some((*slot, *local, *f))
        })
        .ok_or_else(|| err("cached frame: controller"))?;
    a.ctrl = ctrl;
    put_role(&mut a, ctrl_local, "CTRL")?;
    let mut field_roles = BTreeMap::from([(constant_slot, "KGET"), (ctrl_slot, "CTRL")]);
    for (slot, (local, f)) in &functions {
        if array(&f["args"]).len() != 1 {
            continue;
        }
        let first_statement = body(f).first().unwrap_or(&NIL);
        let branches = if ty(first_statement) == "AstStatReturn" && stateful {
            (0..4).map(|df| (df, first_statement)).collect::<Vec<_>>()
        } else {
            let branches = if_chain(first_statement).0;
            if branches.len() != 4 {
                continue;
            }
            branches
                .into_iter()
                .map(|(c, b, _)| {
                    Ok((
                        const_num(&unparen(c)["right"])
                            .and_then(int)
                            .ok_or_else(|| err("cached frame: reader format"))?,
                        first(&b["body"]),
                    ))
                })
                .collect::<Result<Vec<_>>>()?
        };
        let mut p = json!({});
        let mut count = 0;
        for (df, statement) in branches {
            let mut statement = statement.clone();
            if stateful {
                for v in statement["list"].as_array_mut().into_iter().flatten() {
                    if ty(v) == "AstExprCall"
                        && is_in(&v["func"], "bxor")
                        && array(&v["args"]).len() == 3
                    {
                        v["args"].as_array_mut().unwrap().truncate(2);
                    }
                }
            }
            let values = stmt_fields(&statement, Some(ip), Some(first(&f["args"])))?;
            count = values.len();
            for (index, mask) in &values {
                if a.out["record_masks"][df.to_string()][index.to_string()] != json!(mask) {
                    return Err(err("cached frame: reader mask mismatch"));
                }
            }
            p[df.to_string()] = json!(values.iter().map(|v| v.0).collect::<Vec<_>>());
        }
        let (role, key) = match count {
            6 => ("FUSED", "fused_perm"),
            4 => ("CAPF", "cap_perm"),
            _ => continue,
        };
        field_roles.insert(*slot, role);
        a.out[key] = p;
        put_role(&mut a, local, role)?;
    }
    for role in ["KGET", "CTRL", "FUSED", "CAPF"] {
        if !field_roles.values().any(|r| *r == role) {
            return Err(err(format!("cached frame: missing {role}")));
        }
    }
    a.out["simple_perm"] = json!({});
    for df in 0..4 {
        a.out["simple_perm"][df.to_string()] =
            json!([0, 2, 3, 4, 5, 6, 7].map(|i| a.out["perm"][df.to_string()][i].clone()));
    }

    let mut record = None;
    for (n, _) in walk(init) {
        if ty(n) != "AstStatAssign" || array(&n["vars"]).len() != 1 {
            continue;
        }
        let target = unparen(first(&n["vars"]));
        if ty(target) == "AstExprIndexExpr" && loc_of(&target["index"]).map(lkey) == Some(lkey(ip))
        {
            if let Some(local) = loc_of(first(&n["values"])) {
                if let Some(f) = a.assigned_function(local, init) {
                    record = Some((loc_of(&target["expr"]).unwrap(), f));
                }
            }
        }
    }
    let (record_cache, reader) = record.ok_or_else(|| err("cached frame: record reader cache"))?;
    a.set(record_cache, "READERCACHE")?;
    for (f, cache, data) in [
        (reader, "record_cache", "record_data"),
        (constant, "constant_cache", "constant_data"),
    ] {
        let mut fields = vec![];
        for (n, _) in walk(f) {
            if let Some(field) = Analyzer::nested_numeric(n, ip) {
                if !fields.contains(&field) {
                    fields.push(field);
                }
            }
        }
        if fields.len() < 2 {
            return Err(err("cached frame: missing data fields"));
        }
        a.field(cache, fields[0]);
        a.field(data, fields[1]);
    }
    for s in body(frame) {
        if ty(s) != "AstStatLocal" {
            continue;
        }
        for (local, value) in array(&s["vars"]).iter().zip(array(&s["values"])) {
            if let Some(slot) = numeric_member(value, proto) {
                if let Some(role) = field_roles.get(&slot) {
                    a.set(local, role)?;
                }
            }
            let value = unparen(value);
            if ty(value) == "AstExprBinary" && value["op"] == "Or" {
                if let Some(slot) = numeric_member(&value["left"], proto) {
                    let rhs = unparen(&value["right"]);
                    if ty(rhs) == "AstExprCall" && is_in(unparen(&rhs["func"]), "create") {
                        a.set(local, "REGS")?;
                        a.field(
                            "max_stack",
                            numeric_member(first(&rhs["args"]), proto)
                                .ok_or_else(|| err("cached frame: stack field"))?,
                        );
                        a.field("recycle", slot);
                    } else if const_num(rhs) == Some(0.0) {
                        a.field("reg_shift", slot);
                    }
                }
            }
            if const_num(value) == Some(-1.0)
                || ty(value) == "AstExprUnary"
                    && value["op"] == "Minus"
                    && const_num(&value["expr"]) == Some(1.0)
            {
                a.set(local, "TOP")?;
            }
            if ty(value) == "AstExprIndexExpr"
                && loc_of(&value["expr"]).map(lkey) == Some(lkey(record_cache))
            {
                a.set(local, "READER")?;
            }
        }
    }
    for (n, _) in walk(&frame["body"]) {
        if ty(n) == "AstExprCall" && unparen(&n["func"])["global"] == "select" {
            for (q, _) in walk(n) {
                if let Some(slot) = numeric_member(q, proto) {
                    a.field("num_params", slot);
                }
            }
        }
        if ty(n) == "AstStatIf"
            && numeric_member(&n["condition"], proto).is_some()
            && walk(&n["thenbody"])
                .into_iter()
                .any(|(v, _)| ty(v) == "AstExprCall" && unparen(&v["func"])["global"] == "select")
        {
            a.field("is_vararg", numeric_member(&n["condition"], proto).unwrap());
        }
    }
    let mut nups = BTreeSet::new();
    let mut children = BTreeSet::new();
    for (n, _) in walk(ctrl) {
        if let Some(slot) = Analyzer::nested_numeric(n, ip) {
            if Some(slot) != a.num("record_cache") {
                children.insert(slot);
            }
        }
        let to = unparen(&n["to"]);
        if ty(n) == "AstStatFor" && to["op"] == "Sub" && const_num(&to["right"]) == Some(1.0) {
            let left = unparen(&to["left"]);
            if ty(left) == "AstExprIndexExpr" {
                if let Some(slot) = const_num(&left["index"]).and_then(int) {
                    nups.insert(slot);
                }
            }
        }
    }
    if nups.len() != 1 || children.len() != 1 {
        return Err(err("cached frame: closure metadata"));
    }
    a.field("num_upvalues", *nups.first().unwrap());
    a.field("children", *children.first().unwrap());
    for (n, _) in walk(metadata) {
        if ty(n) == "AstStatAssign" {
            let rhs = unparen(first(&n["values"]));
            if ty(rhs) == "AstExprCall"
                && is_in(unparen(&rhs["func"]), "band")
                && const_num(nth(&rhs["args"], 1)) == Some(3.0)
            {
                let s = unparen(first(&rhs["args"]));
                if ty(s) == "AstExprCall" && is_in(unparen(&s["func"]), "rshift") {
                    let field = match const_num(nth(&s["args"], 1)) {
                        Some(1.0) => "vm_family",
                        Some(3.0) => "cache_mode",
                        _ => continue,
                    };
                    let target = unparen(first(&n["vars"]));
                    a.field(
                        field,
                        const_num(&target["index"])
                            .and_then(int)
                            .ok_or_else(|| err("cached frame: family field"))?,
                    );
                }
            }
        }
    }
    let lb = body(loop_node);
    a.record_dispatch(loop_node)?;
    let guards = lb
        .iter()
        .filter(|s| {
            ty(s) == "AstStatIf"
                && walk(s).iter().any(|(n, _)| {
                    ty(n) == "AstStatLocal"
                        && array(&n["vars"])
                            .iter()
                            .any(|v| lkey(v) == lkey(a.local("SEM")))
                })
        })
        .collect::<Vec<_>>();
    let [ded] = guards.as_slice() else {
        return Err(err("cached frame: no unique fused dispatch guard"));
    };
    let fields = walk(&ded["condition"])
        .into_iter()
        .filter_map(|(n, _)| numeric_member(n, a.local("REC")))
        .collect::<BTreeSet<_>>();
    if fields.len() != 1 || fields.first().copied() != a.out["part_base"].as_i64() {
        return Err(err(
            "cached frame: fused dispatch guard does not match the part base",
        ));
    }
    if stateful {
        state_deltas(&mut a)?;
    }
    let dispatch =
        lb.iter()
            .filter(|s| ty(s) == "AstStatIf")
            .find(|s| {
                if_chain(s).0.iter().any(|(c, _, _)| {
                    eq_info(c).is_some_and(|(l, _)| lkey(l) == lkey(a.local("OP")))
                })
            })
            .ok_or_else(|| err("cached frame: opcode dispatch"))?;
    let (chain, last) = if_chain(dispatch);
    for (condition, branch, _) in chain.into_iter().skip(1) {
        let c = unparen(condition);
        if let Some((l, op)) = eq_info(c) {
            if lkey(l) == lkey(a.local("OP")) {
                a.out["junk_op"] = json!(op as i64);
                a.branches.insert("JUNK".into(), branch);
                continue;
            }
        }
        let terms = or_terms(c);
        if terms.len() > 1 && terms.iter().all(|v| eq_info(v).is_some()) {
            a.hot = terms.iter().map(|v| eq_info(v).unwrap().1 as i64).collect();
            a.branches.insert("HOT".into(), branch);
        } else {
            a.branches.insert("SIMPLE".into(), branch);
        }
    }
    a.branches.insert(
        "CTRLCALL".into(),
        last.ok_or_else(|| err("cached frame: control fallback"))?,
    );
    let ctrl_call = walk(a.branches["CTRLCALL"])
        .into_iter()
        .find_map(|(n, _)| {
            (ty(n) == "AstExprCall" && a.role(&n["func"]) == Some("CTRL")).then_some(n)
        })
        .ok_or_else(|| err("cached frame: control call"))?;
    // A frame's profile is the table passed into its controller's lexical environment.
    let prof_local = walk(init).into_iter().find_map(|(s, _)| {
        if ty(s) != "AstStatAssign" || array(&s["vars"]).len() != 1 {
            return None;
        }
        let v = unparen(first(&s["values"]));
        if ty(v) != "AstExprTable"
            || array(&v["items"]).len() != 3
            || !array(&v["items"])
                .iter()
                .all(|i| unparen(&i["value"])["op"] == "Mod")
        {
            return None;
        }
        let local = loc_of(first(&s["vars"]))?;
        let slot = numeric_member(value_of(&a, local)?, ip)?;
        Some((local, slot))
    });
    if let Some(prof_local) = prof_local {
        put_role(&mut a, prof_local.0, "PROF")?;
        let profile = body(frame)
            .iter()
            .find_map(|s| {
                (numeric_member(first(&s["values"]), proto) == Some(prof_local.1))
                    .then_some(first(&s["vars"]))
            })
            .ok_or_else(|| err("cached frame: frame profile"))?;
        a.set(profile, "PROF")?;
    } else if !stateful {
        return Err(err("cached frame: profile table"));
    }
    // The last two control arguments are the stored vararg array and its count.
    let argv = array(&ctrl_call["args"]);
    let argv = if stateful {
        if argv.last().and_then(loc_of).map(lkey) != Some(lkey(a.local("STATE"))) {
            return Err(err("cached frame: controller state argument"));
        }
        &argv[..argv.len() - 1]
    } else {
        argv
    };
    if argv.len() < 2 {
        return Err(err("cached frame: control arguments"));
    }
    a.set(
        loc_of(&argv[argv.len() - 2]).ok_or_else(|| err("cached frame: varargs"))?,
        "VARARGS",
    )?;
    a.set(
        loc_of(&argv[argv.len() - 1]).ok_or_else(|| err("cached frame: vararg count"))?,
        "NVAR",
    )?;
    let simple = first(&a.branches["SIMPLE"]["body"]);
    let sc = unparen(&simple["expr"]);
    if ty(sc) != "AstExprCall" {
        return Err(err("cached frame: simple call"));
    }
    for arg in array(&sc["args"]) {
        if a.role(arg).is_none() {
            if let Some(slot) = field_alias(&a, arg, proto) {
                a.set(loc_of(arg).unwrap(), "IMP")?;
                a.field("import_reader", slot);
            }
        }
    }
    // Locate the simple-op table through its use in the dispatch condition.
    for (c, _, _) in if_chain(dispatch).0 {
        for (n, _) in walk(c) {
            if ty(n) == "AstExprIndexExpr" && a.role(&n["index"]) == Some("OP") {
                if let Some(v) = loc_of(&n["expr"]) {
                    let original = loc_of(value_of(&a, v).unwrap_or(&NIL)).unwrap_or(v);
                    a.set(original, "SIMPLESET")?;
                }
            }
        }
    }
    // Shared extraction below consumes the recovered roles, not source identifier spellings.
    a.analyze_module()?;
    native_bodies(&mut a)?;
    a.out["ctrl_fn"] = ctrl.clone();
    a.out["loop"] = (*loop_node).clone();
    a.extend()?;
    for field in [
        "entry",
        "num_params",
        "is_vararg",
        "num_upvalues",
        "max_stack",
        "reg_shift",
        "vm_family",
        "children",
        "record_data",
        "constant_data",
    ] {
        if a.num(field).is_none() {
            return Err(err(format!("cached frame: missing {field}")));
        }
    }
    a.out["reader_init"] = init.clone();
    Ok(a.out)
}

#[cfg(test)]
mod layout_tests {
    use super::*;

    // Parser input only: these self-authored handlers and readers are never executed.
    fn fixture(sem: i64, base: i64, reorder: bool) -> String {
        let declarations = [
            "local statement=statements[sem]",
            "local pattern=patterns[sem]",
            "local topcall=tops[sem]",
            "local envcall=envtops[sem]",
            "local edgecall=edges[sem]",
            "local retcall=returns[sem]",
        ];
        let order = if reorder {
            [5, 3, 0, 4, 1, 2]
        } else {
            [0, 1, 2, 3, 4, 5]
        };
        let source = r##"
return function(image,env)
 local protos={}
 local id=0
 local xor=7
 local readers={}
 local statements,scopedstatements,patterns,scopedpatterns,tops,envtops,edges,returns={},{},{},{},{},{},{},{}
 local simpleset={}
 local handlers={[1]=function() end}
 local function simple(op,A,B,C,RF,HF,AUX,regs,kget,env,up,imp) local fn=handlers[op];fn() end
 local function mix(A,B,C,RF,HF,AUX) return A end
 local function metadata(p) p[56]=bit32.band(bit32.rshift(p[30],1),3) end
 local function init(p)
  metadata(p)
  local kget,fused,cap,control,reader
  kget=function(key) local cached=p[41][key];local data=p[42][key];return cached end
  p[1]=kget
  fused=function(r)
   if p[5]==0 then return r[3],r[4],r[5],r[6],r[7],r[8]
   elseif p[5]==1 then return r[3],r[4],r[5],r[6],r[7],r[8]
   elseif p[5]==2 then return r[3],r[4],r[5],r[6],r[7],r[8]
   elseif p[5]==3 then return r[3],r[4],r[5],r[6],r[7],r[8] end
  end
  p[2]=fused
  cap=function(r)
   if p[5]==0 then return r[2],r[3],r[4],r[5]
   elseif p[5]==1 then return r[2],r[3],r[4],r[5]
   elseif p[5]==2 then return r[2],r[3],r[4],r[5]
   elseif p[5]==3 then return r[2],r[3],r[4],r[5] end
  end
  p[3]=cap
  control=function(op,ef,A,B,C,RF,HF,AUX,nxt,alt,top,rec,regs,up,env,varargs,nvar)
   local child=p[47][RF]
   for i=0,child[48]-1 do end
   if op==1 then return nxt,top end
  end
  p[4]=control
  reader=function(key) local cached=p[45][key];local data=p[46][key];return cached end
  readers[p]=reader
  local profile=p[49]
  profile={p[30]%4,p[31]%4,p[32]%4}
 end
 local function frame(p,up,...)
  local kget=p[1]
  local fused=p[2]
  local cap=p[3]
  local control=p[4]
  local imp=p[6]
  local regs=p[50] or table.create(p[51])
  local top=-1
  local shift=p[52] or 0
  local reader=readers[p]
  local pc=p[53]
  local profile=p[49]
  local offset=p[57]*256
  local varargs={...}
  local nvar=0
  if p[54] then nvar=select("#",...)-p[55];local first=select(p[55]+1,...) end
  while true do
   local rec,clr
   if pc then rec,clr=reader(pc) end
   local op,ef,A,B,C,RF,HF,AUX,nxt,alt
   if p[5]==0 then op,ef,A,B,C,RF,HF,AUX,nxt,alt=rec[1],rec[2],rec[3],rec[4],rec[5],rec[6],rec[7],rec[8],rec[9],rec[10]
   elseif p[5]==1 then op,ef,A,B,C,RF,HF,AUX,nxt,alt=rec[1],rec[2],rec[3],rec[4],rec[5],rec[6],rec[7],rec[8],rec[9],rec[10]
   elseif p[5]==2 then op,ef,A,B,C,RF,HF,AUX,nxt,alt=rec[1],rec[2],rec[3],rec[4],rec[5],rec[6],rec[7],rec[8],rec[9],rec[10]
   elseif p[5]==3 then op,ef,A,B,C,RF,HF,AUX,nxt,alt=rec[1],rec[2],rec[3],rec[4],rec[5],rec[6],rec[7],rec[8],rec[9],rec[10] end
   local used=false
   if rec[@BASE@]~=nil then
    local sem=rec[@SEM@]
    @DECLARATIONS@
    if statement==nil then statement=scopedstatements[sem+offset] end
    if pattern==nil then pattern=scopedpatterns[sem+offset] end
    if statement~=nil then statement(rec,regs,kget,imp,env,up,fused);used=true
    elseif pattern~=nil then
     for i=1,#pattern do
      local part=rec[@OFFSET@+i]
      local A,B,C,RF,HF,AUX=fused(part)
      local op=bit32.bxor(string.byte(pattern,i),xor)
      simple(op,A,B,C,RF,HF,AUX,regs,kget,env,up,imp)
     end
     used=true
    elseif topcall~=nil then top=topcall(rec,regs,kget,fused,top);used=true
    elseif envcall~=nil then top=envcall(rec,regs,kget,imp,env,up,fused,top);used=true
    elseif edgecall~=nil then nxt,top=edgecall(rec,regs,kget,imp,env,up,fused,nxt,alt,top);used=true
    elseif retcall~=nil then return retcall(rec,regs,fused,top,clr) end
   end
   if used then
   elseif op==90 then nxt=bit32.bxor(nxt,mix(A,B,C,RF,HF,AUX))
   elseif op==80 or op==81 then if op==80 then regs[A]=B elseif op==81 then regs[A]=C end
   elseif simpleset[op]~=nil then simple(op,A,B,C,RF,HF,AUX,regs,kget,env,up,imp)
   else nxt,top=control(op,ef,A,B,C,RF,HF,AUX,nxt,alt,top,rec,regs,up,env,varargs,nvar) end
  end
 end
 local function make(p,up) init(p);return function(...) return frame(p,up,...) end end
 local main=protos[id]
 return make(main,{})
end
"##;
        source
            .replace("@SEM@", &sem.to_string())
            .replace("@BASE@", &base.to_string())
            .replace("@OFFSET@", &(base - 1).to_string())
            .replace("@DECLARATIONS@", &order.map(|i| declarations[i]).join("\n"))
    }

    fn roles(layout: &Value) {
        for (role, name) in [
            ("D1", "returns"),
            ("D2", "envtops"),
            ("D3", "tops"),
            ("D4", "edges"),
            ("D5", "statements"),
            ("D6", "scopedstatements"),
            ("P1", "patterns"),
            ("P2", "scopedpatterns"),
        ] {
            assert_eq!(layout["role_local"][role]["name"], name, "{role}");
        }
    }

    fn stateful_fixture(next_delta: i64, alt_delta: i64) -> String {
        let mut source = fixture(27, 11, false);
        let start = source.find("   if p[5]==0 then op,").unwrap();
        let end = start + source[start..].find(" end\n").unwrap() + " end\n".len();
        source.replace_range(start..end, "   op,ef,A,B,C,RF,HF,AUX,nxt,alt=rec[1],rec[2],bit32.bxor(rec[3],p[60],bit32.band(state,255)),rec[4],rec[5],rec[6],rec[7],rec[8],rec[9],rec[10]\n");
        source
            .replace("local offset=p[57]*256", "local offset=p[57]*256;local state=bit32.band(p[59],65535)")
            .replace("return r[3],", "return bit32.bxor(r[3],p[60]),")
            .replace("return r[2],r[3],", "return r[2],bit32.bxor(r[3],p[60]),")
            .replace("up,env,varargs,nvar) end", &format!("up,env,varargs,nvar,state) end\n   state=if alt~=4294967295 and nxt==alt then bit32.bxor(state,rec[{alt_delta}] or 0) else bit32.bxor(state,rec[{next_delta}] or 0)"))
    }

    // These reuse the cached fixture and inspect AST/layout data; no handlers are run.
    fn partitioned_control_fixture(partitions: i64) -> String {
        let params = "op,ef,A,B,C,RF,HF,AUX,nxt,alt,top,rec,regs,up,env,varargs,nvar";
        let helper_params = "code,effect,a,b,c,rf,hf,aux,nextpc,alternate,height,record,registers,ups,environment,args,nargs";
        let mut replacement = String::new();
        for residue in 0..partitions {
            let metadata = if residue == 0 {
                "local child=p[47][rf];for i=0,child[48]-1 do end;"
            } else {
                ""
            };
            replacement.push_str(&format!(
                "local function part{residue}({helper_params}) if code=={residue} then {metadata}height=height+{residue} elseif code=={} then height=height+{} else error('unknown partition opcode') end;return nextpc,height end\n",
                residue + partitions, 100 + residue,
            ));
        }
        let entries = (0..partitions)
            .map(|i| format!("[{i}]=part{i}"))
            .collect::<Vec<_>>()
            .join(",");
        let selector = if partitions == 3 {
            "op%3"
        } else {
            "bit32.band(op,3)"
        };
        replacement.push_str(&format!(
            "local slots={{{entries}}}\ncontrol=function({params}) local gate=slots[{selector}];if gate==nil then error('missing partition') end;return gate({params}) end"
        ));
        let original = format!(
            "control=function({params})\n   local child=p[47][RF]\n   for i=0,child[48]-1 do end\n   if op==1 then return nxt,top end\n  end"
        );
        let source = fixture(27, 11, false);
        assert_eq!(source.matches(&original).count(), 1);
        source.replace(&original, &replacement)
    }

    fn partition_controller(root: &Value) -> Value {
        fn member_metadata(node: &mut Value) {
            match node {
                Value::Object(fields) => {
                    for child in fields.values_mut() {
                        member_metadata(child);
                    }
                    if fields.get("type").and_then(Value::as_str) == Some("AstExprIndexName")
                        && fields.get("op").and_then(Value::as_str) == Some(".")
                    {
                        // Primitive alias normalization rebuilds dot members without parser decorations.
                        fields.remove("op");
                        fields.remove("indexLocation");
                    }
                }
                Value::Array(items) => items.iter_mut().for_each(member_metadata),
                _ => {}
            }
        }
        let mut controller = walk(root)
            .into_iter()
            .find_map(|(n, _)| {
                (ty(n) == "AstExprFunction"
                    && array(&n["args"]).len() == 17
                    && first(&n["args"])["name"] == "op")
                    .then(|| n.clone())
            })
            .unwrap();
        member_metadata(&mut controller);
        controller
    }

    #[test]
    fn partitioned_control_modulo_three_exposes_metadata_and_keeps_unknown_paths() {
        for partitions in [3, 4] {
            for guard in ["gate==nil", "nil==gate"] {
                let source = partitioned_control_fixture(partitions).replace("gate==nil", guard);
                let parsed = astutil::parse_ast(source.as_bytes()).unwrap();
                let original = partition_controller(&parsed);
                let normalized = super::super::normalize::cached(&parsed);
                let ctrl = partition_controller(&normalized);
                let chain =
                    super::super::handler_chain(&body(&ctrl)[0], first(&ctrl["args"])).unwrap();
                let expected = if partitions == 3 {
                    vec![0, 1, 2, 3, 4, 5]
                } else {
                    vec![0, 1, 2, 3, 4, 5, 6, 7]
                };
                assert_eq!(
                    chain
                        .iter()
                        .map(|p| p[0].as_i64().unwrap())
                        .collect::<Vec<_>>(),
                    expected
                );
                let increments = if partitions == 3 {
                    vec![0, 1, 2, 100, 101, 102]
                } else {
                    vec![0, 1, 2, 3, 100, 101, 102, 103]
                };
                for (pair, increment) in chain.iter().zip(increments) {
                    let returned = array(&pair[1]["body"]).last().unwrap();
                    assert_eq!(ty(returned), "AstStatReturn");
                    assert_eq!(array(&returned["list"]).len(), 2);
                    for (value, parameter) in array(&returned["list"]).iter().zip([8, 10]) {
                        assert_eq!(
                            loc_of(value).map(lkey),
                            Some(lkey(nth(&ctrl["args"], parameter)))
                        );
                    }
                    let effect = walk(&pair[1])
                        .into_iter()
                        .find_map(|(n, _)| {
                            (ty(n) == "AstStatAssign"
                                && loc_of(first(&n["vars"])).map(lkey)
                                    == Some(lkey(nth(&ctrl["args"], 10))))
                            .then_some(n)
                        })
                        .unwrap();
                    let sum = unparen(first(&effect["values"]));
                    assert_eq!(sum["op"], "Add");
                    assert_eq!(
                        loc_of(&sum["left"]).map(lkey),
                        Some(lkey(nth(&ctrl["args"], 10)))
                    );
                    assert_eq!(const_num(&sum["right"]), Some(f64::from(increment)));
                }
                let mut tail = &body(&ctrl)[0];
                while ty(tail) == "AstStatIf" {
                    tail = &tail["elsebody"];
                }
                assert_eq!(
                    tail, &original["body"],
                    "unknown opcodes must keep the fetch, guard and call"
                );
                let layout = super::super::analyze(source.as_bytes()).unwrap();
                assert_eq!(layout["numeric_fields"]["children"], 47);
                assert_eq!(layout["numeric_fields"]["num_upvalues"], 48);
            }
        }
    }

    #[test]
    fn partitioned_control_peels_nested_boolean_dispatch_conditions() {
        let source = partitioned_control_fixture(4)
            .replace("if code==0 then", "if not not(not(code~=0)) then");
        let parsed = astutil::parse_ast(source.as_bytes()).unwrap();
        let normalized = super::super::normalize::cached(&parsed);
        let ctrl = partition_controller(&normalized);
        let chain = super::super::handler_chain(&body(&ctrl)[0], first(&ctrl["args"])).unwrap();
        assert_eq!(
            chain
                .iter()
                .map(|p| p[0].as_i64().unwrap())
                .collect::<Vec<_>>(),
            vec![0, 1, 2, 3, 4, 5, 6, 7]
        );
    }

    #[test]
    fn partitioned_control_rejects_selectors_keys_and_noninteger_opcodes() {
        let source = partitioned_control_fixture(3);
        let changes = [
            ("slots[op%3]", "slots[op%4]"),
            ("slots[op%3]", "slots[op%0]"),
            ("slots[op%3]", "slots[op%3.5]"),
            ("slots[op%3]", "slots[3%op]"),
            ("slots[op%3]", "slots[op%RF]"),
            ("slots[op%3]", "slots[other.band(op,3)]"),
            ("slots[op%3]", "slots[bit32.band(op,3,audit())]"),
            ("[2]=part2", "[1]=part2"),
            ("[2]=part2", "[3]=part2"),
            (",[2]=part2", ""),
            ("[2]=part2", "[2]=part2,extra=audit()"),
            ("[2]=part2", "[2]=nil"),
            ("code==0 then", "code==-3 then"),
            ("code==0 then", "code==0.5 then"),
            ("code==3 then", "code==4294967298 then"),
            ("code==3 then", "code==4 then"),
        ];
        for (from, to) in changes {
            let changed = source.replace(from, to);
            assert_ne!(changed, source, "{from}");
            let parsed = astutil::parse_ast(changed.as_bytes()).unwrap();
            let normalized = super::super::normalize::cached(&parsed);
            assert_eq!(
                partition_controller(&normalized),
                partition_controller(&parsed),
                "{from} -> {to}"
            );
        }
    }

    #[test]
    fn partitioned_control_keeps_single_result_forwarding_unsupported() {
        let call = "gate(op,ef,A,B,C,RF,HF,AUX,nxt,alt,top,rec,regs,up,env,varargs,nvar)";
        for partitions in [3, 4] {
            let source = partitioned_control_fixture(partitions)
                .replace(&format!("return {call}"), &format!("return ({call})"));
            let parsed = astutil::parse_ast(source.as_bytes()).unwrap();
            assert_eq!(
                partition_controller(&parsed)["body"]["body"][2]["list"][0]["type"],
                "AstExprGroup"
            );
            let normalized = super::super::normalize::cached(&parsed);
            let ctrl = partition_controller(&normalized);
            assert_eq!(
                body(&ctrl).len(),
                3,
                "single-result wrapper must not expand into multiple returns"
            );
            let returned = &body(&ctrl)[2]["list"][0];
            assert_eq!(ty(returned), "AstExprGroup");
            assert_eq!(ty(unparen(returned)), "AstExprCall");
        }
    }

    #[test]
    fn partitioned_control_keeps_method_selectors_unsupported() {
        let source = partitioned_control_fixture(4).replace("bit32.band(op,3)", "bit32:band(op,3)");
        let parsed = astutil::parse_ast(source.as_bytes()).unwrap();
        let original = partition_controller(&parsed);
        assert_eq!(body(&original)[0]["values"][0]["index"]["self"], true);
        let normalized = super::super::normalize::cached(&parsed);
        let ctrl = partition_controller(&normalized);
        assert_eq!(
            body(&ctrl).len(),
            3,
            "method lookup must retain the original wrapper"
        );
        assert_eq!(body(&ctrl)[0]["values"][0]["index"]["self"], true);
        assert_eq!(ty(&body(&ctrl)[2]), "AstStatReturn");
    }

    #[test]
    fn partitioned_control_keeps_effects_mutations_and_bad_forwarding_unsupported() {
        let source = partitioned_control_fixture(3);
        let changes = [
            (
                "if gate==nil then error('missing partition') end",
                "audit()",
            ),
            (
                "if gate==nil then error('missing partition') end",
                "if gate==nil then error('missing partition') else audit() end",
            ),
            ("local gate=slots[op%3]", "local gate=slots[op%3],audit()"),
            ("return gate(op,ef,A", "return gate(ef,op,A"),
            (
                "control=function(op,ef",
                "local escape=slots;control=function(op,ef",
            ),
            (
                "control=function(op,ef",
                "slots[0]=part1;control=function(op,ef",
            ),
            (
                "control=function(op,ef",
                "part0=part1;control=function(op,ef",
            ),
        ];
        for partitions in [3, 4] {
            let source = partitioned_control_fixture(partitions);
            for (from, to) in changes {
                let from = if partitions == 4 {
                    from.replace("op%3", "bit32.band(op,3)")
                } else {
                    from.into()
                };
                let to = if partitions == 4 {
                    to.replace("op%3", "bit32.band(op,3)")
                } else {
                    to.into()
                };
                let changed = source.replace(&from, &to);
                assert_ne!(changed, source);
                let parsed = astutil::parse_ast(changed.as_bytes()).unwrap();
                let normalized = super::super::normalize::cached(&parsed);
                assert_eq!(
                    partition_controller(&normalized),
                    partition_controller(&parsed),
                    "{from} -> {to}"
                );
            }
        }
        for changed in [
            source.replacen("if code==0 then", "audit();if code==0 then", 1),
            source.replacen("environment,args,nargs)", "environment,args)", 1),
            source.replacen("environment,args,nargs)", "environment,args,nargs,...)", 1),
            source.replace("control=function(op,ef,A,B,C,RF,HF,AUX,nxt,alt,top,rec,regs,up,env,varargs,nvar)", "control=function(op,ef,A,B,C,RF,HF,AUX,nxt,alt,top,rec,regs,up,env,varargs,nvar,...)"),
        ] {
            assert_ne!(changed, source);
            let parsed = astutil::parse_ast(changed.as_bytes()).unwrap();
            let normalized = super::super::normalize::cached(&parsed);
            assert_eq!(partition_controller(&normalized), partition_controller(&parsed));
        }
    }

    #[test]
    fn cached_record_frame_accepts_an_unused_counted_dispatch_index() {
        for (upper, header) in [
            (7, "for tick=1,7 do"),
            (2147483647i64, "for tick=1,2147483647,1 do"),
            (7, "for rec=1,7 do"),
        ] {
            let source = fixture(27, 11, false).replace("while true do", header);
            let layout = super::super::analyze(source.as_bytes()).unwrap();
            assert_eq!(layout["cached_frame"], true);
            assert_eq!(layout["loop"]["type"], "AstStatFor");
            assert_eq!(layout["loop"]["to"]["value"], upper);
            assert_eq!(layout["sem_index"], 27);
            roles(&layout);
        }
    }

    #[test]
    fn counted_dispatch_retains_counter_and_record_shape_boundaries() {
        let source = fixture(27, 11, false).replace("while true do", "for tick=1,7 do");
        for changed in [
            source.replace("local used=false", "local used=tick"),
            source.replace("for tick=1,7 do", "for tick=1,7,2 do"),
            source.replace(
                "local op,ef,A,B,C,RF,HF,AUX,nxt,alt",
                "local op,ef,A,B,C,RF,HF,AUX,nxt",
            ),
        ] {
            let root = astutil::parse_ast(changed.as_bytes()).unwrap();
            assert!(super::find(&root).is_none());
        }
    }

    // Parser/layout data only: invert the existing fixture's six dispatch guards.
    fn semantic_use_negated_fixture(semantic: i64, base: i64, reorder: bool) -> String {
        let source = fixture(semantic, base, reorder);
        let start = source.find("    if statement~=nil then ").unwrap();
        let last = "elseif retcall~=nil then return retcall(rec,regs,fused,top,clr) end";
        let end = start + source[start..].find(last).unwrap() + last.len();
        let pattern = format!(
            "for i=1,#pattern do local part=rec[{}+i];local A,B,C,RF,HF,AUX=fused(part);local op=bit32.bxor(string.byte(pattern,i),xor);simple(op,A,B,C,RF,HF,AUX,regs,kget,env,up,imp) end;used=true",
            base - 1,
        );
        let mut dispatch = String::new();
        for (local, action) in [
            ("retcall", "return retcall(rec,regs,fused,top,clr)"),
            (
                "edgecall",
                "nxt,top=edgecall(rec,regs,kget,imp,env,up,fused,nxt,alt,top);used=true",
            ),
            (
                "envcall",
                "top=envcall(rec,regs,kget,imp,env,up,fused,top);used=true",
            ),
            ("topcall", "top=topcall(rec,regs,kget,fused,top);used=true"),
            ("pattern", pattern.as_str()),
            (
                "statement",
                "statement(rec,regs,kget,imp,env,up,fused);used=true",
            ),
        ] {
            dispatch = format!("if not ({local}) then {dispatch} else {action} end");
        }
        let mut changed = source;
        changed.replace_range(start..end, &dispatch);
        changed
    }

    #[test]
    fn semantic_use_negated_guards_select_all_six_present_value_branches() {
        for (semantic, base, reorder) in [(27, 11, false), (63, 35, true)] {
            let source = semantic_use_negated_fixture(semantic, base, reorder);
            let layout = super::super::analyze(source.as_bytes()).unwrap();
            assert_eq!(layout["sem_index"], semantic);
            assert_eq!(layout["part_base"], base);
            roles(&layout);
            for role in ["D1V", "D2V", "D3V", "D4V", "D5V"] {
                let branch = &layout["branches"][role];
                let calls = walk(branch)
                    .into_iter()
                    .filter(|(node, _)| {
                        ty(node) == "AstExprCall"
                            && loc_of(&node["func"]).map(lkey)
                                == Some(lkey(&layout["role_local"][role]))
                    })
                    .count();
                assert_eq!(calls, 1, "{role}");
            }
            assert_eq!(
                layout["call_roles"]["D5"],
                json!(["REC", "REGS", "KGET", "IMP", "ENV", "UP", "FUSED"])
            );
            assert_eq!(ty(first(&layout["branches"]["PAT"]["body"])), "AstStatFor");
        }
    }

    #[test]
    fn semantic_use_negated_guards_keep_multiple_and_unmatched_uses_unsupported() {
        let source = semantic_use_negated_fixture(27, 11, false);
        let action = "statement(rec,regs,kget,imp,env,up,fused);used=true";
        let arm = format!("else {action} end");
        assert_eq!(source.matches(&arm).count(), 1);
        for changed in [
            source.replace(&arm, &format!("else {action};{action} end")),
            source.replace(
                &arm,
                &format!("else if statement then {action} end;used=true end"),
            ),
            source.replace("if not (statement) then", "if not (unrelated) then"),
            fixture(27, 11, false).replace("if statement~=nil then", "if not statement then"),
        ] {
            assert_ne!(changed, source);
            let error = super::super::analyze(changed.as_bytes()).unwrap_err();
            assert_eq!(error.code, "unsupported");
            assert_eq!(
                error.message,
                "record dispatch: semantic table use is ambiguous"
            );
        }
    }

    #[test]
    fn semantic_use_negated_guards_keep_record_reader_argument_checks() {
        let source = semantic_use_negated_fixture(27, 11, false);
        let changed = source.replace(
            "else statement(rec,regs,kget,imp,env,up,fused)",
            "else statement(rec,regs,kget,imp,env,up)",
        );
        assert_ne!(changed, source);
        let error = super::super::analyze(changed.as_bytes()).unwrap_err();
        assert_eq!(error.code, "unsupported");
        assert_eq!(
            error.message,
            "record dispatch: dedicated call lacks record/reader roles"
        );
    }

    #[test]
    fn cached_record_layout_legacy_roles() {
        let layout = super::super::analyze(fixture(27, 11, false).as_bytes()).unwrap();
        assert_eq!(layout["sem_index"], 27);
        roles(&layout);
    }

    #[test]
    fn cached_record_layout_derives_semantic_slot() {
        let layout = super::super::analyze(fixture(63, 11, false).as_bytes()).unwrap();
        assert_eq!(layout["sem_index"], 63);
        roles(&layout);
    }

    #[test]
    fn cached_record_layout_derives_part_base() {
        let layout = super::super::analyze(fixture(27, 35, false).as_bytes()).unwrap();
        assert_eq!(layout["part_base"], 35);
        roles(&layout);
    }

    #[test]
    fn cached_record_layout_uses_call_results_not_table_order() {
        let layout = super::super::analyze(fixture(27, 11, true).as_bytes()).unwrap();
        roles(&layout);
    }

    #[test]
    fn cached_record_layout_rejects_conflicting_evidence() {
        for (before, after) in [
            ("if rec[11]~=nil", "if rec[12]~=nil"),
            ("rec[10+i]", "rec[10+i*2]"),
            ("top=envcall(", "nxt=envcall("),
            (
                "local retcall=returns[sem]",
                "local retcall=returns[sem];local extra=edges[sem]",
            ),
        ] {
            let source = fixture(27, 11, false);
            let changed = source.replace(before, after);
            assert_ne!(changed, source);
            assert!(
                super::super::analyze(changed.as_bytes()).is_err(),
                "{after}"
            );
        }
    }

    #[test]
    fn cached_record_layout_rejects_semantic_part_overlap() {
        assert!(super::super::analyze(fixture(11, 11, false).as_bytes()).is_err());
    }

    #[test]
    fn cached_record_layout_derives_state_deltas() {
        for (next_delta, alt_delta) in [(28, 29), (74, 83), (83, 74)] {
            let layout =
                super::super::analyze(stateful_fixture(next_delta, alt_delta).as_bytes()).unwrap();
            assert_eq!(layout["stateful_records"], true);
            assert_eq!(layout["numeric_fields"]["next_state_delta"], next_delta);
            assert_eq!(layout["numeric_fields"]["alt_state_delta"], alt_delta);
        }
    }

    #[test]
    fn cached_record_layout_rejects_ambiguous_state_deltas() {
        for source in [
            stateful_fixture(74, 74),
            stateful_fixture(10, 83),
            stateful_fixture(74, 83).replace("nxt==alt", "pc==alt"),
            stateful_fixture(74, 83).replace(
                "state=if alt~=4294967295 and nxt==alt then bit32.bxor(state,rec[83] or 0) else bit32.bxor(state,rec[74] or 0)",
                "state=1+(if alt~=4294967295 and nxt==alt then bit32.bxor(state,rec[83] or 0) else bit32.bxor(state,rec[74] or 0))",
            ),
            stateful_fixture(74, 83).replace(
                "state=if alt~=",
                "state=if alt~=4294967295 and nxt==alt then bit32.bxor(state,rec[84] or 0) else bit32.bxor(state,rec[75] or 0);state=if alt~=",
            ),
        ] {
            assert_eq!(super::super::analyze(source.as_bytes()).unwrap_err().code, "unsupported");
        }
    }

    #[test]
    fn named_record_layout_derives_part_base() {
        let source = r#"
local regs,kget,fused,top,env,imp,up,pc,reader
local returns,envtops,tops,edges,statements,scopedstatements,patterns,scopedpatterns={},{},{},{},{},{},{},{}
local simple,mix,control,simpleset
while true do
 local rec,clr=reader(pc)
 local op,ef,A,B,C,RF,HF,AUX,nxt,alt
 op,ef,A,B,C,RF,HF,AUX,nxt,alt=rec[1],rec[2],rec[3],rec[4],rec[5],rec[6],rec[7],rec[8],rec[9],rec[10]
 local sem=rec[37]
 local retcall=returns[sem]
 local envcall=envtops[sem]
 local topcall=tops[sem]
 local edgecall=edges[sem]
 local statement=statements[sem]
 if statement==nil then statement=scopedstatements[sem+256] end
 local pattern=patterns[sem]
 if pattern==nil then pattern=scopedpatterns[sem+256] end
 if retcall~=nil then return retcall(rec,regs,fused,top,clr)
 elseif envcall~=nil then top=envcall(rec,regs,kget,imp,env,up,fused,top)
 elseif topcall~=nil then top=topcall(rec,regs,kget,fused,top)
 elseif edgecall~=nil then nxt,top=edgecall(rec,regs,kget,imp,env,up,fused,nxt,alt,top)
 elseif statement~=nil then statement(rec,regs,kget,imp,env,up,fused)
 elseif pattern~=nil then
  for i=1,#pattern do local part=rec[i+40];local A,B,C,RF,HF,AUX=fused(part);simple(A,B,C,RF,HF,AUX) end
 elseif op==90 then nxt=mix(A,B,C,RF,HF,AUX)
 elseif op==80 or op==81 then if op==80 then regs[A]=B elseif op==81 then regs[A]=C end
 elseif simpleset[op]~=nil then simple(op,A,B,C,RF,HF,AUX,regs,kget,env,up,imp)
 else control(op,ef,A,B,C,RF,HF,AUX,nxt,alt,top,rec,regs,up,env) end
end
"#;
        let root = astutil::parse_ast(source.as_bytes()).unwrap();
        let mut analyzer = Analyzer::new(&root, source).unwrap();
        for (name, role) in [("fused", "FUSED"), ("env", "ENV"), ("top", "TOP")] {
            let local = array(&root["body"][0]["vars"])
                .iter()
                .find(|v| v["name"] == name)
                .unwrap();
            analyzer.set(local, role).unwrap();
        }
        analyzer.loop_node = walk(&root)
            .into_iter()
            .find(|(n, _)| ty(n) == "AstStatWhile")
            .unwrap()
            .0;
        analyzer.analyze_loop().unwrap();
        assert_eq!(analyzer.out["sem_index"], 37);
        assert_eq!(analyzer.out["part_base"], 41);
        roles(&analyzer.out);
    }
}
