//! Audited leaf helpers and UI callbacks of the pinned ed4875be66eb image.
use super::{err, number};
use crate::{
    decode::{Decoder, NONE},
    engine::compile_check,
    error::Result,
    fidelity,
    gen::Generator,
    ir::{Args, Hint, Proto},
    model::Options,
    printer::{Printer, Scope},
};
use serde_json::{json, Map, Value};
use std::collections::{BTreeMap, BTreeSet};

// Parameters belong to the recovered function. Captures belong to its explanatory wrapper.
const HELPERS: &[(u32, &str, &[&str], &[&str])] = &[
    (4, "identity", &["value"], &[]),
    (13, "callMethod", &["object", "key", "argument"], &[]),
    (14, "readField", &["object", "key"], &[]),
    (
        126,
        "makeTextLabel",
        &["parent", "text", "layoutOrder"],
        &[],
    ),
    (76, "bindCancel76", &[], &["target"]),
    (77, "bindCancel77", &[], &["target"]),
    (119, "bindResetText", &[], &["button"]),
    (
        122,
        "bindToggleMinimized",
        &[],
        &["state", "first", "second"],
    ),
    (130, "bindProtectedCall", &[], &["callback"]),
    (138, "bindDisconnect", &[], &["connection"]),
    (139, "bindDestroyMainGui", &[], &["state"]),
];

pub(super) fn is_helper(pid: u32) -> bool {
    HELPERS.iter().any(|&(id, ..)| id == pid)
}

fn helper_path(
    image: &Value,
    decoder: &Decoder<'_>,
    pid: u32,
    captures: usize,
) -> Result<(Value, Value)> {
    let mut proto = image["protos"][pid.to_string()].clone();
    if proto["nup"].as_u64() != Some(captures as u64)
        || proto["kids"].as_array().is_none_or(|kids| !kids.is_empty())
    {
        return Err(err("unexpected helper captures or nested functions"));
    }
    let entry = proto["entry"]
        .as_u64()
        .ok_or_else(|| err("missing helper entry"))?;
    let mut decoded = Map::new();
    let mut path = Vec::new();
    let mut logical = Vec::new();
    let mut pending = vec![entry];
    let mut returns = 0;
    while let Some(rid) = pending.pop() {
        let key = rid.to_string();
        if decoded.contains_key(&key) {
            continue;
        }
        let node = decoder.decode(i64::from(pid), rid)?;
        if node.get("extra").is_some() {
            return Err(err("unexpected record expansion in helper"));
        }
        path.push(rid);
        logical.push(number(&proto["recs"][&key]["logical"])?);
        let next = number(&node["nxt"])? as u64;
        let alt = number(&node["alt"])? as u64;
        match node["ctrl"][0].as_str() {
            Some("RETURN") if next == NONE && alt == NONE => returns += 1,
            Some("JUMPIFNOT") if next != NONE && alt != NONE => pending.extend([alt, next]),
            None if node["ctrl"].is_null() && next != NONE && alt == NONE => pending.push(next),
            _ => return Err(err("unexpected helper control instruction or successor")),
        }
        decoded.insert(key, node);
    }
    if returns != 1 {
        return Err(err("helper has no unique return"));
    }
    let evidence = json!({"entry_record":proto["entry"], "declared_records":proto["nrec"],
        "register_base":proto["rs"], "declared_parameters":proto["np"], "captures":captures,
        "record_ids":path, "logical_path":logical});
    proto["decoded"] = Value::Object(decoded);
    Ok((proto, evidence))
}

fn register_instruction(name: &str, args: &Args) -> Result<String> {
    let (a, b, c) = (args.a, args.b, args.c);
    Ok(match name {
        "GETTABLE" => format!("GETTABLE R{a} R{b} R{c}"),
        "MOVE" => format!("MOVE R{a} R{b}"),
        "CALL" => format!("CALL R{a} {} {}", b - 1, c - 1),
        "RETURN" => format!("RETURN R{a} {}", b - 1),
        _ => return Err(err(format!("unexpected generic helper instruction {name}"))),
    })
}

pub(crate) fn excerpts(
    image: &Value,
    layout: &Value,
    options: &Options,
) -> Result<(String, Value)> {
    let mapping = json!({"simple":{"2":"MOVE","4":"NOT","17":"GETIMPORT","21":"LOADK","40":"GETUPVAL","43":"NOP","47":"NOP","53":"GETTABLE","56":"GETTABLEKS","59":"LOADN","76":"SETTABLEKS"},
        "hot":{"37":"CALL"},"ctrl":{"27":"JUMPIFNOT","52":"RETURN"},"ded":{"1:208":[["TAILCALL",0]],"3:193":[["SELF",0],["CALL",1]]}});
    let decoder = Decoder::new(image, &mapping, layout);
    let mut protos = BTreeMap::new();
    let mut index = image["partial"].clone();
    let mut registers = BTreeMap::new();
    let mut callbacks = BTreeMap::new();
    let mut properties = Vec::new();
    for &(pid, _, _, captures) in HELPERS {
        let (decoded, path) = helper_path(image, &decoder, pid, captures.len())?;
        let proto = Proto::parse(&decoded)?;
        let mut listing = Vec::new();
        for (_, record) in &proto.decoded {
            for (name, args) in record.ins.iter().chain(&record.ctrl) {
                if captures.is_empty() && pid != 126 && name != "NOP" {
                    listing.push(register_instruction(name, args)?);
                } else if pid == 126 && name == "SETTABLEKS" {
                    properties.push(proto.kbytes(args.aux)?);
                }
            }
        }
        if !captures.is_empty() {
            callbacks.insert(pid, decoded);
        } else if pid != 126 {
            registers.insert(pid, listing);
        }
        protos.insert(i64::from(pid), proto);
        index["paths"][pid.to_string()] = path;
    }
    let mut printer = Printer::new(
        Generator::new(protos),
        BTreeSet::new(),
        options.names.clone().unwrap_or_default(),
        false,
    );
    let mut source = String::from(
        "-- PARTIAL: helper excerpts only; the program entry point is not included.\n\
         -- The bind functions supply unknown outer bindings in VM slot order and return the recovered callback.\n",
    );
    for &(pid, name, hints, captures) in HELPERS {
        let scope = Scope::new(None, false);
        let mut outer = Vec::new();
        let mut names = Vec::new();
        for &hint in captures {
            let web = printer.gen.ctx.web("capture", None, i64::from(pid));
            printer.gen.ctx.webs[web].hint = Some(Hint::Name(hint.into()));
            names.push(printer.name_of(web, &scope));
            outer.push(web);
        }
        let f = printer.gen.run(i64::from(pid), outer)?;
        if f.params.len() != hints.len() {
            return Err(err("helper parameter count mismatch"));
        }
        source.push_str(&format!("\n-- Prototype {pid}\n"));
        if captures.is_empty() {
            source.push_str(&printer.render_fn(
                &f,
                &scope,
                "",
                Some(hints.to_vec()),
                &format!("local function {name}"),
            )?);
        } else {
            let body = printer.render_fn(&f, &scope, "\t", Some(hints.to_vec()), "function")?;
            source.push_str(&format!(
                "local function {name}({})\n\treturn {body}\nend",
                names.join(", ")
            ));
        }
        source.push('\n');
    }
    index["scope"] = json!("The Lua covers the listed helpers under ordinary Luau/Roblox libraries; callback wrappers supply captured values. The record_links summaries and entry_record_links are stored successors, not observed execution. Helper record_ids and logical_path list distinct records in next-before-alternate order. IDs and logical indices are zero-based; pages start at one. Whole-program equivalence is unverified.");
    if options.verify {
        let checked = compile_check(&source)?;
        let listing = checked["bytecode"].as_str().ok_or_else(|| {
            err(format!(
                "could not check helper excerpts: {}",
                checked["message"]
            ))
        })?;
        let functions = fidelity::parse_luau(listing)?;
        if functions.len() != HELPERS.len() + callbacks.len() + 1 {
            return Err(err("compiled helper count mismatch"));
        }
        let mut id = 0;
        for &(pid, _, _, captures) in HELPERS {
            let instructions = functions
                .get(&id)
                .ok_or_else(|| err("compiled helper missing"))?;
            let path = &mut index["paths"][pid.to_string()];
            if let Some(proto) = callbacks.get(&pid) {
                if !fidelity::helper_flow_matches(proto, instructions)? {
                    return Err(err(format!(
                        "compiled control flow differs for helper {pid}"
                    )));
                }
                path["compiler_control_flow"] = json!("matched");
            } else if let Some(expected) = registers.get(&pid) {
                if instructions != expected {
                    return Err(err(format!("register listing differs for helper {pid}")));
                }
                path["matched_compiler_instructions"] = json!(expected.len());
            } else {
                let writes: Vec<_> = instructions
                    .iter()
                    .filter(|line| line.starts_with("SETTABLEKS "))
                    .map(|line| fidelity::unq(fidelity::ann(line).as_deref()))
                    .collect();
                if writes != properties {
                    return Err(err("compiled property writes differ from the helper path"));
                }
                path["ordered_property_writes"] = json!(writes);
            }
            id += if captures.is_empty() { 1 } else { 2 };
        }
    }
    Ok((source, index))
}
