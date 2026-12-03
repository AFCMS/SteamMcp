using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteamMcp.Steam;

internal sealed record SteamCredentials(
    [property: JsonPropertyName("accountName")] string AccountName,
    [property: JsonPropertyName("refreshToken")] string RefreshToken)
{
    public override string ToString() => "[Steam credentials]";
}

internal enum CredentialState
{
    Missing,
    Invalid,
    Available
}

internal sealed record CredentialRead(CredentialState State, SteamCredentials? Credentials = null);

internal sealed class CredentialStore(AppOptions options)
{
    private const UnixFileMode DirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const string FileName = "credentials.json";
    private const int MaxBytes = 16 * 1024;

    private readonly string _directory = Path.GetFullPath(options.DataDirectory);

    private string PathToFile => Path.Combine(_directory, FileName);

    public async Task<CredentialRead> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!Directory.Exists(_directory))
            {
                return new(CredentialState.Missing);
            }

            ValidateDirectory();

            var file = new FileInfo(PathToFile);

            if (file.LinkTarget is not null)
            {
                return new(CredentialState.Invalid);
            }

            if (!file.Exists)
            {
                return new(CredentialState.Missing);
            }

            if (File.GetUnixFileMode(file.FullName) != FileMode || file.Length > MaxBytes)
            {
                return new(CredentialState.Invalid);
            }

            using var stream = file.OpenRead();
            var value = await JsonSerializer.DeserializeAsync<SteamCredentials>(
                stream, cancellationToken: cancellationToken);

            return IsValid(value)
                ? new(CredentialState.Available, value)
                : new(CredentialState.Invalid);
        }
        catch (FileNotFoundException)
        {
            return new(CredentialState.Missing);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return new(CredentialState.Invalid);
        }
    }

    public async Task WriteAsync(SteamCredentials value, CancellationToken cancellationToken)
    {
        if (!IsValid(value))
        {
            throw new IOException("Steam did not provide usable credentials.");
        }

        Directory.CreateDirectory(_directory, DirectoryMode);
        ValidateDirectory();

        var temporary = Path.Combine(_directory, $".credentials-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, new FileStreamOptions
            {
                Mode = System.IO.FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = FileMode,
                Options = FileOptions.Asynchronous
            }))
            {
                File.SetUnixFileMode(temporary, FileMode);
                await JsonSerializer.SerializeAsync(stream, value, cancellationToken: cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, PathToFile, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public void Delete()
    {
        if (!Directory.Exists(_directory))
        {
            return;
        }

        ValidateDirectory();
        File.Delete(PathToFile);
    }

    private void ValidateDirectory()
    {
        if (new DirectoryInfo(_directory).LinkTarget is not null ||
            File.GetUnixFileMode(_directory) != DirectoryMode)
        {
            throw new IOException("The Steam MCP data directory must be a real directory with mode 0700.");
        }
    }

    private static bool IsValid(SteamCredentials? value) =>
        value is { AccountName.Length: > 0 and <= 256, RefreshToken.Length: > 0 and <= 8192 } &&
        !string.IsNullOrWhiteSpace(value.AccountName) &&
        !string.IsNullOrWhiteSpace(value.RefreshToken);
}
