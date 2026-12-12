#!/bin/bash
# Resolve the application reference without restoring unrelated dependencies.
set -euo pipefail
version=$(dotnet msbuild Wayfarer.csproj -getItem:PackageReference |
  jq -er '.Items.PackageReference[] | select(.Identity=="Microsoft.Playwright").Version')
dotnet publish .github/arm681/Probe.csproj -p:DriverVersion="$version" -c Release -o "$1"
jq -e --arg key "Microsoft.Playwright/$version" '.libraries[$key].sha512' "$1/Probe.deps.json"
jq '.browsers[] | select(.name=="chromium-headless-shell")' "$1/.playwright/package/browsers.json"
