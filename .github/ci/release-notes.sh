#!/usr/bin/env bash
set -euo pipefail

mode=${1:-create}
[[ $mode == create || $mode == update ]] || exit 1
[[ $TAG == "$PRODUCT/v$VERSION" && $RELEASE_TAG_OID =~ ^[0-9a-f]{40}$ && $RELEASE_SOURCE_SHA =~ ^[0-9a-f]{40}$ ]] || exit 1

release="$RUNNER_TEMP/release.json"
before="$RUNNER_TEMP/original.md"
notes="$RUNNER_TEMP/notes.md"
api="repos/$GITHUB_REPOSITORY/releases"
encoded=$(jq -rn --arg tag "$TAG" '$tag | @uri')
id=''

# Only a missing release in the publication job may reach the create path.
if gh api "$api/tags/$encoded" > "$release"; then
    id=$(jq -er --arg tag "$TAG" 'select(.tag_name == $tag and .draft == false and .prerelease == false) | .id' "$release")
    [[ $id =~ ^[0-9]+$ ]] || exit 1
    jq -j '.body // ""' "$release" > "$before"
else
    [[ $mode == create ]] || exit 1
    jq -e '(.status | tostring) == "404"' "$release" >/dev/null
    range=$RELEASE_SOURCE_SHA
    if previous=$(git describe --abbrev=0 --match "$PRODUCT/v[0-9]*" --exclude "$TAG" "$RELEASE_SOURCE_SHA" 2>/dev/null); then
        range="$previous..$RELEASE_SOURCE_SHA"
    fi
    {
        printf '[%s %s on NuGet.org](https://www.nuget.org/packages/%s/%s)\n\n' "$PACKAGE" "$VERSION" "$PACKAGE" "$VERSION"
        printf '    dotnet package add %s --version %s\n\n' "$PACKAGE" "$VERSION"
        git log --no-merges --format='- %s (%h)' "$range" -- \
            "src/$PACKAGE" "tests/$PACKAGE.Tests" "tests/consumers/$PACKAGE.cs" Directory.Build.props Directory.Build.targets Directory.Packages.props
    } > "$before"
fi

node "$(dirname "$0")/platform-report.mjs" "$mode" < "$before" > "$notes"

# Confirm the live annotation and the commit tested by this run before any write.
ref="refs/tags/$TAG"
live=$(git ls-remote origin "$ref" "$ref^{}")
grep -Fxq "$RELEASE_TAG_OID"$'\t'"$ref" <<< "$live"
grep -Fxq "$RELEASE_SOURCE_SHA"$'\t'"$ref^{}" <<< "$live"

if [[ -n $id ]]; then
    if ! cmp -s "$before" "$notes"; then
        # Check for a maintainer's concurrent edit before patching the body.
        gh api "$api/tags/$encoded" | jq -e --slurpfile old "$release" \
            'def fields: [.id, .tag_name, .draft, .prerelease, .body]; fields == ($old[0] | fields)' >/dev/null
        gh api "$api/$id" --method PATCH -F "body=@$notes" --silent
    fi
else
    gh release create "$TAG" --verify-tag --title "$PACKAGE $VERSION" --notes-file "$notes"
fi
