using Brindle.Model;
using Brindle.Server;
using Scry;

// begin-snippet: brindleAuditHost
var builder = WebApplication.CreateBuilder(args);

// The sign-in every node shares, so that the cookie the staff app was given is read here too.
// No model and no Scry: this host answers no query. It reads the record the nodes keep.
builder.AddBrindleSignIn();
builder.AddBrindleRecordReader();
builder.AddBrindleHealth();
builder.AddBrindleTelemetry("brindle-audit");

var app = builder.Build();
app.UseNodeName();
app.UseHandOver(BrindleRecord.ExplorerRoute);
app.UseAuthentication();
app.UseAuthorization();
app.MapBrindleHealth();

// Who was sent a row, what a caller received, whether anyone was ever shown a member. Shut to
// everybody but the privacy officer, whose job the questions are, and each question asked here
// is itself written to the record before it is answered.
app.MapScryDisclosureExplorer(
    _ =>
    {
        _.Route = BrindleRecord.ExplorerRoute;
        _.EnableGuard = PrivacyOfficer;
        _.EnableExport = PrivacyOfficer;

        // Erasing what the record holds about a person, where the law says they may ask for it.
        // It cannot be taken back, and the record says who did it.
        _.EnableErase = PrivacyOfficer;
    });

await app.RunAsync();

static bool PrivacyOfficer(HttpContext context) =>
    context.RequestServices.GetRequiredService<CurrentCaller>().Value.Is(StaffRole.PrivacyOfficer);
// end-snippet
