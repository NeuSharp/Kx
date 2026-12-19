#!/usr/bin/env bash
# Exercise the selected NuGet file without a project reference or a warm package cache.
set -euo pipefail

package=$1
version=$2
source=$3
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

mkdir "$work/feed" "$work/app"
cp "$source/$package.$version.nupkg" "$work/feed/"
pattern=$package
if [[ "$version" == *-ci.* && -d "$source/dependencies" ]]; then
    cp "$source"/dependencies/*.nupkg "$work/feed/"
    pattern='Kx.*'
fi
cp global.json "$work/"
cp "${4:-tests/consumers/$package.cs}" "$work/app/Program.cs"
cd "$work/app"

# Rehearsals use the local project closure. Releases resolve dependencies publicly.
cat > NuGet.config <<EOF_CONFIG
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="../feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="$pattern" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
EOF_CONFIG

cat > Consumer.csproj <<EOF_PROJECT
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="$package" Version="[$version]" />
  </ItemGroup>
</Project>
EOF_PROJECT

dotnet restore --configfile NuGet.config --packages ../packages
dotnet run --no-restore --configuration Release
