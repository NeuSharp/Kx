#!/usr/bin/env bash
# Run from the repository root, with the same inputs locally and in Actions.
set -euo pipefail

package=$1
version=$2
packable=$3
dependencies=${4:-}
tools=$(dirname "$0")
# The runner's VERSION environment variable otherwise sets MSBuild's Version on every project.
unset VERSION
[[ "$package" =~ ^Kx(\.[A-Za-z0-9]+)+$ && "$packable" =~ ^(true|false)$ ]] || exit 1
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-ci\.[0-9]+\.[0-9]+)?$ ]] || exit 1
library="src/$package/$package.csproj"
tests="tests/$package.Tests/$package.Tests.csproj"
props=(-p:Configuration=Release)
if [[ "$version" == *-ci.* ]]; then
    # This private feed is isolated to the rehearsal. Nothing in it is published.
    props+=("-p:Version=$version")
elif [[ -f .github/ci/products.json ]]; then
    # Tags from before project discovery used the global Version property.
    props+=("-p:Version=$version")
else
    props+=("-p:KxReleasePackage=$package" "-p:KxReleaseVersion=$version")
    mkdir -p artifacts
    node "$tools/projects.mjs" versions "$package" "$version" > artifacts/dependencies.props
    props+=("-p:KxDependencyVersions=$PWD/artifacts/dependencies.props")
fi

dotnet restore "$tests" --locked-mode "${props[@]}"
dotnet format "$library" --verify-no-changes --no-restore
dotnet format "$tests" --verify-no-changes --no-restore
dotnet build "$tests" --no-restore "${props[@]}"
dotnet test --project "$tests" -c Release --no-build --minimum-expected-tests 1 \
    --report-trx --coverage --coverage-output-format cobertura --results-directory artifacts/results
if [[ "$packable" == false ]]; then exit 0; fi

dotnet format whitespace "tests/consumers/$package.cs" --verify-no-changes
dotnet pack "$library" --no-build "${props[@]}" --output artifacts/packages
dotnet run --file "$tools/verify-package.cs" -- artifacts/packages "$package" "$version" "$(git rev-parse HEAD)"

if [[ -n "$dependencies" ]]; then
    [[ "$version" == *-ci.* ]] || exit 1
    read -ra ids <<< "$dependencies"
    for id in "${ids[@]}"; do
        [[ "$id" =~ ^Kx(\.[A-Za-z0-9]+)+$ && "$id" != "$package" ]] || exit 1
        dotnet pack "src/$id/$id.csproj" --no-build "${props[@]}" --output artifacts/packages/dependencies
    done
fi
