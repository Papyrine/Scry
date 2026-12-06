# Scry.Server

Server-side execution for [Scry](https://github.com/Papyrine/Scry). It validates an incoming query AST against the allow-list, rebinds it to the real EF Core entity types, applies row-level policies, executes against a `DbContext`, and returns projected rows.

<!-- snippet: minimalServerRegistration -->
<a id='snippet-minimalServerRegistration'></a>
```cs
var services = builder.Services;
services.AddDbContext<SampleContext>(_ => _.UseSqlServer(connectionString));
services.AddScry<SampleContext>(_ =>
{
    // Holiday is a [QueryablePoco]: it has no table, so the server is given its rows.
    _.AddPocoSource(Holiday.Seed());

    // Department.Handbook and Employee.Photo are [Attachment]s, and each needs a policy
    // saying who may fetch it.
    _.AddAttachmentPolicy<Department, HandbookPolicy>();
    _.AddAttachmentPolicy<Employee, PhotoPolicy>();
});
```
<sup><a href='/samples/Sample.WebServer/MinimalRegistration.cs#L10-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-minimalServerRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`AddPocoSource` supplies the rows for a `[QueryablePoco]` type — see [POCO sources](https://github.com/Papyrine/Scry/blob/main/docs/server.md#poco-sources).

<!-- snippet: minimalMapScry -->
<a id='snippet-minimalMapScry'></a>
```cs
// Behind the app's own authentication: Scry adds none.
app.MapScry("/api/query").RequireAuthorization();
```
<sup><a href='/samples/Sample.WebServer/MinimalRegistration.cs#L30-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-minimalMapScry' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Docs: [Server](https://github.com/Papyrine/Scry/blob/main/docs/server.md) · [Row policies](https://github.com/Papyrine/Scry/blob/main/docs/policies.md) · [Security model](https://github.com/Papyrine/Scry/blob/main/docs/security.md)
