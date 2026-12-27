// Calculates the CRC-32 of parts of blobs for zip.js, in the background. Ending the worker cancels it.
const windowSize = 4 * 1024 * 1024;

// Table for 8 bytes at once ("slicing by 8"), several times faster than byte by byte
const table = new Uint32Array(8 * 256);
for (let i = 0; i < 256; i++) {
    let c = i;
    for (let bit = 0; bit < 8; bit++) c = c & 1 ? (c >>> 1) ^ 0xEDB88320 : c >>> 1;
    table[i] = c;
}
for (let i = 256; i < table.length; i++) table[i] = (table[i - 256] >>> 8) ^ table[table[i - 256] & 0xFF];

function update(crc, data, start, end) {
    let i = start;
    for (; i + 8 <= end; i += 8) {
        crc ^= data[i] | data[i + 1] << 8 | data[i + 2] << 16 | data[i + 3] << 24;
        crc = table[1792 + (crc & 0xFF)] ^ table[1536 + (crc >>> 8 & 0xFF)] ^ table[1280 + (crc >>> 16 & 0xFF)] ^ table[1024 + (crc >>> 24)]
            ^ table[768 + data[i + 4]] ^ table[512 + data[i + 5]] ^ table[256 + data[i + 6]] ^ table[data[i + 7]];
    }
    for (; i < end; i++) crc = table[(crc ^ data[i]) & 0xFF] ^ (crc >>> 8);
    return crc;
}

self.onmessage = async e => {
    const { sources, parts } = e.data; // parts: [number of the source, offset, size]
    try {
        const crcs = new Uint32Array(parts.length);
        // In the order of the image, as hard disks are slow at jumping back and forth. Small files share one read.
        const order = parts.map((_, i) => i).sort((a, b) => parts[a][0] - parts[b][0] || parts[a][1] - parts[b][1]);
        let data = new Uint8Array(0);
        let dataStart = 0;
        let dataSource = -1;
        let done = 0;
        let reported = 0;
        for (const i of order) {
            const [source, offset, size] = parts[i];
            let crc = -1;
            for (let position = offset; position < offset + size;) {
                if (source !== dataSource || position < dataStart || position >= dataStart + data.length) {
                    data = new Uint8Array(await sources[source].slice(position, position + windowSize).arrayBuffer());
                    dataStart = position;
                    dataSource = source;
                    if (data.length === 0) throw new Error('Unexpected end of the image.');
                }
                const end = Math.min(offset + size, dataStart + data.length);
                crc = update(crc, data, position - dataStart, end - dataStart);
                done += end - position;
                position = end;
                if (done - reported >= windowSize) {
                    reported = done;
                    self.postMessage({ done });
                }
            }
            crcs[i] = crc ^ -1;
        }
        self.postMessage({ crcs });
    } catch (error) {
        self.postMessage({ error: `The image could not be read: ${error.message}` });
    }
};
