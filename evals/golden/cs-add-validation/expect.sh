#!/usr/bin/env bash
set -euo pipefail
case_dir="$(cd "$(dirname "$0")" && pwd)"
export EVAL_WORKSPACE="$PWD"
dotnet build "$case_dir/checks/Checks.csproj" -c Release --nologo --verbosity quiet -p:EvalWorkspace="$PWD" -p:BaseIntermediateOutputPath="$PWD/.eval-check-obj/" -p:OutputPath="$PWD/.eval-check-bin/"
dotnet "$PWD/.eval-check-bin/Checks.dll"
