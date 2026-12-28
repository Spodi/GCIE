// Creates ZIP files without compression. The data stays where it is: the ZIP consists of references to parts of the image, and
// the browser only reads them when it writes the ZIP to the disk. So even a whole image doesn't have to fit into the memory.
const maxSize = 0xFFFFFFFF;  // more needs the ZIP64 format
const maxCount = 0xFFFF;

/** Makes a name from the image safe as part of a path. It must not lead out of the folder the ZIP is extracted to. */
export function safeName(name) {
    // Not allowed on Windows, which also ignores dots and spaces at the end ("." and ".." become "_")
    return name.replace(/[\x00-\x1f<>:"/\\|?*]/g, '_').replace(/[. ]+$/, '_') || '_';
}

/**
 * Creates a ZIP of parts of blobs (the image, decompressed archives).
 * entries: { path, source: blob, offset, size }. An empty folder has a path that ends with "/", no source and the size 0.
 * Paths have to be unique.
 * Returns { result: promise of the ZIP as a blob, cancel }. After cancel, the promise never ends.
 */
export function createZip(entries, onProgress) {
    const total = entries.reduce((sum, e) => sum + e.size, 0);
    const worker = new Worker('./zip-worker.js', { type: 'module' });
    const result = new Promise((resolve, reject) => {
        const encoder = new TextEncoder();
        const names = entries.map(e => encoder.encode(e.path));
        const overhead = names.reduce((sum, n) => sum + 30 + 46 + 2 * n.length, 22);
        if (entries.length > maxCount || total + overhead > maxSize) throw new Error('Too much for one ZIP file. The limit is 4 GB or 65535 files.');
        worker.onmessage = e => {
            if (e.data.error) reject(new Error(e.data.error));
            else if (e.data.crcs) resolve(build(entries, names, e.data.crcs));
            else onProgress(e.data.done / total);
        };
        worker.onerror = e => reject(new Error('Could not create the ZIP.' + (e.message ? ` ${e.message}` : '')));
        const sources = [...new Set(entries.map(e => e.source))];
        const numbers = new Map(sources.map((source, i) => [source, i]));
        worker.postMessage({ sources, parts: entries.map(e => [numbers.get(e.source), e.offset, e.size]) });
    }).finally(() => worker.terminate());
    return { result, cancel: () => worker.terminate() };
}

function build(entries, names, crcs) {
    const now = new Date(); // images contain no dates of their files
    const time = now.getHours() << 11 | now.getMinutes() << 5 | now.getSeconds() >> 1;
    const date = (now.getFullYear() - 1980) << 9 | (now.getMonth() + 1) << 5 | now.getDate();
    // The fields that the header of a file and its entry in the directory at the end of the ZIP have in common
    const common = (view, start, i) => {
        view.setUint16(start, 10, true);            // version needed to extract: 1.0
        view.setUint16(start + 2, 0x0800, true);    // names are UTF-8
        view.setUint16(start + 4, 0, true);         // no compression
        view.setUint16(start + 6, time, true);
        view.setUint16(start + 8, date, true);
        view.setUint32(start + 10, crcs[i], true);
        view.setUint32(start + 14, entries[i].size, true);
        view.setUint32(start + 18, entries[i].size, true);
        view.setUint16(start + 22, names[i].length, true);
    };
    const parts = [];
    const directory = [];
    let position = 0;
    let directorySize = 0;
    entries.forEach(({ path, source, offset, size }, i) => {
        const header = new DataView(new ArrayBuffer(30));
        header.setUint32(0, 0x04034B50, true);
        common(header, 4, i);
        const entry = new DataView(new ArrayBuffer(46));
        entry.setUint32(0, 0x02014B50, true);
        entry.setUint16(4, 10, true);
        common(entry, 6, i);
        if (path.endsWith('/')) entry.setUint32(38, 0x10, true); // attribute of folders
        entry.setUint32(42, position, true);
        parts.push(header, names[i]);
        if (size > 0) parts.push(source.slice(offset, offset + size));
        directory.push(entry, names[i]);
        position += 30 + names[i].length + size;
        directorySize += 46 + names[i].length;
    });
    const end = new DataView(new ArrayBuffer(22));
    end.setUint32(0, 0x06054B50, true);
    end.setUint16(8, entries.length, true);
    end.setUint16(10, entries.length, true);
    end.setUint32(12, directorySize, true);
    end.setUint32(16, position, true);
    return new Blob([...parts, ...directory, end], { type: 'application/zip' });
}
