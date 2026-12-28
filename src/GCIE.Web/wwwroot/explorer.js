// The tab "Explore image": folders on the left, the content of the selected one on the right.
import { $, element, formatSize, icon, incomplete, percent, read, save } from './page.js';
import { createZip, safeName } from './zip.js';

const maxRows = 500;
const bigZip = 500e6; // from this size on, there is a hint about the memory
const collator = new Intl.Collator('en', { numeric: true, sensitivity: 'base' });
const kinds = { D: 'Folder', T: 'TGC image', A: 'Archive', F: 'File' };

let root = null;
let all = [];
let selected = null;
let sort = { key: 'name', down: false };
let onNavigate = () => {};
let readArchive = null;
let steps = 0;      // counts every change of the list, to notice them while an archive is loading
let job = null;     // the ZIP that is being created, or the file that is being decompressed

/**
 * Shows the entries of an image or archive. source has their data (see read in page.js). navigate is called when the user opens
 * a folder. readArchive gets the blob of an archive and returns a promise of { entries, data: blob of the decompressed archive, or null if it was not compressed }.
 */
export function open(source, name, entries, navigate, readArchiveCallback) {
    cancelJob();
    onNavigate = navigate;
    readArchive = readArchiveCallback;
    root = { id: -1, kind: 'D', name, parent: null, children: [], open: true };
    all = [];
    addEntries(entries, root, source);
    sort = { key: 'name', down: false };
    $('search').value = '';
    $('tree').replaceChildren(treeItem(root, 1));
    show(root);
}

/** Adds entries below a node. source contains their data: the image or a decompressed archive. */
function addEntries(entries, top, source) {
    const first = all.length;
    for (const [parent, kind, name, size, offset, target, error, compression] of entries) {
        const node = {
            id: all.length, kind, name, size, offset, target, source, compression,
            error: error && `Not readable as TGC. ${error}`,
            parent: parent < 0 ? top : all[first + parent], children: kind === 'D' || kind === 'T' ? [] : null
        };
        // Offset and size come from the image. An empty file has no data, so its offset doesn't matter.
        node.broken = kind !== 'D' && size > 0 && offset + size > source.size;
        node.parent.children.push(node);
        all.push(node);
    }
}

const dataOf = node => read(node.source, node.offset, node.size).result;

/** Reads an archive when it is opened for the first time and shows it, unless the user went somewhere else meanwhile. */
async function openArchive(node) {
    if (!node.children) {
        if (node.loading) return;
        node.loading = true;
        const step = steps;
        const images = root;
        $('count').textContent = `Opening ${node.name} …`;
        let archive, blob;
        try {
            blob = await dataOf(node);
            archive = await readArchive(blob);
        } catch (error) {
            // Only a file after all. It can still be saved.
            node.kind = 'F';
            node.error = `Could not be opened. ${error.message}`;
        }
        node.loading = false;
        if (images !== root) return; // another image was opened
        if (archive) {
            node.children = [];
            addEntries(archive.entries, node, archive.data ?? blob);
            refreshTree(node.parent);
        }
        if (!archive || step !== steps) {
            render();
            return;
        }
    }
    expand(node, true);
    select(node);
}

/** Opens a folder by its id, without calling navigate. */
export function goTo(id) {
    $('search').value = '';
    show(all[id] ?? root);
}

export const currentId = () => selected?.id ?? -1;

function select(node) {
    $('search').value = '';
    if (node !== selected) {
        show(node);
        onNavigate(node.id);
    } else {
        show(node);
    }
}

const pathOf = node => {
    const path = [];
    for (let n = node; n; n = n.parent) path.unshift(n);
    return path;
};

// --- Tree (folders and TGCs only). The items of a folder are created when it is expanded for the first time. ---
const foldersOf = node => (node.folders ??= node.children.filter(n => n.children).sort((a, b) => collator.compare(a.name, b.name)));

function treeItem(node, level) {
    const item = element('li');
    item.setAttribute('role', 'treeitem');
    item.setAttribute('aria-level', level);
    item.tabIndex = -1;
    item.node = node;
    node.item = item;
    node.group = null;
    const row = element('div', 'node');
    row.style.setProperty('--level', level - 1);
    const arrow = element('span', 'arrow');
    row.append(arrow, icon(node.kind), element('span', 'name', node.name));
    item.append(row);
    item.setAttribute('aria-label', node.name);
    if (foldersOf(node).length > 0) {
        item.setAttribute('aria-expanded', 'false');
        if (node.open) expand(node, true);
    }
    return item;
}

/** Creates the items below a folder again. An archive only appears in the tree after it was opened: there can be hundreds. */
function refreshTree(node) {
    node.folders = null;
    const old = node.item;
    if (!old) return; // not created yet
    const { scrollTop } = $('tree');
    old.replaceWith(treeItem(node, Number(old.getAttribute('aria-level'))));
    selected.item.setAttribute('aria-selected', 'true');
    selected.item.tabIndex = 0;
    $('tree').scrollTop = scrollTop;
}

function expand(node, open) {
    node.open = open;
    if (!node.item || foldersOf(node).length === 0) return;
    node.item.setAttribute('aria-expanded', open);
    if (open && !node.group) {
        node.group = element('ul');
        node.group.setAttribute('role', 'group');
        const level = Number(node.item.getAttribute('aria-level')) + 1;
        node.group.append(...foldersOf(node).map(n => treeItem(n, level)));
        node.item.append(node.group);
    }
    if (node.group) node.group.hidden = !open;
}

function focusItem(node) {
    for (const item of $('tree').querySelectorAll('[tabindex="0"]')) item.tabIndex = -1;
    node.item.tabIndex = 0;
    node.item.focus();
}

$('tree').addEventListener('click', e => {
    const node = e.target.closest('li')?.node;
    if (!node) return;
    if (e.target.closest('.arrow') && foldersOf(node).length > 0) {
        expand(node, !node.open);
    } else {
        expand(node, true);
        select(node);
    }
});
$('tree').addEventListener('keydown', e => {
    const node = document.activeElement.node;
    if (!node || e.ctrlKey || e.altKey || e.metaKey) return;
    const visible = [...$('tree').querySelectorAll('li')].filter(i => !i.closest('ul[hidden]'));
    const index = visible.indexOf(node.item);
    const move = item => { if (item) focusItem(item.node); };
    switch (e.key) {
        case 'ArrowDown': move(visible[index + 1]); break;
        case 'ArrowUp': move(visible[index - 1]); break;
        case 'Home': move(visible[0]); break;
        case 'End': move(visible.at(-1)); break;
        case 'ArrowRight':
            if (foldersOf(node).length > 0) { if (node.open) move(foldersOf(node)[0].item); else expand(node, true); }
            break;
        case 'ArrowLeft':
            if (node.open && foldersOf(node).length > 0) expand(node, false); else if (node.parent) focusItem(node.parent);
            break;
        case 'Enter': case ' ': select(node); break;
        default: return;
    }
    e.preventDefault();
});

// --- List ---
function show(node) {
    selected = node;
    for (const n of pathOf(node).slice(0, -1)) expand(n, true);
    for (const item of $('tree').querySelectorAll('[aria-selected="true"]')) item.removeAttribute('aria-selected');
    for (const item of $('tree').querySelectorAll('[tabindex="0"]')) item.tabIndex = -1;
    node.item.setAttribute('aria-selected', 'true');
    node.item.tabIndex = 0;
    // Only scroll the tree, not the page
    const row = node.item.firstChild.getBoundingClientRect();
    const box = $('tree').getBoundingClientRect();
    if (row.top < box.top || row.bottom > box.bottom) $('tree').scrollTop += row.top - box.top - box.height / 3;
    $('list-box').scrollTop = 0;
    render();
}

function matcher(text) {
    text = text.trim();
    if (!text) return null;
    if (/[*?]/.test(text)) {
        // Wildcards: the whole name has to match, like *.thp
        const pattern = text.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*+/g, '.*').replace(/\?/g, '.');
        const regex = new RegExp(`^${pattern}$`, 'is');
        return n => regex.test(n.name);
    }
    text = text.toLowerCase();
    return n => n.name.toLowerCase().includes(text);
}

function sorted(nodes) {
    const direction = sort.down ? -1 : 1;
    return [...nodes].sort((a, b) => {
        if ((a.kind === 'D') !== (b.kind === 'D')) return a.kind === 'D' ? -1 : 1; // folders always first
        const difference = sort.key === 'size' ? (a.size ?? 0) - (b.size ?? 0) : 0;
        return (difference || collator.compare(a.name, b.name)) * direction;
    });
}

function render(limit = maxRows) {
    steps++;
    const matches = matcher($('search').value);
    const nodes = sorted(matches ? all.filter(matches) : selected.children);

    const crumbs = matches ? [element('span', '', `Search results in ${root.name}`)] : pathOf(selected).map(n => {
        const last = n === selected;
        const crumb = element(last ? 'span' : 'button', last ? '' : 'link', n.name);
        if (last) crumb.setAttribute('aria-current', 'location'); else crumb.onclick = () => select(n);
        return crumb;
    });
    $('crumbs').replaceChildren(...crumbs.map(c => { const item = element('li'); item.append(c); return item; }));

    for (const key of ['name', 'size']) {
        $(`sort-${key}`).closest('th').setAttribute('aria-sort', sort.key !== key ? 'none' : sort.down ? 'descending' : 'ascending');
    }

    $('zip-folder').hidden = !!matches || selected.children.length === 0;
    $('container-hint').hidden = !!matches || !containsContainer(selected);
    // Archives that are not in the list matter, too: their content could be missing in the results
    $('search-hint').hidden = !matches || !all.some(n => n.kind === 'A' && !n.children && !n.broken);
    $('list').replaceChildren(...nodes.slice(0, limit).map(n => listRow(n, !!matches)));
    $('more').hidden = nodes.length <= limit;
    $('more').textContent = `Show all ${nodes.length} entries`;

    const files = nodes.filter(n => n.kind !== 'D');
    const folders = nodes.length - files.length;
    $('count').textContent = nodes.length === 0 ? (matches ? 'Nothing found.' : 'This folder is empty.') : [
        folders > 0 && `${folders} ${folders === 1 ? 'folder' : 'folders'}`,
        files.length > 0 && `${files.length} ${files.length === 1 ? 'file' : 'files'}, ${formatSize(files.reduce((sum, n) => sum + n.size, 0))}`
    ].filter(Boolean).join(', ');
}

function listRow(node, withPath) {
    const row = element('tr');
    const name = element('td', 'name-cell');
    const box = element('div', 'entry');
    const text = element('div', 'text');
    const canOpen = node.children || (node.kind === 'A' && !node.broken);
    const label = element(canOpen ? 'button' : 'span', canOpen ? 'link' : '', node.name);
    if (canOpen) label.onclick = node.kind === 'A' ? () => openArchive(node) : () => { expand(node, true); select(node); };
    text.append(label);
    if (withPath) {
        const path = element('button', 'link path', '/' + pathOf(node.parent).slice(1).map(n => n.name).join('/'));
        path.setAttribute('aria-label', `Open folder ${path.textContent}`);
        path.onclick = () => select(node.parent);
        text.append(path);
    }
    if (node.broken) {
        text.append(element('span', 'note bad', incomplete));
    } else if (node.error) {
        text.append(element('span', 'note', node.error));
    } else if (node.compression) {
        text.append(element('span', 'note', `Compressed with ${node.compression}`)); // and saved like that, too
    }
    const symbol = icon(node.kind);
    symbol.setAttribute('aria-label', kinds[node.kind]);
    symbol.setAttribute('role', 'img');
    symbol.removeAttribute('aria-hidden');
    box.append(symbol, text);
    name.append(box);

    const size = element('td', 'size', node.kind === 'D' ? '' : formatSize(node.size));
    if (node.kind !== 'D') size.title = `${node.size.toLocaleString('en')} bytes`;
    const action = element('td', 'action');
    if (node.kind !== 'D' && !node.broken) {
        const target = node.target ?? node.name;
        const button = iconButton('save', `Save ${target}`);
        if (node.target) button.title = `Save as ${target}, matching its byte order`;
        button.onclick = () => saveFile(node, target);
        if (!(node.source instanceof Blob)) {
            button.classList.add('job');
            button.disabled = !!job;
        }
        action.append(button);
    }
    if (node.kind === 'D' && node.children.length > 0) {
        const button = iconButton('save-folder', `Save folder ${node.name} as ZIP`);
        button.classList.add('job');
        button.disabled = !!job;
        button.onclick = () => saveZip(node);
        action.append(button);
    }
    row.append(name, size, action);
    return row;
}

/** A button without text. Its label is also shown as tooltip. */
function iconButton(symbol, label) {
    const button = element('button', 'tool');
    button.setAttribute('aria-label', label);
    button.title = label;
    button.append(icon(symbol));
    return button;
}

// --- Saving. Creating a ZIP and decompressing take a while, so there is only one of these jobs at a time. ---
async function saveFile(node, name) {
    const run = read(node.source, node.offset, node.size, done => { $('zip-text').textContent = `Decompressing ${name} … ${percent(done / node.size)}`; });
    if (!(node.source instanceof Blob)) {
        job = run;
        setJobStatus('');
    }
    try {
        save(await run.result, name);
        endJob(run, '');
    } catch (error) {
        endJob(run, `Could not save ${name}. ${error.message}`);
    }
}

const containsContainer = folder => folder.children.some(n => n.kind === 'T' || n.kind === 'A' || (n.kind === 'D' && containsContainer(n)));

/** Everything below a folder or TGC, with paths relative to it. TGCs and archives below it are saved as files, like with their own button. */
function collect(folder) {
    const entries = [];
    let skipped = 0;
    const add = (node, prefix) => {
        // Different names in the image can become the same name here, and Windows and macOS ignore the case
        const used = new Set();
        const unique = name => {
            let result = name;
            for (let i = 2; used.has(result.toLowerCase()); i++) result = name.replace(/(\.[^.]*)?$/, extension => ` (${i})${extension}`);
            used.add(result.toLowerCase());
            return result;
        };
        for (const child of node.children) {
            if (child.broken) { skipped++; continue; }
            const path = prefix + unique(safeName(child.target ?? child.name));
            if (child.kind !== 'D') {
                entries.push({ path, source: child.source, offset: child.offset, size: child.size });
            } else if (child.children.length > 0) {
                add(child, `${path}/`);
            } else {
                entries.push({ path: `${path}/`, offset: 0, size: 0 });
            }
        }
    };
    add(folder, '');
    return { entries, skipped };
}

function setJobStatus(text, isError) {
    $('zip-text').textContent = text;
    $('zip-text').classList.toggle('bad', !!isError);
    $('zip-cancel').hidden = !job;
    for (const button of document.querySelectorAll('.job')) button.disabled = !!job;
}

/** Shows the problem of a job (or an empty text), unless another one was started meanwhile. */
function endJob(run, problem) {
    if (job !== run) return;
    job = null;
    setJobStatus(problem, true);
}

async function saveZip(folder) {
    const { entries, skipped } = collect(folder);
    const name = (folder.kind === 'D' && folder.parent ? folder.name : folder.name.replace(/\.[^.]+$/, '')) + '.zip';
    const missing = count => count > 0 ? `${count} incomplete ${count === 1 ? 'file' : 'files'} left out` : '';
    if (entries.length === 0) {
        setJobStatus(`${name} not created: ${missing(skipped)}.`, true);
        return;
    }
    // Files of a compressed image are in the memory until the ZIP is saved. The page can't notice every time that it is not
    // enough, sometimes the browser just closes it. So the user should know the reason before.
    const memory = entries.reduce((sum, e) => sum + (e.source instanceof Blob ? 0 : e.size), 0);
    const hint = memory >= bigZip ? ` This needs at least ${formatSize(memory)} of memory.` : '';
    const run = job = createZip(entries, part => { $('zip-text').textContent = `Creating ${name} … ${percent(part)}.${hint}`; });
    setJobStatus(`Creating ${name} … ${hint}`);
    try {
        const { blob, unreadable } = await run.result;
        save(blob, name);
        const text = missing(skipped + unreadable);
        endJob(run, text && `${name}: ${text}.`);
    } catch (error) {
        endJob(run, `Could not create ${name}. ${error.message}`);
    }
}

function cancelJob() {
    job?.cancel();
    job = null;
    setJobStatus('');
}
$('zip-folder').onclick = () => saveZip(selected);
$('zip-cancel').onclick = cancelJob;

$('search').addEventListener('input', () => { if (root) { $('list-box').scrollTop = 0; render(); } });
$('more').onclick = () => render(Infinity);
for (const key of ['name', 'size']) {
    $(`sort-${key}`).onclick = () => {
        sort = { key, down: sort.key === key ? !sort.down : key === 'size' }; // biggest files first
        render();
    };
}
