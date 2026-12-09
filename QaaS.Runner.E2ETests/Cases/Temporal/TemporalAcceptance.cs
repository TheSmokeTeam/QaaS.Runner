using Amazon.S3;
using QaaS.Runner.E2ETests.Assertions;
using QaaS.Runner.E2ETests.Generators;
using Temporalio.Activities;
using Temporalio.Client;
using Temporalio.Converters;
using Temporalio.Extensions.Aws.S3Driver;
using Temporalio.Extensions.Aws.S3Driver.AwsSdk;
using Temporalio.Worker;
using Process = System.Diagnostics.Process;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace QaaS.Runner.E2ETests.Cases.Temporal;

internal sealed class TemporalAcceptance
{
    internal const string Target = "127.0.0.1:18628";
    internal const string Queue = "qaas-native";
    internal const string Bucket = "qaas-acceptance";
    internal const string S3Url = "http://127.0.0.1:18629";

    private int smallCalls;
    private readonly TemporalFailureCases failures = new();

    [Activity("Echo")]
    public async Task<string> Echo(string input)
    {
        if (input == TemporalInputs.Small)
        {
            var expectedIndex = Interlocked.Increment(ref smallCalls) * 2 - 1;
            var output = TemporalInputs
                .RunningSessions.GetSessionByName("TemporalRoundTrip")
                .Outputs!.Single(action => action.Name == "echo")
                .Queue;
            // Release the small call only after Runner records this iteration's large result.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!output.Any(item => item?.MetaData?.IoMatchIndex == expectedIndex))
                await Task.Delay(10, deadline.Token);
        }
        return "dotnet:" + input;
    }

    internal static async Task RunAsync()
    {
        using var s3 = new AmazonS3Client(
            "test",
            "test",
            new AmazonS3Config
            {
                ServiceURL = S3Url,
                AuthenticationRegion = "us-east-1",
                ForcePathStyle = true,
            }
        );
        await s3.PutBucketAsync(Bucket);
        var storage = new S3StorageDriver(new AwsSdkS3StorageDriverClient(s3), Bucket);
        var client = await TemporalClient.ConnectAsync(
            new(Target)
            {
                DataConverter = DataConverter.Default with
                {
                    ExternalStorage = new ExternalStorage(storage),
                },
            }
        );
        var activities = new TemporalAcceptance();
        using var worker = new TemporalWorker(
            client,
            new TemporalWorkerOptions(Queue)
                .AddActivity(activities.Echo)
                .AddActivity(activities.failures.Interrupted)
        );
        var timer = Stopwatch.StartNew();
        await worker.ExecuteAsync(async () =>
        {
            await activities.failures.VerifyAsync(client, s3);
            timer.Restart();
            var yaml = Path.Combine(
                AppContext.BaseDirectory,
                "Cases",
                "Temporal",
                "transaction.qaas.yaml"
            );
            using var runner = Bootstrap.New([
                "run",
                yaml,
                "--no-env",
                "--no-process-exit",
                "--send-logs",
                "false",
            ]);
            var code = await Task.Run(runner.RunAndGetExitCode);
            if (code != 0 || !TemporalEchoAssertion.Verified)
                throw new InvalidOperationException(
                    $"Temporal round-trip assertion failed (Runner exit {code})."
                );
            var objects = await s3.ListObjectsV2Async(new() { BucketName = Bucket });
            var sizes = objects.S3Objects.Select(item => item.Size).Distinct().Order().ToArray();
            if (
                sizes.Length != 2
                || sizes[0] < TemporalInputs.Large.Length
                || sizes[1] - sizes[0] != "dotnet:".Length
            )
                throw new InvalidOperationException(
                    $"Expected only the distinct large input and result sizes. Found {string.Join(", ", sizes)}."
                );
            Console.WriteLine(
                $"Matched four activities with parallelism 2 in {timer.Elapsed}. Large result length {7 + TemporalInputs.Large.Length}. Process peak working set {Process.GetCurrentProcess().PeakWorkingSet64} bytes."
            );
        });
    }
}
