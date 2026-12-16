using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Runner.Sessions.Extensions;
using QaaS.Runner.Sessions.Tests.Actions.Utils;

namespace QaaS.Runner.Sessions.Tests.Extensions;

[TestFixture]
public class ConnectedProtocolExecutionTests
{
    [Test]
    public void DisconnectFailure_FailsSuccessfulWork_ButDoesNotReplaceTheOriginalFailure()
    {
        var protocol = new Mock<IConnectable>();
        var log = new ActionLog();
        var flush = new TimeoutException("flush");
        protocol.Setup(x => x.Disconnect()).Throws(flush);
        Assert.Throws<TimeoutException>(() =>
            ConnectedProtocolExecution.Run(protocol.Object, () => 1, log)
        );
        Assert.That(log.Problems, Is.Empty);
        var original = new IOException("send failed");
        var observed = Assert.Throws<IOException>(() =>
            ConnectedProtocolExecution.Run<int>(protocol.Object, () => throw original, log)
        );
        Assert.That(observed, Is.SameAs(original));
        var warning = log.Problems.Single();
        Assert.That(warning.Level, Is.EqualTo(LogLevel.Warning));
        Assert.That(warning.Exception, Is.SameAs(flush));
        Assert.That(warning.Message, Does.Contain("disconnect"));
        protocol.Verify(x => x.Disconnect(), Times.Exactly(2));
    }
}
