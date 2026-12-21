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

    [TestCase(1, 1, true)]
    [TestCase(1, 2, false)]
    [TestCase(0, 1, false)]
    [TestCase(-1, 1, false)]
    public void Publisher_RequiresSequentialPositiveChunks(int size, int workers, bool valid)
    {
        var publisher = Publisher()
            .WithChunks(new Chunks { ChunkSize = size })
            .WithParallelism(workers);
        Assert.That(
            Errors(publisher),
            valid ? Is.Empty : Has.Some.Contains(nameof(publisher.Packet))
        );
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
                    HostKeySha256 = "SHA256:" + new string('a', 43),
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
                    HostKeySha256 = "SHA256:" + new string('a', 43),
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
