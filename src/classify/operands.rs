//! Suggest operand permutations from a selected helper; the original dispatcher verifies them.
use super::*;
use std::{cell::RefCell, rc::Rc};

#[derive(Clone)]
enum Term {
    Number(i64),
    Field(String, u32),
    Role(&'static str),
    Index(Box<Term>, Box<Term>),
    Call(&'static str, Box<Term>),
    Unary(String, Box<Term>),
    Binary(String, Box<Term>, Box<Term>),
}

fn term(n: &Value, locals: &BTreeMap<String, Term>, env: &Env) -> Option<Term> {
    let n = unparen(n);
    match ty(n) {
        "AstExprConstantNumber" => cn(n)
            .filter(|v| v.is_finite() && v.fract() == 0.0)
            .map(|v| Term::Number(v as i64)),
        "AstExprLocal" => locals.get(&location(&n["local"])).cloned().or_else(|| {
            match env.get(&location(&n["local"]))? {
                V::Num(v) if v.is_finite() && v.fract() == 0.0 => Some(Term::Number(v as i64)),
                _ => None,
            }
        }),
        "AstExprIndexExpr" => Some(Term::Index(
            Box::new(term(&n["expr"], locals, env)?),
            Box::new(term(&n["index"], locals, env)?),
        )),
        "AstExprUnary" => Some(Term::Unary(
            n["op"].as_str()?.into(),
            Box::new(term(&n["expr"], locals, env)?),
        )),
        "AstExprBinary" => Some(Term::Binary(
            n["op"].as_str()?.into(),
            Box::new(term(&n["left"], locals, env)?),
            Box::new(term(&n["right"], locals, env)?),
        )),
        "AstExprCall" if n["self"] != true => {
            let f = unparen(&n["func"]);
            if f["type"] == "AstExprIndexName"
                && f["expr"]["global"] == "bit32"
                && f["index"] == "bxor"
            {
                let mut field = None;
                let mut mask = 0;
                for arg in array(&n["args"]) {
                    match term(arg, locals, env)? {
                        Term::Number(n) => mask ^= n as u32,
                        Term::Field(name, xor) if field.is_none() => {
                            field = Some(name);
                            mask ^= xor;
                        }
                        _ => return None,
                    }
                }
                return Some(if let Some(field) = field {
                    Term::Field(field, mask)
                } else {
                    Term::Number(i64::from(mask))
                });
            }
            if array(&n["args"]).len() == 1 {
                if let Some(Term::Role(role @ ("KGET" | "IMP"))) = term(f, locals, env) {
                    return Some(Term::Call(
                        role,
                        Box::new(term(&n["args"][0], locals, env)?),
                    ));
                }
            }
            None
        }
        _ => None,
    }
}

fn statements(
    block: &Value,
    locals: &mut BTreeMap<String, Term>,
    env: &Env,
    stores: &mut Vec<(Term, Term)>,
) -> Option<()> {
    for statement in array(&block["body"]) {
        match ty(statement) {
            "AstStatBlock" => statements(statement, locals, env, stores)?,
            "AstStatLocal" | "AstStatAssign" => {
                let targets = array(&statement["vars"]);
                let values = array(&statement["values"]);
                if ty(statement) == "AstStatLocal" && values.is_empty() {
                    continue;
                }
                if targets.len() != values.len() {
                    return None;
                }
                let mut updates = vec![];
                for (target, value) in targets.iter().zip(values) {
                    let value = term(value, locals, env)?;
                    if ty(statement) == "AstStatLocal" {
                        updates.push((location(target), value));
                    } else if let Some(local) = loc(target) {
                        updates.push((local, value));
                    } else {
                        stores.push((term(target, locals, env)?, value));
                    }
                }
                locals.extend(updates);
            }
            _ => return None,
        }
    }
    Some(())
}

fn register(term: &Term) -> Option<&Term> {
    match term {
        Term::Index(base, index) if matches!(base.as_ref(), Term::Role("REGS")) => Some(index),
        _ => None,
    }
}

fn suggestion(target: &Term, value: &Term) -> Option<(String, Value)> {
    let mut operands = Map::new();
    let mut put = |name: &str, value: &Term| -> Option<()> {
        let Term::Field(field, mask) = value else {
            return None;
        };
        operands.insert(name.into(), json!([field, mask]));
        Some(())
    };
    let name;
    if let Some(dest) = register(target) {
        put("A", dest)?;
        if let Some(src) = register(value) {
            put("B", src)?;
            name = "MOVE";
        } else {
            match value {
                Term::Field(..) => {
                    put("RF", value)?;
                    name = "LOADN";
                }
                Term::Call("KGET", field) => {
                    put("RF", field)?;
                    name = "LOADK";
                }
                Term::Call("IMP", field) => {
                    put("AUX", field)?;
                    name = "GETIMPORT";
                }
                Term::Unary(op, src) => {
                    put("B", register(src)?)?;
                    name = match op.as_str() {
                        "Minus" => "MINUS",
                        "Not" => "NOT",
                        "Len" => "LENGTH",
                        _ => return None,
                    };
                }
                Term::Binary(op, left, right) => {
                    put("B", register(left)?)?;
                    put("C", register(right)?)?;
                    name = match op.as_str() {
                        "Add" => "ADD",
                        "Sub" => "SUB",
                        "Mul" => "MUL",
                        "Div" => "DIV",
                        "Mod" => "MOD",
                        "Pow" => "POW",
                        "FloorDiv" => "IDIV",
                        _ => return None,
                    };
                }
                Term::Index(base, key) => {
                    put("B", register(base)?)?;
                    if let Term::Call("KGET", key) = key.as_ref() {
                        put("AUX", key)?;
                        name = "GETTABLEKS";
                    } else {
                        put("C", register(key)?)?;
                        name = "GETTABLE";
                    }
                }
                _ => return None,
            }
        }
    } else if let Term::Index(base, key) = target {
        put("A", register(value)?)?;
        put("B", register(base)?)?;
        if let Term::Call("KGET", key) = key.as_ref() {
            put("AUX", key)?;
            name = "SETTABLEKS";
        } else {
            put("C", register(key)?)?;
            name = "SETTABLE";
        }
    } else {
        return None;
    }
    let mut sources = BTreeSet::new();
    for value in operands.values() {
        if !sources.insert(value[0].as_str()?.to_owned()) {
            return None;
        }
    }
    Some((name.into(), Value::Object(operands)))
}

pub(super) fn infer(classifier: &mut Classifier, op: i64) -> Result<Option<(String, Value)>> {
    classifier.check_time()?;
    let empty = |body: &Value| {
        array(&body["body"])
            .iter()
            .all(|s| ty(s) == "AstStatReturn" && array(&s["list"]).is_empty())
    };
    if empty(&classifier.loader["simple_fn"]["body"]) {
        return Ok(Some(("NOP".into(), json!({}))));
    }
    let _heap = TrialHeap::new(vec![
        classifier.interp.globals.clone(),
        classifier.env_table.clone(),
    ]);
    let mut state = State::new("MOVE", 13, None, None, 0).map_err(vmerr)?;
    for (i, field) in FIELDS.iter().enumerate() {
        state.f.insert((*field).into(), 1001.0 + i as f64);
    }
    let env = classifier.seed(&state).map_err(vmerr)?;
    let args = classifier.args_for(&classifier.loader["call_roles"]["SIMPLE"], &state, Some(op));
    let roles = classifier.values(&state, Some(op));
    let captured = Rc::new(RefCell::new(Vec::new()));
    for item in array(&classifier.loader["simple_table_items"]) {
        let Some(table) = env.get(&location(&item[0])) else {
            continue;
        };
        let value = table.get(&V::Num(op as f64)).map_err(vmerr)?;
        let V::Func(function) = value else {
            continue;
        };
        let capture = captured.clone();
        let node = function.node.clone();
        table
            .set(
                V::Num(op as f64),
                V::host("capture helper", move |_, args| {
                    capture.borrow_mut().push((node.clone(), args));
                    Ok(vec![])
                }),
            )
            .map_err(vmerr)?;
    }
    classifier.interp.steps = 0;
    classifier.interp.log.clear();
    let call = classifier.interp.call(
        V::function(classifier.loader["simple_fn"].clone(), env.cells.clone()),
        args,
    );
    if call.is_err() || !classifier.interp.log.is_empty() {
        return Ok(None);
    }
    let captured = captured.borrow();
    let [(function, args)] = captured.as_slice() else {
        return Ok(None);
    };
    let mut locals = BTreeMap::new();
    for (local, value) in array(&function["args"]).iter().zip(args) {
        let symbol = if let V::Num(v) = value {
            if let Some(field) = FIELDS
                .iter()
                .find(|field| roles[**field].number().ok() == Some(*v))
            {
                Term::Field((*field).into(), 0)
            } else if v.is_finite() && v.fract() == 0.0 {
                Term::Number(*v as i64)
            } else {
                return Ok(None);
            }
        } else {
            let Some(role) = ["REGS", "UP", "KGET", "IMP", "ENV"]
                .into_iter()
                .find(|role| {
                    crate::luavm::lua_eq(value, &roles[*role])
                        || matches!((value,&roles[*role]),(V::Host(a,..),V::Host(b,..)) if a==b)
                })
            else {
                continue;
            };
            Term::Role(role)
        };
        locals.insert(location(local), symbol);
    }
    let mut stores = vec![];
    let mut body = function["body"].clone();
    if array(&body["body"])
        .last()
        .is_some_and(|s| ty(s) == "AstStatReturn" && array(&s["list"]).is_empty())
    {
        body["body"].as_array_mut().unwrap().pop();
    }
    if empty(&body) {
        return Ok(Some(("NOP".into(), json!({}))));
    }
    if statements(&body, &mut locals, &env, &mut stores).is_none() {
        return Ok(None);
    }
    let [(target, value)] = stores.as_slice() else {
        return Ok(None);
    };
    Ok(suggestion(target, value))
}
