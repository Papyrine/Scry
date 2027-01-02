namespace Scry;

/// <summary>
/// Validates a command's payload with a FluentValidation validator: the rules are written as any
/// FluentValidation rules are, and each failure reaches the sender as a command error naming the
/// payload member, and the element of a list, it is about.
/// </summary>
public static class ScryFluentValidationExtensions
{
    internal const string ContextKey = "Scry.PolicyContext";

    // begin-snippet: addFluentValidator
    /// <summary>
    /// Adds a FluentValidation validator for a command, asked where an
    /// <see cref="ICommandValidator{TCommand}"/> is: after the command's policies, before anything runs.
    /// A command may have several validators of either kind, and the sender hears every error any of
    /// them found.
    /// </summary>
    /// <remarks>
    /// The validator is resolved from the request's services where it is registered there, and
    /// constructed with them otherwise, so its constructor may take what the container holds. Every rule
    /// runs, those inside a <c>RuleSet</c> included. Only a failure of <see cref="Severity.Error"/>
    /// refuses the command.
    /// </remarks>
    public static void AddFluentValidator<TCommand, TValidator>(this ScryOptions options)
        where TCommand : class
        where TValidator : class, IValidator<TCommand> =>
        options.AddCommandValidator<TCommand, FluentCommandValidator<TCommand, TValidator>>();
    // end-snippet

    /// <summary>
    /// The request a rule is validating for: its services, its database and its headers, as a command
    /// policy is handed them. For a rule that reads the database, inside <c>MustAsync</c> or
    /// <c>CustomAsync</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The validator was not run by Scry: it was called directly, as a test of it alone might.
    /// </exception>
    public static ScryPolicyContext Scry(this IValidationContext context)
    {
        if (context.RootContextData.TryGetValue(ContextKey, out var value) &&
            value is ScryPolicyContext policy)
        {
            return policy;
        }

        throw new InvalidOperationException("This validation was not started by Scry, so there is no request to read. A validator run directly is handed one with ValidationContext.RootContextData, or reads nothing that needs it.");
    }
}
