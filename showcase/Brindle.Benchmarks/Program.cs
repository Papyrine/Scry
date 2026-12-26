using System.Reflection;
using BenchmarkDotNet.Running;

// begin-snippet: brindleBenchCheck
// --check runs every benchmark once, at the smallest seed, and times nothing: it says whether each
// still runs, which is worth knowing before an hour is given to measuring them.
if (args.Contains("--check"))
{
    BenchApp.Size = SeedSize.Tests;
    foreach (var type in typeof(BenchApp).Assembly.GetTypes().Where(_ => _.GetMethods().Any(Measured)).OrderBy(_ => _.Name))
    {
        var benchmarks = Activator.CreateInstance(type)!;

        // The first value of each parameter: enough to run the method.
        foreach (var property in type.GetProperties())
        {
            if (property.GetCustomAttribute<ParamsAttribute>() is { } values)
            {
                property.SetValue(benchmarks, values.Values[0]);
            }
        }

        await Call(type.GetMethods().Single(_ => _.GetCustomAttribute<GlobalSetupAttribute>() is not null));
        foreach (var method in type.GetMethods().Where(Measured))
        {
            await Call(method);
            Console.WriteLine($"ran {type.Name}.{method.Name}");
        }

        await Call(type.GetMethods().Single(_ => _.GetCustomAttribute<GlobalCleanupAttribute>() is not null));

        async Task Call(MethodInfo method)
        {
            switch (method.Invoke(benchmarks, null))
            {
                case Task task:
                    await task;
                    break;
                case ValueTask task:
                    await task;
                    break;
            }
        }
    }

    return;

    static bool Measured(MethodInfo method) =>
        method.GetCustomAttribute<BenchmarkAttribute>() is not null;
}
// end-snippet

// --seed makes the large database and stops: minutes of work the first time, and nothing after.
if (args.Contains("--seed"))
{
    await using var seeded = await BenchApp.Start();
    Console.WriteLine($"seeded {await seeded.Claims()} claims");
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(BenchApp).Assembly).Run(args);
