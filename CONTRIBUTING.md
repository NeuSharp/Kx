# Contributing to Kx

Open `Kx.slnx` at the repository root. Use the .NET SDK specified in `global.json`.
The SDK supplies the compiler, analyzers and formatter.

Start from the latest `origin/main` on a separate branch and open a pull request.
Keep `main` free of direct pushes. Resolve review conversations and wait for
`CI / Verification` before merging. This check collects the results of formatting,
release tooling tests, package rehearsals and security scans.

## Development checks

Run the [build and test commands](README.md#build-from-source) before submitting a change.
Use `dotnet format Kx.slnx` to apply formatting fixes. Add XML documentation for public APIs
and tests for any change in behavior. Keep the package README and consumer example in sync.

The repository uses central package management. Change dependency versions in
`Directory.Packages.props`, run `dotnet restore Kx.slnx --force-evaluate` and review the
updated lock files. Include them in the same change. Check for advisories with
`dotnet package list --vulnerable --include-transitive`.

For test reports and coverage, run the following after a Release build.

```sh
dotnet test --solution Kx.slnx -c Release --no-build --report-trx --coverage --coverage-output-format cobertura
```

## Check a package locally

The following Bash commands use a development version and leave the registry untouched.
Run them from a clean checkout so the package's source revision matches its contents.

```bash
package=Kx.Hello
version=$(dotnet msbuild "src/$package" -getProperty:PackageVersion -nologo)
dotnet pack "src/$package" -c Release --no-build -o artifacts/packages
dotnet run --file .github/ci/verify-package.cs -- artifacts/packages "$package" "$version" "$(git rev-parse HEAD)"
bash .github/ci/consume.sh "$package" "$version" artifacts/packages
bash .github/ci/tag.test.sh
node --test .github/ci/*.test.mjs
```

The consumer installs the exact package in a temporary directory with its own NuGet cache.
The tag tests use an isolated local Git repository and require Bash, Git and jq.
The Node.js tests use simulated runner events and local release fixtures. They make no GitHub writes.

## Add a library

1. Create `src/Kx.Name/Kx.Name.csproj` and `tests/Kx.Name.Tests/Kx.Name.Tests.csproj`.
   Follow the Kx.Hello projects for package metadata, documentation, license and MSTest setup.
2. Add the test project and its library reference to `Kx.slnx` using `dotnet sln Kx.slnx add tests/Kx.Name.Tests`.
3. Add a standalone installation check in `tests/consumers/Kx.Name.cs`. It must fail with a nonzero exit code on incorrect behavior.
4. Register the product key and package ID in [products.json](.github/ci/products.json).
   Add the key to the product choices in [release.yml](.github/workflows/release.yml) and document the package in the root README.
5. Restore and commit the lock files. CI checks the registry and runs a publication rehearsal for every registered package.
