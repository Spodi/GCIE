// Helpers used by all parts of the page
export const $ = id => document.getElementById(id);

// The image is cut off, or offset or size in its file table are wrong
export const incomplete = 'Part of this file is missing from the image.';

export function element(tag, className, text) {
    const e = document.createElement(tag);
    if (className) e.className = className;
    if (text !== undefined) e.textContent = text; // never as HTML: the names come from the image
    return e;
}

/** An icon from index.html, in front of or instead of a text. */
export function icon(kind) {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('class', `icon ${kind}`);
    svg.setAttribute('aria-hidden', 'true');
    const use = document.createElementNS('http://www.w3.org/2000/svg', 'use');
    use.setAttribute('href', `#icon-${kind}`); // see index.html
    svg.append(use);
    return svg;
}

export function formatSize(bytes) {
    if (bytes < 1024) return `${bytes} B`;
    return bytes < 1048576 ? `${(bytes / 1024).toFixed(1)} KiB` : `${(bytes / 1048576).toFixed(1)} MiB`;
}

/**
 * Gets a part of a source: a blob (the image, or a decompressed archive), where it is only a reference and nothing is read, or
 * a compressed image (see main.js). onProgress gets the number of bytes that are done, but only if it takes a moment.
 * Returns { result: promise of a blob, cancel }. After cancel, the promise never ends.
 */
export function read(source, offset, size, onProgress = () => {}) {
    if (source instanceof Blob) return { result: Promise.resolve(source.slice(offset, offset + size)), cancel: () => {} };
    const start = performance.now();
    return source.read(offset, size, done => { if (performance.now() - start > 300) onProgress(done); });
}

export const percent = part => `${Math.floor(part * 100)} %`;

export function save(blob, name) {
    const url = URL.createObjectURL(blob);
    const a = element('a');
    a.href = url;
    a.download = name;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
}
