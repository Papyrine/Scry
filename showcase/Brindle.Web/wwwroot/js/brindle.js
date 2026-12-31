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
    }
};
