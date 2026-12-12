//! Insert dump hooks at AST byte spans without rewriting source or identifiers.
use crate::{
    astutil::{lkey, unlatin1, unparen, walk, Src},
    error::{Error, Result},
    loader::{array, const_num, loc_of, ty},
};
use serde_json::Value;
pub const ROLE_ALIASES: [&str; 12] = [
    "MK",
    "D1",
    "D2",
    "D3",
    "D4",
    "D5",
    "D6",
    "P1",
    "P2",
    "XORKEY",
    "SIMPLESET",
    "MIX",
];
pub const TEMPLATE: &str = include_str!("lua/dumper.lua.tpl");
fn err(s: impl Into<String>) -> Error {
    Error::new("unsupported", s)
}
pub fn tail_replacement(loader: &Value) -> Result<(Value, String)> {
    let source = Src::new(
        loader["text"]
            .as_str()
            .ok_or_else(|| err("loader text missing"))?,
    )?;
    let last = array(&loader["root"]["body"])
        .last()
        .ok_or_else(|| err("loader tail not recognised"))?;
    if ty(last) != "AstStatReturn" || array(&last["list"]).len() != 1 {
        return Err(err("loader tail not recognised"));
    }
    let call = unparen(&last["list"][0]);
    if ty(call) != "AstExprCall" {
        return Err(err("loader tail not recognised"));
    }
    let outer = unparen(&call["func"]);
    if ty(outer) == "AstExprCall" && loc_of(&outer["func"]).is_some() {
        return Ok((last.clone(), format!("__DUMPER({})", source.slice(outer)?)));
    }
    if ty(outer) == "AstExprIndexExpr"
        && loc_of(&outer["expr"]).is_some()
        && const_num(&outer["index"]).is_some()
    {
        let local = loc_of(&outer["expr"]).unwrap();
        let decl = &loader["local_decl"][lkey(local)];
        if ty(&decl[0]) == "AstStatLocal" {
            return Ok((last.clone(), "__DUMPER()".into()));
        }
        return Err(err("loader runner not recognised"));
    }
    if ty(outer) == "AstExprIndexName"
        && loc_of(&outer["expr"]).is_some()
        && call["self"] != true
        && array(&call["args"]).len() == 1
        && ty(unparen(&call["args"][0])) == "AstExprVarargs"
    {
        let local = loc_of(&outer["expr"]).unwrap();
        let decl = array(&loader["root"]["body"])
            .iter()
            .rev()
            .nth(1)
            .unwrap_or(&Value::Null);
        let value = unparen(&decl["values"][0]);
        let items = array(&value["items"]);
        if ty(decl) == "AstStatLocal"
            && array(&decl["vars"]).len() == 1
            && lkey(&decl["vars"][0]) == lkey(local)
            && array(&decl["values"]).len() == 1
            && ty(value) == "AstExprTable"
            && items.len() == 1
        {
            let item = &items[0];
            let runner = unparen(&item["value"]);
            if item["kind"] == "record"
                && ty(&item["key"]) == "AstExprConstantString"
                && item["key"]["value"] == outer["index"]
                && ty(runner) == "AstExprCall"
                && runner["self"] != true
                && loc_of(&runner["func"]).is_some()
            {
                // The adjacent constructor already called the module exactly once.
                return Ok((last.clone(), "__DUMPER()".into()));
            }
        }
    }
    let local = loc_of(&call["func"]).ok_or_else(|| err("loader tail not recognised"))?;
    let key = lkey(local);
    let f = &loader["funcs"][key];
    let decl = &loader["local_decl"][key];
    if !f.is_null() {
        let st = array(&f["body"]["body"]);
        if st.len() == 1 && ty(&st[0]) == "AstStatReturn" && !array(&st[0]["list"]).is_empty() {
            let inner = unparen(&st[0]["list"][0]);
            if ty(inner) == "AstExprCall" && ty(unparen(&inner["func"])) == "AstExprCall" {
                return Ok((
                    last.clone(),
                    format!("__DUMPER({})", source.slice(unparen(&inner["func"]))?),
                ));
            }
        }
    } else if ty(&decl[0]) == "AstStatLocal" {
        return Ok((last.clone(), "__DUMPER()".into()));
    }
    Err(err("loader runner not recognised"))
}
pub fn build_dump_script(loader: &Value) -> Result<Vec<u8>> {
    if loader["cached_frame"] == true {
        return cached_dump_script(loader);
    }
    if loader["static_only"] == true {
        return Err(err("factory-cached readers require a static image profile"));
    }
    let text = loader["text"]
        .as_str()
        .ok_or_else(|| err("loader text missing"))?;
    let source = Src::new(text)?;
    let mut edits = vec![];
    let local = &loader["role_local"]["PROF"];
    let prof = array(&loader["frame_body"])
        .iter()
        .rfind(|s| {
            ty(s) == "AstStatLocal" && array(&s["vars"]).iter().any(|v| lkey(v) == lkey(local))
        })
        .ok_or_else(|| err("profile statement not found"))?;
    let readers = if loader["layout"] == "numeric" {
        let reader = loader["role_local"]["READER"]["name"]
            .as_str()
            .ok_or_else(|| err("record reader name missing"))?;
        let kget = loader["role_local"]["KGET"]["name"]
            .as_str()
            .ok_or_else(|| err("constant reader name missing"))?;
        format!(" {reader},{kget}")
    } else {
        String::new()
    };
    edits.push((
        source.span(prof)?.0,
        format!("if __DUMP~=nil and (...)==__DUMP then return{readers} end "),
    ));
    for role in ROLE_ALIASES {
        let local = &loader["role_local"][role];
        let decl = &loader["local_decl"][lkey(local)];
        if decl.is_null() {
            return Err(err(format!("declaration of {role} not found")));
        }
        let name = local["name"]
            .as_str()
            .ok_or_else(|| err("local name missing"))?;
        edits.push((source.span(&decl[0])?.1, format!(" __RL.{role}={name};")));
    }
    for (role, alias) in [("PROTOMAP", "PROTO_MAP"), ("PROTOINIT", "PROTO_INIT")] {
        let local = &loader["role_local"][role];
        if local.is_null() {
            continue;
        }
        let decl = &loader["local_decl"][lkey(local)];
        let name = local["name"]
            .as_str()
            .ok_or_else(|| err(format!("{role} name missing")))?;
        edits.push((source.span(&decl[0])?.1, format!(" __RL.{alias}={name};")));
    }
    let protos = loader["role_local"]["PROTOS"]["name"]
        .as_str()
        .ok_or_else(|| err("PROTOS name missing"))?;
    let main = loader["role_local"]["MAINIDX"]["name"]
        .as_str()
        .ok_or_else(|| err("MAINIDX name missing"))?;
    edits.push((
        source.span(&loader["main_stmt"])?.1,
        format!(" __RL.PROTOS={protos};__RL.MAINIDX={main};"),
    ));
    let (last, new) = tail_replacement(loader)?;
    let (a, b) = source.span(&last)?;
    let mut out = source.bytes.clone();
    out.splice(a..b, unlatin1(&new)?);
    edits.sort_by_key(|(at, _)| std::cmp::Reverse(*at));
    for (at, text) in edits {
        if at > a {
            return Err(err("edit after tail"));
        }
        out.splice(at..at, unlatin1(&text)?);
    }
    let mut result = dump_header(loader)?;
    result.extend(out);
    Ok(result)
}

fn dump_header(loader: &Value) -> Result<Vec<u8>> {
    let perms = loader["perm"]
        .as_object()
        .ok_or_else(|| err("dispatch permutations missing"))?;
    let mut sorted = vec![];
    for (k, v) in perms {
        sorted.push((
            k.parse::<i64>().map_err(|_| err("bad permutation key"))?,
            array(v)
                .iter()
                .map(|v| {
                    v.as_i64()
                        .map(|n| n.to_string())
                        .ok_or_else(|| err("bad permutation index"))
                })
                .collect::<Result<Vec<_>>>()?
                .join(","),
        ));
    }
    sorted.sort_by_key(|(k, _)| *k);
    let perm = format!(
        "{{{}}}",
        sorted
            .into_iter()
            .map(|(k, v)| format!("[{k}]={{{v}}}"))
            .collect::<Vec<_>>()
            .join(",")
    );
    let sem = loader["sem_index"]
        .as_i64()
        .ok_or_else(|| err("semantic index missing"))?;
    let part_base = match loader.get("part_base") {
        None => 11,
        Some(value) => value
            .as_i64()
            .filter(|base| *base > 10)
            .ok_or_else(|| err("invalid instruction-part base"))?,
    };
    let mut head = TEMPLATE
        .replace("%PERM%", &perm)
        .replace("%SEMIDX%", &sem.to_string())
        .replace("%PARTBASE%", &part_base.to_string());
    head.push('\n');
    if loader["layout"] == "numeric" {
        let mut fields = vec![];
        for key in [
            "num_params",
            "is_vararg",
            "num_upvalues",
            "max_stack",
            "entry",
            "dispatch_format",
            "vm_family",
            "reg_shift",
            "record_data",
            "constant_data",
            "children",
            "aot_handler",
            "record_reader",
            "constant_reader",
        ] {
            if loader["cached_frame"] == true && matches!(key, "aot_handler" | "record_reader") {
                continue;
            }
            if loader["stateful_records"] == true && key == "dispatch_format" {
                continue;
            }
            let n = loader["numeric_fields"][key]
                .as_i64()
                .ok_or_else(|| err(format!("numeric dump fields missing: {key}")))?;
            fields.push(format!("{key}={n}"));
        }
        let mut masks = vec![];
        if let Some(formats) = loader["record_masks"].as_object() {
            for (format, values) in formats {
                let format = format
                    .parse::<u8>()
                    .ok()
                    .filter(|v| *v < 4)
                    .ok_or_else(|| err("invalid record mask format"))?;
                let mut items = vec![];
                for (index, field) in values
                    .as_object()
                    .ok_or_else(|| err("invalid record masks"))?
                {
                    let index = index
                        .parse::<u8>()
                        .ok()
                        .filter(|v| (1..=10).contains(v))
                        .ok_or_else(|| err("invalid record mask index"))?;
                    let field = field
                        .as_i64()
                        .ok_or_else(|| err("invalid record mask field"))?;
                    items.push(format!("[{index}]={field}"));
                }
                masks.push(format!("[{format}]={{{}}}", items.join(",")));
            }
        }
        fields.push(format!("masks={{{}}}", masks.join(",")));
        if loader["stateful_records"] == true {
            let state = loader["numeric_fields"]["entry_state"]
                .as_i64()
                .ok_or_else(|| err("stateful entry state missing"))?;
            let junk = loader["junk_op"]
                .as_i64()
                .ok_or_else(|| err("stateful junk operation missing"))?;
            let deltas = match (
                loader["numeric_fields"].get("next_state_delta"),
                loader["numeric_fields"].get("alt_state_delta"),
            ) {
                (None, None) => (28, 29),
                (Some(next), Some(alt)) => {
                    let index = |value: &Value| value.as_i64().filter(|index| *index > 10);
                    let (next, alt) = index(next)
                        .zip(index(alt))
                        .filter(|(next, alt)| next != alt)
                        .ok_or_else(|| err("invalid stateful edge delta fields"))?;
                    (next, alt)
                }
                _ => return Err(err("incomplete stateful edge delta fields")),
            };
            fields.push(format!(
                "entry_state={state},junk_op={junk},next_state_delta={},alt_state_delta={}",
                deltas.0, deltas.1
            ));
        }
        head.push_str(&format!("__RL.NUMERIC={{{}}}\n", fields.join(",")));
    }
    unlatin1(&head)
}

fn cached_dump_script(loader: &Value) -> Result<Vec<u8>> {
    let source = Src::new(
        loader["text"]
            .as_str()
            .ok_or_else(|| err("loader text missing"))?,
    )?;
    let name = |role: &str| -> Result<&str> {
        loader["role_local"][role]["name"]
            .as_str()
            .ok_or_else(|| err(format!("missing {role}")))
    };
    let mut aliases = String::new();
    let mut edits = Vec::new();
    // Hardware checks contribute key constants; model their successful values only in the reader copy.
    let mut probe_results = std::collections::BTreeSet::new();
    let module = array(&loader["MOD"]["body"]["body"]);
    let init_start = source.span(&loader["reader_init"])?.0;
    for statement in module {
        if source.span(statement)?.0 >= init_start {
            break;
        }
        let nodes = walk(statement);
        if !nodes.iter().any(|(n, _)| {
            ty(n) == "AstExprGlobal"
                && matches!(
                    n["global"].as_str(),
                    Some(
                        "UDim"
                            | "UDim2"
                            | "Vector2"
                            | "Vector3"
                            | "CFrame"
                            | "Color3"
                            | "ColorSequence"
                            | "NumberRange"
                            | "BrickColor"
                            | "Ray"
                            | "TweenInfo"
                    )
                )
        }) {
            continue;
        }
        for (n, _) in nodes {
            let value = unparen(array(&n["values"]).first().unwrap_or(&Value::Null));
            if ty(n) == "AstStatLocal"
                && array(&n["vars"]).len() == 2
                && ty(value) == "AstExprCall"
                && unparen(&value["func"])["global"] == "pcall"
            {
                probe_results.extend(array(&n["vars"]).iter().map(|v| lkey(v).to_owned()));
            }
        }
    }
    let pure = |value: &Value| {
        walk(value).iter().all(|(n, _)| match ty(n) {
            "AstExprConstantNumber" | "AstExprGroup" => true,
            "AstExprBinary" => matches!(n["op"].as_str(), Some("Add" | "Sub" | "Mul" | "Mod")),
            "AstExprCall" => {
                let f = unparen(&n["func"]);
                ty(f) == "AstExprIndexName" && unparen(&f["expr"])["global"] == "bit32"
            }
            "AstExprIndexName" => unparen(&n["expr"])["global"] == "bit32",
            "AstExprGlobal" => n["global"] == "bit32",
            _ => false,
        })
    };
    for (n, _) in walk(&loader["MOD"]) {
        if ty(n) != "AstExprIfElse"
            || source.span(n)?.0 >= init_start
            || !pure(&n["trueExpr"])
            || !pure(&n["falseExpr"])
        {
            continue;
        }
        let locals = walk(&n["condition"])
            .into_iter()
            .filter_map(|(v, _)| loc_of(v).map(|v| lkey(v).to_owned()))
            .collect::<Vec<_>>();
        if !locals.is_empty() && locals.iter().all(|l| probe_results.contains(l)) {
            let (a, b) = source.span(n)?;
            edits.push((a, b, format!("({})", source.slice(&n["trueExpr"])?)));
        }
    }
    for role in ROLE_ALIASES.into_iter().filter(|r| *r != "MK").chain([
        "READERINIT",
        "READERCACHE",
        "PROTOMAP",
        "PROTOINIT",
    ]) {
        let local = &loader["role_local"][role];
        let declaration = &loader["local_decl"][lkey(local)][0];
        let alias = match role {
            "PROTOMAP" => "PROTO_MAP",
            "PROTOINIT" => "PROTO_INIT",
            "READERINIT" => "READER_INIT",
            "READERCACHE" => "READER_CACHE",
            other => other,
        };
        let at = source.span(declaration)?.1;
        edits.push((at, at, format!(" __RL.{alias}={};", name(role)?)));
    }
    let main_start = source.span(&loader["main_stmt"])?.0;
    for statement in module {
        if source.span(statement)?.0 >= main_start {
            break;
        }
        if ty(statement) != "AstStatLocal" {
            continue;
        }
        let mut readers = String::new();
        for local in array(&statement["vars"]) {
            let key = crate::decomp::lua_str(lkey(local).as_bytes());
            let name = local["name"]
                .as_str()
                .ok_or_else(|| err("scalar binding name missing"))?;
            readers.push_str(&format!(
                " __RL.SCALARS[{key}]=function() return {name} end;"
            ));
        }
        let at = source.span(statement)?.1;
        edits.push((at, at, readers));
    }
    aliases.push_str(&format!(
        " __RL.PROTOS={};__RL.MAINIDX={};return nil;",
        name("PROTOS")?,
        name("MAINIDX")?
    ));
    let main_end = source.span(&loader["main_stmt"])?.1;
    let module_end = source.span(&loader["MOD"]["body"])?.1;
    edits.push((main_end, module_end, aliases));
    let (last, new) = tail_replacement(loader)?;
    let (a, b) = source.span(&last)?;
    edits.push((a, b, new));
    let mut out = source.bytes.clone();
    edits.sort_by_key(|(a, _, _)| std::cmp::Reverse(*a));
    let mut boundary = out.len();
    for (a, b, value) in edits {
        if a > b || b > boundary {
            return Err(err("overlapping cached reader edits"));
        }
        out.splice(a..b, unlatin1(&value)?);
        boundary = a;
    }
    let mut result = dump_header(loader)?;
    result.extend(b"\nlocal require=nil;local loadstring=nil;\n");
    result.extend(out);
    Ok(result)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn dump_header_preserves_relocated_record_parts() {
        let loader = json!({
            "layout":"named", "sem_index":37, "part_base":41,
            "perm":{"0":[1,2,3,4,5,6,7,8,9,10]}
        });
        let mut script = dump_header(&loader).unwrap();
        script.extend_from_slice(
            br#"
local record = {25,0,0,0,0,0,0,0,4294967295,4294967295}
record[37] = 17
record[41] = {20,0,2,3,4,5,6,7,4294967295,4294967295}
local proto = {
    numParams=0, isVararg=false, numUpvalues=0, maxStack=8,
    entry=0, dispatchFormat=0, vmFamily=0, instructionCount=1,
    children={}, constantData={}, recordData={[0]=true},
    instructionReader=function() return record end,
}
__RL.PROTOS={[0]=proto}
__RL.MAINIDX=0
__RL.MK=function() return function() end end
__RL.XORKEY=0
__RL.SIMPLESET={}
__RL.P1={}
__RL.P2={}
for i=1,6 do __RL["D"..i]={} end
__DUMPER()
"#,
        );
        let output =
            crate::sandbox::run_luau(&script, std::time::Duration::from_secs(5), 128, 1).unwrap();
        let image = crate::dump::parse_dump(&crate::astutil::latin1(&output)).unwrap();
        let record = &image["protos"]["0"]["recs"]["0"];
        assert_eq!(record["sem"], 17);
        assert_eq!(
            record["parts"],
            json!([[20, 0, 2, 3, 4, 5, 6, 7, 4294967295u64, 4294967295u64]])
        );
        for base in [json!(0), json!(-1), json!(10), json!(11.5), Value::Null] {
            let mut invalid = loader.clone();
            invalid["part_base"] = base;
            assert!(dump_header(&invalid).is_err());
        }
    }

    #[test]
    fn dump_header_waits_for_reader_initialized_layout_and_masks() {
        let loader = json!({
            "layout":"numeric", "sem_index":2,
            "perm":{"0":[1,2,3,4,5,6,7,8,9,10]},
            "record_masks":{"0":{"1":19}},
            "numeric_fields":{
                "num_params":1,"is_vararg":2,"num_upvalues":3,"max_stack":4,
                "entry":5,"dispatch_format":6,"vm_family":7,"reg_shift":8,
                "record_data":9,"constant_data":10,"children":11,
                "aot_handler":12,"record_reader":13,"constant_reader":14
            }
        });
        let mut script = dump_header(&loader).unwrap();
        script.extend_from_slice(
            br#"
local record={bit32.bxor(25,173),0,0,0,0,0,0,0,4294967295,4294967295}
local proto={[1]=0,[2]=false,[3]=0,[4]=1,[5]=0,[7]=0,[8]=0,
    [9]={[0]=true},[10]={},[11]={}}
__RL.PROTOS={[0]=proto}
__RL.MAINIDX=0
__RL.MK=function(p)
    return function()
        p[6]=0
        p[19]=173
        return function() return record end,function() end
    end
end
__RL.XORKEY=0
__RL.SIMPLESET={}
__RL.P1={}
__RL.P2={}
for i=1,6 do __RL["D"..i]={} end
__DUMPER()
"#,
        );
        let output =
            crate::sandbox::run_luau(&script, std::time::Duration::from_secs(5), 128, 1).unwrap();
        let image = crate::dump::parse_dump(&crate::astutil::latin1(&output)).unwrap();
        assert_eq!(image["protos"]["0"]["df"], 0);
        assert_eq!(image["protos"]["0"]["recs"]["0"]["T"][0], 25);
    }

    #[test]
    fn dump_header_uses_derived_state_delta_fields() {
        let loader = json!({
            "layout":"numeric", "cached_frame":true, "stateful_records":true,
            "sem_index":2,"junk_op":255,
            "perm":{"0":[1,2,3,4,5,6,7,8,9,10]},
            "numeric_fields":{
                "num_params":1,"is_vararg":2,"num_upvalues":3,"max_stack":4,
                "entry":5,"vm_family":7,"reg_shift":8,
                "record_data":9,"constant_data":10,"children":11,
                "constant_reader":14,"entry_state":15,
                "next_state_delta":43,"alt_state_delta":44
            }
        });
        let mut script = dump_header(&loader).unwrap();
        script.extend_from_slice(
            br#"
local proto={[1]=0,[2]=false,[3]=0,[4]=4,[5]=0,[7]=0,[8]=0,
    [9]={[0]=true,[1]=true,[2]=true},[10]={},[11]={},[14]=function() end,[15]=5}
__RL.PROTOS={[0]=proto}
__RL.MAINIDX=0
__RL.READER_CACHE={}
__RL.READER_INIT=function(p)
    __RL.READER_CACHE[p]=function(id,state)
        assert(state==(if id==0 then 5 elseif id==1 then 12 else 6), "state delta not followed")
        local record={25,0,bit32.bxor(1,state),state,state,0,0,0,
            if id==0 then 1 else 4294967295,if id==0 then 2 else 4294967295}
        record[43]=if id==0 then 9 else 0
        record[44]=if id==0 then 3 else 0
        return record
    end
end
__RL.XORKEY=0
__RL.SIMPLESET={}
__RL.P1={}
__RL.P2={}
for i=1,6 do __RL["D"..i]={} end
__DUMPER()
"#,
        );
        let output =
            crate::sandbox::run_luau(&script, std::time::Duration::from_secs(5), 128, 1).unwrap();
        let image = crate::dump::parse_dump(&crate::astutil::latin1(&output)).unwrap();
        assert_eq!(image["protos"]["0"]["recs"].as_object().unwrap().len(), 3);
        assert_eq!(image["protos"]["0"]["recs"]["1"]["T"][2], 1);
        assert_eq!(image["protos"]["0"]["recs"]["2"]["T"][2], 1);
        let mut legacy = loader.clone();
        for key in ["next_state_delta", "alt_state_delta"] {
            legacy["numeric_fields"]
                .as_object_mut()
                .unwrap()
                .remove(key);
        }
        let mut legacy_script = dump_header(&legacy).unwrap();
        let synthetic = std::str::from_utf8(&script).unwrap();
        let body = synthetic.split("local proto=").nth(1).unwrap();
        legacy_script.extend_from_slice(
            format!(
                "local proto={}",
                body.replace("record[43]", "record[28]")
                    .replace("record[44]", "record[29]")
            )
            .as_bytes(),
        );
        let output =
            crate::sandbox::run_luau(&legacy_script, std::time::Duration::from_secs(5), 128, 1)
                .unwrap();
        assert_eq!(
            crate::dump::parse_dump(&crate::astutil::latin1(&output)).unwrap(),
            image
        );
        for (next, alt) in [
            (json!(43), json!(43)),
            (json!(43.5), json!(44)),
            (Value::Null, json!(44)),
        ] {
            let mut invalid = loader.clone();
            invalid["numeric_fields"]["next_state_delta"] = next;
            invalid["numeric_fields"]["alt_state_delta"] = alt;
            assert!(dump_header(&invalid).is_err());
        }
        let mut incomplete = loader.clone();
        incomplete["numeric_fields"]
            .as_object_mut()
            .unwrap()
            .remove("alt_state_delta");
        assert!(dump_header(&incomplete).is_err());
    }
}
