import { execFileSync } from 'node:child_process';
import { appendFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { discover } from './projects.mjs';

function scopes(title, modules) {
    const match = /^((?:\[[a-z][a-z0-9-]*\])+)[ ]+[^\s\[].*$/u.exec(title);
    if (!match || /[\r\n]/.test(title)) throw new Error('Use [module] Summary, [one][two] Summary or [all] Summary');
    const keys = new Set(match[1].slice(1, -1).split(']['));
    for (const key of keys) {
        if (key !== 'all' && !modules.has(key)) throw new Error(`Unknown project scope [${key}]`);
    }
    return keys;
}

// Compare the tested tree to its base. A rename must cover both the old and new owners.
export function changes(base) {
    if (!base || /^0+$/.test(base)) return []; // Manual dispatch or first push checks everything.
    if (!/^[a-f0-9]{40}$/.test(base)) throw new Error('Invalid comparison revision');
    return execFileSync('git', ['diff', '--name-only', '--no-renames', '-z', base, 'HEAD', '--'],
        { encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 }).split('\0').filter(Boolean);
}

const markdown = file => /\.md$/i.test(file);
export const docsOnly = files => files.length > 0 && files.every(markdown);

export function select(modules, files, title) {
    if (docsOnly(files)) return [];
    const requested = title === undefined ? null : scopes(title, modules);
    const owners = new Map();
    for (const [key, { name }] of modules) {
        owners.set(`src/${name}/`, { key, source: true });
        owners.set(`tests/${name}.Tests/`, { key });
        owners.set(`tests/consumers/${name}.cs`, { key });
    }

    const direct = new Set();
    const changed = new Set();
    let shared = files.length === 0;
    for (const file of files.filter(file => !markdown(file))) {
        const folder = file.split('/', 2).join('/') + '/';
        const owner = owners.get(folder) ?? owners.get(file);
        if (!owner) {
            // Includes deleted projects, shared imports and new unclassified build inputs.
            shared = true;
            continue;
        }
        direct.add(owner.key);
        if (owner.source) changed.add(owner.key);
    }

    const all = requested?.has('all');
    if (requested && !all) {
        if (shared) throw new Error('Shared or unrecognized changes require [all]');
        const missing = [...direct].filter(key => !requested.has(key));
        if (missing.length) throw new Error(`Missing project scopes: [${missing.join('][')}]`);
    }
    const selected = new Set(shared || all ? modules.keys() : requested ?? direct);
    // Only production changes propagate. A test or consumer edit has no downstream API impact.
    const dependents = new Map([...modules.keys()].map(key => [key, []]));
    for (const [key, project] of modules) {
        for (const dependency of project.dependencies) dependents.get(dependency).push(key);
    }
    for (const key of changed) {
        for (const dependent of dependents.get(key)) changed.add(dependent);
    }
    for (const [key, project] of modules) {
        if (changed.has(key) || project.testDependencies.some(dep => changed.has(dep))) selected.add(key);
    }
    if (!selected.size) throw new Error('No projects selected for a code change');

    return [...modules].filter(([key]) => selected.has(key)).map(([, project]) => {
        // Only rehearsals need locally packed project dependencies in the isolated feed.
        const dependencies = new Set(project.dependencies);
        for (const key of dependencies) {
            for (const dependency of modules.get(key).dependencies) dependencies.add(dependency);
        }
        const packages = [...dependencies].map(key => modules.get(key)).filter(p => p.packable).map(p => p.name);
        return { package: project.name, packable: project.packable, dependencies: packages.join(' ') };
    });
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
    const { BASE_SHA, PR_TITLE, GITHUB_OUTPUT, GITHUB_STEP_SUMMARY } = process.env;
    const files = changes(BASE_SHA);
    if (process.argv[2] === 'changes') {
        const tooling = !docsOnly(files) && (!files.length || files.some(file =>
            !markdown(file) && !/^(src|tests)\//.test(file)));
        appendFileSync(GITHUB_OUTPUT, `docs=${docsOnly(files)}\ntooling=${tooling}\n`);
    } else {
        const matrix = docsOnly(files) ? [] : select(discover(), files, PR_TITLE);
        const json = JSON.stringify(matrix);
        console.log(json);
        if (GITHUB_OUTPUT) appendFileSync(GITHUB_OUTPUT, `matrix=${json}\n`);
        if (GITHUB_STEP_SUMMARY) {
            const summary = matrix.length ? matrix.map(item => item.package).join(', ') : 'Markdown only';
            appendFileSync(GITHUB_STEP_SUMMARY, `Selected checks: ${summary}\n`);
        }
    }
}
