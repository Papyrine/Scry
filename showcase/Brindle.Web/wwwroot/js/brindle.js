// The little the staff app asks of the browser that WebAssembly cannot ask for itself. A plain
// object on the window, loaded before the app, so that the app's first render can already call it.
window.brindle = {
    // Saves bytes the app holds as a file of that name. The bytes came from the API with the
    // caller's sign-in; nothing here fetches anything.
    save: async (name, type, stream) => {
        const blob = new Blob([await stream.arrayBuffer()], {type});
        const address = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = address;
        link.download = name;
        document.body.appendChild(link);
        link.click();
        link.remove();
        URL.revokeObjectURL(address);
    },

    // What it took to open the app: the page and every file it fetched, as sent and as unpacked. An
    // answer from the API is not the app. By address, since a download tried again is one file.
    payload: async () => {
        if (document.readyState !== 'complete') {
            await new Promise(resolve => window.addEventListener('load', resolve, {once: true}));
        }

        const files = new Map();
        for (const type of ['navigation', 'resource']) {
            for (const entry of performance.getEntriesByType(type)) {
                if (entry.decodedBodySize > 0 && !new URL(entry.name).pathname.startsWith('/api/')) {
                    files.set(entry.name, entry);
                }
            }
        }

        let zipped = 0;
        let unzipped = 0;
        for (const file of files.values()) {
            zipped += file.encodedBodySize;
            unzipped += file.decodedBodySize;
        }

        return {zipped, unzipped};
    },

    // The memory the runtime has taken from the browser. It grows to fit whatever the app needed at
    // its busiest and is never handed back. Nought where the runtime does not say.
    memory: () => globalThis.getDotnetRuntime?.(0)?.localHeapViewU8().buffer.byteLength ?? 0
};
