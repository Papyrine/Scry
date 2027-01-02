namespace Sample.CommandHandlers;

/// <summary>
/// Deletes an employee — inactive, since the policy has already said so of this row — unless they
/// manage anyone. That refusal is the sample's one failure a client is shown in the handler's words.
/// </summary>
public sealed class DeleteEmployeeHandler(SampleContext data) :
    ICommandHandler<DeleteEmployee>
{
    public async Task Handle(DeleteEmployee command, ScryCommandContext context, Cancel cancel)
    {
        if (await data.Employees.AnyAsync(_ => _.ManagerId == command.Id, cancel))
        {
            throw new ScryCommandException("This employee manages others. Reassign their reports first.");
        }

        var employee = await data.Employees.SingleAsync(_ => _.Id == command.Id, cancel);
        data.Employees.Remove(employee);
    }
}

// begin-snippet: slowCommandHandler
/// <summary>
/// Renames an employee. Saved by the pipeline once this returns, through the host's context — and so
/// through its change interceptor, which is what re-asks the live queries that read the name.
/// </summary>
public sealed class RenameEmployeeHandler(SampleContext data, IOptions<SampleCommandOptions> options) :
    ICommandHandler<RenameEmployee>
{
    public async Task Handle(RenameEmployee command, ScryCommandContext context, Cancel cancel)
    {
        // Stands in for a handler that is slow for once. It runs in the request, which stays open until
        // it returns, so a client that has waited long enough lists the command in its pending-work
        // panel and reads the outcome when the answer comes. Work that is always this long belongs on a
        // bus, where it survives the server restarting.
        if (command.Name.Contains("slow", StringComparison.OrdinalIgnoreCase))
        {
            await Task.Delay(options.Value.SlowDelay, cancel);
        }

        var employee = await data.Employees.SingleAsync(_ => _.Id == command.Id, cancel);
        employee.Name = command.Name;
    }
}
// end-snippet

public sealed class SetEmployeeActiveHandler(SampleContext data) :
    ICommandHandler<SetEmployeeActive>
{
    public async Task Handle(SetEmployeeActive command, ScryCommandContext context, Cancel cancel)
    {
        var employee = await data.Employees.SingleAsync(_ => _.Id == command.Id, cancel);
        employee.Active = command.Active;
    }
}

/// <summary>
/// Moves an employee to another status. A host with nowhere else to send it handles it here, in the
/// request. Sample.WebServer hands it to a worker instead, as a host would hand it to payroll.
/// </summary>
public sealed class SetEmployeeStatusHandler(SampleContext data) :
    ICommandHandler<SetEmployeeStatus>
{
    public async Task Handle(SetEmployeeStatus command, ScryCommandContext context, Cancel cancel)
    {
        var employee = await data.Employees.SingleAsync(_ => _.Id == command.Id, cancel);
        employee.Status = command.Status;
    }
}

// begin-snippet: commandFileHandler
/// <summary>
/// Stores an employee's photo. The file is read from the request as this reads it, so it comes this far
/// only once the command has been accepted.
/// </summary>
public sealed class SetEmployeePhotoHandler(SampleContext data) :
    ICommandHandler<SetEmployeePhoto>
{
    public async Task Handle(SetEmployeePhoto command, ScryCommandContext context, Cancel cancel)
    {
        // Held whole because the column takes an array. A handler that writes to a disk or to blob
        // storage copies to there instead, and then a file is never in memory.
        using var content = new MemoryStream();
        await using (var photo = await command.Photo.OpenAsync(cancel))
        {
            await photo.CopyToAsync(content, cancel);
        }

        // The content type was the sender's word for it. This is what the file is.
        if (!IsDrawing(content))
        {
            var errors = new ScryCommandErrors<SetEmployeePhoto>();
            errors.Add(_ => _.Photo, "This is not an SVG image.");
            errors.ThrowIfAny();
        }

        var employee = await data.Employees.SingleAsync(_ => _.Id == command.Id, cancel);
        employee.Photo = content.ToArray();
    }

    static bool IsDrawing(MemoryStream content)
    {
        content.Position = 0;
        try
        {
            using var reader = XmlReader.Create(content);
            return reader.MoveToContent() == XmlNodeType.Element &&
                   reader is {LocalName: "svg", NamespaceURI: "http://www.w3.org/2000/svg"};
        }
        catch (XmlException)
        {
            return false;
        }
    }
}
// end-snippet

/// <summary>Hires an employee, saving to learn the new row's id, which is what it answers with.</summary>
public sealed class CreateEmployeeHandler(SampleContext data) :
    ICommandHandler<CreateEmployee, EmployeeCreated>
{
    public async Task<EmployeeCreated> Handle(CreateEmployee command, ScryCommandContext context, Cancel cancel)
    {
        if (!await data.Departments.AnyAsync(_ => _.Id == command.DepartmentId, cancel))
        {
            throw new ScryCommandException("There is no such department.");
        }

        var employee = new Employee
        {
            Name = command.Name,
            DepartmentId = command.DepartmentId,
            Status = command.Status,
            Active = true,
            Created = DateOnly.FromDateTime(DateTime.UtcNow)
        };
        data.Employees.Add(employee);
        await data.SaveChangesAsync(cancel);
        return new()
        {
            Id = employee.Id
        };
    }
}

// begin-snippet: liveSavedWrite
/// <summary>
/// Reprices one order. Saved through the context, so the interceptor reports it: the live queries
/// reading Order are asked again as soon as this commits, and nothing here has to say so.
/// </summary>
public sealed class RepriceOrderHandler(SampleContext data) :
    ICommandHandler<RepriceOrder>
{
    public async Task Handle(RepriceOrder command, ScryCommandContext context, Cancel cancel)
    {
        var orders = data.Orders;
        var order = await orders.SingleAsync(_ => _.Id == command.Id, cancel);
        order.Amount += 1;
        order.Revision = await orders.MaxAsync(_ => _.Revision, cancel) + 1;
    }
}
// end-snippet
