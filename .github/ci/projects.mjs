// A module is a source project plus its test project and (for packages) installation example.
import { execFileSync } from 'node:child_process';
import { realpathSync } from 'node:fs';
import { relative } from 'node:path';
import { pathToFileURL } from 'node:url';

export function scope(name) {
    const key = name.slice(3).replaceAll('.', '-').toLowerCase();
    if (!/^Kx\.[A-Za-z][A-Za-z0-9]*(?:\.[A-Za-z0-9]+)*$/.test(name) || key === 'all') {
        throw new Error(`Invalid or reserved project name: ${name}`);
    }
    return key;
}

function evaluate(path) {
    // Evaluate imports and conditions without a restore, build or generated project registry.
    const result = execFileSync('dotnet', [
        'msbuild', path, '-nologo', '-p:Configuration=Release',
        '-getProperty:MSBuildProjectName,IsPackable,IsTestProject,PackageId', '-getItem:ProjectReference',
    ], { encoding: 'utf8', env: { ...process.env, DOTNET_NOLOGO: '1', DOTNET_CLI_TELEMETRY_OPTOUT: '1' } });
    const { Properties, Items } = JSON.parse(result);
    return {
        name: Properties.MSBuildProjectName,
        packageId: Properties.PackageId,
        packable: Properties.IsPackable.toLowerCase() === 'true',
        test: Properties.IsTestProject.toLowerCase() === 'true',
        references: Items.ProjectReference.map(item => relative(process.cwd(), realpathSync(item.FullPath)).replaceAll('\\', '/')),
    };
}

export function inventory() {
    const files = execFileSync('git', ['ls-files', '-z', '--', 'src', 'tests'],
        { encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 }).split('\0').filter(Boolean);
    const sources = new Map();
    for (const file of files.filter(file => file.startsWith('src/') && file.endsWith('.csproj'))) {
        const [, name] = file.split('/');
        const key = scope(name);
        if (file !== `src/${name}/${name}.csproj` || sources.has(key)) {
            throw new Error(`Ambiguous module [${key}] or unexpected project path: ${file}`);
        }
        sources.set(key, file);
    }
    if (!sources.size) throw new Error('No source projects found');
    return { sources, files: new Set(files) };
}

function source(path) {
    const project = evaluate(path);
    if (project.test || (project.packable && project.packageId !== project.name)) {
        throw new Error(`Expected a library with a matching package ID at ${path}`);
    }
    return project;
}

// Release resolution is intentionally independent of CI selection and PR titles.
export function resolve(key) {
    const path = inventory().sources.get(key);
    if (!path) throw new Error(`Unknown product: ${key}`);
    const project = source(path);
    if (!project.packable) throw new Error(`Not a publishable project: ${project.name}`);
    return project.packageId;
}

// Use the highest reachable stable annotation for each referenced package. The
// release consumer must still restore those dependencies from the public feed.
function dependencyVersions(name, release) {
    const { sources } = inventory();
    const root = sources.get(scope(name));
    if (!root) throw new Error(`Unknown project: ${name}`);
    const library = source(root);
    if (!library.packable || library.packageId !== name) throw new Error(`Invalid package: ${name}`);
    const releaseTag = `${scope(name)}/v${release}`;
    const tags = execFileSync('git', [
        'for-each-ref', '--merged', 'HEAD', '--sort=-version:refname',
        '--format=%(objecttype) %(*objecttype) %(refname:strip=2) %(tag) %(taggerdate:unix)', 'refs/tags',
    ], { encoding: 'utf8' }).trim().split('\n').map(line => line.split(' '));
    const cutoff = tags.find(([, , ref]) => ref === releaseTag)?.[4];
    if (!cutoff) throw new Error(`Missing release annotation: ${releaseTag}`);
    const versions = new Map();
    for (const [type, target, ref, annotation, time] of tags) {
        // Later releases on the same source commit must not affect a resumed release.
        if (type !== 'tag' || target !== 'commit' || annotation !== ref || Number(time) > Number(cutoff)) continue;
        const match = /^([a-z][a-z0-9-]*)\/v((?:0|[1-9]\d*)(?:\.(?:0|[1-9]\d*)){2})$/.exec(ref);
        if (match && !versions.has(match[1])) versions.set(match[1], match[2]);
    }
    const pending = new Set(library.references);
    const paths = new Set(sources.values());
    const props = ['<Project>'];
    for (const path of pending) {
        if (!paths.has(path) || path === root) throw new Error(`Unexpected dependency: ${path}`);
        const project = source(path);
        const key = scope(project.name);
        for (const reference of project.references) pending.add(reference);
        if (!project.packable) continue;
        const version = versions.get(key);
        if (!version) throw new Error(`Publish dependency ${project.name} before ${name}`);
        props.push(`  <PropertyGroup Condition="'$(MSBuildProjectName)' == '${project.name}'"><Version>${version}</Version></PropertyGroup>`);
    }
    return [...props, '</Project>'].join('\n');
}

export function discover() {
    const { sources, files } = inventory();
    const keys = new Map([...sources].map(([key, path]) => [path, key]));
    const modules = new Map();
    for (const [key, path] of sources) {
        const { name, packable, references } = source(path);
        const tests = `tests/${name}.Tests/${name}.Tests.csproj`;
        if (!files.delete(tests)) throw new Error(`Missing test project: ${tests}`);
        const test = evaluate(tests);
        if (!test.test || test.packable || !test.references.includes(path)) {
            throw new Error(`Expected a non-packable test project referencing ${path}: ${tests}`);
        }
        if (packable && !files.has(`tests/consumers/${name}.cs`)) {
            throw new Error(`Missing installation example for ${name}`);
        }
        function referencedKey(file) {
            if (!keys.has(file)) throw new Error(`${name} references an unknown project: ${file}`);
            return keys.get(file);
        }
        modules.set(key, {
            name, packable, dependencies: references.map(referencedKey),
            testDependencies: test.references.filter(file => file !== path).map(referencedKey),
        });
    }
    for (const file of files) {
        if (file.startsWith('tests/') && file.endsWith('.csproj')) throw new Error(`Unpaired test project: ${file}`);
    }
    return modules;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
    const [, , command, key] = process.argv;
    if (command === 'resolve' && key) console.log(resolve(key));
    else if (command === 'versions' && key) console.log(dependencyVersions(key, process.argv[4]));
    else if (command === 'list') console.log(JSON.stringify(Object.fromEntries(discover()), null, 2));
    else throw new Error('Usage: projects.mjs list | resolve <product> | versions <project> <version>');
}
