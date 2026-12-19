# Contributing to Kx

Start a branch from `origin/main` and open a pull request.

- Start the title with the affected projects, such as `[hello] Trim greeting names` or `[one][two] Update both`. Use the lowercase project name without `Kx.` and replace dots with hyphens.
- CI includes downstream projects for library changes. Use `[all]` for shared inputs and project removals.
- For Markdown-only changes, omit the scope. CI skips builds and tests.

Run the [local checks](README.md#build-from-source) for code changes. Resolve review conversations and wait for `CI / Verification` before merging.

## Releases

Run [Release Product](https://github.com/NeuSharp/Kx/actions/workflows/release.yml) on `main` with a product key and version, or push an annotated `<product>/vMAJOR.MINOR.PATCH` tag on a commit from `main`. Both publish only that package.
If a run stops, select **Resume** with the same product and version to reuse its tag.
Run [Verify Platform](https://github.com/NeuSharp/Kx/actions/workflows/verify-platform.yml) on `main` to check a published version and update its release notes.
