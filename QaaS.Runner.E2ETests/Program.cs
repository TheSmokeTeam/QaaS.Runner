if (args is ["temporal-acceptance"])
    await QaaS.Runner.E2ETests.Cases.Temporal.TemporalAcceptance.RunAsync();
else
    QaaS.Runner.Bootstrap.New(args).Run();
