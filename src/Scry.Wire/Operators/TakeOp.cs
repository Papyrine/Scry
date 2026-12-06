namespace Scry;

/// <summary>Takes at most a number of elements. A count above the server's page-size limit is refused.</summary>
public sealed record TakeOp(int Count) :
    QueryOp;