/** A live source is never fed to the ordinary thumbnail, proxy or snapshot loaders. */
const coverSlot = (slot, visible) => {
    const fallback = slot.querySelector('[data-cover-fallback]');
    const image = slot.querySelector('[data-live-image]');
    const endpoint = `/trip-photos/${slot.dataset.liveCover}/cover` +
        (slot.dataset.coverRegion ? `?region=${slot.dataset.coverRegion}` : '');
    let generation = 0;

    /** Keeps the normal no-cover content in place when a provider image is withheld or fails. */
    const fallbackToMap = () => {
        image.hidden = true;
        image.removeAttribute('src');
        if (fallback) fallback.classList.remove('d-none');
        else slot.hidden = true;
    };
    image.addEventListener('error', fallbackToMap);
    image.addEventListener('load', () => {
        if (!image.hasAttribute('src')) return;
        image.hidden = false;
        slot.hidden = false;
        fallback?.classList.add('d-none');
    });

    /** A later admission check owns the slot even when an earlier provider reply arrives late. */
    const check = async () => {
        const version = ++generation;
        try {
            const response = await fetch(endpoint, { cache: 'no-store' });
            const { livePreviewUrl } = response.ok ? await response.json() : {};
            if (version !== generation || !slot.isConnected) return;
            if (!livePreviewUrl) fallbackToMap();
            else if (image.getAttribute('src') !== livePreviewUrl) image.src = livePreviewUrl;
        } catch {
            if (version === generation) fallbackToMap();
        }
    };
    if (slot.hidden) void check();
    else visible.set(slot, check);
};

/** Projects the ordered subset whose previews still load after the server listing. */
const loadGallery = async (slot) => {
    const { photoTrip, photoKind, photoTarget } = slot.dataset;
    try {
        const path = `/trip-photos/${photoTrip}/planning/${photoKind}/${photoTarget}/visitor`;
        const response = await fetch(path, { cache: 'no-store' });
        if (!response.ok) return;
        const items = await response.json();
        // Decode in parallel, keeping the listing order regardless of download completion order.
        const results = await Promise.allSettled(items.map(async ({ url }) => {
            const image = new Image();
            image.src = url;
            await image.decode();
            return { url, image };
        }));
        const visible = results.flatMap(result => result.status === 'fulfilled' ? [result.value] : []);
        if (!visible.length) { slot.remove(); return; }
        const links = visible.map(({ url, image }, index) => {
            const link = document.createElement('a');
            link.href = url;
            link.target = '_blank';
            link.rel = 'noopener';
            link.className = 'btn btn-outline-secondary btn-sm';
            image.alt = `Photo ${index + 1} of ${visible.length}`;
            image.className = 'trip-planning-thumbnail rounded';
            link.append(image);
            return link;
        });
        slot.append(...links);
        slot.classList.add('d-flex', 'flex-wrap', 'gap-1');
        slot.hidden = false;
    } catch { /* The containing itinerary remains usable without photos. */ }
};

const checks = new WeakMap();
const visible = new Set();
const galleries = new IntersectionObserver(entries => {
    for (const entry of entries) {
        if (!entry.isIntersecting) continue;
        galleries.unobserve(entry.target);
        for (const slot of entry.target.querySelectorAll(':scope > [data-planning-gallery]')) void loadGallery(slot);
    }
});
const mounted = new WeakSet();
const observer = new IntersectionObserver(entries => {
    for (const entry of entries) {
        const slot = entry.target;
        if (!entry.isIntersecting) {
            visible.delete(slot);
            continue;
        }
        if (!visible.has(slot)) {
            visible.add(slot);
            void checks.get(slot)?.();
        }
    }
});

const mount = (root) => {
    root.querySelectorAll('[data-live-cover], [data-planning-gallery]').forEach(slot => {
        if (mounted.has(slot)) return;
        mounted.add(slot);
        if (!slot.matches('[data-live-cover]')) {
            if (slot.parentElement) galleries.observe(slot.parentElement);
            return;
        }
        coverSlot(slot, checks);
        if (checks.has(slot)) observer.observe(slot);
    });
};
mount(document);
const quickView = document.querySelector('#tripQuickView');
if (quickView) new MutationObserver(() => mount(quickView)).observe(quickView, { childList: true, subtree: true });
document.addEventListener('visibilitychange', () => {
    if (document.visibilityState !== 'visible') return;
    for (const slot of visible) {
        if (slot.isConnected) void checks.get(slot)?.();
        else visible.delete(slot);
    }
});
