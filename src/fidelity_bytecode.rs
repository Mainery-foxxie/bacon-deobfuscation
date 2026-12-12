//! Read compiler prototype identities without loading or executing the bytecode.
// Format: Luau BytecodeBuilder::writeFunction and VM/src/lvmload.cpp, bytecode v14.

#[derive(Debug)]
pub struct Prototype {
    pub maxstacksize: u8,
    pub np: u8,
    pub nup: u8,
    pub va: bool,
    pub flags: u8,
    pub code: Vec<u32>,
    pub kids: Vec<usize>,
    pub closure_constants: Vec<(usize, usize)>,
}

#[derive(Debug)]
pub struct Chunk {
    pub main: usize,
    pub protos: Vec<Prototype>,
}

struct Reader<'a>(&'a [u8]);
type Result<T> = std::result::Result<T, &'static str>;

impl<'a> Reader<'a> {
    fn take(&mut self, n: usize) -> Result<&'a [u8]> {
        let bytes = self.0.get(..n).ok_or("truncated compiler bytecode")?;
        self.0 = &self.0[n..];
        Ok(bytes)
    }

    fn byte(&mut self) -> Result<u8> {
        Ok(self.take(1)?[0])
    }

    fn varint(&mut self) -> Result<u64> {
        let mut n = 0;
        for shift in (0..70).step_by(7) {
            let b = self.byte()?;
            if shift == 63 && b > 1 {
                return Err("compiler bytecode varint overflow");
            }
            n |= u64::from(b & 127) << shift;
            if b & 128 == 0 {
                return Ok(n);
            }
        }
        Err("compiler bytecode varint overflow")
    }

    fn index(&mut self, bound: usize) -> Result<usize> {
        let n = usize::try_from(self.varint()?).map_err(|_| "compiler bytecode index overflow")?;
        (n < bound)
            .then_some(n)
            .ok_or("compiler bytecode index out of bounds")
    }

    fn count(&mut self) -> Result<usize> {
        let n = usize::try_from(self.varint()?).map_err(|_| "compiler bytecode count overflow")?;
        (n <= self.0.len())
            .then_some(n)
            .ok_or("truncated compiler bytecode count")
    }
}

pub fn parse(bytes: &[u8]) -> Result<Chunk> {
    let mut r = Reader(bytes);
    // shortcut: v14/type v3 with -g0 only; add a version only against its official format.
    if r.byte()? != 14 || r.byte()? != 3 {
        return Err("unsupported compiler bytecode or type version (expected 14/3)");
    }
    let strings = r.count()?;
    for _ in 0..strings {
        let len = r.count()?;
        r.take(len)?;
    }
    let mut userdata = [false; 32];
    loop {
        let tag = r.byte()?;
        if tag == 0 {
            break;
        }
        let seen = userdata
            .get_mut(usize::from(tag - 1))
            .ok_or("invalid compiler userdata type")?;
        if std::mem::replace(seen, true) || r.index(strings + 1)? == 0 {
            return Err("invalid compiler userdata name");
        }
    }
    let count = r.count()?;
    if count == 0 {
        return Err("compiler bytecode has no prototypes");
    }
    let mut protos = Vec::new();
    for id in 0..count {
        let size = r.count()?;
        let mut p = Reader(r.take(size)?);
        let (maxstacksize, np, nup, va, flags) =
            (p.byte()?, p.byte()?, p.byte()?, p.byte()?, p.byte()?);
        if np > maxstacksize || nup > 200 || va > 1 || flags & !31 != 0 {
            return Err("invalid compiler prototype header");
        }
        let typesize = p.count()?;
        p.take(typesize)?;
        let words = p.count()?;
        let code = p
            .take(words.checked_mul(4).ok_or("compiler code size overflow")?)?
            .chunks_exact(4)
            .map(|w| u32::from_le_bytes(w.try_into().unwrap()))
            .collect();
        let constants = p.count()?;
        let mut closure_constants = Vec::new();
        for k in 0..constants {
            match p.byte()? {
                0 => {} // nil
                1 => {
                    if p.byte()? > 1 {
                        return Err("invalid compiler boolean constant");
                    }
                }
                2 => {
                    p.take(8)?;
                } // number
                3 => {
                    if p.index(strings + 1)? == 0 {
                        return Err("invalid compiler string constant");
                    }
                }
                4 => {
                    p.take(4)?;
                } // import
                tag @ (5 | 8) => {
                    let keys = p.count()?;
                    for _ in 0..keys {
                        p.index(constants)?;
                        if tag == 8 {
                            let value = i32::from_le_bytes(p.take(4)?.try_into().unwrap());
                            if value >= 0 && value as usize >= constants {
                                return Err("invalid compiler table constant");
                            }
                        }
                    }
                }
                6 => closure_constants.push((k, p.index(id)?)),
                7 => {
                    p.take(16)?;
                } // vector
                9 => {
                    let negative = p.byte()?;
                    let magnitude = p.varint()?;
                    if negative > 1 || magnitude > i64::MAX as u64 + u64::from(negative) {
                        return Err("invalid compiler integer constant");
                    }
                }
                11 => {
                    p.take(32)?;
                } // double vector
                _ => return Err("unsupported compiler constant kind"),
            }
        }
        let children = p.count()?;
        let kids = (0..children).map(|_| p.index(id)).collect::<Result<_>>()?;
        p.varint()?; // line defined
        p.index(strings + 1)?; // optional debug name
        if p.byte()? != 0 || p.byte()? != 0 {
            return Err("compiler identity metadata requires -g0");
        }
        let feedback = p.count()?;
        for _ in 0..feedback {
            if p.byte()? != 0 {
                return Err("unsupported compiler feedback slot kind");
            }
            p.index(words)?;
        }
        if flags & 8 != 0 {
            p.varint()?;
        }
        if !p.0.is_empty() {
            return Err("unexpected compiler prototype trailing data");
        }
        protos.push(Prototype {
            maxstacksize,
            np,
            nup,
            va: va != 0,
            flags,
            code,
            kids,
            closure_constants,
        });
    }
    let main = r.index(count)?;
    if !r.0.is_empty() {
        return Err("unexpected compiler bytecode trailing data");
    }
    Ok(Chunk { main, protos })
}

#[cfg(test)]
mod tests {
    use super::*;

    // Compiled from the self-authored make(value)/varargs fixture, -O1 -g0 -t0.
    fn fixture() -> Vec<u8> {
        "0e 03 00 00 04 16 01 00 01 00 00 00 02 09 00 00 00 16 00 02 00 00 00 02 00 00 00 00 1c 02 01 00 00 08 00 03 13 01 00 00 46 00 00 00 16 01 02 00 00 01 00 01 00 00 00 00 0a 22 05 02 00 01 00 00 05 41 02 00 00 06 02 00 00 06 03 01 00 3f 04 00 00 16 02 00 00 00 00 07 00 00 00 00 29 03 00 00 01 0a 00 05 41 00 00 00 40 00 00 00 06 01 00 00 40 02 01 00 16 01 03 00 02 06 01 06 02 02 01 02 01 00 00 00 00 14 03"
            .split_whitespace().map(|s| u8::from_str_radix(s, 16).unwrap()).collect()
    }

    #[test]
    fn fidelity_binary_metadata_identifies_real_compiler_children_and_signatures() {
        let chunk = parse(&fixture()).unwrap();
        assert_eq!(chunk.main, 3);
        assert_eq!(chunk.protos.len(), 4);
        assert_eq!(chunk.protos[1].kids, [0]);
        assert_eq!(chunk.protos[3].closure_constants, [(0, 1), (1, 2)]);
        assert_eq!((chunk.protos[2].np, chunk.protos[2].va), (2, true));
        assert_eq!(chunk.protos[0].nup, 1);
    }

    #[test]
    fn fidelity_binary_metadata_rejects_truncation_and_unknown_formats() {
        let mut bytes = fixture();
        for end in 0..bytes.len() {
            assert!(parse(&bytes[..end]).is_err(), "prefix {end}");
        }
        bytes.push(0);
        assert!(parse(&bytes).is_err());
        bytes[0] = 15;
        assert!(parse(&bytes).is_err());
        let mut reader = Reader(&[255; 10]);
        assert!(reader.varint().is_err());
    }

    #[test]
    fn fidelity_binary_metadata_rejects_unbound_closure_constants() {
        let mut bytes = fixture();
        let pos = bytes
            .windows(8)
            .position(|b| b == [2, 6, 1, 6, 2, 2, 1, 2])
            .unwrap();
        bytes[pos + 2] = 99;
        assert!(parse(&bytes).is_err());
    }
}
