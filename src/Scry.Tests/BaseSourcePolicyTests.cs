/// <summary>
/// A policy inherits downwards only, which <see cref="PolicyInheritanceTests"/> pins, so one on a type
/// whose base source lacks it leaves that type's rows readable through the base. Startup refuses such a
/// host. The test model's Announcement carries a policy Post does not, so it is refused as it stands,
/// and a test about anything else allows that one type first.
/// </summary>
public class BaseSourcePolicyTests
{
    // Post returns and counts the unpinned announcement that Announcement's own policy hides, so a
    // filter over Post's members asks about a row no query of Announcement could return. Startup
    // names the pair rather than leaving it to be found.
    [Test]
    public async Task ABaseSourceLackingASubclassPolicyIsRefused()
    {
        await using var context = TestContext.CreateSeeded();

        var exception = Assert.ThrowsExactly<Exception>(() => SharedProcessor.Instance.EnsureBaseSourcesPolicied(context));

        using (Assert.Multiple())
        {
            await Assert.That(exception.Message).Contains("Source 'Announcement' carries 'PinnedAnnouncementsOnlyPolicy', which source 'Post', a base it derives from, does not.");
            await Assert.That(exception.Message).Contains("AllowUnpolicedBaseSourcesOf<Announcement>()");
        }
    }

    // Every other test calls the check itself, and every other host over this model waives it, so
    // this is what fails where startup stops making it.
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
        });
        await using var app = builder.Build();

        var exception = Assert.ThrowsExactly<Exception>(() => app.MapScry("/api/query"));

        await Assert.That(exception.Message).Contains("Source 'Announcement' carries 'PinnedAnnouncementsOnlyPolicy'");
    }

    // Every policy is named at once, so one startup is enough to see all that needs covering.
    [Test]
    public async Task EveryPolicyABaseLacksIsNamed()
    {
        await using var context = TestContext.CreateSeeded();
        var processor = Processor(_ => _.AddPolicy<Vehicle, TwoWheeledVehiclesOnlyPolicy>());

        var exception = Assert.ThrowsExactly<Exception>(() => processor.EnsureBaseSourcesPolicied(context));

        using (Assert.Multiple())
        {
            await Assert.That(exception.Message).Contains("Source 'Announcement' carries 'PinnedAnnouncementsOnlyPolicy'");
            await Assert.That(exception.Message).Contains("Source 'Vehicle' carries 'TwoWheeledVehiclesOnlyPolicy', which source 'Asset', a base it derives from, does not.");
        }
    }

    // A policy on the base is inherited by every source below it, so none of them is uncovered.
    [Test]
    public async Task APolicyOnTheBaseCoversTheSourcesBelowIt() =>
        await Starts(_ => _.AddPolicy<Asset, VisibleAssetsOnlyPolicy>());

    // Whether another policy on the base hides the same rows is not something startup can tell, so a
    // host that kept both says so for the type.
    [Test]
    public async Task ABaseWithAPolicyOfItsOwnIsRefusedUntilTheTypeIsAllowed()
    {
        static void Both(ScryOptions options)
        {
            options.AddPolicy<Asset, VisibleAssetsOnlyPolicy>();
            options.AddPolicy<Vehicle, TwoWheeledVehiclesOnlyPolicy>();
        }

        var refusal = await Refusal(Both);

        await Assert.That(refusal).Contains("Source 'Vehicle' carries 'TwoWheeledVehiclesOnlyPolicy', which source 'Asset'");
        await Assert.That(refusal).DoesNotContain("VisibleAssetsOnlyPolicy");
        await Starts(
            Both,
            _ => _.AllowUnpolicedBaseSourcesOf<Vehicle>());
    }

    [Test]
    public async Task AllowingOneTypeLeavesTheRestChecked()
    {
        var refusal = await Refusal(
            _ => _.AddPolicy<Vehicle, TwoWheeledVehiclesOnlyPolicy>(),
            _ => _.AddPolicy<Press, HeavyPressesOnlyPolicy>(),
            _ => _.AllowUnpolicedBaseSourcesOf<Vehicle>());

        await Assert.That(refusal).Contains("Source 'Press' carries 'HeavyPressesOnlyPolicy', which source 'Machine'");
        await Assert.That(refusal).DoesNotContain("'Vehicle'");
    }

    // HeavyPress inherits the policy of Press, which is where it has to be moved from.
    [Test]
    public async Task APolicySeveralSourcesInheritIsNamedOnce()
    {
        var refusal = await Refusal(_ => _.AddPolicy<Press, HeavyPressesOnlyPolicy>());

        await Assert.That(refusal).Contains("Source 'Press' carries 'HeavyPressesOnlyPolicy'");
        await Assert.That(refusal).DoesNotContain("'HeavyPress'");
        await Starts(
            _ => _.AddPolicy<Press, HeavyPressesOnlyPolicy>(),
            _ => _.AllowUnpolicedBaseSourcesOf<Press>());
    }

    // Allowing Press says nothing of what HeavyPress declares for itself. Machine is named and not
    // Press: a policy there is the one that covers both.
    [Test]
    public async Task ATypeBelowAnAllowedOneIsStillCheckedForItsOwnPolicy()
    {
        var refusal = await Refusal(
            _ => _.AddPolicy<Press, HeavyPressesOnlyPolicy>(),
            _ => _.AddPolicy<HeavyPress, CertifiedPressesOnlyPolicy>(),
            _ => _.AllowUnpolicedBaseSourcesOf<Press>());

        await Assert.That(refusal).Contains("Source 'HeavyPress' carries 'CertifiedPressesOnlyPolicy', which source 'Machine'");
        await Assert.That(refusal).DoesNotContain("'Press'");
    }

    // Artwork is mapped and not opted in, so its policy is applied to nothing while Asset returns its
    // rows. It is no source, which is why the check cannot be made of sources alone.
    [Test]
    public async Task APolicyOnATypeThatIsNotOptedInIsRefused()
    {
        var refusal = await Refusal(_ => _.AddPolicy<Artwork, OilsOnlyPolicy>());

        await Assert.That(refusal).Contains("'Artwork', which is not opted in, carries 'OilsOnlyPolicy', which source 'Asset', a base it derives from, does not.");
        await Starts(
            _ => _.AddPolicy<Artwork, OilsOnlyPolicy>(),
            _ => _.AllowUnpolicedBaseSourcesOf<Artwork>());
    }

    // What the refusal above is for: with the check allowed past, the policy hides nothing.
    [Test]
    public async Task APolicyOnATypeThatIsNotOptedInHidesNothing()
    {
        await using var context = TestContext.CreateSeeded();
        var hidden = context.Set<Artwork>()
            .Where(_ => _.Medium != "Oil")
            .Select(_ => _.Name)
            .ToList();
        var processor = Processor(_ => _.AddPolicy<Artwork, OilsOnlyPolicy>());
        var request = QueryRequest.Create("Asset", [new SelectOp(new([new("Name", new NodeValue(new MemberNode(["Name"])))]))]);

        var names = processor.Execute(request, context).Payload
            .EnumerateArray()
            .Select(_ => _.GetProperty("name").GetString()!)
            .ToList();

        using (Assert.Multiple())
        {
            await Assert.That(hidden).IsNotEmpty();
            await Assert.That(hidden.Except(names)).IsEmpty();
        }
    }

    // What the host registered, not the adapter the schema applies in its place.
    [Test]
    public async Task ACachedPolicyIsNamedAsTheHostWroteIt()
    {
        var refusal = await Refusal(_ => _.AddCachedPolicy<Vehicle, int, CachedVehiclesPolicy>(vehicle => vehicle.Wheels));

        await Assert.That(refusal).Contains("Source 'Vehicle' carries 'CachedVehiclesPolicy', which source 'Asset'");
    }

    // A derived POCO with no registration of its own reads its base's rows, which the base returns.
    [Test]
    public async Task APocoReadingItsBasesRowsIsRefused()
    {
        var refusal = await Refusal(_ => _.AddPolicy<PublicHoliday, AustralianHolidaysOnlyPolicy>());

        await Assert.That(refusal).Contains("Source 'PublicHoliday' carries 'AustralianHolidaysOnlyPolicy', which source 'Holiday'");
    }

    // One registered on its own reads rows Holiday never returns, so there is nothing to cover.
    [Test]
    public async Task APocoWithRowsOfItsOwnStarts() =>
        await Starts(
            _ => _.AddPolicy<PublicHoliday, AustralianHolidaysOnlyPolicy>(),
            _ => _.AddPocoSource(PublicHoliday.SeedWithPublic().OfType<PublicHoliday>()));

    // A type may repeat its base's policy to give its denied rows another handling. It hides nothing
    // the base does not.
    [Test]
    public async Task APolicyTheBaseCarriesTooStarts() =>
        await Assert.That(Compiled(
            """
            [Queryable, ReturnableWith<P>] public class A { public int Id { get; set; } }
            [Queryable, ReturnableWith<P>(RootSingle = DeniedRowMode.Error)] public class B : A;
            """)).IsNull();

    [Test]
    public async Task AnAttributeOnATypeThatIsNotOptedInIsRefused() =>
        await Assert.That(Compiled(
            """
            [Queryable] public class A { public int Id { get; set; } }
            [ReturnableWith<P>] public class B : A;
            """)).Contains("'B', which is not opted in, carries 'P', which source 'A'");

    // The base's collection may hold rows of any type below it, whether or not a client can name it.
    [Test]
    public async Task AnAttributeOnAPocoThatIsNotOptedInIsRefused() =>
        await Assert.That(Compiled(
            """
            [QueryablePoco] public class A { public int Id { get; set; } }
            [ReturnableWith<P>] public class B : A;
            [Queryable] public class C { public int Id { get; set; } }
            """,
            "modelBuilder.Entity<C>();")).Contains("'B', which is not opted in, carries 'P', which source 'A'");

    // Two types EF maps apart share a CLR base and no rows, so the base's set returns none of the
    // derived type's.
    [Test]
    public async Task InheritanceTheContextDoesNotMapStarts() =>
        await Assert.That(Compiled(
            """
            [Queryable] public class A { public int Id { get; set; } }
            [Queryable, ReturnableWith<P>] public class B : A;
            """,
            """
            modelBuilder.Entity<A>().ToTable("A");
            modelBuilder.Entity<B>().HasBaseType((Type?) null).ToTable("B");
            """)).IsNull();

    // The policy is on a class EF leaves out of its hierarchy, so it is only through the type below
    // that its rows are found to be the base's.
    [Test]
    public async Task APolicyOnAClassTheContextDoesNotMapIsRefused() =>
        await Assert.That(Compiled(
            """
            [Queryable] public class A { public int Id { get; set; } }
            [ReturnableWith<P>] public abstract class Between : A;
            [Queryable] public class B : Between;
            """,
            """
            modelBuilder.Entity<A>();
            modelBuilder.Entity<B>().HasBaseType(typeof(A));
            modelBuilder.Ignore<Between>();
            """)).Contains("'Between', which is not opted in, carries 'P', which source 'A'");

    [Test]
    public async Task TheRefusalIsWaivedWhereReadingThroughEveryBaseIsIntended()
    {
        await using var context = TestContext.CreateSeeded();
        var processor = Processor(_ => _.AllowUnpolicedBaseSources = true);

        await Assert.That(() => processor.EnsureBaseSourcesPolicied(context)).ThrowsNothing();
    }

    static async Task<string> Refusal(params Action<ScryOptions>[] extras)
    {
        await using var context = TestContext.CreateSeeded();
        var processor = Processor([_ => _.AllowUnpolicedBaseSourcesOf<Announcement>(), .. extras]);
        return Assert.ThrowsExactly<Exception>(() => processor.EnsureBaseSourcesPolicied(context)).Message;
    }

    static async Task Starts(params Action<ScryOptions>[] extras)
    {
        await using var context = TestContext.CreateSeeded();
        var processor = Processor([_ => _.AllowUnpolicedBaseSourcesOf<Announcement>(), .. extras]);
        await Assert.That(() => processor.EnsureBaseSourcesPolicied(context)).ThrowsNothing();
    }

    static ScryProcessor Processor(params Action<ScryOptions>[] extras) =>
        ScryProcessor.Create<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            foreach (var extra in extras)
            {
                extra(options);
            }
        });

    // For a shape the test model does not have: what the check says of it, or null where it starts.
    // P filters A. No server is reached, since the model is built from the provider alone.
    static string? Compiled(string model, string mapping = "modelBuilder.Entity<A>(); modelBuilder.Entity<B>();")
    {
        var (assembly, _) = CompiledModel.Compile(
            $$"""
              public sealed class ShapesContext(DbContextOptions options) :
                  DbContext(options)
              {
                  protected override void OnModelCreating(ModelBuilder modelBuilder)
                  {
                      {{mapping}}
                  }
              }

              public sealed class P : IReturnablePolicy<A>
              {
                  public IQueryable<A> Filter(IQueryable<A> source, ScryPolicyContext context) => source;
              }

              {{model}}
              """);
        var contextType = assembly.GetType("ShapesContext")!;
        var options = new ScryOptions(contextType);
        var root = assembly.GetType("A")!;
        if (root.GetCustomAttribute<QueryablePocoAttribute>() is not null)
        {
            options.PocoSources[root] = _ => Array.CreateInstance(root, 0).AsQueryable();
        }

        var processor = new ScryProcessor(Schema.Build(options), options);

        // Spelled out rather than imported: EF's query extensions share names with Scry's
        var optionsBuilder = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder();
        var contextOptions = Microsoft.EntityFrameworkCore.SqlServerDbContextOptionsExtensions
            .UseSqlServer(optionsBuilder, "Server=(none)")
            .Options;
        using var context = (Microsoft.EntityFrameworkCore.DbContext) Activator.CreateInstance(contextType, contextOptions)!;
        try
        {
            processor.EnsureBaseSourcesPolicied(context);
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }
}

/// <summary>Never attached by default. On a type that is not opted in, so nothing applies it.</summary>
public sealed class OilsOnlyPolicy :
    IReturnablePolicy<Artwork>
{
    public IQueryable<Artwork> Filter(IQueryable<Artwork> source, ScryPolicyContext context) =>
        source.Where(_ => _.Medium == "Oil");
}

/// <summary>Never attached by default. A third level's own policy, over the one its base declares.</summary>
public sealed class CertifiedPressesOnlyPolicy :
    IReturnablePolicy<HeavyPress>
{
    public IQueryable<HeavyPress> Filter(IQueryable<HeavyPress> source, ScryPolicyContext context) =>
        source.Where(_ => _.Certified);
}

/// <summary>Never attached by default. A policy on a derived POCO alone.</summary>
public sealed class AustralianHolidaysOnlyPolicy :
    IReturnablePolicy<PublicHoliday>
{
    public IQueryable<PublicHoliday> Filter(IQueryable<PublicHoliday> source, ScryPolicyContext context) =>
        source.Where(_ => _.Region == "AU");
}

/// <summary>Never attached by default. A decision remembered per row, on a derived type alone.</summary>
public sealed class CachedVehiclesPolicy :
    ICachedRowPolicy<Vehicle>
{
    public string ScopeKey(ScryPolicyContext context) => "";

    public bool Allow(Vehicle row, string scopeKey, ScryPolicyContext context) => true;
}
