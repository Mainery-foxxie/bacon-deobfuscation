use crate::error::{Error, Result};
use crate::model::{Options, Output, Progress};
use crate::{
    astutil, classify, clean, decode, dump, fidelity, loader, messages, moonveil, patch, process,
    render, source_cleanup, static_image, tracer,
};
use regex::Regex;
use serde_json::{json, Map, Value};
use sha2::{Digest, Sha256};
use std::collections::BTreeSet;
use std::io::Write;
use std::process::{Command, Stdio};
use std::sync::OnceLock;
use std::time::{Duration, Instant};

fn banner(text: &str) -> Option<Value> {
    static PATTERN: OnceLock<Regex> = OnceLock::new();
    let pattern = PATTERN.get_or_init(|| {
        Regex::new(r"Bacon Guard v([0-9.]+)\s*\|\s*([^|\n]*?)\s*\|\s*Build\s+([0-9a-fA-F]+)")
            .expect("constant banner pattern")
    });
    let prefix: String = text.chars().take(4000).collect();
    let captures = pattern.captures(&prefix)?;
    Some(json!({"version":captures[1],"protection":captures[2],"build":captures[3]}))
}

fn validate(data: &[u8], max_bytes: usize) -> Result<()> {
    if astutil::is_blank_source(data) {
        return Err(Error::new("empty", "the file is empty"));
    }
    if data.len() > max_bytes {
        return Err(Error::new(
            "too_big",
            format!("the file is larger than {max_bytes} bytes"),
        ));
    }
    if data.iter().take(4096).any(|byte| *byte == 0) {
        return Err(Error::new(
            "binary",
            "the file does not look like a text script",
        ));
    }
    crate::paste_envelope::check_notice(data)
}

fn warning(info: &mut Value, message: impl Into<String>) {
    if let Some(warnings) = info.get_mut("warnings").and_then(Value::as_array_mut) {
        warnings.push(Value::String(message.into()));
    }
}

fn seconds(start: Instant) -> Value {
    json!((start.elapsed().as_secs_f64() * 100.0).round() / 100.0)
}

fn stage(progress: Progress<'_>, name: &str) -> Instant {
    if let Some(note) = progress {
        note(name);
    }
    Instant::now()
}

fn layout_permutations(layout: &Value) -> Result<Vec<String>> {
    let permutations = layout["perm"]
        .as_object()
        .filter(|perms| !perms.is_empty())
        .ok_or_else(|| Error::new("unsupported", "no record layout found"))?;
    let mut remarks = Vec::new();
    for (id, permutation) in permutations {
        let fields = permutation
            .as_array()
            .ok_or_else(|| Error::new("unsupported", format!("record layout {id} is malformed")))?;
        let mut sorted: Vec<_> = fields.iter().filter_map(Value::as_i64).collect();
        sorted.sort_unstable();
        if fields.len() != 10 || sorted != (1..=10).collect::<Vec<_>>() {
            return Err(Error::new(
                "unsupported",
                format!("record layout {id} is not a permutation of 10 fields"),
            ));
        }
        let fused = layout["fused_perm"][id].as_array();
        let simple = layout["simple_perm"][id].as_array();
        let (Some(fused), Some(simple)) = (fused, simple) else {
            return Err(Error::new(
                "unsupported",
                format!("record layout {id} has no fused/simple reader"),
            ));
        };
        for (list, size) in [(fused, 6), (simple, 7)] {
            let values: BTreeSet<_> = list.iter().filter_map(Value::as_i64).collect();
            if list.len() != size
                || values.len() != size
                || values.iter().any(|value| !(1..=10).contains(value))
            {
                return Err(Error::new(
                    "unsupported",
                    format!("record layout {id} has a malformed fused/simple reader"),
                ));
            }
        }
        let expected_fused: Vec<_> = [2, 3, 4, 5, 6, 7]
            .iter()
            .map(|index| fields[*index].clone())
            .collect();
        let expected_simple: Vec<_> = [0, 2, 3, 4, 5, 6, 7]
            .iter()
            .map(|index| fields[*index].clone())
            .collect();
        if fused != &expected_fused || simple != &expected_simple {
            remarks.push(format!("record layout {id} differs from the known pattern"));
        }
    }
    Ok(remarks)
}

fn clean_tool_command(compiler: &std::path::Path) -> Command {
    let mut command = Command::new(compiler);
    command.env_clear().stdin(Stdio::null());
    for key in ["PATH", "SYSTEMROOT", "LANG", "LC_ALL"] {
        if let Some(value) = std::env::var_os(key) {
            command.env(key, value);
        }
    }
    command
}

fn add_compiler_metadata(checked: &mut Value, source: &[u8], binary: Result<process::Capture>) {
    let evidence = (|| {
        let binary = binary?;
        if binary.status != "ok" || binary.code != Some(0) {
            return Err(Error::new(
                "verify",
                format!("binary compiler {} (exit {:?})", binary.status, binary.code),
            ));
        }
        checked["binary_sha256"] = json!(format!("{:x}", Sha256::digest(&binary.out)));
        checked["compiler_metadata"] = fidelity::compiler_metadata(&binary.out)?;
        fidelity::validate_compiler_evidence(source, &binary.out, checked)
    })();
    match evidence {
        Ok(evidence) => checked["compiler_evidence"] = evidence,
        Err(error) => {
            checked["compiler_metadata"] = Value::Null;
            checked["compiler_evidence"] = Value::Null;
            checked["compiler_metadata_error"] = json!(messages::scrub(&error.message));
        }
    }
}

pub fn compile_check(text: &str) -> Result<Value> {
    let mut source = tempfile::Builder::new()
        .prefix("bgdeobf_compile_")
        .suffix(".lua")
        .tempfile()?;
    source.write_all(text.as_bytes())?;
    source.flush()?;
    let compiler = astutil::find_bin("luau-compile")?;
    let options = ["-O1", "-g0", "-t0"];
    let limits = process::Limits {
        timeout: Duration::from_secs(60),
        memory_mb: 1024,
        cpu_seconds: 62,
        max_output_bytes: 128 * 1024 * 1024,
        new_group: true,
    };
    let mut command = clean_tool_command(&compiler);
    command
        .args(options)
        .args(["--text", "--dump-constants"])
        .arg(source.path());
    let captured = process::capture(command, &limits)?;
    if captured.status == "ok" && captured.code == Some(0) {
        let listing = astutil::latin1(&captured.out);
        let mut checked = json!({"ok":true,"message":"","bytecode":listing,
            "compiler":compiler,"compiler_options":options,
            "source_sha256":format!("{:x}",Sha256::digest(text.as_bytes())),
            "listing_sha256":format!("{:x}",Sha256::digest(listing.as_bytes())),
            "binary_sha256":null,"compiler_metadata":null,"compiler_evidence":null,"compiler_metadata_error":null});
        let mut binary = clean_tool_command(&compiler);
        binary.args(options).arg("--binary").arg(source.path());
        add_compiler_metadata(
            &mut checked,
            text.as_bytes(),
            process::capture(binary, &limits),
        );
        return Ok(checked);
    }
    let stderr = astutil::latin1(&captured.err);
    if stderr.contains("Exceeded allowed recursion depth") {
        return Ok(
            json!({"ok":null,"message":"compile check unavailable: compiler recursion-depth limit","bytecode":null}),
        );
    }
    static SOURCE_ERROR: OnceLock<Regex> = OnceLock::new();
    let source_error = SOURCE_ERROR.get_or_init(|| {
        Regex::new(r"\(\d+,\s*\d+\):\s*(?:Syntax|Compile)Error:")
            .expect("constant compiler diagnostic pattern")
    });
    if captured.code == Some(1) && source_error.is_match(&stderr) {
        let scrubbed = messages::scrub(
            &stderr.replace(&source.path().to_string_lossy().to_string(), "<script>"),
        );
        let errors: Vec<_> = scrubbed
            .lines()
            .map(str::trim)
            .filter(|line| !line.is_empty())
            .collect();
        let mut message = errors
            .iter()
            .take(3)
            .map(|line| line.chars().take(200).collect::<String>())
            .collect::<Vec<_>>()
            .join("; ");
        if errors.len() > 3 {
            message.push_str(&format!(" (+{} more)", errors.len() - 3));
        }
        if message.is_empty() {
            message = "unknown error".into();
        }
        return Ok(json!({"ok":false,"message":message,"bytecode":null}));
    }
    Ok(
        json!({"ok":null,"message":format!("compile check unavailable: compiler {} (exit {:?})",captured.status,captured.code),"bytecode":null}),
    )
}

pub fn detect(data: &[u8], max_bytes: usize) -> Result<Value> {
    fn answer(
        kind: &str,
        confidence: f64,
        label: String,
        banner: Option<Value>,
        detail: String,
        supported: bool,
    ) -> Value {
        json!({"kind":kind,"confidence":confidence,"label":label,"banner":banner,"detail":messages::scrub(&detail),"supported":supported})
    }
    if let Err(error) = validate(data, max_bytes) {
        if error.code == "message_only" {
            return Ok(answer(
                "message_only",
                1.0,
                "message-only Lua file".into(),
                None,
                error.message,
                false,
            ));
        }
        let label = match error.code.as_str() {
            "empty" => "empty file",
            "too_big" => "file too large",
            _ => "not a text script",
        };
        return Ok(answer(
            "unknown",
            0.0,
            label.into(),
            None,
            if error.code == "binary" {
                "the file looks like binary / bytecode".into()
            } else {
                error.message
            },
            false,
        ));
    }
    let normalized = astutil::normalize_source(data);
    if crate::stream_loader::matches(&normalized) {
        return Ok(answer(
            "bacon_guard",
            1.0,
            "Bacon Guard packed stream loader".into(),
            banner(&astutil::latin1(&normalized)),
            "packed string stage and encrypted stream delivery are recognized; run it to fetch the payload from the stream server".into(),
            true,
        ));
    }
    if crate::stateful_image::matches_source(&normalized) {
        return Ok(answer(
            "bacon_guard",
            1.0,
            "Bacon Guard stateful/compact image".into(),
            None,
            "pinned decoder for the captured LuoBu image".into(),
            true,
        ));
    }
    let text = astutil::latin1(&normalized);
    if let Some(found) = moonveil::detect(&text) {
        return Ok(answer("moonveil", 1.0,
            format!("MoonVeil {} (behaviour trace only)", found["version"].as_str().unwrap_or("?")), None,
            "MoonVeil scripts are decompiled with the bundled MoonVeil decompiler when available, otherwise a behaviour reconstruction is written instead".into(), true));
    }
    let found = banner(&text);
    let label = found.as_ref().map(|value| {
        format!(
            "Bacon Guard v{} ({}), build {}",
            value["version"].as_str().unwrap_or("?"),
            value["protection"].as_str().unwrap_or("?"),
            value["build"].as_str().unwrap_or("?")
        )
    });
    let result = loader::analyze(&normalized).and_then(|layout| {
        let mut remarks = layout_permutations(&layout)?;
        if layout["static_only"] == true {
            if !static_image::matches_source(&normalized) {
                return Err(Error::new(
                    "unsupported",
                    "no pinned static decoder for this factory-cached image",
                ));
            }
            remarks.push("static helper excerpts and a coverage index only".to_owned());
        }
        Ok(remarks)
    });
    match result {
        Ok(remarks) => {
            let mut details = vec!["the VM layout of the loader was recognized".to_string()];
            details.extend(remarks);
            Ok(answer(
                "bacon_guard",
                1.0,
                label.unwrap_or_else(|| "Bacon Guard-style VM (no banner)".into()),
                found,
                details.join("; "),
                true,
            ))
        }
        Err(error) if error.code == "setup" || error.code == "timeout" => Err(error),
        Err(error) => {
            let detail = if error.code == "syntax" {
                format!("not valid Luau (damaged or truncated?): {}", error.message)
            } else {
                format!("the loader layout is not recognized: {}", error.message)
            };
            if found.is_some() {
                Ok(answer(
                    "bacon_guard",
                    0.5,
                    label.unwrap_or_default(),
                    found,
                    format!("the banner is there, but {detail}"),
                    false,
                ))
            } else {
                Ok(answer(
                    "unknown",
                    0.0,
                    "not a Bacon Guard / FORGE script".into(),
                    None,
                    detail,
                    false,
                ))
            }
        }
    }
}

fn trace_options(options: &Options, lines_of: &str) -> Value {
    let mut value = options
        .trace_opts
        .clone()
        .filter(Value::is_object)
        .unwrap_or_else(|| json!({}));
    let maximum = value["max_bytes"]
        .as_u64()
        .unwrap_or(0)
        .max(options.max_bytes as u64);
    value["max_bytes"] = json!(maximum);
    value["lines_of"] = json!(lines_of);
    value
}

fn sandbox(data: &[u8], options: &Options, progress: Progress<'_>) -> Result<Output> {
    let start = Instant::now();
    let normalized = astutil::normalize_source(data);
    let static_only = if static_image::matches_source(&normalized)
        || crate::stateful_image::matches_source(&normalized)
    {
        true
    } else {
        // A broken or missing parser must not turn a static-only request into a trace.
        let root = astutil::parse_ast(&normalized)?;
        match loader::analyze_parsed(&normalized, &root) {
            Ok(layout) => layout["static_only"] == true,
            Err(error) if error.code == "unsupported" => false,
            Err(error) => return Err(error),
        }
    };
    if static_only {
        return Err(Error::new(
            "static_only",
            "this image supports static decompilation only",
        ));
    }
    let mut info = json!({"warnings":[],"sandbox_only":true});
    if let Some(value) = banner(&astutil::latin1(&normalized)) {
        info["banner"] = value;
    }
    stage(progress, "sandbox");
    let trace = tracer::run(data, &trace_options(options, "the script as given"))?;
    info["trace"] = trace["summary"].clone();
    info["timings"] = json!({"total":seconds(start)});
    Ok(Output {
        text: None,
        info,
        trace: Some(trace),
        raw: None,
    })
}

fn coverage(image: &Value, layout: &Value, mapping: &Value) -> Result<()> {
    let prototypes = image["protos"]
        .as_object()
        .ok_or_else(|| Error::new("decode", "unpacked image has no prototypes"))?;
    let mut missing = BTreeSet::new();
    for (id, prototype) in prototypes {
        let pid: i64 = id
            .parse()
            .map_err(|_| Error::new("decode", "invalid prototype id"))?;
        let layout_key = prototype["df"]
            .as_i64()
            .ok_or_else(|| Error::new("decode", "function has no record layout"))?
            .to_string();
        let permutation = layout["perm"][&layout_key].as_array().ok_or_else(|| {
            Error::new(
                "unsupported",
                format!(
                    "a function uses record layout {layout_key} that the loader does not define"
                ),
            )
        })?;
        let records = prototype["recs"]
            .as_object()
            .ok_or_else(|| Error::new("decode", "function has no records"))?;
        for record in records.values() {
            if record["ded"].as_str().is_some_and(|value| value != "-") || record["ded"].is_number()
            {
                let handler = record["ded"]
                    .as_i64()
                    .or_else(|| record["ded"].as_str().and_then(|value| value.parse().ok()))
                    .ok_or_else(|| Error::new("decode", "invalid dedicated-handler id"))?;
                let semantic = record["sem"]
                    .as_i64()
                    .ok_or_else(|| Error::new("decode", "record has no semantic id"))?;
                let key = if handler == 6 {
                    semantic
                        .checked_add(
                            pid.checked_mul(256)
                                .ok_or_else(|| Error::new("decode", "prototype id overflow"))?,
                        )
                        .ok_or_else(|| Error::new("decode", "handler id overflow"))?
                } else {
                    semantic
                };
                if mapping["ded"].get(format!("{handler}:{key}")).is_none() {
                    missing.insert(format!("dedicated handler {handler}/{key}"));
                }
            } else if let Some(pattern) = record["pat"].as_array() {
                let xor = image["xorkey"]
                    .as_u64()
                    .ok_or_else(|| Error::new("decode", "image has no XOR key"))?;
                for byte in pattern {
                    let op = byte
                        .as_u64()
                        .ok_or_else(|| Error::new("decode", "invalid pattern byte"))?
                        ^ xor;
                    if mapping["simple"].get(op.to_string()).is_none() {
                        missing.insert(format!("operation {op} (pattern)"));
                    }
                }
            } else {
                let index = permutation
                    .first()
                    .and_then(Value::as_u64)
                    .and_then(|value| value.checked_sub(1))
                    .ok_or_else(|| Error::new("decode", "invalid opcode field"))?
                    as usize;
                let op = record["T"]
                    .get(index)
                    .ok_or_else(|| Error::new("decode", "short instruction record"))?;
                if op == &layout["junk_op"] {
                    continue;
                }
                let key = op
                    .as_i64()
                    .ok_or_else(|| Error::new("decode", "invalid opcode"))?
                    .to_string();
                if ["hot", "ctrl", "simple"]
                    .iter()
                    .all(|kind| mapping[kind].get(&key).is_none())
                {
                    missing.insert(format!("operation {key}"));
                }
            }
        }
    }
    if !missing.is_empty() {
        return Err(Error::new(
            "unsupported",
            format!(
                "this build uses handlers that are not understood yet: {}",
                missing.into_iter().take(8).collect::<Vec<_>>().join(", ")
            ),
        ));
    }
    Ok(())
}

fn add_fidelity(info: &mut Value, program: &Value, report: &Value, listing: &str) -> bool {
    if program["protos"]
        .as_object()
        .is_some_and(|protos| protos.values().any(|p| p["native"] == true))
    {
        info["verification"]["raw_bytecode"] = json!("unavailable");
        warning(
            info,
            "native bodies have no VM records for whole-program fidelity comparison",
        );
        return false;
    }
    let scoped =
        report.get("semantic_equivalent").is_some() || report.get("semantic_unresolved").is_some();
    let replay = if scoped {
        fidelity::semantic_ids(program, listing, report)
    } else {
        None
    };
    let trustworthy = !scoped || replay.is_some();
    info["verification"]["raw_bytecode"] = json!("incomplete");
    let Some(prototypes) = program["protos"].as_object() else {
        return false;
    };
    let (Some(cosmetic_ids), Some(differing_ids)) = (
        report["cosmetic"].as_array(),
        report["differing"].as_array(),
    ) else {
        return false;
    };
    for ids in [cosmetic_ids, differing_ids] {
        let unique: BTreeSet<_> = ids.iter().filter_map(Value::as_u64).collect();
        if unique.len() != ids.len()
            || unique
                .iter()
                .any(|id| !prototypes.contains_key(&id.to_string()))
        {
            return false;
        }
    }
    if cosmetic_ids.iter().any(|id| !differing_ids.contains(id)) {
        return false;
    }
    let original = report["functions_orig"].as_u64().unwrap_or(0);
    let new = report["functions_new"].as_u64().unwrap_or(0);
    let cosmetic = if trustworthy {
        cosmetic_ids.clone()
    } else {
        vec![]
    };
    let differing: Vec<_> = differing_ids
        .iter()
        .filter(|id| !cosmetic.contains(id))
        .cloned()
        .collect();
    info["fidelity"] = json!({"functions":original,"functions_recompiled":new,"identical":report["identical"],"reordered":report["reordered"],"cosmetic":cosmetic.len(),"differing":differing});
    let Some(matches) = report["match"].as_object() else {
        return false;
    };
    let matched: Option<BTreeSet<String>> = matches
        .values()
        .map(|id| {
            id.as_u64().map(|value| value.to_string()).or_else(|| {
                id.as_str()
                    .and_then(|value| value.parse::<u64>().ok())
                    .map(|value| value.to_string())
            })
        })
        .collect();
    let complete = original > 0
        && original == new
        && original as usize == prototypes.len()
        && matches.len() == prototypes.len()
        && prototypes.keys().all(|key| matches.contains_key(key))
        && matched.is_some_and(|ids| ids.len() == prototypes.len());
    if complete && !differing.is_empty() {
        info["verification"]["raw_bytecode"] = json!("differences found");
    } else if complete
        && trustworthy
        && report["identical"]
            .as_u64()
            .and_then(|n| n.checked_add(report["reordered"].as_u64()?))
            .and_then(|n| n.checked_add(cosmetic.len() as u64))
            == Some(original)
    {
        info["verification"]["raw_bytecode"] = json!("passed");
    }
    if scoped {
        let ids = replay.filter(|_| complete).unwrap_or_default();
        let unresolved: Vec<_> = differing
            .iter()
            .filter(|id| !id.as_u64().is_some_and(|n| ids.contains(&n)))
            .collect();
        info["fidelity"]["semantic_equivalent"] = json!(ids.len());
        info["fidelity"]["differing"] = json!(unresolved);
        info["verification"]["raw_semantic"] = json!(if !ids.is_empty() && unresolved.is_empty() {
            "passed"
        } else {
            "incomplete"
        });
    }
    complete
}

fn clean_delivery(
    text: &mut String,
    info: &mut Value,
    options: &Options,
    is_static: bool,
    check: impl Fn(&str) -> Result<Value>,
) -> Option<String> {
    if !options.clean || options.annotate {
        return None;
    }
    let verified = info["verification"]["raw_bytecode"] == "passed";
    let infer_names = options.names.as_ref().is_none_or(|names| names.is_empty());
    let cleanup = (|| -> Result<(String, Value)> {
        let (mut cleaned, mut stats) = if is_static {
            source_cleanup::clean_helpers_source(text, infer_names)?
        } else {
            let (mut cleaned, mut stats) = clean::clean_source(
                text,
                Duration::from_secs(options.sandbox_timeout.min(30)),
                options.sandbox_mem_mb.min(512),
                verified,
            )?;
            if infer_names {
                let (renamed, count) = source_cleanup::rename_locals_source(&cleaned)?;
                cleaned = renamed;
                if count > 0 {
                    stats["names"] = json!(count);
                }
            }
            (cleaned, stats)
        };
        let (stripped, protection) = source_cleanup::strip_protection_source(&cleaned, verified)?;
        cleaned = stripped;
        if protection["statements"].as_u64().unwrap_or(0) > 0 {
            stats["protection"] = protection["statements"].clone();
            if let Some(counts) = protection.as_object() {
                for (key, count) in counts {
                    stats[key] =
                        json!(stats[key].as_u64().unwrap_or(0) + count.as_u64().unwrap_or(0));
                }
            }
        }
        Ok((cleaned, stats))
    })();
    match cleanup {
        Ok((cleaned, stats)) if cleaned != *text => match check(&cleaned) {
            Ok(check) if check["ok"] == true => {
                info["raw_lines"] = info["lines"].clone();
                info["lines"] = json!(cleaned.bytes().filter(|byte| *byte == b'\n').count());
                info["cleaned"] = stats;
                info["verification"]["delivered_syntax"] = json!("passed");
                info["verification"]["raw_applies_to_delivery"] = json!(false);
                return Some(std::mem::replace(text, cleaned));
            }
            Ok(check) if check["ok"] == false => warning(
                info,
                format!(
                    "the cleanup was dropped because its result had a syntax error: {}",
                    check["message"].as_str().unwrap_or("unknown error")
                ),
            ),
            Ok(_) => {}
            Err(error) => warning(
                info,
                format!(
                    "the cleanup was skipped: {}",
                    messages::scrub(&error.message)
                ),
            ),
        },
        Ok(_) => {}
        Err(error) => warning(
            info,
            format!(
                "the cleanup was skipped: {}",
                messages::scrub(&error.message)
            ),
        ),
    }
    None
}

pub fn run(data: &[u8], options: &Options, progress: Progress<'_>) -> Result<Output> {
    run_at(data, options, progress, 0)
}

fn moonveil_trace(
    mut output: Output,
    data: &[u8],
    options: &Options,
    progress: Progress<'_>,
) -> Output {
    if options.trace {
        stage(progress, "sandbox");
        match tracer::run(data, &trace_options(options, "the script as given")) {
            Ok(trace) => {
                output.info["trace"] = trace["summary"].clone();
                output.trace = Some(trace);
            }
            Err(error) => warning(
                &mut output.info,
                format!(
                    "the fake Roblox report could not be made: {}",
                    messages::scrub(&error.message)
                ),
            ),
        }
    }
    output
}

fn run_at(data: &[u8], options: &Options, progress: Progress<'_>, depth: u32) -> Result<Output> {
    validate(data, options.max_bytes)?;
    if options.sandbox_only {
        return sandbox(data, options, progress);
    }
    if options.moonveil_2x {
        let source_text = astutil::latin1(&astutil::normalize_source(data));
        let found = moonveil::detect(&source_text);
        if found.as_ref().and_then(moonveil::major) == Some(1) {
            stage(progress, "analyse");
            let output = moonveil::deobfuscate(data, &found.unwrap(), options)?;
            return Ok(moonveil_trace(output, data, options, progress));
        }
        stage(progress, "decompile");
        match moonveil::deobfuscate_2x(data, options) {
            Ok(output) => return Ok(moonveil_trace(output, data, options, progress)),
            Err(error) => {
                if matches!(error.code.as_str(), "unsupported" | "setup")
                    && found.as_ref().and_then(moonveil::major).is_none()
                {
                    let detected =
                        found.unwrap_or_else(|| json!({"version":"?","assumed":true}));
                    if let Some(output) =
                        moonveil::deobfuscate_legacy_tool(data, &detected, options)
                    {
                        return Ok(moonveil_trace(output, data, options, progress));
                    }
                    if let Ok(output) = moonveil::reconstruct(data, &detected, options) {
                        return Ok(moonveil_trace(output, data, options, progress));
                    }
                }
                return Err(error);
            }
        }
    }
    let start = Instant::now();
    if crate::stream_loader::matches(data) {
        let step = stage(progress, "stream");
        let payload = crate::stream_loader::resolve(
            data,
            options.max_bytes,
            Duration::from_secs(options.sandbox_timeout.clamp(5, 30)),
        )?;
        if crate::stream_loader::matches(&payload) {
            if depth >= 3 {
                return Err(Error::new("unsupported", "the stream loader chain is too deep"));
            }
            return run_at(&payload, options, progress, depth + 1);
        }
        if depth < 3 && loader::analyze(&astutil::normalize_source(&payload)).is_ok() {
            return run_at(&payload, options, progress, depth + 1);
        }
        let text = String::from_utf8_lossy(&payload).into_owned();
        let mut info = json!({"warnings":[],"delivery":"encrypted stream","source_sha256":format!("{:x}", Sha256::digest(data)),"lines":text.bytes().filter(|b| *b == b'\n').count()});
        info["verification"] = json!({"raw_syntax":"not run","delivered_syntax":"not run","raw_bytecode":"not run","raw_applies_to_delivery":false,"fake_trace":"not run"});
        if options.verify {
            let checked = compile_check(&text).unwrap_or_else(|error| json!({"ok":null,"message":format!("compile check unavailable: {}", messages::scrub(&error.message)),"bytecode":null}));
            match checked["ok"].as_bool() {
                Some(true) => {
                    info["syntax_ok"] = json!(true);
                    info["verification"]["raw_syntax"] = json!("passed");
                    info["verification"]["delivered_syntax"] = json!("passed");
                }
                Some(false) => warning(
                    &mut info,
                    format!(
                        "the result has a syntax error: {}",
                        checked["message"].as_str().unwrap_or("unknown error")
                    ),
                ),
                _ => warning(
                    &mut info,
                    checked["message"].as_str().unwrap_or("compile check unavailable"),
                ),
            }
        }
        let mut trace = None;
        if options.trace {
            match tracer::run(&payload, &trace_options(options, "the stream payload")) {
                Ok(report) => {
                    info["trace"] = report["summary"].clone();
                    info["verification"]["fake_trace"] = json!("observed");
                    trace = Some(report);
                }
                Err(error) => warning(
                    &mut info,
                    format!(
                        "the fake Roblox run failed: {}",
                        messages::scrub(&error.message)
                    ),
                ),
            }
        }
        let mut timings = Map::new();
        timings.insert("stream".into(), seconds(step));
        timings.insert("total".into(), seconds(start));
        info["timings"] = Value::Object(timings);
        return Ok(Output {
            text: Some(text),
            info,
            trace,
            raw: None,
        });
    }
    let source = astutil::normalize_source(data);
    let source_text = astutil::latin1(&source);
    let found_banner = banner(&source_text);
    let found_moonveil = moonveil::detect(&source_text);
    let found_moonveil = if found_moonveil.is_none() && options.moonveil {
        if found_banner.is_some() {
            return Err(Error::new("unsupported","this is a Bacon Guard / FORGE script, not a MoonVeil one; use the normal command for it"));
        }
        Some(json!({"version":"?","assumed":true}))
    } else {
        found_moonveil
    };
    if let Some(found) = found_moonveil {
        stage(progress, "analyse");
        let output = moonveil::deobfuscate(data, &found, options)?;
        return Ok(moonveil_trace(output, data, options, progress));
    }
    let mut info = json!({"warnings":[]});
    if let Some(value) = found_banner {
        info["banner"] = value;
    }
    let mut timings = Map::new();
    let (program, is_static) = if crate::stateful_image::matches_source(&source) {
        let step = stage(progress, "unpack");
        let (program, evidence) = crate::stateful_image::decode(&source, options)?;
        info["unpacking"] = json!("bounded data readers");
        info["source_sha256"] = json!(crate::stateful_image::SOURCE_HASH);
        info["protos"] = json!(25);
        info["records"] = json!(
            evidence["regular_records"].as_u64().unwrap_or(0)
                + evidence["compact_instructions"].as_u64().unwrap_or(0)
        );
        info["stateful"] = evidence;
        timings.insert("unpack".into(), seconds(step));
        (program, true)
    } else {
        let step = stage(progress, "analyse");
        let layout = loader::analyze(&source)?;
        for remark in layout_permutations(&layout)? {
            warning(&mut info, remark);
        }
        timings.insert("analyse".into(), seconds(step));

        let step = stage(progress, "unpack");
        let is_static = static_image::matches_source(&source);
        let image = if is_static {
            let value = static_image::decode(&layout)?;
            info["unpacking"] = json!("static");
            info["source_sha256"] = json!(format!("{:x}", Sha256::digest(&source)));
            value
        } else {
            let script = patch::build_dump_script(&layout)?;
            let output = crate::sandbox::run_luau(
                &script,
                Duration::from_secs(options.sandbox_timeout),
                options.sandbox_mem_mb,
                128,
            )?;
            dump::parse_dump(&astutil::latin1(&output))?
        };
        timings.insert("unpack".into(), seconds(step));
        if image["partial"].is_object() {
            let step = stage(progress, "decompile");
            let (text, index) = static_image::excerpts(&image, &layout, options)?;
            info["protos"] = index["prototype_count"].clone();
            info["records"] = index["instruction_records"].clone();
            info["partial"] = index;
            info["lines"] = json!(text.lines().count());
            info["syntax_ok"] = json!(options.verify);
            info["verification"] = json!({"raw_syntax":"not run", "raw_bytecode":"incomplete", "raw_applies_to_delivery":false,
            "delivered_syntax":if options.verify {"passed"} else {"not run"}, "fake_trace":if options.trace {"unavailable"} else {"not run"}});
            if options.trace {
                warning(
                    &mut info,
                    "the factory-cached image was read as data; no trace was run",
                );
            }
            if options.annotate {
                warning(
                    &mut info,
                    "the isolated excerpts are delivered without annotation markers",
                );
            }
            timings.insert("decompile".into(), seconds(step));
            timings.insert("total".into(), seconds(start));
            info["timings"] = Value::Object(timings);
            return Ok(Output {
                text: Some(text),
                info,
                trace: None,
                raw: None,
            });
        }
        let prototypes = image["protos"]
            .as_object()
            .ok_or_else(|| Error::new("decode", "image has no prototypes"))?;
        info["protos"] = json!(prototypes.len());
        info["records"] = json!(prototypes
            .values()
            .map(|value| value["recs"].as_object().map_or(0, Map::len))
            .sum::<usize>());
        if layout["stateful_records"] == true {
            info["unlinked_records"] = json!(prototypes
                .values()
                .map(|p| p["unlinked"].as_object().map_or(0, Map::len))
                .sum::<usize>());
            info["record_coverage"] = json!(
                "decoded graph from prototype entries; unlinked descriptors retained separately"
            );
        }

        let step = stage(progress, "classify");
        let mapping = classify::classify(
            &layout,
            &image,
            Duration::from_secs(options.classify_timeout),
        )?;
        coverage(&image, &layout, &mapping)?;
        info["handlers"] = json!({"simple":mapping["simple"].as_object().map_or(0,Map::len),"hot":mapping["hot"].as_object().map_or(0,Map::len),"ctrl":mapping["ctrl"].as_object().map_or(0,Map::len),"ded":mapping["ded"].as_object().map_or(0,Map::len)});
        timings.insert("classify".into(), seconds(step));

        let mut program = decode::decode_program(&image, &mapping, &layout)?;
        crate::native::attach(&mut program, &layout)?;
        if let Some(count) = program.get("native_count") {
            info["native_functions"] = count.clone();
        }
        if let Some(count) = program.get("packed_count") {
            info["packed_functions"] = count.clone();
            info["packed_instructions"] = json!(program["protos"]
                .as_object()
                .unwrap()
                .values()
                .map(|p| p["packed"].as_array().map_or(0, Vec::len))
                .sum::<usize>());
        }
        (program, is_static || layout["cached_frame"] == true)
    };
    let step = stage(progress, "decompile");
    let rendered = render::render(&program, options.names.as_ref(), options.annotate)?;
    let mut text = rendered["text"]
        .as_str()
        .ok_or_else(|| Error::new("decompile", "the decompiler returned no source"))?
        .to_string();
    info["lines"] = json!(text.bytes().filter(|byte| *byte == b'\n').count());
    info["duplicated_blocks"] = json!(rendered["log"].as_array().map_or(0, Vec::len));
    if let Some(count) = rendered["open_result_continuations"]
        .as_u64()
        .filter(|n| *n > 0)
    {
        info["open_result_continuations"] = json!(count);
        info["semantic_boundaries"] = rendered["semantic_boundaries"].clone();
        warning(&mut info, format!("{count} open-result calls use helper functions; caller environment replacement and stack reflection are unverified"));
    }
    timings.insert("decompile".into(), seconds(step));

    info["verification"] = json!({"raw_syntax":"not run","delivered_syntax":"not run","raw_bytecode":"not run","raw_applies_to_delivery":!options.annotate,"fake_trace":"not run"});
    if options.annotate {
        info["annotated"] = json!(true);
        info["verification"]["delivered_syntax"] = json!("not runnable");
    }
    let mut clean_render: Option<String> = None;
    if options.verify || (options.trace && options.annotate) {
        clean_render = if options.annotate {
            render::render(&program, options.names.as_ref(), false)
                .ok()
                .and_then(|result| result["text"].as_str().map(str::to_string))
        } else {
            Some(text.clone())
        };
    }
    if options.verify {
        let step = stage(progress, "verify");
        info["verification"]["raw_bytecode"] = json!("incomplete");
        let checked = match clean_render.as_deref() {
            Some(source) => compile_check(source).unwrap_or_else(|error|json!({"ok":null,"message":format!("compile check unavailable: {}",messages::scrub(&error.message)),"bytecode":null})),
            None => json!({"ok":null,"message":"the result could not be verified (no clean copy to check)","bytecode":null}),
        };
        let syntax_status = match checked["ok"].as_bool() {
            Some(true) => "passed",
            Some(false) => "failed",
            None => "unavailable",
        };
        info["verification"]["raw_syntax"] = json!(syntax_status);
        if !options.annotate {
            info["verification"]["delivered_syntax"] = json!(syntax_status);
        }
        match checked["ok"].as_bool() {
            Some(true) => {
                info["syntax_ok"] = json!(true);
                if program["native_count"].as_u64().unwrap_or(0) > 0 {
                    info["verification"]["raw_bytecode"] = json!("unavailable");
                    warning(
                        &mut info,
                        "native bodies have no VM records for whole-program fidelity comparison",
                    );
                } else if let Some(bytecode) = checked["bytecode"].as_str() {
                    match fidelity::compare_for_source(&program, bytecode, &source) {
                        Ok(report) => {
                            add_fidelity(&mut info, &program, &report, bytecode);
                        }
                        Err(error) => warning(
                            &mut info,
                            format!("fidelity check failed: {}", messages::scrub(&error.message)),
                        ),
                    }
                }
            }
            Some(false) => warning(
                &mut info,
                format!(
                    "the result has a syntax error: {}",
                    checked["message"].as_str().unwrap_or("unknown error")
                ),
            ),
            None => warning(
                &mut info,
                checked["message"]
                    .as_str()
                    .unwrap_or("compile check unavailable"),
            ),
        }
        timings.insert("verify".into(), seconds(step));
    }

    let mut raw = None;
    if options.clean && !options.annotate {
        let step = stage(progress, "clean");
        raw = clean_delivery(&mut text, &mut info, options, is_static, compile_check);
        timings.insert("clean".into(), seconds(step));
    }

    let mut trace = None;
    if options.trace && is_static {
        info["verification"]["fake_trace"] = json!("unavailable");
        warning(
            &mut info,
            "the fake Roblox run was skipped for the data-only static image path",
        );
    } else if options.trace {
        let step = stage(progress, "sandbox");
        info["verification"]["fake_trace"] = json!("unavailable");
        let run_text = if options.annotate {
            clean_render.as_deref()
        } else {
            Some(text.as_str())
        };
        if let Some(run_text) = run_text {
            match tracer::run(
                run_text.as_bytes(),
                &trace_options(options, "the deobfuscated script"),
            ) {
                Ok(report) => {
                    info["trace"] = report["summary"].clone();
                    info["verification"]["fake_trace"] = json!("observed");
                    trace = Some(report);
                }
                Err(error) => warning(
                    &mut info,
                    format!(
                        "the fake Roblox run failed: {}",
                        messages::scrub(&error.message)
                    ),
                ),
            }
        } else {
            warning(
                &mut info,
                "the fake Roblox run was skipped: there is no clean copy of the annotated script",
            );
        }
        timings.insert("sandbox".into(), seconds(step));
    }
    timings.insert("total".into(), seconds(start));
    info["timings"] = Value::Object(timings);
    Ok(Output {
        text: Some(text),
        info,
        trace,
        raw,
    })
}

pub type TraceFiles = Vec<(String, Vec<u8>)>;

pub fn fill_trace(trace: &Value, name: &str, stem: &str) -> Result<(String, TraceFiles)> {
    let report = trace["report"]
        .as_str()
        .ok_or_else(|| Error::new("internal", "trace has no report"))?
        .replace("@@NAME@@", name)
        .replace("@@STEM@@", stem);
    let mut files = Vec::new();
    let payloads = trace["payloads"]
        .as_array()
        .ok_or_else(|| Error::new("internal", "trace has no payload list"))?;
    for payload in payloads {
        let id = payload["id"]
            .as_u64()
            .ok_or_else(|| Error::new("internal", "invalid trace payload id"))?;
        let extension = payload["ext"]
            .as_str()
            .filter(|ext| matches!(*ext, "lua" | "txt"))
            .ok_or_else(|| Error::new("internal", "invalid trace payload extension"))?;
        let data = payload["data"]
            .as_array()
            .ok_or_else(|| Error::new("internal", "trace payload has no bytes"))?
            .iter()
            .map(|byte| {
                byte.as_u64()
                    .filter(|byte| *byte <= 255)
                    .map(|byte| byte as u8)
                    .ok_or_else(|| Error::new("internal", "invalid trace payload byte"))
            })
            .collect::<Result<Vec<_>>>()?;
        files.push((format!("{stem}_payload{id}.{extension}"), data));
    }
    Ok((report, files))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn delivery_info(status: &str) -> Value {
        json!({"warnings":[],"lines":3,"verification":{"raw_bytecode":status,"raw_applies_to_delivery":true,"delivered_syntax":"not run"}})
    }

    #[test]
    fn both_delivery_paths_infer_names_and_honor_explicit_names_or_disabled_cleanup() {
        let source =
            "local frame = Instance.new(\"Frame\")\nframe.Name=\"KeyPanel\"\nreturn frame\n";
        for is_static in [false, true] {
            for (names, infer_names) in [
                (None, true),
                (Some(std::collections::BTreeMap::new()), true),
                (
                    Some(std::collections::BTreeMap::from([(
                        "0:0".into(),
                        "frame".into(),
                    )])),
                    false,
                ),
            ] {
                let options = Options {
                    names,
                    verify: false,
                    ..Options::default()
                };
                let mut text = source.to_string();
                let mut info = delivery_info("not run");
                let raw = clean_delivery(&mut text, &mut info, &options, is_static, compile_check);
                if !infer_names {
                    assert_eq!(text, source);
                    assert!(raw.is_none() && info.get("cleaned").is_none());
                } else {
                    assert!(
                        text.contains("local keyPanel = Instance.new(\"Frame\")"),
                        "{text}"
                    );
                    assert_eq!(info["cleaned"]["names"], 1);
                    assert_eq!(raw.as_deref(), Some(source));
                    assert_eq!(info["verification"]["raw_applies_to_delivery"], false);
                    assert_eq!(info["verification"]["delivered_syntax"], "passed");
                }
            }
            for options in [
                Options {
                    clean: false,
                    ..Options::default()
                },
                Options {
                    annotate: true,
                    ..Options::default()
                },
            ] {
                let mut text = source.to_string();
                let mut info = delivery_info("passed");
                assert!(
                    clean_delivery(&mut text, &mut info, &options, is_static, |_| panic!(
                        "disabled cleanup must not compile"
                    ))
                    .is_none()
                );
                assert_eq!(text, source);
                assert!(info.get("cleaned").is_none());
            }
        }
    }

    #[test]
    fn both_delivery_paths_only_strip_protection_after_complete_verification() {
        let source = include_str!("../test/fixtures/delivery_protection.lua");
        for is_static in [false, true] {
            for status in ["passed", "not run", "incomplete", "differences found"] {
                let mut text = source.to_string();
                let mut info = delivery_info(status);
                clean_delivery(
                    &mut text,
                    &mut info,
                    &Options::default(),
                    is_static,
                    compile_check,
                );
                assert!(text.contains("application key failed"), "{text}");
                assert_eq!(
                    text.contains("getconstants"),
                    status != "passed",
                    "{status}: {text}"
                );
                assert_eq!(
                    text.contains("verifyEnvironment"),
                    status != "passed",
                    "{status}: {text}"
                );
                assert_eq!(info["verification"]["raw_bytecode"], status);
                assert_eq!(compile_check(&text).unwrap()["ok"], true);
            }
            for options in [
                Options {
                    clean: false,
                    ..Options::default()
                },
                Options {
                    annotate: true,
                    ..Options::default()
                },
            ] {
                let mut text = source.to_string();
                let mut info = delivery_info("passed");
                assert!(
                    clean_delivery(&mut text, &mut info, &options, is_static, |_| panic!(
                        "disabled cleanup must not compile"
                    ))
                    .is_none()
                );
                assert_eq!(text, source);
                assert_eq!(info["verification"]["raw_bytecode"], "passed");
                assert!(info.get("cleaned").is_none());
            }
        }
    }

    #[test]
    fn rejected_or_unavailable_cleanup_keeps_raw_text_and_verification() {
        let source =
            "local frame = Instance.new(\"Frame\")\nframe.Name=\"KeyPanel\"\nreturn frame\n";
        for is_static in [false, true] {
            for checked in [
                Ok(json!({"ok":false,"message":"injected syntax failure","bytecode":null})),
                Ok(json!({"ok":null,"message":"compiler unavailable","bytecode":null})),
                Err(Error::new("setup", "compiler missing")),
            ] {
                let mut text = source.to_string();
                let mut info = delivery_info("passed");
                assert!(clean_delivery(
                    &mut text,
                    &mut info,
                    &Options::default(),
                    is_static,
                    |_| checked.clone()
                )
                .is_none());
                assert_eq!(text, source);
                assert!(info.get("cleaned").is_none());
                assert_eq!(info["verification"]["raw_applies_to_delivery"], true);
                if checked.is_err() || checked.as_ref().is_ok_and(|value| value["ok"] == false) {
                    assert_eq!(info["warnings"].as_array().unwrap().len(), 1);
                }
            }
            let mut text = "local =\n".to_string();
            let mut info = delivery_info("passed");
            assert!(clean_delivery(
                &mut text,
                &mut info,
                &Options::default(),
                is_static,
                compile_check
            )
            .is_none());
            assert_eq!(text, "local =\n");
            assert!(info["warnings"][0]
                .as_str()
                .unwrap()
                .contains("cleanup was skipped"));
        }
    }

    #[test]
    fn static_delivery_composes_inline_strings_and_dispatch_cleanup_without_evaluation() {
        let options = Options {
            verify: false,
            trace: true,
            sandbox_timeout: 0,
            sandbox_mem_mb: 0,
            ..Options::default()
        };
        let inline = include_str!("../test/fixtures/engine_inline.lua");
        let mut text = inline.to_string();
        let mut info = delivery_info("not run");
        assert_eq!(
            clean_delivery(&mut text, &mut info, &options, true, compile_check).as_deref(),
            Some(inline)
        );
        assert_eq!(text.trim(), "return \"HI\"");
        assert_eq!(info["cleaned"]["strings"], 1);
        assert_eq!(info["verification"]["raw_bytecode"], "not run");
        assert_eq!(info["verification"]["raw_applies_to_delivery"], false);
        assert_eq!(info["verification"]["delivered_syntax"], "passed");

        let dispatch = include_str!("../test/fixtures/engine_dispatch.lua");
        let mut text = dispatch.to_string();
        let mut info = delivery_info("not run");
        assert_eq!(
            clean_delivery(&mut text, &mut info, &options, true, compile_check).as_deref(),
            Some(dispatch)
        );
        assert!(
            !text.contains("while state")
                && !text.contains("4610615")
                && !text.contains("os.clock()"),
            "{text}"
        );
        assert!(text.contains("print(\"condition kept\")"), "{text}");
        assert_eq!(info["cleaned"]["states"], 1);
        assert_eq!(info["cleaned"]["numbers"], 1);
        assert_eq!(info["cleaned"]["checks"], 1);
        assert_eq!(info["verification"]["delivered_syntax"], "passed");
        assert_eq!(info["verification"]["raw_applies_to_delivery"], false);
        for source in [inline, dispatch] {
            let mut text = source.to_string();
            let mut info = delivery_info("not run");
            assert!(clean_delivery(
                &mut text,
                &mut info,
                &Options {
                    clean: false,
                    ..options.clone()
                },
                true,
                |_| panic!("disabled cleanup must not compile")
            )
            .is_none());
            assert_eq!(text, source);
            assert!(info.get("cleaned").is_none());
        }
    }

    #[test]
    fn both_delivery_paths_apply_static_string_cleanup_and_keep_raw_evidence() {
        let decoder = include_str!("../test/fixtures/cleanup_closure_decoder.lua");
        let source = format!("{decoder}print(decode('\\001\\001',73,1))\n");
        for is_static in [false, true] {
            let mut text = source.clone();
            let mut info = delivery_info("incomplete");
            let raw = clean_delivery(&mut text, &mut info, &Options::default(), is_static, compile_check);
            assert_eq!(raw.as_deref(), Some(source.as_str()));
            assert!(text.contains("print(\"HI\")"), "{text}");
            assert_eq!(info["cleaned"]["strings"], 1);
            assert_eq!(info["verification"]["raw_bytecode"], "incomplete");
            assert_eq!(info["verification"]["raw_applies_to_delivery"], false);
        }
    }

    #[test]
    fn incomplete_fidelity_cannot_authorize_protection_removal() {
        let program = json!({"protos":{"1":{},"2":{}}});
        for matches in [
            json!({"1":0}),
            json!({"1":0,"2":0}),
            json!({"1":0,"2":null}),
        ] {
            let mut info = json!({"verification":{"raw_bytecode":"incomplete"}});
            let report = json!({"functions_orig":2,"functions_new":2,"identical":2,"reordered":0,"cosmetic":[],"differing":[],"match":matches});
            assert!(!add_fidelity(&mut info, &program, &report, ""));
            assert_eq!(info["verification"]["raw_bytecode"], "incomplete");
        }
    }

    #[test]
    fn native_bodies_cannot_pass_vm_record_fidelity() {
        let program = json!({"protos":{"0":{"native":true}}});
        let report = json!({"functions_orig":1,"functions_new":1,"identical":1,"reordered":0,"cosmetic":[],"differing":[],"match":{"0":0}});
        let mut info = delivery_info("incomplete");
        assert!(!add_fidelity(&mut info, &program, &report, ""));
        assert_eq!(info["verification"]["raw_bytecode"], "unavailable");
        assert!(info.get("fidelity").is_none());
    }

    #[test]
    fn chunk_b_missing_comparison_evidence_never_passes_fidelity() {
        let program = json!({"protos":{"1":{},"2":{}}});
        let base = json!({"functions_orig":2,"functions_new":2,"identical":2,"reordered":0,"cosmetic":[],"differing":[],"match":{"1":0,"2":1}});
        let mut info = delivery_info("incomplete");
        assert!(add_fidelity(&mut info, &program, &base, ""));
        assert_eq!(info["verification"]["raw_bytecode"], "passed");
        for field in ["differing", "cosmetic"] {
            for value in [None, Some(Value::Null), Some(json!({}))] {
                let mut report = base.clone();
                if let Some(value) = value {
                    report[field] = value;
                } else {
                    report.as_object_mut().unwrap().remove(field);
                }
                let mut info = delivery_info("incomplete");
                add_fidelity(&mut info, &program, &report, "");
                assert_ne!(info["verification"]["raw_bytecode"], "passed", "{report}");
            }
        }
        for report in [
            json!({"functions_orig":2,"functions_new":2,"identical":0,"reordered":0,"cosmetic":[1,1],"differing":[1],"match":{"1":0,"2":1}}),
            json!({"functions_orig":2,"functions_new":2,"identical":1,"reordered":0,"cosmetic":[1],"differing":[],"match":{"1":0,"2":1}}),
            json!({"functions_orig":2,"functions_new":2,"identical":2,"reordered":0,"cosmetic":[],"differing":[],"match":{"1":-1,"2":1}}),
        ] {
            let mut info = delivery_info("incomplete");
            add_fidelity(&mut info, &program, &report, "");
            assert_ne!(info["verification"]["raw_bytecode"], "passed", "{report}");
        }
    }

    #[test]
    fn semantic_equivalence_counts_toward_complete_fidelity() {
        // A two-prototype chunk: fresh reference capture of a boolean vs a reused value capture.
        let proto = |ops: &[(&str, u64, u64, u64)], kids: Vec<u64>, va: bool, up: u64| {
            let mut decoded = serde_json::Map::new();
            for (i, &(op, a, b, c)) in ops.iter().enumerate() {
                let item = json!([op,{"A":a,"B":b,"C":c,"rf":0,"aux":0,"Hf":0}]);
                let mut rec = json!({"rid":i,"kind":op,"sem":0,"ins":[item],"ctrl":null,"nxt":i+1,"alt":4294967295u64});
                if op == "RETURN" {
                    rec["ins"] = json!([]);
                    rec["ctrl"] = item;
                    rec["nxt"] = json!(4294967295u64);
                }
                decoded.insert(i.to_string(), rec);
            }
            json!({"entry":0,"np":0,"nup":up,"va":va,"kids":kids,"consts":{},"decoded":decoded})
        };
        let program = json!({"main":177,"protos":{"0":proto(&[("GETUPVAL",0,0,0),("RETURN",0,2,0)],vec![],false,1),"177":proto(&[("GETVARARGS",0,2,0),("NOT",0,0,0),("NEWCLOSURE",1,0,0),("CAPTURE",1,0,0),("CALL",1,1,0),("CLOSEUPVALS",0,0,0),("RETURN",1,0,0)],vec![0],true,0)}});
        let compiled = compile_check(
            "local arg=...; local value=not arg; return (function() return value end)()",
        )
        .unwrap();
        let listing = compiled["bytecode"]
            .as_str()
            .unwrap()
            .replace("Function 1 (", "Function 177 (");
        let listing = listing.as_str();
        let report = fidelity::proofs::compare_scoped(&program, listing, &[177]).unwrap();
        // A body witness cannot supply the independent signatures missing from this text-only call.
        assert_eq!(report["semantic_equivalent"], json!([]));
        assert!(report["semantic_unresolved"][0]["reason"]
            .as_str()
            .unwrap()
            .contains("signature"));
        let witness = &report["semantic_unresolved"][0]["body_witness"];
        assert_eq!(witness["kind"], "closure-allocation");
        let proof = json!({"prototype":177,"function":177,"proofs":[witness]});
        let mut info = delivery_info("incomplete");
        assert!(add_fidelity(&mut info, &program, &report, listing));
        assert_eq!(info["verification"]["raw_bytecode"], "differences found");
        assert_eq!(info["verification"]["raw_semantic"], "incomplete");
        assert_eq!(info["fidelity"]["semantic_equivalent"], 0);
        assert_eq!(info["fidelity"]["differing"], json!([177]));
        for (key, value) in [
            ("match", json!({"0":null,"177":177})),
            ("match", json!({"0":177,"177":177})),
            ("semantic_equivalent", json!([proof, proof])),
            (
                "semantic_equivalent",
                json!([{ "prototype":0,"function":0,"proofs":proof["proofs"] }]),
            ),
            (
                "semantic_equivalent",
                json!([{ "prototype":177,"function":0,"proofs":proof["proofs"] }]),
            ),
            ("cosmetic", json!([177])),
            ("differing", json!([0, 177])),
            ("identical", json!(0)),
            ("reordered_protos", json!([177])),
            (
                "semantic_unresolved",
                json!([{"prototype":177,"function":177,"reason":"unknown edge"}]),
            ),
        ] {
            let mut bad = report.clone();
            bad[key] = value;
            let mut info = delivery_info("incomplete");
            add_fidelity(&mut info, &program, &bad, listing);
            assert_ne!(info["verification"]["raw_semantic"], "passed", "{bad}");
        }
        for (key, value) in [
            ("kind", json!("maybe")),
            ("kind", json!("")),
            ("compiler_pc", json!(-1)),
            ("compiler_pc", json!(19267)),
            ("record", json!(82441)),
            ("evidence", json!({"unrelated":false})),
            ("evidence", json!({})),
        ] {
            let mut bad = report.clone();
            bad["semantic_equivalent"] = json!([proof]);
            bad["semantic_equivalent"][0]["proofs"][0][key] = value;
            let mut info = delivery_info("incomplete");
            add_fidelity(&mut info, &program, &bad, listing);
            assert_ne!(info["verification"]["raw_semantic"], "passed", "{bad}");
        }
        for is_static in [true, false] {
            let mut text = include_str!("../test/fixtures/delivery_protection.lua").to_owned();
            clean_delivery(
                &mut text,
                &mut info,
                &Options::default(),
                is_static,
                compile_check,
            );
            assert!(text.contains("getconstants") && text.contains("verifyEnvironment"));
        }
    }

    #[test]
    fn compiler_register_limit_is_a_reported_compile_failure() {
        let mut source = (0..205)
            .map(|i| format!("local value{i} = source()\n"))
            .collect::<String>();
        source.push_str("return {");
        source.push_str(
            &(0..205)
                .map(|i| format!("value{i}"))
                .collect::<Vec<_>>()
                .join(","),
        );
        source.push_str("}\n");
        let checked = compile_check(&source).unwrap();
        assert_eq!(checked["ok"], false, "{checked}");
        let message = checked["message"].as_str().unwrap();
        assert!(message.contains("CompileError:") && message.contains("limit 200"));
        assert!(!message.contains("bgdeobf_compile_") && !message.contains("crashed"));
        assert!(checked["bytecode"].is_null());
    }

    #[test]
    fn chunk_b_compiler_metadata_binds_anonymous_signatures_and_parent_constants() {
        let source = "return function(value) return function() return value end end, function(a, b, ...) return a, b, ... end";
        let checked = compile_check(source).unwrap();
        assert_eq!(checked["ok"], true, "{checked}");
        let metadata = &checked["compiler_metadata"];
        assert!(metadata.is_object(), "{checked}");
        assert!(checked["compiler_metadata_error"].is_null());
        let evidence = &checked["compiler_evidence"];
        assert_eq!(evidence["scope"], "compiler metadata only");
        assert_eq!(&evidence["metadata"], metadata);
        for field in [
            "source_compilation_attested",
            "listing_operands_verified",
            "semantic_equivalence_proved",
        ] {
            assert_eq!(evidence[field], false);
        }
        assert_eq!(checked["compiler_options"], json!(["-O1", "-g0", "-t0"]));
        assert_eq!(
            checked["source_sha256"],
            format!("{:x}", Sha256::digest(source.as_bytes()))
        );
        let listing = checked["bytecode"].as_str().unwrap();
        assert_eq!(
            checked["listing_sha256"],
            format!("{:x}", Sha256::digest(listing.as_bytes()))
        );
        assert_eq!(checked["binary_sha256"].as_str().unwrap().len(), 64);
        assert!(listing.contains("DUPCLOSURE") && listing.contains("K0: function"));
        let protos = metadata["protos"].as_array().unwrap();
        let main = &protos[metadata["main"].as_u64().unwrap() as usize];
        let closures = main["closure_constants"].as_object().unwrap();
        assert_eq!(closures.len(), 2);
        let mut targets = BTreeSet::new();
        for (k, child) in closures {
            assert!(listing.contains(&format!("K{k}: function")));
            let child = child.as_u64().unwrap() as usize;
            assert!(child < protos.len());
            targets.insert(child);
        }
        assert_eq!(targets.len(), 2);
        assert!(targets.iter().any(|&id| {
            let p = &protos[id];
            p["np"] == 1
                && p["nup"] == 0
                && p["va"] == false
                && p["kids"].as_array().unwrap().iter().any(|kid| {
                    let leaf = &protos[kid.as_u64().unwrap() as usize];
                    leaf["np"] == 0 && leaf["nup"] == 1 && leaf["va"] == false
                })
        }));
        assert!(targets.iter().any(|&id| {
            let p = &protos[id];
            p["np"] == 2 && p["nup"] == 0 && p["va"] == true
        }));
        assert_eq!(metadata["bytecode_version"], 14);
        assert_eq!(metadata["type_version"], 3);
    }

    #[test]
    fn chunk_b_compiler_metadata_failure_keeps_syntax_success_without_identity() {
        for (status, code, bytes) in [
            ("timeout", None, vec![14, 3]),
            ("ok", Some(1), vec![]),
            ("ok", Some(0), vec![255, 3]),
            ("ok", Some(0), vec![14, 3]),
        ] {
            let expected_hash = (status == "ok" && code == Some(0))
                .then(|| format!("{:x}", Sha256::digest(&bytes)));
            let mut checked = json!({"ok":true,"message":"","bytecode":"Function 0 (??):\nRETURN R0 0\n",
                "compiler_metadata":null,"compiler_metadata_error":null,"binary_sha256":null});
            add_compiler_metadata(
                &mut checked,
                b"",
                Ok(process::Capture {
                    out: bytes,
                    err: vec![],
                    status: status.into(),
                    code,
                    seconds: 0.0,
                }),
            );
            assert_eq!(checked["ok"], true);
            assert_eq!(checked["bytecode"], "Function 0 (??):\nRETURN R0 0\n");
            assert_eq!(checked["binary_sha256"], json!(expected_hash));
            assert!(checked["compiler_metadata"].is_null());
            assert!(checked["compiler_evidence"].is_null());
            assert!(!checked["compiler_metadata_error"]
                .as_str()
                .unwrap()
                .is_empty());
            assert!(checked["verification"].is_null());
        }
        let mut checked = json!({"ok":true,"compiler_metadata":null});
        add_compiler_metadata(
            &mut checked,
            b"",
            Err(Error::new("setup", "synthetic compiler unavailable")),
        );
        assert_eq!(checked["ok"], true);
        assert!(checked["compiler_metadata"].is_null());
        assert_eq!(
            checked["compiler_metadata_error"],
            "synthetic compiler unavailable"
        );
    }

    #[test]
    fn complete_one_to_one_fidelity_is_required() {
        let program = json!({"protos":{"1":{},"2":{}}});
        let mut info = json!({"verification":{"raw_bytecode":"incomplete"}});
        let report = json!({"functions_orig":2,"functions_new":2,"identical":1,"reordered":1,"cosmetic":[],"differing":[],"match":{"1":0,"2":1}});
        assert!(add_fidelity(&mut info, &program, &report, ""));
        assert_eq!(info["verification"]["raw_bytecode"], "passed");
    }

    #[test]
    fn review_contradictory_report_never_grants_strict_cleanup() {
        let program = json!({"protos":{"0":{},"216":{}}});
        let report = json!({"functions_orig":2,"functions_new":2,"identical":1,"reordered":0,"reordered_protos":[],"cosmetic":[216],"differing":[216],"match":{"0":0,"216":216},"semantic_equivalent":[{"prototype":216,"function":216,"proofs":[{"kind":"false-seed-short-circuit","record":0,"compiler_pc":0,"evidence":{"fake":true}}]}],"semantic_unresolved":[]});
        for is_static in [false, true] {
            let mut info = delivery_info("incomplete");
            add_fidelity(&mut info, &program, &report, "");
            let mut text = include_str!("../test/fixtures/delivery_protection.lua").to_owned();
            clean_delivery(
                &mut text,
                &mut info,
                &Options::default(),
                is_static,
                compile_check,
            );
            assert!(
                text.contains("getconstants") && text.contains("verifyEnvironment"),
                "invalid proof stripped protection, strict status {}",
                info["verification"]["raw_bytecode"]
            );
            assert_ne!(info["verification"]["raw_bytecode"], "passed");
        }
    }

    #[test]
    fn review_unknown_witness_and_positions_never_count() {
        let program = json!({"protos":{"0":{},"216":{}}});
        let report = json!({"functions_orig":2,"functions_new":2,"identical":1,"reordered":0,"reordered_protos":[],"cosmetic":[],"differing":[216],"match":{"0":0,"216":216},"semantic_equivalent":[{"prototype":216,"function":216,"proofs":[{"kind":"false-seed-short-circuit","record":98765,"compiler_pc":12345,"evidence":{"unrelated":false}}]}],"semantic_unresolved":[]});
        let mut info = delivery_info("incomplete");
        add_fidelity(&mut info, &program, &report, "");
        assert_ne!(info["verification"]["raw_semantic"], "passed");
    }

    #[test]
    fn bytecode_status_requires_both_complete_function_sets_and_accepted_matches() {
        let program = json!({"protos":{"1":{}}});
        let base = json!({"functions_orig":1,"functions_new":1,"identical":1,"reordered":0,"cosmetic":[],"differing":[],"match":{"1":0}});
        for (field, value, expected) in [
            ("functions_new", json!(2), "incomplete"),
            ("match", json!({"1":null}), "incomplete"),
            ("differing", json!([1]), "differences found"),
            ("match", json!({}), "incomplete"),
            ("match", json!({"2":0}), "incomplete"),
            ("identical", json!(0), "incomplete"),
        ] {
            let mut report = base.clone();
            report[field] = value;
            let mut info = json!({"verification":{"raw_bytecode":"incomplete"}});
            add_fidelity(&mut info, &program, &report, "");
            assert_eq!(
                info["verification"]["raw_bytecode"], expected,
                "field {field}, report {report}"
            );
        }
        let mut info = json!({"verification":{"raw_bytecode":"incomplete"}});
        let report = json!({"functions_orig":0,"functions_new":0,"identical":0,"reordered":0,"cosmetic":[],"differing":[],"match":{}});
        assert!(!add_fidelity(&mut info, &json!({"protos":{}}), &report, ""));
        assert_eq!(info["verification"]["raw_bytecode"], "incomplete");
    }

    #[test]
    fn malformed_permutations_never_pass_layout_validation() {
        let valid = json!({"perm":{"0":[1,2,3,4,5,6,7,8,9,10]}, "fused_perm":{"0":[3,4,5,6,7,8]}, "simple_perm":{"0":[1,3,4,5,6,7,8]}});
        assert!(layout_permutations(&valid).unwrap().is_empty());
        for value in [
            json!([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, null]),
            json!([1, 2, 3, 4, 5, 6, 7, 8, 9]),
            json!([1, 2, 3, 4, 5, 6, 7, 8, 9, 9]),
        ] {
            let mut bad = valid.clone();
            bad["perm"]["0"] = value;
            assert!(
                layout_permutations(&bad).is_err(),
                "accepted malformed layout {}",
                bad["perm"]["0"]
            );
        }
    }
}
