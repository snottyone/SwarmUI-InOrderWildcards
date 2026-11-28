// In-Order Wildcards - the image metadata entry "inorder_<file>: line N of M":
// - its copy icon copies the tag that redoes that line, <inorder:<file>, start=N>, instead of the text "line N of M";
// - a click on "line N of M" opens SwarmUI's wildcard editor (the normal one) for that file, scrolled to line N with the
//   line selected. Saving there is SwarmUI's own save, which reloads the wildcard by itself.

/** The in-order entry an element belongs to: { file, line, valueElem }, or null. */
function inorderEntryOf(elem) {
    let block = elem && elem.closest ? elem.closest('.param_view_block') : null;
    let nameElem = block ? block.querySelector('.param_view_name') : null;
    let valueElem = block ? block.querySelector('.param_view') : null;
    if (!nameElem || !valueElem) {
        return null;
    }
    let name = nameElem.textContent.trim().replace(/:$/, '');
    if (!name.startsWith('inorder_')) {
        return null;
    }
    let match = valueElem.textContent.trim().match(/^line (\d+) of \d+$/);
    if (!match) {
        return null;
    }
    return { file: name.substring('inorder_'.length), line: parseInt(match[1]), valueElem: valueElem };
}

/** Selects (1-based) line `line` in the editor textarea and scrolls it into view (also when the window, not the box, scrolls). */
function inorderSelectLine(textarea, line) {
    let lines = textarea.value.split('\n');
    if (line < 1 || line > lines.length) {
        return;
    }
    let start = lines.slice(0, line - 1).join('\n').length + (line > 1 ? 1 : 0);
    let end = start + lines[line - 1].length;
    // how far down the line starts: a hidden copy of the box holding only the text above it
    let probe = textarea.cloneNode(false);
    probe.removeAttribute('id');
    probe.style.position = 'absolute';
    probe.style.visibility = 'hidden';
    probe.style.width = `${textarea.offsetWidth}px`;
    probe.style.height = '0px';
    probe.style.minHeight = '0px';
    probe.value = lines.slice(0, line - 1).join('\n');
    textarea.parentElement.appendChild(probe);
    let offset = line > 1 ? probe.scrollHeight : 0;
    probe.remove();
    textarea.focus();
    textarea.setSelectionRange(start, end);
    if (textarea.scrollHeight > textarea.clientHeight + 2) {
        textarea.scrollTop = Math.max(0, offset - textarea.clientHeight / 3);
        return;
    }
    let parent = textarea.parentElement;
    while (parent && parent !== document.body && !(parent.scrollHeight > parent.clientHeight + 2 && ['auto', 'scroll'].includes(getComputedStyle(parent).overflowY))) {
        parent = parent.parentElement;
    }
    if (parent && parent !== document.body) {
        let y = textarea.getBoundingClientRect().top - parent.getBoundingClientRect().top + parent.scrollTop + offset;
        parent.scrollTop = Math.max(0, y - parent.clientHeight / 3);
    }
}

/** Opens SwarmUI's wildcard editor for `file` at `line`. */
function inorderEditLine(file, line) {
    // the normal editor, not the experimental one (SwarmUI ticks that box by default on every page load) - same as unticking
    // it by hand; when the window closes again, the box goes back to how it was
    let modal = $(wildcardHelpers.modalElem);
    if (wildcardHelpers.experimentalEditorElem.checked) {
        wildcardHelpers.experimentalEditorElem.checked = false;
        wildcardHelpers.toggleExperimentalEditor();
        modal.one('hidden.bs.modal', () => {
            if (!wildcardHelpers.experimentalEditorElem.checked) {
                wildcardHelpers.experimentalEditorElem.checked = true;
                wildcardHelpers.toggleExperimentalEditor();
            }
        });
    }
    modal.one('shown.bs.modal', () => {
        let box = wildcardHelpers.contentsElem;
        if (box && box.tagName == 'TEXTAREA') {
            inorderSelectLine(box, line);
        }
    });
    wildcardHelpers.editWildcard({ name: file });
}

document.addEventListener('click', e => {
    if (!e.target || !e.target.closest) {
        return;
    }
    let button = e.target.closest('.prompt-copy-button');
    let entry = inorderEntryOf(e.target);
    if (!entry) {
        return;
    }
    if (button) {
        // stop SwarmUI's own copy (the button's onclick) and copy the tag instead
        e.stopImmediatePropagation();
        e.preventDefault();
        copyText(`<inorder:${entry.file}, start=${entry.line}>`);
        doNoticePopover('Copied!', 'notice-pop-green');
    }
    else if (entry.valueElem.contains(e.target)) {
        e.stopImmediatePropagation();
        e.preventDefault();
        inorderEditLine(entry.file, entry.line);
    }
}, true);

// the clickable text shows it's clickable
document.addEventListener('mouseover', e => {
    let entry = e.target && e.target.closest ? inorderEntryOf(e.target) : null;
    if (entry && entry.valueElem.contains(e.target) && entry.valueElem.style.cursor != 'pointer') {
        entry.valueElem.style.cursor = 'pointer';
        entry.valueElem.title = `Click to edit line ${entry.line} of ${entry.file}`;
    }
});
