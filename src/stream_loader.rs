//! Unwrap the current Bacon Guard delivery format.
//!
//! The outer file is a packed string stage: five-character groups decode
//! base-85-style (digit = byte-35, or byte-36 above 92) into big-endian
//! words XORed with the top byte of an MSVC LCG stream
//! (`state = state*214013 + 2531011`). The result is a loader script that
//! fetches the real payload from `/api/stream/<id>`: it RSA-OAEP encrypts
//! a fresh session key to the embedded public key, AES-CTR encrypts the
//! request body, and the server answers `BGAES1.<iv>.<tag>.<ct>`.
//!
//! This module replays that exchange statically (no script execution):
//! decode the packed stage, then perform the same OAEP/AES/HMAC exchange
//! and return the decrypted payload source.

use crate::astutil;
use crate::error::{Error, Result};
use base64::{
    engine::general_purpose::{STANDARD, URL_SAFE_NO_PAD},
    Engine as _,
};
use regex::Regex;
use sha2::{Digest, Sha256};
use std::sync::{
    atomic::{AtomicU64, Ordering},
    OnceLock,
};
use std::time::{Duration, SystemTime, UNIX_EPOCH};
use url::Url;

const USER_AGENT: &str = "Roblox/WinInet";
const STREAM_HOSTS: [&str; 2] = [
    "paste-web.baconbossscript.workers.dev",
    "paste-web.baconbossscripts.workers.dev",
];

fn err(code: &str, message: impl Into<String>) -> Error {
    Error::new(code, message)
}

fn contains(haystack: &[u8], needle: &[u8]) -> bool {
    haystack.windows(needle.len()).any(|w| w == needle)
}

fn unix_now() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

// ---------------------------------------------------------------------------
// Packed outer stage
// ---------------------------------------------------------------------------

fn unescape_luau(literal: &str) -> Result<Vec<u8>> {
    let bytes: Vec<u8> = literal
        .chars()
        .map(|c| {
            u8::try_from(c as u32).map_err(|_| err("decode", "packed string is not byte text"))
        })
        .collect::<Result<Vec<u8>>>()?;
    let mut out = Vec::with_capacity(bytes.len());
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] != b'\\' {
            out.push(bytes[i]);
            i += 1;
            continue;
        }
        let Some(&esc) = bytes.get(i + 1) else {
            return Err(err("decode", "packed string ends with a lone backslash"));
        };
        i += 2;
        match esc {
            b'n' => out.push(b'\n'),
            b'r' => out.push(b'\r'),
            b't' => out.push(b'\t'),
            b'a' => out.push(7),
            b'b' => out.push(8),
            b'f' => out.push(12),
            b'v' => out.push(11),
            b'\\' => out.push(b'\\'),
            b'"' => out.push(b'"'),
            b'\'' => out.push(b'\''),
            b'\n' => out.push(b'\n'),
            b'x' => {
                let hex = bytes
                    .get(i..i + 2)
                    .ok_or_else(|| err("decode", "truncated hex escape in packed string"))?;
                let s = std::str::from_utf8(hex)
                    .map_err(|_| err("decode", "invalid hex escape in packed string"))?;
                out.push(
                    u8::from_str_radix(s, 16)
                        .map_err(|_| err("decode", "invalid hex escape in packed string"))?,
                );
                i += 2;
            }
            b'u' => {
                if bytes.get(i) != Some(&b'{') {
                    return Err(err("decode", "invalid unicode escape in packed string"));
                }
                let end = bytes[i..]
                    .iter()
                    .position(|&b| b == b'}')
                    .map(|p| i + p)
                    .ok_or_else(|| err("decode", "unterminated unicode escape"))?;
                let s = std::str::from_utf8(&bytes[i + 1..end])
                    .map_err(|_| err("decode", "invalid unicode escape in packed string"))?;
                let cp = u32::from_str_radix(s, 16)
                    .map_err(|_| err("decode", "invalid unicode escape in packed string"))?;
                let c = char::from_u32(cp)
                    .ok_or_else(|| err("decode", "invalid unicode escape in packed string"))?;
                let mut buf = [0u8; 4];
                out.extend_from_slice(c.encode_utf8(&mut buf).as_bytes());
                i = end + 1;
            }
            b'0'..=b'9' => {
                let start = i - 1;
                let mut value = u32::from(esc - b'0');
                let mut digits = 1;
                while digits < 3 {
                    match bytes.get(i) {
                        Some(&d @ b'0'..=b'9') => {
                            value = value * 10 + u32::from(d - b'0');
                            i += 1;
                            digits += 1;
                        }
                        _ => break,
                    }
                }
                let _ = start;
                out.push(
                    u8::try_from(value).map_err(|_| {
                        err("decode", "decimal escape out of range in packed string")
                    })?,
                );
            }
            _ => return Err(err("decode", "unsupported escape in packed string")),
        }
    }
    Ok(out)
}

/// Decode the packed stage if the source carries it. `Ok` must be trusted
/// only when the surrounding loader markers below also matched; a plain
/// file that merely mentions `214013` will not match the declaration.
fn unpack_packed(data: &[u8]) -> Option<Result<Vec<u8>>> {
    if !contains(data, b"214013") {
        return None;
    }
    static DECL: OnceLock<Regex> = OnceLock::new();
    let decl = DECL.get_or_init(|| {
        Regex::new(
            r#"local\s+([A-Za-z_][A-Za-z0-9_]*(?:\s*,\s*[A-Za-z_][A-Za-z0-9_]*){5})\s*=\s*"((?:\\.|[^"\\])*)"\s*,\s*(\d+)\s*,\s*\{\s*\}\s*,\s*string\.byte\s*,\s*string\.char\s*,\s*bit32\.bxor\s*;"#,
        )
        .unwrap()
    });
    let normalized = astutil::normalize_source(data);
    let text = astutil::latin1(&normalized);
    let cap = decl.captures(&text)?;
    let vars: Vec<&str> = cap[1].split(',').map(str::trim).collect();
    if vars.len() != 6 {
        return None;
    }
    let compact: String = text.chars().filter(|c| !c.is_whitespace()).collect();
    if !compact.contains(&format!("#{},5do", vars[0]))
        || !compact.contains("214013+2531011")
        || !compact.contains("%4294967296")
    {
        return None;
    }
    let sub_re = Regex::new(&format!(
        r"table\.concat\(\s*{}\s*\):sub\(1,(\d+)\)",
        regex::escape(vars[2])
    ))
    .ok()?;
    let Some(sub) = sub_re.captures(&text[cap.get(0).unwrap().end()..]) else {
        return None;
    };
    let Some(want) = sub[1].parse::<usize>().ok().filter(|n| *n > 0) else {
        return None;
    };
    let run = (|| -> Result<Vec<u8>> {
        let seed: u32 = cap[3]
            .parse()
            .map_err(|_| err("decode", "packed seed is not a number"))?;
        let packed = unescape_luau(&cap[2])?;
        if packed.is_empty() || packed.len() % 5 != 0 {
            return Err(err(
                "decode",
                "packed string length is not a multiple of five",
            ));
        }
        let mut state = seed;
        let mut out = Vec::with_capacity(packed.len() / 5 * 4);
        for group in packed.chunks(5) {
            let mut value: u32 = 0;
            for &byte in group {
                let digit = if byte > 92 {
                    i64::from(byte) - 36
                } else {
                    i64::from(byte) - 35
                };
                if !(0..=84).contains(&digit) {
                    return Err(err(
                        "decode",
                        "packed string holds a character outside the alphabet",
                    ));
                }
                value = value.wrapping_mul(85).wrapping_add(digit as u32);
            }
            for shift in [24, 16, 8, 0] {
                state = state.wrapping_mul(214013).wrapping_add(2531011);
                out.push(((value >> shift) & 0xff) as u8 ^ (state >> 24) as u8);
            }
        }
        if out.len() < want {
            return Err(err(
                "decode",
                "packed string decodes shorter than the loader reads",
            ));
        }
        out.truncate(want);
        Ok(out)
    })();
    Some(run)
}

// ---------------------------------------------------------------------------
// Inner stream-loader parameters
// ---------------------------------------------------------------------------

#[derive(Debug)]
pub struct StreamParams {
    pub stream_url: String,
    pub raw_url: Option<String>,
    pub token: String,
    pub token_expiry: Option<u64>,
    pub modulus: Vec<u8>,
}

fn allowed_url(raw: &str, path_prefix: &str) -> Option<Url> {
    let u = Url::parse(raw).ok()?;
    let host = u.host_str()?.trim_end_matches('.').to_ascii_lowercase();
    if u.scheme() != "https"
        || !STREAM_HOSTS.contains(&host.as_str())
        || u.port_or_known_default() != Some(443)
        || !u.username().is_empty()
        || u.password().is_some()
        || !u.path().starts_with(path_prefix)
    {
        return None;
    }
    Some(u)
}

fn stream_params(inner: &str) -> Option<StreamParams> {
    if !inner.contains("BGAES1.") || !inner.contains("/api/stream/") {
        return None;
    }
    static STREAM: OnceLock<Regex> = OnceLock::new();
    static RAW: OnceLock<Regex> = OnceLock::new();
    static BLOB: OnceLock<Regex> = OnceLock::new();
    static TOKEN: OnceLock<Regex> = OnceLock::new();
    let stream_url = STREAM
        .get_or_init(|| Regex::new(r#"https://[A-Za-z0-9.-]+/api/stream/[A-Za-z0-9_-]+"#).unwrap())
        .find(inner)?
        .as_str()
        .to_owned();
    allowed_url(&stream_url, "/api/stream/")?;
    let raw_url = RAW
        .get_or_init(|| Regex::new(r#"https://[A-Za-z0-9.-]+/raw/[A-Za-z0-9_-]+"#).unwrap())
        .find(inner)
        .map(|m| m.as_str().to_owned())
        .filter(|raw| allowed_url(raw, "/raw/").is_some());
    let token_re =
        TOKEN.get_or_init(|| Regex::new(r#""(eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+)""#).unwrap());
    let mut token = None;
    let mut token_expiry = None;
    for cap in token_re.captures_iter(inner) {
        let candidate = &cap[1];
        let Some(claims) = candidate.split('.').next() else {
            continue;
        };
        let Ok(json_bytes) = URL_SAFE_NO_PAD.decode(claims) else {
            continue;
        };
        let Ok(claims) = serde_json::from_slice::<serde_json::Value>(&json_bytes) else {
            continue;
        };
        if claims["i"]
            .as_str()
            .is_some_and(|i| i.starts_with("stream:"))
        {
            token_expiry = claims["e"].as_u64();
            token = Some(candidate.to_owned());
            break;
        }
    }
    let token = token?;
    let blob_re = BLOB.get_or_init(|| {
        Regex::new(
            r#"_b64d\("([^"]+)"\)\)\s*,\s*[A-Za-z_][A-Za-z0-9_]*\(_b64d\("([^"]+)"\)\)\s*,\s*(\d+)"#,
        )
        .unwrap()
    });
    let cap = blob_re.captures(inner)?;
    let modulus = STANDARD.decode(&cap[1]).ok()?;
    let exponent_form = STANDARD.decode(&cap[2]).ok()?;
    let rn0i: u64 = cap[3].parse().ok()?;
    if modulus.len() != 256 || exponent_form.len() != 256 {
        return None;
    }
    // The Lua Montgomery code only works when _RN0I = -N^-1 (mod 2^16).
    let low = u16::from_be_bytes([modulus[254], modulus[255]]) as u64;
    if (low * rn0i) % 65536 != 65535 {
        return None;
    }
    Some(StreamParams {
        stream_url,
        raw_url,
        token,
        token_expiry,
        modulus,
    })
}

/// The inner loader source for a packed file, or the file itself when it
/// already is the inner stream loader.
fn loader_inner(data: &[u8]) -> Option<Result<Vec<u8>>> {
    if let Some(inner) = unpack_packed(data) {
        return Some(inner);
    }
    if contains(data, b"BGAES1.") && contains(data, b"/api/stream/") {
        return Some(Ok(data.to_vec()));
    }
    None
}

/// True when the input is a packed/stream Bacon Guard delivery.
pub fn matches(data: &[u8]) -> bool {
    matches!(
        loader_inner(data),
        Some(Ok(inner)) if stream_params(&astutil::latin1(&inner)).is_some()
    )
}

// ---------------------------------------------------------------------------
// Crypto: SHA-256 HMAC, AES-128-CTR, RSA-OAEP(e=65537)
// ---------------------------------------------------------------------------

fn sha256(data: &[u8]) -> [u8; 32] {
    let mut hasher = Sha256::new();
    hasher.update(data);
    hasher.finalize().into()
}

fn hmac_sha256(key: &[u8], message: &[u8]) -> [u8; 32] {
    let mut block = [0u8; 64];
    if key.len() > 64 {
        block[..32].copy_from_slice(&sha256(key));
    } else {
        block[..key.len()].copy_from_slice(key);
    }
    let mut inner: Vec<u8> = block.iter().map(|b| b ^ 0x36).collect();
    inner.extend_from_slice(message);
    let inner_hash = sha256(&inner);
    let mut outer: Vec<u8> = block.iter().map(|b| b ^ 0x5c).collect();
    outer.extend_from_slice(&inner_hash);
    sha256(&outer)
}

fn mgf1(seed: &[u8], len: usize) -> Vec<u8> {
    let mut out = Vec::with_capacity(len);
    let mut counter: u32 = 0;
    while out.len() < len {
        let mut input = Vec::with_capacity(seed.len() + 4);
        input.extend_from_slice(seed);
        input.extend_from_slice(&counter.to_be_bytes());
        out.extend_from_slice(&sha256(&input));
        counter += 1;
    }
    out.truncate(len);
    out
}

fn gf_mul(mut a: u8, mut b: u8) -> u8 {
    let mut p = 0u8;
    for _ in 0..8 {
        if b & 1 != 0 {
            p ^= a;
        }
        let hi = a & 0x80 != 0;
        a <<= 1;
        if hi {
            a ^= 0x1b;
        }
        b >>= 1;
    }
    p
}

fn sbox() -> &'static [u8; 256] {
    static SBOX: OnceLock<[u8; 256]> = OnceLock::new();
    SBOX.get_or_init(|| {
        let mut table = [0u8; 256];
        table[0] = 0x63;
        for a in 1..=255u8 {
            // a^254 in GF(2^8) via square-and-multiply on the exponent bits.
            let mut result = 1u8;
            let mut base = a;
            let mut e = 254u16;
            while e > 0 {
                if e & 1 != 0 {
                    result = gf_mul(result, base);
                }
                base = gf_mul(base, base);
                e >>= 1;
            }
            let rot = |x: u8, n: u32| x.rotate_left(n);
            table[a as usize] =
                result ^ rot(result, 1) ^ rot(result, 2) ^ rot(result, 3) ^ rot(result, 4) ^ 0x63;
        }
        table
    })
}

fn aes128_encrypt_block(key: &[u8], block: &[u8; 16]) -> [u8; 16] {
    let sbox = sbox();
    const RCON: [u8; 10] = [0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80, 0x1b, 0x36];
    let mut w = [0u8; 176];
    w[..16].copy_from_slice(key);
    for i in 4..44 {
        let mut t = [
            w[(i - 1) * 4],
            w[(i - 1) * 4 + 1],
            w[(i - 1) * 4 + 2],
            w[(i - 1) * 4 + 3],
        ];
        if i % 4 == 0 {
            t = [
                sbox[t[1] as usize] ^ RCON[i / 4 - 1],
                sbox[t[2] as usize],
                sbox[t[3] as usize],
                sbox[t[0] as usize],
            ];
        }
        for j in 0..4 {
            w[i * 4 + j] = w[(i - 4) * 4 + j] ^ t[j];
        }
    }
    let mut state = *block;
    let add_round = |state: &mut [u8; 16], round: usize| {
        for i in 0..16 {
            state[i] ^= w[round * 16 + i];
        }
    };
    add_round(&mut state, 0);
    for round in 1..10 {
        for byte in &mut state {
            *byte = sbox[*byte as usize];
        }
        let old = state;
        for r in 0..4 {
            for c in 0..4 {
                state[c * 4 + r] = old[((c + r) % 4) * 4 + r];
            }
        }
        for c in 0..4 {
            let i = c * 4;
            let a = [state[i], state[i + 1], state[i + 2], state[i + 3]];
            state[i] = gf_mul(a[0], 2) ^ gf_mul(a[1], 3) ^ a[2] ^ a[3];
            state[i + 1] = a[0] ^ gf_mul(a[1], 2) ^ gf_mul(a[2], 3) ^ a[3];
            state[i + 2] = a[0] ^ a[1] ^ gf_mul(a[2], 2) ^ gf_mul(a[3], 3);
            state[i + 3] = gf_mul(a[0], 3) ^ a[1] ^ a[2] ^ gf_mul(a[3], 2);
        }
        add_round(&mut state, round);
    }
    for byte in &mut state {
        *byte = sbox[*byte as usize];
    }
    let old = state;
    for r in 0..4 {
        for c in 0..4 {
            state[c * 4 + r] = old[((c + r) % 4) * 4 + r];
        }
    }
    add_round(&mut state, 10);
    state
}

fn aes_ctr(key: &[u8], iv: &[u8; 16], data: &[u8]) -> Vec<u8> {
    let mut counter = u128::from_be_bytes(*iv);
    let mut out = Vec::with_capacity(data.len());
    for chunk in data.chunks(16) {
        let stream = aes128_encrypt_block(key, &counter.to_be_bytes());
        out.extend(chunk.iter().zip(stream.iter()).map(|(a, b)| a ^ b));
        counter = counter.wrapping_add(1);
    }
    out
}

type Limbs = Vec<u32>; // little-endian base 2^32

fn limbs_from_be(bytes: &[u8]) -> Limbs {
    let mut limbs = vec![0u32; bytes.len().div_ceil(4).max(1)];
    for (i, &byte) in bytes.iter().rev().enumerate() {
        limbs[i / 4] |= u32::from(byte) << (8 * (i % 4));
    }
    limbs
}

fn limbs_to_be(limbs: &Limbs, len: usize) -> Vec<u8> {
    let mut out = vec![0u8; len];
    for i in 0..len {
        let limb = limbs.get(i / 4).copied().unwrap_or(0);
        out[len - 1 - i] = (limb >> (8 * (i % 4))) as u8;
    }
    out
}

fn limbs_cmp(a: &Limbs, b: &Limbs) -> std::cmp::Ordering {
    for i in (0..a.len().max(b.len())).rev() {
        let x = a.get(i).copied().unwrap_or(0);
        let y = b.get(i).copied().unwrap_or(0);
        match x.cmp(&y) {
            std::cmp::Ordering::Equal => continue,
            other => return other,
        }
    }
    std::cmp::Ordering::Equal
}

fn limbs_sub(a: &mut Limbs, b: &Limbs) {
    let mut borrow = 0i64;
    for i in 0..a.len() {
        let diff = i64::from(a[i]) - borrow - i64::from(b.get(i).copied().unwrap_or(0));
        if diff < 0 {
            a[i] = (diff + (1i64 << 32)) as u32;
            borrow = 1;
        } else {
            a[i] = diff as u32;
            borrow = 0;
        }
    }
}

fn mod_mul(a: &Limbs, b: &Limbs, modulus: &Limbs) -> Limbs {
    let n = modulus.len();
    let mut product = vec![0u32; 2 * n];
    for (i, &x) in a.iter().enumerate().take(n) {
        let mut carry = 0u64;
        for (j, &y) in b.iter().enumerate().take(n) {
            let slot = &mut product[i + j];
            let total = u64::from(*slot) + u64::from(x) * u64::from(y) + carry;
            *slot = total as u32;
            carry = total >> 32;
        }
        let mut slot = i + n;
        while carry > 0 && slot < product.len() {
            let total = u64::from(product[slot]) + carry;
            product[slot] = total as u32;
            carry = total >> 32;
            slot += 1;
        }
    }
    // Bit-wise reduction; the remainder stays below the modulus, so each
    // step needs at most one subtraction. It needs one spare limb because
    // shifting a full-width remainder left by one bit can overflow `n`.
    let mut rem = vec![0u32; n + 1];
    for bit in (0..(2 * n * 32)).rev() {
        let mut carry = 0u32;
        for limb in &mut rem {
            let next = (*limb << 1) | carry;
            carry = *limb >> 31;
            *limb = next;
        }
        if (product[bit / 32] >> (bit % 32)) & 1 == 1 {
            rem[0] |= 1;
        }
        if limbs_cmp(&rem, modulus) != std::cmp::Ordering::Less {
            limbs_sub(&mut rem, modulus);
        }
    }
    rem.truncate(n);
    rem
}

/// RSA public operation with e=65537, big-endian byte strings.
fn rsa_public(message: &[u8], modulus_bytes: &[u8]) -> Vec<u8> {
    let modulus = limbs_from_be(modulus_bytes);
    let m = limbs_from_be(message);
    let mut result = m.clone();
    for _ in 0..16 {
        result = mod_mul(&result, &result, &modulus);
    }
    result = mod_mul(&result, &m, &modulus);
    limbs_to_be(&result, modulus_bytes.len())
}

fn rsa_oaep_encrypt(message: &[u8], seed: &[u8], modulus: &[u8]) -> Result<Vec<u8>> {
    let k = modulus.len();
    if seed.len() != 32 || message.len() + 66 > k {
        return Err(err("decode", "message does not fit the stream RSA key"));
    }
    let lhash = sha256(b"");
    let mut db = Vec::with_capacity(k - 33);
    db.extend_from_slice(&lhash);
    db.resize(db.len() + (k - message.len() - 66), 0);
    db.push(1);
    db.extend_from_slice(message);
    let mask = mgf1(seed, k - 33);
    let masked_db: Vec<u8> = db.iter().zip(&mask).map(|(a, b)| a ^ b).collect();
    let seed_mask = mgf1(&masked_db, 32);
    let masked_seed: Vec<u8> = seed.iter().zip(&seed_mask).map(|(a, b)| a ^ b).collect();
    let mut em = Vec::with_capacity(k);
    em.push(0);
    em.extend_from_slice(&masked_seed);
    em.extend_from_slice(&masked_db);
    Ok(rsa_public(&em, modulus))
}

fn hex_encode(bytes: &[u8]) -> String {
    bytes.iter().map(|b| format!("{b:02x}")).collect()
}

fn hex_decode(text: &str) -> Option<Vec<u8>> {
    if text.len() % 2 != 0 {
        return None;
    }
    (0..text.len())
        .step_by(2)
        .map(|i| u8::from_str_radix(&text[i..i + 2], 16).ok())
        .collect()
}

static RANDOM_COUNTER: AtomicU64 = AtomicU64::new(0);

fn random_bytes(label: &[u8], len: usize) -> Vec<u8> {
    // Only protects this one exchange: the server encrypts its answer to
    // the key we generate here, so time/pid/counter entropy is enough.
    let mut out = Vec::with_capacity(len);
    let mut counter = RANDOM_COUNTER.fetch_add(1, Ordering::SeqCst);
    while out.len() < len {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or(0);
        let mut input = Vec::with_capacity(label.len() + 24);
        input.extend_from_slice(label);
        input.extend_from_slice(&nanos.to_le_bytes());
        input.extend_from_slice(&std::process::id().to_le_bytes());
        input.extend_from_slice(&counter.to_le_bytes());
        out.extend_from_slice(&sha256(&input));
        counter += 1;
    }
    out.truncate(len);
    out
}

// ---------------------------------------------------------------------------
// HTTP exchange (blocking; the engine entry points are synchronous)
// ---------------------------------------------------------------------------

fn http_client(timeout: Duration) -> Result<reqwest::blocking::Client> {
    reqwest::blocking::Client::builder()
        .use_native_tls()
        .timeout(timeout)
        .user_agent(USER_AGENT)
        .build()
        .map_err(|e| err("loader", format!("could not start the stream client: {e}")))
}

/// The paste server answers reqwest clients from datacenter addresses with
/// an anti-dump stub, but accepts the system curl client (verified from a
/// GitHub Actions runner). Prefer curl for paste hosts; fall back to
/// reqwest only when no curl binary exists.
fn curl_request(
    post: bool,
    url: &str,
    body: Option<&[u8]>,
    timeout: Duration,
    max: usize,
) -> Option<Result<(u16, String)>> {
    use std::io::Write;
    use std::process::{Command, Stdio};
    let program = if cfg!(windows) { "curl.exe" } else { "curl" };
    let mut cmd = Command::new(program);
    cmd.args([
        "-s",
        "--max-time",
        &timeout.as_secs().max(1).to_string(),
        "--max-filesize",
        &max.to_string(),
        "-A",
        "Delta",
        "-H",
        "Accept: */*",
        "-H",
        "Cache-Control: no-cache",
    ]);
    if post {
        cmd.args(["-H", "Content-Type: application/json", "--data-binary", "@-"]);
    }
    cmd.args(["-w", "\n%{http_code}", url])
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .stdin(if post { Stdio::piped() } else { Stdio::null() });
    let mut child = match cmd.spawn() {
        Ok(child) => child,
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => return None,
        Err(e) => {
            return Some(Err(err(
                "loader",
                format!("could not reach the paste server: {e}"),
            )))
        }
    };
    if let Some(bytes) = body {
        if let Some(mut stdin) = child.stdin.take() {
            if stdin.write_all(bytes).is_err() {
                let _ = child.kill();
                return Some(Err(err(
                    "loader",
                    "could not send the stream request",
                )));
            }
        }
    }
    let out = match child.wait_with_output() {
        Ok(out) => out,
        Err(e) => {
            return Some(Err(err(
                "loader",
                format!("could not reach the paste server: {e}"),
            )))
        }
    };
    if out.status.code() == Some(63) {
        return Some(Err(err("too_big", "the paste server answer exceeds the limit")));
    }
    let text = String::from_utf8_lossy(&out.stdout).into_owned();
    let Some(at) = text.rfind('\n') else {
        return Some(Err(err("loader", "the paste server answer was malformed")));
    };
    let Ok(status) = text[at + 1..].trim().parse::<u16>() else {
        return Some(Err(err("loader", "the paste server answer was malformed")));
    };
    if text.len() - (at + 1) > max + 4 {
        return Some(Err(err("too_big", "the paste server answer exceeds the limit")));
    }
    Some(Ok((status, text[..at].to_owned())))
}

fn paste_request(
    post: bool,
    url: &str,
    body: Option<&[u8]>,
    timeout: Duration,
    max: usize,
) -> Result<(u16, String)> {
    if let Some(result) = curl_request(post, url, body, timeout, max) {
        return result;
    }
    let client = http_client(timeout)?;
    let response = if post {
        client
            .post(url)
            .header("Accept", "*/*")
            .header("Content-Type", "application/json")
            .body(body.unwrap_or_default().to_vec())
            .send()
    } else {
        client.get(url).header("Accept", "*/*").send()
    }
    .map_err(|e| err("loader", format!("could not reach the paste server: {e}")))?;
    let status = response.status().as_u16();
    Ok((status, read_capped(response, max)?))
}

/// Fetch a raw paste through curl when the URL is on a known paste host.
/// Returns `None` for any other URL so callers keep their normal fetch path.
pub fn fetch_paste_raw(url: &str, max: usize, timeout: Duration) -> Option<Result<Vec<u8>>> {
    let parsed = allowed_url(url, "/raw/")?;
    Some(
        paste_request(false, parsed.as_str(), None, timeout, max).and_then(|(status, body)| {
            if status == 200 {
                Ok(body.into_bytes())
            } else {
                Err(err(
                    "loader",
                    format!("the paste server answered HTTP {status}"),
                ))
            }
        }),
    )
}

fn read_capped(response: reqwest::blocking::Response, max: usize) -> Result<String> {
    if response.content_length().is_some_and(|n| n > max as u64) {
        return Err(err("too_big", "the stream server answer exceeds the limit"));
    }
    let bytes = response.bytes().map_err(|e| {
        err(
            "loader",
            format!("could not read the stream server answer: {e}"),
        )
    })?;
    if bytes.len() > max {
        return Err(err("too_big", "the stream server answer exceeds the limit"));
    }
    Ok(String::from_utf8_lossy(&bytes).into_owned())
}

fn exchange(params: &StreamParams, max_bytes: usize, timeout: Duration) -> Result<Vec<u8>> {
    let url = allowed_url(&params.stream_url, "/api/stream/").ok_or_else(|| {
        err(
            "unsupported",
            "stream URL is not on a known Bacon Guard host",
        )
    })?;
    let paste_id = url
        .path()
        .trim_end_matches('/')
        .rsplit('/')
        .next()
        .unwrap_or("")
        .to_owned();
    if paste_id.is_empty() {
        return Err(err("loader", "stream URL has no paste id"));
    }
    let session = random_bytes(b"stream-session", 32);
    let seed = random_bytes(b"stream-seed", 32);
    let iv_vec = random_bytes(b"stream-iv", 16);
    let mut iv = [0u8; 16];
    iv.copy_from_slice(&iv_vec);
    let ek = rsa_oaep_encrypt(&session, &seed, &params.modulus)?;
    let plain = serde_json::json!({"id": paste_id, "ts": unix_now()}).to_string();
    let ct = aes_ctr(&session[..16], &iv, plain.as_bytes());
    let mut tagged = Vec::with_capacity(16 + ct.len());
    tagged.extend_from_slice(&iv);
    tagged.extend_from_slice(&ct);
    let tag = hmac_sha256(&session[16..], &tagged);
    let body = serde_json::json!({
        "v": 1,
        "k": params.token,
        "ek": STANDARD.encode(&ek),
        "iv": hex_encode(&iv),
        "tag": hex_encode(&tag),
        "ct": STANDARD.encode(&ct),
    })
    .to_string();
    let max_response = max_bytes.saturating_mul(2).saturating_add(1_000_000);
    let (status, text) =
        paste_request(true, url.as_str(), Some(body.as_bytes()), timeout, max_response)?;
    if status != 200 {
        let detail: String = crate::messages::scrub(text.trim())
            .chars()
            .take(160)
            .collect();
        return Err(err(
            "loader",
            format!("the stream server answered HTTP {status}: {detail}"),
        ));
    }
    let Some(rest) = text.trim().strip_prefix("BGAES1.") else {
        return Err(err(
            "loader",
            "the stream server did not return an encrypted payload",
        ));
    };
    let parts: Vec<&str> = rest.splitn(3, '.').collect();
    if parts.len() != 3 {
        return Err(err("decode", "encrypted stream payload is malformed"));
    }
    let resp_iv = hex_decode(parts[0]).ok_or_else(|| err("decode", "stream IV is malformed"))?;
    let resp_tag = hex_decode(parts[1]).ok_or_else(|| err("decode", "stream tag is malformed"))?;
    let resp_ct = STANDARD
        .decode(parts[2])
        .map_err(|_| err("decode", "stream ciphertext is malformed"))?;
    if resp_iv.len() != 16 || resp_tag.len() != 32 {
        return Err(err(
            "decode",
            "encrypted stream payload has the wrong shape",
        ));
    }
    let mut tagged = Vec::with_capacity(16 + resp_ct.len());
    tagged.extend_from_slice(&resp_iv);
    tagged.extend_from_slice(&resp_ct);
    let calc = hmac_sha256(&session[16..], &tagged);
    if calc.as_slice() != resp_tag.as_slice() {
        return Err(err("decode", "stream payload authentication failed"));
    }
    let mut resp_iv_arr = [0u8; 16];
    resp_iv_arr.copy_from_slice(&resp_iv);
    let plain = aes_ctr(&session[..16], &resp_iv_arr, &resp_ct);
    if plain.len() > max_bytes {
        return Err(err("too_big", "the stream payload exceeds the size limit"));
    }
    if plain.iter().all(|b| matches!(b, b'\t'..=b'\r' | b' ')) {
        return Err(err("loader", "the stream payload is empty"));
    }
    Ok(plain)
}

fn fetch_inner(raw_url: &str, max_response: usize, timeout: Duration) -> Result<StreamParams> {
    let url = allowed_url(raw_url, "/raw/")
        .ok_or_else(|| err("unsupported", "raw URL is not on a known Bacon Guard host"))?;
    let (status, text) = paste_request(false, url.as_str(), None, timeout, max_response)?;
    if status != 200 {
        return Err(err(
            "loader",
            format!("the loader server answered HTTP {status}"),
        ));
    }
    let inner = unpack_packed(text.as_bytes())
        .ok_or_else(|| err("unsupported", "the re-fetched loader has no packed stage"))??;
    stream_params(&astutil::latin1(&inner)).ok_or_else(|| {
        err(
            "unsupported",
            "the re-fetched loader has no stream parameters",
        )
    })
}

/// Resolve a packed/stream delivery to its payload source. Tokens minted
/// into a saved file expire within about a minute, so when the embedded
/// token is stale the loader is re-fetched from its own raw URL first.
pub fn resolve(data: &[u8], max_bytes: usize, timeout: Duration) -> Result<Vec<u8>> {
    let inner = loader_inner(data)
        .ok_or_else(|| err("unsupported", "not a packed Bacon Guard stream loader"))??;
    let params = stream_params(&astutil::latin1(&inner)).ok_or_else(|| {
        err(
            "unsupported",
            "the stream loader parameters are not recognized",
        )
    })?;
    let fresh = params.token_expiry.is_some_and(|e| e > unix_now() + 15);
    let mut first_error: Option<Error> = None;
    if fresh || params.raw_url.is_none() {
        match exchange(&params, max_bytes, timeout) {
            Ok(payload) => return Ok(payload),
            Err(e) => first_error = Some(e),
        }
    }
    if let Some(raw_url) = &params.raw_url {
        let max_response = max_bytes.saturating_mul(2).saturating_add(1_000_000);
        let fresh_params = fetch_inner(raw_url, max_response, timeout)?;
        return exchange(&fresh_params, max_bytes, timeout);
    }
    Err(first_error.unwrap_or_else(|| err("loader", "the stream token has expired")))
}

#[cfg(test)]
mod tests {
    use super::*;

    const MOD_B64: &str = "pcnSqXY3IRAyIE3KqmeOyNy4UvpRSONdEyK5Tn14zkcpFWNifaDZ/q0VINKYlX/7s9nCoryMqR5LsMiR0CILE/E6ja1RC/8haIKdBLmOltp06PvjSO4SL4nodmLxQ/scElSr8S/L8q3C8yTPyVID2ETR0qV9Bd+BPt7CwVHxgZ1/8UQFyVVfYmRrSGJ9tH7XJ4V4AQ2uxXVET5xV+NRdZJbJLmXCoWkeE4tbThkL+9QsUnHQn+9zfIWYsXFUAnNJnd4YP2TjPKnUFM4gyWUAQ+ueTzL65+cKnYNR0kU8OjjxmT7XQzqyY3s1kHVEdnBg++TTt6H1xkSGe1bxhTrCvQ==";
    const EXP_B64: &str = "QG/ftVodd2TIq7sEou0oDTpGimjZdVY5As1Sq0jich+VttRwamYX211IE+TYASfS7FPTfM4tR6Fgllft5RBfXk/IcPmFLWCaBH7dIqMwPIWt37ie+H/1CnUCboP9ghQinQIhB4aOUOAchHG0wHo4vm140whTFFb22bCWIq0aWdkSOfyGb2R5Lmkp7t8+VTCnF+QepUXfDwI7XoA4sGHQ+x5SEN5FlHM6dWSukKcLXBSdEraO7igCK1rx4QPYosFS5LgAv2Lw1PR2oPNot1H+OOLzedgZmRR4VoQHaGM5p4HikwkPz/SJ8duzeDDxr6lGHzQyimnZ+y8iJqPBlqt/YA==";
    const EK_B64: &str = "ktxPIVGRwD1AAGYlT9PPrBSF6TZ5lu+N/WGtn3pmC8kZZhdLsfUR7SLOiPk7hJacrGglwaYQYvn4BRkcQeonsrY/W7RU5fylhSPM6zlI9d0aBiAtxEeJOllwWmEKiptKaUdQpbis3VzvyldUX6jVYR7ndahaKOBVkUSmnQRV19UxbCRKPFmrLegqwBshHucMA1HwzZ4LgBNNCo345VDr/V0WlCa8naCmu84ND44RcrLNn/jambhlOgFIcOlllwvINfuNFtazJ5BbsSlea9M4bxqQamuizVEncxYLqBky2mkJ0FoV2VRosLn4rAFT0L1Qsf+IZytXRmZHD1BlGH1dQg==";
    const RN0I: u64 = 14187;

    #[test]
    fn aes128_matches_fips197_vector() {
        let key: Vec<u8> = (0..16u8).collect();
        let block: [u8; 16] = [
            0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xaa, 0xbb, 0xcc, 0xdd,
            0xee, 0xff,
        ];
        assert_eq!(
            hex_encode(&aes128_encrypt_block(&key, &block)),
            "69c4e0d86a7b0430d8cdb78070b4c55a"
        );
    }

    #[test]
    fn aes_ctr_matches_reference_vector() {
        let key: Vec<u8> = (0..16u8).collect();
        let iv_vec: Vec<u8> = (16..32u8).collect();
        let mut iv = [0u8; 16];
        iv.copy_from_slice(&iv_vec);
        assert_eq!(
            hex_encode(&aes_ctr(&key, &iv, b"hello stream world!!")),
            "6f9b83188ef5701ae26b8f7caee3fde1fea6e425"
        );
    }

    #[test]
    fn hmac_matches_rfc4231_case1() {
        assert_eq!(
            hex_encode(&hmac_sha256(&[0x0bu8; 20], b"Hi There")),
            "b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7"
        );
    }

    #[test]
    fn rsa_public_matches_small_vector() {
        // 65^65537 mod 3233 = 2790 = 0x0AE6
        assert_eq!(rsa_public(&[65], &[0x0c, 0xa1]), vec![0x0a, 0xe6]);
    }

    #[test]
    fn oaep_matches_reference_vector() {
        let modulus = STANDARD.decode(MOD_B64).unwrap();
        let session: Vec<u8> = (32..64u8).collect();
        let seed: Vec<u8> = (0..32u8).collect();
        let ek = rsa_oaep_encrypt(&session, &seed, &modulus).unwrap();
        assert_eq!(STANDARD.encode(&ek), EK_B64);
    }

    fn pack_for_test(inner: &[u8], seed: u32) -> String {
        assert_eq!(inner.len() % 4, 0);
        let mut state = seed;
        let mut cipher = Vec::new();
        for chunk in inner.chunks(4) {
            let value = u32::from_be_bytes(chunk.try_into().unwrap());
            for shift in [24, 16, 8, 0] {
                state = state.wrapping_mul(214013).wrapping_add(2531011);
                cipher.push(((value >> shift) & 0xff) as u8 ^ (state >> 24) as u8);
            }
        }
        let mut packed = String::new();
        for group in cipher.chunks(4) {
            let mut bytes = [0u8; 4];
            bytes[..group.len()].copy_from_slice(group);
            let mut value = u32::from_be_bytes(bytes);
            let mut digits = [0u8; 5];
            for i in (0..5).rev() {
                digits[i] = (value % 85) as u8;
                value /= 85;
            }
            for d in digits {
                let c = if d + 35 > 92 { d + 36 } else { d + 35 };
                packed.push(char::from(c));
            }
        }
        format!(
            "--[=[ Protected by Bacon Guard ]=]\nlocal S,X,T,By,Cs,Bx=\"{packed}\",{seed},{{}},string.byte,string.char,bit32.bxor;for A5=1,#S,5 do local jxY=0;for oc=0,4 do local Lj=By(S,A5+oc);jxY=jxY*85+(Lj>92 and Lj-36 or Lj-35) end;for oc=24,0,-8 do X=(X*214013+2531011)%4294967296;T[#T+1]=Cs(Bx(bit32.band(bit32.rshift(jxY,oc),255),bit32.rshift(X,24))) end end\nlocal f=(loadstring or load)(table.concat(T):sub(1,{len}),\"@BG\");return f and f(...)\n",
            len = inner.len()
        )
    }

    #[test]
    fn packed_stage_roundtrips() {
        let inner = b"local answer=42\n-- stream loader stub!!\n";
        assert_eq!(inner.len() % 4, 0);
        let outer = pack_for_test(inner, 305_419_896);
        let decoded = unpack_packed(outer.as_bytes()).unwrap().unwrap();
        assert_eq!(decoded, inner);
    }

    #[test]
    fn stream_params_parse_reference_loader_shape() {
        let claims = URL_SAFE_NO_PAD
            .encode(br#"{"i":"stream:ABCDEFGHIJ","h":"00","e":9999999999,"n":"00"}"#);
        let inner = format!(
            "local su=\"https://paste-web.baconbossscripts.workers.dev/api/stream/ABCDEFGHIJ\"\nlocal ru=\"https://paste-web.baconbossscript.workers.dev/raw/ABCDEFGHIJ\"\nlocal st=\"{claims}.sig\"\n-- BGAES1. prefix check\nlocal _RN,_RR2,_RN0I=_b2l(_b64d(\"{MOD_B64}\")),_b2l(_b64d(\"{EXP_B64}\")),{RN0I}\n"
        );
        let params = stream_params(&inner).unwrap();
        assert!(params.stream_url.ends_with("/api/stream/ABCDEFGHIJ"));
        assert_eq!(
            params.raw_url.as_deref(),
            Some("https://paste-web.baconbossscript.workers.dev/raw/ABCDEFGHIJ")
        );
        assert_eq!(params.token_expiry, Some(9999999999));
        assert_eq!(params.modulus.len(), 256);
    }
}
