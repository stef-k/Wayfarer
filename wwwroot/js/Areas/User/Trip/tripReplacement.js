import { isLifecycleId } from './lifecycleWire.js';

/** Only a complete, server-issued comparison qualifies the original edit. */
export const replacementHeaders = { 'X-Wayfarer-Trip-Replacement': '1' };
export const validBase = value => typeof value === 'string' && value.length === 104 &&
    /^r1\.[a-f0-9]{64}\./.test(value) && isLifecycleId(value.slice(68));

/** Compare scope only for presentation. Different authorities and lifetimes mean unknown continuity. */
export const replaced = (before, now) => validBase(before) && validBase(now) &&
    before !== now && before.slice(0, 68) === now.slice(0, 68);

/** Selected reuse refers to the destination on the frozen action, including direct Region children. */
export function selectedReuse(action) {
    return (action.items ?? []).flatMap(item => [item, ...(item.children ?? [])])
        .filter(item => item.decision === 'reuse' && item.destinationId &&
            (['notes', 'planning'].some(key => item.fields?.[key] && item.fields[key].operation !== 'keep')));
}

/** Applies equally to old retained bytes, the form slot and the final dispatch. */
export function affected(kind, input) {
    if (kind === 'planning-save') return true;
    if (kind === 'copy' || kind === 'compose-apply') return selectedReuse(input).length > 0;
    if (kind === 'segment-save') return input.value && input.value.contract !== 'segment-route-notes-1' || input.value?.changes?.notesHtml != null;
    return (kind === 'metadata' || kind === 'place-save' || kind.endsWith('-fields')) && input.changes?.notesHtml != null;
}

/** Never send even an issuance request for an affected draft lacking original evidence. */
export function capability(kind, input) {
    if (!affected(kind, input)) return {};
    if (!validBase(input.replacementBase)) throw new Error('unsupported');
    return { replacementCheck: 1 };
}

/** Only an exact JSON numeric token counts. The caller also checks decoded duplicate names and the closed shape. */
export function consumeCapability(raw, value) {
    if (value.replacementCheck !== 1) throw new Error('unsupported');
    const fields = raw.matchAll(/("(?:[^"\\]|\\.)*")\s*:\s*([^\s,}]+)/g);
    for (const [, name, literal] of fields) {
        if (JSON.parse(name) === 'replacementCheck' && literal === '1') {
            delete value.replacementCheck;
            return;
        }
    }
    throw new Error('unsupported');
}

/** Map each selected Trip field to the existing metadata submission keys. */
const rootEffects = { name: ['name'], notes: ['notesHtml'], tags: ['tags'],
    cover: ['coverImage'], viewport: ['center', 'zoom'] };

/** Include structural siblings of the affected selection and the wider Segment owner. */
export function selectionEffects(action) {
    const effects = new Set();
    if (!selectedReuse(action).length) return [];
    for (const item of action.items.flatMap(value => [value, ...(value.children ?? [])])) {
        if (item.decision === 'skip') continue;
        const id = item.destinationId;
        if (item.kind === 'segment' || item.fields?.location) effects.add('segments/*');
        if (item.decision === 'copy' || item.decision === 'remove') effects.add(item.kind + '-list/*');
        for (const anchor of item.anchors ?? []) if (anchor.destinationId) effects.add('place/' + anchor.destinationId);
        if (item.expectedParentId) effects.add('region/' + item.expectedParentId);
        if (item.regionId) effects.add('region/' + item.regionId);
        if (item.newRegionName) effects.add('region-list/*');
        if (!id) continue;
        if (item.fields?.planning && item.fields.planning.operation !== 'keep') effects.add('planning-' + item.kind + '/' + id);
        if (item.kind === 'trip') {
            for (const [field, keys] of Object.entries(rootEffects)) {
                if (item.fields?.[field] && item.fields[field].operation !== 'keep')
                    keys.forEach(key => effects.add('metadata/' + key));
            }
        } else effects.add(item.kind + '/' + id);
    }
    return [...effects];
}
