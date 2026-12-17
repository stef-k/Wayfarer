"""Deterministic offline PR evidence owners for the existing required CI checks."""

import argparse
from fnmatch import fnmatchcase
import os
from pathlib import Path
import re
import subprocess


# The gate must prove itself, including publication/runner wiring and local actions.
GATE_OWNERS = ('.github/workflows/*', '.github/actions/*', 'tools/ci/application_image_scope.py',
               'deployment/check-trust.sh', 'tools/ci/bootstrap-pip.sh')
# Dedicated safety tests are also client files, but require only the cleanup matrix.
# Legacy PowerShell patterns retain deletion ownership in migration diffs; no scripts are invoked.
CLEANUP_OWNERS = (
    'tools/test-artifact-paths.*', 'tools/test-cleanup.mjs', 'tests/client/testCleanup.test.mjs',
    'tools/coverage-report*.ps1', 'tools/coverage_report.py', 'tools/tests/test_coverage_report.py',
    'tools/test_artifact_paths.py', 'tools/browser_processes.py',
    'tools/tests/test_test_artifact_paths.py', 'tools/tests/test_browser_processes.py',
    'tools/tests/test_browser_e2e.py',
)
# These files are imported by setup/readiness, recovery inspection and managed update.
# Their shared responsibilities cannot safely be separated by changed paths alone.
LIFECYCLE_SHARED = (
    'Program.cs', 'CommandLine/LifecycleCli.cs', 'CommandLine/RecoverySourceCli.cs',
    'CommandLine/DataProtectionCli.cs', 'Util/QuartzSchemaInstaller.cs',
    'Util/QuartzSnapshot.cs', 'Scripts/tables_postgres.sql',
    'Services/ApplicationConfiguration.cs', 'Services/ApplicationReadiness.cs',
    'Services/DatabaseSecret.cs', 'Services/StoragePaths.cs', 'Models/Options/StorageOptions.cs',
    'Services/LocationProviders/DataProtectionAuthority.cs',
    'Services/LocationProviders/StableIdentityReadiness.cs',
    'Services/LocationProviders/StableIdentityPreparation.cs',
    'Services/LocationProviders/LegacyCredentialPreparationCodec.cs',
    'Services/LocationProviders/PersonalProviderCredentialService.cs',
    'Services/QuartzHostedService.cs', 'Services/TrustedProxyConfiguration.cs',
    'Models/ApplicationDbContext*.cs', 'Models/Configuration/*', 'Models/LocationProviders/*',
    'Models/ApplicationUser.cs', 'Models/ApplicationSettings.cs', 'Models/ActivityType.cs',
    'appsettings*.json',
    'tools/WayfarerCtl/Program.cs', 'tools/WayfarerCtl/Cli.cs',
    'tools/WayfarerCtl/Deployment.cs', 'tools/WayfarerCtl/ActiveStorage.cs',
    # Fresh setup consumes purge tombstones; retained start reactivates Preserved state.
    'tools/WayfarerCtl/Setup.cs', 'tools/WayfarerCtl/DeploymentLifecycle.cs',
    'tools/WayfarerCtl/ProcessRunner.cs', 'tools/WayfarerCtl/ProtectedFiles.cs',
    'tools/WayfarerCtl/Preflight.cs', 'tools/WayfarerCtl/Release*.cs',
    'tools/WayfarerCtl/PublicRelease.cs',
    'tools/release/bundle.py', 'tools/release/public_bundle.py',
    'tools/release/caddy.py', 'tools/release/caddy-replacement.json',
    'tools/compose/qualify.py', 'tools/compose/qualify_ctl.py',
)
# Global/package inputs can alter native payloads and schema/browser dependencies.
# Version.props is deliberately separate: changing only version identity is neutral.
SHARED_BUILD = (
    'Wayfarer.csproj', 'Directory.*.props', 'Directory.*.targets',
    '*/Directory.*.props', '*/Directory.*.targets', '*packages.lock.json',
    '*nuget.config', '*NuGet.Config', '*NuGet.config', '*global.json',
)
# The image helper is a native application dependency, including its locked build and notices.
IMAGE_HELPER_OWNERS = (
    'tools/image-helper/*', 'Util/ImageHelperSupervisor.cs', 'Util/ImageTransform.cs',
    'Util/ImageProxyHelper.cs', 'Util/DecodedImageResourceLimits.cs',
)
# Either shared browser owner can change effective launch on both architectures.
BROWSER_LAUNCH = ('Services/BrowserWorkflow.cs', 'Services/BrowserRuntime.cs')
# Explicit ABI, platform/RID, OCI-selection and native qualification owners.
NATIVE_OWNERS = IMAGE_HELPER_OWNERS + BROWSER_LAUNCH + (
    'Dockerfile', '.dockerignore',
    'tools/release/image.py', 'tools/release/image-smoke.sh',
    'tools/release/db_image.py', 'tools/release/database-release.json',
    'tools/release/bundle.py', 'tools/release/public_bundle.py',
    'tools/release/caddy.py', 'tools/release/caddy-replacement.json', 'deploy/compose/db/*',
    # Shipped native payload projects; local browser seed fixtures have no native contract.
    'tools/WayfarerCtl/WayfarerCtl.csproj', 'tools/WayfarerRecovery/WayfarerRecovery.csproj',
    'tools/WayfarerRecoverySource/WayfarerRecoverySource.csproj',
    'tools/WayfarerRecovery/NativePlatform.cs',
    'tools/WayfarerRecovery/SafeDirectory.cs', 'tools/WayfarerRecovery/RecoveryLock.cs',
    'tools/WayfarerRecovery/WorkerCli.cs', 'tools/WayfarerRecovery/WorkerConfiguration.cs',
    'tools/WayfarerRecovery/RestoreWorker.cs',
    'tools/WayfarerCtl/Preflight.cs', 'tools/WayfarerCtl/Deployment.cs',
    'tools/WayfarerCtl/ProtectedFiles.cs', 'tools/WayfarerCtl/BackupConfiguration.cs',
    'tools/WayfarerCtl/RestorePreparation.cs', 'tools/WayfarerCtl/ReleaseManifest.cs',
    'tools/WayfarerCtl/ReleaseImages.cs', 'tools/WayfarerCtl/PublicRelease.cs',
    'tools/compose/qualify.py', 'tools/compose/qualify_ctl.py',
    'tools/compose/qualify_recovery.py', 'tools/compose/lock-probe/*',
    'package.json', 'package-lock.json', '.nvmrc', '.npmrc',
)
# Plain path patterns map current product contracts; '*' includes nested paths.
OWNERS = {
    'dotnet': IMAGE_HELPER_OWNERS + (
        'docs/*.json', 'docs/*.config', 'Resources/WebLocales.json', 'tools/release/caddy-replacement.json', '*.cs', '*.cshtml', '*.razor', '*.csproj', '*.props', '*.targets', '*.pubxml',
        '*.sln', '*.slnx', '*.resx', '*.sql', '*packages.lock.json',
        '*nuget.config', '*NuGet.Config', '*NuGet.config', '*global.json',
        '.config/dotnet-tools.json', 'appsettings*.json',
    ),
    # Derived from every RequiresPlaywright test's production calls and file imports.
    'playwright': (
        'Services/Browser*.cs', 'Services/TripMapThumbnailGenerator*.cs',
        'Services/ITripMapThumbnailGenerator.cs', 'Services/TripExportService.Pdf.cs',
        'Services/MapSnapshotService.cs', 'Util/RichNotes.cs', 'Util/HtmlHelpers.cs',
        'Util/TileProviderAttribution.cs', 'Services/ApplicationSettingsService.cs',
        'Views/Shared/_Layout.cshtml*', 'Views/Shared/_EmbedLayout.cshtml*',
        'Views/_ViewImports.cshtml', 'Views/_ViewStart.cshtml',
        'Views/Trip/Viewer.cshtml', 'Views/Trip/Print.cshtml', 'Views/Trip/Partials/*',
        'wwwroot/js/localization/messages.js', 'wwwroot/js/util/notes-images.js',
        'wwwroot/js/util/group-web-messages.js', 'wwwroot/js/embeddedMap.js', 'wwwroot/js/Trip/tripPopupBuilder.js',
        'wwwroot/js/util/feature-metadata.js', 'wwwroot/js/Areas/User/Groups/Index.js',
        'wwwroot/lib/leaflet/*',
        'tests/Wayfarer.Tests/Services/BrowserCaptureBoundaryTests.cs',
        'tests/Wayfarer.Tests/Services/TripMapThumbnailGeneratorTests.cs',
        'tests/Wayfarer.Tests/Services/PublishedReadOnlyRuntimeTests.cs',
        'tests/Wayfarer.Tests/Views/TileAttributionLayoutRenderingTests.cs',
        'tests/Wayfarer.Tests/Util/RichNotesTests.cs',
        'tests/Wayfarer.Tests/Infrastructure/PlaywrightEnvironmentTestCollection.cs',
        'CommandLine/PlaywrightCli.cs', 'tests/Wayfarer.Tests/Tools/PlaywrightCliTests.cs',
        'tools/playwright_metadata.py', 'tools/tests/test_playwright_metadata.py',
        'tests/Wayfarer.Tests/Wayfarer.Tests.csproj', 'Program.cs',
    ) + SHARED_BUILD,
    'frontend': (
        '.nvmrc', '.npmrc', 'package.json', 'package-lock.json', 'frontend.config.yaml',
        'ClientApps/*', 'wwwroot/css/*', 'wwwroot/js/*', 'tests/client/*',
        'vite.config.*', 'tsconfig*.json', 'playwright*.config.*',
        'tools/build-*.mjs', 'tools/trip-editor-asset-smoke.mjs',
        'tools/browser_e2e.py', 'tools/browser-e2e.mjs', 'tests/e2e/shared-layout/*',
    ),
    'cleanup_safety': CLEANUP_OWNERS + (
        'package.json', 'package-lock.json', '.nvmrc', '.npmrc',
        'tools/trip-editor-asset-smoke.mjs', 'tools/browser_e2e.py', 'tools/browser-e2e.mjs',
        'tools/playwright_metadata.py', 'tools/tests/test_playwright_metadata.py',
    ),
    'release_tooling': (
        'tools/release/caddy-replacement.json', 'tools/release/INSTALL.md', 'tools/release/*.py', 'tools/release/tests/*', 'tools/release/database-release.json',
        'deploy/compose/compose.yaml', 'deploy/compose/external.yaml', 'deploy/compose/caddy/*',
        'tools/WayfarerCtl/ReleaseManifest.cs', 'Version.props', 'CHANGELOG.md',
    ),
    'app_image': IMAGE_HELPER_OWNERS + BROWSER_LAUNCH + (
        'Dockerfile', '.dockerignore', 'Version.props', 'Services/AppVersionProvider.cs',
        'CommandLine/AppVersionCli.cs',
        'tools/release/image.py', 'tools/release/image-smoke.sh',
        'package.json', 'package-lock.json', '.nvmrc', '.npmrc', 'frontend.config.yaml',
        'vite.config.*', 'tsconfig*.json', 'tools/build-*.mjs',
    ) + SHARED_BUILD,
    # Native C# browser launch is exercised by qualify.py's thumbnail/PDF routes;
    # image-smoke.sh launches JS Chromium and cannot prove BrowserWorkflow's ARM branch.
    # The ingress driver uses the production image's browser in AMD64 Compose qualification.
    'db_compose': BROWSER_LAUNCH + ('deploy/compose/*', 'tools/release/db_image.py',
                   'tools/release/database-release.json',
                   'tools/compose/managed_ingress.mjs',
                   'tools/compose/qualify_sse.py', 'tools/compose/sse-probe/*'),
    'operator': ('tools/WayfarerCtl/*', 'tools/compose/qualify_caddy_replacement.py',
                 'tools/compose/qualify_ingress_inputs.py', 'tools/compose/qualify_web_lifecycle.py',
                 'tools/release/caddy.py', 'tools/release/caddy-replacement.json', 'tools/release/bundle.py',
                 'tools/release/public_bundle.py', 'tools/release/INSTALL.md'),
    'recovery': (
        'tools/WayfarerRecovery/*', 'tools/WayfarerRecoverySource/*',
        'tools/WayfarerCtl/Backup*.cs', 'tools/WayfarerCtl/Restore*.cs',
        'tools/WayfarerCtl/Uninstall*.cs',
        'tools/compose/qualify_recovery.py', 'tools/compose/qualify_restore*.py',
        'tools/compose/qualify_release.py', 'tools/compose/recovery-probe/*',
        'tools/compose/lock-probe/*',
    ),
    # Uninstall owns the joined setup/backup/update/restore/removal/reinstall journey.
    'update': ('tools/WayfarerCtl/Update*.cs', 'tools/WayfarerCtl/Uninstall*.cs',
               'tools/compose/qualify_update.py',
               'Migrations/*') + LIFECYCLE_SHARED + SHARED_BUILD,
    'arm64': NATIVE_OWNERS + SHARED_BUILD,
}
DOMAINS = tuple(OWNERS)
SELECTORS = DOMAINS + ('replacement', 'planning', 'helper', 'refresh')
# The separate native pair builds its own substrate. Generic diagnostics do not own ingress.
# Only the published replacement journey exercises these Web POSTs, the
# antiforgery form, receipt credential and protected Trip/Region commit.
WEB_WRITERS = (
    'Areas/User/Controllers/TripImportController.cs', 'Areas/Api/Controllers/TripCompositionController.cs',
    'Areas/Api/Controllers/TripMetadataReceiptRoutes.cs', 'Areas/User/Views/Trip/Create.cshtml',
    'Areas/User/Views/_ViewStart.cshtml', 'Areas/User/Views/_ViewImports.cshtml', 'Views/Shared/_UserNav.cshtml',
    'Models/Trip.cs', 'Models/Region.cs', 'Util/ImageProxyHelper.cs',
    'Services/TripShellCreation.cs', 'Services/LocationDeletionFence.cs', 'Services/TripMetadataMutationService.cs',
)
INGRESS = WEB_WRITERS + (
    # Both transitions bootstrap Identity, sign in and render Admin Users with the retained cookie.
    'CommandLine/LifecycleCli.cs', 'Services/LocationProviders/DataProtectionAuthority.cs',
    'Services/IdentityPasswordPolicy.cs', 'Services/IdentityAttemptAdmission.cs', 'Services/ActiveAccountCookie.cs',
    'Services/ApiTokenAdmissionFilter.cs', 'Services/IncomingApiTokenResolver.cs',
    # The scoped Identity store resolves the application's registered context factory.
    'Models/ApplicationUser.cs', 'Models/ApplicationDbContext.cs', 'Models/ApplicationDbContextSeed.cs',
    'Services/LocationEnrichment/LocationEnrichmentExecutionAuthority.cs',
    'Areas/Identity/Pages/Account/Login.cshtml', 'Areas/Identity/Pages/Account/Login.cshtml.cs',
    'Areas/Identity/Pages/Account/_ViewImports.cshtml', 'Areas/Identity/Pages/_ViewImports.cshtml',
    'Areas/Identity/Pages/_ViewStart.cshtml', 'Areas/Identity/Pages/_ValidationScriptsPartial.cshtml',
    'Localization/WebLocalization.cs', 'Localization/IdentityFeedback.cs', 'Localization/IdentityValidationMetadata.cs',
    'Localization/WebIdentityErrorDescriber.cs', 'Localization/WebMessages.cs', 'Localization/WebLocales.cs',
    'Controllers/BaseController.cs', 'Areas/Admin/Controllers/UsersController.cs', 'Models/ViewModels/UserViewModel.cs',
    'Areas/Admin/Views/_ViewStart.cshtml', 'Areas/Admin/Views/_ViewImports.cshtml', 'Areas/Admin/Views/Users/Index.cshtml',
    'Views/Shared/Accounts/_UserList.cshtml', 'Views/_ViewImports.cshtml', 'Views/Shared/_Layout.cshtml',
    'Views/Shared/_LoginPartial.cshtml', 'Views/Shared/_AdminNav.cshtml', 'Views/Shared/_LanguageSelector.cshtml',
    'Views/Shared/_SiteAlert.cshtml', 'Views/Shared/_WebLocale.cshtml',
    # Preserve the broader dispatch, controller and receipt boundaries below.
    'Program.cs', 'Areas/Api/Controllers/TripEditorController*', 'Areas/Api/Controllers/TripPlanningController*',
    'Areas/Api/Controllers/RequireTripStructureDispatchAttribute.cs', 'Areas/Api/Controllers/RejectLegacyWebLifecycleAttribute.cs',
    'deploy/compose/compose.yaml', 'deploy/compose/external.yaml', 'deploy/compose/caddy/*',
    'Util/QuartzSnapshot.cs', 'tools/WayfarerCtl/*', 'tools/WayfarerRecovery*/*', 'tools/compose/qualify_ingress_inputs.py',
    'tools/compose/qualify_web_lifecycle.py', 'tools/compose/qualify_caddy_replacement.py',
    'tools/compose/qualify_update.py', 'tools/compose/qualify_ctl.py', 'tools/compose/qualify.py',
    'tools/release/native_evidence.py', 'tools/release/receipt_evidence.py', 'tools/release/inspection/*',
    'tools/release/proxy_evidence.py', 'tools/release/recovery_materials.py', 'tools/release/hosted*.py', 'tools/release/qualification*.py',
    'tools/release/caddy*', 'tools/release/bundle.py', 'tools/release/public_bundle.py',
    'Services/*TripDispatch*', 'Services/TripMetadataReceipts/*', 'Areas/Api/Controllers/TripLifecycle*',
    'tools/release/recovery_evidence.py', 'tools/release/image.py', 'tools/release/database-release.json',
    'tools/compose/qualify_recovery.py', 'tools/compose/qualify_restore_lifecycle.py',
    'tools/compose/qualify_restore_cancellation.py', 'Middleware/*Dispatch*', 'Areas/User/Controllers/TripController*',
    'Migrations/*SegmentProviderDurationBasis*', 'Services/TrustedProxyConfiguration.cs',
)


def matches(path, patterns):
    """Match repository-relative paths without consulting their current existence."""
    return any(fnmatchcase(path, pattern) for pattern in patterns)


def material(path):
    """Classify before consulting disk so deletions and both sides of renames participate."""
    # The Web SDK removes test/tool Compile and Content but still embeds resources.
    if path.lower().endswith('.resx'):
        return 'payload'
    if path == 'Version.props':
        return 'identity'
    if path.startswith(('tests/', 'tools/tests/', 'tools/ci/tests/',
                        'tools/compose/tests/', 'tools/release/tests/')):
        return None
    if path.endswith('.md') and ('/' not in path or path.startswith(('docs/', 'deployment/'))):
        return None
    # Project-root prose is an unshipped SDK None item. Docker allowlists only
    # helper build inputs here. Keep nested helper sources and shipped INSTALL.md.
    if path.endswith('.md') and path.rpartition('/')[0] in (
            'tools/WayfarerCtl', 'tools/WayfarerRecovery', 'tools/WayfarerRecoverySource', 'tools/image-helper'):
        return None
    if path.startswith('tools/'):
        # Ancestor imports, SDK selection and restore inputs apply to native builds.
        if path.count('/') == 1 and path.lower().endswith(('.props', '.targets', '.config', '.json', '.rsp',
                                                            '.editorconfig', '.globalconfig')):
            return 'payload'
        if path.startswith(('tools/WayfarerCtl/', 'tools/WayfarerRecovery/', 'tools/WayfarerRecoverySource/',
                            'tools/image-helper/', 'tools/release/', 'tools/compose/', 'tools/ci/', 'tools/build-')):
            return 'producer' if path.startswith(('tools/compose/', 'tools/ci/')) else 'payload'
        return None
    if path.startswith(('.github/workflows/', '.github/actions/', 'deployment/')):
        return 'producer'
    return 'payload'


def build_declaration(revision):
    """Mask only the literal version value. Preserve all imported behavior and file mode."""
    raw = subprocess.check_output(['git', 'show', revision + ':Version.props'])
    pattern = rb'(<WayfarerVersion>)[0-9]+[.][0-9]+[.][0-9]+(</WayfarerVersion>)'
    masked, count = re.subn(pattern, rb'\1#\2', raw)
    return masked if count == 1 else raw


def classify(paths):
    """Union exact path owners, then add only the existing execution prerequisites."""
    reasons = {domain: set() for domain in SELECTORS}
    for path in sorted(set(paths)):
        if matches(path, GATE_OWNERS):
            for domain in SELECTORS:
                reasons[domain].add(f'gate self-test: {path!r}')
            continue
        claim = material(path)
        # Exclude non-contributing prose before deriving native or helper steps.
        if path.endswith('.md') and not claim and path != 'CHANGELOG.md':
            continue
        if claim:
            reasons['refresh'].add(f'{claim}: {path!r}')
        if matches(path, INGRESS) and not matches(path, (
                'tools/WayfarerCtl/Diagnostics.cs', 'tools/WayfarerCtl/Help.cs', 'tools/WayfarerCtl/Uninstall*.cs')):
            reasons['replacement'].add(f'ingress: {path!r}')
            if not matches(path, WEB_WRITERS + ('tools/release/caddy*', 'tools/compose/qualify_web_lifecycle.py',
                                                 'tools/release/proxy_evidence.py', 'tools/release/recovery_materials.py')):
                reasons['planning'].add(f'promotion: {path!r}')
        if matches(path, IMAGE_HELPER_OWNERS) or path in ('Wayfarer.csproj', 'global.json'):
            reasons['helper'].add(f'native helper: {path!r}')
        if matches(path, ('tools/compose/qualify_sse.py', 'tools/compose/sse-probe/*',
                          'tools/compose/qualify_restore_daemon.py')):
            print(f'Standalone witness {path!r} pending separate disposable execution, outside PR substrate')
        if matches(path, CLEANUP_OWNERS):
            reasons['cleanup_safety'].add(f'owner: {path!r}')
            continue
        for domain, patterns in OWNERS.items():
            if path.startswith('tests/') and matches(path, SHARED_BUILD) and domain != 'dotnet':
                continue
            if matches(path, patterns):
                reasons[domain].add(f'owner: {path!r}')
    # Ordered explicitly: no generic dependency framework or reverse inference.
    # Operator qualification currently assembles an exact-head candidate bundle and
    # exercises setup against freshly qualified application and database artifacts.
    # Until CI has a separately proven immutable-substrate reuse contract, removing
    # operator -> db_compose -> app_image would under-classify operator evidence.
    for consumer, prerequisite in (
        ('helper', 'dotnet'), ('arm64', 'app_image'), ('playwright', 'dotnet'), ('update', 'recovery'), ('recovery', 'operator'),
        ('operator', 'db_compose'), ('db_compose', 'app_image'),
    ):
        if reasons[consumer]:
            reasons[prerequisite].add(f'execution prerequisite for {consumer}')
    return {domain: sorted(evidence) for domain, evidence in reasons.items()}


def changed_paths(base, head):
    """Compare the PR merge base to its head; expose both sides of every rename."""
    if not all(re.fullmatch(r'[0-9a-fA-F]{40}', sha) for sha in (base, head)):
        raise ValueError('expected full base and head commit SHAs')
    result = subprocess.run(
        ['git', 'diff', '--no-ext-diff', '--no-renames', '--name-only', '-z',
         f'{base}...{head}', '--'], check=True, capture_output=True,
    )
    if result.stdout and not result.stdout.endswith(b'\0'):
        raise ValueError('expected NUL-delimited Git paths')
    paths = result.stdout.decode('utf-8', errors='surrogateescape').split('\0')[:-1]
    # Match canonical portable Git paths, without normalizing aliases or consulting existence.
    for path in paths:
        if '\\' in path or re.match(r'^[A-Za-z]:', path) or any(
                part in ('', '.', '..') for part in path.split('/')):
            raise ValueError('expected canonical repository-relative Git paths')
    return paths


def decision(base, head):
    """Fail broad when exact diff evidence is invalid or unavailable."""
    try:
        paths = changed_paths(base, head)
        if 'Version.props' in paths:
            ancestor = subprocess.check_output(['git', 'merge-base', base, head], text=True).strip()
            if build_declaration(ancestor) != build_declaration(head):
                return {domain: ['changed imported Version.props behavior'] for domain in SELECTORS}
        return classify(paths)
    except (ValueError, OSError, subprocess.CalledProcessError):
        return {domain: ['diff unavailable or invalid; broad qualification required']
                for domain in SELECTORS}


def main():
    """Emit bounded Boolean workflow outputs and deterministic run/skip explanations."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--base', required=True)
    parser.add_argument('--head', required=True)
    args = parser.parse_args()
    reasons = decision(args.base, args.head)
    if reasons['refresh']:
        print('Re-evaluate material scope and refresh applicable managed replacement and exact candidate evidence before publication.')
    outputs = [f'run_{domain}={str(bool(reasons[domain])).lower()}' for domain in SELECTORS]
    if os.environ.get('GITHUB_OUTPUT'):
        with Path(os.environ['GITHUB_OUTPUT']).open('a') as stream:
            stream.write('\n'.join(outputs) + '\n')
    for domain, output in zip(SELECTORS, outputs):
        print(output)
        if reasons[domain]:
            print(f'RUN {domain}: ' + '; '.join(reasons[domain]))
        else:
            print(f'PASS SKIP {domain}: no owning changed path or execution prerequisite.')


if __name__ == '__main__':
    main()
