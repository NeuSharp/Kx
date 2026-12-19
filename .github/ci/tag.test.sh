#!/usr/bin/env bash
# Exercise both release entry points using an isolated local origin.
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
script="$root/.github/ci/tag.sh"
temp=$(mktemp -d)
trap 'find "$temp" -depth -delete' EXIT
export GIT_ALLOW_PROTOCOL=file GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
git init -q --bare -b main "$temp/origin.git"
git init -q -b main "$temp/work"
cd "$temp/work"
git config user.name Tester
git config user.email test@example.com
git config advice.nestedTag false
git remote add origin "$temp/origin.git"

project() {
    mkdir -p "src/$1"
    cat > "src/$1/$1.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <IsPackable>${2:-true}</IsPackable>
  </PropertyGroup>
</Project>
EOF
}
mkdir -p .github/ci
cp "$root/global.json" .
project Kx.Hello
project Kx.Other
echo '{"hello":"Kx.Hello","other":"Kx.Legacy","newer":"Kx.Newer"}' > .github/ci/products.json
git add .
git commit -qm "Legacy registration"
legacy_sha=$(git rev-parse HEAD)
for product in hello other newer; do
    git tag -a "$product/v0.0.1" -m "Legacy tag"
done
git rm -q .github/ci/products.json
mkdir -p .github/ci
cp "$root/.github/ci/projects.mjs" .github/ci/
project Kx.Newer
project Kx.Disabled false
git add .
git commit -qm "Discover projects from MSBuild"
git push -q origin main
source_sha=$(git rev-parse HEAD)
export GITHUB_REF=refs/heads/main GITHUB_SHA="$source_sha"
export GITHUB_EVENT_PATH="$temp/event.json" GITHUB_OUTPUT="$temp/output"
unset RELEASE_TAG_OID RELEASE_SOURCE_SHA

manual() {
    export GITHUB_EVENT_NAME=workflow_dispatch
    jq -n --arg product "$1" --arg version "$2" --arg resume "${3:-false}" \
        '{ref:"main", inputs:{$product, $version, $resume}}' > "$GITHUB_EVENT_PATH"
}
forward() {
    export GITHUB_EVENT_NAME=repository_dispatch
    jq -n --arg tag "$1" --arg oid "$(git rev-parse "$1")" --arg sha "$(git rev-parse "$1^{}")" '
        {action:"product-tag-pushed", client_payload:{push:{
            ref:("refs/tags/" + $tag), before:("0" * 40), after:$oid, tag_oid:$oid,
            created:true, deleted:false, forced:false, sha:$sha
        }}}' > "$GITHUB_EVENT_PATH"
}
reject() {
    if bash "$script" "$1" > "$temp/log" 2>&1; then
        echo "Unexpectedly accepted $2" >&2
        exit 1
    fi
}

for invalid in '01.2.3' '1.2' '1.2.3-rc.1' '1.2.3+build' $'1.2.3\n'; do
    manual hello "$invalid"
    reject prepare "version $invalid"
done
for invalid in '../hello' 'Hello' 'hello/v2' $'hello\n'; do
    manual "$invalid" 1.2.3
    reject prepare "malformed product $invalid"
done
manual disabled 1.2.3
reject prepare "non-packable project"
manual missing 1.2.3
reject prepare "missing project"
manual hello 1.2.3 true
reject prepare "creating a tag during recovery"
reject verify "resuming an absent tag"
manual hello 1.2.3 invalid
reject prepare "invalid resume flag"
manual hello 1.2.3
reject recheck "rechecking an absent tag"
[[ -z $(git ls-remote --tags origin) ]]

git push -q origin --tags
manual hello 0.0.1 true
GITHUB_OUTPUT="$temp/legacy" bash "$script" verify
grep -Fxq "commit=$legacy_sha" "$temp/legacy"
manual other 0.0.1 true
reject verify "changed legacy registration"
manual newer 0.0.1 true
reject recheck "missing project at the legacy commit"

manual hello 0.1.0
tag=hello/v0.1.0
reject verify "absent tag"
GITHUB_REF=refs/heads/other reject prepare "wrong branch"
bash "$script" prepare
oid=$(git rev-parse "$tag")
diff -u - "$GITHUB_OUTPUT" <<EOF
product=hello
package=Kx.Hello
version=0.1.0
tag=$tag
tag_oid=$oid
commit=$source_sha
EOF
cp "$GITHUB_OUTPUT" "$temp/original"
bash "$script" prepare
RELEASE_TAG_OID=$oid bash "$script" verify
RELEASE_TAG_OID=$source_sha reject verify "different annotation"
manual other 0.1.0
bash "$script" prepare
[[ $(git rev-parse other/v0.1.0) != "$oid" ]]
manual hello 0.1.0
git commit --allow-empty -qm "Advance main"
git push -q origin main
GITHUB_SHA=$(git rev-parse HEAD)
reject prepare "tag at a previous commit"
reject verify "unrequested recovery"
GITHUB_OUTPUT="$temp/recheck" bash "$script" recheck
diff -u "$temp/original" "$temp/recheck"
manual hello 0.1.0 true
GITHUB_OUTPUT="$temp/resume" bash "$script" prepare
diff -u "$temp/original" "$temp/resume"
RELEASE_TAG_OID=$oid RELEASE_SOURCE_SHA=$source_sha bash "$script" verify
RELEASE_SOURCE_SHA=$GITHUB_SHA reject verify "wrong recovery commit"
[[ $(git ls-remote --refs origin "refs/tags/$tag" | cut -f1) == "$oid" ]]

forward "$tag"
reject prepare "tag creation from a forwarded push"
reject recheck "recheck from a forwarded push"
RELEASE_TAG_OID=$oid RELEASE_SOURCE_SHA=$source_sha bash "$script" verify
RELEASE_SOURCE_SHA=$GITHUB_SHA reject verify "different pinned source"
for change in 'forced = true' 'deleted = true' 'created = false' 'before = "changed"' 'after = "changed"'; do
    jq ".client_payload.push.$change" "$GITHUB_EVENT_PATH" > "$temp/modified.json"
    GITHUB_EVENT_PATH="$temp/modified.json" reject verify "push with $change"
done
git tag -fa "$tag" -m "Replaced annotation" "$source_sha"
git push -q origin "+refs/tags/$tag"
reject verify "moved annotation at the same commit"
manual hello 0.1.0 true
RELEASE_TAG_OID=$oid reject verify "replaced recovery annotation"
RELEASE_TAG_OID=$oid reject recheck "replaced recheck annotation"

git tag hello/v1.0.0
git tag -a hello/v1.1.0 -m "Nested" "$tag"
git tag -a hello/v1.2.0 -m "On main"
git tag hello/v1.3.0 hello/v1.2.0
git switch -qc side
git commit --allow-empty -qm "Outside main"
git tag -a hello/v1.4.0 -m "On side branch"
git switch -q main
git push -q origin --tags
for invalid in hello/v1.0.0 hello/v1.1.0 hello/v1.3.0 hello/v1.4.0; do
    forward "$invalid"
    reject verify "lightweight, nested, renamed or off-main tag $invalid"
    manual hello "${invalid#hello/v}" true
    reject verify "recovery with invalid tag $invalid"
    reject recheck "platform recheck with invalid tag $invalid"
done
echo "Release tag checks passed."
