using System.Reflection;
using NUnit.Framework;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Actions.Publishers;
using QaaS.Runner.Sessions.Extensions;

namespace QaaS.Runner.Sessions.Tests.Actions.Publisher;

[TestFixture]
public class ControlledChunkPublisherTests
{
    [Test]
    public void ControlledSenderMayStopAfterPartialChunkWithoutReportingTransportFailure()
    {
        var sender = new StopAfterFirstItemSender();
        var publisher = new ChunkPublisher(
            "packet-publisher",
            sender,
            0,
            new DataFilter { Body = true },
            null,
            null,
            2,
            false,
            1,
            0,
            SerializationType.Binary,
            [],
            [],
            Globals.Logger);
        var data = new[]
        {
            new Data<object> { Body = "first" },
            new Data<object> { Body = "second" }
        };
        typeof(ChunkPublisher)
            .GetField("IterableSerializableSaveIterator", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(publisher, new IterableSerializableDataIterator(data, null));

        var result = publisher.Act();

        Assert.That(result.Input, Has.Count.EqualTo(1));
        Assert.That(sender.SendCalls, Is.EqualTo(1));
    }

    private sealed class StopAfterFirstItemSender : IControlledChunkSender
    {
        public int SendCalls { get; private set; }

        public void Connect() { }

        public void Disconnect() { }

        public SerializationType? GetSerializationType() => SerializationType.Binary;

        public IEnumerable<DetailedData<object>> SendChunk(IEnumerable<Data<object>> chunkDataToSend) =>
            SendChunkWithControl(chunkDataToSend).SentData;

        public ControlledChunkSendResult SendChunkWithControl(IEnumerable<Data<object>> chunkDataToSend)
        {
            SendCalls++;
            var item = chunkDataToSend.First();
            return new ControlledChunkSendResult(
                [new DetailedData<object> { Body = item.Body, MetaData = item.MetaData }],
                true);
        }
    }
}
