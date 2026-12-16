using System.Text.Json;
using System.Text.Json.Serialization;
using NUnit.Framework;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Runner.Sessions.Extensions;

namespace QaaS.Runner.Sessions.Tests.Extensions;

[TestFixture]
public class ByteBoundedChunksTests
{
    private static IEnumerable<(Data<object>, Data<object>)> Bodies(params object[] bodies) =>
        bodies.Select(body => (new Data<object> { Body = body }, new Data<object> { Body = body }));

    [Test]
    public void CountAndBytes_BothBoundEachChunk_WithoutChangingOrder()
    {
        var chunks = ByteBoundedChunks
            .Create(Bodies(new byte[6], new byte[4], new byte[5], new byte[2]), 2, 10)
            .ToArray();
        Assert.That(chunks.Select(x => x.Length), Is.EqualTo(new[] { 2, 2 }));
        Assert.That(
            chunks.SelectMany(x => x).Select(x => ((byte[])x.Serialized.Body!).Length),
            Is.EqualTo(new[] { 6, 4, 5, 2 })
        );
    }

    [Test]
    public void Strings_UseUtf8ByteCount_AndOversizedItemsFail()
    {
        Assert.That(
            ByteBoundedChunks.Create(Bodies("é", "é"), 10, 3).Select(x => x.Length),
            Is.EqualTo(new[] { 1, 1 })
        );
        Assert.Throws<InvalidOperationException>(() =>
            ByteBoundedChunks.Create(Bodies(new byte[4]), 10, 3).ToArray()
        );
    }

    [Test]
    public void FullCountChunk_IsReturnedBeforeAdvancingTheSource()
    {
        var first = ByteBoundedChunks.Create(Bodies(new byte[1], new byte[2]), 1, 1).First();
        Assert.That(first, Has.Length.EqualTo(1));
        Assert.That(first[0].Serialized.Body, Is.EqualTo(new byte[1]));
    }

    [TestCase(1)]
    [TestCase(256)]
    [TestCase(131072)]
    public void MixedBodies_UseDefaultJsonSizeAndIndependentByteBudgets(int size)
    {
        object body = new
        {
            Name = new string('é', size),
            Sequence = new[] { 1, 20, 300 },
            Attachment = new byte[size],
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body).LongLength;
        var input = Bodies(
            body,
            ReadOnlyMemory<byte>.Empty,
            "€",
            body,
            new Memory<byte>(new byte[4]),
            false
        );
        var chunks = ByteBoundedChunks.Create(input, 10, bytes + 3).ToArray();
        Assert.That(chunks.Select(chunk => chunk.Length), Is.EqualTo(new[] { 3, 1, 2 }));
        Assert.That(chunks[0][0].Serialized.Body, Is.SameAs(body));

        var error = Assert.Throws<InvalidOperationException>(() =>
            ByteBoundedChunks.Create(Bodies(body), 2, bytes - 1).ToArray()
        );
        Assert.That(error!.Message, Does.Contain($"({bytes} bytes)"));
    }

    [Test]
    public void JsonSize_OnlyEvaluatesOnceAndPreservesSerializationFailures()
    {
        var body = new Counter();
        var invalid = new List<object>();
        invalid.Add(invalid);
        using var entries = ByteBoundedChunks.Create(Bodies(body, invalid), 1, 200).GetEnumerator();
        Assert.That(body.Reads, Is.Zero);
        Assert.That(entries.MoveNext(), Is.True);
        Assert.That(body.Reads, Is.EqualTo(1));
        Assert.Throws<JsonException>(() => entries.MoveNext());
        Assert.That(body.Reads, Is.EqualTo(1));
        Assert.Throws<NotSupportedException>(() =>
            ByteBoundedChunks.Create(Bodies(typeof(object)), 1, 100).ToList()
        );
        Assert.That(
            ByteBoundedChunks.Create(Bodies(invalid), 1, null).Single(),
            Has.Length.EqualTo(1)
        );
    }

    private sealed class Counter
    {
        internal int Reads;
        public int Value => ++Reads;
    }

    [JsonConverter(typeof(ProgressWriter))]
    private sealed record Progress(int Count, bool Flush);

    private sealed class ProgressWriter : JsonConverter<Progress>
    {
        public override Progress Read(
            ref Utf8JsonReader reader,
            Type type,
            JsonSerializerOptions options
        ) => throw new NotSupportedException();

        public override void Write(
            Utf8JsonWriter writer,
            Progress progress,
            JsonSerializerOptions options
        )
        {
            var text = new string('x', 259);
            writer.WriteStartArray();
            for (var i = 0; i < progress.Count; i++)
            {
                writer.WriteStringValue(text);
                if (progress.Flush && i % 17 == 0)
                    writer.Flush();
                writer.WriteNumberValue(writer.BytesPending);
                writer.WriteNumberValue(writer.BytesCommitted);
            }
            writer.WriteEndArray();
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ByteBudget_ConvertersObservingWriterProgress_SeeTheDefaultBufferBoundaries(
        bool flush
    )
    {
        var item = new Progress(42, flush);
        object body = new { items = new[] { item, item, item } };
        var expected = JsonSerializer.SerializeToUtf8Bytes(body).LongLength;
        var chunks = ByteBoundedChunks.Create(Bodies(body, body), 10, expected).ToArray();
        Assert.That(chunks.Select(chunk => chunk.Length), Is.EqualTo(new[] { 1, 1 }));
        var error = Assert.Throws<InvalidOperationException>(() =>
            ByteBoundedChunks.Create(Bodies(body), 10, expected - 1).ToArray()
        );
        Assert.That(error!.Message, Does.Contain($"({expected} bytes)"));
    }

    [Test]
    public void UnconfiguredLimit_UsesCountOnlyChunks()
    {
        Assert.That(
            ByteBoundedChunks
                .Create(Bodies(new byte[10], new byte[10], new byte[10]), 2, null)
                .Select(x => x.Length),
            Is.EqualTo(new[] { 2, 1 })
        );
    }
}
