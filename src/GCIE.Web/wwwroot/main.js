const $ = id => document.getElementById(id);

// --- Calls into the worker ---
const pending = new Map();
let nextId = 1;
let markReady, markFailed;
const ready = new Promise((resolve, reject) => { markReady = resolve; markFailed = reject; });
ready.catch(() => {});
const worker = new Worker('./worker.js', { type: 'module' });
worker.onmessage = e => {
    if (e.data.ready) { markReady(); return; }
    const call = pending.get(e.data.id);
    pending.delete(e.data.id);
    if (e.data.error !== undefined) call.reject(new Error(e.data.error)); else call.resolve(e.data.result);
};
worker.onerror = e => markFailed(new Error('Could not start GCIE' + (e.message ? ': ' + e.message : '.')));
async function call(command, args) {
    await ready;
    return new Promise((resolve, reject) => {
        const id = nextId++;
        pending.set(id, { resolve, reject });
        worker.postMessage({ id, command, args });
    });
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
const formatSize = bytes => bytes >= 1048576 ? `${(bytes / 1048576).toFixed(1)} MiB` : `${(bytes / 1024).toFixed(1)} KiB`;
function element(tag, className, text) {
    const e = document.createElement(tag);
    if (className) e.className = className;
    if (text !== undefined) e.textContent = text; // never as HTML: the names come from the image
    return e;
}
function setStatus(text, isError) {
    $('status').textContent = text;
    $('status').classList.toggle('error', !!isError);
}
function save(blob, name) {
    const url = URL.createObjectURL(blob);
    const a = element('a');
    a.href = url;
    a.download = name;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
}

let current = 0;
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
        if (run === current) setStatus(error.message, true);
        return;
    }
    if (run !== current) return;
    console.info(`Read in ${(performance.now() - start).toFixed(0)} ms`);
    setStatus('');
    $('kind').textContent = image.Kind;
    $('title').textContent = image.GameName || image.FileName;
    $('details').textContent = [image.GameCode, image.Region, image.Kind === 'N64 ROM' ? null : `${image.Files} files`, formatSize(file.size)]
        .filter(Boolean).join(' · ');
    $('result').hidden = false;
    if (image.Roms.length === 0) {
        $('roms').append(element('p', 'empty', 'No supported Ocarina of Time, Master Quest or Majora’s Mask ROM found in this image.'));
        return;
    }
    const rows = image.Roms.map(rom => addRom(rom, file, image.Kind !== 'N64 ROM'));
    for (const check of rows) {
        if (run !== current) return;
        await check();
    }
}

function addRom(rom, file, canSave) {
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
    const blob = file.slice(rom.Offset, rom.Offset + rom.Size);
    if (!rom.InFile) {
        match.textContent = 'The image is truncated, this ROM is incomplete.';
        match.classList.add('bad');
        return async () => {};
    }
    if (canSave) {
        const button = element('button', '', 'Save');
        button.setAttribute('aria-label', `Save ${rom.Name}`);
        button.onclick = () => save(blob, rom.Name);
        row.append(button);
    }
    return async () => {
        try {
            const start = performance.now();
            const sha1 = await call('sha1', { blob });
            console.info(`SHA1 of ${rom.Name} in ${(performance.now() - start).toFixed(0)} ms`);
            sha.textContent = `SHA1 ${sha1}`;
            const lists = await loadLists();
            const matches = await call('match', { sha1 });
            if (matches.length) {
                match.textContent = `Supported by ${matches.join('; ')}`;
                match.classList.add('good');
            } else if (lists.Complete) {
                match.textContent = 'Not in any list of supported ROMs';
            } else {
                match.textContent = lists.Available ? 'Not found, but not all lists could be updated from GitHub'
                    : 'Not checked: the lists of supported ROMs could not be loaded from GitHub';
            }
        } catch (error) {
            match.textContent = error.message;
            match.classList.add('bad');
        }
    };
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
ready.then(() => { document.documentElement.dataset.ready = 'true'; }, error => setStatus(error.message, true));
