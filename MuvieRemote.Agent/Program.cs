
using MuvieRemote.Agent;

if (args.Length > 0 &&
    args[0].Equals("--test-screen", StringComparison.OrdinalIgnoreCase))
{
    ScreenCaptureTest.Run();
    return;
}

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddHostedService<Worker>();

var app = builder.Build();

await app.RunAsync();
