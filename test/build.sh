#!/usr/bin/env bash
set -euo pipefail

sdk_root=$(cd "$(dirname "$0")/.." && pwd)
: "${1:?Pass a directory for the release artifacts}"
mkdir -p "$1"
output=$(cd "$1" && pwd)
version=$(node -p 'require(process.argv[1]).version' "$sdk_root/node/package.json")

npm pack "$sdk_root/node" --pack-destination "$output"
uv build --out-dir "$output" "$sdk_root/python"
(
  cd "$sdk_root/ruby"
  gem build sendtern.gemspec --output "$output/sendtern-$version.gem"
)
mvn --batch-mode --no-transfer-progress -f "$sdk_root/java/pom.xml" clean package
cp "$sdk_root/java/target/sendtern-$version.jar" "$output"
dotnet pack "$sdk_root/dotnet/Sendtern.csproj" --configuration Release --output "$output"

(
  cd "$output"
  sha256sum "sendtern-sdk-$version.tgz" "sendtern-$version-py3-none-any.whl" \
    "sendtern-$version.tar.gz" "sendtern-$version.gem" "sendtern-$version.jar" "Sendtern.$version.nupkg" > SHA256SUMS
)
