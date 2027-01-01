#!/bin/bash
set -eo pipefail
cd "$(dirname "$0")"; source env.sh
export DOTNET_CLI_USE_MSBUILD_SERVER=0 MSBUILDDISABLENODEREUSE=1 NUGET_CERT_REVOCATION_MODE=offline DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
project="${1:-src/libraries/System.IO.MemoryMappedFiles/tests/System.IO.MemoryMappedFiles.Tests.csproj}"
shift || true
args=(-p:TargetOS=linux -p:TargetArchitecture=x64 -p:Configuration=Release -p:UseLocalTargetingRuntimePack=false -p:UseLocalAppHostPack=false -p:UseLocalILCompilerPack=false -p:UseLocalNativeAotPack=false -p:TestSingleFile=true -p:TestNativeAot=true -p:PublishAot=false -p:PublishSingleFile=false -p:SelfContained=false -p:UseAppHost=false -p:RestoreSources="$PWD/packages" -p:NuGetAudit=false -p:BuildInParallel=false -p:UseSharedCompilation=false -p:RunAnalyzers=false -m:1)
dotnet msbuild "official-runtime/$project" "${args[@]}" "$@"
