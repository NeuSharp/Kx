import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';

const tag = 'hello/v1.2.3';
const oid = 'a'.repeat(40);
const sha = 'b'.repeat(40);
const release = { id: 42, draft: false, prerelease: false, tag_name: tag };

function run(mode, body, env = {}, fields = {}, expectFailure = false) {
    const dir = mkdtempSync(join(tmpdir(), 'kx-notes-'));
    try {
        // Local fixture commands allow only the expected reads and writes.
        writeFileSync(join(dir, 'git'), `#!/bin/bash
case "$1" in
  describe) exit 1 ;;
  log) echo '- Added package (123abcd)' ;;
  ls-remote) printf '%s\\t%s\\n' "${oid}" "$3" "${sha}" "$4" ;;
  *) exit 99 ;;
esac
`, { mode: 0o755 });
        writeFileSync(join(dir, 'gh'), `#!/bin/bash
case "$1 $2" in
  'api repos/NeuSharp/Kx/releases/tags/hello%2Fv1.2.3')
    if [[ ! -f existing ]]; then echo '{"status":"404"}'; exit 1; fi
    cat existing
    if [[ -n "$EDIT" ]]; then jq '.body = "Changed by maintainer"' existing > edited && mv edited existing; fi ;;
  'api repos/NeuSharp/Kx/releases/42')
    [[ "$3 $4 $5" == '--method PATCH -F' && "$6" == "body=@$RUNNER_TEMP/notes.md" ]] || exit 99
    cp "$RUNNER_TEMP/notes.md" patched ;;
  'release create')
    [[ "$3" == "$TAG" && "$4" == --verify-tag && "$7" == --notes-file ]] || exit 99
    cp "$8" created ;;
  *) exit 99 ;;
esac
`, { mode: 0o755 });
        if (body !== undefined) writeFileSync(join(dir, 'existing'), JSON.stringify({ ...release, body, ...fields }));
        const out = spawnSync('bash', [join(import.meta.dirname, 'release-notes.sh'), mode], {
            cwd: dir,
            env: {
                PATH: `${dir}:${process.env.PATH}`, RUNNER_TEMP: dir, GITHUB_RUN_ID: '123',
                GITHUB_SERVER_URL: 'https://github.com', GITHUB_REPOSITORY: 'NeuSharp/Kx',
                TAG: tag, PRODUCT: 'hello', VERSION: '1.2.3', PACKAGE: 'Kx.Hello',
                RELEASE_SOURCE_SHA: sha, RELEASE_TAG_OID: oid, MACOS_STATUS: 'deferred', PLATFORM: 'macos',
                ...env,
            },
        });
        assert.equal(out.status !== 0, expectFailure, out.stderr.toString());
        const output = body === undefined ? 'created' : 'patched';
        assert.ok(!existsSync(join(dir, output === 'created' ? 'patched' : 'created')));
        if (!existsSync(join(dir, output))) return null;
        assert.ok(!expectFailure);
        return readFileSync(join(dir, output), 'utf8');
    } finally {
        rmSync(dir, { recursive: true, force: true });
    }
}

test('defer only macOS, then patch the table without touching manual edits or losing evidence', () => {
    const notes = run('create');
    assert.match(notes, /Added package/);
    assert.match(notes, /Linux .*Verified.*runs\/123/);
    assert.match(notes, /Windows .*Verified.*runs\/123/);
    assert.match(notes, /macOS .*Deferred.*5 minutes.*verify-platform.yml/);
    const edited = `Before\r\n${notes}\nAfter  \n`;
    const updated = run('update', edited, { GITHUB_RUN_ID: '456' });
    assert.ok(updated.startsWith('Before\r\n') && updated.endsWith('\nAfter  \n'));
    assert.match(updated, /macOS .*Verified.*runs\/456/);
    assert.doesNotMatch(updated, /Deferred/);
    assert.equal(run('update', updated), null);
    assert.equal(run('create', updated), null);
    assert.match(run('create', undefined, { MACOS_STATUS: 'verified' }), /macOS .*Verified/);
});

test('legacy releases only acquire results for the platform actually rechecked', () => {
    const notes = run('update', 'Legacy notes', { PLATFORM: 'windows' });
    assert.match(notes, /^Legacy notes/);
    assert.match(notes, /Windows .*Verified/);
    assert.equal(notes.match(/No recorded result/g).length, 2);
});

test('reject invalid statuses, tag drift, ambiguous tables and absent or draft recheck targets', () => {
    run('create', undefined, { MACOS_STATUS: 'failed' }, {}, true);
    run('update', undefined, {}, {}, true);
    run('update', '', { PLATFORM: 'unknown' }, {}, true);
    run('update', '', {}, { draft: true }, true);
    run('update', '', {}, { tag_name: 'other/v1.2.3' }, true);
    run('update', 'Original', { EDIT: 'true' }, {}, true);
    run('update', '', { RELEASE_TAG_OID: sha }, {}, true);
    run('update', '', { RELEASE_SOURCE_SHA: oid }, {}, true);
    const notes = run('create');
    run('update', notes.replace(oid, sha), {}, {}, true);
    run('update', notes + notes, {}, {}, true);
});
