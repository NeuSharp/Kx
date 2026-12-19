using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kx.Build;

internal static partial class Actions
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    internal static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value :
            throw new InvalidOperationException($"Missing {name}.");

    internal static void Output(string key, string value)
    {
        if (value.Contains('\n') || value.Contains('\r'))
        {
            throw new InvalidOperationException($"Unexpected newline in {key}.");
        }
        File.AppendAllText(Required("GITHUB_OUTPUT"), $"{key}={value}\n");
    }

    internal static void ValidatePackage(string package, string version)
    {
        if (!PackageId().IsMatch(package) || !PackageVersion().IsMatch(version))
        {
            throw new InvalidOperationException("Invalid package ID or version.");
        }
    }

    internal static void RequireArtifact()
    {
        if (!Required("ARTIFACT_ID").All(char.IsAsciiDigit))
        {
            throw new InvalidOperationException("Expected a single artifact ID.");
        }
    }

    internal static void ValidateSha(string value)
    {
        if (value.Length != 40 || !value.All(char.IsAsciiHexDigitLower))
        {
            throw new InvalidOperationException("Invalid Git object ID.");
        }
    }

    /// <summary>Sends a single GitHub request. Callers may retry reads, never dispatches or cancellations.</summary>
    internal static JsonElement Api(string path, string method = "GET", object? body = null, HttpStatusCode? expected = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), $"{Required("GITHUB_API_URL")}/{path.TrimStart('/')}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Required("GH_TOKEN"));
        request.Headers.UserAgent.ParseAdd("Kx.Build/1.0");
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        if (body != null)
        {
            request.Content = JsonContent.Create(body);
        }
        using var response = Client.SendAsync(request).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        if (expected != null && response.StatusCode != expected)
        {
            throw new HttpRequestException($"Unexpected response from GitHub ({response.StatusCode}).", null, response.StatusCode);
        }
        var data = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        return data.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(data);
    }

    [GeneratedRegex(@"\AKx(\.[A-Za-z0-9]+)+\z")]
    private static partial Regex PackageId();

    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\.[0-9]+(-ci\.[0-9]+\.[0-9]+)?\z")]
    private static partial Regex PackageVersion();
}
