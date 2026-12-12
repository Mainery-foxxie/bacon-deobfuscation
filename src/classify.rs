//! Behavioral handler classification. Unknown and ambiguous operations remain explicit.
use crate::{
    error::{Error, Result},
    luavm::{
        array, location, ty, unparen, walk, Env, Interp, LuaValue as V, TrialHeap, VmError,
        VmResult,
    },
    refspec::{self, Fields, State},
};
use serde_json::{json, Map, Value};
use std::{
    collections::{BTreeMap, BTreeSet},
    rc::Rc,
    time::{Duration, Instant},
};
mod operands;

pub const RAWF: [&str; 10] = ["op", "ef", "A", "B", "C", "RF", "HF", "AUX", "NXT", "ALT"];
pub const FIELDS: [&str; 6] = ["A", "B", "C", "RF", "HF", "AUX"];
pub type Domains = BTreeMap<String, Vec<Fields>>;
pub type Groups = Vec<(usize, Vec<Value>)>;
fn err(s: impl Into<String>) -> Error {
    Error::new("unsupported", s)
}
fn vmerr(e: VmError) -> Error {
    err(e.to_string())
}
fn loc(n: &Value) -> Option<String> {
    let n = unparen(n);
    if ty(n) == "AstExprLocal" {
        Some(location(&n["local"]))
    } else {
        None
    }
}
fn cn(n: &Value) -> Option<f64> {
    let n = unparen(n);
    if ty(n) == "AstExprConstantNumber" {
        n["value"].as_f64()
    } else {
        None
    }
}
pub fn indexed(v: &Value, i: i64) -> Option<&Value> {
    if let Some(m) = v.as_object() {
        m.get(&i.to_string())
    } else {
        v.as_array()
            .and_then(|a| usize::try_from(i).ok().and_then(|i| a.get(i)))
    }
}
pub fn permute(table: &Value, df: i64, raw: &Value, count: usize) -> Result<Vec<Value>> {
    let perm = indexed(table, df)
        .ok_or_else(|| err(format!("missing field permutation for format {df}")))?;
    if array(perm).len() != count {
        return Err(err(format!(
            "invalid {count}-field permutation for format {df}"
        )));
    }
    array(perm)
        .iter()
        .map(|i| {
            let index = i
                .as_u64()
                .filter(|&n| n > 0)
                .ok_or_else(|| err("invalid field permutation index"))?;
            array(raw)
                .get((index - 1) as usize)
                .cloned()
                .ok_or_else(|| err("record has too few fields for its permutation"))
        })
        .collect()
}

pub fn collect_domains(loader: &Value, dump: &Value) -> Result<Domains> {
    let mut out: Domains = BTreeMap::new();
    let mut add = |key: String, fields: Fields| {
        if !fields.is_empty() {
            let a = out.entry(key).or_default();
            if !a.contains(&fields) {
                a.push(fields);
            }
        }
    };
    let protos = dump["protos"]
        .as_object()
        .ok_or_else(|| err("dump has no prototypes"))?;
    for (pid, p) in protos {
        let pid = pid
            .parse::<i64>()
            .map_err(|_| err("invalid prototype id"))?;
        let df = p["df"]
            .as_i64()
            .ok_or_else(|| err("missing dispatch format"))?;
        let recs = p["recs"]
            .as_object()
            .ok_or_else(|| err("prototype has no records"))?;
        for rec in recs.values() {
            let mut parts = vec![];
            for raw in array(&rec["parts"]) {
                let vals = permute(&loader["fused_perm"], df, raw, 6)?;
                parts.push(
                    FIELDS
                        .iter()
                        .zip(vals)
                        .filter_map(|(k, v)| v.as_f64().map(|v| ((*k).into(), v)))
                        .collect::<Fields>(),
                );
            }
            if rec["ded"].as_str() != Some("-") && !rec["ded"].is_null() {
                let ti = as_int(&rec["ded"])?;
                let sem = as_int(&rec["sem"])?;
                let key = if ti == 6 { sem + pid * 256 } else { sem };
                for (i, f) in parts.into_iter().enumerate() {
                    add(format!("ded:{ti}:{key}:{i}"), f);
                }
                continue;
            }
            if !rec["pat"].is_null() {
                let xor = as_int(&dump["xorkey"])?;
                for (i, b) in pattern(&rec["pat"])?.into_iter().enumerate() {
                    if let Some(f) = parts.get(i) {
                        add(format!("op:{}", b ^ xor), f.clone());
                    }
                }
                continue;
            }
            let vals = permute(&loader["perm"], df, &rec["T"], 10)?;
            let f: Fields = RAWF
                .iter()
                .zip(vals)
                .filter_map(|(k, v)| v.as_f64().map(|v| ((*k).into(), v)))
                .collect();
            let op = *f
                .get("op")
                .ok_or_else(|| err("record opcode is not numeric"))?;
            add(
                format!("op:{}", op as i64),
                f.into_iter()
                    .filter(|(k, _)| FIELDS.contains(&k.as_str()))
                    .collect(),
            );
        }
    }
    Ok(out)
}
pub fn as_int(v: &Value) -> Result<i64> {
    v.as_i64()
        .or_else(|| v.as_u64().and_then(|v| i64::try_from(v).ok()))
        .or_else(|| v.as_str().and_then(|s| s.parse().ok()))
        .ok_or_else(|| err("expected an integer"))
}
pub fn pattern(v: &Value) -> Result<Vec<i64>> {
    if let Some(s) = v.as_str() {
        s.chars()
            .map(|c| {
                u8::try_from(c as u32)
                    .map(i64::from)
                    .map_err(|_| err("invalid pattern byte"))
            })
            .collect()
    } else {
        array(v)
            .iter()
            .map(|v| {
                let n = as_int(v)?;
                if (0..=255).contains(&n) {
                    Ok(n)
                } else {
                    Err(err("invalid pattern byte"))
                }
            })
            .collect()
    }
}
pub fn split_by_part(stmts: Vec<(Value, BTreeSet<usize>)>) -> Option<Groups> {
    let mut groups: Groups = vec![];
    let mut pending = vec![];
    for (s, ps) in stmts {
        if ps.len() > 1 {
            return None;
        }
        if ps.is_empty() {
            if let Some((_, g)) = groups.last_mut() {
                g.push(s);
            } else {
                pending.push(s);
            }
            continue;
        }
        let part = *ps.iter().next()?;
        if let Some((p, g)) = groups.last_mut() {
            if *p == part {
                g.push(s);
                continue;
            }
        }
        let mut g = std::mem::take(&mut pending);
        g.push(s);
        groups.push((part, g));
    }
    if pending.is_empty() {
        Some(groups)
    } else {
        None
    }
}
pub fn part_read(s: &Value, rec_loc: &str) -> Option<usize> {
    if ty(s) != "AstStatLocal" || array(&s["vars"]).len() != 1 || array(&s["values"]).len() != 1 {
        return None;
    }
    let v = unparen(&s["values"][0]);
    if ty(v) != "AstExprIndexExpr" || loc(&v["expr"]).as_deref() != Some(rec_loc) {
        return None;
    }
    let i = cn(&v["index"])?;
    if i < 11.0 {
        return None;
    }
    Some(i as usize - 11)
}
pub fn register_read(
    s: &Value,
    rec_loc: &str,
    var_part: &mut BTreeMap<String, usize>,
    part_of: &mut BTreeMap<String, usize>,
    reads: &mut BTreeMap<usize, Vec<Value>>,
) -> bool {
    if let Some(p) = part_read(s, rec_loc) {
        var_part.insert(location(&s["vars"][0]), p);
        reads.entry(p).or_default().push(s.clone());
        return true;
    }
    if ty(s) == "AstStatLocal" && array(&s["values"]).len() == 1 {
        let v = unparen(&s["values"][0]);
        if ty(v) == "AstExprCall" && array(&v["args"]).len() == 1 {
            if let Some(p) = loc(&v["args"][0]).and_then(|l| var_part.get(&l).copied()) {
                for v in array(&s["vars"]) {
                    part_of.insert(location(v), p);
                }
                reads.entry(p).or_default().push(s.clone());
                return true;
            }
        }
    }
    false
}
pub fn hoist_loop_reads(
    stmts: &[Value],
    rec_loc: &str,
    var_part: &mut BTreeMap<String, usize>,
    part_of: &mut BTreeMap<String, usize>,
    reads: &mut BTreeMap<usize, Vec<Value>>,
) -> Vec<Value> {
    let mut out = vec![];
    for s in stmts {
        if ty(s) == "AstStatBlock" {
            let inner = array(&s["body"]);
            let mut k = 0;
            while k < inner.len() && register_read(&inner[k], rec_loc, var_part, part_of, reads) {
                k += 1;
            }
            if k > 0 {
                out.extend_from_slice(&inner[k..]);
                continue;
            }
        } else if register_read(s, rec_loc, var_part, part_of, reads) {
            continue;
        }
        out.push(s.clone());
    }
    out
}

#[derive(Clone)]
pub enum Runner {
    Simple(i64),
    Remapped(i64, Value),
    Ctrl(i64),
    Block(Value),
    Whole(i64, Value),
    Micro(i64, Value, Vec<Value>),
    Group(i64, Value, Vec<Value>, String),
}
pub struct Classifier {
    pub loader: Value,
    pub interp: Interp,
    pub domains: Domains,
    pub trials: usize,
    pub deadline: Option<Instant>,
    pub profile_tables: Vec<String>,
    pub mapping: Value,
    loc: BTreeMap<String, String>,
    nil_locs: Vec<String>,
    env_table: V,
    error_helpers: BTreeMap<String, Value>,
    trial_functions: BTreeMap<String, Rc<Value>>,
}
impl Classifier {
    pub fn new(loader: &Value, domains: Domains, deadline: Option<Instant>) -> Self {
        let mut loc = BTreeMap::new();
        if let Some(roles) = loader["role_local"].as_object() {
            for (r, v) in roles {
                loc.insert(r.clone(), location(v));
            }
        }
        let mut nil_locs = vec![];
        for s in array(&loader["frame_body"]) {
            if ty(s) == "AstStatLocal" && array(&s["values"]).is_empty() {
                nil_locs.extend(array(&s["vars"]).iter().map(location));
            }
        }
        let mut profile_tables = vec![];
        if let Some(profile) = loc.get("PROF") {
            for statement in array(&loader["frame_body"]) {
                if ty(statement) != "AstStatLocal"
                    || array(&statement["vars"]).len() != 1
                    || array(&statement["values"]).len() != 1
                {
                    continue;
                }
                let value = unparen(&statement["values"][0]);
                if ty(value) != "AstExprTable" || array(&value["items"]).len() != 3 {
                    continue;
                }
                let mut valid = true;
                for (index, item) in array(&value["items"]).iter().enumerate() {
                    if !item["key"].is_null() {
                        valid = false;
                        break;
                    }
                    let mut e = unparen(&item["value"]);
                    if ty(e) != "AstExprBinary" || e["op"] != "Mod" || cn(&e["right"]) != Some(4.0)
                    {
                        valid = false;
                        break;
                    }
                    e = unparen(&e["left"]);
                    if index > 0 {
                        if ty(e) != "AstExprCall" || array(&e["args"]).len() != 1 {
                            valid = false;
                            break;
                        }
                        let f = unparen(&e["func"]);
                        let div = unparen(&e["args"][0]);
                        if ty(f) != "AstExprIndexName"
                            || f["index"] != "floor"
                            || unparen(&f["expr"])["global"] != "math"
                            || ty(div) != "AstExprBinary"
                            || div["op"] != "Div"
                            || cn(&div["right"]) != Some(4f64.powi(index as i32))
                        {
                            valid = false;
                            break;
                        }
                        e = unparen(&div["left"]);
                    }
                    if loc_of(e).as_ref() != Some(profile) {
                        valid = false;
                        break;
                    }
                }
                if valid {
                    profile_tables.push(location(&statement["vars"][0]));
                }
            }
        }
        let mut interp = Interp::new(60000);
        interp.deadline = deadline;
        let error_helpers = loader["funcs"]
            .as_object()
            .into_iter()
            .flatten()
            .filter_map(|(key, f)| {
                let body = array(&f["body"]["body"]);
                if array(&f["args"]).len() != 1 || body.len() != 1 || ty(&body[0]) != "AstStatExpr"
                {
                    return None;
                }
                let call = unparen(&body[0]["expr"]);
                let args = array(&call["args"]);
                (ty(call) == "AstExprCall"
                    && unparen(&call["func"])["global"] == "error"
                    && args.len() == 2
                    && loc_of(&args[0]) == Some(location(&f["args"][0]))
                    && cn(&args[1]) == Some(0.0))
                .then(|| (key.clone(), f.clone()))
            })
            .collect();
        // Share immutable syntax while binding fresh closure cells for every trial.
        let mut trial_functions = BTreeMap::new();
        for (table_index, item) in array(&loader["simple_table_items"]).iter().enumerate() {
            for (item_index, item) in array(&item[1]).iter().enumerate() {
                let expr = unparen(&item[1]);
                let function = if ty(expr) == "AstExprLocal" {
                    &loader["funcs"][location(&expr["local"])]
                } else {
                    expr
                };
                if ty(function) == "AstExprFunction" {
                    trial_functions.insert(
                        format!("table:{table_index}:{item_index}"),
                        Rc::new(function.clone()),
                    );
                }
            }
        }
        for key in ["simple_fn", "ctrl_fn"] {
            trial_functions.insert(key.into(), Rc::new(loader[key].clone()));
        }
        Self {
            loader: loader.clone(),
            interp,
            domains,
            trials: 24,
            deadline,
            profile_tables,
            mapping: json!({"simple":{},"hot":{},"ctrl":{},"ded":{},"junk":loader["junk_op"],"unknown":[]}),
            loc,
            nil_locs,
            env_table: refspec::opaque("ENV", &[]),
            error_helpers,
            trial_functions,
        }
    }
    fn check_time(&self) -> Result<()> {
        if self.deadline.is_some_and(|d| Instant::now() > d) {
            Err(Error::new("timeout", "classification took too long"))
        } else {
            Ok(())
        }
    }
    fn values(&self, st: &State, op: Option<i64>) -> BTreeMap<String, V> {
        let mut vals = BTreeMap::new();
        for (k, v) in [
            ("REGS", st.r.clone()),
            ("UP", st.up.clone()),
            ("ENV", self.env_table.clone()),
            ("NXT", st.nxt.clone()),
            ("ALT", st.alt.clone()),
            ("TOP", st.top.clone()),
            ("REC", st.rec.clone()),
            ("CLR", V::Bool(st.clr)),
            ("PROF", st.prof.clone()),
            ("VARARGS", st.varargs.clone()),
            ("NVAR", V::Num(st.nvar as f64)),
            ("PC", V::Num(1.0)),
        ] {
            vals.insert(k.into(), v);
        }
        for (k, v) in &st.f {
            vals.insert(k.to_uppercase(), V::Num(*v));
        }
        let op = V::Num(op.map(|v| v as f64).unwrap_or(st.field("op")));
        vals.insert("OP".into(), op);
        let tmpl = st.tmpl.clone();
        let rf = st.field("RF");
        let template_op = matches!(st.name.as_str(), "DUPTABLE" | "NEWTABLE");
        vals.insert(
            "KGET".into(),
            V::host_with_roots("kget", tmpl.iter().cloned().collect(), move |_, a| {
                let i = a.first().cloned().unwrap_or(V::Nil).number()?;
                Ok(vec![if template_op && i == rf {
                    tmpl.clone()
                        .unwrap_or_else(|| refspec::opaque("K", &[i as i64]))
                } else {
                    refspec::opaque("K", &[i as i64])
                }])
            }),
        );
        vals.insert(
            "IMP".into(),
            V::host("imp", |_, a| {
                Ok(vec![refspec::opaque(
                    "imp",
                    &[a.first().cloned().unwrap_or(V::Nil).integer()?],
                )])
            }),
        );
        vals.insert(
            "FUSED".into(),
            V::host("fused", |_, a| {
                let p = a.first().cloned().unwrap_or(V::Nil);
                (3..9).map(|k| p.get(&V::Num(k as f64))).collect()
            }),
        );
        vals
    }
    pub fn seed(&mut self, st: &State) -> VmResult<Env> {
        self.interp.unbound = Some(st.tag.clone());
        let mut env = Env::default();
        for l in &self.nil_locs {
            env.declare(l.clone(), V::Nil);
        }
        let mut values = self.values(st, None);
        if self.loader["cached_frame"] == true {
            let proto = V::table();
            if let Some(field) = self.loader["numeric_fields"]["cache_mode"].as_i64() {
                proto.set(V::Num(field as f64), V::Num(1.0))?;
            }
            values.insert("PROTO".into(), proto);
        }
        for (role, value) in &values {
            if let Some(l) = self.loc.get(role) {
                env.declare(l.clone(), value.clone());
            }
        }
        if let Some(aliases) = self.loader["role_aliases"].as_object() {
            for (local, role) in aliases {
                if let Some(value) = role.as_str().and_then(|role| values.get(role)) {
                    env.declare(local.clone(), value.clone());
                }
            }
        }
        if let Some(bindings) = self.loader["scalar_bindings"].as_object() {
            for (local, value) in bindings {
                let value = crate::model::decode_number(value)
                    .map_err(|e| crate::luavm::unsupported(e.message))?;
                env.declare(local.clone(), V::Num(value));
            }
        }
        for l in &self.profile_tables {
            env.declare(l.clone(), st.prof.clone());
        }
        if let Some(roles) = self.loader["roles"].as_object() {
            for (k, role) in roles {
                if role == "MKFN" {
                    env.declare(k.clone(), V::host("mkfn", |_, _| Ok(vec![])));
                }
            }
        }
        for (key, function) in &self.error_helpers {
            env.declare(
                key.clone(),
                V::function(function.clone(), env.cells.clone()),
            );
        }
        for (table_index, item) in array(&self.loader["simple_table_items"]).iter().enumerate() {
            let local = &item[0];
            let items = array(&item[1]);
            if items.is_empty() {
                continue;
            }
            let tab = V::table();
            for (item_index, item) in items.iter().enumerate() {
                let expr = unparen(&item[1]);
                let value = match ty(expr) {
                    "AstExprConstantNumber" | "AstExprConstantBool" | "AstExprConstantString" => {
                        self.interp.eval(expr, &mut env)?
                    }
                    "AstExprFunction" | "AstExprLocal" => self
                        .trial_functions
                        .get(&format!("table:{table_index}:{item_index}"))
                        .map(|f| V::function(f.clone(), env.cells.clone()))
                        .unwrap_or(V::Nil),
                    _ => V::Nil,
                };
                if !value.is_nil() {
                    let key = match &item[0] {
                        Value::String(s) => V::bytes(
                            &crate::astutil::unlatin1(s)
                                .map_err(|e| crate::luavm::unsupported(e.message))?,
                        ),
                        v => V::Num(v.as_f64().unwrap_or(0.0)),
                    };
                    tab.set(key, value)?;
                }
            }
            env.declare(location(local), tab);
        }
        Ok(env)
    }
    fn args_for(&self, roles: &Value, st: &State, op: Option<i64>) -> Vec<V> {
        let vals = self.values(st, op);
        array(roles)
            .iter()
            .map(|r| {
                vals.get(r.as_str().unwrap_or(""))
                    .cloned()
                    .unwrap_or(V::Nil)
            })
            .collect()
    }
    pub fn run(&mut self, runner: &Runner, st: &mut State) -> VmResult<()> {
        let mut env = self.seed(st)?;
        let mut ret = None;
        match runner {
            Runner::Remapped(op, mapping) => {
                let mut values = self.values(st, Some(*op));
                for (target, transform) in mapping
                    .as_object()
                    .ok_or_else(|| crate::luavm::unsupported("invalid operand map"))?
                {
                    let source = transform[0]
                        .as_str()
                        .ok_or_else(|| crate::luavm::unsupported("invalid operand source"))?;
                    let mask = transform[1]
                        .as_u64()
                        .ok_or_else(|| crate::luavm::unsupported("invalid operand mask"))?;
                    let value = st.f[target];
                    values.insert(
                        source.into(),
                        V::Num(if mask == 0 {
                            value
                        } else {
                            (value as u32 ^ mask as u32) as f64
                        }),
                    );
                }
                let args = array(&self.loader["call_roles"]["SIMPLE"])
                    .iter()
                    .map(|role| {
                        values
                            .get(role.as_str().unwrap_or(""))
                            .cloned()
                            .unwrap_or(V::Nil)
                    })
                    .collect();
                self.interp.call(
                    V::function(self.trial_functions["simple_fn"].clone(), env.cells),
                    args,
                )?;
            }
            Runner::Simple(op) => {
                let roles = &self.loader["call_roles"]["SIMPLE"];
                let args = self.args_for(roles, st, Some(*op));
                let f = V::function(self.trial_functions["simple_fn"].clone(), env.cells);
                self.interp.call(f, args)?;
            }
            Runner::Ctrl(op) => {
                let args = self.args_for(&self.loader["call_roles"]["CTRL"], st, Some(*op));
                let f = V::function(self.trial_functions["ctrl_fn"].clone(), env.cells);
                let res = self.interp.call(f, args)?;
                if let Some(v) = res.first() {
                    st.nxt = v.clone();
                }
                if let Some(v) = res.get(1) {
                    st.top = v.clone();
                }
                if let Some(v) = res.get(2).filter(|v| !v.is_nil()) {
                    if matches!(v, V::Table(_)) {
                        let count = v.get(&V::bytes(b"n"))?;
                        let count = if count.truthy() { count.integer()? } else { 0 };
                        st.ret = Some(
                            (1..=count)
                                .map(|i| v.get(&V::Num(i as f64)))
                                .collect::<VmResult<_>>()?,
                        );
                    } else {
                        st.ret = Some(vec![v.clone()]);
                    }
                }
            }
            Runner::Block(block) => {
                match self.interp.exec_block(block, &mut env) {
                    Err(VmError::Return(v)) => ret = Some(v),
                    Ok(()) => {}
                    Err(e) => return Err(e),
                }
                if let Some(l) = self.loc.get("NXT") {
                    st.nxt = env.get(l).unwrap_or(V::Nil);
                }
                if let Some(l) = self.loc.get("TOP") {
                    st.top = env.get(l).unwrap_or(V::Nil);
                }
                if let Some(v) = ret {
                    st.ret = Some(v);
                }
            }
            Runner::Whole(ti, f) => {
                let args = self.args_for(&self.loader["call_roles"][format!("D{ti}")], st, None);
                let res = self.interp.call(V::function(f.clone(), env.cells), args)?;
                if *ti == 1 {
                    st.ret = Some(res);
                }
            }
            Runner::Micro(ti, f, stmts) | Runner::Group(ti, f, stmts, _) => {
                let roles = self.loader["call_roles"]
                    [format!("D{}", if *ti == 6 { 5 } else { *ti })]
                .clone();
                let args = self.args_for(&roles, st, None);
                env = env.fork();
                for (i, p) in array(&f["args"]).iter().enumerate() {
                    env.declare(location(p), args.get(i).cloned().unwrap_or(V::Nil));
                }
                for s in stmts {
                    match self.interp.exec_stat(s, &mut env) {
                        Err(VmError::Return(v)) => {
                            ret = Some(v);
                            break;
                        }
                        Ok(()) => {}
                        Err(e) => return Err(e),
                    }
                }
                for (r, attr) in [("TOP", 0), ("NXT", 1)] {
                    if let Some(i) = array(&roles).iter().position(|v| v == r) {
                        if let Some(p) = array(&f["args"]).get(i) {
                            let v = env.get(&location(p)).unwrap_or(V::Nil);
                            if attr == 0 {
                                st.top = v;
                            } else {
                                st.nxt = v;
                            }
                        }
                    }
                }
                if let Runner::Group(_, _, _, mode) = runner {
                    if mode == "jump" || mode == "loop" && ret.is_none() {
                        st.nxt = st.alt.clone();
                    }
                } else if let Some(ret) = ret {
                    if *ti == 4 {
                        if ret.len() < 2 {
                            return Err(crate::luavm::unsupported(
                                "dedicated handler returns too few values",
                            ));
                        }
                        st.nxt = ret[0].clone();
                        st.top = ret[1].clone();
                    } else if matches!(ti, 2 | 3) {
                        st.top = ret.first().cloned().unwrap_or(V::Nil);
                    }
                }
            }
        }
        st.log = self.interp.log.clone();
        Ok(())
    }
    pub fn matches(
        &mut self,
        runner: &Runner,
        name: &str,
        domain: Option<&[Fields]>,
        variant: Option<&Fields>,
        strict: bool,
    ) -> Result<bool> {
        self.check_time()?;
        for t in 0..self.trials {
            self.check_time()?;
            let _heap = TrialHeap::new(vec![self.interp.globals.clone(), self.env_table.clone()]);
            let seed = 7919 * t as u64 + 13;
            let mut reference = State::new(name, seed, domain, variant, t).map_err(vmerr)?;
            let mut got = State::new(name, seed, domain, variant, t).map_err(vmerr)?;
            if self.loader["packed_frame"] == true {
                // Packed frames have no mutable record cache to recycle on return.
                reference.clr = false;
                got.clr = false;
            }
            if self.loader["cached_frame"] == true {
                // This VM tags reference captures; both trial states use the same representation.
                for state in [&reference, &got] {
                    for index in 0..12 {
                        state
                            .up
                            .get(&V::Num(index as f64))
                            .and_then(|value| value.set(V::Num(4.0), state.tag.clone()))
                            .map_err(vmerr)?;
                    }
                }
            }
            let ref_result = reference.run().and_then(|_| {
                if !strict && refspec::has_normalize(name) {
                    reference.normalize()
                } else {
                    Ok(())
                }
            });
            let a = match ref_result {
                Ok(()) => Some(reference.snapshot()),
                Err(VmError::Lua(_)) => None,
                Err(_) => return Ok(false),
            };
            self.interp.steps = 0;
            self.interp.log.clear();
            let got_result = self.run(runner, &mut got).and_then(|_| {
                if !strict && refspec::has_normalize(name) {
                    got.normalize()
                } else {
                    Ok(())
                }
            });
            let b = match got_result {
                Ok(()) => Some(got.snapshot()),
                Err(VmError::Lua(_)) => None,
                Err(_) => {
                    self.check_time()?;
                    return Ok(false);
                }
            };
            if a != b
                || self.loader["packed_frame"] == true
                    && reference.ret.is_some() != got.ret.is_some()
            {
                return Ok(false);
            }
        }
        Ok(true)
    }
    fn find(
        &mut self,
        runner: &Runner,
        key: Option<&str>,
        skip_return: bool,
        hf: Option<i64>,
    ) -> Result<Vec<String>> {
        let dom = key.and_then(|k| self.domains.get(k)).cloned();
        let variant = hf.map(|v| BTreeMap::from([("HF".into(), v as f64)]));
        let mut passes = vec![(false, false), (false, true)];
        if dom.as_ref().is_some_and(|v| !v.is_empty()) {
            passes.extend([(true, false), (true, true)]);
        }
        for (restricted, lenient) in passes {
            let mut out = vec![];
            for name in refspec::specs() {
                if skip_return && matches!(name.as_str(), "RETURN" | "TAILCALL")
                    || lenient && !refspec::has_normalize(&name)
                {
                    continue;
                }
                let dd = if restricted {
                    let fields = refspec::domain_fields(&name);
                    if fields.is_empty() {
                        continue;
                    }
                    let dd: Vec<Fields> = dom
                        .as_ref()
                        .unwrap()
                        .iter()
                        .map(|d| {
                            d.iter()
                                .filter(|(k, _)| fields.contains(&k.as_str()))
                                .map(|(k, v)| (k.clone(), *v))
                                .collect()
                        })
                        .filter(|d: &Fields| !d.is_empty())
                        .collect();
                    if dd.is_empty() {
                        continue;
                    }
                    Some(dd)
                } else {
                    None
                };
                if self.matches(runner, &name, dd.as_deref(), variant.as_ref(), !lenient)? {
                    out.push(name);
                }
            }
            if !out.is_empty() {
                return Ok(out);
            }
        }
        Ok(vec![])
    }
    fn unknown(&mut self, where_: &str, key: i64, why: impl Into<String>) {
        self.mapping["unknown"]
            .as_array_mut()
            .unwrap()
            .push(json!([where_, key, why.into()]));
    }
    fn pick(&mut self, names: Vec<String>, where_: &str, key: i64) -> Option<String> {
        if names.is_empty() {
            self.unknown(where_, key, "no reference operation matches");
            return None;
        }
        let mut uniq: BTreeSet<String> = names.iter().map(|n| strip_fixed(n).0).collect();
        if uniq.len() > 1 {
            uniq.remove("NOP");
            if uniq.len() != 1 {
                self.unknown(where_, key, format!("ambiguous: {}", names.join(",")));
                return None;
            }
        }
        let name = uniq.into_iter().next()?;
        names.into_iter().filter(|n| strip_fixed(n).0 == name).min()
    }
    pub fn structural(&self, body: &Value) -> Option<String> {
        let has_role = |node: &Value, role: &str| {
            loc(node).is_some_and(|key| {
                self.loc.get(role) == Some(&key)
                    || self.loader["roles"][&key] == role
                    || self.loader["role_aliases"][&key] == role
            })
        };
        let stmts = array(&body["body"]);
        if !stmts.is_empty()
            && ty(&stmts[0]) == "AstStatExpr"
            && stmts[1..]
                .iter()
                .all(|statement| ty(statement) == "AstStatReturn")
        {
            let e = unparen(&stmts[0]["expr"]);
            if ty(e) == "AstExprCall"
                && (unparen(&e["func"])["global"] == "error"
                    || loc(&e["func"]).is_some_and(|key| self.error_helpers.contains_key(&key)))
            {
                return Some("CAPTURE".into());
            }
        }
        fn field<'a>(
            node: &'a Value,
            loader: &Value,
            name: &str,
            numeric: &str,
        ) -> Option<&'a Value> {
            let node = unparen(node);
            ((ty(node) == "AstExprIndexName" && node["index"] == name)
                || (loader["layout"] == "numeric"
                    && ty(node) == "AstExprIndexExpr"
                    && cn(&node["index"])
                        .is_some_and(|n| Some(n) == loader["numeric_fields"][numeric].as_f64())))
            .then(|| unparen(&node["expr"]))
        }
        // shortcut: follow unchanged local initializers only; use CFG provenance for reassigned children.
        fn origin<'a>(
            mut node: &'a Value,
            bindings: &BTreeMap<String, &'a Value>,
            changed: &BTreeSet<String>,
        ) -> Option<&'a Value> {
            let mut seen = BTreeSet::new();
            loop {
                node = unparen(node);
                let Some(key) = loc(node) else {
                    return Some(node);
                };
                if changed.contains(&key) || !seen.insert(key.clone()) {
                    return None;
                }
                match bindings.get(&key) {
                    Some(value) => node = value,
                    None => return Some(node),
                }
            }
        }
        let mut nodes = vec![];
        walk(body, &mut nodes);
        let (mut bindings, mut changed) = (BTreeMap::new(), BTreeSet::new());
        for &node in &nodes {
            if ty(node) == "AstStatLocal" {
                let values = array(&node["values"]);
                for (i, var) in array(&node["vars"]).iter().enumerate() {
                    let key = location(var);
                    if values.len() != array(&node["vars"]).len()
                        || bindings.insert(key.clone(), &values[i]).is_some()
                    {
                        changed.insert(key);
                    }
                }
            } else if ty(node) == "AstStatAssign" {
                changed.extend(array(&node["vars"]).iter().filter_map(loc));
            } else if ty(node) == "AstStatCompoundAssign" {
                changed.extend(loc(&node["var"]));
            }
        }
        let resolve = |node| origin(node, &bindings, &changed);
        let mut closure = None;
        for &node in &nodes {
            if ty(node) != "AstExprCall" || node["self"] == true {
                continue;
            }
            let Some(maker) = resolve(&node["func"]) else {
                continue;
            };
            if !has_role(maker, "MK") && !has_role(maker, "MKFN") {
                continue;
            }
            let Some(child) = array(&node["args"]).first().and_then(resolve) else {
                continue;
            };
            // The upvalue count and the factory argument must come from the same child binding.
            if !nodes.iter().any(|n| {
                field(n, &self.loader, "numUpvalues", "num_upvalues")
                    .and_then(resolve)
                    .is_some_and(|base| std::ptr::eq(base, child))
            }) {
                continue;
            }
            let child = if ty(child) == "AstExprIndexExpr"
                && resolve(&child["expr"]).is_some_and(|n| has_role(n, "PROTOS"))
            {
                let mapped = unparen(&child["index"]);
                if ty(mapped) != "AstExprCall"
                    || mapped["self"] == true
                    || array(&mapped["args"]).len() != 1
                    || !resolve(&mapped["func"]).is_some_and(|n| has_role(n, "PROTOMAP"))
                {
                    continue;
                }
                let Some(source) = resolve(&mapped["args"][0]) else {
                    continue;
                };
                source
            } else {
                child
            };
            let name = if ty(child) == "AstExprIndexExpr"
                && resolve(&child["expr"])
                    .and_then(|n| field(n, &self.loader, "children", "children"))
                    .and_then(resolve)
                    .is_some_and(|n| has_role(n, "PROTO"))
            {
                "NEWCLOSURE"
            } else if ty(child) == "AstExprCall"
                && child["self"] != true
                && array(&child["args"]).len() == 1
                && resolve(&child["func"]).is_some_and(|n| has_role(n, "KGET"))
            {
                "DUPCLOSURE"
            } else {
                continue;
            };
            if closure.is_some_and(|previous| previous != name) {
                return None;
            }
            closure = Some(name);
        }
        if let Some(name) = closure {
            Some(name.into())
        } else if nodes.iter().any(|n| ty(n) == "AstStatForIn")
            && !nodes
                .iter()
                .any(|n| field(n, &self.loader, "numUpvalues", "num_upvalues").is_some())
        {
            Some("CLOSEUPVALS".into())
        } else {
            None
        }
    }
    fn classify_simple(&mut self, ops: &[i64]) -> Result<()> {
        if !ops.is_empty()
            && (ty(&self.loader["simple_fn"]) != "AstExprFunction"
                || array(&self.loader["call_roles"]["SIMPLE"]).len() != 12)
        {
            return Err(err("simple handler function or argument roles are missing"));
        }
        let mut ops = ops.to_vec();
        ops.sort();
        ops.dedup();
        for op in ops {
            let key = format!("op:{op}");
            let runner = Runner::Simple(op);
            let names = self.find(&runner, Some(&key), true, None)?;
            // Encoded register reads can both yield nil in an untransformed NOP trial.
            if names.is_empty() || names.iter().any(|name| name == "NOP") {
                if let Some((name, operands)) = operands::infer(self, op)? {
                    if self.matches(
                        &Runner::Remapped(op, operands.clone()),
                        &name,
                        None,
                        None,
                        true,
                    )? {
                        self.mapping["simple"][op.to_string()] =
                            json!({"name":name,"operands":operands});
                        continue;
                    }
                }
                if names.iter().any(|name| name == "NOP") {
                    self.unknown(
                        "simple",
                        op,
                        "NOP trial is inconclusive; register effects were not established",
                    );
                    continue;
                }
            }
            if !names.is_empty() {
                if let Some(n) = self.pick(names, "simple", op) {
                    self.mapping["simple"][op.to_string()] = json!(n);
                }
                continue;
            }
            let mut hf = Map::new();
            for h in 0..64 {
                let names = self.find(&runner, Some(&key), true, Some(h))?;
                if !names.is_empty() {
                    if let Some(n) = self.pick(names, &format!("simple/hf{h}"), op) {
                        hf.insert(h.to_string(), json!(n));
                    }
                }
            }
            if hf.is_empty() {
                self.unknown("simple", op, "handler could not be classified");
            } else {
                self.mapping["simple"][op.to_string()] = json!(["HF", hf]);
            }
        }
        Ok(())
    }
    pub fn classify_all(&mut self, ops: &[i64]) -> Result<Value> {
        self.classify_simple(ops)?;
        for family in ["hot", "ctrl"] {
            let chain = self.loader[format!("{family}_chain")].clone();
            for pair in array(&chain) {
                let op = as_int(&pair[0])?;
                let block = &pair[1];
                if family == "ctrl" {
                    if let Some(name) = self.structural(block) {
                        self.mapping[family][op.to_string()] = json!(name);
                        continue;
                    }
                }
                let runner = if family == "hot" {
                    Runner::Block(block.clone())
                } else {
                    Runner::Ctrl(op)
                };
                let names =
                    self.find(&runner, Some(&format!("op:{op}")), family == "ctrl", None)?;
                if let Some(name) = self.pick(names, family, op) {
                    self.mapping[family][op.to_string()] = json!(name);
                }
            }
        }
        for ti in 1..7 {
            let pairs = indexed(&self.loader["ded_decl"], ti)
                .cloned()
                .unwrap_or(json!([]));
            for pair in array(&pairs) {
                self.classify_ded(ti, as_int(&pair[0])?, &pair[1])?;
            }
        }
        Ok(self.mapping.clone())
    }
    fn classify_ded(&mut self, ti: i64, key: i64, f: &Value) -> Result<()> {
        let where_ = format!("ded{ti}");
        let roles = &self.loader["call_roles"][format!("D{}", if ti == 6 { 5 } else { ti })];
        let rec_loc = array(roles)
            .iter()
            .position(|role| role == "REC")
            .and_then(|index| array(&f["args"]).get(index))
            .map(location)
            .ok_or_else(|| err(format!("{where_}: record argument role is missing")))?;
        let mut f = f.clone();
        let mut scalars = self.loader["scalar_bindings"].clone();
        if let Some(scalars) = scalars.as_object_mut() {
            let mut nodes = vec![];
            walk(&f, &mut nodes);
            for n in nodes {
                let targets = match ty(n) {
                    "AstStatAssign" => array(&n["vars"]).iter().collect(),
                    "AstStatCompoundAssign" => vec![&n["var"]],
                    _ => Vec::new(),
                };
                for target in targets {
                    if let Some(key) = loc(target) {
                        scalars.remove(&key);
                    }
                }
            }
        }
        fold_record_indexes(&mut f, &rec_loc, &scalars);
        let part_base = match self.loader.get("part_base") {
            None => 11,
            Some(v) => v
                .as_u64()
                .and_then(|n| u32::try_from(n).ok())
                .filter(|&n| n > 0 && n <= u32::MAX - 7)
                .ok_or_else(|| err("invalid dedicated record part_base"))?,
        };
        if part_base != 11 {
            normalize_record_parts(&mut f, &rec_loc, part_base)?;
        }
        let f = &f;
        let body = array(&f["body"]["body"]);
        if ti == 1 {
            let names = self.find(&Runner::Whole(1, f.clone()), None, false, None)?;
            if let Some(name) = self.pick(names, &where_, key) {
                self.mapping["ded"][format!("{ti}:{key}")] = json!([[name, 0, {}, false]]);
            }
            return Ok(());
        }
        if body.iter().any(|s| ty(s) == "AstStatWhile") {
            return self.classify_loop_ded(ti, key, f);
        }
        let mut blocks: Vec<_> = body
            .iter()
            .filter(|s| ty(s) == "AstStatBlock")
            .cloned()
            .collect();
        let mut tail: Vec<_> = body
            .iter()
            .filter(|s| ty(s) != "AstStatBlock")
            .cloned()
            .collect();
        if tail.iter().any(|s| ty(s) != "AstStatReturn") {
            // Some builds omit do/end around each contiguous record-part operation.
            let mut groups: Vec<Vec<Value>> = vec![];
            let mut valid = true;
            for statement in body {
                if part_read(statement, &rec_loc).is_some() {
                    groups.push(vec![]);
                }
                if let Some(group) = groups.last_mut() {
                    group.push(statement.clone());
                } else {
                    valid = false;
                    break;
                }
            }
            if valid {
                blocks = groups
                    .into_iter()
                    .map(|body| json!({"type":"AstStatBlock","body":body}))
                    .collect();
                tail.clear();
            }
        }
        if blocks.is_empty() {
            self.unknown(&where_, key, "no micro-operations");
            return Ok(());
        }
        if tail.iter().any(|s| ty(s) != "AstStatReturn") {
            self.unknown(&where_, key, "unexpected statements in handler body");
            return Ok(());
        }
        let mut micro = vec![];
        for (k, block) in blocks.iter().enumerate() {
            let mut nodes = vec![];
            walk(block, &mut nodes);
            let part = nodes
                .into_iter()
                .filter(|n| {
                    ty(n) == "AstExprIndexExpr" && loc(&n["expr"]).as_deref() == Some(&rec_loc)
                })
                .filter_map(|n| cn(&n["index"]))
                .filter(|v| *v >= 11.0)
                .map(|v| v as usize - 11)
                .next_back();
            let Some(part) = part else {
                self.unknown(
                    &where_,
                    key,
                    format!("micro-operation {k} reads no record part"),
                );
                return Ok(());
            };
            let mut stmts = vec![block.clone()];
            if k + 1 == blocks.len() {
                stmts.extend(tail.clone());
            }
            let runner = Runner::Micro(ti, f.clone(), stmts);
            let names = self.find(&runner, Some(&format!("ded:{ti}:{key}:{part}")), true, None)?;
            let Some(name) = self.pick(names, &format!("{where_}/{key}.{k}"), key) else {
                return Ok(());
            };
            let (ir, fixed) = strip_fixed(&name);
            micro.push(json!([ir, part, fixed, refspec::is_ctrl(&name)]));
        }
        self.mapping["ded"][format!("{ti}:{key}")] = json!(micro);
        Ok(())
    }
    fn classify_loop_ded(&mut self, ti: i64, key: i64, f: &Value) -> Result<()> {
        let where_ = format!("ded{ti}");
        let body = array(&f["body"]["body"]);
        let Some(w) = body.last() else {
            return Ok(());
        };
        let cond = unparen(&w["condition"]);
        if ty(w) != "AstStatWhile"
            || body.iter().filter(|s| ty(s) == "AstStatWhile").count() != 1
            || ty(cond) != "AstExprConstantBool"
            || cond["value"] != true
        {
            self.unknown(&where_, key, "loop handler shape not recognised");
            return Ok(());
        }
        let roles = &self.loader["call_roles"][format!("D{}", if ti == 6 { 5 } else { ti })];
        let rec_index = array(roles)
            .iter()
            .position(|role| role == "REC")
            .ok_or_else(|| err("loop handler has no record argument"))?;
        let rec_loc = location(&f["args"][rec_index]);
        let (mut var_part, mut part_of, mut reads) =
            (BTreeMap::new(), BTreeMap::new(), BTreeMap::new());
        let mut others = vec![];
        for s in &body[..body.len() - 1] {
            if !register_read(s, &rec_loc, &mut var_part, &mut part_of, &mut reads) {
                others.push(s.clone());
            }
        }
        let loop_body = hoist_loop_reads(
            array(&w["body"]["body"]),
            &rec_loc,
            &mut var_part,
            &mut part_of,
            &mut reads,
        );
        let parts_in = |s: Value| {
            let mut nodes = vec![];
            walk(&s, &mut nodes);
            let ps = nodes
                .iter()
                .filter_map(|n| loc(n).and_then(|l| part_of.get(&l).copied()))
                .collect();
            (s, ps)
        };
        let pre_groups = split_by_part(others.into_iter().map(&parts_in).collect());
        let loop_groups = split_by_part(loop_body.into_iter().map(parts_in).collect());
        let (Some(pre), Some(groups)) = (pre_groups, loop_groups) else {
            self.unknown(&where_, key, "loop handler: micro-operations not separable");
            return Ok(());
        };
        if groups.is_empty() {
            self.unknown(&where_, key, "loop handler: micro-operations not separable");
            return Ok(());
        }
        let used: Vec<_> = pre.iter().chain(&groups).map(|g| g.0).collect();
        if used.iter().copied().collect::<BTreeSet<_>>().len() != used.len()
            || used.iter().any(|p| !reads.contains_key(p))
        {
            self.unknown(&where_, key, "loop handler: a record part is used twice");
            return Ok(());
        }
        let ctl: Vec<_> = groups
            .iter()
            .enumerate()
            .filter_map(|(i, (_, ss))| {
                let mut ns = vec![];
                for s in ss {
                    walk(s, &mut ns);
                }
                if ns.iter().any(|n| ty(n) == "AstStatReturn") {
                    Some(i)
                } else {
                    None
                }
            })
            .collect();
        if ctl.len() != 1 {
            self.unknown(&where_, key, "loop handler: loop control not found");
            return Ok(());
        }
        let ci = ctl[0];
        let shape = if ci == 0 && groups.len() > 1 {
            "head"
        } else if ci + 1 == groups.len() {
            "tail"
        } else {
            self.unknown(
                &where_,
                key,
                "loop handler: loop control in the middle of the body",
            );
            return Ok(());
        };
        let mut res = json!({"pre":[],"head":[],"body":[],"tail":[]});
        for (is_pre, gi, (part, ss)) in pre
            .iter()
            .enumerate()
            .map(|(i, g)| (true, i, g))
            .chain(groups.iter().enumerate().map(|(i, g)| (false, i, g)))
        {
            let modes: Vec<&str> = if is_pre {
                vec!["jump", "plain"]
            } else if gi == ci {
                vec!["loop"]
            } else {
                vec!["plain"]
            };
            let mut names = vec![];
            for mode in modes {
                let mut stmts = reads[part].clone();
                stmts.extend(ss.clone());
                names = self.find(
                    &Runner::Group(ti, f.clone(), stmts, mode.into()),
                    Some(&format!("ded:{ti}:{key}:{part}")),
                    true,
                    None,
                )?;
                if !names.is_empty() {
                    break;
                }
            }
            let Some(name) = self.pick(
                names,
                &format!(
                    "{where_}/{key}.{}{}",
                    if is_pre { "pre" } else { "loop" },
                    gi
                ),
                key,
            ) else {
                return Ok(());
            };
            let (ir, fixed) = strip_fixed(&name);
            let section = if is_pre {
                "pre"
            } else if gi == ci {
                shape
            } else {
                "body"
            };
            res[section].as_array_mut().unwrap().push(json!([
                ir,
                part,
                fixed,
                refspec::is_ctrl(&name)
            ]));
        }
        let expected = if shape == "head" {
            "FORGLOOP"
        } else {
            "FORNLOOP"
        };
        if res[shape][0][0] != expected {
            self.unknown(
                &where_,
                key,
                format!("loop handler: unexpected loop control {}", res[shape][0][0]),
            );
            return Ok(());
        }
        let prep = array(&res["pre"]);
        let check = if shape == "tail" {
            prep.len()
        } else {
            prep.len().saturating_sub(1)
        };
        if prep[..check].iter().any(|m| m[3] == true) {
            self.unknown(
                &where_,
                key,
                "loop handler: unexpected jump before the loop",
            );
            return Ok(());
        }
        self.mapping["ded"][format!("{ti}:{key}")] = json!({"loop":res});
        Ok(())
    }
}
fn fold_record_indexes(node: &mut Value, rec_loc: &str, scalars: &Value) {
    fn constant(node: &Value, scalars: &Value) -> Option<u32> {
        let node = unparen(node);
        if let Some(n) = cn(node).or_else(|| loc(node).and_then(|key| scalars[&key].as_f64())) {
            return (n.is_finite() && n.fract() == 0.0 && n >= 0.0 && n <= u32::MAX as f64)
                .then_some(n as u32);
        }
        if ty(node) == "AstExprCall" && node["self"] != true {
            let f = unparen(&node["func"]);
            if ty(f) == "AstExprIndexName"
                && unparen(&f["expr"])["global"] == "bit32"
                && f["index"] == "bxor"
            {
                return array(&node["args"])
                    .iter()
                    .try_fold(0, |value, arg| Some(value ^ constant(arg, scalars)?));
            }
        }
        None
    }
    if ty(node) == "AstExprIndexExpr" && loc(&node["expr"]).as_deref() == Some(rec_loc) {
        if let Some(index) = constant(&node["index"], scalars) {
            node["index"] = json!({"type":"AstExprConstantNumber","value":index,"location":node["index"]["location"]});
        }
    }
    match node {
        Value::Object(fields) => {
            for child in fields.values_mut() {
                fold_record_indexes(child, rec_loc, scalars);
            }
        }
        Value::Array(items) => {
            for child in items {
                fold_record_indexes(child, rec_loc, scalars);
            }
        }
        _ => {}
    }
}

fn normalize_record_parts(node: &mut Value, rec_loc: &str, base: u32) -> Result<()> {
    if ty(node) == "AstStatLocal"
        && array(&node["vars"]).len() == 1
        && array(&node["values"]).len() == 1
    {
        let mut value = &mut node["values"][0];
        while ty(value) == "AstExprGroup" {
            value = &mut value["expr"];
        }
        if ty(value) == "AstExprIndexExpr" && loc(&value["expr"]).as_deref() == Some(rec_loc) {
            let index = cn(&value["index"])
                .filter(|n| {
                    n.is_finite()
                        && n.fract() == 0.0
                        && *n >= f64::from(base)
                        && *n < f64::from(base) + 8.0
                })
                .ok_or_else(|| err("shifted dedicated record index is not a known part read"))?;
            // Trial records use slots 11..18; only the record-part coordinates change.
            value["index"] = json!({"type":"AstExprConstantNumber","value":index-f64::from(base)+11.0,"location":value["index"]["location"]});
            return Ok(());
        }
    }
    if loc(node).as_deref() == Some(rec_loc) {
        return Err(err("shifted dedicated record escapes direct indexed reads"));
    }
    match node {
        Value::Object(fields) => {
            for child in fields.values_mut() {
                normalize_record_parts(child, rec_loc, base)?;
            }
        }
        Value::Array(items) => {
            for child in items {
                normalize_record_parts(child, rec_loc, base)?;
            }
        }
        _ => {}
    }
    Ok(())
}

fn loc_of(v: &Value) -> Option<String> {
    loc(v)
}
pub fn strip_fixed(name: &str) -> (String, Value) {
    if let Some((b, c)) = refspec::fixed_call(name) {
        ("CALL".into(), json!({"B":b,"C":c}))
    } else {
        (name.into(), json!({}))
    }
}
pub fn classify(loader: &Value, dump: &Value, timeout: Duration) -> Result<Value> {
    let domains = collect_domains(loader, dump)?;
    let mut ops = vec![];
    if let Some(a) = dump["simple"].as_array() {
        for op in a {
            ops.push(as_int(op)?);
        }
    } else if let Some(m) = dump["simple"].as_object() {
        for op in m.keys() {
            ops.push(op.parse().map_err(|_| err("invalid simple opcode"))?);
        }
    }
    let deadline = Instant::now()
        .checked_add(timeout)
        .ok_or_else(|| Error::new("timeout", "invalid classification timeout"))?;
    let mut loader = loader.clone();
    loader["scalar_bindings"] = dump["scalars"].clone();
    Classifier::new(&loader, domains, Some(deadline)).classify_all(&ops)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn local(name: &str) -> Value {
        json!({"type":"AstExprLocal","local":{"location":name}})
    }

    fn dedicated_move(index: Value) -> Value {
        json!({"type":"AstExprFunction","args":[{"location":"rec"}],"body":{"type":"AstStatBlock","body":[{
            "type":"AstStatBlock","body":[
                {"type":"AstStatLocal","vars":[{"location":"part"}],"values":[{"type":"AstExprIndexExpr","expr":local("rec"),"index":index}]},
                {"type":"AstStatLocal","vars":[{"location":"a"},{"location":"b"},{"location":"c"},{"location":"rf"},{"location":"hf"},{"location":"aux"}],"values":[{"type":"AstExprCall","func":local("fused"),"args":[local("part")],"self":false}]},
                {"type":"AstStatAssign","vars":[{"type":"AstExprIndexExpr","expr":local("regs"),"index":local("a")}],"values":[{"type":"AstExprIndexExpr","expr":local("regs"),"index":local("b")}]}
            ]
        }]}})
    }

    fn classifier(base: Option<u64>) -> Classifier {
        let mut loader = json!({"role_local":{"REGS":{"location":"regs"},"FUSED":{"location":"fused"}},"call_roles":{"D2":["REC"]}});
        if let Some(base) = base {
            loader["part_base"] = json!(base);
        }
        Classifier::new(&loader, BTreeMap::new(), None)
    }

    fn closure_handler(numeric: bool, duplicate: bool) -> (Classifier, Value) {
        let index = |expr: Value, field: &str, slot: u64| {
            if numeric {
                json!({"type":"AstExprIndexExpr","expr":expr,"index":{"type":"AstExprConstantNumber","value":slot}})
            } else {
                json!({"type":"AstExprIndexName","expr":expr,"index":field})
            }
        };
        let child = if duplicate {
            json!({"type":"AstExprCall","func":local("kget"),"args":[local("rf")],"self":false})
        } else {
            json!({"type":"AstExprIndexExpr","expr":index(local("proto"),"children",26),"index":local("rf")})
        };
        let body = json!({"type":"AstStatBlock","body":[
            {"type":"AstStatLocal","vars":[{"location":"child"}],"values":[child]},
            {"type":"AstStatLocal","vars":[{"location":"nup"}],"values":[index(local("child"),"numUpvalues",3)]},
            {"type":"AstStatExpr","expr":{"type":"AstExprCall","func":local("make"),"args":[local("child"),local("up")],"self":false}}
        ]});
        let loader = json!({"layout":if numeric {"numeric"} else {"named"},"numeric_fields":{"num_upvalues":3,"children":26},"role_local":{"PROTO":{"location":"proto"},"KGET":{"location":"kget"}},"roles":{"make":"MKFN"}});
        (Classifier::new(&loader, BTreeMap::new(), None), body)
    }

    #[test]
    fn classify_structural_closures_preserve_linked_child_sources() {
        for numeric in [false, true] {
            for (duplicate, expected) in [(false, "NEWCLOSURE"), (true, "DUPCLOSURE")] {
                let (classifier, body) = closure_handler(numeric, duplicate);
                assert_eq!(classifier.structural(&body).as_deref(), Some(expected));
            }
        }
    }

    #[test]
    fn classify_structural_closures_follow_mapped_prototype_tables() {
        for (duplicate, expected) in [(false, "NEWCLOSURE"), (true, "DUPCLOSURE")] {
            let (mut classifier, mut body) = closure_handler(true, duplicate);
            classifier.loader["roles"]["protos"] = json!("PROTOS");
            classifier.loader["roles"]["map"] = json!("PROTOMAP");
            let child_id = body["body"][0]["values"][0].take();
            body["body"][0]["values"][0] = json!({
                "type":"AstExprIndexExpr", "expr":local("protos"),
                "index":{"type":"AstExprCall","func":local("map"),"args":[local("child_id")],"self":false}
            });
            body["body"].as_array_mut().unwrap().insert(0, json!({
                "type":"AstStatLocal", "vars":[{"location":"child_id"}], "values":[child_id]
            }));
            assert_eq!(classifier.structural(&body).as_deref(), Some(expected));
            for invalid in ["owner", "mapper", "method", "extra_argument", "reassigned"] {
                let mut changed = body.clone();
                let lookup = &mut changed["body"][1]["values"][0];
                match invalid {
                    "owner" => lookup["expr"] = local("unrelated"),
                    "mapper" => lookup["index"]["func"] = local("unrelated"),
                    "method" => lookup["index"]["self"] = json!(true),
                    "extra_argument" => lookup["index"]["args"]
                        .as_array_mut()
                        .unwrap()
                        .push(local("unrelated")),
                    "reassigned" => changed["body"].as_array_mut().unwrap().insert(1, json!({
                        "type":"AstStatAssign", "vars":[local("child_id")], "values":[local("unrelated")]
                    })),
                    _ => unreachable!(),
                }
                assert_eq!(classifier.structural(&changed), None, "{invalid}");
            }
        }
    }

    #[test]
    fn classify_structural_closure_requires_linked_factory_and_upvalue_count() {
        for duplicate in [false, true] {
            let (classifier, body) = closure_handler(true, duplicate);
            let mut missing = body.clone();
            missing["body"].as_array_mut().unwrap().pop();
            assert_eq!(classifier.structural(&missing), None);

            let mut wrong_factory = body.clone();
            wrong_factory["body"][2]["expr"]["func"] = local("unrecognized");
            assert_eq!(classifier.structural(&wrong_factory), None);

            let mut wrong_argument = body.clone();
            wrong_argument["body"][2]["expr"]["args"][0] = local("unrelated");
            assert_eq!(classifier.structural(&wrong_argument), None);

            let mut unrelated_count = body.clone();
            unrelated_count["body"][1]["values"][0]["expr"] = local("unrelated");
            assert_eq!(classifier.structural(&unrelated_count), None);

            let mut reassigned = body.clone();
            reassigned["body"].as_array_mut().unwrap().insert(
                2,
                json!({
                    "type":"AstStatAssign","vars":[local("child")],"values":[local("unrelated")]
                }),
            );
            assert_eq!(classifier.structural(&reassigned), None);
        }
    }

    #[test]
    fn classify_part_base_preserves_legacy_and_shifted_moves() {
        for (base, index) in [(None, 11), (Some(11), 11), (Some(41), 41), (Some(41), 42)] {
            let f = dedicated_move(json!({"type":"AstExprConstantNumber","value":index}));
            let original = f.clone();
            let mut classifier = classifier(base);
            classifier.classify_ded(2, 7, &f).unwrap();
            let part = if index == 42 { 1 } else { 0 };
            assert_eq!(
                classifier.mapping["ded"]["2:7"],
                json!([["MOVE", part, {}, false]])
            );
            assert_eq!(classifier.mapping["unknown"], json!([]));
            assert_eq!(f, original);
        }
    }

    #[test]
    fn classify_part_base_folds_only_unchanged_scalar_indexes() {
        let f = dedicated_move(local("encoded_index"));
        let mut classifier = classifier(Some(41));
        classifier.loader["scalar_bindings"] = json!({"encoded_index":41});
        classifier.classify_ded(2, 7, &f).unwrap();
        assert_eq!(
            classifier.mapping["ded"]["2:7"],
            json!([["MOVE", 0, {}, false]])
        );

        let mut changed = f.clone();
        changed["body"]["body"].as_array_mut().unwrap().insert(0, json!({
            "type":"AstStatAssign","vars":[local("encoded_index")],"values":[{"type":"AstExprConstantNumber","value":42}]
        }));
        assert!(classifier.classify_ded(2, 8, &changed).is_err());
    }

    #[test]
    fn classify_part_base_rejects_ambiguous_record_access() {
        for index in [
            local("dynamic_index"),
            json!({"type":"AstExprConstantNumber","value":37}),
            json!({"type":"AstExprConstantNumber","value":41.5}),
            json!({"type":"AstExprConstantNumber","value":49}),
        ] {
            let f = dedicated_move(index);
            assert!(classifier(Some(41)).classify_ded(2, 7, &f).is_err());
        }
        let mut write = dedicated_move(json!({"type":"AstExprConstantNumber","value":41}));
        write["body"]["body"][0]["body"].as_array_mut().unwrap().push(json!({
            "type":"AstStatAssign","vars":[{"type":"AstExprIndexExpr","expr":local("rec"),"index":{"type":"AstExprConstantNumber","value":41}}],"values":[local("part")]
        }));
        assert!(classifier(Some(41)).classify_ded(2, 7, &write).is_err());
    }

    #[test]
    fn classify_part_base_rejects_record_aliases_and_invalid_layouts() {
        let mut alias = dedicated_move(json!({"type":"AstExprConstantNumber","value":41}));
        alias["body"]["body"].as_array_mut().unwrap().insert(
            0,
            json!({
                "type":"AstStatLocal","vars":[{"location":"alias"}],"values":[local("rec")]
            }),
        );
        assert!(classifier(Some(41)).classify_ded(2, 7, &alias).is_err());

        let f = dedicated_move(json!({"type":"AstExprConstantNumber","value":41}));
        for base in [
            Value::Null,
            json!(0),
            json!(-1),
            json!(41.5),
            json!(u32::MAX),
        ] {
            let mut classifier = classifier(None);
            classifier.loader["part_base"] = base;
            assert!(classifier.classify_ded(2, 7, &f).is_err());
        }
    }
}
