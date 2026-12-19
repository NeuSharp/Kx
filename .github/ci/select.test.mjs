import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { docsOnly, select } from './select.mjs';

function module(name, dependencies = [], testDependencies = []) {
    return { name, dependencies, testDependencies, packable: true };
}

const projects = new Map([
    ['base', module('Kx.Base')],
    ['api', module('Kx.Api', ['base'])],
    ['api-client', module('Kx.Api.Client', ['api', 'base'])],
    ['other', module('Kx.Other', [], ['api'])],
    ['unrelated', module('Kx.Unrelated')],
]);
const names = (files, title) => select(projects, files, title).map(p => p.package);
const api = 'src/Kx.Api/Api.cs';
const base = 'src/Kx.Base/Kx.Base.csproj';

test('a source change selects transitive dependents and tests referencing them, once each', () => {
    const affected = ['Kx.Base', 'Kx.Api', 'Kx.Api.Client', 'Kx.Other'];
    assert.deepEqual(names([base], '[base] Change contract'), affected);
    assert.deepEqual(names([base, api], '[api][base][api] Change both'), affected);
    assert.deepEqual(names([base]), affected); // push and merge group have no PR title
    assert.deepEqual(names([api], '[api] Update'), affected.slice(1));
    assert.deepEqual(names([api], '[api][unrelated] Also check the other API'), affected.slice(1).concat('Kx.Unrelated'));
    assert.deepEqual(select(projects, ['src/Kx.Api.Client/A.cs'], '[api-client] Test'), [
        { package: 'Kx.Api.Client', packable: true, dependencies: 'Kx.Api Kx.Base' },
    ]);
});

test('test and consumer edits do not trigger tests of downstream libraries', () => {
    for (const path of ['tests/Kx.Base.Tests/Example.cs', 'tests/consumers/Kx.Base.cs']) {
        assert.deepEqual(names([path, 'README.md'], '[base] Improve examples'), ['Kx.Base']);
    }
});

test('only a nonempty Markdown-only change bypasses project checks and title requirements', () => {
    const docs = ['README.md', 'AGENTS.md', 'src/Kx.Api/README.md'];
    assert.equal(docsOnly(docs), true);
    assert.deepEqual(names(docs, 'Update docs'), []);
    assert.equal(docsOnly([]), false);
    assert.equal(names([]).length, projects.size);
    assert.throws(() => names([...docs, api], 'Update docs'), /Use/);
});

test('a title edit recomputes scopes and cannot hide changed projects', () => {
    const paths = [api, 'tests/Kx.Other.Tests/T.cs'];
    assert.throws(() => names(paths, '[api] Change'), /Missing project scopes: \[other\]/);
    assert.deepEqual(names(paths, '[api][other] Change'), ['Kx.Api', 'Kx.Api.Client', 'Kx.Other']);
    for (const title of ['[all][oops] Bad', '[api-tests] Bad', '[doc] Bad', '[api]', '[api] [other] Bad',
        '[API] Bad', '[api] Bad\n[all] More', 'unscoped']) assert.throws(() => names([api], title));
});

test('shared inputs and removed projects fail closed to the complete matrix', () => {
    for (const path of ['global.json', 'Directory.Build.targets', '.github/workflows/ci.yml', 'src/Kx.Old/Old.cs']) {
        assert.throws(() => names([path], '[api] Change'), /require \[all\]/);
        assert.equal(names([path], '[all] Change').length, projects.size);
        assert.equal(names([path]).length, projects.size);
    }
});

test('Git comparisons preserve both sides of a rename and do not split spaces', t => {
    const cwd = mkdtempSync(join(tmpdir(), 'kx-diff-'));
    t.after(() => rmSync(cwd, { recursive: true, force: true }));
    const git = (...args) => execFileSync('git', ['-c', 'user.name=Test', '-c', 'user.email=test@example.org',
        '-c', 'commit.gpgsign=false', ...args], { cwd, encoding: 'utf8' }).trim();
    git('init', '-q');
    writeFileSync(join(cwd, 'Old File.cs'), 'sample');
    git('add', '.');
    git('commit', '-qm', 'Add');
    const base = git('rev-parse', 'HEAD');
    git('mv', 'Old File.cs', 'README.md');
    git('commit', '-qm', 'Rename');
    const script = `import { changes } from '${new URL('./select.mjs', import.meta.url)}';
        console.log(JSON.stringify(changes('${base}')));`;
    const output = execFileSync(process.execPath, ['--input-type=module', '-e', script], { cwd });
    assert.deepEqual(JSON.parse(output), ['Old File.cs', 'README.md']);
});
