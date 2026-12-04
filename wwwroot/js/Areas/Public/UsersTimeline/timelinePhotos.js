/** Only full public detail asks for live admitted media. It can fail without changing the existing Notes or detail. */
export const loadVisitorTimelinePhotos = async (detail, id) => {
    const target = document.createElement('div');
    detail.append(target);
    try {
        const response = await fetch(`/timeline-photos/visitor/${id}`, { cache: 'no-store', credentials: 'omit' });
        if (!response.ok) return;
        const urls = await response.json();
        if (!target.isConnected || !urls.length) return;
        target.className = 'd-flex flex-wrap gap-2 mt-2';
        for (const url of urls) {
            const image = document.createElement('img');
            image.src = url;
            image.alt = 'Timeline photo';
            image.loading = 'lazy';
            image.width = 224;
            image.className = 'img-fluid rounded align-self-start';
            image.addEventListener('error', () => image.remove(), { once: true });
            target.append(image);
        }
    } catch { target.remove(); }
};
