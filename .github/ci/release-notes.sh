#!/usr/bin/env bash
set -euo pipefail

# A retry after successful publication can reuse an existing public release.
if gh release view "$TAG" --json isDraft,isPrerelease,tagName > "$RUNNER_TEMP/release.json"; then
    jq -e --arg tag "$TAG" '.tagName == $tag and (.isDraft or .isPrerelease | not)' "$RUNNER_TEMP/release.json"
    exit 0
fi

range=$RELEASE_SOURCE_SHA
if previous=$(git describe --abbrev=0 --match "$PRODUCT/v[0-9]*" --exclude "$TAG" "$RELEASE_SOURCE_SHA" 2>/dev/null); then
    range="$previous..$RELEASE_SOURCE_SHA"
fi

{
    printf '[%s %s on NuGet.org](https://www.nuget.org/packages/%s/%s)\n\n' "$PACKAGE" "$VERSION" "$PACKAGE" "$VERSION"
    printf '    dotnet package add %s --version %s\n\n' "$PACKAGE" "$VERSION"
    git log --no-merges --format='- %s (%h)' "$range" -- \
        "src/$PACKAGE" "tests/$PACKAGE.Tests" "tests/consumers/$PACKAGE.cs" Directory.Build.props Directory.Packages.props
} > "$RUNNER_TEMP/notes.md"

gh release create "$TAG" --verify-tag --title "$PACKAGE $VERSION" --notes-file "$RUNNER_TEMP/notes.md"
