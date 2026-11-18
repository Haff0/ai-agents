#!/usr/bin/env bash
set -euo pipefail
dotnet build Golden.csproj -c Release --nologo --verbosity quiet
