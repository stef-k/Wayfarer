/** Use existing owner previews, one listing per visible object and only for the same lifetime. */
export const photos = (content, rows, signal) => {
    const lookup = new Map(rows.map(row => [row.key, row]));
    const listings = new Map();
    for (const card of content.querySelectorAll('[data-object]')) {
        if (!card.closest('.sc-agenda') || card.querySelector('.sc-photo')) continue;
        const { target, tripId } = lookup.get(card.dataset.object);
        if (!target.gallery && !target.cover) continue;
        const path = '/trip-photos/' + tripId +
            (!target.gallery || target.gallery.kind === 'trip' ? '' : `/planning/${target.gallery.kind}/${target.id}`);
        const key = target.type + target.id;
        if (!listings.has(key)) listings.set(key, preview(path, target, signal));
        listings.get(key).then(url => {
            if (!url || !card.isConnected) return;
            const image = new Image(64, 56);
            image.alt = '';
            image.className = 'sc-photo rounded';
            image.onerror = () => image.remove();
            image.src = url;
            card.lastElementChild.before(image);
        });
    }
};
const preview = async (path, target, signal) => {
    if (!target.gallery) return target.cover;
    try {
        const response = await fetch(path + '/owner', { cache: 'no-store', signal });
        if (!response.ok) return target.cover;
        const gallery = await response.json();
        if (gallery.instance === target.gallery.instance) return gallery.photos.find(photo => photo.url)?.url ?? target.cover;
    } catch { return target.cover; }
};


/** A missing marker falls back once in either context. */
export const markers = root => root.addEventListener('error', event => {
    const img = event.target;
    if (!img.hasAttribute('data-marker')) return;
    img.removeAttribute('data-marker');
    img.src = '/icons/wayfarer-map-icons/dist/png/marker/bg-blue/marker.png';
}, true);
