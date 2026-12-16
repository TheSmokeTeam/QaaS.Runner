using System.Reflection;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Configurations.CustomExceptions;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.ExecutionObjects;
using QaaS.Runner.Sessions.RuntimeOverrides;
using QaaS.Runner.Sessions.Session;

namespace QaaS.Runner.Tests.BuilderTests;

[TestFixture]
public class ExecutionResourcesTests
{
    private static Runner Example() =>
        Bootstrap.New([
            "act",
            "TestData/http-get-empty-request.qaas.yaml",
            "--no-process-exit",
            "--no-env",
            "--send-logs",
            "false",
        ]);

    [TestCase(ExecutionType.Act, 1)]
    [TestCase(ExecutionType.Run, 1)]
    [TestCase(ExecutionType.Assert, 0)]
    [TestCase(ExecutionType.Template, 0)]
    public void Build_OnlyCreatesTransportsWhenSessionsCanRun(ExecutionType type, int expectedCalls)
    {
        var created = 0;
        var overrides = new InternalContext();
        overrides.SetSessionActionOverrides(
            new SessionActionOverrides
            {
                Transaction = _ =>
                {
                    created++;
                    return Mock.Of<ITransactor>();
                },
            }
        );
        using var runner = Example();
        var builder = runner
            .ExecutionBuilders.Single()
            .ExecutionType(type)
            .WithGlobalDict(overrides.InternalGlobalDict);
        using var execution = builder.Build();

        Assert.That(created, Is.EqualTo(expectedCalls));
        Assert.That(builder.Sessions!.Single().Stage, Is.Zero);
    }

    [TestCase(ExecutionType.Assert)]
    [TestCase(ExecutionType.Template)]
    public void Build_StillValidatesInactiveSessions(ExecutionType type)
    {
        using var runner = Example();
        var builder = runner.ExecutionBuilders.Single().ExecutionType(type);
        builder.Sessions!.Single().Name = "";
        Assert.Throws<InvalidConfigurationsException>(() => builder.Build());
    }

    [Test]
    public void Dispose_WithoutStartingExecution_ReleasesFactoryCreatedClient()
    {
        using var runner = Example();
        var builder = runner.ExecutionBuilders.Single();
        using var execution = builder.Build();
        var sessions = Field<IReadOnlyList<ISession>>(execution.SessionLogic, "_sessions");
        var stages = Field<Dictionary<int, Stage>>(sessions.Single(), "_stages");
        var action = stages.Values.Single().GetActions().Single();
        var client = Field<HttpClient>(Field<HttpProtocol>(action, "_transactor"), "_httpClient");
        Assert.DoesNotThrow(client.CancelPendingRequests);

        execution.Dispose();
        Assert.Throws<ObjectDisposedException>(client.CancelPendingRequests);
    }

    private sealed class BuildOnlyRunner(List<ExecutionBuilder> builders)
        : Runner(
            Mock.Of<Autofac.ILifetimeScope>(),
            builders,
            Globals.Logger,
            Mock.Of<Serilog.ILogger>()
        )
    {
        public List<Execution> BuildAll() => BuildExecutions();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void BuildSequence_FailureReleasesEarlierScopesAndKeepsTheBuildException(
        bool disposeThrows
    )
    {
        var first = new Mock<Autofac.ILifetimeScope>();
        var second = new Mock<Autofac.ILifetimeScope>();
        if (disposeThrows)
            first.Setup(item => item.Dispose()).Throws(new IOException("cleanup"));
        var error = new InvalidOperationException("last execution");
        var builders = Enumerable.Range(0, 3).Select(_ => new Mock<ExecutionBuilder>()).ToArray();
        builders[0]
            .Setup(b => b.Build())
            .Returns(new Execution(ExecutionType.Act, new InternalContext(), first.Object));
        builders[1]
            .Setup(b => b.Build())
            .Returns(new Execution(ExecutionType.Act, new InternalContext(), second.Object));
        builders[2].Setup(b => b.Build()).Throws(error);
        using var runner = new BuildOnlyRunner(builders.Select(b => b.Object).ToList());
        Assert.That(
            Assert.Throws<InvalidOperationException>(() => runner.BuildAll()),
            Is.SameAs(error)
        );
        first.Verify(item => item.Dispose(), Times.Once);
        second.Verify(item => item.Dispose(), Times.Once);
    }

    private static T Field<T>(object owner, string name) =>
        (T)(
            owner
                .GetType()
                .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(owner)
            ?? throw new InvalidOperationException($"Missing field {name}")
        );
}
