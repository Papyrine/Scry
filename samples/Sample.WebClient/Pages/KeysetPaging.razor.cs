
namespace Sample.WebClient.Pages;

public partial class KeysetPaging
{
    record EmployeeRow(string Name, Status Status, string Department);

    const int pageSize = 2;

    ScryPage<EmployeeRow>? page;
    string? error;

    protected override Task OnInitializedAsync() => Load(from: null);

    async Task Load(string? from)
    {
        try
        {
            // begin-snippet: clientCursorPaging
            // Keyset paging: pass a page's opaque Cursor to resume exactly past its last row, or its
            // Previous to go back from its first. The query must be ordered; the server seeks (WHERE
            // Name > … ORDER BY Name, Id) instead of counting an offset, so it stays fast and stable as
            // rows are added or removed.
            page = await Query.Employee
                .OrderBy(_ => _.Name)
                .Select(_ => new EmployeeRow(_.Name, _.Status, _.Department!.Name))
                .ToPageAsync(pageSize, from);
            // end-snippet
        }
        catch (Exception exception)
        {
            error = exception.Message;
        }
    }

    Task Next() =>
        Load(page!.Cursor);

    Task Previous() =>
        Load(page!.Previous);

    Task StartOver() =>
        Load(from: null);
}
