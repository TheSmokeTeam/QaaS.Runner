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
    public void PacketSettings_CloneUpdateAndResetIndependently()
    {
        var publisher = new PublisherBuilder()
            .WithChunks(new Chunks { ChunkSize = 2 })
            .Configure(new PacketSenderConfig { ReplayPacketCount = 7 });
        var updated = publisher.Clone().UpdateConfiguration(new { ReplayPacketCount = 3 });
        Assert.That(updated.Packet!.ReplayPacketCount, Is.EqualTo(3));
        Assert.That(publisher.Packet!.ReplayPacketCount, Is.EqualTo(7));
        updated.Configure(
            new QaaS.Framework.Protocols.ConfigurationObjects.RabbitMq.RabbitMqSenderConfig()
        );
        Assert.That(updated.Packet, Is.Null);
        var consumer = new ConsumerBuilder().Configure(
            new PacketReaderConfig { CapturePacketCount = 2 }
        );
        var copy = consumer.Clone().UpdateConfiguration(new { BpfFilter = "udp" });
        Assert.That(copy.Packet!.CapturePacketCount, Is.EqualTo(2));
        Assert.That(copy.Packet.BpfFilter, Is.EqualTo("udp"));
        Assert.That(consumer.Packet!.BpfFilter, Is.Null);
        copy.Configure(
            new QaaS.Framework.Protocols.ConfigurationObjects.RabbitMq.RabbitMqReaderConfig()
        );
        Assert.That(copy.Packet, Is.Null);
    }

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

    [TestCase(0)]
    [TestCase(-1)]
    public void Consumer_RejectsNonPositivePacketTimeout(int timeoutMs)
    {
        var builder = new ConsumerBuilder()
            .WithTimeout(timeoutMs)
            .Configure(new PacketReaderConfig { CapturePacketCount = 1 });

        var errors = builder.Validate(new ValidationContext(builder));

        Assert.That(
            errors.SelectMany(error => error.MemberNames),
            Does.Contain(nameof(builder.TimeoutMs))
        );
    }

    [Test]
    public void Consumer_StoresPacketConfigurationAsChunkReader()
    {
        var builder = new ConsumerBuilder()
            .WithTimeout(3000)
            .Configure(new PacketReaderConfig { CapturePacketCount = 1 });

        Assert.That(builder.Packet, Is.Not.Null);
        Assert.That(builder.Validate(new ValidationContext(builder)), Is.Empty);
    }
}
