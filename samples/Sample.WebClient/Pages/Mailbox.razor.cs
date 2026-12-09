namespace Sample.WebClient.Pages;

/// <summary>
/// A command that goes pending, and the mailbox that keeps its outcome for the caller. The page sends
/// and never re-reads: what payroll writes arrives as the live query's next answer, and the pending-work
/// panel, which follows the mailbox once the visitor has signed in, lists the change in every tab
/// signed in under the same name.
/// </summary>
public partial class Mailbox :
    IAsyncDisposable
{
    IReadOnlyList<StatusRow> rows = [];
    bool answered;
    bool named;
    string? name;
    string typed = "";
    string? status;
    string? error;
    ScrySubscription? employees;

    [Inject]
    ScryQuery Query { get; set; } = null!;

    [Inject]
    DemoSignIn Demo { get; set; } = null!;

    // Set once the table and the visitor's name are both in: what a test waits on before it clicks.
    string? Ready
    {
        get
        {
            if (answered && named)
            {
                return "true";
            }

            return null;
        }
    }

    static string StatusText(Status value) =>
        value switch
        {
            Status.FullTime => "Full-time",
            Status.PartTime => "Part-time",
            _ => "Contractor"
        };

    // Each change moves a row one status on, back round to full-time after contractor.
    static Status Next(Status value) =>
        value switch
        {
            Status.FullTime => Status.PartTime,
            Status.PartTime => Status.Contractor,
            _ => Status.FullTime
        };

    static string ChangeText(StatusRow row) =>
        $"Make {StatusText(Next(row.Status)).ToLowerInvariant()}";

    protected override async Task OnInitializedAsync()
    {
        employees = Query
            .Employee
            .OrderBy(_ => _.Id)
            .Select(_ => new StatusRow(_.Id, _.Name, _.Status))
            .Live()
            .Subscribe(
                answer =>
                {
                    rows = answer;
                    answered = true;
                    InvokeAsync(StateHasChanged);
                },
                exception =>
                {
                    error = exception.Message;
                    InvokeAsync(StateHasChanged);
                });

        name = await Demo.Name;
        named = true;
    }

    async Task SignIn() =>
        error = await Demo.Become(typed);

    async Task SignOut() =>
        error = await Demo.Become(null);

    async Task Change(StatusRow row)
    {
        var next = Next(row.Status);
        status = null;
        try
        {
            var outcome = await Query.Commands
                .SetEmployeeStatus(
                    new()
                    {
                        Id = row.Id,
                        Status = next
                    });
            status = outcome.Status switch
            {
                ScryCommandStatus.Completed => $"Payroll made {row.Name} {StatusText(next).ToLowerInvariant()}.",

                // Handed to payroll, which has not said how it ended yet. The pending-work panel follows
                // it to its end, in this tab and, signed in, in every tab of the same name.
                ScryCommandStatus.Pending => $"Payroll has {row.Name}'s change. It is in pending work.",
                _ => outcome.Error
            };
        }
        catch (Exception exception)
        {
            status = exception.Message;
        }
    }

    public ValueTask DisposeAsync()
    {
        if (employees is not null)
        {
            return employees.DisposeAsync();
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>One row of the mailbox page: an employee and their status.</summary>
public sealed record StatusRow(int Id, string Name, Status Status);
