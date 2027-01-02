/// <summary>
/// How a failure the server raised becomes the <see cref="ScryErrorCode"/> it is reported as. Shared
/// by the HTTP endpoints and the batch, which answer the same failures in different envelopes and
/// must code them identically — a rejected entry says exactly what the same query sent alone would.
/// </summary>
static class ErrorCodes
{
    /// <summary>
    /// A stale client's rejection is reported as that rather than as the ordinary validation failure
    /// it also is: what the client does about it — regenerate, or reload — is the same whichever rule
    /// it tripped, and the status still says it was a rejection.
    /// </summary>
    /// <remarks>
    /// A payload that broke the command's own rules is reported as that first: the remedy is what the
    /// errors say, which a person can act on whatever generated the client.
    /// </remarks>
    public static ScryErrorCode Classify(ScryValidationException exception)
    {
        if (exception.Errors is not null)
        {
            return ScryErrorCode.InvalidPayload;
        }

        if (exception.StaleClient)
        {
            return ScryErrorCode.StaleClient;
        }

        // After the stamp: a cursor a drifted client holds may be refused because the model moved,
        // and reloading is then the remedy, with the first page read again as part of it.
        if (exception.InvalidCursor)
        {
            return ScryErrorCode.InvalidCursor;
        }

        // After the stamp too: a client whose release was dropped from the list is told to reload.
        if (exception.Unlisted)
        {
            return ScryErrorCode.UnlistedQuery;
        }

        return ScryErrorCode.Validation;
    }

    /// <summary>
    /// The same attribution for an execution failure, where there is no rejection to classify: a
    /// drifted client faulting the server is far more likely stale than the server broken, and saying
    /// so is what lets the client prompt a reload rather than present an unexplained server error.
    /// </summary>
    public static ScryErrorCode Failed(bool drifted)
    {
        if (drifted)
        {
            return ScryErrorCode.StaleClient;
        }

        return ScryErrorCode.ExecutionFailed;
    }
}
