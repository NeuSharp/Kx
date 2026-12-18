# Release one NuGet package

Each product has a short key in [products.json](../.github/ci/products.json).
The key `hello` selects `Kx.Hello`. The tag format is `<product>/v<major>.<minor>.<patch>`.
Versions are independent. A tag for one product cannot publish the other projects in the solution.

## Choose one entry point

- **GitHub Actions** — open [Release Product](https://github.com/NeuSharp/Kx/actions/workflows/release.yml),
  select `main`, choose a product and enter a stable version without a leading `v`.
  The workflow creates an annotated tag at that revision. If it already exists, it must point directly at the same commit.
- **Git** — push one new annotated tag on a commit that has reached `main`. Set
  `VERSION` to the intended stable version in your shell before running these commands.

```bash
git fetch origin main
tag="hello/v${VERSION:?Set VERSION to MAJOR.MINOR.PATCH}"
git tag -a "$tag" origin/main -m "Release $tag"
git push origin "refs/tags/$tag"
```

Both entry points publish automatically once checks pass. Use [CI](https://github.com/NeuSharp/Kx/actions/workflows/ci.yml)
for a rehearsal that only produces development packages. No release tag is needed for CI.

## What happens after tagging

1. A direct tag push forwards its annotation ID to `release.yml` on `main`. A manual run continues in the same workflow.
   The workflow checks the live annotation, product registration, source commit and ancestry on `main`.
2. The build passes the resolved version to MSBuild, tests the selected library and packs it once.
   Linux and Windows must install the artifact successfully. The macOS consumer downloads the same artifact
   by ID in an isolated run. CodeQL and Gitleaks scan the selected revision.
3. The publish job checks the artifact and live tag again. Only this job can request a NuGet credential using GitHub OIDC.
   It pushes the selected package and its matching symbols.
4. After indexing, the workflow downloads the package from NuGet.org, checks its signature,
   compares every payload file with the candidate and runs the consumer again.
   The last job rechecks the tag and creates a GitHub Release with product changes and a platform verification table.

## macOS runner availability

The controller watches the macOS job for five continuous minutes in the queue. It cancels only
the isolated run, then checks that GitHub recorded a cancellation with no assigned runner or steps.
Only this outcome permits a **Deferred** result. A failed test, an execution timeout, manual
cancellation or ambiguous runner state blocks publication. The job summary links to the macOS run.

The same check runs during CI. Fork and Dependabot pull requests have read-only tokens, so they
keep the native macOS job and require it to pass.

To fill in a deferred result, run [Verify Platform](https://github.com/NeuSharp/Kx/actions/workflows/verify-platform.yml)
on `main` with the product key, published version and platform. This checks the public NuGet signature
and source revision and runs the tagged consumer. A successful run updates the verification table
on the existing release. It cannot publish packages or create tags.

## Resume a release

To use updated workflow logic after an interrupted release, select **Resume** in **Release Product**
on `main` with the original product and version. The annotation must already exist and point directly to
a commit on `main`. The workflow rebuilds from that commit using the current release controls.
Check that the previous run has stopped before resuming.

If a transient error interrupts publication, rerun the failed jobs on the original run.
A duplicate version still has to pass public content verification. If the published files differ,
investigate the mismatch and use a new version for any corrected build. Never move a published tag.

## Maintainer setup

In the ruleset for `main`, require a pull request and add the GitHub Actions check
`CI / Verification` to the required status checks. Keep the check name stable across changes to the package matrix.

Restrict the GitHub environment `nuget` to the `main` branch. Set its `NUGET_USER` variable
to the NuGet profile name of the account that creates the policy.

Create a [NuGet trusted publishing policy](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)
for GitHub Actions with owner `NeuSharp`, repository `Kx`, workflow filename `release.yml`
and environment `nuget`. Allow new packages and versions matching `Kx.*`.
The workflow exchanges an OIDC token for a temporary key at publish time.
