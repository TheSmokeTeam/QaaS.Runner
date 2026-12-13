using System.ComponentModel.DataAnnotations;
using NUnit.Framework;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;
using QaaS.Runner.Sessions.Actions.Consumers.Builders;
using QaaS.Runner.Sessions.Actions.Publishers.Builders;
using QaaS.Runner.Sessions.ConfigurationObjects;

namespace QaaS.Runner.Sessions.Tests.Actions;

[TestFixture]
public class PacketBuilderTests
{
    [Test]
    public void Publisher_RequiresChunksForPacketTransport()
    {
        var builder = new PublisherBuilder().Configure(new PacketSenderConfig());

        var errors = builder.Validate(new ValidationContext(builder)).ToList();

        Assert.That(builder.Packet, Is.Not.Null);
        Assert.That(errors.Select(error => error.ErrorMessage), Has.Some.Contains("Chunk"));
    }

    [Test]
    public void Publisher_StoresPacketConfigurationWithChunks()
    {
        var builder = new PublisherBuilder()
            .WithChunks(new Chunks { ChunkSize = 1 })
            .Configure(new PacketSenderConfig());

        Assert.That(builder.Packet, Is.Not.Null);
        Assert.That(builder.Validate(new ValidationContext(builder)), Is.Empty);
    }

    [Test]
    public void Publisher_RejectsParallelPacketChunks()
    {
        var builder = new PublisherBuilder()
            .WithChunks(new Chunks { ChunkSize = 1 })
            .WithParallelism(2)
            .Configure(new PacketSenderConfig());

        var errors = builder.Validate(new ValidationContext(builder)).ToList();

        Assert.That(errors.Select(error => error.ErrorMessage), Has.Some.Contains("sequential"));
    }

    [Test]
    public void Consumer_StoresPacketConfigurationAsChunkReader()
    {
        var builder = new ConsumerBuilder()
            .Configure(new PacketReaderConfig { CapturePacketCount = 1 });

        Assert.That(builder.Packet, Is.Not.Null);
        Assert.That(builder.Validate(new ValidationContext(builder)), Is.Empty);
    }
}
