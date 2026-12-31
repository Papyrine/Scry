/// <summary>
/// Runs each command in one transaction on the request's context: every check, the handler, and
/// each save the handler makes are kept together or not at all.
/// </summary>
// begin-snippet: brindleCommandTransaction
sealed class ClaimsTransaction(ClaimsContext data) :
    ICommandTransaction
{
    IDbContextTransaction? transaction;

    public async Task Begin(Cancel cancel) =>
        transaction = await data.Database.BeginTransactionAsync(cancel);

    public Task Commit(Cancel cancel) =>
        transaction!.CommitAsync(cancel);

    // Disposed without a commit, it undoes what was begun: a refused command, a handler that threw,
    // a caller who left.
    public ValueTask DisposeAsync() =>
        transaction?.DisposeAsync() ?? ValueTask.CompletedTask;
}
// end-snippet

static class BrindleCommands
{
    /// <summary>The handlers that run in the request, and what the policies and validators are resolved with.</summary>
    public static void AddBrindleCommands(this IServiceCollection services)
    {
        services.AddDeskClock();
        services.AddSingleton<FreezeState>();
        services.AddSingleton<FreezePolicy>();
        services.AddSingleton<PublicText>();
        services.AddScoped<LodgeClaimValidator>();

        // Only a deployment anyone can reach says how long a freeze lasts, and only there does
        // this watch for one that has outlasted it.
        services.AddHostedService<FreezeExpiry>();

        services.AddScoped<ICommandHandler<LodgeClaim, ClaimLodged>, LodgeClaimHandler>();
        services.AddScoped<ICommandHandler<AssignClaim>, AssignClaimHandler>();
        services.AddScoped<ICommandHandler<AddNote>, AddNoteHandler>();
        services.AddScoped<ICommandHandler<RecordChannel>, RecordChannelHandler>();
        services.AddScoped<ICommandHandler<SetReserve>, SetReserveHandler>();
        services.AddScoped<ICommandHandler<WithdrawClaim>, WithdrawClaimHandler>();
        services.AddScoped<ICommandHandler<ReopenClaim>, ReopenClaimHandler>();
        services.AddScoped<ICommandHandler<ProposePayment, PaymentProposed>, ProposePaymentHandler>();
        services.AddScoped<ICommandHandler<ApprovePayment>, ApprovePaymentHandler>();
        services.AddScoped<ICommandHandler<StartFreeze>, StartFreezeHandler>();
        services.AddScoped<ICommandHandler<EndFreeze>, EndFreezeHandler>();
    }

    // begin-snippet: brindleCommandOptions
    public static void UseBrindleCommands(this ScryOptions options, IConfiguration configuration)
    {
        // Commands are off until a server says how many it will have in flight. A desk of a few
        // hundred people does not have two hundred writes running at one moment; past it, a caller
        // is told to come back, and nothing about the command runs.
        options.MaxPendingCommands = 200;
        options.MaxPendingCommandsPerCaller = 10;

        // How long the server waits for the worker before it answers that a command is pending.
        options.CommandSyncWindow = configuration.GetValue("Brindle:CommandSyncWindow", TimeSpan.FromSeconds(1));

        // Who may send each command, against which rows, and why not. The model names none of
        // these: a policy is the server's, and the model is the contract.
        options.AddCommandPolicy<LodgeClaim, LodgeClaimPolicy>();
        options.AddCommandPolicy<AssignClaim, AssignClaimPolicy>();
        options.AddCommandPolicy<AddNote, AddNotePolicy>();
        options.AddCommandPolicy<RecordChannel, RecordChannelPolicy>();
        options.AddCommandPolicy<SetReserve, SetReservePolicy>();
        options.AddCommandPolicy<WithdrawClaim, WithdrawClaimPolicy>();
        options.AddCommandPolicy<ReopenClaim, ReopenClaimPolicy>();
        options.AddCommandPolicy<ProposePayment, ProposePaymentPolicy>();
        options.AddCommandPolicy<ApprovePayment, ApprovePaymentPolicy>();
        options.AddCommandPolicy<IssuePayment, IssuePaymentPolicy>();
        options.AddCommandPolicy<ScreenClaim, ScreenClaimPolicy>();
        options.AddCommandPolicy<MoveCaseload, ReassignClaimsPolicy>();
        options.AddCommandPolicy<StartFreeze, FreezePolicy>();
        options.AddCommandPolicy<EndFreeze, FreezePolicy>();

        // What a form got wrong, field by field. Asked after every policy, so somebody refused is
        // told nothing about the data.
        options.AddFluentValidator<LodgeClaim, LodgeClaimValidator>();
        options.AddFluentValidator<AssignClaim, AssignClaimValidator>();
        options.AddFluentValidator<ProposePayment, ProposePaymentValidator>();
        options.AddFluentValidator<MoveCaseload, ReassignClaimsValidator>();

        // What a desk anyone can reach will not have written on it. Each of these asks PublicText,
        // which takes everything unless Brindle:Public is set.
        options.AddFluentValidator<AddNote, AddNoteValidator>();
        options.AddFluentValidator<WithdrawClaim, WithdrawClaimValidator>();
        options.AddFluentValidator<StartFreeze, StartFreezeValidator>();

        // The month-end freeze: one switch, asked before anything else about a command.
        options.UseReadOnlyPolicy<FreezePolicy>();

        // A command is kept whole or not at all.
        options.UseCommandTransaction<ClaimsTransaction>();

        // The three that take longer than a request should go to the worker, over Wolverine. Every
        // check above still runs here first: the worker is handed only what was allowed.
        options.UseWolverineCommands(_ => _
            .For<IssuePayment>()
            .For<ScreenClaim>()
            .For<MoveCaseload>());

        // What became of each of those is kept for whoever sent it, so that they are told wherever
        // they next are: another tab, another node, after a restart.
        if (BrindleMessaging.InMemory(configuration))
        {
            options.UseCommandMailbox(configure: Mailbox);
        }
        else
        {
            // The migrator made the table. A node that could make it could also drop it.
            options.UseSqlServerCommandMailbox(
                BrindleMessaging.Connection(configuration),
                _ => _.CreateTables = false,
                Mailbox);
        }
    }

    // Scry lets one caller read their mailbox from ten places at once, which is generous for a
    // person. Brindle's callers are eight personas that everyone trying it signs in as, so one of
    // them is many people, each with a window or three.
    static void Mailbox(ScryCommandMailboxOptions mailbox) =>
        mailbox.MaxReadersPerCaller = 200;
    // end-snippet
}
