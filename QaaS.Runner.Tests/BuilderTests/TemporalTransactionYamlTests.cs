using Moq;
using NUnit.Framework;
using QaaS.Framework.Protocols.ConfigurationObjects.Temporal;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Runner.Sessions.RuntimeOverrides;

namespace QaaS.Runner.Tests.BuilderTests;

[TestFixture]
public class TemporalTransactionYamlTests
{
    [Test]
    public void Build_NativeTemporalYaml_RequiresNoLiveServer()
    {
        using var runner = Bootstrap.New([
            "act",
            "TestData/temporal-activity.qaas.yaml",
            "--no-process-exit",
            "--no-env",
            "--send-logs",
            "false",
        ]);
        TemporalTransactorConfig? selectedProtocol = null;
        var context = new InternalContext
        {
            InternalGlobalDict = new Dictionary<string, object?>(),
        };
        context.SetSessionActionOverrides(
            new SessionActionOverrides
            {
                Transaction = request =>
                {
                    selectedProtocol = request.Configuration as TemporalTransactorConfig;
                    return Mock.Of<ITransactor>();
                },
            }
        );
        var builder = runner.ExecutionBuilders.Single();
        builder.WithGlobalDict(context.InternalGlobalDict);
        using var execution = builder.Build();
        Assert.That(selectedProtocol?.TaskQueue, Is.EqualTo("qaas-native"));
        Assert.That(selectedProtocol?.ActivityName, Is.EqualTo("Echo"));
        Assert.That(selectedProtocol?.ScheduleToCloseTimeoutMs, Is.EqualTo(30000));
        Assert.That(selectedProtocol?.TargetHost, Is.EqualTo("localhost:7233"));
        Assert.That(selectedProtocol?.Namespace, Is.EqualTo("default"));
        Assert.That(selectedProtocol?.Tls, Is.True);
        Assert.That(selectedProtocol?.ConfigurationDataSource, Is.EqualTo("settings"));
        var certificates = selectedProtocol?.TlsCertificates;
        Assert.That(certificates?.ServerRootCaPath, Is.EqualTo("/run/temporal/ca.pem"));
        Assert.That(certificates?.ClientCertificatePath, Is.EqualTo("/run/temporal/client.pem"));
        Assert.That(certificates?.ClientPrivateKeyPath, Is.EqualTo("/run/temporal/client.key"));
        Assert.That(selectedProtocol?.S3?.Region, Is.EqualTo("custom-signing-scope"));
        Assert.That(selectedProtocol?.S3?.StorageBucket, Is.EqualTo("temporal-test"));
    }
}
