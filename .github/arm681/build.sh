#!/bin/bash
# Add observation only in the transient VM build, at the three already-loaded page boundaries.
set -euo pipefail
cp .github/arm681/Observe.cs Services/Observe.cs
sed -i '/\/\/ Omit profile photos/i\        await Observe.PageAsync(page, "thumbnail");' Services/TripMapThumbnailGenerator.cs
sed -i '/\/\/ The print page/i\        await Observe.PageAsync(page, "map");' Services/MapSnapshotService.cs
sed -i '/var pdfBytes = await page.PdfAsync/i\        await Observe.PageAsync(page, "pdf");' Services/TripExportService.Pdf.cs
git diff -- Services
dotnet build tests/Wayfarer.Tests -c Release
dotnet publish Wayfarer.csproj -c Release -r linux-arm64 --self-contained false -o "$1"
jq '.browsers[]|select(.name=="chromium-headless-shell")' "$1/.playwright/package/browsers.json"
sudo mkdir /wayfarer-681/tests
sudo cp -a tests/Wayfarer.Tests/bin/Release/net10.0/. /wayfarer-681/tests/
sudo chown -R root:root /wayfarer-681/tests
sudo chmod -R a+rX,go-w /wayfarer-681/tests
