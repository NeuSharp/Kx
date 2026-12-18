// Replace only the generated table. Leave all surrounding release notes intact.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const { RELEASE_TAG_OID, GITHUB_RUN_ID, GITHUB_REPOSITORY, GITHUB_SERVER_URL, MACOS_STATUS, PLATFORM } = process.env;
const mode = process.argv[2];
const platforms = { linux: 'Linux', windows: 'Windows', macos: 'macOS' };
const repo = `${GITHUB_SERVER_URL}/${GITHUB_REPOSITORY}`;
assert.match(GITHUB_RUN_ID, /^\d+$/);
const run = `${repo}/actions/runs/${GITHUB_RUN_ID}`;
const passed = `✅ [Verified](${run})`;
const results = {};
if (mode === 'create') {
    assert.ok(['verified', 'deferred'].includes(MACOS_STATUS), 'Missing macOS result');
    results.linux = results.windows = passed;
    results.macos = MACOS_STATUS === 'verified' ? passed :
        `⚠️ [Deferred](${run}) — no runner after 5 minutes. [Verify Platform](${repo}/actions/workflows/verify-platform.yml)`;
} else {
    assert.ok(mode === 'update' && Object.hasOwn(platforms, PLATFORM), 'Unknown platform');
    results[PLATFORM] = passed;
}

const notes = readFileSync(0, 'utf8');
const start = `<!-- kx-platforms:${RELEASE_TAG_OID} -->`;
const end = '<!-- /kx-platforms -->';
let prefix = notes ? `${notes}\n\n` : '';
let suffix = '';
if (notes.includes('<!-- kx-platforms:') || notes.includes(end)) {
    const from = notes.indexOf(start);
    const to = notes.indexOf(end);
    assert.ok(from >= 0 && to > from && notes.split('<!-- kx-platforms:').length === 2 &&
        notes.split(end).length === 2, 'Mismatched or malformed platform report');
    prefix = notes.slice(0, from);
    suffix = notes.slice(to + end.length);
    const rows = notes.slice(from, to).split(/\r?\n/);
    for (const [key, label] of Object.entries(platforms)) {
        const row = rows.filter(line => line.startsWith(`| ${label} | `));
        assert.ok(row.length === 1 && row[0].endsWith(' |'), `Invalid row for ${label}`);
        const status = row[0].slice(`| ${label} | `.length, -2);
        // Keep the original evidence when retrying a release that was already verified.
        if (!results[key] || status.startsWith('✅ [Verified](')) results[key] = status;
    }
}

const table = [
    start, '### Platform verification', '',
    '| Platform | .NET 11 installation |', '| --- | --- |',
    ...Object.entries(platforms).map(([key, label]) => `| ${label} | ${results[key] ?? 'No recorded result'} |`),
    end,
].join('\n');
process.stdout.write(prefix + table + suffix);
