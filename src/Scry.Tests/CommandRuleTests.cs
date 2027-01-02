/// <summary>
/// The rules a command's class carries itself, as the binder asks them: attributes on its properties,
/// attributes on the class, and its own <see cref="IValidatableObject"/> or
/// <see cref="IAsyncValidatableObject"/>. The classes here are bound directly and carry no
/// <c>[Command]</c>, which would make each part of the test model.
/// </summary>
public class CommandRuleTests
{
    [Test]
    public async Task AnAttributeOnTheClassIsAsked()
    {
        var errors = await Refused<Booking>(new {from = 5, to = 2});

        await Assert.That(errors.Single()).IsEqualTo(new("A Booking ends after it starts."));
    }

    // A base in the model is where a family of commands keeps the rules they share.
    [Test]
    public async Task AnAttributeOnABaseOfTheClassIsAsked()
    {
        var errors = await Refused<LongBooking>(new {from = 5, to = 2});

        await Assert.That(errors.Single().Message).IsEqualTo("A LongBooking ends after it starts.");
    }

    [Test]
    public async Task AClassValidatesItself()
    {
        var errors = await Refused<Allotment>(new {shares = new[] {1, -1, -2}, total = 0});

        await Assert.That(errors)
            .IsEquivalentTo(
                [
                    new("A share is more than nothing.")
                    {
                        Member = "Shares",
                        Index = 1
                    },
                    new("A share is more than nothing.")
                    {
                        Member = "Shares",
                        Index = 2
                    },
                    new CommandError("The shares come to the total.")
                    {
                        Member = "Shares"
                    },
                    new("The shares come to the total.")
                    {
                        Member = "Total"
                    },
                    new("Allotments are closed.")
                ],
                CollectionOrdering.Matching);
    }

    // One rule about two members is an error beside each, and the one message a client may show
    // instead says it once.
    [Test]
    public async Task TheRefusalSaysAMessageOnce()
    {
        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => Bind<Allotment>(new {shares = new[] {1, -1, -2}, total = 0}));

        await Assert.That(exception!.Message).IsEqualTo("The payload of command 'Allotment' is not valid: A share is more than nothing. The shares come to the total. Allotments are closed.");
    }

    [Test]
    public async Task AClassThatFindsNothingWrongIsBound()
    {
        using (Assert.Multiple())
        {
            await Assert.That(((Allotment) await Bind<Allotment>(new {shares = new[] {1, 2}, total = 3, open = true})).Total).IsEqualTo(3);
            await Assert.That(await Bind<Silent>(new {id = 1})).IsTypeOf<Silent>();
        }
    }

    // Each step is asked only where the one before it found nothing, as the framework asks them: a rule
    // about several properties is written expecting each of them to be valid.
    [Test]
    public async Task EachStepIsAskedOnceTheOneBeforePasses()
    {
        using (Assert.Multiple())
        {
            await Assert.That((await Refused<Stepped>(new {name = "", stop = true})).Single().Message).StartsWith("The field Name must be a string");
            await Assert.That((await Refused<Stepped>(new {name = "a", stop = true})).Single().Message).IsEqualTo("class");
            await Assert.That((await Refused<Stepped>(new {name = "a", stop = false})).Single().Message).IsEqualTo("self");
        }
    }

    [Test]
    public async Task AnAsynchronousAttributeIsAwaited()
    {
        var errors = await Refused<Reserved>(new {name = "taken"});

        await Assert.That(errors.Single())
            .IsEqualTo(
                new("'taken' is reserved.")
                {
                    Member = "Name"
                });
    }

    [Test]
    public async Task AnAsynchronousClassIsAwaited()
    {
        var errors = await Refused<Awaited>(new {name = "any"});

        await Assert.That(errors.Single())
            .IsEqualTo(
                new("Found by waiting.")
                {
                    Member = "Name"
                });
    }

    [Test]
    public async Task TheCallersCancellationReachesARule()
    {
        using var source = new CancelSource();
        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Bind<Awaited>(new {name = "any"}, source.Token));
    }

    // A member the sender could not set, or a name that is none of the class's, is the server's mistake:
    // it fails the request rather than being told to somebody who cannot act on it.
    [Test]
    [Arguments("SealedBy")]
    [Arguments("name")]
    [Arguments("Name[x]")]
    public async Task ARuleNamingWhatTheSenderNeverSetIsTheServersMistake(string named)
    {
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Bind<Misnamed>(new {name = named}));

        await Assert.That(exception!.Message).Contains($"A DataAnnotations rule named '{named}', which is not in the payload of command 'Misnamed'");
    }

    static async Task<IReadOnlyList<CommandError>> Refused<T>(object payload)
    {
        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => Bind<T>(payload));
        return exception!.Errors!;
    }

    static async Task<object> Bind<T>(object payload, Cancel cancel = default)
    {
        var type = typeof(T);
        var meta = new CommandMeta(type.Name, type)
        {
            Payload = Schema.CommandPayload(type, type.Assembly)
        };
        return await new CommandBinder([meta]).Bind(meta, JsonSerializer.SerializeToElement(payload, ScryJson.Options), null, cancel);
    }

    [EndsAfterItStarts]
    public class Booking
    {
        public int From { get; set; }
        public int To { get; set; }
    }

    public class LongBooking :
        Booking;

    public sealed class EndsAfterItStartsAttribute :
        ValidationAttribute
    {
        public EndsAfterItStartsAttribute() :
            base("A {0} ends after it starts.")
        {
        }

        public override bool IsValid(object? value) =>
            value is Booking booking &&
            booking.To > booking.From;
    }

    public class Allotment :
        IValidatableObject
    {
        public List<int> Shares { get; set; } = [];
        public int Total { get; set; }
        public bool Open { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext context)
        {
            // What a helper answers with where it found nothing.
            yield return ValidationResult.Success!;

            for (var index = 0; index < Shares.Count; index++)
            {
                if (Shares[index] <= 0)
                {
                    yield return new("A share is more than nothing.", [$"{nameof(Shares)}[{index}]"]);
                }
            }

            if (Shares.Sum() != Total)
            {
                yield return new("The shares come to the total.", [nameof(Shares), nameof(Total)]);
            }

            if (!Open)
            {
                yield return new("Allotments are closed.");
            }
        }
    }

    // A class from before nullable annotations, answering null for nothing found.
    public class Silent :
        IValidatableObject
    {
        public int Id { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext context) =>
            null!;
    }

    [NotStopped]
    public class Stepped :
        IValidatableObject
    {
        [StringLength(4, MinimumLength = 1)]
        public string Name { get; set; } = "";

        public bool Stop { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext context) =>
            [new("self")];
    }

    public sealed class NotStoppedAttribute :
        ValidationAttribute
    {
        public NotStoppedAttribute() :
            base("class")
        {
        }

        public override bool IsValid(object? value) =>
            value is Stepped {Stop: false};
    }

    public class Reserved
    {
        [NotReserved]
        public string Name { get; set; } = "";
    }

    public sealed class NotReservedAttribute :
        AsyncValidationAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext context) =>
            throw new NotSupportedException("Asked without waiting.");

        protected override async Task<ValidationResult?> IsValidAsync(object? value, ValidationContext context, Cancel cancel)
        {
            await Task.Yield();
            return new($"'{value}' is reserved.");
        }
    }

    public class Awaited :
        IAsyncValidatableObject
    {
        public string Name { get; set; } = "";

        public IEnumerable<ValidationResult> Validate(ValidationContext context) =>
            throw new NotSupportedException("Asked without waiting.");

        public async IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext context, [EnumeratorCancellation] Cancel cancel)
        {
            await Task.Yield();
            cancel.ThrowIfCancellationRequested();
            yield return new("Found by waiting.", [nameof(Name)]);
        }
    }

    public class Misnamed :
        IValidatableObject
    {
        public string Name { get; set; } = "";

        [CommandIgnore]
        public string SealedBy { get; set; } = "";

        public IEnumerable<ValidationResult> Validate(ValidationContext context) =>
            [new("Wrong.", [Name])];
    }
}
