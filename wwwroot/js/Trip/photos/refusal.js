const reasons = {
    'gallery-changed': 'The saved gallery or connection changed.',
    'selection-invalid': 'A selected preview no longer belongs to the current photo source.',
    'selection-changed': 'A selected preview changed.',
    'photo-unavailable': 'At least one selected photo is unavailable.',
    'media-unavailable': 'The media is unavailable.',
    'preview-changed': 'The preview changed.',
    'gallery-limit': 'This gallery can contain at most 30 photos.',
    'attempt-expired': 'The attempt expired without a retained save result.',
    'attempt-mismatch': 'The request did not match the prepared change.',
    'attachment-missing': 'The attachment no longer exists.'
};

/** Receipt history describes the refusal without telling an owner to edit a current draft. */
export const refusalReason = reason => Object.hasOwn(reasons, reason) ? reasons[reason] : '';

/** These corrections are useful only for the selection that actually received the refusal. */
export const selectionCorrection = (reason, cover) => {
    if (reason !== 'selection-invalid' && reason !== 'selection-changed') return '';
    if (cover) return 'Choose the staged Immich cover photo again to get a fresh preview.';
    return 'Remove it from the selection. Browse to a fresh preview before selecting the photo again.';
};
