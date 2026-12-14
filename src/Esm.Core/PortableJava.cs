using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Esm.Core;

/// <summary>Installs a Windows x64 Temurin runtime privately for the manager.</summary>
public static class PortableJava
{
    static readonly SemaphoreSlim InstallGate = new(1, 1);

    public static async Task<string> EnsureAsync(string managerFolder, int major, CancellationToken ct = default)
    {
        var tools = Path.Combine(managerFolder, "tools", "java");
        var target = Path.Combine(tools, $"temurin-{major}");
        var java = Path.Combine(target, "bin", "java.exe");
        await InstallGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(java)) return java;

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            var package = await FindPackageAsync(http, major, "jre", ct).ConfigureAwait(false)
                ?? await FindPackageAsync(http, major, "jdk", ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"No Windows x64 Temurin archive is available for Java {major}.");

            var stage = Path.Combine(tools, ".download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                var zip = Path.Combine(stage, "java.zip");
                using (var response = await http.GetAsync(package.Link, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    await using var file = File.Create(zip);
                    await response.Content.CopyToAsync(file, ct).ConfigureAwait(false);
                }
                using (var file = File.OpenRead(zip))
                {
                    var checksum = Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
                    if (!checksum.Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The Java archive did not match Adoptium's checksum.");
                }
                var extracted = Path.Combine(stage, "archive");
                ZipFile.ExtractToDirectory(zip, extracted);
                var runtime = Directory.EnumerateDirectories(extracted).SingleOrDefault(dir =>
                    File.Exists(Path.Combine(dir, "bin", "java.exe")) && File.Exists(Path.Combine(dir, "release")))
                    ?? throw new IOException("The verified Java archive contains no runnable Windows Java installation.");
                Directory.Move(runtime, target);
                return java;
            }
            finally
            {
                try { Directory.Delete(stage, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        finally { InstallGate.Release(); }
    }

    static async Task<(string Link, string Sha256)?> FindPackageAsync(HttpClient http, int major, string image, CancellationToken ct)
    {
        var url = $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?architecture=x64&heap_size=normal&image_type={image}&os=windows&vendor=eclipse";
        using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var assets = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false))!.AsArray();
        foreach (var asset in assets)
        {
            var package = asset?["binary"]?["package"];
            var name = package?["name"]?.GetValue<string>();
            var link = package?["link"]?.GetValue<string>();
            var sha = package?["checksum"]?.GetValue<string>();
            if (name?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true && sha?.Length == 64 &&
                Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                return (uri.AbsoluteUri, sha);
        }
        return null;
    }
}
