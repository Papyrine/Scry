[assembly: ParallelLimiter<EightAtOnce>]

/// <summary>
/// How many tests run at once, against TUnit's default, which a machine's cores decide. A browser
/// test starts the staff app from nothing, and each page that does takes time from every other: on
/// sixteen cores one is ready in a second and eight in six, but of thirty-two many take over ten. At
/// ten a Debug build's runtime logs that it is still waiting, which shows the app's error bar and is
/// held against the test. A lower limit on the command line, which is what CI sets, still applies.
/// </summary>
public sealed class EightAtOnce :
    IParallelLimit
{
    public int Limit => 8;
}
