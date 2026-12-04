import { mountActiveTrip } from './activeTrip.js';
import { allPlanning } from './planningPreflight.js';
import { confirmTripInstance, photoLossMessage, deleteInput, lifecycleMessage, submitLifecycle } from './lifecycleClient.js';
import { browserLifecycleScope } from './lifecycleRecovery.js';
import { suggestionText, visitScanSummary } from './visitScanText.js';
import { message as tr, date, number, plural } from '../../../localization/messages.js';
/* trips.js Trip index view functionality */
import { addZoomLevelControl } from '../../../map-utils.js';
import {
    generateWikipediaLinkHtml,
    initWikipediaPopovers,
} from '../../../util/wikipedia-utils.js';
import { createTileLayer } from '../../../retryTileLayer.js';
import { installMapAttribution } from '../../../util/map-attribution.js';
import { mountTripImport } from './tripImportControls.js';
import { copyWithFeedback, escapeEmbedAttribute, handleEmbedCopy } from '../../../embedSharing.js';

(() => {
    mountActiveTrip(document.getElementById('active-trip'));

    /** @type {number} Current page number (1-based) */
    let currentPage = 1;

    /** @type {number} Items per page */
    let pageSize = 10;

    /** @type {number} Stored total pages for jump-to-page validation */
    let totalPages = 0;

    /** Encodes both text and quoted attributes rendered through the legacy HTML builders. */
    const escapeHtml = value => escapeEmbedAttribute(value ?? '');
    const htmlText = (...args) => escapeHtml(tr(...args));

    /** Civil visit dates retain their recorded day in every display locale. */
    const visitDay = value => date(new Date(`${value}T00:00:00Z`), { dateStyle: 'medium', timeZone: 'UTC' });

    /* ------------------------------------------------ API-driven trip loading */

    /**
     * Fetches paginated trip data from the search API and renders the table,
     * pagination controls, and stats summary bar.
     * @param {number} [page=1] - The page number to load.
     */
    const loadTrips = async (page = 1) => {
        currentPage = page;

        const searchTerm = (document.getElementById('trip-search')?.value || '').trim();
        const visibility = document.querySelector('input[name="tripFilter"]:checked')?.value || 'all';

        const params = new URLSearchParams({ page, pageSize });
        if (searchTerm) params.set('q', searchTerm);
        if (visibility && visibility !== 'all') params.set('visibility', visibility);

        try {
            const response = await fetch(`/api/Trips/search?${params.toString()}`, { credentials: 'include' });
            if (!response.ok) throw new Error(`Trip search API error: ${response.status}`);

            const res = await response.json();
            const trips = res.data || [];

            renderTable(trips);
            updatePagination(res.totalItems || 0, currentPage);
            updateTripStats(res.totalAll, res.publicCount, res.privateCount, searchTerm, visibility);
            updateEmptyState(res.userTripCount ?? res.totalAll);
        } catch (err) {
            console.error('[Trip] Failed to load trips:', err);
            const tbody = document.getElementById('trip-table-body');
            if (tbody) tbody.innerHTML = `<tr><td colspan="4" class="text-center text-danger py-3">${htmlText('Editor.TripsFailedToLoadTripsPleaseRefresh', 'Failed to load trips. Please refresh the page.')}</td></tr>`;
        }
    };

    /**
     * Renders trip rows into the table body from API data.
     * Reproduces the same HTML structure as the original server-rendered Razor template.
     * @param {Array<Object>} trips - Array of trip objects from the search API.
     */
    const renderTable = (trips) => {
        const tbody = document.getElementById('trip-table-body');
        if (!tbody) return;

        if (!trips.length) {
            tbody.innerHTML = `<tr><td colspan="4" class="text-center text-muted py-3">${htmlText('Editor.TripsNoTripsMatchYourSearchOr', 'No trips match your search or filter.')}</td></tr>`;
            return;
        }

        tbody.innerHTML = trips.map(t => {
            // Public column: dropdown with links or badge
            let publicCell;
            if (t.isPublic) {
                let extraItems = '';
                if (t.coverImageUrl) {
                    extraItems += `<li><a class="dropdown-item copy-url" href="#"
                        data-url="/Public/Trips/${t.id}/CoverImage?v=${new Date(t.updatedAt).getTime()}"
                        title="${htmlText('Editor.TripsClickToCopyCoverImageURL', 'Click to copy cover image URL to clipboard')}">
                        <i class="bi bi-image me-1"></i>${htmlText('Editor.TripsCopyCoverImageURL', 'Copy Cover Image URL')}</a></li>`;
                }
                if (!t.coverImageUrl) {
                    extraItems += `<li data-live-cover-copy="${t.id}" hidden><a class="dropdown-item copy-url" href="#">
                        <i class="bi bi-image me-1"></i>${htmlText('Editor.TripsCopyCoverImageURL', 'Copy Cover Image URL')}</a></li>`;
                }
                if (t.centerLat != null && t.centerLon != null && t.zoom != null) {
                    extraItems += `<li><a class="dropdown-item copy-url" href="#"
                        data-url="/Public/Trips/${t.id}/MapSnapshot"
                        title="${htmlText('Editor.TripsClickToCopyMapSnapshotURL', 'Click to copy map snapshot URL to clipboard')}">
                        <i class="bi bi-card-image me-1"></i>${htmlText('Editor.TripsCopyMapSnapshotURL', 'Copy Map Snapshot URL')}</a></li>`;
                }
                if (t.shareProgressEnabled) {
                    extraItems += `<li><a class="dropdown-item copy-url" href="#"
                        data-url="/Public/Trips/${t.id}?progress=1"
                        title="${htmlText('Editor.TripsClickToCopyProgressLinkTo', 'Click to copy progress link to clipboard')}">
                        <i class="bi bi-broadcast me-1"></i>${htmlText('Editor.TripsCopyProgressLink', 'Copy progress link')}</a></li>`;
                }

                publicCell = `<div class="dropdown text-center">
                    <button class="btn btn-success btn-sm dropdown-toggle" type="button"
                        data-bs-display="static" data-bs-toggle="dropdown"
                        title="${htmlText('Editor.TripsClickToSeePublicPageOr', 'Click to see public page or for copy URL options')}" aria-expanded="false">${htmlText('Editor.TripsYes', 'Yes')}</button>
                    <ul class="dropdown-menu">
                        <li><a class="dropdown-item" href="/Public/Trips/${t.id}" target="_blank">${htmlText('Editor.TripsVisitPublicTripPage', 'Visit public trip page')}</a></li>
                        <li><a class="dropdown-item copy-url" href="#" data-url="/Public/Trips/${t.id}"
                            title="${htmlText('Editor.TripsClickToCopyToClipboard', 'Click to copy to clipboard')}">${htmlText('Editor.TripsCopyPublicTripPageURL', 'Copy public trip page URL')}</a></li>
                        <li><button class="dropdown-item" type="button" data-embed-kind="trip" data-embed-id="${escapeEmbedAttribute(t.id)}"
                            data-embed-title="${escapeEmbedAttribute(t.name)}" data-embed-format="url">${htmlText('Editor.TripsCopyEmbedURL', 'Copy embed URL')}</button></li>
                        <li><button class="dropdown-item" type="button" data-embed-kind="trip" data-embed-id="${escapeEmbedAttribute(t.id)}"
                            data-embed-title="${escapeEmbedAttribute(t.name)}" data-embed-format="html">${htmlText('Editor.TripsCopyEmbedHTML', 'Copy embed HTML')}</button></li>
                        <li><hr class="dropdown-divider"></li>
                        ${extraItems}
                    </ul>
                </div>`;
            } else {
                publicCell = `<span class="badge rounded-pill text-bg-danger">${htmlText('Editor.TripsNo', 'No')}</span>`;
            }

            // Escape trip name for safe use in HTML content and attributes
            const safeName = escapeHtml(t.name);
            const safeNotes = escapeHtml(t.notes);
            const nameForAttr = safeName;

            return `<tr data-is-public="${t.isPublic}">
                <td>${safeName}</td>
                <td>${safeNotes}</td>
                <td>${publicCell}</td>
                <td>
                    <button class="btn btn-sm btn-outline-primary" type="button" data-select-active-trip data-id="${t.id}" data-instance="${t.tripInstanceId}" data-name="${nameForAttr}">${htmlText('Editor.ActiveTripSelect', 'Set as active')}</button>
                    <a href="/User/Trip/View/${t.id}" title="${htmlText('Editor.TripsViewExportTrip', 'View/Export Trip')}" class="btn btn-sm btn-primary">${htmlText('Editor.TripsView', 'View')}</a>
                    <a href="/User/Trip/Edit/${t.id}" title="${htmlText('Editor.EditTrip', 'Edit Trip')}" class="btn btn-sm btn-secondary">${htmlText('Editor.Edit', 'Edit')}</a>
                    <div class="dropdown d-inline-block">
                        <button class="btn btn-sm btn-outline-secondary dropdown-toggle" type="button"
                            data-bs-toggle="dropdown" data-bs-display="static" aria-expanded="false">${htmlText('Editor.More', 'More')}</button>
                        <ul class="dropdown-menu dropdown-menu-end">
                            <li><a class="dropdown-item btn-backfill-analyze" href="#"
                                data-trip-id="${t.id}" data-trip-name="${nameForAttr}"
                                title="${htmlText('Editor.TripsScanYourLocationHistoryToFind', 'Scan your location history to find and create visit records for places in this trip')}">
                                <i class="bi bi-clock-history me-2"></i>${htmlText('Editor.TripsAnalyzeHistory', 'Analyze History')}
                                <small class="d-block text-muted ps-4">${htmlText('Editor.TripsFindVisitsFromYourLocationData', 'Find visits from your location data')}</small></a></li>
                            <li><hr class="dropdown-divider"></li>
                            <li><a class="dropdown-item btn-backfill-clear text-warning" href="#"
                                data-trip-id="${t.id}" data-trip-name="${nameForAttr}"
                                title="${htmlText('Editor.TripsRemoveAllVisitRecordsAssociatedWith', 'Remove all visit records associated with this trip')}">
                                <i class="bi bi-trash me-2"></i>${htmlText('Editor.TripsClearAllVisits', 'Clear All Visits')}
                                <small class="d-block text-muted ps-4">${htmlText('Editor.TripsDeleteAllVisitRecordsForThis', 'Delete all visit records for this trip')}</small></a></li>
                            <li><a class="dropdown-item text-danger btn-trip-delete" href="#"
                                data-trip-id="${t.id}">
                                <i class="bi bi-x-circle me-2"></i>${htmlText('Editor.TripsDeleteTrip', 'Delete Trip')}</a></li>
                        </ul>
                    </div>
                </td>
            </tr>`;
        }).join('');
    };

    /**
     * Updates the stats summary bar from API response counts.
     * @param {number} totalAll - Total trips matching search (before visibility filter).
     * @param {number} publicCount - Public trips matching search.
     * @param {number} privateCount - Private trips matching search.
     * @param {string} searchTerm - Current search text.
     * @param {string} visibility - Current visibility filter value.
     */
    const updateTripStats = (totalAll, publicCount, privateCount, searchTerm, visibility) => {
        const statTotal = document.getElementById('stat-total');
        const statTotalLabel = document.getElementById('stat-total-label');
        const statPublic = document.getElementById('stat-public');
        const statPrivate = document.getElementById('stat-private');

        if (statTotal) statTotal.textContent = number(totalAll);
        if (statPublic) statPublic.textContent = number(publicCount);
        if (statPrivate) statPrivate.textContent = number(privateCount);

        // Swap label between "total" and "matching" based on active search/filter
        const isFiltered = !!searchTerm || (visibility && visibility !== 'all');
        if (statTotalLabel) statTotalLabel.textContent = isFiltered ? tr('Editor.TripsMatching', 'matching') : tr('Editor.TripsTotal', 'total');
    };

    /**
     * Shows or hides the empty state message and table based on whether the user has any trips.
     * @param {number} totalAll - Total trips (before any filters).
     */
    const updateEmptyState = (totalAll) => {
        const noTripsMsg = document.getElementById('no-trips-message');
        const tripTable = document.getElementById('trip-table');
        const tripStats = document.getElementById('trip-stats');
        const searchBar = document.getElementById('trip-search')?.closest('.ms-auto');
        const paginationRow = document.getElementById('pagination')?.closest('.d-flex.justify-content-between');

        if (totalAll === 0) {
            noTripsMsg?.classList.remove('d-none');
            tripTable?.classList.add('d-none');
            tripStats?.classList.add('d-none');
            searchBar?.classList.add('d-none');
            paginationRow?.classList.add('d-none');
        } else {
            noTripsMsg?.classList.add('d-none');
            tripTable?.classList.remove('d-none');
            tripStats?.classList.remove('d-none');
            searchBar?.classList.remove('d-none');
            paginationRow?.classList.remove('d-none');
        }
    };

    /**
     * Renders pagination controls (First/Prev/pages/Next/Last + Jump-to-page).
     * Follows the same pattern as Visit Index pagination.
     * @param {number} totalItems - Total items matching current filters.
     * @param {number} page - Current page number (1-based).
     */
    const updatePagination = (totalItems, page) => {
        totalPages = Math.ceil(totalItems / pageSize);
        const container = document.getElementById('pagination');
        if (!container) return;

        if (totalPages <= 1) {
            container.innerHTML = '';
            return;
        }

        const delta = 3;
        const start = Math.max(1, page - delta);
        const end = Math.min(totalPages, page + delta);

        let html = `
            <nav aria-label="${htmlText('Editor.TripsTripPageNavigation', 'Trip page navigation')}" class="mt-2">
                <div class="d-flex justify-content-center align-items-center">
                    <ul class="pagination mb-0">
                        <li class="page-item ${page === 1 ? 'disabled' : ''}">
                            <a class="page-link" href="#" data-page="1">${htmlText('Editor.TripsFirst', 'First')}</a>
                        </li>
                        <li class="page-item ${page === 1 ? 'disabled' : ''}">
                            <a class="page-link" href="#" data-page="${Math.max(1, page - 1)}">${htmlText('Editor.TripsPrevious', 'Previous')}</a>
                        </li>`;

        if (start > 1) {
            html += '<li class="page-item disabled"><span class="page-link">...</span></li>';
        }

        for (let i = start; i <= end; i++) {
            html += `
                <li class="page-item ${i === page ? 'active' : ''}">
                    <a class="page-link" href="#" data-page="${i}">${number(i)}</a>
                </li>`;
        }

        if (end < totalPages) {
            html += '<li class="page-item disabled"><span class="page-link">...</span></li>';
        }

        html += `
                        <li class="page-item ${page === totalPages ? 'disabled' : ''}">
                            <a class="page-link" href="#" data-page="${Math.min(totalPages, page + 1)}">${htmlText('Editor.TripsNext', 'Next')}</a>
                        </li>
                        <li class="page-item ${page === totalPages ? 'disabled' : ''}">
                            <a class="page-link" href="#" data-page="${totalPages}">${htmlText('Editor.TripsLast', 'Last')}</a>
                        </li>
                    </ul>
                    <div class="input-group input-group-sm ms-2" style="width:120px;">
                        <input type="number" id="jumpPageInput" class="form-control" min="1" max="${totalPages}" placeholder="${htmlText('Editor.TripsPage', 'Page')}" />
                        <button class="btn btn-outline-secondary" type="button" id="jumpPageBtn">${htmlText('Editor.TripsGo', 'Go')}</button>
                    </div>
                </div>
            </nav>`;

        container.innerHTML = html;
    };

    /** A public-cover link is offered only after a fresh visitor check, never from the owner's preview. */
    document.addEventListener('shown.bs.dropdown', async event => {
        const item = event.target.closest('.dropdown')?.querySelector('[data-live-cover-copy]');
        if (!item) return;
        item.hidden = true;
        try {
            const response = await fetch(`/trip-photos/${item.dataset.liveCoverCopy}/cover`, { cache: 'no-store' });
            const { livePreviewUrl } = response.ok ? await response.json() : {};
            if (livePreviewUrl && item.isConnected) {
                item.querySelector('a').dataset.url = livePreviewUrl;
                item.hidden = false;
            }
        } catch { /* The other Trip actions stay available. */ }
    });

    /* ------------------------------------------------ Delete trip */

    /** Confirms the current root instance and refreshes the list on a correlated foreground Delete. */
    const handleDeleteClick = async (btn, event) => {
        event?.preventDefault();
        const tripId = btn.dataset.tripId;
        const scope = browserLifecycleScope();
        const current = () => scope.current() && btn.isConnected && btn.dataset.tripId === tripId;
        try {
            const confirmed = await confirmTripInstance(tripId);
            if (!current()) return;
            wayfarer.showConfirmationModal({
                title: tr('Editor.TripsDeleteTrip', 'Delete Trip'),
                message: tr('Editor.TripsAreYouSureYouWantTo', 'Are you sure you want to delete this trip?') +
                    photoLossMessage(confirmed.photoLoss),
                confirmText: tr('Editor.Delete', 'Delete'),
                onConfirm: async () => {
                    try {
                        await submitLifecycle({ ...scope, current, input: deleteInput(tripId, confirmed.tripInstanceId, 'list', confirmed.photoLossToken),
                            scopes: [[tripId, allPlanning]] });
                        if (!current()) return;
                        wayfarer.showAlert('success', tr('Editor.TripsTripDeleted', 'Trip deleted.'));
                        const count = document.querySelectorAll('#trip-table-body tr[data-is-public]').length;
                        loadTrips(count <= 1 && currentPage > 1 ? currentPage - 1 : currentPage);
                    } catch (error) { wayfarer.showAlert('danger', lifecycleMessage(error)); }
                }
            });
        } catch (error) { wayfarer.showAlert('danger', lifecycleMessage(error)); }
    };

    // The import control owns retained files, explicit planning review and unknown-outcome holds.
    mountTripImport();

    /* ------------------------------------------------ Backfill functionality */
    const backfillModalEl = document.getElementById('backfillModal');
    const backfillModal = backfillModalEl ? new bootstrap.Modal(backfillModalEl) : null;
    let currentTripId = null;
    let previewData = null;

    /** @type {{ newVisits: Array, suggestedVisits: Array, staleVisits: Array, existingVisits: Array }|null} */
    let rawBackfillData = null;

    /**
     * Persistent checkbox selection state that survives DOM rebuilds and search filtering.
     * Maps checkbox id → boolean (true=checked, false=unchecked).
     * Only stores explicit user interactions; items not in this map use their HTML defaults.
     * @type {Map<string, boolean>}
     */
    const persistentCheckState = new Map();

    // DOM elements for backfill modal
    const configSection = document.getElementById('backfill-config');
    const loadingSection = document.getElementById('backfill-loading');
    const resultsSection = document.getElementById('backfill-results');
    const tripNameEl = document.getElementById('backfill-trip-name');
    const fromDateInput = document.getElementById('backfill-from-date');
    const toDateInput = document.getElementById('backfill-to-date');
    const analyzeBtn = document.getElementById('btn-backfill-analyze');
    const applyBtn = document.getElementById('btn-backfill-apply');

    /**
     * Resets the backfill modal to its initial configuration state.
     */
    const resetBackfillModal = () => {
        configSection?.classList.remove('d-none');
        loadingSection?.classList.add('d-none');
        resultsSection?.classList.add('d-none');
        analyzeBtn?.classList.remove('d-none');
        applyBtn?.classList.add('d-none');
        document.getElementById('action-summary')?.classList.add('d-none');
        document.getElementById('new-visits-hint')?.classList.add('d-none');
        document.getElementById('suggested-visits-hint')?.classList.add('d-none');
        document.getElementById('stale-visits-hint')?.classList.add('d-none');
        document.getElementById('existing-visits-hint')?.classList.add('d-none');
        document.getElementById('suggested-select-all-wrapper')?.classList.add('d-none');
        document.getElementById('stale-select-all-wrapper')?.classList.add('d-none');
        document.getElementById('existing-select-all-wrapper')?.classList.add('d-none');
        if (fromDateInput) fromDateInput.value = '';
        if (toDateInput) toDateInput.value = '';
        previewData = null;
        rawBackfillData = null;
        persistentCheckState.clear();

        // Reset search input and hide wrapper
        const searchInput = document.getElementById('backfill-search');
        const searchWrapper = document.getElementById('backfill-search-wrapper');
        if (searchInput) searchInput.value = '';
        searchWrapper?.classList.add('d-none');

        // Reset to first tab
        const confirmedTab = document.getElementById('confirmed-tab');
        if (confirmedTab) {
            const tab = new bootstrap.Tab(confirmedTab);
            tab.show();
        }
    };

    /**
     * Shows the loading state in the backfill modal.
     * @param {string} message - The main loading message.
     * @param {string|null} subMessage - Optional sub-message with additional info.
     */
    const showBackfillLoading = (message = tr('Editor.TripsAnalyzingLocationHistory', 'Analyzing location history...'), subMessage = null) => {
        configSection?.classList.add('d-none');
        loadingSection?.classList.remove('d-none');
        resultsSection?.classList.add('d-none');
        analyzeBtn?.classList.add('d-none');
        applyBtn?.classList.add('d-none');

        // Update loading message
        const loadingText = loadingSection?.querySelector('p');
        if (loadingText) {
            loadingText.textContent = message;
            if (subMessage) {
                const small = document.createElement('small');
                small.className = 'text-muted';
                small.textContent = subMessage;
                loadingText.append(document.createElement('br'), small);
            }
        }
    };

    /**
     * Renders the backfill preview results with grouped display and search support.
     * Stores raw data for search filtering and delegates rendering to rerenderBackfillTabs.
     * @param {Object} data - The preview data from the API.
     */
    const renderBackfillResults = (data) => {
        previewData = data;
        configSection?.classList.add('d-none');
        loadingSection?.classList.add('d-none');
        resultsSection?.classList.remove('d-none');
        analyzeBtn?.classList.add('d-none');

        // Summary stats
        document.getElementById('result-locations').textContent = number(data.locationsScanned);
        document.getElementById('result-places').textContent = number(data.placesAnalyzed);
        document.getElementById('result-time').textContent = tr('Editor.Trips0Ms', '{0} ms', number(data.analysisDurationMs));

        // Cache raw data for search filtering
        rawBackfillData = {
            newVisits: data.newVisits || [],
            suggestedVisits: data.suggestedVisits || [],
            staleVisits: data.staleVisits || [],
            existingVisits: data.existingVisits || []
        };

        // Show search input
        const searchWrapper = document.getElementById('backfill-search-wrapper');
        const searchInput = document.getElementById('backfill-search');
        searchWrapper?.classList.remove('d-none');
        if (searchInput) searchInput.value = '';

        // Render all tabs (unfiltered)
        rerenderBackfillTabs();

        // Show apply button and action summary (always show for any available actions)
        const hasChanges = rawBackfillData.newVisits.length > 0 ||
            rawBackfillData.suggestedVisits.length > 0 ||
            rawBackfillData.staleVisits.length > 0 ||
            rawBackfillData.existingVisits.length > 0;
        if (hasChanges) {
            applyBtn?.classList.remove('d-none');
        }
    };

    /**
     * Adds click handlers to place context items and buttons.
     */
    const addPlaceContextClickHandlers = () => {
        // Click handler for confirmed visit list items (full row click)
        document.querySelectorAll('.place-context-item').forEach(item => {
            item.addEventListener('click', (e) => {
                // Don't trigger if clicking on a checkbox or button
                if (e.target.closest('input, button')) return;

                const placeData = {
                    placeId: item.dataset.placeId,
                    placeName: item.dataset.placeName,
                    regionName: item.dataset.regionName,
                    latitude: parseFloat(item.dataset.latitude) || null,
                    longitude: parseFloat(item.dataset.longitude) || null,
                    iconName: item.dataset.iconName || null,
                    markerColor: item.dataset.markerColor || null,
                    firstSeenUtc: item.dataset.firstSeen,
                    lastSeenUtc: item.dataset.lastSeen
                };

                showPlaceContext(placeData, item.dataset.type || 'candidate');
            });
        });

        // Click handler for suggestion map buttons
        document.querySelectorAll('.place-context-btn').forEach(btn => {
            btn.addEventListener('click', (e) => {
                e.preventDefault();
                e.stopPropagation(); // Don't trigger parent click handlers

                const placeData = {
                    placeId: btn.dataset.placeId,
                    placeName: btn.dataset.placeName,
                    regionName: btn.dataset.regionName,
                    latitude: parseFloat(btn.dataset.latitude) || null,
                    longitude: parseFloat(btn.dataset.longitude) || null,
                    iconName: btn.dataset.iconName || null,
                    markerColor: btn.dataset.markerColor || null,
                    firstSeenUtc: btn.dataset.firstSeen,
                    lastSeenUtc: btn.dataset.lastSeen
                };

                showPlaceContext(placeData, btn.dataset.type || 'suggestion');
            });
        });
    };

    /**
     * Updates the action summary to show what will happen when Apply is clicked.
     */
    const updateActionSummary = () => {
        const actionSummary = document.getElementById('action-summary');
        if (!actionSummary || !previewData) return;

        // Count checked items from persistentCheckState to include items hidden by search filter.
        // For items never interacted with, use their HTML default (stale=checked, others=unchecked).
        const countChecked = (items, idFn, defaultChecked) =>
            items.reduce((n, v) => {
                const id = idFn(v);
                const checked = persistentCheckState.has(id) ? persistentCheckState.get(id) : defaultChecked;
                return n + (checked ? 1 : 0);
            }, 0);

        const newVisitsCount = previewData.newVisits?.length || 0;
        const confirmedSuggestionsCount = rawBackfillData
            ? countChecked(rawBackfillData.suggestedVisits, v => `suggested-${v.placeId}-${v.visitDate}`, false)
            : document.querySelectorAll('.suggested-visit-check:checked').length;
        const staleDeleteCount = rawBackfillData
            ? countChecked(rawBackfillData.staleVisits, v => `stale-${v.visitId}`, true)
            : document.querySelectorAll('.stale-visit-check:checked').length;
        const manualDeleteCount = rawBackfillData
            ? countChecked(rawBackfillData.existingVisits, v => `existing-${v.visitId}`, false)
            : document.querySelectorAll('.existing-visit-check:checked').length;

        const rows = visitScanSummary({ confirmed: newVisitsCount, suggested: confirmedSuggestionsCount,
            stale: staleDeleteCount, existing: manualDeleteCount });
        for (const [id, count, text] of rows) {
            const row = document.getElementById(id);
            row.textContent = text;
            row.classList.toggle('d-none', count === 0);
        }
        document.getElementById('summary-nothing').classList.toggle('d-none', rows.some(([, count]) => count > 0));
        actionSummary.classList.remove('d-none');
    };

    /**
     * Returns the appropriate Bootstrap badge class based on confidence level.
     * @param {number} confidence - The confidence percentage (0-100).
     * @returns {string} Bootstrap badge class.
     */
    const getConfidenceBadgeClass = (confidence) => {
        if (confidence >= 80) return 'bg-success';
        if (confidence >= 60) return 'bg-info';
        if (confidence >= 40) return 'bg-warning text-dark';
        return 'bg-secondary';
    };

    /**
     * Renders a list of items grouped by regionName with sticky region headers.
     * Items are expected to be pre-sorted by region from the backend.
     * @param {Array} items - Array of objects with at least a regionName property.
     * @param {Function} renderItemFn - Function that receives an item and returns an HTML string.
     * @returns {string} Combined HTML string with region headers and items.
     */
    const renderGroupedList = (items, renderItemFn) => {
        if (!items || items.length === 0) return '';
        let html = '';
        let currentRegion = null;
        for (const item of items) {
            const region = item.regionName || tr('Editor.CheckStatus.unknown', 'Unknown');
            if (region !== currentRegion) {
                currentRegion = region;
                html += `<div class="list-group-item backfill-region-header fw-semibold small py-1 pe-none user-select-none">${escapeHtml(region)}</div>`;
            }
            html += renderItemFn(item);
        }
        return html;
    };

    /**
     * Filters an array of items by matching query against placeName and regionName.
     * Uses case-insensitive substring matching.
     * @param {Array} items - Array of objects with placeName and regionName properties.
     * @param {string} query - The search query string.
     * @returns {Array} Filtered items.
     */
    const filterBySearch = (items, query) => {
        if (!query) return items;
        const q = query.toLowerCase();
        return items.filter(v =>
            (v.placeName || '').toLowerCase().includes(q) ||
            (v.regionName || '').toLowerCase().includes(q)
        );
    };

    /**
     * Re-renders all backfill tabs with optionally filtered data.
     * Called on search input changes and on initial render.
     * @param {string} [searchQuery=''] - Optional search query to filter results.
     */
    const rerenderBackfillTabs = (searchQuery = '') => {
        if (!rawBackfillData) return;

        // Snapshot current DOM checkbox states into persistent store before rebuild.
        // This captures user interactions even for items about to be filtered out.
        document.querySelectorAll('.suggested-visit-check, .stale-visit-check, .existing-visit-check')
            .forEach(cb => persistentCheckState.set(cb.id, cb.checked));

        const filteredNew = filterBySearch(rawBackfillData.newVisits, searchQuery);
        const filteredSuggested = filterBySearch(rawBackfillData.suggestedVisits, searchQuery);
        const filteredStale = filterBySearch(rawBackfillData.staleVisits, searchQuery);
        const filteredExisting = filterBySearch(rawBackfillData.existingVisits, searchQuery);

        const isFiltered = searchQuery.length > 0;
        const totalNew = rawBackfillData.newVisits.length;
        const totalSuggested = rawBackfillData.suggestedVisits.length;
        const totalStale = rawBackfillData.staleVisits.length;
        const totalExisting = rawBackfillData.existingVisits.length;

        // Collect placeIds already linked (confirmed + existing) to hint suggested duplicates
        const linkedPlaceIds = new Set([
            ...rawBackfillData.newVisits.map(v => v.placeId),
            ...rawBackfillData.existingVisits.map(v => v.placeId)
        ]);

        // Helper: format badge count, showing "filtered of total" when searching
        const badgeText = (filtered, total) => isFiltered ? tr('Editor.Trips0Of1', '{0} of {1}', number(filtered), number(total)) : number(total);

        // --- Confirmed (New Visits) ---
        const newVisitsList = document.getElementById('new-visits-list');
        const noNewVisits = document.getElementById('no-new-visits');
        const newVisitsHint = document.getElementById('new-visits-hint');
        document.getElementById('new-visits-count').textContent = badgeText(filteredNew.length, totalNew);

        if (filteredNew.length === 0) {
            newVisitsList?.classList.add('d-none');
            noNewVisits?.classList.remove('d-none');
            newVisitsHint?.classList.add('d-none');
        } else {
            newVisitsList?.classList.remove('d-none');
            noNewVisits?.classList.add('d-none');
            newVisitsHint?.classList.remove('d-none');
            newVisitsList.innerHTML = renderGroupedList(filteredNew, v => `
                <div class="list-group-item list-group-item-action d-flex justify-content-between align-items-center py-2 place-context-item"
                     style="cursor: pointer;"
                     data-place-id="${v.placeId}"
                     data-place-name="${escapeHtml(v.placeName)}"
                     data-region-name="${escapeHtml(v.regionName)}"
                     data-latitude="${v.latitude || ''}"
                     data-longitude="${v.longitude || ''}"
                     data-icon-name="${v.iconName || ''}"
                     data-marker-color="${v.markerColor || ''}"
                     data-first-seen="${v.firstSeenUtc}"
                     data-last-seen="${v.lastSeenUtc}"
                     data-type="candidate">
                    <div>
                        <div class="fw-medium text-success"><i class="bi bi-plus-circle me-1"></i>${escapeHtml(v.placeName)}</div>
                        <small class="text-muted">${escapeHtml(v.regionName)} &middot; ${escapeHtml(visitDay(v.visitDate))}</small>
                    </div>
                    <div class="text-end d-flex align-items-center gap-2">
                        <div>
                            <span class="badge ${getConfidenceBadgeClass(v.confidence)}"
                                  title="${htmlText('Editor.TripsConfidenceBasedOnLocationCountAnd', 'Confidence based on location count and proximity (avg {0} m from place)', number(Math.round(v.avgDistanceMeters)))}">${htmlText('Editor.Trips0Confidence', '{0} confidence', number(v.confidence / 100, { style: 'percent' }))}</span>
                            <small class="text-muted d-block">${escapeHtml(plural('Editor.TripsScanHits', v.locationCount, '{0} hit', '{0} hits'))}</small>
                        </div>
                        <i class="bi bi-geo-alt text-muted" title="${htmlText('Editor.TripsViewOnMap', 'View on map')}"></i>
                    </div>
                </div>
            `);
        }

        // --- Consider Also (Suggestions) ---
        const suggestedVisitsList = document.getElementById('suggested-visits-list');
        const noSuggestedVisits = document.getElementById('no-suggested-visits');
        const suggestedVisitsHint = document.getElementById('suggested-visits-hint');
        const suggestedSelectAllWrapper = document.getElementById('suggested-select-all-wrapper');
        document.getElementById('suggested-visits-count').textContent = badgeText(filteredSuggested.length, totalSuggested);

        if (filteredSuggested.length === 0) {
            suggestedVisitsList?.classList.add('d-none');
            noSuggestedVisits?.classList.remove('d-none');
            suggestedVisitsHint?.classList.add('d-none');
            suggestedSelectAllWrapper?.classList.add('d-none');
        } else {
            suggestedVisitsList?.classList.remove('d-none');
            noSuggestedVisits?.classList.add('d-none');
            suggestedVisitsHint?.classList.remove('d-none');
            suggestedSelectAllWrapper?.classList.remove('d-none');
            suggestedVisitsList.innerHTML = renderGroupedList(filteredSuggested, v => {
                const isLinked = linkedPlaceIds.has(v.placeId);
                const evidence = suggestionText(v);
                return `
                <div class="list-group-item d-flex justify-content-between align-items-center py-2">
                    <div class="form-check flex-grow-1">
                        <input class="form-check-input suggested-visit-check" type="checkbox"
                               value="${v.placeId}"
                               data-visit-date="${v.visitDate}"
                               data-first-seen="${v.firstSeenUtc}"
                               data-last-seen="${v.lastSeenUtc}"
                               id="suggested-${v.placeId}-${v.visitDate}">
                        <label class="form-check-label" for="suggested-${v.placeId}-${v.visitDate}">
                            <span class="fw-medium ${isLinked ? 'text-success' : 'text-info'}"><i class="bi bi-lightbulb me-1"${isLinked ? ` title="${htmlText('Editor.TripsAVisitToThisPlaceIs', 'A visit to this place is already linked to this trip')}"` : ''}></i>${escapeHtml(v.placeName)}</span>
                            <small class="text-muted d-block">${escapeHtml(v.regionName)} &middot; ${escapeHtml(visitDay(v.visitDate))}</small>
                        </label>
                    </div>
                    <div class="text-end d-flex align-items-center gap-2">
                        <div>
                            <span class="badge bg-info" title="${escapeHtml(evidence)}">
                                ${v.hasUserCheckin ? '<i class="bi bi-check-circle me-1"></i>' : ''}
                                ${escapeHtml(evidence)}
                            </span>
                            <small class="text-muted d-block">${htmlText('Editor.TripsMinimumDistance0M', 'Minimum distance: {0} m', number(Math.round(v.minDistanceMeters)))}</small>
                        </div>
                        <button type="button" class="btn btn-sm btn-outline-secondary place-context-btn"
                                data-place-id="${v.placeId}"
                                data-place-name="${escapeHtml(v.placeName)}"
                                data-region-name="${escapeHtml(v.regionName)}"
                                data-latitude="${v.latitude || ''}"
                                data-longitude="${v.longitude || ''}"
                                data-icon-name="${v.iconName || ''}"
                                data-marker-color="${v.markerColor || ''}"
                                data-first-seen="${v.firstSeenUtc}"
                                data-last-seen="${v.lastSeenUtc}"
                                data-type="suggestion"
                                title="${htmlText('Editor.TripsViewOnMap', 'View on map')}">
                            <i class="bi bi-geo-alt"></i>
                        </button>
                    </div>
                </div>
            `});
            suggestedVisitsList.querySelectorAll('.suggested-visit-check').forEach(cb => {
                cb.addEventListener('change', () => {
                    persistentCheckState.set(cb.id, cb.checked);
                    updateActionSummary();
                });
            });
        }

        // --- Stale Visits ---
        const staleVisitsList = document.getElementById('stale-visits-list');
        const noStaleVisits = document.getElementById('no-stale-visits');
        const staleVisitsHint = document.getElementById('stale-visits-hint');
        const staleSelectAllWrapper = document.getElementById('stale-select-all-wrapper');
        document.getElementById('stale-visits-count').textContent = badgeText(filteredStale.length, totalStale);

        if (filteredStale.length === 0) {
            staleVisitsList?.classList.add('d-none');
            noStaleVisits?.classList.remove('d-none');
            staleVisitsHint?.classList.add('d-none');
            staleSelectAllWrapper?.classList.add('d-none');
        } else {
            staleVisitsList?.classList.remove('d-none');
            noStaleVisits?.classList.add('d-none');
            staleVisitsHint?.classList.remove('d-none');
            staleSelectAllWrapper?.classList.remove('d-none');
            staleVisitsList.innerHTML = renderGroupedList(filteredStale, v => `
                <div class="list-group-item d-flex justify-content-between align-items-center py-2">
                    <div class="form-check flex-grow-1">
                        <input class="form-check-input stale-visit-check" type="checkbox"
                               value="${v.visitId}" id="stale-${v.visitId}" checked>
                        <label class="form-check-label" for="stale-${v.visitId}">
                            <span class="fw-medium text-danger"><i class="bi bi-trash me-1"></i>${escapeHtml(v.placeName)}</span>
                            <small class="text-muted d-block">${escapeHtml(v.regionName)} &middot; ${escapeHtml(visitDay(v.visitDate))}</small>
                        </label>
                    </div>
                    <span class="badge bg-warning text-dark">${escapeHtml(v.placeId == null ? tr('Editor.TripsPlaceWasDeleted', 'Place was deleted') : v.distanceMeters == null ? tr('Editor.TripsPlaceNoLongerExists', 'Place no longer exists') : tr('Editor.TripsPlaceWasMoved', 'Place was moved'))}</span>
                </div>
            `);
            staleVisitsList.querySelectorAll('.stale-visit-check').forEach(cb => {
                cb.addEventListener('change', () => {
                    persistentCheckState.set(cb.id, cb.checked);
                    updateActionSummary();
                });
            });
        }

        // --- Existing Visits ---
        const existingVisitsList = document.getElementById('existing-visits-list');
        const noExistingVisits = document.getElementById('no-existing-visits');
        const existingVisitsHint = document.getElementById('existing-visits-hint');
        const existingSelectAllWrapper = document.getElementById('existing-select-all-wrapper');
        document.getElementById('existing-visits-count').textContent = badgeText(filteredExisting.length, totalExisting);

        if (filteredExisting.length === 0) {
            existingVisitsList?.classList.add('d-none');
            noExistingVisits?.classList.remove('d-none');
            existingVisitsHint?.classList.add('d-none');
            existingSelectAllWrapper?.classList.add('d-none');
        } else {
            existingVisitsList?.classList.remove('d-none');
            noExistingVisits?.classList.add('d-none');
            existingVisitsHint?.classList.remove('d-none');
            existingSelectAllWrapper?.classList.remove('d-none');
            existingVisitsList.innerHTML = renderGroupedList(filteredExisting, v => `
                <div class="list-group-item d-flex justify-content-between align-items-center py-2">
                    <div class="form-check flex-grow-1">
                        <input class="form-check-input existing-visit-check" type="checkbox"
                               value="${v.visitId}" id="existing-${v.visitId}">
                        <label class="form-check-label" for="existing-${v.visitId}">
                            <span class="fw-medium">${escapeHtml(v.placeName)}</span>
                            <small class="text-muted d-block">${escapeHtml(v.regionName)} &middot; ${escapeHtml(visitDay(v.visitDate))}</small>
                        </label>
                    </div>
                    <div class="text-end">
                        ${v.isOpen
                            ? `<span class="badge bg-success">${htmlText('Editor.VisitOpen', 'Open')}</span>`
                            : `<span class="badge bg-secondary">${htmlText('Editor.TripsClosed', 'Closed')}</span>`}
                    </div>
                </div>
            `);
            existingVisitsList.querySelectorAll('.existing-visit-check').forEach(cb => {
                cb.addEventListener('change', () => {
                    persistentCheckState.set(cb.id, cb.checked);
                    updateActionSummary();
                });
            });
        }

        // Restore checkbox states from persistent store after DOM rebuild.
        // Items filtered out by search retain their state in the Map for when they reappear.
        persistentCheckState.forEach((wasChecked, id) => {
            const cb = document.getElementById(id);
            if (cb) cb.checked = wasChecked;
        });

        // Re-add click handlers for place context map
        addPlaceContextClickHandlers();
        updateActionSummary();
    };

    /**
     * Handles the analyze button click - fetches preview data from API.
     */
    const handleAnalyzeClick = async () => {
        if (!currentTripId) return;

        // Validate date range if both dates are provided
        if (fromDateInput?.value && toDateInput?.value) {
            const fromDate = new Date(fromDateInput.value);
            const toDate = new Date(toDateInput.value);
            if (fromDate > toDate) {
                wayfarer.showAlert('warning', tr('Editor.TripsFromDateMustBeBeforeOr', 'From date must be before or equal to To date.'));
                return;
            }
        }

        const params = new URLSearchParams();
        if (fromDateInput?.value) params.set('fromDate', fromDateInput.value);
        if (toDateInput?.value) params.set('toDate', toDateInput.value);
        const queryString = params.toString() ? '?' + params : '';

        // Phase 1: Get info for progress feedback
        try {
            const infoUrl = `/api/backfill/info/${currentTripId}${queryString}`;
            const infoResp = await fetch(infoUrl);
            const infoResult = await infoResp.json();

            if (infoResult.success) {
                const info = infoResult.data;
                // Show progress with real numbers
                showBackfillLoading(
                    tr('Editor.TripsAnalyzing0Against1', 'Analyzing {0} against {1}…',
                        plural('Editor.TripsScanPlaces', info.placesWithCoordinates, '{0} place', '{0} places'),
                        plural('Editor.TripsScanLocations', info.estimatedLocations, '{0} location', '{0} locations')),
                    tr('Editor.TripsEstimatedTime0', 'Estimated time: ~{0}', plural('Editor.TripsScanSeconds', info.estimatedSeconds, '{0} second', '{0} seconds'))
                );
            } else {
                showBackfillLoading();
            }
        } catch {
            // Fall back to generic message if info endpoint fails
            showBackfillLoading();
        }

        // Phase 2: Run actual preview
        try {
            const previewUrl = `/api/backfill/preview/${currentTripId}${queryString}`;
            const resp = await fetch(previewUrl);
            const result = await resp.json();

            if (result.success) {
                renderBackfillResults(result.data);
            } else {
                wayfarer.showAlert('danger', resp.status === 404 ? tr('Editor.TripsTripNotFoundOrUnavailable', 'Trip not found or unavailable.') : tr('Editor.TripsAnalysisFailed', 'Analysis failed.'));
                backfillModal?.hide();
            }
        } catch (err) {
            console.error('Backfill preview error:', err);
            wayfarer.showAlert('danger', tr('Editor.TripsAnErrorOccurredDuringAnalysis', 'An error occurred during analysis.'));
            backfillModal?.hide();
        }
    };

    /**
     * Handles the apply button click - applies the backfill changes.
     */
    const handleApplyClick = async () => {
        if (!currentTripId || !previewData) return;

        // Clear any active search filter so all items are in the DOM when building the payload.
        // This prevents checked-but-filtered items from being silently dropped.
        const searchInput = document.getElementById('backfill-search');
        if (searchInput && searchInput.value) {
            searchInput.value = '';
            rerenderBackfillTabs();
        }

        // Build the request payload for strict matches
        const createVisits = previewData.newVisits.map(v => ({
            placeId: v.placeId,
            visitDate: v.visitDate,
            firstSeenUtc: v.firstSeenUtc,
            lastSeenUtc: v.lastSeenUtc
        }));

        // Build the request payload for user-confirmed suggestions
        const confirmedSuggestions = Array.from(
            document.querySelectorAll('.suggested-visit-check:checked')
        ).map(cb => ({
            placeId: cb.value,
            visitDate: cb.dataset.visitDate,
            firstSeenUtc: cb.dataset.firstSeen,
            lastSeenUtc: cb.dataset.lastSeen
        }));

        // Get selected stale visits to delete
        const staleVisitIds = Array.from(
            document.querySelectorAll('.stale-visit-check:checked')
        ).map(cb => cb.value);

        // Get manually selected existing visits to delete
        const manualDeleteIds = Array.from(
            document.querySelectorAll('.existing-visit-check:checked')
        ).map(cb => cb.value);

        // Combine all visit IDs to delete
        const deleteVisitIds = [...staleVisitIds, ...manualDeleteIds];

        if (createVisits.length === 0 && confirmedSuggestions.length === 0 && deleteVisitIds.length === 0) {
            wayfarer.showAlert('info', tr('Editor.TripsNoChangesToApply2', 'No changes to apply.'));
            backfillModal?.hide();
            return;
        }

        applyBtn.disabled = true;
        applyBtn.innerHTML = `<span class="spinner-border spinner-border-sm me-1"></span>${htmlText('Editor.TripsApplying', 'Applying...')}`;

        try {
            const resp = await fetch(`/api/backfill/apply/${currentTripId}`, {
                method: 'POST',
                headers: { 'RequestVerificationToken': document.querySelector('input[name="__RequestVerificationToken"]')?.value || '',  'Content-Type': 'application/json' },
                body: JSON.stringify({ createVisits, confirmedSuggestions, deleteVisitIds })
            });

            const result = await resp.json();

            if (result.success) {
                const data = result.data;
                const totalCreated = data.visitsCreated + data.suggestionsConfirmed;
                const created = data.visitsCreated > 0 && data.suggestionsConfirmed > 0
                    ? tr('Editor.TripsCreatedVisits0Confirmed1From', 'Created visits: {0} (confirmed: {1}, from suggestions: {2}).', number(totalCreated), number(data.visitsCreated), number(data.suggestionsConfirmed))
                    : plural('Editor.TripsScanCreated', totalCreated, 'Created {0} visit.', 'Created {0} visits.');
                const deleted = data.visitsDeleted > 0 ? plural('Editor.TripsScanDeleted', data.visitsDeleted, 'Deleted {0} visit.', 'Deleted {0} visits.') : '';
                wayfarer.showAlert('success', [created, deleted].filter(Boolean).join(' '));
                backfillModal?.hide();
            } else {
                wayfarer.showAlert('danger', resp.status === 404 ? tr('Editor.TripsTripNotFoundOrUnavailable', 'Trip not found or unavailable.') : tr('Editor.TripsFailedToApplyChanges', 'Failed to apply changes.'));
            }
        } catch (err) {
            console.error('Backfill apply error:', err);
            wayfarer.showAlert('danger', tr('Editor.TripsTheVisitUpdateCouldNotBe', 'The visit update could not be confirmed. Check your visits before trying again.'));
        } finally {
            applyBtn.disabled = false;
            applyBtn.innerHTML = `<i class="bi bi-check-lg me-1"></i>${htmlText('Editor.TripsApplyChanges', 'Apply Changes')}`;
        }
    };

    /**
     * Handles the clear all visits action.
     * @param {string} tripId - The trip ID.
     * @param {string} tripName - The trip name for display.
     */
    const handleClearVisits = (tripId, tripName) => {
        wayfarer.showConfirmationModal({
            title: tr('Editor.TripsClearAllVisits', 'Clear All Visits'),
            message: tr('Editor.TripsAreYouSureYouWantTo2', 'Are you sure you want to delete all visits for “{0}”? This action cannot be undone.', tripName),
            confirmText: tr('Editor.TripsClearAll', 'Clear All'),
            onConfirm: async () => {
                try {
                    const resp = await fetch(`/api/backfill/clear/${tripId}`, {
                        method: 'DELETE', headers: { 'RequestVerificationToken': document.querySelector('input[name="__RequestVerificationToken"]')?.value || '' }
                    });

                    const result = await resp.json();

                    if (result.success) {
                        wayfarer.showAlert('success', plural('Editor.TripsScanDeleted', result.data.visitsDeleted, 'Deleted {0} visit.', 'Deleted {0} visits.'));
                    } else {
                        wayfarer.showAlert('danger', resp.status === 404 ? tr('Editor.TripsTripNotFoundOrUnavailable', 'Trip not found or unavailable.') : tr('Editor.TripsFailedToClearVisits', 'Failed to clear visits.'));
                    }
                } catch (err) {
                    console.error('Clear visits error:', err);
                    wayfarer.showAlert('danger', tr('Editor.TripsTheDeletionCouldNotBeConfirmed', 'The deletion could not be confirmed. Check your visits before trying again.'));
                }
            }
        });
    };

    // Wire up backfill modal buttons
    analyzeBtn?.addEventListener('click', handleAnalyzeClick);
    applyBtn?.addEventListener('click', handleApplyClick);

    // Search input handler: re-renders all tabs with filtered data (debounced to avoid
    // excessive DOM rebuilds during fast typing). Shows/hides the inline clear button.
    let searchDebounceTimer = null;
    const backfillSearchInput = document.getElementById('backfill-search');
    const backfillSearchClear = document.getElementById('backfill-search-clear');

    backfillSearchInput?.addEventListener('input', (e) => {
        clearTimeout(searchDebounceTimer);
        const val = e.target.value.trim();
        searchDebounceTimer = setTimeout(() => rerenderBackfillTabs(val), 180);
        // Toggle clear button visibility
        backfillSearchClear?.classList.toggle('d-none', !val);
    });

    // Clear button cancels pending debounce, clears the search, and re-renders all tabs immediately
    backfillSearchClear?.addEventListener('click', () => {
        clearTimeout(searchDebounceTimer);
        if (backfillSearchInput) backfillSearchInput.value = '';
        backfillSearchClear.classList.add('d-none');
        rerenderBackfillTabs();
        backfillSearchInput?.focus();
    });

    // Reset modal when hidden
    backfillModalEl?.addEventListener('hidden.bs.modal', resetBackfillModal);

    // Initialize Tippy tooltips when modal is shown
    backfillModalEl?.addEventListener('shown.bs.modal', () => {
        // Initialize Tippy for all help icons in the modal
        if (typeof tippy !== 'undefined') {
            backfillModalEl.querySelectorAll('.backfill-help[data-tippy-content]').forEach(el => {
                // Skip if already initialized
                if (el._tippy) return;
                tippy(el, {
                    appendTo: () => document.body,
                    allowHTML: false,
                    interactive: true,
                    placement: 'top',
                    maxWidth: 350,
                    theme: 'light-border',
                    popperOptions: {
                        modifiers: [{
                            name: 'zIndex',
                            options: { zIndex: 2000 }  // Must exceed Bootstrap modal (1050)
                        }]
                    }
                });
            });
        }
    });

    // Select/Deselect all handlers for suggested visits.
    // Must update persistentCheckState for ALL items (including those hidden by search filter)
    // to prevent filtered-out items from retaining stale state when the filter is cleared.
    document.getElementById('suggested-select-all')?.addEventListener('click', (e) => {
        e.preventDefault();
        document.querySelectorAll('.suggested-visit-check').forEach(cb => cb.checked = true);
        rawBackfillData?.suggestedVisits.forEach(v =>
            persistentCheckState.set(`suggested-${v.placeId}-${v.visitDate}`, true));
        updateActionSummary();
    });
    document.getElementById('suggested-deselect-all')?.addEventListener('click', (e) => {
        e.preventDefault();
        document.querySelectorAll('.suggested-visit-check').forEach(cb => cb.checked = false);
        rawBackfillData?.suggestedVisits.forEach(v =>
            persistentCheckState.set(`suggested-${v.placeId}-${v.visitDate}`, false));
        updateActionSummary();
    });

    // Select/Deselect all handlers for stale visits
    document.getElementById('stale-select-all')?.addEventListener('click', (e) => {
        e.preventDefault();
        document.querySelectorAll('.stale-visit-check').forEach(cb => cb.checked = true);
        rawBackfillData?.staleVisits.forEach(v =>
            persistentCheckState.set(`stale-${v.visitId}`, true));
        updateActionSummary();
    });
    document.getElementById('stale-deselect-all')?.addEventListener('click', (e) => {
        e.preventDefault();
        document.querySelectorAll('.stale-visit-check').forEach(cb => cb.checked = false);
        rawBackfillData?.staleVisits.forEach(v =>
            persistentCheckState.set(`stale-${v.visitId}`, false));
        updateActionSummary();
    });

    // Select/Deselect all handlers for existing visits
    document.getElementById('existing-select-all')?.addEventListener('click', (e) => {
        e.preventDefault();
        document.querySelectorAll('.existing-visit-check').forEach(cb => cb.checked = true);
        rawBackfillData?.existingVisits.forEach(v =>
            persistentCheckState.set(`existing-${v.visitId}`, true));
        updateActionSummary();
    });
    document.getElementById('existing-deselect-all')?.addEventListener('click', (e) => {
        e.preventDefault();
        document.querySelectorAll('.existing-visit-check').forEach(cb => cb.checked = false);
        rawBackfillData?.existingVisits.forEach(v =>
            persistentCheckState.set(`existing-${v.visitId}`, false));
        updateActionSummary();
    });

    /* ------------------------------------------------ Place Context Map */
    const placeContextModalEl = document.getElementById('placeContextModal');
    const placeContextModal = placeContextModalEl ? new bootstrap.Modal(placeContextModalEl) : null;
    let contextMap = null;
    let contextMarkersGroup = null;
    let mapResizeObserver = null;

    // Wayfarer icon dimensions
    const WF_WIDTH = 28;
    const WF_HEIGHT = 45;
    const WF_ANCHOR = [14, 45];

    /**
     * Double requestAnimationFrame helper for deterministic layout settling.
     * Waits for two paint cycles to ensure all CSS/layout calculations are complete.
     * @returns {Promise<void>}
     */
    const waitForLayoutSettle = () => new Promise(resolve => {
        requestAnimationFrame(() => requestAnimationFrame(resolve));
    });

    /**
     * Builds the PNG icon URL for Wayfarer markers.
     * @param {string} iconName - The icon name.
     * @param {string} bgClass - The background color class.
     * @returns {string} The icon URL.
     */
    const buildPngIconUrl = (iconName, bgClass) =>
        `/icons/wayfarer-map-icons/dist/png/marker/${bgClass}/${iconName}.png`;

    /**
     * Initializes the place context map.
     * Only creates the map if the container has valid dimensions.
     * @returns {boolean} True if map was initialized, false if container not ready.
     */
    const initContextMap = () => {
        // Prevent double initialization
        if (contextMap) {
            return true;
        }

        const container = document.getElementById('placeContextMap');
        if (!container) return false;

        // Check if container has actual dimensions
        const rect = container.getBoundingClientRect();
        if (rect.width === 0 || rect.height === 0) {
            return false;
        }

        contextMap = L.map(container, { zoomAnimation: true }).setView([0, 0], 13);

        createTileLayer().addTo(contextMap);

        installMapAttribution(contextMap);

        // Add zoom level control with ruler tool
        addZoomLevelControl(contextMap);

        contextMarkersGroup = L.featureGroup().addTo(contextMap);

        return true;
    };

    /**
     * Destroys the current map instance for clean re-initialization.
     */
    const destroyContextMap = () => {
        if (contextMap) {
            contextMap.off();
            contextMap.remove();
            contextMap = null;
            contextMarkersGroup = null;
        }
    };

    /**
     * Fetches candidate locations from the API.
     * @param {Object} params - The query parameters.
     * @returns {Promise<Object>} The API response data.
     */
    const fetchCandidateLocations = async (params) => {
        const queryParams = new URLSearchParams({
            placeId: params.placeId,
            lat: params.lat,
            lon: params.lon,
            firstSeenUtc: params.firstSeenUtc,
            lastSeenUtc: params.lastSeenUtc,
            radius: params.radius || 7500,
            pageSize: params.pageSize || 200
        });

        const resp = await fetch(`/api/backfill/candidate-locations?${queryParams}`);
        const result = await resp.json();

        if (!result.success) {
            throw new Error(tr('Editor.TripsFailedToFetchLocations', 'Failed to fetch locations'));
        }

        return result.data;
    };

    /**
     * Renders markers on the context map.
     * @param {Object} place - The place data with lat, lon, iconName, markerColor.
     * @param {Array} locations - Array of location pings.
     */
    const renderContextMarkers = async (place, locations) => {
        if (!contextMap || !contextMarkersGroup) return;

        contextMarkersGroup.clearLayers();

        // Add place marker (main marker)
        const iconUrl = buildPngIconUrl(place.iconName || 'marker', place.markerColor || 'bg-blue');
        const placeMarker = L.marker([place.lat, place.lon], {
            icon: L.icon({
                iconUrl,
                iconSize: [WF_WIDTH, WF_HEIGHT],
                iconAnchor: WF_ANCHOR,
                className: 'map-icon'
            }),
            zIndexOffset: 1000 // Ensure place marker is on top
        });

        placeMarker.bindTooltip(`
            <strong>${escapeHtml(place.name)}</strong>
            ${place.regionName ? `<br><small class="text-muted">${escapeHtml(place.regionName)}</small>` : ''}
        `, {
            direction: 'top',
            className: 'place-context-tooltip'
        });

        contextMarkersGroup.addLayer(placeMarker);

        // Add location ping markers
        locations.forEach(loc => {
            const pingMarker = L.circleMarker([loc.latitude, loc.longitude], {
                radius: 6,
                color: '#0d6efd',
                fillColor: '#0d6efd',
                fillOpacity: 0.6,
                weight: 2
            });

            // Build tooltip content for the ping
            const timestamp = new Date(loc.localTimestamp);
            const timeStr = date(timestamp, { hour: '2-digit', minute: '2-digit' });
            const dateStr = date(timestamp);

            let tooltipHtml = `
                <div class="ping-tooltip">
                    <strong>${timeStr}</strong> <small class="text-muted">${dateStr}</small>
                    <br><span class="badge bg-secondary">${htmlText('Editor.Trips0MFromPlace', '{0} m from place', number(Math.round(loc.distanceMeters)))}</span>
            `;

            if (loc.accuracy) {
                tooltipHtml += `<br><small>${htmlText('Editor.TripsAccuracy0M', 'Accuracy: ±{0} m', number(Math.round(loc.accuracy)))}</small>`;
            }
            if (loc.speed) {
                tooltipHtml += `<br><small>${htmlText('Editor.TripsSpeed0KmH', 'Speed: {0} km/h', number(loc.speed * 3.6, { minimumFractionDigits: 1, maximumFractionDigits: 1 }))}</small>`;
            }
            if (loc.activity) {
                tooltipHtml += `<br><small>${htmlText('Editor.TripsActivity0', 'Activity: {0}', loc.activity)}</small>`;
            }
            if (loc.address) {
                tooltipHtml += `<br><small>${escapeHtml(loc.address)}</small>`;
            }

            tooltipHtml += '</div>';

            pingMarker.bindTooltip(tooltipHtml, {
                direction: 'top',
                className: 'ping-context-tooltip'
            });

            contextMarkersGroup.addLayer(pingMarker);
        });

        // Fit map to show all markers with padding
        if (contextMarkersGroup.getLayers().length > 0) {
            contextMap.fitBounds(contextMarkersGroup.getBounds(), { padding: [40, 40] });
            // Wait for layout to settle after bounds change, then recalculate tiles
            await waitForLayoutSettle();
            contextMap.invalidateSize();
        }
    };

    /**
     * Generates a Google Maps link for a place.
     * @param {Object} placeData - The place data with coordinates and name.
     * @returns {string} HTML string with Google Maps link.
     */
    const generateGoogleMapsLink = (placeData) => {
        if (!placeData?.latitude || !placeData?.longitude) return '';
        const query = placeData.placeName
            ? `${placeData.placeName} (${placeData.latitude.toFixed(6)},${placeData.longitude.toFixed(6)})`
            : `${placeData.latitude.toFixed(6)},${placeData.longitude.toFixed(6)}`;
        const q = encodeURIComponent(query);
        return `<a href="https://www.google.com/maps/search/?api=1&query=${q}" target="_blank" class="btn btn-outline-primary btn-sm" title="${htmlText('Editor.TripsViewInGoogleMaps', 'View in Google Maps')}"><i class="bi bi-globe-europe-africa"></i> ${htmlText('Editor.TripsMaps', 'Maps')}</a>`;
    };

    /**
     * Updates the info panel below the map.
     * @param {Array} locations - Array of location pings.
     * @param {Object} [placeData] - Optional place data for external links.
     */
    const updateContextInfo = (locations, placeData = null) => {
        const countEl = document.getElementById('context-ping-count');
        const timeEl = document.getElementById('context-time-range');
        const distEl = document.getElementById('context-avg-distance');
        const closestEl = document.getElementById('context-closest-ping');
        const furthestEl = document.getElementById('context-furthest-ping');
        const linksEl = document.getElementById('context-external-links');

        if (countEl) countEl.textContent = number(locations.length);

        if (locations.length > 0) {
            // Calculate time range with date and time
            const times = locations.map(l => new Date(l.localTimestamp).getTime());
            const minTime = new Date(Math.min(...times));
            const maxTime = new Date(Math.max(...times));

            const formatDateTime = (d) => {
                const day = date(d, { month: 'short', day: 'numeric' });
                const time = date(d, { hour: '2-digit', minute: '2-digit' });
                return `${day} ${time}`;
            };

            if (timeEl) {
                if (minTime.toDateString() === maxTime.toDateString()) {
                    // Same day - show date once with time range
                    const day = date(minTime, { month: 'short', day: 'numeric' });
                    const startTime = date(minTime, { hour: '2-digit', minute: '2-digit' });
                    const endTime = date(maxTime, { hour: '2-digit', minute: '2-digit' });
                    timeEl.textContent = `${day} ${startTime} - ${endTime}`;
                } else {
                    // Different days - show full date+time for both
                    timeEl.textContent = `${formatDateTime(minTime)} - ${formatDateTime(maxTime)}`;
                }
            }

            // Calculate average distance
            const avgDist = locations.reduce((sum, l) => sum + l.distanceMeters, 0) / locations.length;
            if (distEl) distEl.textContent = tr('Editor.Trips0M', '{0} m', number(Math.round(avgDist)));

            // Calculate closest and furthest pings
            const distances = locations.map(l => l.distanceMeters);
            const closestDist = Math.min(...distances);
            const furthestDist = Math.max(...distances);

            if (closestEl) closestEl.textContent = tr('Editor.Trips0M', '{0} m', number(Math.round(closestDist)));
            if (furthestEl) furthestEl.textContent = tr('Editor.Trips0M', '{0} m', number(Math.round(furthestDist)));
        } else {
            if (timeEl) timeEl.textContent = '-';
            if (distEl) distEl.textContent = '-';
            if (closestEl) closestEl.textContent = '-';
            if (furthestEl) furthestEl.textContent = '-';
        }

        // Update external links
        if (linksEl && placeData) {
            linksEl.innerHTML = generateGoogleMapsLink(placeData) + ' ' + generateWikipediaLinkHtml(placeData.latitude, placeData.longitude, { query: placeData.placeName });
            initWikipediaPopovers(linksEl, { placement: 'top' });
        } else if (linksEl) {
            linksEl.innerHTML = '';
        }
    };

    // Store pending place data for when modal is shown
    let pendingPlaceData = null;
    let pendingPlaceType = null;

    /**
     * Shows the place context modal with map and location pings.
     * @param {Object} placeData - The place data from the analysis.
     * @param {string} type - 'candidate', 'suggestion', 'stale', or 'existing'.
     */
    const showPlaceContext = (placeData, type) => {
        // Update modal title with link to trip place
        const titleEl = document.getElementById('placeContextTitle');
        if (titleEl) {
            const typeLabel = {
                'candidate': tr('Editor.TripsConfirmedVisit', 'Confirmed Visit'),
                'suggestion': tr('Editor.TripsSuggestedVisit', 'Suggested Visit'),
                'stale': tr('Editor.TripsStaleVisit', 'Stale Visit'),
                'existing': tr('Editor.TripsExistingVisit', 'Existing Visit')
            }[type] || tr('Editor.TripsPlaceContext', 'Place Context');

            // Build link to user's private trip view page with place coordinates for focus
            const tripViewUrl = currentTripId && placeData.latitude && placeData.longitude
                ? `/User/Trip/View/${currentTripId}?lat=${placeData.latitude.toFixed(6)}&lon=${placeData.longitude.toFixed(6)}&zoom=17&placeId=${placeData.placeId}`
                : null;

            const placeNameHtml = tripViewUrl
                ? `<a href="${tripViewUrl}" target="_blank" class="text-decoration-none" title="${htmlText('Editor.TripsViewPlaceInTrip', 'View place in trip')}">${escapeHtml(placeData.placeName)} <i class="bi bi-box-arrow-up-right small"></i></a>`
                : escapeHtml(placeData.placeName);

            titleEl.innerHTML = `<i class="bi bi-geo-alt me-1"></i>${placeNameHtml} <small class="text-muted fw-normal">- ${escapeHtml(typeLabel)}</small>`;
        }

        // Store data for when modal is fully shown
        pendingPlaceData = placeData;
        pendingPlaceType = type;

        // Show modal - map will be initialized in shown.bs.modal event
        placeContextModal?.show();
    };

    /**
     * Loads place data after map is initialized.
     * Map should already be created by ResizeObserver before this is called.
     */
    const initPlaceContextAfterShow = async () => {
        if (!pendingPlaceData) return;
        if (!contextMap) return; // Map must be initialized first

        const placeData = pendingPlaceData;
        pendingPlaceData = null;
        pendingPlaceType = null;

        // Wait for layout to settle, then ensure map knows its size
        await waitForLayoutSettle();
        contextMap.invalidateSize();

        // Check if we have coordinates
        if (!placeData.latitude || !placeData.longitude) {
            // No coordinates available - show message
            renderContextMarkers({
                lat: 0,
                lon: 0,
                name: placeData.placeName,
                regionName: placeData.regionName
            }, []);
            updateContextInfo([], placeData);
            return;
        }

        // Render place marker immediately
        renderContextMarkers({
            lat: placeData.latitude,
            lon: placeData.longitude,
            name: placeData.placeName,
            regionName: placeData.regionName,
            iconName: placeData.iconName,
            markerColor: placeData.markerColor
        }, []);

        // Fetch and render location pings (only if we have time data)
        if (placeData.firstSeenUtc && placeData.lastSeenUtc) {
            try {
                const data = await fetchCandidateLocations({
                    placeId: placeData.placeId,
                    lat: placeData.latitude,
                    lon: placeData.longitude,
                    firstSeenUtc: placeData.firstSeenUtc,
                    lastSeenUtc: placeData.lastSeenUtc
                });

                renderContextMarkers({
                    lat: placeData.latitude,
                    lon: placeData.longitude,
                    name: placeData.placeName,
                    regionName: placeData.regionName,
                    iconName: placeData.iconName,
                    markerColor: placeData.markerColor
                }, data.locations);

                updateContextInfo(data.locations, placeData);
            } catch (err) {
                console.error('Failed to fetch candidate locations:', err);
                updateContextInfo([], placeData);
            }
        } else {
            updateContextInfo([], placeData);
        }
    };

    // Reset map and cleanup when modal is hidden
    placeContextModalEl?.addEventListener('hidden.bs.modal', () => {
        // Disconnect resize observer
        if (mapResizeObserver) {
            mapResizeObserver.disconnect();
            mapResizeObserver = null;
        }
        // Cleanup map
        destroyContextMap();
        pendingPlaceData = null;
        pendingPlaceType = null;
    });

    // Initialize map when modal is fully shown using ResizeObserver for deterministic timing
    placeContextModalEl?.addEventListener('shown.bs.modal', () => {
        const container = document.getElementById('placeContextMap');
        if (!container) return;

        // Use ResizeObserver to detect when container has dimensions
        mapResizeObserver = new ResizeObserver((entries) => {
            for (const entry of entries) {
                const { width, height } = entry.contentRect;

                // Container has valid dimensions - initialize map once
                if (width > 0 && height > 0) {
                    if (!contextMap) {
                        // First time - initialize map then load data
                        if (initContextMap()) {
                            initPlaceContextAfterShow();
                        }
                    } else {
                        // Subsequent resizes - just invalidate size
                        contextMap.invalidateSize();
                    }
                }
            }
        });

        mapResizeObserver.observe(container);
    });

    /* ------------------------------------------------ boot */
    document.addEventListener('DOMContentLoaded', () => {
        document.addEventListener('click', handleEmbedCopy);
        // Clipboard copy handling (event delegation — works with dynamic rows)
        document.addEventListener('click', async (e) => {
            const el = e.target.closest('a.copy-url');
            if (!el) return;

            e.preventDefault();

            const url = el.dataset.url;
            await copyWithFeedback(() => `${window.location.origin}${url}`, 'URL');
        });

        // Search input with debounced server-side search
        const tripSearchInput = document.getElementById('trip-search');
        const tripSearchClear = document.getElementById('trip-search-clear');
        let tripSearchDebounce;

        if (tripSearchInput) {
            tripSearchInput.addEventListener('input', () => {
                clearTimeout(tripSearchDebounce);
                tripSearchDebounce = setTimeout(() => {
                    loadTrips(1);
                    if (tripSearchClear) {
                        tripSearchClear.classList.toggle('d-none', !tripSearchInput.value);
                    }
                }, 300);
            });
        }

        if (tripSearchClear) {
            tripSearchClear.addEventListener('click', () => {
                clearTimeout(tripSearchDebounce);
                if (tripSearchInput) {
                    tripSearchInput.value = '';
                    tripSearchInput.focus();
                }
                tripSearchClear.classList.add('d-none');
                loadTrips(1);
            });
        }

        // Visibility filter radios — reload from page 1 on change
        document.querySelectorAll('input[name="tripFilter"]')
            .forEach(radio => radio.addEventListener('change', () => loadTrips(1)));

        // Page-size selector
        const pageSizeSelect = document.getElementById('page-size-select');
        if (pageSizeSelect) {
            pageSizeSelect.addEventListener('change', () => {
                pageSize = parseInt(pageSizeSelect.value, 10) || 10;
                loadTrips(1);
            });
        }

        // Pagination click handling (event delegation on pagination container)
        const paginationContainer = document.getElementById('pagination');
        if (paginationContainer) {
            paginationContainer.addEventListener('click', (e) => {
                const link = e.target.closest('a.page-link[data-page]');
                if (!link) return;
                e.preventDefault();
                const page = parseInt(link.dataset.page, 10);
                if (!isNaN(page) && page >= 1 && page <= totalPages) {
                    loadTrips(page);
                }
            });

            // Jump-to-page button (event delegation since pagination is re-rendered)
            paginationContainer.addEventListener('click', (e) => {
                if (e.target.id === 'jumpPageBtn') {
                    const inp = document.getElementById('jumpPageInput');
                    const val = parseInt(inp?.value, 10);
                    if (!isNaN(val) && val >= 1 && val <= totalPages) {
                        loadTrips(val);
                    } else if (inp) {
                        inp.value = '';
                    }
                }
            });

            // Allow Enter key in jump-to-page input
            paginationContainer.addEventListener('keydown', (e) => {
                if (e.target.id === 'jumpPageInput' && e.key === 'Enter') {
                    e.preventDefault();
                    document.getElementById('jumpPageBtn')?.click();
                }
            });
        }

        // Event delegation for dynamically rendered table action buttons
        const tripTableBody = document.getElementById('trip-table-body');
        if (tripTableBody) {
            tripTableBody.addEventListener('click', (e) => {
                // Delete trip
                const deleteBtn = e.target.closest('.btn-trip-delete');
                if (deleteBtn) {
                    handleDeleteClick(deleteBtn, e);
                    return;
                }

                // Backfill analyze
                const analyzeBtn = e.target.closest('.btn-backfill-analyze');
                if (analyzeBtn) {
                    e.preventDefault();
                    currentTripId = analyzeBtn.dataset.tripId;
                    if (tripNameEl) tripNameEl.textContent = analyzeBtn.dataset.tripName || '';
                    resetBackfillModal();
                    backfillModal?.show();
                    return;
                }

                // Clear all visits
                const clearBtn = e.target.closest('.btn-backfill-clear');
                if (clearBtn) {
                    e.preventDefault();
                    handleClearVisits(clearBtn.dataset.tripId, clearBtn.dataset.tripName || tr('Editor.TripsThisTrip', 'this trip'));
                }
            });
        }

        // Initial load
        loadTrips(1);
    });
})();
