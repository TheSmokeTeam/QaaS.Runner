using System.Collections.Immutable;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Configurations.CustomExceptions;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.Protocols.Utils.PacketUtils;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.ExecutionObjects;
using QaaS.Framework.SDK.Hooks.Assertion;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Runner.Assertions.AssertionObjects;
using QaaS.Runner.Sessions.RuntimeOverrides;

namespace QaaS.Runner.Tests.BuilderTests;

[TestFixture]
public class PacketYamlTests
{
    private const string Scenario = "TestData/Packet/packet.qaas.yaml";
    private const string Variables = "TestData/Packet/packet.example.yaml";

    private static Runner OpenScenario(string path, string command = "act") =>
        Bootstrap.New([
            command,
            path,
            "-w",
            Variables,
            "--no-process-exit",
            "--no-env",
            "--send-logs",
            "false",
        ]);

    [TestCase("ChunkSize: 2", "ChunkSize: 2\n        Parallel: { Parallelism: 0 }", "Parallelism")]
    [TestCase("TimeoutMs: 15000", "", "TimeoutMs")]
    [TestCase(
        "ReplayRatePacketsPerSecond: 10",
        "ReplayRatePacketsPerSecond: 0",
        "ReplayRatePacketsPerSecond"
    )]
    [TestCase("CapturePacketCount: 3", "CapturePacketCount: 0", "CapturePacketCount")]
    public void Build_RejectsInvalidConfigurationBeforeExecution(
        string original,
        string invalid,
        string property
    )
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.qaas.yaml");
        try
        {
            File.WriteAllText(
                path,
                File.ReadAllText(Scenario).Replace(original, invalid, StringComparison.Ordinal)
            );
            using var runner = OpenScenario(path);
            var error = Assert.Throws<InvalidConfigurationsException>(() =>
                runner.ExecutionBuilders.Single().Build()
            );
            Assert.That(error!.Message, Does.Contain(property));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void Build_AcceptsStandardActionOptionsForPacket()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.qaas.yaml");
        try
        {
            var yaml = File.ReadAllText(Scenario)
                .Replace(
                    "ChunkSize: 2",
                    "ChunkSize: 2\n        Parallel: { Parallelism: 2 }\n        Serialize: { Serializer: Json }",
                    StringComparison.Ordinal
                )
                .Replace(
                    "TimeoutMs: 15000",
                    "TimeoutMs: 15000\n        Deserialize: { Deserializer: Json }",
                    StringComparison.Ordinal
                );
            File.WriteAllText(path, yaml);
            using var runner = OpenScenario(path);
            using var execution = runner.ExecutionBuilders.Single().Build();
            Assert.That(execution, Is.Not.Null);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void Scenario_BindsBothActionsAndRoundTripsRealGeneratorOutput()
    {
        using var runner = OpenScenario(Scenario, "run");
        var context = new InternalContext
        {
            InternalGlobalDict = new Dictionary<string, object?>(),
        };
        var sender = new Mock<IChunkSender>();
        var reader = new Mock<IChunkReader>();
        var chunks = new List<int>();
        sender
            .Setup(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
            .Returns(
                (IEnumerable<Data<object>> frames) =>
                {
                    var sent = frames
                        .Select(frame => frame.CloneDetailed(DateTime.UnixEpoch))
                        .ToArray();
                    chunks.Add(sent.Length);
                    return sent;
                }
            );
        reader.Setup(r => r.ReadChunk(TimeSpan.FromSeconds(15))).Returns(MatchingFrames);
        PacketSenderConfig? tx = null;
        PacketReaderConfig? rx = null;
        context.SetSessionActionOverrides(
            new SessionActionOverrides
            {
                Publisher = request =>
                {
                    tx = (PacketSenderConfig)request.Configuration;
                    return (null, sender.Object);
                },
                Consumer = request =>
                {
                    rx = (PacketReaderConfig)request.Configuration;
                    return (null, reader.Object);
                },
            }
        );
        var builder = runner.ExecutionBuilders.Single();
        builder.WithGlobalDict(context.InternalGlobalDict);
        using var execution = builder.Build();
        Assert.That(tx?.TransmitInterface, Is.EqualTo("enp1s0"));
        Assert.That(tx?.ReplayRatePacketsPerSecond, Is.EqualTo(10));
        Assert.That(tx?.TcpreplayPath, Is.EqualTo("tcpreplay"));
        Assert.That(rx?.CaptureInterface, Is.EqualTo("enp2s0"));
        Assert.That(rx?.BpfFilter, Is.EqualTo("udp dst port 49001"));
        Assert.That(rx?.DumpcapPath, Is.EqualTo("dumpcap"));
        var data = execution.DataSourceLogic.Run(new ExecutionData());
        execution.SessionLogic.Run(data);
        var session = data.SessionDatas.Single()!;
        Assert.That(session.SessionFailures.Select(failure => failure.Reason.Message), Is.Empty);
        Assert.That(chunks, Is.EqualTo(new[] { 2, 2 }));
        var stored = SessionDataSerialization.DeserializeSessionData(
            SessionDataSerialization.SerializeSessionData(session)
        );
        var assertion = new PacketRoundTripAssertion();
        Assert.That(
            assertion.Assert([stored], data.DataSources.ToImmutableList()),
            Is.True,
            assertion.AssertionMessage
        );
        data.SessionDatas[0] = stored;
        execution.AssertionLogic.Run(data);
        Assert.That(
            data.AssertionResults.Cast<AssertionResult>().Single().AssertionStatus,
            Is.EqualTo(AssertionStatus.Passed)
        );
    }

    // The local fixture stands in for dumpcap only. It is independent of the publisher's send order.
    private static IEnumerable<DetailedData<object>> MatchingFrames()
    {
        long index = 0;
        foreach (
            var file in Directory
                .GetFiles("TestData/Packet", "*.pcap")
                .Order(StringComparer.Ordinal)
        )
        {
            using var stream = File.OpenRead(file);
            foreach (var frame in PacketPcapCodec.Read(stream))
            {
                var packet = frame.MetaData!.Packet!;
                if (packet.ProtocolMetadata!["l4.dst_port"] != "49001")
                    continue;
                yield return frame with
                {
                    MetaData = frame.MetaData with
                    {
                        Packet = packet with { SequenceIndex = index++ },
                    },
                };
            }
        }
    }

    [Test]
    public void Build_ResolvesTwoInstancesOfTheSameHookWithSeparateSelections()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.qaas.yaml");
        try
        {
            var yaml = File.ReadAllText(Scenario)
                .Replace(
                    "Sessions:",
                    """
                      - Name: Second
                        Generator: FromPcap
                        DataSourceNames: [Captures]
                        GeneratorConfiguration:
                          Skip: 1
                          Count: 1

                    Sessions:
                    """,
                    StringComparison.Ordinal
                );
            File.WriteAllText(path, yaml);
            using var runner = OpenScenario(path);
            using var execution = runner.ExecutionBuilders.Single().Build();
            var sources = execution.DataSourceLogic.Run(new ExecutionData()).DataSources;
            var first = sources.Single(s => s.Name == "Frames");
            var second = sources.Single(s => s.Name == "Second");
            Assert.That(first.Generator, Is.Not.SameAs(second.Generator));
            Assert.That(first.Retrieve([]).Count(), Is.EqualTo(4));
            Assert.That(((byte[])second.Retrieve([]).Single().Body!)[^1], Is.EqualTo(1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestCase(5, 2, 0)]
    [TestCase(6, 3, 1)]
    public void Publisher_UsesSourceCountAndRejectsAShortTransportConfirmation(
        int selected,
        int lastChunk,
        int failures
    )
    {
        var directory = Directory.CreateTempSubdirectory("qaas-pcap-");
        try
        {
            for (var i = 0; i < 3; i++)
                File.Copy("TestData/Packet/01.pcap", Path.Combine(directory.FullName, $"{i}.pcap"));

            var path = Path.Combine(directory.FullName, "test.qaas.yaml");
            var yaml = File.ReadAllText(Scenario)
                .Split("    Consumers:", StringSplitOptions.None)[0]
                .Replace(
                    "Path: TestData/Packet",
                    $"Path: '{directory.FullName}'",
                    StringComparison.Ordinal
                )
                .Replace("      Count: 4", $"      Count: {selected}", StringComparison.Ordinal)
                .Replace("ChunkSize: 2", "ChunkSize: 3", StringComparison.Ordinal)
                .Replace("ReplayPacketCount: 4", "ReplayPacketCount: 5", StringComparison.Ordinal);
            File.WriteAllText(path, yaml);
            using var runner = OpenScenario(path);
            var context = new InternalContext
            {
                InternalGlobalDict = new Dictionary<string, object?>(),
            };
            var sender = new Mock<IChunkSender>();
            var requested = new List<int>();
            var remaining = 0;
            sender
                .Setup(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
                .Returns(
                    (IEnumerable<Data<object>> items) =>
                    {
                        var chunk = items.ToArray();
                        requested.Add(chunk.Length);
                        var sent = chunk
                            .Take(remaining)
                            .Select(item => item.CloneDetailed())
                            .ToArray();
                        remaining -= sent.Length;
                        return sent;
                    }
                );
            context.SetSessionActionOverrides(
                new SessionActionOverrides
                {
                    Publisher = request =>
                    {
                        remaining = ((PacketSenderConfig)request.Configuration)
                            .ReplayPacketCount!
                            .Value;
                        return (null, sender.Object);
                    },
                }
            );
            var builder = runner.ExecutionBuilders.Single();
            builder.WithGlobalDict(context.InternalGlobalDict);
            using var execution = builder.Build();
            var data = execution.DataSourceLogic.Run(new ExecutionData());
            var result = execution.SessionLogic.Run(data).SessionDatas.Single()!;
            Assert.That(requested, Is.EqualTo(new[] { 3, lastChunk }));
            Assert.That(result.SessionFailures, Has.Count.EqualTo(failures));
            if (failures == 0)
                Assert.That(
                    result
                        .Inputs!.Single()
                        .Data.Select(item => item.MetaData!.Packet!.SequenceIndex),
                    Is.EqualTo(new long[] { 0, 1, 2, 3, 4 })
                );
            else
                Assert.That(
                    result.SessionFailures.Single().Reason.Message,
                    Does.Contain("received 2 responses")
                );
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
