using System;
using System.Collections.Immutable;
using Moq;
using NUnit.Framework;
using QaaS.Framework.SDK.Hooks.Assertion;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Runner.Assertions.AssertionObjects;

namespace QaaS.Runner.Assertions.Tests;

[TestFixture]
public class AssertionSelectionTests
{
    [Test]
    public void Nullable_history_and_repeated_names_preserve_all_distinct_results()
    {
        var first = new SessionData { Name = "a", SessionFailures = [] };
        var second = new SessionData { Name = "a", SessionFailures = [] };
        var upper = new SessionData { Name = "A", SessionFailures = [] };
        var other = new SessionData { Name = "b", SessionFailures = [] };
        var assertion = new Assertion
        {
            AssertionHook = Mock.Of<IAssertion>(),
            _sessionNames = ["b", "a", "b", "A", "a"],
            _sessionPatterns = ["^A$"],
        };
        assertion.Execute(
            ImmutableList.Create<SessionData?>(first, null, second, upper, other, first),
            null
        );
        Assert.That(assertion.SessionDataList, Is.EqualTo(new[] { upper, other, first, second }));
    }

    [Test]
    public void Missing_session_throws_before_running_the_assertion()
    {
        var hook = new Mock<IAssertion>(MockBehavior.Strict);
        var assertion = new Assertion
        {
            AssertionHook = hook.Object,
            _sessionNames = ["a", "a", "a", "A", "a"],
        };
        var error = Assert.Throws<ArgumentException>(() =>
            assertion.Execute(
                ImmutableList.Create<SessionData?>(new SessionData { Name = "a" }),
                null
            )
        );
        Assert.That(error!.Message, Is.EqualTo("Item A not found in SessionData List"));
        hook.VerifyNoOtherCalls();
    }
}
