#!/usr/bin/env bash
# Run from the triggering main checkout, even when the tag selects an older commit.
set -euo pipefail

fail() { echo "Release tag: $*" >&2; exit 1; }

mode=${1:-}
[[ $mode == prepare || $mode == verify ]] || fail "Expected prepare or verify"
[[ $GITHUB_REF == refs/heads/main && $GITHUB_SHA =~ ^[0-9a-f]{40}$ &&
    $(git rev-parse HEAD) == "$GITHUB_SHA" ]] || fail "Check out the triggering main commit"
[[ $mode != prepare || $GITHUB_EVENT_NAME == workflow_dispatch ]] ||
    fail "Only a manual dispatch can create a tag"

# Validate the entire input before exposing any of it to Git or workflow outputs.
ref=$(jq -er --arg event "$GITHUB_EVENT_NAME" '
    if $event == "workflow_dispatch" then
        select(.ref == "main" or .ref == "refs/heads/main") |
        "refs/tags/" + .inputs.product + "/v" + .inputs.version
    elif $event == "repository_dispatch" then
        select(.action == "product-tag-pushed") | .client_payload.push |
        select(.created == true and .deleted == false and .forced == false and .before == ("0" * 40)) |
        .ref
    else empty end |
    select(test("\\Arefs/tags/[a-z][a-z0-9-]*/v(0|[1-9][0-9]*)(\\.(0|[1-9][0-9]*)){2}\\z"))
' "$GITHUB_EVENT_PATH") || fail "Expected a new product/vMAJOR.MINOR.PATCH tag or a manual release on main"
tag=${ref#refs/tags/}
product=${tag%/*}
version=${tag#*/v}
package=$(jq -er --arg key "$product" '
    .[$key] | strings | select(test("\\AKx(\\.[A-Za-z0-9]+)+\\z"))
' .github/ci/products.json) || fail "Unknown product or invalid package ID for $product"

git fetch --quiet --no-tags origin refs/heads/main
main=$(git rev-parse FETCH_HEAD)
check_source() {
    if ! git merge-base --is-ancestor "$1" "$main" || ! git merge-base --is-ancestor "$1" "$GITHUB_SHA"; then
        fail "The release commit must be on both the triggering and current main"
    fi
    git cat-file blob "$1:.github/ci/products.json" | jq -e --arg key "$product" --arg id "$package" \
        '.[$key] == $id' >/dev/null || fail "Product registration differs at the release commit"
    [[ $(git cat-file -t "$1:src/$package/$package.csproj") == blob ]] ||
        fail "Missing $package project at the release commit"
}

if [[ $mode == prepare ]]; then
    check_source "$GITHUB_SHA"
    existing=$(git ls-remote --refs origin "$ref")
    if [[ -z $existing ]]; then
        git -c user.name='github-actions[bot]' -c user.email='41898282+github-actions[bot]@users.noreply.github.com' \
            tag --no-sign -a "$tag" "$GITHUB_SHA" -m "Release $tag"
        git push origin "$ref:$ref"
    fi
fi

# Fetch the live ref without trusting a cached tag. Reject lightweight, nested and renamed tags.
git fetch --quiet --no-tags origin "$ref"
oid=$(git rev-parse FETCH_HEAD)
commit=$(git rev-parse 'FETCH_HEAD^{commit}')
header=$(git cat-file tag "$oid" | sed -n '1,3p') || fail "Expected an annotated tag"
[[ $header == "$(printf 'object %s\ntype commit\ntag %s' "$commit" "$tag")" ]] ||
    fail "Annotation must name $tag and point directly to the commit"
if [[ $GITHUB_EVENT_NAME == workflow_dispatch ]]; then
    [[ $commit == "$GITHUB_SHA" ]] || fail "$tag already points at a different commit"
else
    jq -e --arg oid "$oid" --arg commit "$commit" '
        .client_payload.push | .tag_oid == $oid and
        (.sha == $oid or .sha == $commit) and (.after == $oid or .after == $commit)
    ' "$GITHUB_EVENT_PATH" >/dev/null || fail "Live tag differs from the forwarded push"
fi
[[ ${RELEASE_TAG_OID:-$oid} == "$oid" && ${RELEASE_SOURCE_SHA:-$commit} == "$commit" ]] ||
    fail "Tag or source changed after validation"
check_source "$commit"

printf 'product=%s\npackage=%s\nversion=%s\ntag=%s\ntag_oid=%s\ncommit=%s\n' \
    "$product" "$package" "$version" "$tag" "$oid" "$commit" >> "$GITHUB_OUTPUT"
