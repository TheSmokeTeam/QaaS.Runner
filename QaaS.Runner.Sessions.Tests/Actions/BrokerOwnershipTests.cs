using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Confluent.Kafka;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Protocols.ConfigurationObjects.Http;
using QaaS.Framework.Protocols.ConfigurationObjects.Kafka;
using QaaS.Framework.Protocols.ConfigurationObjects.RabbitMq;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.Extensions;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Runner.Sessions.Actions.Consumers.Builders;
using QaaS.Runner.Sessions.Actions.Publishers.Builders;
using QaaS.Runner.Sessions.Actions.Transactions.Builders;
using QaaS.Runner.Sessions.ConfigurationObjects;
using QaaS.Runner.Sessions.RuntimeOverrides;
using RabbitMQ.Client;

namespace QaaS.Runner.Sessions.Tests.Actions;

[TestFixture]
public class BrokerOwnershipTests
{
    private static InternalContext Context()
    {
        var context = new InternalContext { Logger = NullLogger.Instance };
        context.InsertValueIntoGlobalDictionary(context.GetMetaDataPath(), new MetaDataConfig());
        return context;
    }

    private static object Field(object target, string name) =>
        target
            .GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(target)!;

    private static void Replace(object target, string name, object replacement)
    {
        var field = target
            .GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        (field.GetValue(target) as IDisposable)?.Dispose();
        field.SetValue(target, replacement);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Dispose_BuilderCreatedKafkaClient_IsDisposedOnce(bool publisher)
    {
        var context = Context();
        List<ActionFailure> failures = [];
        using Sessions.Actions.Action? action = publisher
            ? new PublisherBuilder()
                .Named("pub")
                .Configure(
                    new KafkaTopicSenderConfig
                    {
                        HostNames = ["127.0.0.1:1"],
                        TopicName = "items",
                        SecurityProtocol = SecurityProtocol.Plaintext,
                    }
                )
                .Build(context, failures, "test")
            : new ConsumerBuilder()
                .Named("read")
                .WithTimeout(20)
                .Configure(
                    new KafkaTopicReaderConfig
                    {
                        HostNames = ["127.0.0.1:1"],
                        GroupId = "group",
                        TopicName = "items",
                        SecurityProtocol = SecurityProtocol.Plaintext,
                    }
                )
                .Build(context, failures, "test");
        Assert.That(failures, Is.Empty);
        Assert.That(action, Is.Not.Null);
        var transport = Field(action!, publisher ? "_sender" : "_reader");
        var producer = new Mock<IProducer<byte[]?, byte[]?>>();
        var consumer = new Mock<IConsumer<byte[]?, byte[]?>>();
        if (publisher)
            Replace(transport, "_producer", producer.Object);
        else
            Replace(transport, "_consumer", consumer.Object);

        action!.Dispose();
        action.Dispose();

        producer.Verify(client => client.Dispose(), publisher ? Times.Once() : Times.Never());
        consumer.Verify(client => client.Dispose(), publisher ? Times.Never() : Times.Once());
    }

    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(false, true)]
    public void Dispose_OnlyOwnsRabbitConnectionsFromTheFactory(bool publisher, bool injected)
    {
        var context = Context();
        var sender = new RabbitMqSenderConfig { Host = "127.0.0.1", QueueName = "items" };
        var reader = new RabbitMqReaderConfig { Host = "127.0.0.1", QueueName = "items" };
        using var supplied =
            !injected ? null
            : publisher ? new RabbitMqProtocol(sender, context.Logger)
            : new RabbitMqProtocol(reader, context.Logger);
        if (injected)
            context.SetSessionActionOverrides(
                new SessionActionOverrides
                {
                    Publisher = _ => (supplied, null),
                    Consumer = _ => (supplied, null),
                }
            );

        List<ActionFailure> failures = [];
        using Sessions.Actions.Action? action = publisher
            ? new PublisherBuilder().Named("pub").Configure(sender).Build(context, failures, "test")
            : new ConsumerBuilder()
                .Named("read")
                .WithTimeout(0)
                .Configure(reader)
                .Build(context, failures, "test");
        Assert.That(failures, Is.Empty);
        Assert.That(action, Is.Not.Null);
        var transport = Field(action!, publisher ? "_sender" : "_reader");
        var connection = new Mock<IConnection>();
        var channel = new Mock<IChannel>();
        var factory = new Mock<IConnectionFactory>();
        factory
            .Setup(client => client.CreateConnectionAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(connection.Object);
        connection
            .Setup(client =>
                client.CreateChannelAsync(
                    It.IsAny<CreateChannelOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(channel.Object);
        transport
            .GetType()
            .GetProperty("ConnectionFactory", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(transport, factory.Object);
        if (action is Sessions.Actions.Publishers.Publisher pub)
            pub.InitializeIterableSerializableSaveIterator([], []);
        action!.Act();

        action!.Dispose();
        action.Dispose();

        connection.Verify(client => client.Dispose(), injected ? Times.Never() : Times.Once());
        channel.Verify(client => client.Dispose(), injected ? Times.Never() : Times.Once());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RabbitChunks_RequirePublisherConfirmsAndAnInstalledChunkSender(bool confirms)
    {
        var builder = new PublisherBuilder()
            .Named("pub")
            .Configure(
                new RabbitMqSenderConfig
                {
                    Host = "127.0.0.1",
                    QueueName = "items",
                    PublisherConfirms = confirms,
                }
            )
            .WithChunks(new Chunks { ChunkSize = 32 });
        var errors = builder.Validate(new ValidationContext(builder)).ToArray();
        List<ActionFailure> failures = [];
        using var publisher = builder.Build(Context(), failures, "test");
        if (confirms && typeof(IChunkSender).IsAssignableFrom(typeof(RabbitMqProtocol)))
        {
            Assert.That(errors, Is.Empty);
            Assert.That(failures, Is.Empty);
            Assert.That(publisher, Is.InstanceOf<Sessions.Actions.Publishers.ChunkPublisher>());
            var sender = Field(publisher!, "_chunkSender");
            Assert.That(sender, Is.TypeOf<RabbitMqProtocol>());
            var connection = new Mock<IConnection>();
            Replace(sender, "_connection", connection.Object);
            publisher!.Dispose();
            connection.Verify(c => c.Dispose(), Times.Once);
        }
        else
        {
            Assert.That(errors, Has.Length.EqualTo(1));
            Assert.That(errors[0].MemberNames, Does.Contain("Chunk"));
            Assert.That(publisher, Is.Null);
            Assert.That(failures, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public void Dispose_BuiltButUnusedRabbitAction_DoesNotRequireAConnection()
    {
        var action = new PublisherBuilder()
            .Named("unused")
            .Configure(new RabbitMqSenderConfig { Host = "127.0.0.1", QueueName = "items" })
            .Build(Context(), [], "test");
        Assert.That(action, Is.Not.Null);
        Assert.DoesNotThrow(action!.Dispose);
    }

    [Test]
    public void Dispose_AfterRabbitConnectFails_DoesNotMaskTheFailure()
    {
        using var action = new PublisherBuilder()
            .Named("failed")
            .Configure(new RabbitMqSenderConfig { Host = "127.0.0.1", QueueName = "items" })
            .Build(Context(), [], "test");
        Assert.That(action, Is.Not.Null);
        var transport = Field(action!, "_sender");
        var factory = new Mock<IConnectionFactory>();
        var cause = new InvalidOperationException("connection failed");
        factory
            .Setup(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(cause);
        transport
            .GetType()
            .GetProperty("ConnectionFactory", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(transport, factory.Object);
        var error = Assert.Throws<InvalidOperationException>(() => action!.Act());
        Assert.That(error, Is.SameAs(cause));
        Assert.DoesNotThrow(action!.Dispose);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Transaction_OwnsOnlyTheDefaultHttpClient(bool injected)
    {
        var context = Context();
        var config = new HttpTransactorConfig
        {
            BaseAddress = "http://127.0.0.1",
            Port = 1,
            Route = "test",
        };
        using var supplied = new HttpProtocol(
            config,
            context.Logger,
            TimeSpan.FromMilliseconds(20)
        );
        if (injected)
            context.SetSessionActionOverrides(
                new SessionActionOverrides { Transaction = _ => supplied }
            );
        using var action = new TransactionBuilder()
            .Named("http")
            .WithTimeout(10)
            .Configure(config)
            .Build(context, [], "test");
        Assert.That(action, Is.Not.Null);
        var transactor = Field(action!, "_transactor");
        action!.Dispose();
        action.Dispose();
        Assert.That(Field(transactor, "_disposed"), Is.EqualTo(!injected));
        Assert.That(Field(supplied, "_disposed"), Is.False);
    }
}
