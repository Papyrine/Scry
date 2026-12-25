using Brindle.Cli;

// Ctrl+C stops whatever is running the way a caller leaving stops it: the stream is closed, the
// held query let go, and the tool says how far it got.
using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stopping.Cancel();
};

return await Tool.Run(args, new(Console.Out, Console.Error), stopping.Token);
