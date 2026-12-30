import { $, element, formatSize, icon, incomplete, percent, read, save } from './page.js';
import * as explorer from './explorer.js';

// --- Calls into the worker ---
const pending = new Map();
let nextId = 1;
let markReady, markFailed;
const ready = new Promise((resolve, reject) => { markReady = resolve; markFailed = reject; });
ready.catch(() => {});
const worker = new Worker('./worker.js', { type: 'module' });
worker.onmessage = e => {
    if (e.data.ready) { markReady(); return; }
    if (e.data.progress !== undefined) { showProgress(e.data.progress); return; }
    const call = pending.get(e.data.id);
    if (!call) return; // canceled
    if (e.data.done !== undefined) { call.onProgress(e.data.done); return; }
    pending.delete(e.data.id);
    if (e.data.error !== undefined) call.reject(Object.assign(new Error(e.data.error), { isDamaged: e.data.isDamaged })); else call.resolve(e.data.result);
};
// The browser gives no reason if the script of the worker itself could not be loaded
worker.onerror = e => markFailed(new Error('Could not start GCIE. Reload the page, and check your connection and ad blocker. If this doesn\'t help, update your browser.'
    + (e.message ? ` (${e.message.replace(/^Uncaught /, '')})` : '')));
async function call(command, args) {
    await ready;
    return new Promise((resolve, reject) => {
        const id = nextId++;
        pending.set(id, { resolve, reject });
        worker.postMessage({ id, command, args });
    });
}

/** A compressed image, as a source of data like the blob of a normal one (see read in page.js). size is the uncompressed size. */
class CompressedImage {
    constructor(size) { this.size = size; }
    read(offset, size, onProgress) {
        const id = nextId++;
        const result = new Promise((resolve, reject) => {
            pending.set(id, { resolve, reject, onProgress });
            worker.postMessage({ id, command: 'readImage', args: { offset, size } });
        });
        return { result, cancel: () => { if (pending.delete(id)) worker.postMessage({ command: 'cancel', args: { id } }); } };
    }
}

// --- Lists of supported ROMs: GCIE loads them, the page only keeps them for the next visit ---
const cacheKey = 'gcie-hashes';
let listsPromise = null;
function loadLists() {
    return listsPromise ??= (async () => {
        let cached = null;
        try { cached = localStorage.getItem(cacheKey); } catch { /* not allowed: they are downloaded every time */ }
        const lists = await call('loadLists', { cached });
        if (lists.Cache) {
            try { localStorage.setItem(cacheKey, lists.Cache); } catch { /* only a cache */ }
        }
        if (!lists.Complete) listsPromise = null; // try again with the next ROM
        return lists;
    })();
}

// --- Page ---
const orders = { BigEndian: 'big-endian', ByteSwapped: 'byte-swapped', WordSwapped: 'word-swapped', Unknown: 'unknown byte order' };
function setStatus(text, isError) {
    $('status').textContent = text;
    $('status').classList.toggle('error', !!isError);
}
// --- Tabs. Every step (tab or folder) is an entry in the history of the browser, so its back button works. ---
let current = 0;
let tab = 'roms';
let isRom = false; // a single ROM, which has no files to explore
function showTab(name) {
    tab = name;
    for (const id of ['roms', 'explorer']) {
        const active = id === name;
        $(`tab-${id}`).setAttribute('aria-selected', active);
        $(`tab-${id}`).tabIndex = active ? 0 : -1;
        $(id).hidden = !active;
    }
    document.body.classList.toggle('wide', name === 'explorer');
}
const state = () => ({ image: current, tab, folder: explorer.currentId() });
function clickTab(name) {
    if (name === tab) return;
    showTab(name);
    history.pushState(state(), '');
}
$('tab-roms').onclick = () => clickTab('roms');
$('tab-explorer').onclick = () => clickTab('explorer');
$('tabs').addEventListener('keydown', e => {
    if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
    const other = tab === 'roms' ? 'explorer' : 'roms';
    clickTab(other);
    $(`tab-${other}`).focus();
    e.preventDefault();
});
addEventListener('popstate', e => {
    // Entries of an image that was opened before are skipped, it isn't loaded anymore
    if (e.state?.image !== current || isRom) return;
    showTab(e.state.tab);
    explorer.goTo(e.state.folder);
});
history.replaceState(null, '');

async function openFile(file) {
    const run = ++current;
    $('result').hidden = true;
    $('roms').replaceChildren();
    setStatus(`Reading ${file.name} …`);
    let image;
    const start = performance.now();
    try {
        image = await call('open', { file });
    } catch (error) {
        if (run === current) {
            setStatus(error.message, true);
            document.body.classList.remove('opened');
        }
        return;
    }
    if (run !== current) return;
    console.info(`Read in ${(performance.now() - start).toFixed(0)} ms`);
    setStatus('');
    $('kind').textContent = image.Kind;
    $('title').textContent = image.GameName || image.FileName;
    $('details').textContent = [image.GameCode, image.Region, image.Kind === 'N64 ROM' ? null : `${image.Files.toLocaleString('en')} files`, formatSize(file.size)]
        .filter(Boolean).join(' · ');
    isRom = image.Kind === 'N64 ROM';
    // Archives are not searched for ROMs, so there is only the explorer
    $('tabs').hidden = isRom || image.Kind === 'RARC archive';
    $('tab-roms').textContent = `ROMs (${image.Roms.length})`;
    $('result').hidden = false;
    document.body.classList.add('opened');
    const source = image.ImageSize ? new CompressedImage(image.ImageSize) : image.Data ?? file;
    if (!isRom) explorer.open(source, file.name, image.Entries, () => history.pushState(state(), ''), blob => call('openArchive', { blob }));
    // Without a supported ROM the first tab would only say so
    showTab(isRom || image.Roms.length > 0 ? 'roms' : 'explorer');
    history.replaceState(state(), '');
    if (image.Roms.length === 0) {
        $('roms').append(element('p', 'empty', 'No supported Ocarina of Time, Master Quest or Majora’s Mask ROM found in this image.'));
        return;
    }
    const rows = image.Roms.map(rom => addRom(rom, source, !isRom));
    for (const check of rows) {
        if (run !== current) return;
        await check();
    }
}

function addRom(rom, source, canSave) {
    const row = element('article', 'rom');
    const text = element('div', 'text');
    text.append(element('h3', '', rom.Name));
    text.append(element('p', 'meta', [rom.GameName, rom.GameCode, rom.Region, formatSize(rom.Size), orders[rom.ByteOrder]].filter(Boolean).join(' · ')));
    if (rom.Path) text.append(element('p', 'meta path', rom.Path));
    const match = element('p', 'match', 'Checking …');
    const sha = element('p', 'meta sha');
    text.append(match, sha);
    row.append(text);
    $('roms').append(row);
    // A ROM of a compressed image is only decompressed once, for checking and saving it. If it fails, the next click tries again.
    let data = null;
    const getData = () => data ??= read(source, rom.Offset, rom.Size, done => { sha.textContent = `Decompressing … ${percent(done / rom.Size)}`; })
        .result.catch(error => { data = null; throw error; }).finally(() => { sha.textContent = ''; });
    const showError = error => {
        match.textContent = error.message;
        match.classList.add('bad');
    };
    if (!rom.InFile) {
        match.textContent = incomplete;
        match.classList.add('bad');
        return async () => {};
    }
    if (canSave) {
        const button = element('button', 'with-icon');
        button.append(icon('save'), 'Save');
        button.setAttribute('aria-label', `Save ${rom.Name}`);
        button.onclick = async () => {
            try {
                save(await getData(), rom.Name);
                if (match.classList.contains('bad')) await check(); // it failed before
            } catch (error) {
                showError(error);
            }
        };
        row.append(button);
    }
    async function check() {
        match.textContent = 'Checking …';
        match.classList.remove('bad');
        // Browsers only offer SHA1 (crypto.subtle) on pages that can't be changed on their way
        if (!crypto.subtle) {
            match.textContent = 'Not checked: the browser only allows this on HTTPS pages or localhost.';
            return;
        }
        try {
            const blob = await getData();
            const start = performance.now();
            const sha1 = await call('sha1', { blob });
            console.info(`SHA1 of ${rom.Name} in ${(performance.now() - start).toFixed(0)} ms`);
            sha.textContent = `SHA1 ${sha1}`;
            const lists = await loadLists();
            const matches = await call('match', { sha1 });
            if (matches.length) {
                match.textContent = `Supported by ${matches.join('; ')}`;
                match.classList.add('good');
            } else if (rom.ByteOrder === 'ByteSwapped' || rom.ByteOrder === 'WordSwapped') {
                match.textContent = 'The lists only contain big-endian ROMs (.z64). Convert this ROM first to check it.';
            } else if (lists.Complete) {
                match.textContent = 'Not in any list of supported ROMs';
            } else {
                match.textContent = lists.Available ? 'Not found, but not all lists could be updated from GitHub'
                    : 'Not checked: the lists of supported ROMs could not be loaded from GitHub';
            }
        } catch (error) {
            showError(error);
        }
    }
    return check;
}

$('file').onchange = e => { if (e.target.files[0]) openFile(e.target.files[0]); e.target.value = ''; };
let depth = 0;
addEventListener('dragenter', e => { e.preventDefault(); depth++; $('drop').classList.add('over'); });
addEventListener('dragleave', () => { if (--depth <= 0) { depth = 0; $('drop').classList.remove('over'); } });
addEventListener('dragover', e => e.preventDefault());
addEventListener('drop', e => {
    e.preventDefault();
    depth = 0;
    $('drop').classList.remove('over');
    if (e.dataTransfer.files[0]) openFile(e.dataTransfer.files[0]);
});

// --- Progress of loading GCIE itself. Only shown if it takes a moment, so it doesn't flash up with every visit. ---
function showProgress(part) {
    $('loading-bar').value = part;
    $('loading-text').textContent = `Loading GCIE … ${Math.floor(part * 100)} %`;
}
const loadingTimer = setTimeout(() => { $('loading').hidden = false; }, 300);
ready.finally(() => {
    clearTimeout(loadingTimer);
    $('loading').hidden = true;
}).then(() => { document.documentElement.dataset.ready = 'true'; }, error => setStatus(error.message, true));
