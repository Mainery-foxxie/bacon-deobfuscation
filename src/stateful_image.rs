//! Decoder for the pinned stateful/compact LuoBu image. Application handlers are not invoked.
use crate::{
    astutil, decode,
    error::{Error, Result},
    model::Options,
    sandbox,
};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::{collections::BTreeMap, time::Duration};

pub const SOURCE_HASH: &str = "a76ace13e1d74925c243dfa6b68bf5bba36fd04e6cf44bf7cb272d1ef07e2c16";
const NONE: i64 = 4294967295;
fn err(message: impl Into<String>) -> Error {
    Error::new("image", message)
}
pub fn matches_source(source: &[u8]) -> bool {
    format!("{:x}", Sha256::digest(source)) == SOURCE_HASH
}

pub fn dump_script(source: &[u8]) -> Result<Vec<u8>> {
    if !matches_source(source) {
        return Err(err("source does not match the stateful image profile"));
    }
    let mut script = include_str!("lua/stateful_dump.lua.tpl").to_owned();
    // Byte spans are bound to SOURCE_HASH; only byte readers, literals and handler definitions are copied.
    for (marker, start, end) in [
        ("%TRANSPORT%", 70043, 119200),
        ("%PAGE_READER%", 125289, 127432),
        ("%HEADER%", 54, 2237),
        ("%BUFFER_CHECK%", 3827, 4021),
        ("%METADATA%", 7172, 55004),
    ] {
        script = script.replace(marker, &astutil::latin1(&source[start..end]));
    }
    astutil::unlatin1(&script)
}

fn number(s: &str) -> Result<i64> {
    s.parse().map_err(|_| err("invalid stateful dump integer"))
}
fn fields(s: &str) -> Result<[i64; 10]> {
    s.split(',')
        .map(number)
        .collect::<Result<Vec<_>>>()?
        .try_into()
        .map_err(|_| err("short stateful record"))
}
fn args(f: &[i64; 10]) -> Value {
    json!({"A":f[2],"B":f[3],"C":f[4],"rf":f[5],"Hf":f[6],"aux":f[7]})
}
fn ins(name: &str, a: Value) -> Value {
    json!([name, a])
}
fn node(kind: &str, ins: Vec<Value>, ctrl: Value, nxt: i64, alt: i64) -> Value {
    json!({"kind":kind,"ins":ins,"ctrl":ctrl,"nxt":nxt,"alt":alt})
}

// Operand transformations follow the 11-argument simple handlers in the pinned source.
fn simple(op: i64, f: &[i64; 10]) -> Result<Value> {
    let mut a = args(f);
    let (aa, b, c) = (f[2], f[3], f[4]);
    let name = match op {
        12 => "SETUPVAL",
        26 => "SUBK",
        8 => "DUPTABLE",
        6 => "GETTABLE",
        72 => "SUB",
        186 => {
            a["A"] = json!(c ^ 36);
            "LOADK"
        }
        216 => {
            a["A"] = json!(b ^ 195);
            a["B"] = json!(c ^ 124);
            a["C"] = json!(aa ^ 58);
            "SUB"
        }
        144 => *[
            "MODK", "MULK", "ADDK", "DIVRK", "POWK", "SUBRK", "DIVK", "SUBK", "IDIVK",
        ]
        .get(f[6] as usize)
        .ok_or_else(|| err("unknown arithmetic selector"))?,
        88 => {
            a["A"] = json!(c ^ 129);
            a["B"] = json!(aa ^ 35);
            "SETTABLEKS"
        }
        46 => "MUL",
        44 => "SETTABLEN",
        254 => {
            a["A"] = json!(b ^ 189);
            a["B"] = json!(aa ^ 58);
            "GETTABLEKS"
        }
        28 => "MOVE",
        152 => {
            a["A"] = json!(b ^ 193);
            "LOADN"
        }
        14 => "LOADN",
        50 => "GETIMPORT",
        130 => {
            a["A"] = json!(c ^ 190);
            a["B"] = json!(aa ^ 79);
            a["C"] = json!(b ^ 199);
            "SETTABLE"
        }
        45 => "GETUPVAL",
        203 => {
            a["A"] = json!(b ^ 67);
            a["B"] = json!(c ^ 213);
            a["C"] = json!(aa ^ 94);
            "GETTABLE"
        }
        37 => "LOADK",
        71 => "SETTABLEKS",
        51 => "LOADNIL",
        69 => "ADD",
        221 => {
            a["A"] = json!(c ^ 211);
            a["B"] = json!(aa ^ 23);
            "MOVE"
        }
        35 => "ADDK",
        121 => {
            a["A"] = json!(b ^ 182);
            a["B"] = json!(c ^ 47);
            a["C"] = json!(aa ^ 105);
            "ADD"
        }
        39 => "GETTABLEKS",
        17 => "NEWTABLE",
        27 => "MOD",
        _ => return Err(err(format!("unknown simple operation {op}"))),
    };
    Ok(ins(name, a))
}

fn regular(f: &[i64; 10], nxt: i64, alt: i64) -> Result<Value> {
    let op = f[0];
    let a = args(f);
    let name = match op {
        23 | 32 | 64 | 67 | 61 | 96 => return Ok(node("NOP", vec![], Value::Null, nxt, alt)),
        41 => "CALL",
        20 => "FORGLOOP",
        81 => "FORNLOOP",
        52 => "RETURN",
        19 => "DUPCLOSURE",
        47 => "NEWCLOSURE",
        7 => "FORGPREP",
        5 => "FORNPREP",
        76 => "CLOSEUPVALS",
        59 => "LOADB",
        0 => "JUMPIF",
        9 => "JUMPIFNOT",
        18 | 38 => "JUMPXEQK",
        29 | 55 => "JUMP",
        48 => "JUMPIFNOTLE",
        49 => "JUMPXEQKB",
        65 => "JUMPIFNOTLT",
        73 => "JUMPIFNOTEQ",
        82 => "CAPTURE",
        _ => return Ok(node("SIMPLE", vec![simple(op, f)?], Value::Null, nxt, alt)),
    };
    let control = (crate::decomp::is_term(name) && name != "FORGPREP") || name == "JUMP";
    let mut d = node(
        name,
        if control {
            vec![]
        } else {
            vec![ins(name, a.clone())]
        },
        if control {
            ins(name, a.clone())
        } else {
            Value::Null
        },
        nxt,
        alt,
    );
    if name == "FORGPREP" || name == "LOADB" && f[4] != 0 {
        d["ctrl"] = ins("JUMP", a);
    }
    Ok(d)
}

fn dedicated(sem: i64, parts: &[[i64; 10]], nxt: i64, alt: i64) -> Result<Option<Value>> {
    let specs: &[&str] = match sem {
        119 => &["SELF", "CALL"],
        106 => &["GETUPVAL", "LOADK", "CALL"],
        126 => &["GETUPVAL", "SUBK", "JUMPIFNOTEQ"],
        211 => &["GETTABLEKS", "GETIMPORT", "JUMPIFNOTEQ"],
        39 => &["GETUPVAL", "ADDK", "JUMPIFNOTEQ"],
        129 => &[
            "GETTABLEKS",
            "GETTABLEKS",
            "GETTABLEKS",
            "GETTABLEKS",
            "GETTABLEKS",
            "GETTABLEKS",
            "GETTABLEKS",
            "JUMPXEQK",
        ],
        55 => &["GETIMPORT", "LOADN", "LOADN", "LOADN", "LOADN"],
        _ => return Ok(None),
    };
    if parts.len() != specs.len() {
        return Err(err("dedicated part count mismatch"));
    }
    let mut instructions = vec![];
    let mut ctrl = Value::Null;
    for (i, (name, p)) in specs.iter().zip(parts).enumerate() {
        let mut a = args(p);
        if sem == 106 && i == 2 {
            a["B"] = json!(2);
            a["C"] = json!(2);
        }
        if crate::decomp::is_term(name) {
            ctrl = ins(name, a);
        } else {
            instructions.push(ins(name, a));
        }
    }
    Ok(Some(node("FUSED", instructions, ctrl, nxt, alt)))
}

fn compact(op: i64, aa: i64, b: i64, c: i64, aux: i64, pc: i64) -> Result<Value> {
    let mut a = json!({"A":aa,"B":b,"C":c,"rf":aux,"Hf":0,"aux":aux});
    let mut alt = aux;
    let nxt = pc + 1;
    let name = match op {
        238 => "GETTABLEKS",
        174 => "MOVE",
        178 => "CALL",
        251 => "JUMP",
        119 => "SETUPVAL",
        247 => "LOADNIL",
        136 | 32 => "LOADK",
        228 => "SETTABLE",
        153 => "NEWTABLE",
        28 => "LOADB",
        110 => "CONCAT",
        109 => "GETUPVAL",
        50 => "SETTABLEN",
        244 => "SELF",
        83 => "GETTABLEN",
        152 => "GETTABLE",
        229 => "SETTABLEKS",
        143 => "GETIMPORT",
        74 => "RETURN",
        64 => {
            a["rf"] = json!(aux as u32 as i32);
            "LOADN"
        }
        127 => {
            if b == 1 {
                "JUMPIFNOT"
            } else if b == 0 {
                "JUMPIF"
            } else {
                return Err(err("invalid truth branch selector"));
            }
        }
        58 => {
            a["aux"] = json!(b);
            match c {
                0 => "JUMPIFLT",
                1 => "JUMPIFEQ",
                2 => "JUMPIFNOTLE",
                3 => "JUMPIFLE",
                4 => "JUMPIFNOTLT",
                5 => "JUMPIFNOTEQ",
                _ => return Err(err("unknown comparison selector")),
            }
        }
        151 => *[
            "SUBRK", "ADDK", "DIVRK", "POWK", "MODK", "SUBK", "MULK", "IDIVK", "DIVK",
        ]
        .get(aux as usize)
        .ok_or_else(|| err("unknown compact arithmetic selector"))?,
        200 => *["DIV", "ADD", "MUL", "IDIV", "MOD", "POW", "SUB"]
            .get(aux as usize)
            .ok_or_else(|| err("unknown compact arithmetic selector"))?,
        217 => {
            alt = aux >> 16;
            a["aux"] = json!(
                (if b == 2 {
                    aux & 65535
                } else if b == 1 {
                    c & 1
                } else {
                    0
                }) | ((c & 2) << 30)
            );
            match b {
                0 => "JUMPXEQKNIL",
                1 => "JUMPXEQKB",
                2 => "JUMPXEQK",
                _ => return Err(err("invalid constant comparison")),
            }
        }
        _ => return Err(err(format!("unknown compact operation {op}"))),
    };
    let control = crate::decomp::is_term(name) || name == "JUMP";
    let mut d = node(
        name,
        if control {
            vec![]
        } else {
            vec![ins(name, a.clone())]
        },
        if control {
            ins(name, a.clone())
        } else {
            Value::Null
        },
        nxt,
        alt,
    );
    if name == "LOADB" && c != 0 {
        d["ctrl"] = ins("JUMP", a);
    }
    Ok(d)
}

pub fn parse_dump(dump: &str) -> Result<(Value, Value)> {
    let mut program = json!({"main":24,"protos":{}});
    let mut raw = BTreeMap::<i64, Vec<Vec<String>>>::new();
    let mut pat1 = BTreeMap::<i64, Vec<u8>>::new();
    let mut pat2 = BTreeMap::<i64, Vec<u8>>::new();
    let mut stats = json!({"regular_records":0,"reachable_regular_records":0,"compact_instructions":0,"unreachable":[]});
    let mut ended = false;
    let mut header = false;
    for line in dump.lines().filter(|l| !l.is_empty()) {
        let r: Vec<_> = line.trim_end_matches('\r').split('\t').collect();
        let columns = match r[0] {
            "IMAGE" | "COVERAGE" => 4,
            "PROTO" | "RECORD" => 11,
            "CONST" | "UNREACHABLE" => 5,
            "KIDS" | "PAT1" | "PAT2" => 3,
            "MICRO" => 8,
            "END" => 1,
            _ => return Err(err("unexpected decoder output")),
        };
        if ended || r.len() != columns || (!header && r[0] != "IMAGE") {
            return Err(err("invalid or incomplete decoder output"));
        }
        let num = |i: usize| {
            r.get(i)
                .ok_or_else(|| err("short dump row"))
                .and_then(|s| number(s))
        };
        if matches!(
            r[0],
            "PROTO" | "CONST" | "KIDS" | "MICRO" | "RECORD" | "COVERAGE" | "UNREACHABLE"
        ) {
            let pid = num(1)?;
            if !(0..25).contains(&pid)
                || (r[0] != "PROTO" && !program["protos"][pid.to_string()].is_object())
            {
                return Err(err("invalid prototype reference"));
            }
        }
        match r[0] {
            "IMAGE" => {
                if header || num(1)? != 24 || num(2)? != 13988400 || num(3)? != 0 {
                    return Err(err("unexpected image header"));
                }
                header = true;
            }
            "PROTO" => {
                let id = num(1)?.to_string();
                if !program["protos"][&id].is_null() {
                    return Err(err("duplicate prototype"));
                }
                if !matches!(r[5], "true" | "false")
                    || !(0..=255).contains(&num(2)?)
                    || !(0..=255).contains(&num(3)?)
                    || !(0..=255).contains(&num(4)?)
                    || !(0..=31).contains(&num(8)?)
                    || !(0..=10000).contains(&num(9)?)
                {
                    return Err(err("invalid prototype metadata"));
                }
                program["protos"][id] = json!({"idx":num(1)?,"np":num(2)?,"nup":num(3)?,"ms":num(4)?,"va":r.get(5)==Some(&"true"),"entry":num(6)?,"rs":num(8)?,"nrec":num(9)?,"consts":{},"kids":[],"decoded":{}});
            }
            "CONST" => {
                if r.len() != 5 {
                    return Err(err("invalid constant row"));
                }
                let v = match r[3] {
                    "s" => json!(["s", crate::dump::hex(r[4])?]),
                    "n" => json!([
                        "n",
                        crate::model::encode_number(
                            r[4].parse::<f64>()
                                .map_err(|_| err("invalid constant number"))?
                        )
                    ]),
                    "t" => {
                        let rows = r[4]
                            .split(',')
                            .filter(|s| !s.is_empty())
                            .map(|s| {
                                let (k, v) = s
                                    .split_once(':')
                                    .ok_or_else(|| err("invalid table constant"))?;
                                Ok(json!([number(k)?, number(v)?]))
                            })
                            .collect::<Result<Vec<_>>>()?;
                        json!(["t", rows])
                    }
                    _ => return Err(err("unknown constant kind")),
                };
                program["protos"][r[1]]["consts"][r[2]] = v;
            }
            "KIDS" => {
                if r.len() != 3 {
                    return Err(err("invalid child row"));
                }
                program["protos"][r[1]]["kids"] = json!(r[2]
                    .split(',')
                    .filter(|s| !s.is_empty())
                    .map(number)
                    .collect::<Result<Vec<_>>>()?);
            }
            "RECORD" | "MICRO" => raw
                .entry(num(1)?)
                .or_default()
                .push(r.iter().map(|s| s.to_string()).collect()),
            "PAT1" | "PAT2" => {
                if r.len() != 3 {
                    return Err(err("invalid pattern row"));
                }
                let map = if r[0] == "PAT1" { &mut pat1 } else { &mut pat2 };
                map.insert(num(1)?, crate::dump::hex(r[2])?);
            }
            "COVERAGE" => {
                stats["reachable_regular_records"] =
                    json!(stats["reachable_regular_records"].as_i64().unwrap() + num(2)?);
                stats["regular_records"] =
                    json!(stats["regular_records"].as_i64().unwrap() + num(3)?);
            }
            "UNREACHABLE" => stats["unreachable"]
                .as_array_mut()
                .unwrap()
                .push(json!({"prototype":num(1)?,"record":num(2)?,"state":num(3)?,"op":num(4)?})),
            "END" => ended = true,
            _ => return Err(err("unexpected decoder output")),
        }
    }
    if !header
        || !ended
        || program["protos"].as_object().map_or(0, |m| m.len()) != 25
        || raw.len() != 25
    {
        return Err(err("incomplete stateful dump"));
    }
    for p in program["protos"].as_object().unwrap().values() {
        for kid in p["kids"].as_array().unwrap() {
            if !kid.as_i64().is_some_and(|id| (0..25).contains(&id)) {
                return Err(err("missing child prototype"));
            }
        }
    }
    for (pid, rows) in raw {
        let p = &mut program["protos"][pid.to_string()];
        let shift = p["rs"].as_i64().unwrap();
        let mut decoded = BTreeMap::<i64, Value>::new();
        for r in rows {
            let rid = number(&r[2])?;
            let mut d = if r[0] == "MICRO" {
                if r.len() != 8 {
                    return Err(err("invalid compact row"));
                }
                p["entry"] = json!(0);
                stats["compact_instructions"] =
                    json!(stats["compact_instructions"].as_i64().unwrap() + 1);
                compact(
                    number(&r[3])?,
                    number(&r[4])?,
                    number(&r[5])?,
                    number(&r[6])?,
                    number(&r[7])?,
                    rid,
                )?
            } else {
                if r.len() != 11 {
                    return Err(err("invalid record row"));
                }
                let sem = number(&r[4])?;
                let f = fields(&r[5])?;
                let parts = r[6]
                    .split(';')
                    .filter(|s| !s.is_empty())
                    .map(fields)
                    .collect::<Result<Vec<_>>>()?;
                let (nxt, alt) = (number(&r[9])?, number(&r[10])?);
                if !parts.is_empty() {
                    if let Some(d) = dedicated(sem, &parts, nxt, alt)? {
                        d
                    } else if let Some(pattern) =
                        pat1.get(&sem).or_else(|| pat2.get(&(sem + pid * 256)))
                    {
                        if pattern.len() != parts.len() {
                            return Err(err("pattern arity mismatch"));
                        }
                        let instructions = pattern
                            .iter()
                            .zip(&parts)
                            .map(|(op, f)| simple(i64::from(op ^ 20), f))
                            .collect::<Result<Vec<_>>>()?;
                        node("PAT", instructions, Value::Null, nxt, alt)
                    } else {
                        let mut d = regular(&f, nxt, alt)?;
                        if !matches!(f[0], 19 | 47) {
                            return Err(err(format!("unresolved fused semantic {sem}")));
                        }
                        // Capture records share the closure's successor; give each an explicit virtual id.
                        let mut next = nxt;
                        for (i, part) in parts.iter().enumerate().skip(1).rev() {
                            let id = ((i as i64) << 40) | rid;
                            let cap = decode::unshift_args("CAPTURE", &args(part), shift)?;
                            decoded.insert(
                                id,
                                node(
                                    "CAPTURE",
                                    vec![ins("CAPTURE", cap)],
                                    Value::Null,
                                    next,
                                    NONE,
                                ),
                            );
                            next = id;
                        }
                        d["nxt"] = json!(next);
                        d
                    }
                } else {
                    regular(&f, nxt, alt)?
                }
            };
            for i in d["ins"].as_array_mut().unwrap() {
                i[1] = decode::unshift_args(i[0].as_str().unwrap(), &i[1], shift)?;
            }
            if !d["ctrl"].is_null() {
                d["ctrl"][1] =
                    decode::unshift_args(d["ctrl"][0].as_str().unwrap(), &d["ctrl"][1], shift)?;
            }
            if decoded.insert(rid, d).is_some() {
                return Err(err("duplicate decoded record"));
            }
        }
        p["decoded"] = json!(decoded);
    }
    Ok((program, stats))
}

pub fn decode(source: &[u8], options: &Options) -> Result<(Value, Value)> {
    let bytes = sandbox::run_luau(
        &dump_script(source)?,
        Duration::from_secs(options.sandbox_timeout),
        options.sandbox_mem_mb,
        16,
    )?;
    parse_dump(&astutil::latin1(&bytes))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn malformed_dump_never_becomes_a_program() {
        let mut valid = String::from("IMAGE\t24\t13988400\t0\n");
        for pid in 0..25 {
            valid.push_str(&format!("PROTO\t{pid}\t0\t0\t1\tfalse\t0\t0\t0\t0\t0\nKIDS\t{pid}\t\nMICRO\t{pid}\t0\t74\t0\t1\t0\t0\n"));
        }
        valid.push_str("END\n");
        let (program, _) = parse_dump(&valid).unwrap();
        assert_eq!(program["protos"]["24"]["decoded"]["0"]["ctrl"][0], "RETURN");
        for damaged in [
            valid.replacen("IMAGE\t24\t13988400\t0\n", "", 1),
            valid.replace("MICRO\t0\t0\t74\t0\t1\t0\t0", "MICRO\t0"),
            valid.replace("MICRO\t0\t0\t74", "MICRO\t25\t0\t74"),
            valid.replace("KIDS\t0\t", "KIDS\t0\t99"),
            valid.replace("MICRO\t0\t0\t74", "MICRO\t0\t0\t999"),
            valid.replace("END\n", ""),
            format!("{valid}MICRO\t0\t1\t74\t0\t1\t0\t0\n"),
        ] {
            assert!(parse_dump(&damaged).is_err());
        }
    }

    #[test]
    fn generic_for_preparation_preserves_iterator_calls_and_body() {
        let operand = |a, b, c, rf, aux| json!({"A":a,"B":b,"C":c,"rf":rf,"Hf":0,"aux":aux});
        let prep = regular(&[7, 1, 0, 0, 0, 0, 0, 0, 2, 3], 2, 3).unwrap();
        let p = json!({"main":0,"protos":{"0":{"np":0,"nup":0,"va":false,"kids":[],"entry":0,
            "consts":{"0":["s",b"iterator"],"1":["n",1]},"decoded":{
            "0":node("SIMPLE",vec![ins("GETIMPORT",operand(0,0,0,0,1<<30)),ins("LOADNIL",operand(1,0,0,0,0)),ins("LOADNIL",operand(2,0,0,0,0)),ins("LOADN",operand(5,0,0,0,0))],Value::Null,1,NONE),
            "1":prep,
            "2":node("SIMPLE",vec![ins("ADDK",operand(5,5,1,0,0))],Value::Null,3,NONE),
            "3":node("FORGLOOP",vec![],ins("FORGLOOP",operand(0,0,0,0,2)),4,2),
            "4":node("RETURN",vec![],ins("RETURN",operand(5,2,0,0,0)),NONE,NONE)
        }}}});
        let rendered = crate::render::render(&p, None, false).unwrap();
        let source = format!("local calls=0\nlocal function iterator(_,key) calls+=1;key=(key or 0)+1;if key<=3 then return key,key*10 end end\nlocal result=(function()\n{}\nend)()\nassert(result==3 and calls==4, tostring(result)..'/'..calls)\nprint('ok')",rendered["text"].as_str().unwrap());
        let result = sandbox::run_luau(source.as_bytes(), Duration::from_secs(10), 256, 1).unwrap();
        assert_eq!(String::from_utf8_lossy(&result).trim(), "ok");
    }

    #[test]
    fn closure_without_capture_records_uses_constant_closure() {
        let d = regular(&[19, 1, 0, 0, 0, 0, 0, 0, 1, 4294967295], 1, NONE).unwrap();
        assert_eq!(d["ins"][0][0], "DUPCLOSURE");
    }
}
