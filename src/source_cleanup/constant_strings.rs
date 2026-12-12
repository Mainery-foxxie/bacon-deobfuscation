//! Static byte decoding with exact helper shapes and private, bounded constant analysis.
use super::*;
use std::{cell::RefCell, rc::Rc};

const DECODER: &str = r#"local function decode(input, key, cacheId)
if cacheId and _CACHE[cacheId] then return _CACHE[cacheId] end
local data
if type(input) == "string" then data = buffer.fromstring(input) else data = input end
local size = buffer.len(data)
local output = buffer.create(size)
for offset = 0, size - 1 do
buffer.writeu8(output, offset, bit32.bxor(buffer.readu8(data, offset), key, offset % 256))
end
local result = buffer.tostring(output)
if buffer.fill then buffer.fill(output, 0, 0) end
if cacheId then _CACHE[cacheId] = result end
return result
end"#;

fn native_aliases<'a>(root: &'a Value) -> Bindings<'a> {
    let mut bindings = Bindings::new(root);
    // A generated nil guard initializes one primitive alias exactly once.
    for (block, _) in walk(root) {
        if kind(block) != "AstStatBlock" {
            continue;
        }
        for pair in arr(block, "body").windows(2) {
            let (declaration, guard) = (&pair[0], &pair[1]);
            if kind(declaration) != "AstStatLocal"
                || arr(declaration, "vars").len() != 1
                || arr(declaration, "values").len() != 1
                || kind(guard) != "AstStatIf"
                || !guard["elsebody"].is_null()
            {
                continue;
            }
            let key = lkey(&declaration["vars"][0]);
            let body = arr(&guard["thenbody"], "body");
            if local_key(&guard["condition"]).as_ref() != Some(&key)
                || body.len() != 1
                || kind(&body[0]) != "AstStatAssign"
                || arr(&body[0], "vars").len() != 1
                || arr(&body[0], "values").len() != 1
                || local_key(&body[0]["vars"][0]).as_ref() != Some(&key)
            {
                continue;
            }
            let writes = bindings
                .nodes
                .iter()
                .filter(|(n, _)| {
                    targets(n)
                        .iter()
                        .any(|v| local_key(v).as_ref() == Some(&key))
                })
                .count();
            let Some(owner) = bindings.path(&declaration["values"][0]) else {
                continue;
            };
            let Some(member) = bindings.path(&body[0]["values"][0]) else {
                continue;
            };
            if writes == 1
                && owner.len() == 1
                && primitive(&owner)
                && member.len() == 2
                && member.first() == owner.first()
                && primitive(&member)
            {
                bindings.values.insert(key.clone(), &body[0]["values"][0]);
                bindings.writes.remove(&key);
            }
        }
    }
    bindings
}

fn closure_decoders(root: &Value, src: &Src<'_>) -> Result<(Vec<Edit>, usize)> {
    let b = native_aliases(root);
    if ["buffer", "bit32", "type"]
        .iter()
        .any(|p| b.global_writes.contains(*p))
    {
        return Ok((vec![], 0));
    }
    let reference = parse_ast(DECODER.as_bytes())?;
    let shape = normalized(&reference["body"][0]["func"], None, None, &HashMap::new());
    let mut edits = vec![];
    let mut strings = 0;
    for pair in arr(root, "body").windows(2) {
        let (declaration, block) = (&pair[0], &pair[1]);
        if kind(declaration) != "AstStatLocal"
            || !arr(declaration, "values").is_empty()
            || arr(declaration, "vars").len() != 1
            || kind(block) != "AstStatBlock"
        {
            continue;
        }
        let key = lkey(&declaration["vars"][0]);
        let body = arr(block, "body");
        let Some(assignment) = body.last() else {
            continue;
        };
        if kind(assignment) != "AstStatAssign"
            || arr(assignment, "vars").len() != 1
            || arr(assignment, "values").len() != 1
            || local_key(&assignment["vars"][0]).as_ref() != Some(&key)
            || body[..body.len() - 1].iter().any(|n| {
                kind(n) != "AstStatLocal"
                    || arr(n, "vars").len() != 1
                    || arr(n, "values").len() != 1
                    || !b.path(&n["values"][0]).is_some_and(|p| primitive(&p))
            })
        {
            continue;
        }
        let function = unparen(&assignment["values"][0]);
        if kind(function) != "AstExprFunction"
            || function["vararg"] == true
            || arr(function, "args").len() != 3
        {
            continue;
        }
        let writes = b
            .nodes
            .iter()
            .filter(|(n, _)| {
                targets(n)
                    .iter()
                    .any(|n| local_key(n).as_ref() == Some(&key))
            })
            .count();
        if writes != 1 {
            continue;
        }
        let (nodes, declared, _) = local_sets(function, Some(&b));
        let inside: HashSet<_> = nodes.iter().map(|n| id(n)).collect();
        let captures: HashSet<_> = nodes
            .iter()
            .filter_map(|n| local_key(n))
            .filter(|k| !declared.contains(k))
            .collect();
        let caches: Vec<_> = captures
            .iter()
            .filter(|k| {
                b.defs
                    .get(*k)
                    .is_some_and(|(_, v)| !b.writes.contains(*k) && empty_cache(v, &b))
            })
            .collect();
        if caches.len() != 1 {
            continue;
        }
        let cache = caches[0];
        if b.refs
            .get(cache)
            .is_some_and(|refs| refs.iter().any(|r| !inside.contains(&id(r))))
            || normalized(function, Some(&b), Some(cache), &HashMap::new()) != shape
        {
            continue;
        }
        let mut calls = vec![];
        let mut ids = HashMap::new();
        let mut valid = true;
        for reference in b.refs.get(&key).into_iter().flatten() {
            if id(reference) == id(&assignment["vars"][0]) {
                continue;
            }
            let mut parent = b.parents.get(&id(reference)).copied().flatten();
            while parent.is_some_and(|p| kind(p) == "AstExprGroup") {
                parent = parent.and_then(|p| b.parents.get(&id(p)).copied().flatten());
            }
            let Some(call) = parent else {
                valid = false;
                break;
            };
            let args = arr(call, "args");
            if kind(call) != "AstExprCall"
                || call["self"] == true
                || args.len() != 3
                || local_key(&call["func"]).as_ref() != Some(&key)
                || src.span(call)?.0 < src.span(block)?.1
                || kind(unparen(&args[0])) != "AstExprConstantString"
            {
                valid = false;
                break;
            }
            let (Some(mask), Some(cache_id)) = (integer(&args[1]), integer(&args[2])) else {
                valid = false;
                break;
            };
            let raw = unlatin1(text(unparen(&args[0]), "value"))?;
            if !(0..=255).contains(&mask)
                || raw.len() > 200000
                || ids
                    .insert(cache_id, (raw.clone(), mask))
                    .is_some_and(|old| old != (raw.clone(), mask))
            {
                valid = false;
                break;
            }
            calls.push((call, raw, mask as u8));
        }
        if !valid || calls.is_empty() {
            continue;
        }
        for (call, bytes, mask) in &calls {
            let decoded: Vec<_> = bytes
                .iter()
                .enumerate()
                .map(|(i, v)| v ^ mask ^ (i as u8))
                .collect();
            let (a, z) = src.span(call)?;
            edits.push((a, z, decoded_literal(call, &b, &decoded)));
        }
        edits.push((src.span(declaration)?.0, src.span(block)?.1, String::new()));
        strings += calls.len();
    }
    if strings > 0 {
        // Remove only primitive aliases/cache made unused by this proven decoder removal.
        let mut candidates = vec![];
        let body = arr(root, "body");
        for (i, n) in body.iter().enumerate() {
            if kind(n) != "AstStatLocal" || arr(n, "vars").len() != 1 || arr(n, "values").len() != 1
            {
                continue;
            }
            let key = lkey(&n["vars"][0]);
            if b.writes.contains(&key) {
                continue;
            }
            if b.path(&n["values"][0]).is_some_and(|p| primitive(&p))
                || empty_cache(&n["values"][0], &b)
            {
                let mut region = src.span(n)?;
                if i + 1 < body.len()
                    && kind(&body[i + 1]) == "AstStatIf"
                    && local_key(&body[i + 1]["condition"]).as_ref() == Some(&key)
                    && b.values.get(&key).is_some_and(|value| {
                        id(value) == id(&body[i + 1]["thenbody"]["body"][0]["values"][0])
                    })
                {
                    region.1 = src.span(&body[i + 1])?.1;
                }
                candidates.push((key, region));
            }
        }
        for _ in 0..candidates.len() {
            let mut changed = false;
            for (key, (a, z)) in &candidates {
                if edits.iter().any(|(first, last, _)| first <= a && z <= last) {
                    continue;
                }
                let refs = b.refs.get(key).map(Vec::as_slice).unwrap_or(&[]);
                if !refs.is_empty()
                    && refs.iter().all(|r| {
                        src.span(r).is_ok_and(|(first, last)| {
                            (*a <= first && last <= *z)
                                || edits.iter().any(|(a, z, _)| *a <= first && last <= *z)
                        })
                    })
                {
                    edits.push((*a, *z, String::new()));
                    changed = true;
                }
            }
            if !changed {
                break;
            }
        }
    }
    for (a, z, replacement) in &mut edits {
        if !replacement.is_empty() {
            continue;
        }
        let line_start = src.text[..*a].rfind('\n').map_or(0, |n| n + 1);
        let line_end = src.text[*z..].find('\n').map_or(src.text.len(), |n| *z + n);
        if src.text[line_start..*a].trim().is_empty() && src.text[*z..line_end].trim().is_empty() {
            *a = line_start;
            *z = (line_end + 1).min(src.text.len());
        }
    }
    Ok((outer(edits), strings))
}

pub(super) fn edits(root: &Value, src: &Src<'_>) -> Result<(Vec<Edit>, Value)> {
    let (mut edits, mut strings) = closure_decoders(root, src)?;
    if edits.is_empty() {
        let b = Bindings::new(root);
        let mut definitions = HashMap::new();
        for (node, _) in &b.nodes {
            if kind(node) == "AstStatLocal"
                && arr(node, "vars").len() == 1
                && arr(node, "values").len() == 1
            {
                definitions.insert(lkey(&node["vars"][0]), (*node, &node["values"][0]));
            } else if kind(node) == "AstStatLocalFunction" {
                definitions.insert(lkey(&node["name"]), (*node, &node["func"]));
            }
        }
        for (call, _) in &b.nodes {
            if kind(call) != "AstExprCall" || call["self"] == true || !arr(call, "args").is_empty()
            {
                continue;
            }
            let function = unparen(&call["func"]);
            if kind(function) != "AstExprFunction"
                || !arr(function, "args").is_empty()
                || function["vararg"] == true
            {
                continue;
            }
            let nodes = walk(function);
            if !nodes.iter().any(|(n, _)| kind(n) == "AstStatWhile")
                && arr(&function["body"], "body").len() > 3
            {
                continue;
            }
            if !nodes.iter().any(|(n, _)| {
                kind(n) == "AstStatWhile"
                    || kind(n) == "AstExprGlobal" && text(n, "global") == "buffer"
            }) {
                continue;
            }
            let mut analysis = Constants::new(&b, src, call, &definitions);
            let result = analysis.function(function, vec![], &HashMap::new(), 0);
            let replacement = if let Some(values) = result {
                let [Data::Bytes(bytes)] = values.as_slice() else {
                    continue;
                };
                decoded_literal(call, &b, bytes)
            } else {
                let Some((key, choices)) = analysis.choice else {
                    continue;
                };
                let Some((declaration, _)) = analysis.definitions.get(&key) else {
                    continue;
                };
                let name = text(&declaration["vars"][0], "name");
                if !ident(name)
                    || b.nodes.iter().any(|(n, _)| {
                        kind(n) == "AstLocal" && text(n, "name") == name && lkey(n) != key
                    })
                {
                    continue;
                }
                let body = arr(&function["body"], "body");
                let Some(first) = body.first() else { continue };
                let guard = unparen(&first["condition"]);
                if kind(first) == "AstStatIf"
                    && kind(guard) == "AstExprBinary"
                    && local_key(&guard["left"]).as_ref() == Some(&key)
                    && integer(&guard["right"]).is_some()
                {
                    continue;
                }
                let mut known = vec![];
                for choice in choices {
                    let mut analysis = Constants::new(&b, src, call, &definitions);
                    analysis.overrides.insert(key.clone(), Data::Number(choice));
                    let values = analysis.function(function, vec![], &HashMap::new(), 0);
                    let literal = values.as_ref().and_then(|values| match values.as_slice() {
                        [Data::Bytes(bytes)] => Some(format!("return {}", lua_str(bytes))),
                        [] => Some("return".to_owned()),
                        [Data::Nil] => Some("return nil".to_owned()),
                        _ => None,
                    });
                    known.push((choice, literal));
                }
                if !known
                    .iter()
                    .any(|(_, value)| value.as_ref().is_some_and(|v| v.starts_with("return \"")))
                {
                    continue;
                }
                let start = src.span(first)?.0;
                let end = src.span(body.last().unwrap())?.1;
                let line_start = src.text[..start].rfind('\n').map_or(0, |n| n + 1);
                let prefix = &src.text[line_start..start];
                let indent = if prefix.trim().is_empty() { prefix } else { "" };
                let mut branches = String::new();
                for (choice, literal) in &known {
                    if let Some(literal) = literal {
                        branches.push_str(&format!(
                            "{}{} {name} == {choice:.0} then {literal}\n",
                            if branches.is_empty() { "" } else { indent },
                            if branches.is_empty() { "if" } else { "elseif" }
                        ));
                    }
                }
                if known.iter().all(|(_, v)| v.is_some()) {
                    branches.push_str(indent);
                    branches.push_str("end");
                } else {
                    branches.push_str(&format!("{indent}end\n{indent}"));
                    branches.push_str(&src.text[start..end]);
                }
                let (a, z) = src.span(call)?;
                apply(&src.text[a..z], vec![(start - a, end - a, branches)])?
            };
            let (a, z) = src.span(call)?;
            edits.push((a, z, replacement));
            strings += 1;
        }
    }
    edits = outer(edits);
    let statements = edits
        .iter()
        .filter(|(_, _, replacement)| replacement.is_empty())
        .count();
    Ok((edits, json!({"strings":strings,"statements":statements})))
}

#[derive(Clone)]
enum Data<'a> {
    Nil,
    Bool(bool),
    Number(f64),
    Bytes(Vec<u8>),
    Buffer(Rc<RefCell<Vec<u8>>>),
    Native(String),
    Function(&'a Value, Rc<HashMap<String, Data<'a>>>),
}
type Locals<'a> = HashMap<String, Data<'a>>;
enum Flow<'a> {
    Next,
    Return(Vec<Data<'a>>),
    Break,
    Continue,
}
impl Data<'_> {
    fn truth(&self) -> bool {
        !matches!(self, Self::Nil | Self::Bool(false))
    }
    fn number(&self) -> Option<f64> {
        if let Self::Number(n) = self {
            Some(*n)
        } else {
            None
        }
    }
    fn integer(&self) -> Option<i64> {
        let n = self.number()?;
        (n.is_finite() && n.fract() == 0.0 && n.abs() <= 9007199254740992.0).then_some(n as i64)
    }
    fn u32(&self) -> Option<u32> {
        Some(self.integer()?.rem_euclid(4294967296) as u32)
    }
    fn type_name(&self) -> &'static [u8] {
        match self {
            Self::Nil => b"nil",
            Self::Bool(_) => b"boolean",
            Self::Number(_) => b"number",
            Self::Bytes(_) => b"string",
            Self::Buffer(_) => b"buffer",
            Self::Function(..) => b"function",
            Self::Native(path) if path.contains('.') || path == "type" => b"function",
            Self::Native(_) => b"table",
        }
    }
}

struct Constants<'a, 'b> {
    bindings: &'b Bindings<'a>,
    src: &'b Src<'b>,
    call: &'a Value,
    definitions: &'b HashMap<String, (&'a Value, &'a Value)>,
    resolving: HashSet<String>,
    steps: usize,
    allocated: usize,
    overrides: Locals<'a>,
    choice: Option<(String, Vec<f64>)>,
}
impl<'a, 'b> Constants<'a, 'b> {
    fn new(
        bindings: &'b Bindings<'a>,
        src: &'b Src<'b>,
        call: &'a Value,
        definitions: &'b HashMap<String, (&'a Value, &'a Value)>,
    ) -> Self {
        Self {
            bindings,
            src,
            call,
            definitions,
            resolving: HashSet::new(),
            steps: 0,
            allocated: 0,
            overrides: HashMap::new(),
            choice: None,
        }
    }
    fn tick(&mut self) -> Option<()> {
        self.steps += 1;
        (self.steps <= 50000).then_some(())
    }
    fn resolve(&mut self, key: &str, depth: usize) -> Option<Data<'a>> {
        if let Some(value) = self.overrides.get(key) {
            return Some(value.clone());
        }
        if self.bindings.writes.contains(key) || !self.resolving.insert(key.to_owned()) {
            return None;
        }
        let result = (|| {
            let &(declaration, value) = self.definitions.get(key)?;
            if self.src.span(declaration).ok()?.1 > self.src.span(self.call).ok()?.0 {
                return None;
            }
            let owner = self
                .bindings
                .parents
                .get(&id(declaration))
                .copied()
                .flatten()?;
            let mut parent = Some(self.call);
            while let Some(node) = parent {
                if id(node) == id(owner) {
                    let result = self.expr(value, &HashMap::new(), depth + 1);
                    if result.is_none() && self.choice.is_none() {
                        let value = unparen(value);
                        let alternatives = if kind(value) == "AstExprIfElse" {
                            Some((&value["trueExpr"], &value["falseExpr"]))
                        } else if kind(value) == "AstExprBinary" && text(value, "op") == "Or" {
                            let left = unparen(&value["left"]);
                            (kind(left) == "AstExprBinary" && text(left, "op") == "And")
                                .then_some((&left["right"], &value["right"]))
                        } else {
                            None
                        };
                        if let Some((left, right)) = alternatives {
                            if let (Some(a), Some(b)) = (integer(left), integer(right)) {
                                if a != b {
                                    self.choice = Some((key.to_owned(), vec![a as f64, b as f64]));
                                }
                            }
                        }
                    }
                    let value = result?;
                    // Earlier calls can mutate a factory's captured buffer before this builder.
                    return (!matches!(&value, Data::Buffer(_))
                        && !matches!(&value, Data::Function(_, captures) if !captures.is_empty()))
                    .then_some(value);
                }
                parent = self.bindings.parents.get(&id(node)).copied().flatten();
            }
            None
        })();
        self.resolving.remove(key);
        result
    }
    fn expr(&mut self, n: &'a Value, env: &Locals<'a>, depth: usize) -> Option<Data<'a>> {
        self.tick()?;
        if depth > 48 {
            return None;
        }
        let n = unparen(n);
        match kind(n) {
            "AstExprConstantNil" => Some(Data::Nil),
            "AstExprConstantBool" => Some(Data::Bool(n["value"].as_bool()?)),
            "AstExprConstantNumber" => Some(Data::Number(n["value"].as_f64()?)),
            "AstExprConstantString" => Some(Data::Bytes(unlatin1(text(n, "value")).ok()?)),
            "AstExprLocal" => {
                let key = lkey(&n["local"]);
                env.get(&key)
                    .cloned()
                    .or_else(|| self.resolve(&key, depth + 1))
            }
            "AstExprGlobal" => {
                let name = text(n, "global");
                (["buffer", "bit32", "math", "type"].contains(&name)
                    && !self.bindings.global_writes.contains(name))
                .then(|| Data::Native(name.to_owned()))
            }
            "AstExprIndexName" => {
                let Data::Native(owner) = self.expr(&n["expr"], env, depth + 1)? else {
                    return None;
                };
                let member = text(n, "index");
                let allowed = match owner.as_str() {
                    "buffer" => [
                        "fromstring",
                        "create",
                        "len",
                        "readu8",
                        "writeu8",
                        "tostring",
                        "fill",
                    ]
                    .contains(&member),
                    "bit32" => [
                        "bxor", "bor", "band", "bnot", "lrotate", "rrotate", "lshift", "rshift",
                        "countrz", "countlz",
                    ]
                    .contains(&member),
                    "math" => ["floor", "abs", "min", "max"].contains(&member),
                    _ => false,
                };
                allowed.then(|| Data::Native(format!("{owner}.{member}")))
            }
            "AstExprUnary" => {
                let value = self.expr(&n["expr"], env, depth + 1)?;
                match text(n, "op") {
                    "Not" => Some(Data::Bool(!value.truth())),
                    "Minus" => Some(Data::Number(-value.number()?)),
                    "Len" => match value {
                        Data::Bytes(b) => Some(Data::Number(b.len() as f64)),
                        _ => None,
                    },
                    _ => None,
                }
            }
            "AstExprBinary" => {
                let left = self.expr(&n["left"], env, depth + 1)?;
                let op = text(n, "op");
                if op == "And" && !left.truth() || op == "Or" && left.truth() {
                    return Some(left);
                }
                let right = self.expr(&n["right"], env, depth + 1)?;
                if ["And", "Or"].contains(&op) {
                    return Some(right);
                }
                if ["CompareEq", "CompareNe"].contains(&op) {
                    let equal = match (&left, &right) {
                        (Data::Nil, Data::Nil) => true,
                        (Data::Bool(a), Data::Bool(b)) => a == b,
                        (Data::Number(a), Data::Number(b)) => a == b,
                        (Data::Bytes(a), Data::Bytes(b)) => a == b,
                        (Data::Buffer(a), Data::Buffer(b)) => Rc::ptr_eq(a, b),
                        (Data::Native(a), Data::Native(b)) => a == b,
                        (Data::Function(..), _) | (_, Data::Function(..)) => return None,
                        _ => false,
                    };
                    return Some(Data::Bool(equal == (op == "CompareEq")));
                }
                let (a, b) = (left.number()?, right.number()?);
                if op.starts_with("Compare") {
                    return Some(Data::Bool(match op {
                        "CompareLt" => a < b,
                        "CompareLe" => a <= b,
                        "CompareGt" => a > b,
                        "CompareGe" => a >= b,
                        _ => return None,
                    }));
                }
                let value = crate::luavm::arith(
                    op,
                    crate::luavm::LuaValue::Num(a),
                    crate::luavm::LuaValue::Num(b),
                )
                .ok()?
                .number()
                .ok()?;
                value.is_finite().then_some(Data::Number(value))
            }
            "AstExprIfElse" => {
                let branch = if self.expr(&n["condition"], env, depth + 1)?.truth() {
                    "trueExpr"
                } else {
                    "falseExpr"
                };
                self.expr(&n[branch], env, depth + 1)
            }
            "AstExprFunction" => {
                let (_, declared, _) = local_sets(n, None);
                if walk(n)
                    .iter()
                    .filter_map(|(n, _)| local_key(n))
                    .any(|key| !declared.contains(&key) && self.bindings.writes.contains(&key))
                {
                    return None;
                }
                Some(Data::Function(n, Rc::new(env.clone())))
            }
            "AstExprCall" => Some(
                self.call_expr(n, env, depth + 1)?
                    .into_iter()
                    .next()
                    .unwrap_or(Data::Nil),
            ),
            "AstExprVarargs" => Some(env.get("...0").cloned().unwrap_or(Data::Nil)),
            _ => None,
        }
    }
    fn list(
        &mut self,
        nodes: &'a [Value],
        env: &Locals<'a>,
        depth: usize,
    ) -> Option<Vec<Data<'a>>> {
        let mut out = vec![];
        for (i, n) in nodes.iter().enumerate() {
            if i + 1 == nodes.len() && kind(n) == "AstExprCall" {
                out.extend(self.call_expr(n, env, depth + 1)?);
            } else if i + 1 == nodes.len() && kind(n) == "AstExprVarargs" {
                let mut i = 0;
                while let Some(value) = env.get(&format!("...{i}")) {
                    out.push(value.clone());
                    i += 1;
                }
            } else {
                out.push(self.expr(n, env, depth + 1)?);
            }
        }
        Some(out)
    }
    fn call_expr(&mut self, n: &'a Value, env: &Locals<'a>, depth: usize) -> Option<Vec<Data<'a>>> {
        if depth > 48 || n["self"] == true {
            return None;
        }
        let function = self.expr(&n["func"], env, depth + 1)?;
        let args = self.list(arr(n, "args"), env, depth + 1)?;
        match function {
            Data::Native(name) => self.native(&name, args),
            Data::Function(function, captures) => {
                self.function(function, args, &captures, depth + 1)
            }
            _ => None,
        }
    }
    fn function(
        &mut self,
        function: &'a Value,
        args: Vec<Data<'a>>,
        captures: &Locals<'a>,
        depth: usize,
    ) -> Option<Vec<Data<'a>>> {
        self.tick()?;
        if depth > 48 {
            return None;
        }
        let mut env = captures.clone();
        env.retain(|key, _| !key.starts_with("..."));
        let mut owned = HashSet::new();
        for (i, parameter) in arr(function, "args").iter().enumerate() {
            let key = lkey(parameter);
            owned.insert(key.clone());
            env.insert(key, args.get(i).cloned().unwrap_or(Data::Nil));
        }
        if function["vararg"] == true {
            for (i, value) in args
                .into_iter()
                .skip(arr(function, "args").len())
                .enumerate()
            {
                env.insert(format!("...{i}"), value);
            }
        }
        match self.block(&function["body"], &mut env, &mut owned, depth + 1)? {
            Flow::Return(values) => Some(values),
            Flow::Next => Some(vec![]),
            _ => None,
        }
    }
    fn block(
        &mut self,
        block: &'a Value,
        env: &mut Locals<'a>,
        owned: &mut HashSet<String>,
        depth: usize,
    ) -> Option<Flow<'a>> {
        let nodes = if kind(block) == "AstStatBlock" {
            arr(block, "body")
        } else {
            std::slice::from_ref(block)
        };
        for node in nodes {
            let flow = self.statement(node, env, owned, depth + 1)?;
            if !matches!(flow, Flow::Next) {
                return Some(flow);
            }
        }
        Some(Flow::Next)
    }
    fn statement(
        &mut self,
        n: &'a Value,
        env: &mut Locals<'a>,
        owned: &mut HashSet<String>,
        depth: usize,
    ) -> Option<Flow<'a>> {
        self.tick()?;
        if depth > 48 {
            return None;
        }
        match kind(n) {
            "AstStatBlock" => return self.block(n, env, owned, depth + 1),
            "AstStatLocal" | "AstStatAssign" => {
                let values = self.list(arr(n, "values"), env, depth + 1)?;
                for (i, var) in arr(n, "vars").iter().enumerate() {
                    let key = if kind(n) == "AstStatLocal" {
                        lkey(var)
                    } else {
                        local_key(var)?
                    };
                    if kind(n) == "AstStatLocal" {
                        owned.insert(key.clone());
                    } else if !owned.contains(&key) {
                        return None;
                    }
                    env.insert(key, values.get(i).cloned().unwrap_or(Data::Nil));
                }
            }
            "AstStatIf" => {
                let branch = if self.expr(&n["condition"], env, depth + 1)?.truth() {
                    "thenbody"
                } else {
                    "elsebody"
                };
                if !n[branch].is_null() {
                    return self.block(&n[branch], env, owned, depth + 1);
                }
            }
            "AstStatWhile" => {
                while self.expr(&n["condition"], env, depth + 1)?.truth() {
                    self.tick()?;
                    match self.block(&n["body"], env, owned, depth + 1)? {
                        Flow::Return(v) => return Some(Flow::Return(v)),
                        Flow::Break => break,
                        _ => {}
                    }
                }
            }
            "AstStatFor" => {
                let from = self.expr(&n["from"], env, depth + 1)?.integer()?;
                let to = self.expr(&n["to"], env, depth + 1)?.integer()?;
                let step = if n["step"].is_null() {
                    1
                } else {
                    self.expr(&n["step"], env, depth + 1)?.integer()?
                };
                if step == 0 {
                    return None;
                }
                let key = lkey(&n["var"]);
                owned.insert(key.clone());
                let mut value = from;
                while if step > 0 { value <= to } else { value >= to } {
                    self.tick()?;
                    env.insert(key.clone(), Data::Number(value as f64));
                    match self.block(&n["body"], env, owned, depth + 1)? {
                        Flow::Return(v) => return Some(Flow::Return(v)),
                        Flow::Break => break,
                        _ => {}
                    }
                    value = value.checked_add(step)?;
                }
            }
            "AstStatExpr" => {
                self.expr(&n["expr"], env, depth + 1)?;
            }
            "AstStatReturn" => {
                return Some(Flow::Return(self.list(arr(n, "list"), env, depth + 1)?))
            }
            "AstStatBreak" => return Some(Flow::Break),
            "AstStatContinue" => return Some(Flow::Continue),
            _ => return None,
        }
        Some(Flow::Next)
    }
    fn native(&mut self, name: &str, args: Vec<Data<'a>>) -> Option<Vec<Data<'a>>> {
        self.tick()?;
        let arg = |i: usize| args.get(i);
        let index = |i: usize| usize::try_from(arg(i)?.integer()?).ok();
        let one = |v| Some(vec![v]);
        if name == "type" {
            return one(Data::Bytes(arg(0)?.type_name().to_vec()));
        }
        if name.starts_with("buffer.") {
            if name == "buffer.create" || name == "buffer.fromstring" {
                let bytes = if name == "buffer.create" {
                    let size = index(0)?;
                    if size > 200000 {
                        return None;
                    }
                    vec![0; size]
                } else {
                    let Data::Bytes(bytes) = arg(0)? else {
                        return None;
                    };
                    bytes.clone()
                };
                self.allocated = self.allocated.checked_add(bytes.len())?;
                if self.allocated > 1000000 {
                    return None;
                }
                return one(Data::Buffer(Rc::new(RefCell::new(bytes))));
            }
            let Data::Buffer(buffer) = arg(0)? else {
                return None;
            };
            match name {
                "buffer.len" => return one(Data::Number(buffer.borrow().len() as f64)),
                "buffer.tostring" => return one(Data::Bytes(buffer.borrow().clone())),
                "buffer.readu8" => {
                    return one(Data::Number(*buffer.borrow().get(index(1)?)? as f64))
                }
                "buffer.writeu8" => {
                    *buffer.borrow_mut().get_mut(index(1)?)? = arg(2)?.u32()? as u8;
                    return Some(vec![]);
                }
                "buffer.fill" => {
                    let offset = index(1)?;
                    let value = arg(2)?.u32()? as u8;
                    let count = if args.len() > 3 {
                        index(3)?
                    } else {
                        buffer.borrow().len().checked_sub(offset)?
                    };
                    buffer
                        .borrow_mut()
                        .get_mut(offset..offset.checked_add(count)?)?
                        .fill(value);
                    return Some(vec![]);
                }
                _ => return None,
            }
        }
        if name.starts_with("bit32.") {
            let value = match &name[6..] {
                "bxor" | "bor" | "band" => {
                    let mut value = if name == "bit32.band" { u32::MAX } else { 0 };
                    for arg in &args {
                        let n = arg.u32()?;
                        value = match name {
                            "bit32.band" => value & n,
                            "bit32.bor" => value | n,
                            _ => value ^ n,
                        };
                    }
                    value
                }
                "bnot" => !arg(0)?.u32()?,
                "lrotate" => arg(0)?.u32()?.rotate_left(arg(1)?.u32()? & 31),
                "rrotate" => arg(0)?.u32()?.rotate_right(arg(1)?.u32()? & 31),
                "countrz" => arg(0)?.u32()?.trailing_zeros(),
                "countlz" => arg(0)?.u32()?.leading_zeros(),
                "lshift" | "rshift" => {
                    let value = arg(0)?.u32()?;
                    let shift = arg(1)?.integer()?;
                    if !(-31..=31).contains(&shift) {
                        0
                    } else if (name == "bit32.lshift") == (shift >= 0) {
                        value.wrapping_shl(shift.unsigned_abs() as u32)
                    } else {
                        value.wrapping_shr(shift.unsigned_abs() as u32)
                    }
                }
                _ => return None,
            };
            return one(Data::Number(value as f64));
        }
        let value = match name {
            "math.floor" => arg(0)?.number()?.floor(),
            "math.abs" => arg(0)?.number()?.abs(),
            "math.min" | "math.max" => {
                let mut value = arg(0)?.number()?;
                for arg in args.iter().skip(1) {
                    let n = arg.number()?;
                    value = if name == "math.min" {
                        value.min(n)
                    } else {
                        value.max(n)
                    };
                }
                value
            }
            _ => return None,
        };
        value.is_finite().then(|| vec![Data::Number(value)])
    }
}
