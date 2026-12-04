import { test } from 'node:test';
import assert from 'node:assert/strict';
import { indexedConsent } from '../../wwwroot/js/Areas/User/Timeline/photo-detail.js';

/** Check the shipped decision at the component seam, without claiming browser layout evidence. */
test('indexed consent shows the facts and permits keeping the photo private without submitting', () => {
    const original = globalThis.document;
    const node = () => Object.assign(new EventTarget(), {
        children: [],
        append(...children) { this.children.push(...children); }
    });
    try {
        globalThis.document = { createElement: node };
        const root = node();
        const facts = { latitude: 35.3004, longitude: 25.16, instant: '2026-10-29T10:09:00Z', zone: 'UTC+0' };
        const submissions = [];
        let cancelled = 0;
        indexedConsent(root, facts, value => submissions.push(value), () => cancelled++);
        const [, indexed, explanation, label, share, , keep] = root.children;
        assert.equal(indexed.textContent, 'Point 35.3004, 25.16 · Time 2026-10-29T10:09:00Z · Indexed zone UTC+0');
        assert.match(explanation.textContent, /may come from file dates/);
        assert.equal(share.textContent, 'Show on public Timeline');
        assert.equal(share.disabled, true);
        keep.dispatchEvent(new Event('click'));
        assert.equal(cancelled, 1);
        assert.deepEqual(submissions, []);
        const [confirmation] = label.children;
        confirmation.checked = true;
        confirmation.dispatchEvent(new Event('change'));
        assert.equal(share.disabled, false);
        share.dispatchEvent(new Event('click'));
        assert.deepEqual(submissions, [true]);
    } finally { globalThis.document = original; }
});
