const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const {test} = require('node:test');
const {unpack, delivery, decrypt} = require('./fetch_paste.cjs');

function envelope(data, seed) {
    const padded = Buffer.alloc(Math.ceil(data.length / 4) * 4);
    data.copy(padded);
    let state = seed, blob = '';
    for (let i = 0; i < padded.length; i++) {
        state = (state * 214013 + 2531011) % 4294967296;
        padded[i] ^= state >>> 24;
    }
    for (let i = 0; i < padded.length; i += 4) {
        let word = padded.readUInt32BE(i), digits = '';
        for (let j = 0; j < 5; j++) {
            const digit = word % 85;
            digits = String.fromCharCode(digit + (digit >= 57 ? 36 : 35)) + digits;
            word = Math.floor(word / 85);
        }
        blob += digits;
    }
    return Buffer.from(`local blob,state,out,byte,char,xor="${blob}",${seed},{},string.byte,string.char,bit32.bxor;state=(state*214013+2531011)%4294967296;local d=(c>92 and c-36 or c-35);local s=table.concat(out):sub(1,${data.length});`);
}

test('ASCII85/LCG preserves bytes, padding, and large seeds', () => {
    for (const length of [1, 2, 3, 4, 255, 256, 257]) {
        const data = Buffer.from(Array.from({length}, (_, i) => i & 255));
        for (const seed of [0, 1, 4294967295]) assert.deepEqual(unpack(envelope(data, seed)), data);
    }
    assert.throws(() => unpack(Buffer.from('print("no envelope")')));
    assert.throws(() => unpack(Buffer.from(envelope(Buffer.from('test'), 1).toString().replace('*214013', '*214014'))));
    assert.throws(() => unpack(Buffer.from(envelope(Buffer.from('test'), 1).toString().replace('sub(1,4)', 'sub(1,99)'))));
    assert.throws(() => unpack(Buffer.concat([envelope(Buffer.from('a'), 1), envelope(Buffer.from('b'), 1)])));
});

test('reviewed delivery profile rejects changed crypto and foreign endpoints', () => {
    const source = fs.readFileSync(path.join(__dirname, '../test/fixtures/paste_delivery.lua'));
    assert.equal(delivery(source, 'fixture').stream, 'https://paste-web.baconbossscripts.workers.dev/api/stream/fixture');
    assert.throws(() => delivery(source, 'wrong-sample'));
    assert.throws(() => delivery(Buffer.from(source.toString().replace('local _sb,', 'local _changed,')), 'fixture'));
    assert.throws(() => delivery(Buffer.from(source.toString().replace('paste-web.baconbossscripts.workers.dev/api/stream/', 'evil.example/api/stream/')), 'fixture'));
});

test('authenticated payload round trip and corruption rejection', () => {
    const key = Buffer.from(Array.from({length:32}, (_, i) => i));
    const iv = Buffer.alloc(16, 5), plain = Buffer.from('return "sample bytes"');
    const cipher = crypto.createCipheriv('aes-128-ctr', key.subarray(0, 16), iv);
    const ciphertext = Buffer.concat([cipher.update(plain), cipher.final()]);
    const tag = crypto.createHmac('sha256', key.subarray(16)).update(Buffer.concat([iv, ciphertext])).digest('hex');
    const encoded = Buffer.from(`BGAES1.${iv.toString('hex')}.${tag}.${ciphertext.toString('base64')}`);
    assert.deepEqual(decrypt(encoded, key), plain);
    const damaged = Buffer.from(ciphertext); damaged[0] ^= 1;
    assert.throws(() => decrypt(Buffer.from(`BGAES1.${iv.toString('hex')}.${tag}.${damaged.toString('base64')}`), key));
    assert.throws(() => decrypt(Buffer.from('BGAES1.00.00.AA=='), key));
    assert.throws(() => decrypt(Buffer.from('print("unauthenticated")'), key));
    assert.throws(() => decrypt(encoded, Buffer.alloc(32)));
});

test('paste capture uses the native curl executable on Android and Windows', () => {
    const source = fs.readFileSync(path.join(__dirname, 'fetch_paste.cjs'), 'utf8');
    for (const [platform, expected] of [['android', 'curl'], ['win32', 'curl.exe']]) {
        let invoked;
        const context = {module: {exports: {}}, process: {platform}, Buffer, URL, console,
            require(name) {
                if (name === 'node:child_process') return {spawnSync(command) {
                    invoked = command;
                    return {status: 0, stdout: Buffer.from('Paste not found\n404')};
                }};
                if (name === 'node:fs') return {mkdirSync() {}, existsSync() {return false}, readdirSync() {return []}, writeFileSync() {}};
                return require(name);
            }};
        vm.runInNewContext(source, context, {filename: 'fetch_paste.cjs'});
        assert.throws(() => context.module.exports.capture('fixture', 'fixture'), /raw HTTP 404/);
        assert.equal(invoked, expected, platform);
    }
});
