const assert = require('node:assert/strict');
const cp = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {test} = require('node:test');

test('Termux setup installs both native binaries and stops when a build fails', () => {
    const bash = process.env.BASH_BIN || (process.platform === 'win32' ? 'C:/Program Files/Git/bin/bash.exe' : 'bash');
    const temp = fs.mkdtempSync(path.join(os.tmpdir(), 'termux setup '));
    try {
        const repo = path.join(temp, 'project');
        const prefix = path.join(temp, 'usr');
        const bin = path.join(prefix, 'bin');
        fs.mkdirSync(path.join(repo, 'tools'), {recursive: true});
        fs.mkdirSync(path.join(repo, 'target/release'), {recursive: true});
        fs.mkdirSync(path.join(repo, 'test/samples'), {recursive: true});
        fs.mkdirSync(bin, {recursive: true});
        fs.copyFileSync(path.join(__dirname, 'setup-termux.sh'), path.join(repo, 'tools/setup-termux.sh'));
        fs.writeFileSync(path.join(repo, 'Cargo.toml'), '[package]\nname="fixture"\nversion="0.0.0"\n');
        fs.writeFileSync(path.join(repo, 'test/samples/safe_vm.lua'), 'print("fixture")\n');
        const write = (directory, name, body) => {
            const file = path.join(directory, name);
            fs.writeFileSync(file, '#!/bin/bash\nset -eu\n' + body + '\n', {mode: 0o755});
        };
        write(bin, 'uname', 'printf "Android\\n"');
        write(bin, 'pkg', 'printf "pkg %s\\n" "$*" >> "$TEST_LOG"');
        write(bin, 'cargo', 'printf "cargo %s\\n" "$*" >> "$TEST_LOG"; exit "${BUILD_EXIT:-0}"');
        write(bin, 'luau', 'printf "safe fixture\\t41\\n"');
        for (const tool of ['luau-ast', 'luau-compile']) write(bin, tool, 'exit 0');
        write(path.join(repo, 'target/release'), 'bgdeobf', 'printf "bgdeobf %s\\n" "$*" >> "$TEST_LOG"; if [[ "$1" != --check ]]; then printf "return 41\\n" > "$4"; fi');
        write(path.join(repo, 'target/release'), 'bgdeobf-bot', 'exit 0');
        const log = path.join(temp, 'calls.log');
        const toBash = value => value.replace(/\\/g, '/').replace(/^([A-Za-z]):/, (_, drive) => '/' + drive.toLowerCase());
        const command = 'export PATH="$PREFIX/bin:$PATH"; exec bash "$TEST_REPO/tools/setup-termux.sh"';
        const env = {...process.env, PREFIX: toBash(prefix), TEST_REPO: toBash(repo), TEST_LOG: toBash(log)};
        const run = extra => cp.spawnSync(bash, ['-c', command], {env: {...env, ...extra}, encoding: 'utf8'});
        const success = run({});
        assert.equal(success.status, 0, success.stderr);
        assert(fs.existsSync(path.join(bin, 'bgdeobf')));
        assert(fs.existsSync(path.join(bin, 'bgdeobf-bot')));
        const calls = fs.readFileSync(log, 'utf8');
        assert.match(calls, /pkg install -y .*rust.*luau/);
        assert.match(calls, /cargo build --locked --release -j 1 --bins/);
        assert.match(calls, /bgdeobf --check/);
        assert.match(calls, /safe_vm\.lua --no-clean -o/);
        fs.writeFileSync(log, '');
        const failed = run({BUILD_EXIT: '37'});
        assert.equal(failed.status, 37, failed.stderr);
        assert.doesNotMatch(fs.readFileSync(log, 'utf8'), /bgdeobf --check/);
        const rejected = run({PREFIX: ''});
        assert.notEqual(rejected.status, 0);
        assert.match(rejected.stderr, /Termux/);
    } finally {
        fs.rmSync(temp, {recursive: true, force: true});
    }
});
