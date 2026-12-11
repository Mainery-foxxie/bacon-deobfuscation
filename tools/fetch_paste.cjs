// Capture the reviewed paste delivery protocol as data; never evaluate downloaded Lua.
const fs = require('node:fs');
const path = require('node:path');
const cp = require('node:child_process');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
const USER_AGENT = 'Delta';
const RAW_HOST = 'paste-web.baconbossscript.workers.dev';
const STREAM_HOST = 'paste-web.baconbossscripts.workers.dev';
const CRYPTO_HASH = '694aef563c8d4934b06fb86623188babd8e4772c98e732cb62d5c3759512e964';
const sha = data => crypto.createHash('sha256').update(data).digest('hex');
const mac = (key, data) => crypto.createHmac('sha256', key).update(data).digest();

function aes(key, iv, data) {
    const cipher = crypto.createCipheriv('aes-128-ctr', key, iv);
    return Buffer.concat([cipher.update(data), cipher.final()]);
}

function unpack(data) {
    const source = data.toString('utf8');
    const matches = [...source.matchAll(/local (\w+),(\w+),(\w+),(\w+),(\w+),(\w+)="([^"\\\r\n]*)",(\d+),\{\},string\.byte,string\.char,bit32\.bxor;/g)];
    assert.equal(matches.length, 1, 'unrecognized or ambiguous ASCII85 envelope');
    const m = matches[0], tail = source.slice(m.index + m[0].length);
    assert(tail.includes(`${m[2]}=(${m[2]}*214013+2531011)%4294967296`), 'LCG profile changed');
    assert(/\((\w+)>92 and \1-36 or \1-35\)/.test(tail), 'ASCII85 alphabet changed');
    const lengths = [...tail.matchAll(new RegExp(`table\\.concat\\(${m[3]}\\):sub\\(1,(\\d+)\\)`, 'g'))];
    assert.equal(lengths.length, 1, 'missing envelope length');
    const blob = m[7], seed = Number(m[8]), length = Number(lengths[0][1]);
    assert(Number.isInteger(seed) && seed >= 0 && seed <= 0xffffffff, 'invalid seed');
    assert.equal(blob.length % 5, 0, 'truncated ASCII85 word');
    const out = Buffer.alloc(blob.length / 5 * 4);
    assert(length > 0 && out.length - length >= 0 && out.length - length < 4, 'invalid envelope length');
    let state = seed;
    for (let i = 0; i < blob.length; i += 5) {
        let word = 0;
        for (const ch of blob.slice(i, i + 5)) {
            const c = ch.charCodeAt(0), digit = c - (c > 92 ? 36 : 35);
            assert(digit >= 0 && digit < 85, 'invalid ASCII85 digit');
            word = word * 85 + digit;
        }
        assert(word <= 0xffffffff, 'ASCII85 word overflow');
        for (let j = 0; j < 4; j++) {
            state = (state * 214013 + 2531011) % 4294967296;
            out[i / 5 * 4 + j] = ((word >>> (24 - j * 8)) & 255) ^ (state >>> 24);
        }
    }
    return out.subarray(0, length);
}

function delivery(data, slug) {
    assert(/^[A-Za-z0-9_-]{1,100}$/.test(slug), 'invalid sample id');
    const source = data.toString('utf8');
    const start = source.indexOf('local _sb,'), end = source.indexOf('local _rc=0;');
    assert(start >= 0 && end > start, 'unrecognized crypto block');
    assert.equal(sha(Buffer.from(source.slice(start, end))), CRYPTO_HASH, 'delivery crypto changed; review required');
    const literal = name => {
        const all = [...source.matchAll(new RegExp(`local ${name}="([^"\\\\\\r\\n]+)"`, 'g'))];
        assert.equal(all.length, 1, `missing or ambiguous ${name}`);
        return all[0][1];
    };
    const stream = literal('su'), token = literal('st');
    assert.equal(stream, `https://${STREAM_HOST}/api/stream/${slug}`, 'unexpected stream endpoint');
    const modulus = source.match(/local _RN,_RR2,_RN0I=_b2l\(_b64d\("([A-Za-z0-9+/=]+)"/);
    assert(modulus, 'missing reviewed RSA modulus');
    const publicKey = crypto.createPublicKey({format: 'jwk', key: {
        kty: 'RSA', n: Buffer.from(modulus[1], 'base64').toString('base64url'), e: 'AQAB',
    }});
    return {stream, token, publicKey};
}

function decrypt(data, sessionKey) {
    assert.equal(sessionKey.length, 32, 'invalid session key size');
    const match = /^BGAES1\.([a-fA-F0-9]{32})\.([a-fA-F0-9]{64})\.([A-Za-z0-9+/]+={0,2})$/.exec(data.toString('ascii').trim());
    assert(match, 'expected authenticated BGAES1 response');
    const iv = Buffer.from(match[1], 'hex'), tag = Buffer.from(match[2], 'hex');
    const cipher = Buffer.from(match[3], 'base64');
    assert.equal(cipher.toString('base64'), match[3], 'invalid ciphertext encoding');
    assert(crypto.timingSafeEqual(tag, mac(sessionKey.subarray(16), Buffer.concat([iv, cipher]))), 'stream HMAC mismatch');
    return aes(sessionKey.subarray(0, 16), iv, cipher);
}

function request(url, body) {
    const u = new URL(url);
    assert(u.protocol === 'https:' && [RAW_HOST, STREAM_HOST].includes(u.hostname) && !u.port && !u.username && !u.password);
    const args = ['--silent', '--show-error', '--max-time', '25', '--max-filesize', '3145728',
        '-A', USER_AGENT, '-H', 'Cache-Control: no-cache'];
    if (body) args.push('-H', 'Content-Type: application/json', '--data-binary', '@-');
    const r = cp.spawnSync(process.platform === 'win32' ? 'curl.exe' : 'curl', [...args, '-w', '\n%{http_code}', url], {
        input: body, timeout: 30000, maxBuffer: 4 * 1024 * 1024,
    });
    assert(!r.error && r.status === 0, 'HTTP transport failed or exceeded limits');
    const at = r.stdout.lastIndexOf(10);
    assert(at >= 0, 'missing HTTP status');
    return {status: Number(r.stdout.subarray(at + 1)), body: r.stdout.subarray(0, at)};
}

function capture(slug, directory) {
    assert(/^[A-Za-z0-9_-]{1,100}$/.test(slug), 'invalid sample id');
    fs.mkdirSync(directory, {recursive: true});
    const output = path.join(directory, 'stage3.payload.lua');
    const receiptPath = path.join(directory, 'payload-evidence.json');
    if (fs.existsSync(receiptPath)) {
        const receipt = JSON.parse(fs.readFileSync(receiptPath));
        assert.equal(receipt.slug, slug);
        assert.equal(sha(fs.readFileSync(output)), receipt.payload_sha256, 'saved payload changed');
        return receipt;
    }
    assert(!fs.existsSync(output), 'unrecorded payload exists; inspect it before retrying');
    const attempt = fs.readdirSync(directory).filter(name => /^fresh-\d+\.lua$/.test(name)).length + 1;
    const save = (name, data) => fs.writeFileSync(path.join(directory, name), data, {flag: 'wx'});
    const raw = request(`https://${RAW_HOST}/raw/${slug}`);
    save(`fresh-${attempt}.lua`, raw.body);
    assert.equal(raw.status, 200, `raw HTTP ${raw.status}`);
    const loader = unpack(raw.body);
    save(`fresh-${attempt}.unpacked.lua`, loader);
    const {stream, token, publicKey} = delivery(loader, slug);
    const key = crypto.randomBytes(32), iv = Buffer.concat([crypto.randomBytes(8), Buffer.alloc(8)]);
    const message = Buffer.from(JSON.stringify({id: slug, ts: Math.floor(Date.now() / 1000)}));
    const cipher = aes(key.subarray(0, 16), iv, message);
    const ek = crypto.publicEncrypt({key: publicKey, oaepHash: 'sha256', padding: crypto.constants.RSA_PKCS1_OAEP_PADDING}, key);
    const response = request(stream, JSON.stringify({v: 1, k: token, ek: ek.toString('base64'),
        iv: iv.toString('hex'), tag: mac(key.subarray(16), Buffer.concat([iv, cipher])).toString('hex'), ct: cipher.toString('base64')}));
    save(`stream-${attempt}.response`, response.body);
    assert.equal(response.status, 200, `stream HTTP ${response.status}`);
    const payload = decrypt(response.body, key);
    assert(payload.length > 0 && !payload.subarray(0, 100).toString().trimStart().startsWith('<'), 'payload is empty or HTML');
    save('stage3.payload.lua', payload);
    const receipt = {slug, user_agent: USER_AGENT, captured_utc: new Date().toISOString(),
        raw_sha256: sha(raw.body), loader_sha256: sha(loader), crypto_sha256: CRYPTO_HASH,
        payload_bytes: payload.length, payload_sha256: sha(payload), hmac_verified: true,
        raw_status: raw.status, stream_status: response.status, stream_endpoint: stream};
    save('payload-evidence.json', JSON.stringify(receipt, null, 2));
    return receipt;
}

module.exports = {unpack, delivery, decrypt, capture};
if (require.main === module) {
    try {
        assert.equal(process.argv.length, 4, 'usage: node tools/fetch_paste.cjs <slug> <output-directory>');
        console.log(JSON.stringify(capture(process.argv[2], path.resolve(process.argv[3])), null, 2));
    } catch (error) {
        console.error(error.message);
        process.exitCode = 1;
    }
}
