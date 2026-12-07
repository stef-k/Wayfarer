/** All gallery requests stay on Wayfarer and avoid stale browser-cache responses. */
export const photoHttp = (root) => {
    const { trip, photoKind, photoTarget } = root.dataset;
    const base = `/trip-photos/${trip}${photoKind ? `/planning/${photoKind}/${photoTarget}` : ''}`;
    const token = (root.querySelector('[name="__RequestVerificationToken"]') ??
        document.querySelector('#trip-editor-antiforgery [name="__RequestVerificationToken"]'))?.value ?? '';
    return async (route, options = {}) => {
        const { method = 'GET', body, proof, signal } = options;
        const headers = {};
        if (method === 'POST') headers.RequestVerificationToken = token;
        if (body !== undefined) headers['Content-Type'] = 'application/json';
        if (proof) headers['X-Wayfarer-Trip-Attempt'] = proof;
        const url = route.startsWith('settings/') ? `/trip-photos/${route}` : `${base}/${route}`;
        const response = await fetch(url, { method, headers, body, signal, cache: 'no-store', redirect: 'error' });
        if (!response.ok) throw Object.assign(new Error('Trip photo request unavailable'), { status: response.status });
        return response;
    };
};

/** DOM builders set text via textContent, including labels received from Immich. */
export const element = (tag, text, classes) => {
    const node = document.createElement(tag);
    if (text) node.textContent = text;
    if (classes) node.className = classes;
    return node;
};

/** Clickable UI never defaults to a form submit. */
export const button = (text, action, classes = 'btn btn-outline-secondary btn-sm') => {
    const node = element('button', text, classes);
    node.type = 'button';
    node.addEventListener('click', action);
    return node;
};
