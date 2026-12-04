/** Exact byte framing for the lifecycle receipt contract. */
export const contract = 'trip-lifecycle-receipt-1';
export const proofHeader = 'X-Wayfarer-Trip-Attempt';
export const isLifecycleId = value => typeof value === 'string' &&
    /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/.test(value) && value !== '00000000-0000-0000-0000-000000000000';
export const lifecycleFields = {
    'trip-create': ['receiptContract', 'Id', 'Name', 'Notes', 'IsPublic', 'ShareProgressEnabled', 'CenterLat', 'CenterLon', 'Zoom', 'CoverImageUrl', 'submitAction'],
    'trip-delete': ['receiptContract', 'id', 'tripInstanceId', 'returnMode', 'photoLossToken'],
    clone: ['receiptContract', 'id'],
    'kml-import': ['receiptContract', 'mode', 'targetTripId', 'reviewToken', 'choices', 'file']
};
const utf8 = new TextEncoder();
const bytes = value => typeof value === 'string' ? utf8.encode(value) : value;
const uint = number => {
    const result = new Uint8Array(4);
    new DataView(result.buffer).setUint32(0, number);
    return result;
};

/** Hashes length-prefixed UTF-8 or binary frames using the published byte order. */
export async function framedDigest(frames) {
    const parts = frames.map(bytes);
    const buffer = new Uint8Array(parts.reduce((size, part) => size + part.length + 4, 0));
    let offset = 0;
    for (const part of parts) {
        buffer.set(uint(part.length), offset);
        buffer.set(part, offset + 4);
        offset += part.length + 4;
    }
    const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', buffer));
    return 'sha256:' + Array.from(digest, byte => byte.toString(16).padStart(2, '0')).join('');
}

/** Freezes ordered values, including Razor's true/false checkbox pair and omitted members. */
export function lifecycleForm(kind, form, scope) {
    const values = new URLSearchParams([['receiptContract', contract]]);
    for (const field of lifecycleFields[kind].slice(1)) {
        for (const value of form.getAll(field)) values.append(field, value);
    }
    return { kind, scope, shape: 'form', body: values.toString() };
}

/** Freezes the serialized JSON before hashing, issuing or persisting an attempt. */
export const lifecycleJson = (kind, scope, input) => ({
    kind, scope, shape: 'json', body: JSON.stringify({ receiptContract: contract, ...input })
});

/** Binds multipart decoded fields and binary data independently of MIME boundary and filename. */
export async function requestDigest(account, { kind, scope, shape, body }, fileBytes) {
    const prefix = [contract, kind, 'web', account, shape, uint(scope.length), ...scope.map(id => id ?? '')];
    if (shape === 'json') return framedDigest([...prefix, body]);
    const form = new URLSearchParams(body);
    const fields = lifecycleFields[kind].flatMap(field => {
        if (field === 'photoLossToken' && !form.has(field)) return [];
        const values = field === 'file' ? [fileBytes] : form.getAll(field);
        return [field, uint(values.length), ...values];
    });
    return framedDigest([...prefix, ...fields]);
}
