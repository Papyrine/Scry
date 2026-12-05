namespace Scry;

/// <summary>
/// Thrown where a command is sent while the host's <see cref="IReadOnlyPolicy"/> says the server is
/// read-only, and the command is not one the model lets through then: the message is the reason the
/// policy gave, which the caller is shown. Answered <c>409</c>, coded <see cref="ScryErrorCode.ReadOnly"/>.
/// </summary>
/// <remarks>
/// Decided before the command's own policy and before its payload is read, so nothing about the caller
/// or the command is told: only what every caller is told about the server.
/// </remarks>
public sealed class ScryReadOnlyException(string reason) :
    Exception(reason);
