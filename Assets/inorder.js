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
    // the editor as SwarmUI has it - the "Use Experimental Editor" box is never touched; the line can only be selected in
    // the normal editor (the experimental one has no text box)
    let modal = $(wildcardHelpers.modalElem);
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

// The prompt box's "<" suggestions: "inorder" in the list, then the wildcard files, then the options.
// <inorder:            -> the wildcard files (Tab/click: "<inorder:File" stays open)
// <inorder:File        -> ">" to close, ", start=", ", repeat", ", repeat="
// <inorder:File, ...,  -> the options not used yet, and ">"
// <inorder:a|b ...     -> a list: only a help line
// When a ">" already follows the cursor (editing a finished tag), no ">" is offered or added.
function inorderRegisterCompletion() {
    if (typeof promptTabComplete == 'undefined' || typeof wildcardHelpers == 'undefined') {
        setTimeout(inorderRegisterCompletion, 200);
        return;
    }
    const OPTIONS = [
        { key: 'start', text: 'start=', desc: 'jump to this line once (eg start=12), then carry on' },
        { key: 'repeat', text: 'repeat', desc: 'repeat one line with every image (the start= line, or the one it is at)' },
        { key: 'repeat', text: 'repeat=', desc: 'go through the lines from start= to this one (eg repeat=62), then from start= again' }
    ];
    let closedAfterCursor = () => {
        let box = document.activeElement;
        if (!box || typeof getTextContent != 'function' || typeof getTextSelRange != 'function') {
            return false;
        }
        try {
            return getTextContent(box).substring(getTextSelRange(box)[0]).trimStart().startsWith('>');
        }
        catch (e) {
            return false;
        }
    };
    let entry = (apply, shown, desc) => ({ raw: apply, name: apply, clean: shown, desc: desc });
    const LIST_HELP = '\nor a list: <inorder:a|b|c>, each image takes the next option';
    promptTabComplete.registerPrefix('inorder', 'Take the NEXT line of a wildcard file with each image, top to bottom - or the next option of a list <inorder:a|b|c> (In-Order Wildcards)', (suffix) => {
        if (suffix.includes('|')) {
            return ['\nlist: each image takes the next option, in order'];
        }
        let parts = suffix.split(',');
        let file = parts[0].trim();
        let fileLow = file.toLowerCase();
        let closed = closedAfterCursor();
        let last = parts[parts.length - 1].trim();
        let current = last.toLowerCase();
        let base = `<inorder:${parts.map(p => p.trim()).slice(0, -1).concat(['']).join(', ')}`;
        if (parts.length == 1) {
            let result = [];
            if (fileLow in wildcardHelpers.wildcardNameCheck) {
                let exact = wildcardHelpers.allWildcards.find(w => w.toLowerCase() == fileLow) || file;
                if (!closed) {
                    result.push(entry(`<inorder:${exact}>`, '>', 'done'));
                }
                for (let o of OPTIONS) {
                    result.push(entry(`<inorder:${exact}, ${o.text}`, `, ${o.text}`, o.desc));
                }
            }
            let files = promptTabComplete.getOrderedMatches(wildcardHelpers.allWildcards, fileLow).filter(w => w.toLowerCase() != fileLow);
            for (let w of files) {
                result.push(entry(`<inorder:${w}`, w, ''));
            }
            if (result.length == 0) {
                if (/^\d+(\.\d*)?\s*-\s*(\d+(\.\d*)?)?$/.test(file)) {
                    return ['\nnumbers: each image takes the next one, in order'];
                }
                return ['\nWildcard not found', LIST_HELP];
            }
            if (file == '') {
                result.push(LIST_HELP);
            }
            return result;
        }
        if (!(fileLow in wildcardHelpers.wildcardNameCheck)) {
            return ['\nWildcard not found'];
        }
        let used = parts.slice(1, -1).map(p => p.trim().toLowerCase().split('=')[0]).map(k => k == 's' ? 'start' : k == 'r' ? 'repeat' : k);
        let numberDone = /\d$/.test(current);
        if (/^(start|s)=\d*$/.test(current)) {
            // the hint goes last: Tab on a selected hint line does nothing
            let result = [];
            if (numberDone) {
                if (!closed) {
                    result.push(entry(`${base}${last}>`, '>', 'done'));
                }
                if (!used.includes('repeat')) {
                    result.push(entry(`${base}${last}, repeat`, ', repeat', OPTIONS[1].desc));
                    result.push(entry(`${base}${last}, repeat=`, ', repeat=', OPTIONS[2].desc));
                }
            }
            result.push('\nline number in the file, as the editor shows it');
            return result;
        }
        if (/^(repeat|r)=\d*$/.test(current)) {
            let result = [];
            if (numberDone) {
                if (!closed) {
                    result.push(entry(`${base}${last}>`, '>', 'done'));
                }
                if (!used.includes('start')) {
                    result.push(entry(`${base}${last}, start=`, ', start=', OPTIONS[0].desc));
                }
            }
            result.push('\nlast line of the range, as the editor shows it');
            return result;
        }
        let result = [];
        if ((current == 'repeat' || current == 'r') && !closed) {
            result.push(entry(`${base}${last}>`, '>', 'done'));
        }
        for (let o of OPTIONS) {
            if (used.includes(o.key) || !o.text.startsWith(current) || o.text == current) {
                continue;
            }
            result.push(entry(`${base}${o.text}`, o.text, o.desc));
        }
        if (!closed && current == '') {
            result.push(entry(`${base.replace(/, $/, '')}>`, '>', 'done'));
        }
        return result;
    });
}
inorderRegisterCompletion();

// the clickable text shows it's clickable
document.addEventListener('mouseover', e => {
    let entry = e.target && e.target.closest ? inorderEntryOf(e.target) : null;
    if (entry && entry.valueElem.contains(e.target) && entry.valueElem.style.cursor != 'pointer') {
        entry.valueElem.style.cursor = 'pointer';
        entry.valueElem.title = `Click to edit line ${entry.line} of ${entry.file}`;
    }
});
