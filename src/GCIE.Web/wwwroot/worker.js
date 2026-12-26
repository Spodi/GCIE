// Runs .NET in the background. FileReaderSync, which lets GCIE.Core read the file synchronously, only exists in workers.
import { dotnet } from './_framework/dotnet.js';

const reader = new FileReaderSync();
let file = null;

const { setModuleImports, getAssemblyExports, getConfig, runMain } = await dotnet.create();
setModuleImports('worker.js', {
    readFile: (offset, target) => {
        const data = new Uint8Array(reader.readAsArrayBuffer(file.slice(offset, offset + target.byteLength)));
        target.set(data);
        return data.byteLength;
    },
    fetchText: async uri => {
        const response = await fetch(uri, { signal: AbortSignal.timeout(15000) });
        if (!response.ok) throw new Error(`${response.status} ${response.statusText}`.trim());
        return response.text();
    }
});
const config = getConfig();
const app = (await getAssemblyExports(config.mainAssemblyName)).GCIE.Web.Program;
await runMain(config.mainAssemblyName, []);

const commands = {
    open(args) {
        file = args.file;
        return JSON.parse(app.Open(file.name, file.size));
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
