import { privateAccount } from './replacementCustody.js';

/** Verify the current signed-in subject without requiring a surviving Trip or workspace. */
export async function signedInHere(account) {
    const [, root] = privateAccount(account);
    const response = await fetch(new URL('User/Trip', root), {
        credentials: 'same-origin', cache: 'no-store', redirect: 'error', headers: { Accept: 'text/html' }
    });
    if (response.status !== 200 || response.redirected || new URL(response.url).origin !== location.origin) return false;
    const page = new DOMParser().parseFromString(await response.text(), 'text/html');
    const application = page.documentElement.dataset.applicationRoot;
    return !!application && new URL(application, location.origin).href === root &&
        page.getElementById('trip-metadata-recovery')?.dataset.accountId === account;
}

/** Each visit owns its callbacks. Hiding or changing accounts immediately withdraws the previous presentation. */
export function guardRecovery(root, account, reveal, withdraw = () => {}, qualify = async _current => true, unavailable = () => {}) {
    let visit = 0;
    const hide = () => {
        visit++;
        root.hidden = true;
        root.inert = true;
        root.dataset.recoveryVisit = '';
        withdraw();
    };
    const refresh = async () => {
        hide();
        const current = visit;
        if (document.hidden || !account) return;
        try {
            const active = () => current === visit && root.isConnected;
            if (!await signedInHere(account) || !active() || !await qualify(active) || !active()) return;
            root.dataset.recoveryVisit = String(current);
            root.inert = false;
            root.hidden = false;
            reveal();
        } catch { /* Keep unavailable content hidden until the next authenticated visit. */ }
        finally { if (current === visit && root.isConnected && root.hidden) unavailable(); }
    };
    const restore = event => { if (event.persisted) void refresh(); };
    window.addEventListener('focus', refresh);
    window.addEventListener('pageshow', restore);
    window.addEventListener('pagehide', hide);
    document.addEventListener('visibilitychange', refresh);
    void refresh();
    return () => {
        hide();
        window.removeEventListener('focus', refresh);
        window.removeEventListener('pageshow', restore);
        window.removeEventListener('pagehide', hide);
        document.removeEventListener('visibilitychange', refresh);
    };
}

/** A delayed gesture cannot acquire the authority of a later visit, even for the same subject. */
export function recoveryVisit(rootId) {
    const root = document.getElementById(rootId);
    const visit = root?.dataset.recoveryVisit;
    return () => visit !== '' && !!root && root.isConnected !== false &&
        document.getElementById(rootId) === root && root.dataset.recoveryVisit === visit;
}
