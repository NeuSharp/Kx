#!/usr/bin/env bash
# Run from the triggering main checkout, even when the tag selects an older commit.
set -euo pipefail

fail() { echo "Release tag: $*" >&2; exit 1; }

mode=${1:-}
[[ $mode == prepare || $mode == verify || $mode == recheck ]] || fail "Expected prepare, verify or recheck"
[[ $GITHUB_REF == refs/heads/main && $GITHUB_SHA =~ ^[0-9a-f]{40}$ &&
    $(git rev-parse HEAD) == "$GITHUB_SHA" ]] || fail "Check out the triggering main commit"

# Both recovery and platform rechecks must reuse an existing annotation.
resume=false
if [[ $GITHUB_EVENT_NAME == workflow_dispatch ]]; then
    resume=$(jq -er '(.inputs.resume // false | tostring) | select(. == "true" or . == "false")' \
        "$GITHUB_EVENT_PATH") || fail "Expected a boolean resume input"
    if [[ $mode == recheck ]]; then resume=true; fi
elif [[ $mode != verify ]]; then
    fail "Only manual dispatches can prepare or recheck a tag"
fi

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

git fetch --quiet --no-tags origin refs/heads/main
main=$(git rev-parse FETCH_HEAD)
git merge-base --is-ancestor "$GITHUB_SHA" "$main" || fail "Triggering revision is no longer on main"

package=''
check_source() {
    if ! git merge-base --is-ancestor "$1" "$main" || ! git merge-base --is-ancestor "$1" "$GITHUB_SHA"; then
        fail "The release commit must be on both the triggering and current main"
    fi
    # Evaluate only the trusted main checkout, even when resuming a previous release.
    if [[ -z $package ]]; then
        package=$(node .github/ci/projects.mjs resolve "$product") || fail "Cannot resolve product $product"
        [[ $package =~ ^Kx(\.[A-Za-z0-9]+)+$ ]] || fail "Invalid package ID for $product"
    fi
    local project="src/$package/$package.csproj"
    [[ $(git ls-tree "$1" -- "$project") =~ ^100(644|755)[[:space:]]blob[[:space:]] ]] ||
        fail "Missing $package project at the release commit"
    if [[ $1 != "$GITHUB_SHA" ]] && git cat-file -e "$1:.github/ci/products.json" 2>/dev/null; then
        git cat-file blob "$1:.github/ci/products.json" | jq -e --arg key "$product" --arg id "$package" \
            '.[$key] == $id' >/dev/null || fail "Product registration differs at the release commit"
    fi
}

if [[ $mode == prepare && $resume == false ]]; then
    check_source "$GITHUB_SHA"
    existing=$(git ls-remote --refs origin "$ref")
    if [[ -z $existing ]]; then
        git -c user.name='github-actions[bot]' -c user.email='41898282+github-actions[bot]@users.noreply.github.com' \
            tag --no-sign -a "$tag" "$GITHUB_SHA" -m "Release $tag"
        git push origin "$ref:$ref"
    fi
fi

# Fetch the live ref without trusting a cached tag. Reject lightweight, nested and renamed tags.
git fetch --quiet --no-tags origin "$ref" || fail "Cannot fetch the existing tag $tag"
oid=$(git rev-parse FETCH_HEAD)
commit=$(git rev-parse 'FETCH_HEAD^{commit}')
header=$(git cat-file tag "$oid" | sed -n '1,3p') || fail "Expected an annotated tag"
[[ $header == "$(printf 'object %s\ntype commit\ntag %s' "$commit" "$tag")" ]] ||
    fail "Annotation must name $tag and point directly to the commit"
if [[ $GITHUB_EVENT_NAME == workflow_dispatch ]]; then
    [[ $resume == true || $commit == "$GITHUB_SHA" ]] || fail "$tag already points at a different commit"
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
