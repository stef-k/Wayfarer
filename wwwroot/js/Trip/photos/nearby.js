/** Places can scan the whole library without coupling Nearby offsets to album browsing. */
export const nearbyPicker = (dialog, request, render, restoreCatalog) => {
    const field = dialog.querySelector('[data-picker-nearby]');
    const control = key => field.querySelector(`[data-nearby-${key}]`);
    const enabled = control('enabled');
    const radius = control('radius');
    const search = control('search');
    const resume = control('return');
    const more = control('continue');
    const coverage = control('coverage');
    let active = false;
    let pending = null;
    let scan = null;
    let configured = false;

    /** Only the visible Nearby mode can paint results, regardless of provider response order. */
    const update = () => {
        search.disabled = !enabled.checked || Boolean(pending);
        radius.disabled = !enabled.checked;
        more.hidden = !active || !scan?.continuation;
        more.disabled = Boolean(pending);
        resume.hidden = active || !scan;
        coverage.textContent = active && scan ? `${scan.checked} metadata rows checked. Last step: ${scan.elapsed} ms. Library changes can affect this scan.` : '';
        if (active) render(scan ? [...scan.items.values()] : [], pending ? 'Searching…' : scan?.message ?? '');
    };

    /** Discards superseded responses, without touching selected photos in the parent picker. */
    const reset = () => {
        pending?.abort();
        pending = null;
        scan = null;
        active = false;
        update();
    };

    /** A visible invalidated scan immediately gives up the grid, including its preview requests. */
    const invalidate = () => {
        const wasActive = active;
        reset();
        if (wasActive) restoreCatalog();
    };

    /** One explicit request only. A timeout does not imply the library was exhausted. */
    const step = async (continuing) => {
        if (pending || !enabled.checked || !radius.reportValidity()) return;
        active = true;
        if (!continuing) scan = { items: new Map(), checked: 0 };
        const target = scan;
        const params = new URLSearchParams({ radius: radius.value });
        if (continuing && target.continuation) params.set('continuation', target.continuation);
        const controller = new AbortController();
        pending = controller;
        update();
        try {
            const result = await (await request(`nearby?${params}`, { signal: controller.signal })).json();
            if (controller.signal.aborted || scan !== target) return;
            applyNearbyBatch(target, result);
        } catch {
            if (scan === target && !controller.signal.aborted) target.message = 'Nearby unavailable. Scan completion is unknown.';
        } finally {
            if (pending === controller) {
                pending = null;
                update();
            }
        }
    };

    search.addEventListener('click', () => void step(false));
    more.addEventListener('click', () => void step(true));
    resume.addEventListener('click', () => { active = true; update(); });
    enabled.addEventListener('change', invalidate);
    radius.addEventListener('input', invalidate);
    return {
        reset,
        leave() { active = false; update(); },
        configure(state) {
            field.hidden = !state?.hasPin;
            if (!state?.hasPin) return;
            const limits = state.nearby;
            radius.min = limits.minimum;
            radius.max = limits.maximum;
            if (!configured || !radius.checkValidity()) radius.value = limits.default;
            configured = true;
        }
    };
};

/** Scan coverage and the empty-batch language distinguish incomplete from exhausted scans. */
export const applyNearbyBatch = (scan, result) => {
    scan.elapsed = result.elapsedMs;
    if (result.state === 'stale') {
        scan.items.clear();
        scan.checked = 0;
        scan.continuation = null;
        scan.message = 'The saved Place pin or search settings changed. Start a new Nearby search.';
        return;
    }
    const before = scan.items.size;
    for (const item of result.items) scan.items.set(item.key, item);
    scan.checked += result.checked;
    scan.continuation = result.continuation ?? (result.state === 'busy' || result.state === 'unavailable' ? scan.continuation : null);
    if (result.state === 'busy' || result.state === 'unavailable')
        scan.message = 'Nearby unavailable. Scan completion is unknown.';
    else if (scan.items.size > before) scan.message = result.state === 'finished' ? 'Search finished' : 'Nearby matches';
    else if (before) scan.message = 'No additional matches in this batch';
    else scan.message = result.state === 'finished' ? 'Search finished — no matches in this scan' :
        'No matches among the photos checked so far';
};
