/// <summary>
/// The model shapes <c>Schema.Build</c> refuses, each given a test. A shape that refuses to start
/// cannot live in this assembly — the schema scans the whole model assembly it is built for, so one
/// bad type would fail every fixture — so each case compiles its own model (<see cref="CompiledModel"/>)
/// and builds the schema over that. Pinned by message, since the message is the fix a host is told.
/// </summary>
public class StartupRefusalTests
{
    // A mask policy for the A each masked case declares, which shows everything.
    const string maskPolicy = "public sealed class P : IMaskPolicy<A> { public System.Linq.Expressions.Expression<Func<A, bool>> Visible(ScryPolicyContext c) => _ => true; }";

    [Test]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } [Attachment] public string Doc { get; set; } = \"\"; }",
        "[Attachment]",
        DisplayName = "an attachment that is not a byte array")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } [QueryIgnore] [Attachment] public byte[]? Doc { get; set; } }",
        "not exposed to clients",
        DisplayName = "an attachment on a hidden member")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } [Attachment] [BinaryTransfer] public byte[]? Doc { get; set; } }",
        "carries both [Attachment] and [BinaryTransfer]",
        DisplayName = "an attachment that is also a binary transfer")]
    [Arguments(
        "[QueryableComplex] public class C { [Attachment] public byte[]? Doc { get; set; } } [Queryable] public class A { public int Id { get; set; } public C Part { get; set; } = new(); }",
        "[Attachment]",
        DisplayName = "an attachment on a complex type")]
    [Arguments(
        "[Queryable] [AttachmentWith<P>] public class A { public int Id { get; set; } [Attachment(ContentType = \"nope\")] public byte[]? Doc { get; set; } } public sealed class P : IAttachmentPolicy<A> { public bool Authorize(ScryAttachmentContext c) => true; }",
        "not a media type",
        DisplayName = "a declared content type that is not a media type")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } [Attachment] public byte[]? Doc { get; set; } }",
        "attachment",
        DisplayName = "an attachment with no policy to authorize it")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Command(IgnoreQueryFilters = true)] public class Sweep { }",
        "'Sweep' asks to find its row past the query filters, but it is untargeted",
        DisplayName = "an untargeted command finding its row past the query filters")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } [Masked] public int Grade { get; set; } }",
        "'A.Grade' is [Masked] with no mask policy",
        DisplayName = "a masked member with no policy")]
    [Arguments(
        "[Queryable] public class A { [Masked<P>] public int Id { get; set; } } " + maskPolicy,
        "it is 'A''s key",
        DisplayName = "a masked key")]
    [Arguments(
        "[Queryable] [AttachmentWith<Q>] public class A { public int Id { get; set; } [Masked<P>] [Attachment] public byte[]? Doc { get; set; } } public sealed class Q : IAttachmentPolicy<A> { public bool Authorize(ScryAttachmentContext c) => true; } " + maskPolicy,
        "is both [Masked] and an [Attachment]",
        DisplayName = "a masked attachment")]
    [Arguments(
        "[QueryableComplex] public class C { public string City { get; set; } = \"\"; } [Queryable] public class A { public int Id { get; set; } [Masked<P>] public C Part { get; set; } = new(); } " + maskPolicy,
        "it is a [QueryableComplex] member",
        DisplayName = "a masked complex member")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } [Masked<P>] public int Grade { get; set; } } [Queryable] public class B { public int Id { get; set; } } public sealed class P : IMaskPolicy<B> { public System.Linq.Expressions.Expression<Func<B, bool>> Visible(ScryPolicyContext c) => _ => true; }",
        "implements IMaskPolicy<T> for B, which 'A' does not derive from",
        DisplayName = "a mask policy for another type")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } [Masked<string>] public int Grade { get; set; } }",
        "Mask policy 'String' on 'A.Grade' does not implement IMaskPolicy<T>",
        DisplayName = "a mask policy that is none")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } [Masked] [Masked<P>] public int Grade { get; set; } } " + maskPolicy,
        "'A.Grade' carries [Masked] twice",
        DisplayName = "a member marked both bare and with a policy")]
    [Arguments(
        // The override's bare mark is the nearer, so the base's policy does not reach it, as one
        // attribute type nearer up the chain would hide another of the same type.
        "public class Base { public int Id { get; set; } [Masked<P>] public virtual int Grade { get; set; } } [Queryable] public class A : Base { [Masked] public override int Grade { get; set; } } " + maskPolicy,
        "'A.Grade' is [Masked] with no mask policy",
        DisplayName = "an override marked bare over a base naming a policy")]
    [Arguments(
        "[Queryable(Name = \"Same\")] public class A { public int Id { get; set; } } [Queryable(Name = \"Same\")] public class B { public int Id { get; set; } }",
        "Duplicate queryable source name 'Same'",
        DisplayName = "two sources with one name")]
    [Arguments(
        "namespace X { public enum Status { A } } namespace Y { public enum Status { B, C } } [Queryable] public class A { public int Id { get; set; } public X.Status First { get; set; } public Y.Status Second { get; set; } }",
        "share the name 'Status'",
        DisplayName = "two enums with one name")]
    [Arguments(
        "namespace Sales { [Queryable(Name = \"SalesOrder\")] public class Order { public int Id { get; set; } } } namespace Purchasing { [Queryable(Name = \"PurchaseOrder\")] public class Order { public int Id { get; set; } } }",
        "The types 'Purchasing.Order' and 'Sales.Order' are both opted in and share the name 'Order'",
        DisplayName = "two sources of one type name under distinct source names")]
    [Arguments(
        "namespace Billing { [QueryableComplex] public class Address { public string City { get; set; } = \"\"; } } namespace Shipping { [QueryableComplex] public class Address { public string Line { get; set; } = \"\"; } } [Queryable] public class A { public int Id { get; set; } public Billing.Address BillTo { get; set; } = new(); public Shipping.Address ShipTo { get; set; } = new(); }",
        "The types 'Billing.Address' and 'Shipping.Address' are both opted in and share the name 'Address'",
        DisplayName = "two complex types with one name")]
    [Arguments(
        "[Queryable] public class Asset { public int Id { get; set; } public int Code { get; set; } } [Queryable] public class Vehicle : Asset { public new string Code { get; set; } = \"\"; }",
        "'Vehicle.Code' hides 'Asset.Code' with another type: 'string' over 'int'",
        DisplayName = "a member hidden with new under another type below an opted-in base")]
    [Arguments(
        "[Command] public class client { public int Id { get; set; } }",
        "The name 'client' would be generated twice: as the field the facade holds its client in and as the facade method for 'client'",
        DisplayName = "a command named like the facade's client field")]
    [Arguments(
        "public enum @lock { A } [Queryable] public class A { public int Id { get; set; } public @lock Mode { get; set; } }",
        "The enum 'lock' is reachable from the queryable surface, and its name cannot be written as a C# type name",
        DisplayName = "an enum named with a keyword")]
    [Arguments(
        "public sealed class @lock { public int Count { get; set; } } [Command(Result = typeof(@lock))] public class Touch { public int Id { get; set; } }",
        "The result class 'lock' of 'Touch' has a name that cannot be written as a C# type name",
        DisplayName = "a result class named with a keyword")]
    [Arguments(
        "[Queryable(Name = \"not valid\")] public class A { public int Id { get; set; } }",
        "not valid",
        DisplayName = "a source name that is not an identifier")]
    [Arguments(
        "[Queryable] [ReturnableWith<P>] public class A { public int Id { get; set; } } [Queryable] public class B { public int Id { get; set; } } public sealed class P : IReturnablePolicy<A>, IReturnablePolicy<B> { public IQueryable<A> Filter(IQueryable<A> s, ScryPolicyContext c) => s; public IQueryable<B> Filter(IQueryable<B> s, ScryPolicyContext c) => s; }",
        "ambiguous",
        DisplayName = "a policy filtering two types")]
    [Arguments(
        "[Queryable] [ReturnableWith<P>] public class A { public int Id { get; set; } } [Queryable] public class B { public int Id { get; set; } } public sealed class P : IReturnablePolicy<B> { public IQueryable<B> Filter(IQueryable<B> s, ScryPolicyContext c) => s; }",
        "P",
        DisplayName = "a policy attached outside the hierarchy it filters")]
    [Arguments(
        "[Queryable] [PreviousNames(\"\")] public class A { public int Id { get; set; } }",
        "contains a blank name",
        DisplayName = "a blank previous name")]
    [Arguments(
        "[Queryable] [PreviousNames(\"A\")] public class A { public int Id { get; set; } }",
        "already its current source name",
        DisplayName = "a previous name that is the current name")]
    [Arguments(
        "[Queryable] [PreviousNames(\"Old\")] public class A { public int Id { get; set; } } [Queryable] [PreviousNames(\"Old\")] public class B { public int Id { get; set; } }",
        "already a previous name of source",
        DisplayName = "a previous name claimed twice")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } [QueryIgnore] [PreviousNames(\"Old\")] public int Hidden { get; set; } }",
        "not exposed to clients",
        DisplayName = "a previous name on a hidden member")]
    [Arguments(
        "[QueryableComplex] [PreviousNames(\"Old\")] public class C { public int X { get; set; } } [Queryable] public class A { public int Id { get; set; } public C Part { get; set; } = new(); }",
        "has no effect",
        DisplayName = "a previous name on a complex type")]
    [Arguments(
        "[PreviousNames(\"Old\")] public class Plain { public int Id { get; set; } }",
        "has no wire name",
        DisplayName = "a previous name on a type that is not a source")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Command] [PreviousNames(\"Close\")] public class Close { }",
        "already its current command name",
        DisplayName = "a command's previous name that is its current name")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Command] [PreviousNames(\"Open\")] public class Close { } [Command] public class Open { }",
        "which is the current name of the command 'Open'",
        DisplayName = "a command's previous name that is another command")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Command] [PreviousNames(\"See\")] public class Close { } [Capability(Policy = typeof(P))] public class See; public sealed class P : ICapabilityPolicy<See> { public string? Refuse(ScryPolicyContext context) => null; }",
        "which is the current name of the capability 'See'",
        DisplayName = "a command's previous name that is a capability")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Command] [PreviousNames(\"Old\")] public class Close { } [Command] [PreviousNames(\"Old\")] public class Open { }",
        "already a previous name of the command 'Close'",
        DisplayName = "a command's previous name claimed twice")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Command] [PreviousNames(\"Old\")] public class Close { } [Capability(Policy = typeof(P))] [PreviousNames(\"Old\")] public class See; public sealed class P : ICapabilityPolicy<See> { public string? Refuse(ScryPolicyContext context) => null; }",
        "already a previous name of the command 'Close'",
        DisplayName = "a capability's previous name claimed by a command")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Command] [PreviousNames(\" \")] public class Close { }",
        "contains a blank name",
        DisplayName = "a command's blank previous name")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } public bool CanShut { get; set; } } [Command(typeof(A))] [PreviousNames(\"Shut\")] public class Close { public int Id { get; set; } }",
        "which would have 'A' answer to 'CanShut' twice",
        DisplayName = "a command's previous name whose member the target already has")]
    [Arguments(
        "public class Plain { public int Id { get; set; } }",
        "Nothing in assembly",
        DisplayName = "a model assembly with nothing opted in")]
    [Arguments(
        "[Queryable] public class E<T> { public int Id { get; set; } }",
        "'E' carries [Queryable] but is generic",
        DisplayName = "a generic type opted in")]
    [Arguments(
        "[Queryable(Name = \"E\")] public class E<T> { public int Id { get; set; } }",
        "but is generic",
        DisplayName = "a generic type opted in under a name")]
    [Arguments(
        "[QueryableComplex] public class C<T> { public int X { get; set; } } [Queryable] public class A { public int Id { get; set; } }",
        "'C' carries [QueryableComplex] but is generic",
        DisplayName = "a generic complex type")]
    [Arguments(
        "public abstract class E<T> { public T Day { get; set; } = default!; } [Queryable] public class A : E<System.StringComparison> { public int Id { get; set; } }",
        "'A.Day' is a 'StringComparison', an enum declared in assembly 'System.Private.CoreLib'. A client re-emits an enum from the model assembly's metadata alone, so it could never see this one, and every client would report itself stale. Declare the enum in the model assembly, or exclude the member with [QueryIgnore].",
        DisplayName = "a generic base filled in with a foreign enum")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } [QueryableCollection] public List<System.StringComparison> Comparisons { get; set; } = []; }",
        "'A.Comparisons' is a 'StringComparison', an enum declared in assembly 'System.Private.CoreLib'. A client re-emits an enum from the model assembly's metadata alone, so it could never see this one, and every client would report itself stale. Declare the enum in the model assembly, or exclude the member with [QueryIgnore].",
        DisplayName = "a collection of a foreign enum")]
    [Arguments(
        "[Queryable] public class A : ForeignIgnoredBase { public int Id { get; set; } public override string Secret { get; set; } = \"\"; }",
        "Repeat [QueryIgnore] on the override",
        DisplayName = "an override losing a foreign [QueryIgnore]")]
    [Arguments(
        "[Queryable] public class A : ForeignSensitiveBase { public int Id { get; set; } public override string Salary { get; set; } = \"\"; }",
        "Repeat [Sensitive] on the override",
        DisplayName = "an override losing a foreign [Sensitive]")]
    [Arguments(
        "[Queryable] public class A : ForeignAttachmentBase { public int Id { get; set; } public override byte[]? Document { get; set; } }",
        "Repeat [Attachment] on the override",
        DisplayName = "an override losing a foreign [Attachment]")]
    [Arguments(
        "[Queryable] public class A : ForeignCollectionBase { public int Id { get; set; } public override List<string> Tags { get; set; } = []; }",
        "Repeat [QueryableCollection] on the override",
        DisplayName = "an override losing a foreign [QueryableCollection]")]
    [Arguments(
        "[Queryable] public class A : ForeignKeyBase { public int Id { get; set; } public override int Code { get; set; } }",
        "Repeat [Key] on the override",
        DisplayName = "an override losing a foreign [Key]")]
    [Arguments(
        "[Queryable] public class Monthly : ForeignKeylessBase { public int Month { get; set; } }",
        "Repeat [Keyless] on 'Monthly'",
        DisplayName = "a [Keyless] only a foreign base carries")]
    [Arguments(
        "public class Envelope<T> { public T Value { get; set; } = default!; } [Command(Result = typeof(Envelope<int>))] public class Touch { public int Id { get; set; } }",
        "'Touch' answers with 'Envelope', which is generic",
        DisplayName = "a command answering with a closed generic class")]
    [Arguments(
        "public class Envelope<T> { public int Count { get; set; } } [Command(Result = typeof(Envelope<>))] public class Touch { public int Id { get; set; } }",
        "'Touch' answers with 'Envelope', which is generic",
        DisplayName = "a command answering with an open generic class")]
    [Arguments(
        "[Command] public class Stamp : ForeignCommandIgnoredBase { public int Id { get; set; } public override string By { get; set; } = \"\"; }",
        "Repeat [CommandIgnore] on the override",
        DisplayName = "an override losing a foreign [CommandIgnore]")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Capability] public class Peek;",
        "'Peek' is a capability with no policy",
        DisplayName = "a capability with no policy")]
    [Arguments(
        "[QueryableView, Keyless] public class V { public int Total { get; set; } } [Capability(typeof(V), Policy = typeof(PeekPolicy))] public class Peek; public class PeekPolicy : ICapabilityPolicy<Peek> { public string? Refuse(ScryPolicyContext context) => null; }",
        "'Peek' is a capability decided for 'V', which is not a [Queryable] entity",
        DisplayName = "a capability decided for a view")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Capability(Policy = typeof(PeekPolicy))] public class Peek; public class PeekPolicy : ICapabilityPolicy<Peek, A> { public string? Refuse(ScryPolicyContext context) => null; public System.Linq.Expressions.Expression<Func<A, string?>> RefuseRow(ScryPolicyContext context) => _ => null; }",
        "decides rows of 'A' for 'Peek', but it is untargeted",
        DisplayName = "an untargeted capability with a row policy")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Capability(Policy = typeof(PeekPolicy))] public class Peek; public class PeekPolicy : ICommandReasons<Peek> { public string? Refuse(ScryPolicyContext context) => null; }",
        "does not implement ICapabilityPolicy<Peek>",
        DisplayName = "a capability decided by a command policy")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Command] public class Peek { } [Capability(Name = \"Peek\", Policy = typeof(PeekPolicy))] public class Look; public class PeekPolicy : ICapabilityPolicy<Look> { public string? Refuse(ScryPolicyContext context) => null; }",
        "The capability 'Look' and the command 'Peek' are both named 'Peek'",
        DisplayName = "a capability named as a command is")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Command, Capability] public class Peek { }",
        "'Peek' carries [Command] and [Capability]",
        DisplayName = "a class that is a command and a capability")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } public bool CanPeek { get; set; } } [Capability(typeof(A), Policy = typeof(PeekPolicy))] public class Peek; public class PeekPolicy : ICapabilityPolicy<Peek> { public string? Refuse(ScryPolicyContext context) => null; }",
        "'Peek' would add 'CanPeek' to 'A', which already answers to that name. Rename the member, or give the capability a different Name.",
        DisplayName = "a capability colliding with a member of its target")]
    public async Task RefusesToStart(string model, string expected)
    {
        var exception = Refusal(model);

        await Assert.That(exception.Message).Contains(expected);
    }

    // The layout a model package invites: the annotated types in the package's assembly, the context
    // declared by the host. Read from the context's assembly the model is empty, which is refused rather
    // than served; named through ModelAssembly it is read where it lives.
    [Test]
    public async Task ReadsTheModelAssemblyItIsGiven()
    {
        var model = CompiledModel.Compile(
            """
            [Queryable] public class A { public int Id { get; set; } }
            [Command] public sealed class Ping { }
            """);
        var host = CompiledModel.Compile("public sealed class HostContext : DbContext { }");
        var context = host.Assembly.GetType("HostContext")!;

        var refusal = Assert.ThrowsExactly<Exception>(() => Schema.Build(new(context)));

        var schema = Schema.Build(new(context)
        {
            ModelAssembly = model.Assembly
        });

        using (Assert.Multiple())
        {
            await Assert.That(refusal.Message).Contains("ScryOptions.ModelAssembly");
            await Assert.That(schema.TryGetSource("A", out _)).IsTrue();
            await Assert.That(schema.TryGetCommand("Ping", out _)).IsTrue();
        }
    }

    static Exception Refusal(string model)
    {
        var (assembly, _) = CompiledModel.Compile(
            $$"""
              public sealed class ShapesContext : DbContext
              {
              }

              {{model}}
              """);
        var options = new ScryOptions(assembly.GetType("ShapesContext")!);
        return Assert.ThrowsExactly<Exception>(() => Schema.Build(options));
    }
}
