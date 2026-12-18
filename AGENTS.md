# Working on Kx

- Start changes on a separate branch from the current `origin/main`. Push the topic branch and open a pull request. Never push directly to `main` or bypass repository rules.
- Use the SDK pinned in `global.json`. Run the formatting, build and test commands in [README.md](README.md). For packaging changes also run the [local package checks](CONTRIBUTING.md#check-a-package-locally).
- Keep the `CI / Verification` check name stable. Wait for it to pass and resolve review conversations before merging.
- Use CI to rehearse releases. Create a release tag only when publishing the requested product and version. Follow [the release guide](docs/releasing.md).
