using System.Text.Json;

namespace Wms.Mobile.Services;

internal sealed class SecureStorageMobileSessionStore(
    ISecureStorage secureStorage,
    MobileApiSettings settings) : IMobileSessionStore
{
    private readonly string _sessionKey = $"wms.mobile.session.v2.{new Uri(settings.BaseAddress).Authority}";

    public async Task<MobileSession?> GetAsync()
    {
        var json = await secureStorage.GetAsync(_sessionKey).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<MobileSession>(json);
        }
        catch (JsonException)
        {
            Clear();
            return null;
        }
    }

    public Task SaveAsync(MobileSession session) =>
        secureStorage.SetAsync(_sessionKey, JsonSerializer.Serialize(session));

    public void Clear() => secureStorage.Remove(_sessionKey);
}
