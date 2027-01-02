/// <summary>
/// What the rules a command is held to can do with a file it carries: an attribute on a property or on
/// the class, a class that validates itself, and a FluentValidation rule. Each is handed the command with
/// its files on it, and each is asked before the command is accepted, so none may open one.
/// </summary>
public class CommandFileRuleTests
{
    const string handlersAlone = "A command's files are read by its handler, once the command has been accepted";

    // Over the whole server, where a rule that opened a file would show as bytes taken off the request.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARuleCannotOpenAFile(bool fluent)
    {
        const string note = "Opens";
        ScanRuleAttribute.ByNote[note] = async (scan, cancel) =>
        {
            await scan.Scan.OpenAsync(cancel);
            return ValidationResult.Success;
        };
        await using var host = await UploadHost.Start(
            $"FileRuleOpens{fluent}",
            _ =>
            {
                if (fluent)
                {
                    _.AddFluentValidator<ScanContract, OpensTheScan>();
                }
            });
        var body = Scan(fluent ? null : note, UploadPart.Made("scan", 5_000_000));

        var answer = await host.Send(body);

        using (Assert.Multiple())
        {
            await Assert.That(answer.Status).IsEqualTo(StatusCodes.Status500InternalServerError);
            await Assert.That(host.Audited.Single().Error).Contains(handlersAlone);
            await Assert.That(host.Script.Seen).IsEmpty();
            await Unread(body);
        }
    }

    // The rules a class may carry besides, each bound directly.
    [Test]
    public async Task NorCanARuleOfAnyOtherKind()
    {
        using (Assert.Multiple())
        {
            await Opens<OnItsProperty>();
            await Opens<Itself>();
            await Opens<ItselfWaiting>();
        }
    }

    // Beside the file's own field, as an error of the server's about a file is, and with the file unread.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARuleAboutAFileNamesItsProperty(bool fluent)
    {
        const string note = "Empty";
        ScanRuleAttribute.ByNote[note] = (_, _) =>
            Task.FromResult<ValidationResult?>(new("A scan has more in it.", [nameof(ScanContract.Scan)]));
        await using var host = await UploadHost.Start(
            $"FileRuleNames{fluent}",
            _ =>
            {
                if (fluent)
                {
                    _.AddFluentValidator<ScanContract, LongerScans>();
                }
            });
        var body = Scan(fluent ? null : note, UploadPart.Made("scan", 5_000_000));

        var answer = await host.Send(body);

        using (Assert.Multiple())
        {
            await Assert.That(answer.Status).IsEqualTo(StatusCodes.Status400BadRequest);
            await Assert.That(answer.Error.Code).IsEqualTo(ScryErrorCode.InvalidPayload);
            await Assert.That(answer.Error.Errors!.Single())
                .IsEqualTo(
                    new("A scan has more in it.")
                    {
                        Member = "Scan"
                    });
            await Assert.That(host.Script.Seen).IsEmpty();
            await Unread(body);
        }
    }

    // However long a rule takes, the file waits where it is: nothing is taken off the request until the
    // rule has answered, and then all of it is, or none.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AFileWaitsForARuleThatDoes(bool passes)
    {
        var note = $"Waits {passes}";
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource<ValidationResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ScanRuleAttribute.ByNote[note] = (_, cancel) =>
        {
            asked.SetResult();
            return answered.Task.WaitAsync(cancel);
        };
        await using var host = await UploadHost.Start($"FileRuleWaits{passes}");
        const int length = 200_000;
        var body = Scan(note, UploadPart.Made("scan", length));

        var sending = host.Send(body);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        // Time in which a server reading ahead would have: the whole of the body is there to be read.
        await Task.Delay(100);

        using (Assert.Multiple())
        {
            await Assert.That(sending.IsCompleted).IsFalse();
            await Assert.That(host.Script.Seen).IsEmpty();
            await Unread(body);

            answered.SetResult(passes ? ValidationResult.Success : new("Not today."));
            var answer = await sending;

            if (passes)
            {
                await Assert.That(answer.Receipt.Status).IsEqualTo(CommandStatus.Completed);
                await Assert.That(host.Document()!.Length).IsEqualTo(length);
                await Assert.That(body.Taken).IsEqualTo(body.Total);
            }
            else
            {
                await Assert.That(answer.Error.Errors!.Single()).IsEqualTo(new("Not today."));
                await Assert.That(host.Document()).IsNull();
                await Unread(body);
            }
        }
    }

    // A rule may wait, so it is asked only about a command that could be taken: one whose files came with
    // it, each within what its property takes.
    [Test]
    public async Task ARuleIsNotAskedAboutACommandItsFilesAlreadyRefuse()
    {
        const string note = "Counts";
        var asked = 0;
        ScanRuleAttribute.ByNote[note] = (_, _) =>
        {
            Interlocked.Increment(ref asked);
            return Task.FromResult(ValidationResult.Success);
        };
        await using var host = await UploadHost.Start("FileRuleLast");
        var payload = UploadBody.Described(UploadPart.Of("scan", "Scan"));
        payload["note"] = note;
        using var alone = new MemoryStream(Encoding.UTF8.GetBytes(UploadBody.Json(payload)));
        payload["scan"] = UploadBody.File(length: 20_000_001);

        var missing = await host.Send(alone, "application/json");
        var large = await host.Send(new UploadBody(payload, UploadPart.Of("scan", "Scan")));

        using (Assert.Multiple())
        {
            await Assert.That(missing.Error.Error).Contains("did not come with it");
            await Assert.That(large.Error.Errors!.Single().Message).Contains("may be at most 20000000 bytes");
            await Assert.That(asked).IsEqualTo(0);
        }
    }

    static UploadBody Scan(string? note, UploadPart scan)
    {
        var payload = UploadBody.Described(scan);
        payload["note"] = note;
        return new(payload, scan);
    }

    // What arrived in the buffer the command was read through is all there is to take with it.
    static async Task Unread(UploadBody body) =>
        await Assert.That(body.Taken).IsLessThanOrEqualTo(body.Head!.Value + CommandFiles.BufferSize);

    static async Task Opens<T>()
    {
        var type = typeof(T);
        var meta = new CommandMeta(type.Name, type)
        {
            Payload = Schema.CommandPayload(type, type.Assembly),
            Files = [new(type.GetProperty("Scan")!, "scan", 100, [], false)]
        };
        var payload = new JsonObject
        {
            ["scan"] = UploadBody.File()
        };

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await new CommandBinder([meta]).Bind(
                meta,
                JsonSerializer.SerializeToElement(payload),
                new(new("boundary", Stream.Null)),
                Cancel.None));

        await Assert.That(exception!.Message).Contains(handlersAlone).Because(type.Name);
    }

    public class OnItsProperty
    {
        [ReadsIt]
        [CommandFile(100)]
        public ScryFile Scan { get; set; } = null!;
    }

    public sealed class ReadsItAttribute :
        AsyncValidationAttribute
    {
        protected override ValidationResult IsValid(object? value, ValidationContext context) =>
            throw new NotSupportedException("Asked without waiting.");

        protected override async Task<ValidationResult?> IsValidAsync(object? value, ValidationContext context, Cancel cancel)
        {
            await ((ScryFile) value!).OpenAsync(cancel);
            return ValidationResult.Success;
        }
    }

    public class Itself :
        IValidatableObject
    {
        [CommandFile(100)]
        public ScryFile Scan { get; set; } = null!;

        public IEnumerable<ValidationResult> Validate(ValidationContext context)
        {
            Scan.OpenAsync();
            return [];
        }
    }

    public class ItselfWaiting :
        IAsyncValidatableObject
    {
        [CommandFile(100)]
        public ScryFile Scan { get; set; } = null!;

        public IEnumerable<ValidationResult> Validate(ValidationContext context) =>
            throw new NotSupportedException("Asked without waiting.");

        public async IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext context, [EnumeratorCancellation] Cancel cancel)
        {
            await Scan.OpenAsync(cancel);
            yield break;
        }
    }

    // Inside a set, where a rule was once skipped with nothing said.
    sealed class OpensTheScan :
        AbstractValidator<ScanContract>
    {
        public OpensTheScan() =>
            RuleSet(
                "Contents",
                () => RuleFor(_ => _.Scan)
                    .MustAsync(
                        async (scan, cancel) =>
                        {
                            await scan.OpenAsync(cancel);
                            return true;
                        }));
    }

    // About something said of the file, which FluentValidation names as Scan.Length.
    sealed class LongerScans :
        AbstractValidator<ScanContract>
    {
        public LongerScans() =>
            RuleSet(
                "Contents",
                () => RuleFor(_ => _.Scan.Length)
                    .Must(_ => false)
                    .WithMessage("A scan has more in it."));
    }
}
