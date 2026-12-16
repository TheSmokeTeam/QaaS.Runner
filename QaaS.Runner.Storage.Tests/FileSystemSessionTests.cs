using System.IO.Abstractions;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using QaaS.Framework.Configurations.CommonConfigurationObjects;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.CommunicationDataObjects;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Storage.ConfigurationObjects;

namespace QaaS.Runner.Storage.Tests;

[TestFixture]
public class FileSystemSessionTests
{
    private string _directory = string.Empty;

    // Run the competing write after serialization, without racing a second thread in CI.
    private sealed class WriteObserver(Action beforeWrite) : ILogger
    {
        public int Writes { get; private set; }
        public int Warnings { get; private set; }

        public bool IsEnabled(LogLevel logLevel) => true;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public void Log<TState>(
            LogLevel level,
            EventId id,
            TState state,
            Exception? error,
            Func<TState, Exception?, string> format
        )
        {
            if (level == LogLevel.Warning)
                Warnings++;
            if (
                level == LogLevel.Debug
                && format(state, error)
                    .StartsWith("Writing session data file ", StringComparison.Ordinal)
            )
            {
                Writes++;
                beforeWrite();
            }
        }
    }

    [SetUp]
    public void CreateDirectory() =>
        _directory = Directory.CreateTempSubdirectory("qaas-").FullName;

    [TearDown]
    public void Cleanup() => Directory.Delete(_directory, true);

    private FileSystemStorage Storage(Formatting format) =>
        new(
            new FilesInFileSystemConfig { Path = _directory, SearchPattern = "*.json" },
            new FileSystem(),
            format
        )
        {
            _context = Globals.Context,
        };

    private static SessionData Session(string name, object payload, int count = 1) =>
        new()
        {
            Name = name,
            UtcStartTime = DateTime.UtcNow.AddSeconds(-1),
            UtcEndTime = DateTime.UtcNow,
            Inputs =
            [
                new CommunicationData<object>
                {
                    Name = "input",
                    Data = Enumerable
                        .Repeat(
                            new DetailedData<object>
                            {
                                Body = payload,
                                Timestamp = DateTime.UtcNow,
                            },
                            count
                        )
                        .ToList(),
                },
            ],
            Outputs =
            [
                new CommunicationData<object>
                {
                    Name = "output",
                    Data = [new DetailedData<object> { Body = "Order Δ" }],
                    SerializationType = SerializationType.Json,
                },
            ],
            SessionFailures = [],
        };

    [TestCase(Formatting.None)]
    [TestCase(Formatting.Indented)]
    public void StoreAndRetrieve_UsesSdkBytesForBothFormatsAndOverwritesExistingCapture(
        Formatting format
    )
    {
        var storage = Storage(format);
        var bytes = new byte[] { 0, 1, 255 };
        var current = Session("orders/complete", bytes);
        var saved = Path.Combine(_directory, "case_7", "orders_complete.json");
        var options = new JsonSerializerOptions
        {
            WriteIndented = format == Formatting.Indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        var expected = SessionDataSerialization.SerializeSessionData(current, options);
        storage.Store([Session(current.Name!, new byte[1024])], "case/7");

        storage.Store([null, current], "case/7");

        Assert.That(File.ReadAllBytes(saved), Is.EqualTo(expected));
        var result = storage.Retrieve("case/7").Single();
        Assert.That(result.Inputs!.Single().Data.Single().Body, Is.EqualTo(bytes));
        Assert.That(result.Outputs!.Single().Data.Single().Body, Is.EqualTo("Order Δ"));
        Assert.That(
            SessionDataSerialization.SerializeSessionData(result, options),
            Is.EqualTo(expected)
        );
    }

    [Test]
    public void Store_FileCreatedAfterSerialization_LastWriterOverwritesIt()
    {
        var storage = Storage(Formatting.None);
        var path = Path.Join(_directory, "orders.json");
        var observer = new WriteObserver(() => File.WriteAllText(path, "earlier"));
        storage._context = new() { Logger = observer };
        var bytes = new byte[] { 42 };

        storage.Store([Session("orders", bytes)], null);

        Assert.That(observer.Writes, Is.EqualTo(1));
        Assert.That(Directory.GetFiles(_directory), Is.EqualTo(new[] { path }));
        Assert.That(
            storage.Retrieve(null).Single().Inputs!.Single().Data.Single().Body,
            Is.EqualTo(bytes)
        );
    }

    [Test]
    public void Store_DirectoryCreatedAtFilePath_ReportsOriginalWriteError()
    {
        var storage = Storage(Formatting.None);
        var path = Path.Join(_directory, "orders.json");
        var observer = new WriteObserver(() => Directory.CreateDirectory(path));
        storage._context = new() { Logger = observer };

        Assert.Throws<UnauthorizedAccessException>(() =>
            storage.Store([Session("orders", new byte[] { 1 })], null)
        );

        Assert.That(observer.Writes, Is.EqualTo(1));
        Assert.That(Directory.Exists(path), Is.True);
        Assert.That(Directory.GetFiles(_directory), Is.Empty);
    }

    [Test]
    public void Store_StagingCleanupFails_LogsWarningAndPreservesWriteFailure()
    {
        var storage = Storage(Formatting.None);
        var failure = new IOException("Write failed");
        var observer = new WriteObserver(() =>
        {
            // A directory in place of one staged file forces File.Delete to fail.
            var path = Directory.GetFiles(_directory, ".qaas-*.tmp").First();
            File.Delete(path);
            Directory.CreateDirectory(path);
            throw failure;
        });
        storage._context = new() { Logger = observer };
        var first = Session("orders", new byte[] { 1 });

        var actual = Assert.Throws<IOException>(() =>
            storage.Store([first, first with { Name = "returns" }], null)
        );

        Assert.That(actual, Is.SameAs(failure));
        Assert.That(observer.Warnings, Is.EqualTo(1));
        Assert.That(Directory.GetFiles(_directory), Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Store_InvalidSecondPayload_DoesNotReplaceAnyPreviousFilesOrLeaveTemporaryFiles(
        bool existing
    )
    {
        var storage = Storage(Formatting.None);
        var path = Path.Join(_directory, "a.json");
        if (existing)
            File.WriteAllText(path, "previous");
        var valid = Session("a", new byte[] { 1 });

        Assert.Throws<InvalidCastException>(() =>
            storage.Store([valid, Session("b", "not bytes")], null)
        );

        if (existing)
            Assert.That(File.ReadAllText(path), Is.EqualTo("previous"));
        Assert.That(
            Directory.GetFiles(_directory, "*", SearchOption.AllDirectories),
            Is.EqualTo(existing ? new[] { path } : Array.Empty<string>())
        );
        storage.Store([valid, valid with { Name = "b" }], null);
        Assert.That(storage.Retrieve(null), Has.Count.EqualTo(2));
    }

    [Test]
    public void Store_FileNamesCollideAfterNormalization_LeavesNoFiles()
    {
        var storage = Storage(Formatting.None);
        var original = Session("one/x", new byte[] { 1 });
        Assert.Throws<InvalidOperationException>(() =>
            storage.Store([original, original with { Name = "ONE_x" }], null)
        );
        Assert.That(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories), Is.Empty);
    }

    [TestCase("")]
    [TestCase("*")]
    public void Retrieve_WildcardIgnoresOnlyRunnerStagingFiles(string pattern)
    {
        var storage = new FileSystemStorage(
            new FilesInFileSystemConfig { Path = _directory, SearchPattern = pattern },
            new FileSystem(),
            Formatting.None
        )
        {
            _context = Globals.Context,
        };
        storage.Store([Session("orders", new byte[] { 1 })], null);
        var path = Path.Join(_directory, $".qaas-{Guid.NewGuid():N}.tmp");
        using (var stream = File.Create(path))
        {
            stream.WriteByte((byte)'{');
            Assert.That(storage.Retrieve(null).Single().Name, Is.EqualTo("orders"));
        }
        Assert.That(storage.Retrieve(null).Single().Name, Is.EqualTo("orders"));

        File.WriteAllText(Path.Join(_directory, ".qaas-orders.tmp"), "{");
        Assert.Throws<JsonException>(() => storage.Retrieve(null));
    }

    [Test]
    public void Retrieve_NullAndMalformedData_ThrowsAndReleasesFileHandle()
    {
        var storage = Storage(Formatting.None);
        var path = Path.Join(_directory, "bad.json");
        File.WriteAllText(path, "null");
        var error = Assert.Throws<ArgumentException>(() => storage.Retrieve(null));
        Assert.That(error!.Message, Does.Contain("Received null"));
        File.WriteAllText(path, "{");
        Assert.Throws<JsonException>(() => storage.Retrieve(null));
        File.WriteAllBytes(path, [0xef, 0xbb, 0xbf, (byte)'{', (byte)'}']);
        Assert.Throws<JsonException>(() => storage.Retrieve(null));
        File.Delete(path);
        Assert.That(storage.Retrieve(null), Is.Empty);
    }

    [Test]
    public void Store_ManyMessages_DoesNotAllocateAnEncodedCopyOfTheCompleteSession()
    {
        var storage = Storage(Formatting.Indented);
        var payload = new byte[65536];
        storage.Store([Session("warmup", payload)], null);
        const int count = 256;
        var data = Session("orders", payload, count);

        var before = GC.GetAllocatedBytesForCurrentThread();
        storage.Store([data], null);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(
            new FileInfo(Path.Join(_directory, "orders.json")).Length,
            Is.GreaterThan(payload.Length * count)
        );
        Assert.That(allocated, Is.LessThan(payload.Length * count));
    }

    [Test]
    public void Retrieve_ManyMessages_AllocatesPayloadsWithoutAnotherFullFileBuffer()
    {
        var storage = Storage(Formatting.Indented);
        var payload = new byte[65536];
        storage.Store([Session("orders", payload)], null);
        storage.Retrieve(null);
        const int count = 256;
        storage.Store([Session("orders", payload, count)], null);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = storage.Retrieve(null);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(result.Single().Inputs!.Single().Data, Has.Count.EqualTo(count));
        Assert.That(allocated, Is.LessThan(2 * payload.Length * count));
    }
}
