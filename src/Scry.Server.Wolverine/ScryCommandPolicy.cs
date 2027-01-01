using JasperFx;
using JasperFx.CodeGeneration;
using JasperFx.CodeGeneration.Frames;
using Wolverine.Attributes;
using Wolverine.Configuration;
using Wolverine.Middleware;
using Wolverine.Runtime.Handlers;

/// <summary>
/// Puts a try around each handler chain, so that <see cref="ScryCommandMiddleware"/> hears of one that
/// ends without reaching its handler's end.
/// </summary>
/// <remarks>
/// A policy rather than a <c>Finally</c> method on the middleware, for two things that method cannot
/// do. It is not told whether the chain threw, which is the error policy's to answer. And it covers
/// only the middleware added after its own, where this covers all of it: Wolverine applies a policy
/// after the middleware <c>AddMiddleware</c> was given, whichever was added first.
/// </remarks>
sealed class ScryCommandPolicy :
    IHandlerPolicy
{
    public void Apply(IReadOnlyList<HandlerChain> chains, GenerationRules rules, IServiceContainer container)
    {
        foreach (var chain in chains)
        {
            if (chain.MessageType == typeof(WolverineCommandCompleted))
            {
                continue;
            }

            // Wolverine adds the OnException methods of a handler's own class later, in a frame it puts
            // around everything there is by then. Made now, it is inside this one, and an exception they
            // swallow is seen to have ended the chain.
            if (HasOnException(chain))
            {
                chain.GetOrCreateTryCatchFinallyFrame();
            }

            var frame = new TryCatchFinallyFrame();
            frame.AddCatchBlock(typeof(Exception), [Call(nameof(ScryCommandMiddleware.Threw))]);
            frame.AddFinallyBlock(Call(nameof(ScryCommandMiddleware.EndedAsync)));
            chain.Middleware.Insert(0, frame);
        }
    }

    static MethodCall Call(string method) =>
        new(typeof(ScryCommandMiddleware), method);

    static bool HasOnException(HandlerChain chain) =>
        chain
            .HandlerCalls()
            .Any(call => MiddlewarePolicy
                .FilterMethods<WolverineOnExceptionAttribute>(chain, call.HandlerType.GetMethods(), MiddlewarePolicy.OnExceptionMethodNames)
                .Any());
}
