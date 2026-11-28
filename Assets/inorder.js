// In-Order Wildcards: the copy icon next to an image's "inorder_<file>: line N of M" metadata entry copies the tag
// that redoes that line - <inorder:<file>, start=N> - instead of the text "line N of M". Nothing else changes.
document.addEventListener('click', e => {
    let button = e.target && e.target.closest ? e.target.closest('.prompt-copy-button') : null;
    if (!button) {
        return;
    }
    let block = button.closest('.param_view_block');
    let nameElem = block ? block.querySelector('.param_view_name') : null;
    let valueElem = block ? block.querySelector('.param_view') : null;
    if (!nameElem || !valueElem) {
        return;
    }
    let name = nameElem.textContent.trim().replace(/:$/, '');
    if (!name.startsWith('inorder_')) {
        return;
    }
    let match = valueElem.textContent.trim().match(/^line (\d+) of \d+$/);
    if (!match) {
        return;
    }
    // stop Swarm's own copy (the button's onclick) and copy the tag instead
    e.stopImmediatePropagation();
    e.preventDefault();
    copyText(`<inorder:${name.substring('inorder_'.length)}, start=${match[1]}>`);
    doNoticePopover('Copied!', 'notice-pop-green');
}, true);
