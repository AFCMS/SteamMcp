using SteamMcp.Cli;

using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    shutdown.Cancel();
};
return await SteamCli.RunAsync(args, shutdown.Token);
