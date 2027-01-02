using NServiceBus.ClaimCheck;
using System.Security.Cryptography;

/// <summary>
/// A command whose bytes are larger than the queue takes, with NServiceBus's own claim check keeping them
/// apart from the message. Nothing of it is Scry's: what is pinned is that a command is sent as the object
/// it was bound into, which is what the claim check reads a property off.
/// </summary>
public partial class NServiceBusCommandTests
{
    const string claimCheckWorkerName = "ScryTests.ClaimCheckWorker";

    // More than the learning transport puts in a message, which is 64 KB.
    static byte[] photo = RandomNumberGenerator.GetBytes(200_000);

    [Test]
    public async Task BytesTooLargeForTheQueueAreKeptApartFromTheMessage()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"scry-claims-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            await using var carried = await Worker.Start(storage, claimCheckWorkerName, _ => KeepBytesApart(_, folder));
            await using var server = await Server.Start("ScryTests.CommandsClaimCheck", storage, configure: _ => KeepBytesApart(_, folder));

            var receipts = await server.Send("StorePhoto", new {photo});

            var final = receipts.Last();
            using (Assert.Multiple())
            {
                await Assert.That(final.Status).IsEqualTo(CommandStatus.Completed);
                await Assert.That(final.Result!.Value.GetProperty("hash").GetString()).IsEqualTo(Convert.ToHexString(SHA256.HashData(photo)));

                // And nothing takes them away again, which is what the docs say of it.
                await Assert.That(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count()).IsEqualTo(1);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // The same command without it, and then with few enough bytes for the queue, so that the test above is
    // seen to be about the claim check. Nobody handles the second, so it is pending and not failed.
    [Test]
    public async Task BytesTooLargeForTheQueueAreRefusedByItOtherwise()
    {
        await using var server = await Server.Start("ScryTests.CommandsTooLarge", storage, window: TimeSpan.Zero);

        var refused = await server.Send("StorePhoto", new {photo});
        var taken = await server.First("StorePhoto", new {photo = photo[..1000]});

        using (Assert.Multiple())
        {
            await Assert.That(refused.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Failed]);
            await Assert.That(taken.Status).IsEqualTo(CommandStatus.Pending);
        }
    }

    // begin-snippet: nServiceBusClaimCheck
    static void KeepBytesApart(EndpointConfiguration endpoint, string folder)
    {
        endpoint
            .UseClaimCheck<FileShareClaimCheck, SystemJsonClaimCheckSerializer>()
            .BasePath(folder);
        endpoint
            .Conventions()
            .DefiningClaimCheckPropertiesAs(_ => _.PropertyType == typeof(byte[]));
    }
    // end-snippet
}

/// <summary>A command carrying bytes inside it, as base64, rather than a file after it.</summary>
[Command(Result = typeof(PhotoStored))]
public sealed class StorePhoto :
    ICommand
{
    public byte[] Photo { get; set; } = [];
}

public sealed class PhotoStored
{
    public string Hash { get; set; } = "";
}

public sealed class StorePhotoHandler :
    IHandleMessages<StorePhoto>
{
    public Task Handle(StorePhoto message, IMessageHandlerContext context)
    {
        context.SetScryResult(
            new PhotoStored
            {
                Hash = Convert.ToHexString(SHA256.HashData(message.Photo))
            });
        return Task.CompletedTask;
    }
}
