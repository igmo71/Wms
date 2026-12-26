using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Android.Content.PM;

namespace Wms.Mobile.Services;

internal static class MobileUpdate
{
    private const string ProductionPackage = "ru.igmo.wms.mobile";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("https://wms.dobroga.ru/mobile/"),
        MaxResponseContentBufferSize = 16 * 1024
    };

    internal static bool IsProduction => AppInfo.Current.PackageName == ProductionPackage;

    internal static async Task<MobileApkRelease?> FindAsync()
    {
        if (!IsProduction || !int.TryParse(AppInfo.Current.BuildString,
            NumberStyles.None, CultureInfo.InvariantCulture, out var installed))
            return null;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var response = await Client.GetAsync("release.json", timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();

        var update = await response.Content.ReadFromJsonAsync(
            MobileUpdateJsonContext.Default.MobileApkRelease, timeout.Token);
        return update is { Size: > 0, Sha256.Length: 64 } && update.VersionCode > installed
            && update.Sha256.All(Uri.IsHexDigit) ? update : null;
    }

    internal static async Task<string> DownloadAsync(MobileApkRelease update)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var cache = FileSystem.CacheDirectory;
        var sharingDirectory = Path.Combine(cache, "sharing-root", "wms-update");
        Directory.CreateDirectory(sharingDirectory);
        var temporaryPath = Path.Combine(cache, "wms-update.download.apk");
        var apkPath = Path.Combine(sharingDirectory, "wms-update.apk");

        try
        {
            using var response = await Client.GetAsync(
                $"wms-prod-{update.VersionCode.ToString(CultureInfo.InvariantCulture)}.apk",
                HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength != update.Size)
                throw new IOException("Unexpected APK length.");

            await using (var output = File.Create(temporaryPath))
                await response.Content.CopyToAsync(output, ct);

            await using (var input = File.OpenRead(temporaryPath))
            {
                if (input.Length != update.Size || !string.Equals(
                    Convert.ToHexString(await SHA256.HashDataAsync(input, ct)),
                    update.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unexpected APK checksum.");
            }

            var info = Android.App.Application.Context.PackageManager?
                .GetPackageArchiveInfo(temporaryPath, PackageInfoFlags.Activities);
            if (info is null || info.PackageName != ProductionPackage
                || (OperatingSystem.IsAndroidVersionAtLeast(28) ? info.LongVersionCode : info.VersionCode) != update.VersionCode)
                throw new IOException("Unexpected APK package or version.");

            File.Move(temporaryPath, apkPath, overwrite: true);
            return apkPath;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    internal static bool IsDownloadError(Exception exception) =>
        exception is HttpRequestException or OperationCanceledException or JsonException or IOException
            or UnauthorizedAccessException;
}

internal sealed record MobileApkRelease(int VersionCode, long Size, string? Sha256);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MobileApkRelease))]
internal sealed partial class MobileUpdateJsonContext : JsonSerializerContext
{
}
