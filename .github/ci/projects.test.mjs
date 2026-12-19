import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { copyFileSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import test from 'node:test';

function repository(t) {
    const cwd = mkdtempSync(join(tmpdir(), 'kx-projects-'));
    t.after(() => rmSync(cwd, { recursive: true, force: true }));
    for (const file of ['global.json', 'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props', 'LICENSE']) {
        copyFileSync(join(import.meta.dirname, '../..', file), join(cwd, file));
    }
    const env = { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' };
    const run = (command, ...args) => execFileSync(command, args, { cwd, env, encoding: 'utf8', stdio: 'pipe' }).trim();
    const projects = (...args) => run(process.execPath, join(import.meta.dirname, 'projects.mjs'), ...args);
    const git = (...args) => run('git', ...args);
    git('init', '-q');
    function write(file, content) {
        mkdirSync(dirname(join(cwd, file)), { recursive: true });
        writeFileSync(join(cwd, file), content);
    }
    function source(name, body = '') {
        const file = `src/${name}/${name}.csproj`;
        write(file, `<Project Sdk="Microsoft.NET.Sdk">${body}</Project>`);
        return file;
    }
    return { git, projects, run, source, write };
}

test('release keys follow tracked additions, renames and deletions', t => {
    const { git, projects, source } = repository(t);
    source('Kx.Base');
    source('Kx.Old');
    git('add', 'src');
    assert.equal(projects('resolve', 'old'), 'Kx.Old');
    git('mv', 'src/Kx.Old', 'src/Kx.New.Name');
    git('mv', 'src/Kx.New.Name/Kx.Old.csproj', 'src/Kx.New.Name/Kx.New.Name.csproj');
    assert.throws(() => projects('resolve', 'old'), /Unknown product/);
    assert.equal(projects('resolve', 'new-name'), 'Kx.New.Name');
    git('rm', '-qrf', '--cached', 'src/Kx.New.Name');
    assert.throws(() => projects('resolve', 'new-name'), /Unknown product/);
    source('Kx.All');
    git('add', 'src');
    assert.throws(() => projects('list'), /reserved project name/);
});

test('MSBuild evaluates imports, release conditions and test references before discovery', t => {
    const { git, projects, source, write } = repository(t);
    write('library.props', `<Project>
        <PropertyGroup><Base>Kx.Core</Base></PropertyGroup>
        <ItemGroup>
            <ProjectReference Include="../$(Base)/$(Base).csproj" Condition="'$(Configuration)' == 'Release'" />
            <ProjectReference Include="../Missing.csproj" Condition="'$(Configuration)' == 'Debug'" />
        </ItemGroup>
    </Project>`);
    source('Kx.Api', '<Import Project="../../library.props" />');
    source('Kx.Core', '<PropertyGroup><IsPackable>false</IsPackable></PropertyGroup>');
    for (const name of ['Kx.Api', 'Kx.Core']) {
        write(`tests/${name}.Tests/${name}.Tests.csproj`, `<Project Sdk="Microsoft.NET.Sdk">
            <ItemGroup>
                <ProjectReference Include="../../src/${name}/${name}.csproj" />
                <ProjectReference Include="../../src/Kx.Api/Kx.Api.csproj" Condition="'$(MSBuildProjectName)' == 'Kx.Core.Tests'" />
            </ItemGroup>
        </Project>`);
    }
    write('tests/consumers/Kx.Api.cs', '');
    git('add', '.');
    assert.deepEqual(JSON.parse(projects('list')), {
        api: { name: 'Kx.Api', packable: true, dependencies: ['core'], testDependencies: [] },
        core: { name: 'Kx.Core', packable: false, dependencies: [], testDependencies: ['api'] },
    });
    assert.throws(() => projects('resolve', 'core'), /Not a publishable project/);
});

test('the release version applies only to the selected package', t => {
    const { run, source } = repository(t);
    const version = file => run('dotnet', 'msbuild', file, '-nologo', '-getProperty:PackageVersion',
        '-p:KxReleasePackage=Kx.Api', '-p:KxReleaseVersion=3.2.1');
    assert.equal(version(source('Kx.Api')), '3.2.1');
    assert.match(version(source('Kx.Core')), /-dev$/);
});

test('a resumed release resolves dependency versions independently of newer and lightweight tags', t => {
    const { git, projects, source, write, run } = repository(t);
    source('Kx.Core');
    source('Kx.Api', '<ItemGroup><ProjectReference Include="../Kx.Core/Kx.Core.csproj" /></ItemGroup>');
    git('config', 'user.name', 'Tester');
    git('config', 'user.email', 'test@example.org');
    git('config', 'commit.gpgsign', 'false');
    git('config', 'tag.gpgsign', 'false');
    git('add', '.');
    git('commit', '-qm', 'Projects');
    const annotate = (name, date) => run('env', 'GIT_COMMITTER_DATE=' + date + 'T12:00:00Z',
        'git', 'tag', '-a', name, '-m', 'Test version');
    annotate('api/v2.4.0', '2026-05-02');
    annotate('core/v9.0.0', '2026-05-03');
    git('tag', 'core/v10.0.0');
    const props = () => projects('versions', 'Kx.Api', '2.4.0');
    assert.throws(props, /Publish dependency Kx.Core/);
    annotate('core/v1.3.0', '2026-05-01');
    annotate('core/v1.10.0', '2026-05-01');
    write('versions.props', props());
    const version = name => run('dotnet', 'msbuild', 'src/' + name + '/' + name + '.csproj',
        '-nologo', '-getProperty:PackageVersion', '-p:KxDependencyVersions=versions.props',
        '-p:KxReleasePackage=Kx.Api', '-p:KxReleaseVersion=2.4.0');
    assert.equal(version('Kx.Core'), '1.10.0');
    assert.equal(version('Kx.Api'), '2.4.0');
});
