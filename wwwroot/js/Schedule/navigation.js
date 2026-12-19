/** Explicit object selection alone may move the underlying viewer. */
export const openTarget = (root, target) => {
    const { type, id } = target;
    const selector = type === 'region' ? '.accordion-item' : '.' + type + '-list-item';
    const node = type === 'trip' ? document.querySelector('#sidebar-primary h5')
        : document.querySelector(`#sidebar-primary ${selector}[data-${type}-id="${id}"]`);
    if (!node) return false;
    root.close();
    const collapse = node.closest('.accordion-collapse');
    if (collapse && !collapse.classList.contains('show')) bootstrap.Collapse.getOrCreateInstance(collapse, { toggle: false }).show();
    if (type === 'place') node.click();
    if (type === 'segment') node.querySelector('.segment-selection-button')?.click();
    const focus = type === 'place' ? document.querySelector('#sidebar-secondary .btn-back') ?? node : node;
    focus.tabIndex = -1;
    focus.focus();
    focus.scrollIntoView({ block: 'center' });
    return true;
};
