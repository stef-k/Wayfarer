// Populate this flat gallery from admitted opaque URLs only. On outage or zero results it stays absent.
const section = document.querySelector('#public-journal-photos');

if (section) {
    const display = async () => {
        const response = await fetch(`/visit-photos/visitor/${section.dataset.trip}`, { credentials: 'omit', cache: 'no-store' });
        if (!response.ok) return;
        const urls = await response.json();
        const container = section.querySelector('[data-journal-images]');
        for (const url of urls) {
            const link = document.createElement('a');
            link.href = url;
            link.target = '_blank';
            link.rel = 'noopener';
            const image = document.createElement('img');
            image.className = 'rounded object-fit-cover';
            image.width = 100;
            image.height = 84;
            image.alt = 'Journal photo';
            image.addEventListener('load', () => { section.hidden = false; }, { once: true });
            image.addEventListener('error', () => {
                link.remove();
                if (container.childElementCount === 0) section.hidden = true;
            }, { once: true });
            link.append(image);
            container.append(link);
            image.src = url;
        }
    };
    void display().catch(() => {});
}
