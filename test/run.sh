#!/usr/bin/env bash
set -euo pipefail

: "${SENDTERN_API_KEY:?Use a full-access key for an isolated Sendtern sandbox}"
: "${SENDTERN_BASE_URL:?Use an isolated Sendtern sandbox URL}"
sdk_root=$(cd "$(dirname "$0")/.." && pwd)
repository=https://github.com/Sendtern/sendtern-sdks
go_module=github.com/Sendtern/sendtern-sdks/go
go_tag=v0.2.1
version=$(node -p 'require(process.argv[1]).version' "$sdk_root/node/package.json")
tag=v$version
release=$repository/releases/download/$tag
artifacts=${1:-}
if [[ -n "$artifacts" ]]; then
  artifacts=$(cd "$artifacts" && pwd)
fi

work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
cd "$work"

package() {
  if [[ -n "$artifacts" ]]; then
    printf '%s/%s\n' "$artifacts" "$1"
  else
    printf '%s/%s\n' "$release" "$1"
  fi
}

download() {
  if [[ -n "$artifacts" ]]; then
    cp "$(package "$1")" "$1"
  else
    curl --fail --silent --show-error --location "$(package "$1")" -o "$1"
  fi
}

mkdir node
(
  cd node
  npm install --no-audit --no-fund "$(package "sendtern-sdk-$version.tgz")"
  cp "$sdk_root/test/node.mjs" .
  node node.mjs
)
echo 'OK Node.js and CommonJS'

uv venv --quiet python
uv pip install --quiet --python ./python/bin/python "$(package "sendtern-$version-py3-none-any.whl")"
./python/bin/python "$sdk_root/test/python.py"
echo 'OK Python'

gem_file="sendtern-$version.gem"
download "$gem_file"
GEM_HOME="$work/gems" gem install --no-document --local "$gem_file"
GEM_HOME="$work/gems" ruby "$sdk_root/test/ruby.rb"
echo 'OK Ruby'

mkdir php
(
  cd php
  printf '%s\n' '{}' > composer.json
  if [[ -n "$artifacts" ]]; then
    composer config repositories.sendtern path "$sdk_root"
    composer require 'sendtern/sdk:@dev' 'laravel/framework:^12' --no-interaction --quiet
  else
    composer config repositories.sendtern vcs "$repository"
    composer require "sendtern/sdk:$version" 'laravel/framework:^12' --no-interaction --quiet
  fi
  cp "$sdk_root/test/php.php" .
  php php.php
  echo 'OK PHP'
  php php.php laravel
  echo 'OK Laravel'
)

mkdir go
(
  cd go
  cp "$sdk_root/test/go.go" main.go
  go mod init example.com/sdk-smoke
  if [[ -n "$artifacts" ]]; then
    go mod edit -replace "$go_module=$sdk_root/go"
  fi
  go get "$go_module@$go_tag"
  go run .
)
echo 'OK Go'

mkdir -p rust/src
(
  cd rust
  cargo init --quiet --name sendtern_smoke
  cp "$sdk_root/test/rust.rs" src/main.rs
  if [[ -n "$artifacts" ]]; then
    cargo add sendtern --path "$sdk_root/rust"
  else
    cargo add sendtern --git "$repository" --tag "$tag"
  fi
  cargo add serde_json
  cargo run --quiet
)
echo 'OK Rust'

jar="sendtern-$version.jar"
download "$jar"
java --class-path "$jar" "$sdk_root/test/Smoke.java"
echo 'OK Java'

mkdir dotnet
(
  cd dotnet
  export NUGET_PACKAGES="$work/nuget-packages"
  nuget="Sendtern.$version.nupkg"
  download "$nuget"
  dotnet new console --framework net8.0 --no-restore >/dev/null
  dotnet add package Sendtern --version "$version" --source .
  cp "$sdk_root/test/Program.cs" .
  dotnet run --no-restore
)
echo 'OK .NET'
