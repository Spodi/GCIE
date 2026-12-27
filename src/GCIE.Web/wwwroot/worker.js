// Runs .NET in the background. FileReaderSync, which lets GCIE.Core read the file synchronously, only exists in workers.
import { dotnet } from './_framework/dotnet.js';

const reader = new FileReaderSync();
let file = null;        // the file (or the part of it) that .NET reads
let archiveData = null; // see setArchiveData in Program.cs

// Size of all .wasm files in _framework, for the progress bar. The server can't tell it: if it compresses the files, it only
// knows the compressed size. The test of the web app checks that the number is still about right.
const totalSize = 5250000;
let loaded = 0;

/** Downloads a part of .NET and reports the progress. The name of every file contains its hash, so it is never outdated. */
async function download(uri) {
    const response = await fetch(uri);
    if (!response.ok || !response.body) return response;
    const counter = new TransformStream({
        transform(chunk, controller) {
            loaded += chunk.byteLength;
            self.postMessage({ progress: Math.min(loaded / totalSize, 1) });
            controller.enqueue(chunk);
        }
    });
    return new Response(response.body.pipeThrough(counter), { status: response.status, headers: response.headers });
}

const { setModuleImports, getAssemblyExports, getConfig, runMain } = await dotnet
    // Scripts have to be loaded by .NET itself (undefined)
    .withResourceLoader((type, name, uri) => uri.endsWith('.wasm') ? download(uri) : undefined)
    .create();
setModuleImports('worker.js', {
    readFile: (offset, target) => {
        const data = new Uint8Array(reader.readAsArrayBuffer(file.slice(offset, offset + target.byteLength)));
        target.set(data);
        return data.byteLength;
    },
    setArchiveData: view => { archiveData = view.slice(); }, // a copy, the memory belongs to .NET
    fetchText: async uri => {
        const response = await fetch(uri, { signal: AbortSignal.timeout(15000) });
        if (!response.ok) throw new Error(`${response.status} ${response.statusText}`.trim());
        return response.text();
    }
});
const config = getConfig();
const app = (await getAssemblyExports(config.mainAssemblyName)).GCIE.Web.Program;
await runMain(config.mainAssemblyName, []);

/** Lets .NET read a file. If it was a compressed archive, its data is returned as a blob, so the page can cut the files out of it. */
function read(blob, method) {
    file = blob;
    archiveData = null;
    const result = JSON.parse(method());
    const data = archiveData && new Blob([archiveData]);
    archiveData = null;
    return { result, data };
}

const commands = {
    open({ file }) {
        const { result, data } = read(file, () => app.Open(file.name, file.size));
        return { ...result, Data: data };
    },
    openArchive({ blob }) {
        const { result, data } = read(blob, () => app.OpenArchive(blob.size));
        return { entries: result, data };
    },
    async loadLists(args) {
        return JSON.parse(await app.LoadLists(args.cached));
    },
    match(args) {
        return JSON.parse(app.Match(args.sha1));
    },
    // The SHA1 of the browser is native code, much faster than .NET in WebAssembly
    async sha1(args) {
        const data = await args.blob.arrayBuffer();
        const hash = new Uint8Array(await crypto.subtle.digest('SHA-1', data));
        return Array.from(hash, b => b.toString(16).padStart(2, '0')).join('').toUpperCase();
    }
};

self.onmessage = async e => {
    const { id, command, args } = e.data;
    try {
        self.postMessage({ id, result: await commands[command](args) });
    } catch (error) {
        self.postMessage({ id, error: error.message.split('\n')[0] });
    }
};
self.postMessage({ ready: true });
