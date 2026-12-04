// Populate this flat gallery from admitted opaque URLs only. On outage or zero results it stays absent.
const section = document.querySelector('#public-journal-photos');

if (section) {
    const container = section.querySelector('[data-journal-images]');
    const dialog = section.querySelector('dialog');
    const large = dialog.querySelector('img');
    const count = dialog.querySelector('[data-position]');
    const previous = dialog.querySelector('[data-previous]');
    const next = dialog.querySelector('[data-next]');
    const admitted = [];
    let active;

    /** Navigation and positions reflect only the currently loaded visitor images. */
    const show = item => {
        const index = admitted.indexOf(item);
        if (index < 0) return;
        active = item;
        count.textContent = `${index + 1} of ${admitted.length}`;
        previous.disabled = index === 0;
        next.disabled = index + 1 === admitted.length;
        large.src = item.url;
        if (!dialog.open) dialog.showModal();
    };
    previous.addEventListener('click', () => show(admitted[admitted.indexOf(active) - 1]));
    next.addEventListener('click', () => show(admitted[admitted.indexOf(active) + 1]));
    dialog.querySelector('[data-close]').addEventListener('click', () => dialog.close());
    large.addEventListener('error', () => {
        if (dialog.open) dialog.close();
        active?.remove();
    });

    /** Keep server ordering even when image requests finish in a different order. */
    const thumbnail = (url, order) => {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'btn btn-link p-0';
        button.hidden = true;
        const image = document.createElement('img');
        image.className = 'rounded object-fit-cover';
        image.width = 100;
        image.height = 84;
        image.alt = 'Open journal photo';
        const item = { url, order, remove: () => {
            const index = admitted.indexOf(item);
            if (index >= 0) admitted.splice(index, 1);
            button.remove();
            section.hidden = admitted.length === 0;
        } };
        image.addEventListener('load', () => {
            admitted.push(item);
            admitted.sort((a, b) => a.order - b.order);
            if (dialog.open && admitted.includes(active)) show(active);
            section.hidden = false;
            button.hidden = false;
        }, { once: true });
        image.addEventListener('error', item.remove, { once: true });
        button.addEventListener('click', () => show(item));
        button.append(image);
        container.append(button);
        image.src = url;
    };

    const display = async () => {
        const response = await fetch(`/visit-photos/visitor/${section.dataset.trip}`, { credentials: 'omit', cache: 'no-store' });
        if (response.ok) (await response.json()).forEach(thumbnail);
    };
    void display().catch(() => {});
}
