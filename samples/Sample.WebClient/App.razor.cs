namespace Sample.WebClient;

public partial class App
{
    // Whether the visitor has signed in to the demo, which is when the server keeps them a command
    // mailbox for the panel to follow. For nobody it would refuse, so the panel is not asked to.
    bool SignedIn { get; set; }

    [Inject]
    DemoSignIn SignIn { get; set; } = null!;

    protected override async Task OnInitializedAsync() =>
        SignedIn = await SignIn.Name is not null;
}
