/// <summary>
/// How Scry is set up over Brindle's model. One place, called by every host that answers a query or
/// finishes a command, so that no two of them can differ on what a caller may read.
/// </summary>
static class BrindleScry
{
    // begin-snippet: brindleScryOptions
    public static void Configure(ScryOptions options)
    {
        // The catastrophe feed has no table, so its rows come from here.
        options.AddPocoSource(CatastropheFeed.Events);

        // Nor has the desk's promise for each stage, which is a rule in this code.
        options.AddPocoSource(Promise.Rows);

        // Who may read what. Every source that holds anything about a person or a claim has a policy,
        // and a policy answers a kind of caller it was not written for with no rows. Region and
        // CoverType have none: they are reference data, the same for everyone who has signed in.
        options.AddPolicy<Claim, ClaimPolicy>();
        options.AddPolicy<ClaimNote, ClaimNotePolicy>();
        options.AddPolicy<ClaimDocument, ClaimDocumentPolicy>();
        options.AddPolicy<Payment, PaymentPolicy>();
        options.AddPolicy<RepairJob, RepairJobPolicy>();
        options.AddPolicy<Party, PartyPolicy>();
        options.AddPolicy<Policyholder, PolicyholderPolicy>();
        options.AddPolicy<Policy, PolicyPolicy>();
        options.AddPolicy<StaffMember, StaffMemberPolicy>();
        options.AddPolicy<Supplier, SupplierPolicy>();
        options.AddPolicy<Delegation, DelegationPolicy>();
        options.AddPolicy<RegionWorkload, RegionWorkloadPolicy>();

        // Which values a caller may read on a row they may read. The model marks each of these
        // members [Masked]; a marked member with no policy here is refused at startup, so none is
        // shown or hidden by default.
        options.AddMaskPolicy<Claim, StaffOnly<Claim>>(_ => _.Reserve);
        options.AddMaskPolicy<Claim, FraudScoreMask>(_ => _.FraudScore);
        options.AddMaskPolicy<Claim, ClaimedAmountMask>(_ => _.ClaimedAmount);
        options.AddMaskPolicy<Policy, PolicySumsMask>(_ => _.SumInsured, _ => _.Excess);
        options.AddMaskPolicy<Policyholder, BankDetailsMask>(_ => _.BankAccount);
        options.AddMaskPolicy<Policyholder, BirthDateMask>(_ => _.DateOfBirth);
        options.AddMaskPolicy<Policyholder, NationalIdMask>(_ => _.NationalId);
        options.AddMaskPolicy<StaffMember, StaffOnly<StaffMember>>(_ => _.Login, _ => _.AuthorityLimit);

        // A document's file is fetched by its row's key and not by a query, so no row policy is
        // asked whether it may be handed over. This is, on every fetch; a source with a file and no
        // such check is refused at startup.
        options.AddAttachmentPolicy<ClaimDocument, DocumentFetchPolicy>();

        // Archived claims are hidden by the model's own query filter. A query may ask to read past it,
        // that filter and no other, and the policy decides who is answered. The same policy decides the
        // capability a screen reads to know whether to offer the archive.
        options.AllowIgnoringQueryFilters<ArchivePolicy>(ClaimsContext.ArchivedFilter);
        options.AddCapabilityPolicy<ReadArchive, ArchivePolicy>();

        // The most the app asks for at once is a hundred rows, of one part of a claim's file. Twice
        // that leaves room, and stops one request from asking for a table.
        options.MaxPageSize = 200;

        // A query asked again while nothing has been written is answered 304, with no rows: the
        // database's own change marker says whether anything has, in one cheap read.
        options.UseDeltaFreshness<ClaimsContext>();

        // begin-snippet: brindleLiveOptions
        // Live queries are off until a server says how many it will hold open. A page holds two or
        // three: the freeze, and what it is showing. The per-caller figure is far above Scry's
        // twenty because Brindle's callers are eight personas that everyone trying it shares.
        options.MaxSubscriptions = 2000;
        options.MaxSubscriptionsPerCaller = 500;

        // A node's own saves are reported by the change interceptor, by entity and at once. This
        // watches the database's change marker for every write that node did not make: the other
        // node's, the worker's, a script's. So the database is what carries a change between nodes,
        // and nothing else has to be run for it.
        options.UseDeltaChanges<ClaimsContext>();
        // end-snippet

        // begin-snippet: brindleMcpOption
        // An agent may ask what the person it works for may ask, over MCP, and may change nothing:
        // every change at Brindle is a decision somebody is answerable for.
        options.Mcp = ScryMcpAccess.Read;
        // end-snippet

        // What a cached answer belongs to: the caller. Most of what this server answers depends on who
        // asked, and an answer cached for one person must never be handed to the next to sign in.
        //
        // And whether the desk is frozen, as this node has it. Every row that says what its caller
        // may do says so from that, and a node goes on for up to a second with what it last read. An
        // answer made in that second is the old one under a marker that has already moved, and
        // without this the next to ask would be told it is still current.
        options.CacheScope = _ =>
        {
            var services = _.RequestServices;
            var frozen = services.GetRequiredService<FreezeState>().Reason(services.GetRequiredService<ClaimsContext>());
            return $"{_.User.Identity?.Name}\n{frozen}";
        };
    }
    // end-snippet
}
