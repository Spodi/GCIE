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

export function save(blob, name) {
    const url = URL.createObjectURL(blob);
    const a = element('a');
    a.href = url;
    a.download = name;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
}
