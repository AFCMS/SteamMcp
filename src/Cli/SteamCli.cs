using System.ComponentModel;
using System.Net;
using System.Reflection;
using Spectre.Console;
using Spectre.Console.Cli;
using SteamKit2.Authentication;
using SteamMcp.Mcp;
using SteamMcp.Steam;

namespace SteamMcp.Cli;

internal static class SteamCli
{
    internal static string Version =>
        typeof(SteamCli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+', 2)[0];

    public static async Task<int> RunAsync(
        string[] args,
        CancellationToken cancellationToken,
        IAnsiConsole? console = null)
    {
        console ??= AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(Console.Error)
        });

        var services = new ServiceCollection()
            .AddSingleton(console)
            .AddSingleton(_ => AppOptions.Read(
                Host.CreateApplicationBuilder().Configuration
                    .AddEnvironmentVariables(AppOptions.EnvironmentPrefix)
                    .Build()))
            .AddSingleton<CredentialStore>()
            .AddSingleton<SteamLogin>();

        var app = new CommandApp(new Registrar(services));
        app.Configure(config =>
        {
            config.SetApplicationName("steam-mcp");
            config.SetApplicationVersion(Version);
            config.ConfigureConsole(console);
            config.PropagateExceptions();

            config.AddCommand<LoginCommand>("login").WithDescription("Sign in to Steam with a QR code.");
            config.AddCommand<LogoutCommand>("logout").WithDescription("Remove the saved local Steam login.");
            config.AddCommand<StatusCommand>("status").WithDescription("Check local Steam credential storage.");
            config.AddCommand<ServeCommand>("serve").WithDescription("Run the MCP server (stdio by default).");
            config.AddCommand<HealthCommand>("health-check")
                .WithDescription("Probe the HTTP liveness or readiness endpoint.");
        });

        try
        {
            return await app.RunAsync(args, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 130;
        }
        catch (OperationCanceledException)
        {
            console.WriteLine("The Steam operation timed out. Try again.");
            return 1;
        }
        catch (Exception error) when (error is CommandAppException or ConfigurationException or SteamUnavailableException)
        {
            console.WriteLine(error.Message);
            return 2;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            console.WriteLine(
                "Could not access the Steam MCP data directory or start the server. " +
                "Check permissions, directory mode 0700, and whether the port is in use.");
            return 1;
        }
        catch (AuthenticationException)
        {
            console.WriteLine("Steam could not start or complete QR authentication. Try again with a fresh challenge.");
            return 1;
        }
        catch (Exception error)
        {
            console.WriteLine($"Steam MCP could not complete the command ({error.GetType().Name}).");
            return 1;
        }
    }

    private sealed class Registrar(IServiceCollection services) : ITypeRegistrar
    {
        public void Register(Type service, Type implementation) =>
            services.AddSingleton(service, implementation);

        public void RegisterInstance(Type service, object implementation) =>
            services.AddSingleton(service, implementation);

        public void RegisterLazy(Type service, Func<object> factory) =>
            services.AddSingleton(service, _ => factory());

        public ITypeResolver Build() => new Resolver(services.BuildServiceProvider());
    }

    private sealed class Resolver(ServiceProvider provider) : ITypeResolver, IDisposable
    {
        public object? Resolve(Type? type) => type is null ? null : provider.GetService(type);
        public void Dispose() => provider.Dispose();
    }
}

internal sealed class LoginCommand(SteamLogin login, IAnsiConsole console) : AsyncCommand
{
    public override async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        await login.RunAsync(cancellationToken);
        console.WriteLine("Steam login saved.");
        return 0;
    }
}

internal sealed class LogoutCommand(CredentialStore store, IAnsiConsole console) : Command
{
    public override int Execute(CommandContext context, CancellationToken cancellationToken)
    {
        store.Delete();
        console.WriteLine("Local Steam credentials removed.");
        return 0;
    }
}

internal sealed class StatusCommand(CredentialStore store, IAnsiConsole console) : AsyncCommand
{
    public override async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var result = await store.ReadAsync(cancellationToken);

        console.WriteLine(result.State switch
        {
            CredentialState.Available =>
                "Steam credentials are saved. This does not verify the live Steam session.",
            CredentialState.Invalid =>
                "Steam credentials are unreadable. Check mode 0700 for the data directory and " +
                "0600 for the credentials file, then run steam-mcp login.",
            _ => "No Steam credentials are saved. Run steam-mcp login."
        });

        return result.State == CredentialState.Available ? 0 : 1;
    }
}

internal sealed class ServeSettings : CommandSettings
{
    [CommandOption("--transport <TRANSPORT>")]
    [Description("Transport: stdio or http (default: stdio).")]
    public string? Transport { get; init; }

    [CommandOption("--host <IP>")]
    [Description("HTTP bind IP address (default: 127.0.0.1).")]
    public string? Host { get; init; }

    [CommandOption("--port <PORT>")]
    [Description("HTTP bind port (default: 8080).")]
    public int? Port { get; init; }

    [CommandOption("--allow-non-loopback")]
    [Description("Permit non-loopback HTTP only in an explicitly trusted deployment.")]
    public bool AllowNonLoopback { get; init; }

    public override ValidationResult Validate()
    {
        if (Transport is not (null or "stdio" or "http"))
        {
            return ValidationResult.Error("Transport must be stdio or http.");
        }

        if (Host is not null && !IPAddress.TryParse(Host, out _))
        {
            return ValidationResult.Error("Host must be an IP address.");
        }

        return Port is < 1 or > 65535
            ? ValidationResult.Error("Port must be from 1 to 65535.")
            : ValidationResult.Success();
    }
}

internal sealed class ServeCommand(AppOptions options) : AsyncCommand<ServeSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        ServeSettings settings,
        CancellationToken cancellationToken)
    {
        var effective = options with
        {
            Transport = settings.Transport ?? options.Transport,
            Host = settings.Host ?? options.Host,
            Port = settings.Port ?? options.Port,
            AllowNonLoopback = settings.AllowNonLoopback || options.AllowNonLoopback
        };

        if (effective.Transport is not ("stdio" or "http"))
        {
            throw new ConfigurationException("Transport must be stdio or http.");
        }

        if (effective.Transport == "stdio" &&
            (settings.Host is not null || settings.Port is not null || settings.AllowNonLoopback))
        {
            throw new ConfigurationException("HTTP options require --transport http.");
        }

        await McpHost.RunAsync(effective, cancellationToken);
        return 0;
    }
}

internal sealed class HealthSettings : CommandSettings
{
    [CommandOption("--port <PORT>")]
    public int? Port { get; init; }

    [CommandOption("--ready")]
    public bool Ready { get; init; }

    public override ValidationResult Validate() => Port is < 1 or > 65535
        ? ValidationResult.Error("Port must be from 1 to 65535.")
        : ValidationResult.Success();
}

internal sealed class HealthCommand(AppOptions options) : AsyncCommand<HealthSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        HealthSettings settings,
        CancellationToken cancellationToken)
    {
        // Always probe a local listener, never a user-supplied URL.
        IPAddress.TryParse(options.Host, out var address);
        var target = address is not null && IPAddress.IsLoopback(address)
            ? address
            : address?.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                ? IPAddress.IPv6Loopback
                : IPAddress.Loopback;

        var probe = new UriBuilder(
            "http",
            target.ToString(),
            settings.Port ?? options.Port,
            settings.Ready ? "/health/ready" : "/health/live").Uri;

        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };

        try
        {
            using var response = await client.GetAsync(probe, cancellationToken);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (HttpRequestException)
        {
            return 1;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return 1;
        }
    }
}
