/// <summary>
/// The policy of the source a client names is the one a fetch asks, so an attachment is handed over
/// through a base source without asking the policy its own type declares. Startup refuses such a host.
/// <see cref="BaseSourcePolicyTests"/> is the same rule for a row policy.
/// </summary>
public class BaseAttachmentPolicyTests
{
    // What the refusal is for. The signed contract's own policy refuses every fetch, and naming the
    // base hands the same bytes over.
    [Test]
    public async Task AFetchThroughTheBaseAsksOnlyTheBasesPolicy()
    {
        // A database of its own, as a signed contract in the shared seed would be counted elsewhere
        await using var database = await TestContext.CreateIsolated("BaseAttachment");
        await using (var writing = database.NewDbContext())
        {
            writing.Contracts.Add(new SignedContract
            {
                Id = 4,
                Name = "Signed lease",
                Signer = "Ada",
                Document = [0x44]
            });
            await writing.SaveChangesAsync();
        }

        await using var data = database.NewDbContext();
        var processor = Processor(_ => _.AddAttachmentPolicy<SignedContract, NoSignedContractsPolicy>());

        var direct = processor.FetchAttachment(Request("SignedContract"), data);
        var throughBase = processor.FetchAttachment(Request("Contract"), data);

        using (Assert.Multiple())
        {
            await Assert.That(direct.Found).IsFalse();
            await Assert.That(throughBase.Value).IsEquivalentTo(new byte[] {0x44}, CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task ATypeWithAPolicyItsBaseDoesNotAskIsRefused()
    {
        await using var context = TestContext.CreateSeeded();
        var processor = Processor(_ => _.AddAttachmentPolicy<SignedContract, NoSignedContractsPolicy>());

        var exception = Assert.ThrowsExactly<Exception>(() => processor.EnsureBaseAttachmentsPolicied(context));

        using (Assert.Multiple())
        {
            await Assert.That(exception.Message).Contains("Source 'SignedContract' declares 'NoSignedContractsPolicy', and source 'Contract', a base it derives from, is answered for by 'UnsealedContractsPolicy'.");
            await Assert.That(exception.Message).Contains("AllowBaseAttachmentPolicyFor<SignedContract>()");
        }
    }

    // The other tests call the check itself, so this is what fails where startup stops making it.
    [Test]
    public async Task MappingScryMakesTheCheck()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddScoped(_ => TestContext.CreateSeeded());
        builder.Services.AddScry<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AllowUnmappedSources = true;
            // The test model's Announcement carries a row policy Post does not. Allowing that says
            // nothing of an attachment
            options.AllowUnpolicedBaseSources = true;
            options.AddAttachmentPolicy<SignedContract, NoSignedContractsPolicy>();
        });
        await using var app = builder.Build();

        var exception = Assert.ThrowsExactly<Exception>(() => app.MapScry("/api/query"));

        await Assert.That(exception.Message).Contains("Source 'SignedContract' declares 'NoSignedContractsPolicy'");
    }

    [Test]
    public async Task ATypeTheHostAllowsStarts()
    {
        await using var context = TestContext.CreateSeeded();
        var processor = Processor(options =>
        {
            options.AddAttachmentPolicy<SignedContract, NoSignedContractsPolicy>();
            options.AllowBaseAttachmentPolicyFor<SignedContract>();
        });

        await Assert.That(() => processor.EnsureBaseAttachmentsPolicied(context)).ThrowsNothing();
    }

    // SignedContract is answered for by the policy it inherits, whichever of the two is named.
    [Test]
    public async Task ATypeThatInheritsItsPolicyStarts()
    {
        await using var context = TestContext.CreateSeeded();

        await Assert.That(() => SharedProcessor.Instance.EnsureBaseAttachmentsPolicied(context)).ThrowsNothing();
    }

    [Test]
    public async Task APolicyTheBaseDeclaresTooStarts() =>
        await Assert.That(Compiled(
            """
            [Queryable, AttachmentWith<P>] public class A { public int Id { get; set; } [Attachment] public byte[]? File { get; set; } }
            [Queryable, AttachmentWith<P>] public class B : A;
            """)).IsNull();

    // Nothing is fetched through a base that exposes no attachment.
    [Test]
    public async Task AnAttachmentOnlyTheDerivedTypeHasStarts() =>
        await Assert.That(Compiled(
            """
            [Queryable] public class A { public int Id { get; set; } }
            [Queryable, AttachmentWith<P>] public class B : A { [Attachment] public byte[]? File { get; set; } }
            """)).IsNull();

    // Its policy is never asked at all, there being no source to name.
    [Test]
    public async Task ATypeThatIsNotOptedInIsRefused() =>
        await Assert.That(Compiled(
            """
            [Queryable, AttachmentWith<P>] public class A { public int Id { get; set; } [Attachment] public byte[]? File { get; set; } }
            [AttachmentWith<Q>] public class B : A;
            """)).Contains("'B', which is not opted in, declares 'Q', and source 'A', a base it derives from, is answered for by 'P'.");

    // One policy answers for a source, so having A ask R would leave B asking Q. Each is named.
    [Test]
    public async Task EveryBaseAnsweredForByAnotherPolicyIsNamed()
    {
        var refusal = Compiled(
            """
            [Queryable, AttachmentWith<P>] public class A { public int Id { get; set; } [Attachment] public byte[]? File { get; set; } }
            [Queryable, AttachmentWith<Q>] public class B : A;
            [Queryable, AttachmentWith<R>] public class C : B;
            """,
            "modelBuilder.Entity<A>(); modelBuilder.Entity<B>(); modelBuilder.Entity<C>();");

        using (Assert.Multiple())
        {
            await Assert.That(refusal).Contains("Source 'B' declares 'Q', and source 'A', a base it derives from, is answered for by 'P'.");
            await Assert.That(refusal).Contains("Source 'C' declares 'R', and source 'A', a base it derives from, is answered for by 'P'.");
            await Assert.That(refusal).Contains("Source 'C' declares 'R', and source 'B', a base it derives from, is answered for by 'Q'.");
        }
    }

    // The two share a CLR base and no rows, so no key of one finds a row of the other.
    [Test]
    public async Task InheritanceTheContextDoesNotMapStarts() =>
        await Assert.That(Compiled(
            """
            [Queryable, AttachmentWith<P>] public class A { public int Id { get; set; } [Attachment] public byte[]? File { get; set; } }
            [Queryable, AttachmentWith<Q>] public class B : A;
            """,
            """
            modelBuilder.Entity<A>().ToTable("A");
            modelBuilder.Entity<B>().HasBaseType((Type?) null).ToTable("B");
            """)).IsNull();

    static AttachmentRequest Request(string root) =>
        AttachmentRequest.Create(root, "Document", [new("4", ClrTypeTag.Int32)]);

    static ScryProcessor Processor(Action<ScryOptions> extra) =>
        ScryProcessor.Create<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            extra(options);
        });

    // For a shape the test model does not have. P, Q and R are three policies on A, all the same.
    static string? Compiled(string model, string mapping = "modelBuilder.Entity<A>(); modelBuilder.Entity<B>();") =>
        CompiledModel.Refusal(
            $$"""
              public class P : IAttachmentPolicy<A> { public bool Authorize(ScryAttachmentContext context) => true; }
              public class Q : IAttachmentPolicy<A> { public bool Authorize(ScryAttachmentContext context) => true; }
              public class R : IAttachmentPolicy<A> { public bool Authorize(ScryAttachmentContext context) => true; }

              {{model}}
              """,
            mapping,
            (processor, context) => processor.EnsureBaseAttachmentsPolicied(context));
}

/// <summary>Never attached by default. Refuses every fetch, so one that is answered did not ask it.</summary>
public sealed class NoSignedContractsPolicy :
    IAttachmentPolicy<SignedContract>
{
    public bool Authorize(ScryAttachmentContext context) => false;
}
