/// <summary>
/// The allow-listed model surface extracted from the server model assembly. Structural equality
/// (via <see cref="EquatableArray{T}"/>) lets the incremental pipeline skip regeneration when an
/// unrelated change to the DLL leaves the queryable surface unchanged.
/// </summary>
/// <param name="Conflicts">
/// One line per type that opted in more than once, naming the type and the attributes it carries.
/// Such a type is read as nothing: the two sides would otherwise classify it differently, so it is
/// reported instead of guessed at.
/// </param>
/// <param name="Commands">The <c>[Command]</c> classes, ordered by command name.</param>
/// <param name="Results">The classes those commands answer with, one per class however many commands share it.</param>
/// <param name="Problems">
/// Every way a command was found to be misdeclared, each with the diagnostic it is reported as. A model
/// carrying any is emitted as nothing, as one carrying a conflicting opt-in is.
/// </param>
/// <param name="Generics">
/// One line per open generic type that opted in, naming the type and the attribute. Such a type has no
/// query model it could be emitted as, so it is reported, and the model emitted as nothing.
/// </param>
record struct ModelExtract(
    string? Error,
    EquatableArray<SourceInfo> Sources,
    EquatableArray<EnumInfo> Enums,
    EquatableArray<string> Conflicts,
    EquatableArray<CommandInfo> Commands = default,
    EquatableArray<ResultInfo> Results = default,
    EquatableArray<CommandProblem> Problems = default,
    EquatableArray<string> Generics = default,
    EquatableArray<CapabilityInfo> Capabilities = default)
{
    public static readonly ModelExtract Empty = new(null, new([]), new([]), new([]));
}

/// <summary>
/// A capability a client reads but never sends: its name, its class's simple name, and for a targeted
/// one the source whose rows carry it.
/// </summary>
record struct CapabilityInfo(
    string Name,
    string ClrName,
    string? Target,
    string? Obsolete,
    string? Summary = null);

/// <summary>
/// A command a client may send: its wire name, its class's simple name, the payload properties, and for
/// a targeted command the source it acts on and the payload properties carrying that source's key.
/// </summary>
/// <param name="Keys">
/// The payload properties bound to the target's key, in the target's key order — ordinal by key member
/// name, as attachment keys travel. Empty for an untargeted command.
/// </param>
record struct CommandInfo(
    string Name,
    string ClrName,
    string? Target,
    EquatableArray<string> Keys,
    EquatableArray<PropertyInfo> Properties,
    string? ResultName,
    string? Obsolete,
    string? Summary = null);

/// <summary>A class a command answers with, by the name it is emitted as.</summary>
record struct ResultInfo(string Name, EquatableArray<PropertyInfo> Properties, string? Summary = null);

/// <summary>A misdeclared command, as the diagnostic it is reported as and the text that fills it.</summary>
record struct CommandProblem(string Id, string Message);

/// <summary>A queryable source: its wire name, the generated model name, and its members.</summary>
/// <remarks>
/// <c>Properties</c> holds the members the type declares itself. <c>BaseModelName</c> is the generated
/// model this one derives from, when the CLR type derives from another opted-in type: the emitted
/// model inherits it rather than repeating its members, which is what makes <c>OfType</c> expressible
/// in the generated surface. Null where there is no opted-in base.
/// </remarks>
/// <param name="ClrName">
/// The model type's own simple CLR name, which the source name may have overridden. Read only to
/// derive a key by EF's <c>{TypeName}Id</c> convention, where the type's name is what counts.
/// </param>
/// <param name="Keys">
/// The members the row's primary key is derived to be, ordinal by name — the order attachment keys
/// travel in, since a composite key's declared order is not visible here. Empty unless the model
/// carries an attachment: nothing else needs a key, and populating it everywhere would move every
/// stamp.
/// </param>
record struct SourceInfo(
    string SourceName,
    string ModelName,
    SourceKind Kind,
    EquatableArray<PropertyInfo> Properties,
    string? BaseModelName = null,
    string? Obsolete = null,
    string ClrName = "",
    EquatableArray<string> Keys = default,
    bool IsSensitive = false,
    string? Summary = null);

/// <summary>An allow-listed property and the C# type the client DTO should expose.</summary>
/// <param name="IsNavigation">
/// True for a reference navigation to another query model. Excluded from the default projection the
/// entry point emits, which lists scalars only — matching the server's own default projection.
/// </param>
/// <param name="IsCollection">
/// True for an aggregable collection navigation. Excluded from the default projection for the same
/// reason as a navigation: it is not a scalar leaf, and its rows are never returned.
/// </param>
/// <param name="Obsolete">
/// Null when the model member is not <c>[Obsolete]</c>; otherwise its deprecation message, or empty
/// when the attribute carried none. Replicated onto the generated member so a client sees the
/// deprecation it would otherwise never learn about — it never references the model assembly.
/// </param>
/// <param name="IsAttachment">
/// True for a <c>[Attachment]</c> member. <c>TypeDisplay</c> still holds the member's own type, which
/// is what says whether the attribute was applied to something that can carry one; the emitted type is
/// <c>ScryAttachment</c> either way, so the two are read together.
/// </param>
/// <param name="HasBinaryTransfer">
/// True for a <c>[BinaryTransfer]</c> member. Read only to refuse it alongside
/// <paramref name="IsAttachment"/> — on its own the attribute changes nothing the generator emits.
/// </param>
/// <param name="IsKey">True for a <c>[Key]</c> member, which takes precedence over the name conventions.</param>
/// <param name="IsSensitive">
/// True for a <c>[Sensitive]</c> member: one a query may not compare against a constant in a URL, and
/// may not have projected into a cacheable response. Re-emitted as <c>[ScrySensitive]</c> so the client
/// can make the first of those choices before it sends anything.
/// </param>
/// <param name="Capability">
/// The command a capability answers for: the <c>bool</c> a targeted command adds to its target, saying
/// row by row whether the caller may send it. Null on every member the model declares itself.
/// </param>
/// <param name="ContentType">
/// The media type an attachment declares, as written, or null where it declares none. Read for the
/// build-time description alone, which carries it as the server's does; nothing the generator emits
/// depends on it, and it is out of the stamp on both sides.
/// </param>
/// <param name="NullableReference">
/// True for a reference-typed command or result property the model declares nullable — <c>string?</c>,
/// <c>byte[]?</c>, <c>List&lt;string&gt;?</c> — which is emitted as nullable and without the
/// <c>null!</c> initializer, so a caller leaves it unset instead of writing <c>value!</c>. True also for
/// a query model's <c>[Masked]</c> <c>string</c> or <c>byte[]</c>, however the model declares it, since
/// it reads as null on every row its policy hides it on. Kept apart from <see cref="TypeDisplay"/>,
/// which the schema stamp is built from: an annotation changes what a client is told, not what the
/// server accepts.
/// </param>
/// <param name="IsMasked">
/// True for a <c>[Masked]</c> member of a query model, of any kind. Read for the build-time description
/// alone, which carries it as the server's does: what the generator emits for one is already in
/// <see cref="TypeDisplay"/> and <see cref="NullableReference"/>. Out of the stamp on both sides.
/// </param>
/// <param name="File">
/// What a command's file property takes, or null on every other member. The property is emitted as
/// <c>ScryUpload</c>, which is in <see cref="TypeDisplay"/> and so in the stamp; what it takes is not,
/// since raising a limit changes nothing a deployed client was generated as.
/// </param>
record struct PropertyInfo(
    string Name,
    string TypeDisplay,
    bool NeedsNullDefault,
    bool IsNavigation = false,
    bool IsCollection = false,
    string? Obsolete = null,
    string? Summary = null,
    bool IsAttachment = false,
    bool HasBinaryTransfer = false,
    bool IsKey = false,
    bool IsSensitive = false,
    string? Capability = null,
    bool NullableReference = false,
    string? ContentType = null,
    bool IsMasked = false,
    FileLimits? File = null);

/// <summary>What a command's file property takes, as its <c>[CommandFile]</c> says.</summary>
sealed record FileLimits(long MaxBytes, EquatableArray<string> ContentTypes);

/// <summary>An enum referenced by a model, re-emitted so the client needs no server reference.</summary>
/// <summary>
/// A re-emitted enum. <see cref="Values"/> pairs positionally with <see cref="Members"/>, each the
/// invariant-culture decimal the declaration spells; <see cref="Underlying"/> is the C# keyword of
/// the integral type behind it. <see cref="FullName"/> is the model's, kept only to tell apart two
/// enums the generated code would give one name.
/// </summary>
record struct EnumInfo(
    string Name,
    string Underlying,
    bool IsFlags,
    EquatableArray<string> Members,
    EquatableArray<string> Values,
    string FullName,
    string? Summary = null,
    EquatableArray<string> Summaries = default);

enum SourceKind
{
    Entity,
    View,
    Poco,

    // A complex value type: a QueryModel is generated and it is a valid navigation target, but it is
    // not a root source, so no entry point is emitted on the ScryQuery facade.
    Complex
}
