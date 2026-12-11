//! Numeric VMs whose interpreter and reader initializer are sibling functions.
use super::*;

pub(super) fn find(root: &Value) -> Option<&Value> {
    let mut found = vec![];
    for (f, _) in walk(root) {
        if ty(f) != "AstExprFunction" || f["vararg"] != true || array(&f["args"]).len() != 2 {
            continue;
        }
        if walk(&f["body"]).into_iter().any(|(n, _)| {
            matches!(ty(n), "AstStatWhile" | "AstStatRepeat")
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
        if a.enclosing(n).is_none_or(|f| !same(f, frame))
            || !matches!(ty(n), "AstStatWhile" | "AstStatRepeat")
        {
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
    let ded = lb
        .iter()
        .find(|s| {
            ty(s) == "AstStatIf"
                && walk(&s["condition"])
                    .into_iter()
                    .any(|(n, _)| numeric_member(n, a.local("REC")) == Some(11))
        })
        .ok_or_else(|| err("cached frame: fused dispatch"))?;
    for (n, _) in walk(ded) {
        if ty(n) == "AstStatLocal"
            && array(&n["vars"]).len() == 1
            && numeric_member(first(&n["values"]), a.local("REC")) == Some(27)
        {
            a.set(first(&n["vars"]), "SEM")?;
            a.out["sem_index"] = json!(27);
            break;
        }
    }
    let mut sem_tables = vec![];
    for (n, _) in walk(ded) {
        let value = unparen(first(&n["values"]));
        if ty(n) == "AstStatLocal"
            && ty(value) == "AstExprIndexExpr"
            && a.role(&value["index"]) == Some("SEM")
        {
            sem_tables.push((
                first(&n["vars"]),
                loc_of(&value["expr"]).ok_or_else(|| err("cached frame: handler table"))?,
            ));
        }
    }
    if sem_tables.len() != 6 {
        return Err(err("cached frame: dedicated dispatch table count"));
    }
    for ((local, table), role) in sem_tables.iter().zip(["D5", "P1", "D3", "D2", "D4", "D1"]) {
        a.set(table, role)?;
        let rv = if role == "P1" {
            "PATV".into()
        } else {
            format!("{role}V")
        };
        a.set(local, &rv)?;
        let branch = walk(ded)
            .into_iter()
            .find_map(|(s, _)| {
                if ty(s) != "AstStatIf" {
                    return None;
                }
                let c = unparen(&s["condition"]);
                if !walk(c)
                    .into_iter()
                    .any(|(q, _)| loc_of(q).map(lkey) == Some(lkey(local)))
                {
                    return None;
                }
                let branch = if nil_eq(c).is_some() {
                    &s["elsebody"]
                } else {
                    &s["thenbody"]
                };
                let used = if role == "P1" {
                    walk(branch).into_iter().any(|(n, _)| {
                        ty(n) == "AstStatFor"
                            && walk(&n["to"])
                                .into_iter()
                                .any(|(n, _)| loc_of(n).map(lkey) == Some(lkey(local)))
                    })
                } else {
                    walk(branch).into_iter().any(|(n, _)| {
                        ty(n) == "AstExprCall" && loc_of(&n["func"]).map(lkey) == Some(lkey(local))
                    })
                };
                (ty(branch) == "AstStatBlock" && used).then_some(branch)
            })
            .ok_or_else(|| err(format!("cached frame: handler branch {role}")))?;
        a.branches
            .insert(if role == "P1" { "PAT".into() } else { rv }, branch);
        if matches!(role, "D5" | "P1") {
            let fallback = walk(ded)
                .into_iter()
                .find_map(|(n, _)| {
                    let v = unparen(first(&n["values"]));
                    (ty(n) == "AstStatAssign"
                        && loc_of(first(&n["vars"])).map(lkey) == Some(lkey(local))
                        && ty(v) == "AstExprIndexExpr")
                        .then_some(v)
                })
                .ok_or_else(|| err("cached frame: scoped handler table"))?;
            a.set(
                loc_of(&fallback["expr"]).unwrap(),
                if role == "D5" { "D6" } else { "P2" },
            )?;
        }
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
