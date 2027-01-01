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
    memory: () => globalThis.getDotnetRuntime?.(0)?.localHeapViewU8().buffer.byteLength ?? 0,

    // Puts the focus on the first of these places that is on the page, where what had it has gone.
    // Nothing is done where something has it. A heading takes the focus only when it is told it may.
    // Where it was put is remembered, since somebody still there has not chosen to be.
    placed: null,
    recover: places => {
        if (document.activeElement !== null && document.activeElement !== document.body) {
            return;
        }

        for (const place of places) {
            const found = document.querySelector(place);
            if (found !== null) {
                if (found.tabIndex < 0 && !found.hasAttribute('tabindex')) {
                    found.setAttribute('tabindex', '-1');
                }

                found.focus();
                window.brindle.placed = found;
                return;
            }
        }
    },

    // Puts the focus on the first field that is wrong, for whoever is still in its form, has lost
    // their place, or is where the page put them when the form closed. Somebody who has gone on to
    // anything else is left to it.
    correct: () => {
        const held = document.activeElement;
        const unplaced = held === null || held === document.body || held === window.brindle.placed;
        for (const field of document.querySelectorAll('[aria-invalid="true"]')) {
            if (unplaced || field.form?.contains(held)) {
                field.focus();
                return;
            }
        }
    },

    // A panel opened over the page is given the focus, and what had it is given it back.
    opener: null,
    enter: panel => {
        const held = document.activeElement;
        if (!panel.contains(held)) {
            window.brindle.opener = held;
        }

        panel.focus({preventScroll: true});
    },
    leave: () => {
        const opener = window.brindle.opener;
        window.brindle.opener = null;
        if ((document.activeElement === null || document.activeElement === document.body) && opener?.isConnected) {
            opener.focus({preventScroll: true});
        }
    }
};

// What the stylesheet draws beside a control that is pointed at or has the focus is put away by
// Escape, and stays away until the pointer or the focus moves to something else.
(() => {
    const put = document.documentElement.classList;
    document.addEventListener('keydown', press => {
        if (press.key === 'Escape') {
            put.add('tips-away');
        }
    });
    for (const moved of ['focusin', 'pointerover']) {
        document.addEventListener(moved, () => put.remove('tips-away'));
    }
})();
