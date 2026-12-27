using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using QaaS.Framework.Configurations.ConfigurationBuilderExtensions;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.Protocols.Utils.PacketUtils;

namespace QaaS.Runner.Sessions.Tests.Actions;

[TestFixture]
public class PacketBenchTests
{
    [
        TestCase(true),
        TestCase(false),
        Explicit(
            "Requires an isolated Packet bench and QAAS_PACKET_BENCH_VARIABLES pointing to its Runner variables YAML"
        )
    ]
    public void CaptureBeforeReplay_VerifiesFilterOrUnfilteredBoundaryTiming(bool filtered)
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
            ReplayRatePacketsPerSecond = filtered ? 10 : 2,
            ReplayPacketCount = 4,
            BurstPauseMs = filtered ? 50 : 0,
        };
        var readerConfig = bench.Get<PacketReaderConfig>()! with
        {
            CaptureInterface = variables.GetValue<string>("rx")!,
            BpfFilter = filtered ? "udp dst port 49001" : null,
            CapturePacketCount = filtered ? 3 : 4,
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
            .Chunk(filtered ? 2 : 1)
            .SelectMany(burst => sender.SendChunk(burst, cancellationToken))
            .ToArray();
        var received = capture.ReadChunk(TimeSpan.FromSeconds(15), cancellationToken).ToArray();

        Assert.That(replayed, Has.Length.EqualTo(4));
        if (!filtered)
        {
            Assert.That(
                received.Select(frame => frame.Body),
                Is.EqualTo(frames.Select(frame => frame.Body))
            );
            var timestamps = received
                .Select(frame => frame.MetaData!.Packet!.TimestampUtc!.Value)
                .ToArray();
            foreach (
                var gap in timestamps.Zip(timestamps.Skip(1), (previous, current) =>
                    current - previous
                )
            )
            {
                TestContext.WriteLine($"Inter-frame gap {gap.TotalMilliseconds:F3} ms");
                Assert.That(gap, Is.GreaterThanOrEqualTo(TimeSpan.FromMilliseconds(500)));
            }
            return;
        }
        Assert.That(
            received.Select(frame => frame.Body),
            Is.EqualTo(new[] { frames[0].Body, frames[2].Body, frames[3].Body })
        );
    }
}
