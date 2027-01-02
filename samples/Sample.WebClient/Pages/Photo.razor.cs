using Microsoft.AspNetCore.Components.Forms;

namespace Sample.WebClient.Pages;

/// <summary>
/// A command carrying a file, from a page's file box. The photo drawn afterwards is read back through its
/// attachment, so what is shown is what the server stored.
/// </summary>
public partial class Photo
{
    IReadOnlyList<PhotoRow> employees = [];
    int id;
    IBrowserFile? file;
    string? status;
    string? face;

    [Inject]
    ScryQuery Query { get; set; } = null!;

    // Set once the employees are in: what a test waits on before it sends.
    string? Ready
    {
        get
        {
            if (employees.Count > 0)
            {
                return "true";
            }

            return null;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        // Only those the command's policy takes a photo for.
        employees = await Query
            .Employee
            .Where(_ => _.CanSetEmployeePhoto)
            .OrderBy(_ => _.Id)
            .Select(_ => new PhotoRow(_.Id, _.Name))
            .ToListAsync();
        id = employees[0].Id;
    }

    async Task Submit()
    {
        status = await Send(file!);
        face = await Face();
    }

    // begin-snippet: commandFileSend
    async Task<string?> Send(IBrowserFile chosen)
    {
        var outcome = await Query.Commands
            .SetEmployeePhoto(
                new()
                {
                    Id = id,

                    // Opened once the command is sent, so a file that would be refused is never read.
                    Photo = new(
                        chosen.Name,
                        chosen.ContentType,
                        chosen.Size,
                        _ => new(chosen.OpenReadStream(chosen.Size, _)))
                });
        return outcome.Status switch
        {
            ScryCommandStatus.Completed => "The photo was saved.",
            ScryCommandStatus.Pending => "The photo is taking a while. It is in pending work.",
            _ => outcome.Error
        };
    }
    // end-snippet

    async Task<string?> Face()
    {
        var row = await Query
            .Employee
            .Where(_ => _.Id == id)
            .Select(_ => new StoredPhoto(_.Id, _.Photo))
            .SingleAsync();
        await using var bytes = await row!.Photo.OpenAsync();
        if (bytes is null)
        {
            return null;
        }

        using var content = new MemoryStream();
        await bytes.CopyToAsync(content);
        return $"data:image/svg+xml;base64,{Convert.ToBase64String(content.ToArray())}";
    }

    sealed record PhotoRow(int Id, string Name);

    sealed record StoredPhoto(int Id, ScryAttachment Photo);
}
