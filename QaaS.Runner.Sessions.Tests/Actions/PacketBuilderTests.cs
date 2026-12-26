using System.ComponentModel.DataAnnotations;
using NUnit.Framework;
using QaaS.Framework.Configurations;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;
using QaaS.Framework.Serialization;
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
        var publisher = Publisher();
        Assert.That(Errors(publisher), Has.Some.Contains(nameof(publisher.Chunk)));
    }

    [Test]
    public void Publisher_ValidateReportsAllIncompatibleReplaySettings()
    {
        var publisher = Publisher()
            .WithChunks(new Chunks { ChunkSize = 0 })
            .WithParallelism(2)
            .WithSerializer(new SerializeConfig { Serializer = SerializationType.Json });

        var errors = publisher.Validate(new ValidationContext(publisher));

        Assert.That(
            errors.SelectMany(error => error.MemberNames),
            Is.EquivalentTo(
                new[]
                {
                    nameof(publisher.Chunk),
                    nameof(publisher.Parallel),
                    nameof(publisher.Serialize),
                }
            )
        );
    }

    [Test]
    public void Consumer_ValidateReportsAllIncompatibleCaptureSettings()
    {
        var consumer = Consumer()
            .WithTimeout(0)
            .WithDeserializer(new DeserializeConfig { Deserializer = SerializationType.Json });

        var errors = consumer.Validate(new ValidationContext(consumer));

        Assert.That(
            errors.SelectMany(error => error.MemberNames),
            Is.EquivalentTo(new[] { nameof(consumer.TimeoutMs), nameof(consumer.Deserialize) })
        );
    }

    [TestCase(1, 1, null)]
    [TestCase(1, 2, "sequential chunk sends")]
    [TestCase(null, 1, "positive Chunk.ChunkSize")]
    [TestCase(0, 1, "positive Chunk.ChunkSize")]
    [TestCase(-1, 1, "positive Chunk.ChunkSize")]
    public void Publisher_RequiresSequentialPositiveChunks(int? size, int workers, string? error)
    {
        var publisher = Publisher()
            .WithChunks(new Chunks { ChunkSize = size })
            .WithParallelism(workers);
        Assert.That(Errors(publisher), error == null ? Is.Empty : Has.Some.Contains(error));
    }

    [Test]
    public void PacketActions_RequireRawFrames()
    {
        var publisher = Publisher()
            .WithChunks(new Chunks { ChunkSize = 1 })
            .WithSerializer(new SerializeConfig());
        var consumer = Consumer().WithDeserializer(new DeserializeConfig());
        Assert.That(Errors(publisher), Has.Some.Contains(nameof(publisher.Serialize)));
        Assert.That(Errors(consumer), Has.Some.Contains(nameof(consumer.Deserialize)));
    }

    [TestCase(3000, true)]
    [TestCase(0, false)]
    [TestCase(-1, false)]
    public void Consumer_RequiresPositiveTimeout(int timeoutMs, bool valid)
    {
        var consumer = Consumer().WithTimeout(timeoutMs);
        Assert.That(
            Errors(consumer),
            valid ? Is.Empty : Has.Some.Contains(nameof(consumer.TimeoutMs))
        );
    }

    private static PublisherBuilder Publisher() =>
        new PublisherBuilder()
            .Named("tx")
            .AddDataSource("frames")
            .Configure(
                new PacketSenderConfig
                {
                    Host = "bench",
                    Username = "qaas",
                    PrivateKeyPath = "key",
                    TransmitInterface = "eth0",
                    ReplayRatePacketsPerSecond = 10,
                }
            );

    private static ConsumerBuilder Consumer() =>
        new ConsumerBuilder()
            .Named("rx")
            .WithTimeout(3000)
            .Configure(
                new PacketReaderConfig
                {
                    Host = "bench",
                    Username = "qaas",
                    PrivateKeyPath = "key",
                    CaptureInterface = "eth1",
                    CapturePacketCount = 1,
                }
            );

    private static IEnumerable<string?> Errors(object builder)
    {
        var errors = new List<ValidationResult>();
        ValidationUtils.TryValidateObjectRecursive(builder, errors);
        return errors.Select(error => error.ErrorMessage);
    }
}
