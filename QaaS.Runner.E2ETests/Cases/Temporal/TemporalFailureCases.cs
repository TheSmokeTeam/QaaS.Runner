using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging.Abstractions;
using QaaS.Framework.Protocols.ConfigurationObjects.Temporal;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.Protocols.Protocols.Factories;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Runner.E2ETests.Assertions;
using QaaS.Runner.E2ETests.Generators;
using Temporalio.Activities;
using Temporalio.Client;
using Temporalio.Converters;
using Temporalio.Exceptions;
using Temporalio.Extensions.Aws.S3Driver;
using Temporalio.Extensions.Aws.S3Driver.AwsSdk;
using Temporalio.Worker;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace QaaS.Runner.E2ETests.Cases.Temporal;

internal sealed class TemporalFailureCases
{
    private TaskCompletionSource<string> accepted = Signal<string>();
    private TaskCompletionSource<bool> release = Signal<bool>();
    private bool rejectInterrupted;

    private static TaskCompletionSource<T> Signal<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Activity("Interrupted")]
    public async Task<string> Interrupted(string input)
    {
        if (rejectInterrupted)
            throw new ApplicationFailureException("private worker message", nonRetryable: true);
        accepted.TrySetResult(ActivityExecutionContext.Current.Info.ActivityId);
        await release.Task.WaitAsync(TimeSpan.FromSeconds(25));
        return "completed:" + input;
    }

    [Activity("MissingResult")]
    public static string MissingResult(string input) => TemporalInputs.Large;

    internal async Task VerifyAsync(ITemporalClient client, IAmazonS3 s3)
    {
        await VerifyLocalWaitAsync(client);
        accepted = Signal<string>();
        release = Signal<bool>();
        await VerifyProcessShutdownAsync(client);
        rejectInterrupted = true;
        var yaml = Path.Combine(
            AppContext.BaseDirectory,
            "Cases",
            "Temporal",
            "interrupted.qaas.yaml"
        );
        using var runner = Bootstrap.New([
            "run",
            yaml,
            "--no-env",
            "--no-process-exit",
            "--send-logs",
            "false",
        ]);
        var exit = await Task.Run(runner.RunAndGetExitCode);
        var reported = TemporalEchoAssertion.ReportedFailure;
        if (
            exit != 1
            || reported == null
            || !reported.Contains("remote activity application failure")
            || !reported.Contains("ActivityId=")
            || !reported.Contains("RunId=")
            || reported.Contains("private worker message")
        )
            throw new InvalidOperationException(
                $"Unexpected failed-session assertion: exit={exit}, failure={reported}"
            );
        await ExpectFailureAsync(
            "Echo",
            "remote activity timeout",
            queue: "unpolled",
            remoteMs: 1000
        );
        const string restrictedEndpoint = "http://127.0.0.1:18630";
        await ExpectFailureAsync(
            "Echo",
            "S3 storage: HTTP 403",
            input: TemporalInputs.Large,
            storage: Storage(TemporalAcceptance.Bucket, restrictedEndpoint)
        );
        await VerifyExpiredResultAsync(s3);
    }

    private async Task VerifyLocalWaitAsync(ITemporalClient client)
    {
        var timer = Stopwatch.StartNew();
        var failure = ExpectFailureAsync(
            "Interrupted",
            "local wait expired for result",
            localMs: 1500
        );
        var id = await accepted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var error = await failure;
            if (!error.Contains(id) || timer.Elapsed > TimeSpan.FromSeconds(5))
                throw new InvalidOperationException(
                    "Local wait exceeded its budget or reported the wrong execution."
                );
        }
        finally
        {
            release.TrySetResult(true);
        }
        await VerifyRemoteCompletionAsync(client, id);
    }

    private async Task VerifyProcessShutdownAsync(ITemporalClient client)
    {
        var yaml = Path.Combine(
            AppContext.BaseDirectory,
            "Cases",
            "Temporal",
            "interrupted.qaas.yaml"
        );
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (
            var argument in new[]
            {
                typeof(TemporalFailureCases).Assembly.Location,
                "act",
                yaml,
                "--no-env",
                "--send-logs",
                "false",
            }
        )
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        string id;
        try
        {
            id = await accepted.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            release.TrySetResult(true);
        }
        await VerifyRemoteCompletionAsync(client, id);
        Console.WriteLine(
            "An accepted activity completed after terminating its waiting Runner process."
        );
    }

    private static async Task VerifyRemoteCompletionAsync(ITemporalClient client, string id)
    {
        var result = await client
            .GetActivityHandle(id)
            .GetResultAsync<string>()
            .WaitAsync(TimeSpan.FromSeconds(5));
        if (result != "completed:inline")
            throw new InvalidOperationException(
                "Accepted work did not complete after the caller stopped waiting."
            );
    }

    private static async Task VerifyExpiredResultAsync(IAmazonS3 s3)
    {
        const string bucket = "qaas-expired-result";
        const string queue = "expiring-worker";
        await s3.PutBucketAsync(bucket);
        using var expiringS3 = new ExpiringResultClient();
        var storage = new S3StorageDriver(new AwsSdkS3StorageDriverClient(expiringS3), bucket);
        var client = await TemporalClient.ConnectAsync(
            new(TemporalAcceptance.Target)
            {
                DataConverter = DataConverter.Default with
                {
                    ExternalStorage = new ExternalStorage(storage),
                },
            }
        );
        using var worker = new TemporalWorker(
            client,
            new TemporalWorkerOptions(queue).AddActivity(MissingResult)
        );
        await worker.ExecuteAsync(async () =>
        {
            await ExpectFailureAsync(
                "MissingResult",
                "S3 storage: HTTP 404",
                queue: queue,
                storage: Storage(bucket, TemporalAcceptance.S3Url)
            );
        });
    }

    private static TemporalS3Config Storage(string bucket, string endpoint) =>
        new()
        {
            ServiceURL = endpoint,
            StorageBucket = bucket,
            AccessKey = "fixture-access-key",
            SecretKey = "fixture-private-secret",
        };

    private static async Task<string> ExpectFailureAsync(
        string activity,
        string expected,
        string queue = TemporalAcceptance.Queue,
        int localMs = 15000,
        int remoteMs = 20000,
        string input = TemporalInputs.Small,
        TemporalS3Config? storage = null
    )
    {
        var config = new TemporalTransactorConfig
        {
            TargetHost = TemporalAcceptance.Target,
            Namespace = "default",
            TaskQueue = queue,
            ActivityName = activity,
            ScheduleToCloseTimeoutMs = remoteMs,
            S3 = storage,
        };
        using var protocol = (TemporalProtocol)
            TransactorFactory.CreateTransactor(
                config,
                NullLogger.Instance,
                TimeSpan.FromMilliseconds(localMs)
            );
        try
        {
            await Task.Run(() => protocol.Transact(new Data<object> { Body = input }));
        }
        catch (Exception error)
        {
            var message = error.Message;
            if (
                !message.Contains(expected, StringComparison.OrdinalIgnoreCase)
                || !message.Contains("ActivityId=")
                || message.Contains("private worker message")
                || message.Contains("fixture-private-secret")
            )
                throw new InvalidOperationException(
                    $"Expected '{expected}' and safe identity in diagnostic. Received: {message}"
                );
            Console.WriteLine(message);
            return message;
        }
        throw new InvalidOperationException($"Expected '{expected}' for {activity}.");
    }

    // Simulate object retention expiring between the worker's result write and the caller's read.
    private sealed class ExpiringResultClient()
        : AmazonS3Client(
            "test",
            "test",
            new AmazonS3Config
            {
                ServiceURL = TemporalAcceptance.S3Url,
                AuthenticationRegion = "us-east-1",
                ForcePathStyle = true,
            }
        )
    {
        public override async Task<PutObjectResponse> PutObjectAsync(
            PutObjectRequest request,
            CancellationToken cancellationToken
        )
        {
            var response = await base.PutObjectAsync(request, cancellationToken);
            await DeleteObjectAsync(request.BucketName, request.Key, cancellationToken);
            return response;
        }
    }
}
