using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using QaaS.Framework.Configurations.ConfigurationBuilderExtensions;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;
using QaaS.Framework.Protocols.Protocols.Packet;

namespace QaaS.Runner.Sessions.Tests.Actions;

[TestFixture]
public class PacketBenchTests
{
    [
        Test,
        Explicit(
            "Requires an isolated Packet bench and QAAS_PACKET_BENCH_VARIABLES pointing to its Runner variables YAML"
        )
    ]
    public void CaptureBeforeReplay_ReceivesOnlyMatchingFramesInOrder()
    {
        var path = Environment.GetEnvironmentVariable("QAAS_PACKET_BENCH_VARIABLES");
        Assert.That(path, Is.Not.Null.And.Not.Empty);
        var variables = new ConfigurationBuilder()
            .AddYaml(path!)
            .Build()
            .GetRequiredSection("variables");
        var bench = variables.GetRequiredSection("bench");
        var senderConfig = bench.Get<PacketSenderConfig>()! with
        {
            TransmitInterface = variables.GetValue<string>("tx")!,
            ReplayRatePacketsPerSecond = 10,
            ReplayPacketCount = 4,
            BurstPauseMs = 50,
        };
        var readerConfig = bench.Get<PacketReaderConfig>()! with
        {
            CaptureInterface = variables.GetValue<string>("rx")!,
            BpfFilter = "udp dst port 49001",
            CapturePacketCount = 3,
            CaptureDurationSeconds = 10,
        };
        Assert.That(senderConfig.TransmitInterface, Is.Not.Null.And.Not.Empty);
        Assert.That(readerConfig.CaptureInterface, Is.Not.Null.And.Not.Empty);

        var fixtures = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "Packet");
        var frames = Directory
            .GetFiles(fixtures, "*.pcap")
            .Order(StringComparer.Ordinal)
            .SelectMany(file =>
            {
                using var stream = File.OpenRead(file);
                return PacketPcapCodec.Read(stream).ToArray();
            })
            .ToArray();
        Assert.That(frames, Has.Length.EqualTo(4));

        using var sender = new PacketSenderProtocol(senderConfig, NullLogger.Instance);
        using var capture = new PacketReaderProtocol(readerConfig, NullLogger.Instance);
        var cancellationToken = TestContext.CurrentContext.CancellationToken;
        sender.Connect();
        // Connect returns only after dumpcap writes the capture header.
        capture.Connect(cancellationToken);

        var replayed = frames
            .Chunk(2)
            .SelectMany(burst => sender.SendChunk(burst, cancellationToken))
            .ToArray();
        var received = capture.ReadChunk(TimeSpan.FromSeconds(15), cancellationToken).ToArray();

        Assert.That(replayed, Has.Length.EqualTo(4));
        Assert.That(
            received.Select(frame => frame.Body),
            Is.EqualTo(new[] { frames[0].Body, frames[2].Body, frames[3].Body })
        );
    }
}
