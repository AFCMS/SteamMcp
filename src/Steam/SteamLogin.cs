using System.Text;
using Net.Codecrete.QrCodeGenerator;
using Spectre.Console;
using SteamKit2;
using SteamKit2.Authentication;

namespace SteamMcp.Steam;

internal sealed class SteamLogin(CredentialStore store, AppOptions options, IAnsiConsole console)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var link = new SteamLink(SteamLink.NewLoginId());
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(options.RequestTimeout);

        console.WriteLine("Connecting to Steam…");
        await link.ConnectAsync(deadline.Token);

        var challenge = await link.Client.Authentication.BeginAuthSessionViaQRAsync(new AuthSessionDetails
        {
            ClientOSType = EOSType.LinuxUnknown
        }).WaitAsync(deadline.Token);

        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        challenge.ChallengeURLChanged = () => DrawChallenge(challenge.ChallengeURL);
        DrawChallenge(challenge.ChallengeURL);

        var result = await challenge.PollingWaitForResultAsync(deadline.Token);

        deadline.CancelAfter(options.RequestTimeout);
        var credentials = new SteamCredentials(result.AccountName, result.RefreshToken);
        var logon = await link.LogOnAsync(credentials, deadline.Token);

        if (logon != EResult.OK)
        {
            throw new SteamUnavailableException($"Steam did not accept the approved login ({logon}). Try again.");
        }

        await store.WriteAsync(credentials, cancellationToken);
    }

    private void DrawChallenge(string url)
    {
        console.WriteLine();
        console.WriteLine("Scan with Steam Guard in the Steam mobile app. Waiting for approval (Ctrl+C to cancel)…");

        const int quietZone = 4;
        var qr = QrCode.EncodeText(url, QrCode.Ecc.Medium);
        var ansi = console.Profile.Capabilities.Ansi;
        bool lightTerminal = Environment.GetEnvironmentVariable("COLORFGBG")?.Split(';').LastOrDefault() is
            "7" or "15";

        for (var y = -quietZone; y < qr.Size + quietZone; y++)
        {
            var line = new StringBuilder();

            for (var x = -quietZone; x < qr.Size + quietZone; x++)
            {
                var dark = x >= 0 && x < qr.Size && y >= 0 && y < qr.Size && qr.GetModule(x, y);

                if (ansi)
                {
                    line.Append(dark ? "[black on black]  [/]" : "[white on white]  [/]");
                }
                else
                {
                    line.Append(dark == lightTerminal ? "██" : "  ");
                }
            }

            if (ansi)
            {
                console.MarkupLine(line.ToString());
            }
            else
            {
                console.WriteLine(line.ToString());
            }
        }

        console.WriteLine();
    }
}
