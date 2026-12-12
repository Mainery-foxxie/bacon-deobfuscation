//! Fixed JSON render boundary for the native graph decompiler.
use crate::error::Result;
use crate::gen::Generator;
use crate::ir::{err, integer, Proto};
use crate::printer::{Printer, Scope};
use serde_json::{json, Value};
use std::collections::{BTreeMap, BTreeSet};

pub fn render(
    program: &Value,
    names: Option<&BTreeMap<String, String>>,
    annotate: bool,
) -> Result<Value> {
    let mut protos = BTreeMap::new();
    for (pid, p) in program["protos"]
        .as_object()
        .ok_or_else(|| err("missing program prototypes"))?
    {
        protos.insert(
            pid.parse().map_err(|_| err("invalid prototype id"))?,
            Proto::parse(p)?,
        );
    }
    let main = integer(&program["main"], "main prototype")?;
    let mut reserved = BTreeSet::new();
    let has_native = protos.values().any(|p| p.native);
    if has_native {
        reserved.extend(
            [
                "__bg_native_factory",
                "__bg_native_ref",
                "__bg_native_tag",
                "__newValue",
            ]
            .map(str::to_owned),
        );
    }
    for p in protos.values() {
        for (_, d) in &p.decoded {
            for (k, a) in &d.ins {
                if k == "GETIMPORT" {
                    reserved.insert(p.kbytes((a.aux >> 20) & 1023)?);
                }
                if matches!(k.as_str(), "GETGLOBAL" | "SETGLOBAL") {
                    let name = p.kbytes(a.aux)?;
                    reserved.insert(if crate::printer::identifier(&name) {
                        name
                    } else {
                        "getfenv".into()
                    });
                }
            }
        }
    }
    let mut gen = Generator::new(protos);
    let nup = gen
        .ctx
        .protos
        .get(&main)
        .ok_or_else(|| err("missing main prototype"))?
        .nup;
    let upvals = (0..nup).map(|_| gen.ctx.web("var", None, -1)).collect();
    let root = gen.run(main, upvals)?;
    let mut printer = Printer::new(gen, reserved, names.cloned().unwrap_or_default(), annotate);
    let lines = printer.block(&root.body, &Scope::new(None, false), "")?;
    let mut text = String::new();
    if has_native {
        let prelude = program["native_prelude"]
            .as_str()
            .filter(|s| !s.is_empty())
            .ok_or_else(|| err("native function implementations are missing"))?;
        text.push_str("local __bg_native_tag = {}\nlocal function __bg_native_ref(get, set)\n\tlocal value = setmetatable({}, {__index = function() return get() end, __newindex = function(_, _, v) set(v) end})\n\treturn {value, 1, nil, __bg_native_tag}\nend\n");
        text.push_str(prelude);
        text.push('\n');
    }
    text.push_str(&lines.join("\n"));
    text.push('\n');
    let boundaries = printer
        .gen
        .log
        .iter()
        .filter(|line| line.starts_with("semantic-boundary: late-open-call"))
        .cloned()
        .collect::<Vec<_>>();
    Ok(json!({"text":text,"log":printer.gen.log,
        "open_result_continuations":printer.open_result_continuations,
        "semantic_boundaries":boundaries}))
}
