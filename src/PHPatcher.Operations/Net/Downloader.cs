using System.Net.Http.Headers;
using System.Security.Cryptography;
using PHPatcher.Core;

namespace PHPatcher.Operations.Net;

public interface IDownloader
{
    string GetText(string url, TimeSpan timeout, CancellationToken ct);

    /// <summary>Downloads to a .part file, checks the SHA-256 (when given) and only then moves it into place.</summary>
    void DownloadFile(string url, string destination, string? sha256, TimeSpan timeout, CancellationToken ct);
}

/// <summary>HTTPS downloads with a time limit (RNF-03) and a SHA-256 check.</summary>
public sealed class HttpDownloader : IDownloader
{
    private static readonly HttpClient Client = Create();

    private static HttpClient Create()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(AppInfo.Name, AppInfo.Version));
        return c;
    }

    private static void RequireHttps(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
        {
            throw new StepFailedException(Inv.F("Only https:// addresses are downloaded: {0}", url));
        }
    }

    public string GetText(string url, TimeSpan timeout, CancellationToken ct)
    {
        RequireHttps(url);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            return Client.GetStringAsync(new Uri(url), cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new StepFailedException(Inv.F("Time limit ({0}) exceeded downloading {1}", Inv.Duration(timeout), url));
        }
        catch (HttpRequestException ex)
        {
            throw new StepFailedException(Inv.F("{0}: {1}", url, ex.Message));
        }
    }

    public void DownloadFile(string url, string destination, string? sha256, TimeSpan timeout, CancellationToken ct)
    {
        RequireHttps(url);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var part = destination + ".part";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using (var response = Client.GetAsync(new Uri(url), HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
                using var input = response.Content.ReadAsStream(cts.Token);
                using var output = File.Create(part);
                input.CopyToAsync(output, cts.Token).GetAwaiter().GetResult();
            }
            if (sha256 is not null)
            {
                var actual = Sha256Of(part);
                if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(part);
                    throw new StepFailedException(Inv.F("SHA-256 mismatch for {0}: expected {1}, got {2}. The file was deleted.", url, sha256, actual));
                }
            }
            File.Move(part, destination, overwrite: true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryDelete(part);
            throw new StepFailedException(Inv.F("Time limit ({0}) exceeded downloading {1}", Inv.Duration(timeout), url));
        }
        catch (HttpRequestException ex)
        {
            TryDelete(part);
            throw new StepFailedException(Inv.F("{0}: {1}", url, ex.Message));
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    public static string Sha256Of(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }
}

/// <summary>Downloads composer.phar (latest 2.x) into Tools and checks it against the published SHA-256.</summary>
public static class ComposerDownload
{
    public static string Run(IDownloader downloader, string url, string toolsFolder, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(downloader);
        var shaText = downloader.GetText(url + ".sha256", TimeSpan.FromMinutes(1), ct).Trim();
        var sha = shaText.Split([' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (sha.Length != 64 || !sha.All(char.IsAsciiHexDigit))
        {
            throw new StepFailedException(Inv.F("The checksum published at {0} is not a SHA-256.", url + ".sha256"));
        }
        var target = Path.Combine(toolsFolder, "composer.phar");
        downloader.DownloadFile(url, target, sha, TimeSpan.FromMinutes(5), ct);
        return target;
    }
}
