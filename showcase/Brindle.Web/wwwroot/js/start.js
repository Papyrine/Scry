// Starts the app through BlazorBoot, which tries a download again where it fails and says on the
// loading screen why an app could not start. A file of its own and not a line in the page: the
// gateway's content policy refuses a script written into one.
BlazorBoot.start({
    name: 'Brindle Claims',

    // Where a failure's link opens an issue. It names the browser and the error, and not the address.
    gitHubRepo: 'WebScry/Scry'
});
