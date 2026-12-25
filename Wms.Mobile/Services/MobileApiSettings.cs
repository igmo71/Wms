using System.Reflection;
using System.Text.Json;

namespace Wms.Mobile.Services;

internal sealed record MobileApiSettings
{
    public bool EnablePerformanceDiagnostics { get; init; }
    public bool ShowDiagnostics { get; init; }
    public string BaseAddress { get; private init; } = string.Empty;
    public string EnvironmentLabel { get; private init; } = string.Empty;
    public string? VisibleEnvironmentLabel => EnvironmentLabel == "PROD" ? null : EnvironmentLabel;

    public static MobileApiSettings Load()
    {
        var assembly = typeof(MobileApiSettings).Assembly;
        using var stream = assembly.GetManifestResourceStream("Wms.Mobile.mobile-api.json")
            ?? throw new InvalidOperationException("Конфигурация mobile-api.json не найдена.");
        var settings = JsonSerializer.Deserialize<MobileApiSettings>(stream);

        if (settings is null)
        {
            throw new InvalidOperationException(
                "Конфигурация Resources/Raw/mobile-api.json некорректна.");
        }

        var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToArray();
        return settings with
        {
            BaseAddress = NormalizeHttpsAddress(metadata
                .FirstOrDefault(attribute => attribute.Key == "WmsMobileApiBaseAddress")?.Value),
            EnvironmentLabel = metadata
                .FirstOrDefault(attribute => attribute.Key == "WmsMobileEnvironmentLabel")?.Value
                ?? throw new InvalidOperationException("Метка среды WMS Mobile не задана при сборке.")
        };
    }

    private static string NormalizeHttpsAddress(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrWhiteSpace(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || uri.AbsolutePath is not ("" or "/"))
        {
            throw new InvalidOperationException(
                "Адрес API в профиле WMS Mobile должен быть абсолютным HTTPS-адресом без пути и параметров.");
        }

        return new UriBuilder(uri)
        {
            Path = "/",
            Query = string.Empty,
            Fragment = string.Empty
        }.Uri.AbsoluteUri;
    }
}
