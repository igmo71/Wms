using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile.Services;

public sealed class MobileIdentityClient
{
    private readonly MobileApiTransport _transport;
    private readonly IMobileSessionStore _sessionStore;

    internal MobileIdentityClient(
        MobileApiTransport transport,
        IMobileSessionStore sessionStore)
    {
        _transport = transport;
        _sessionStore = sessionStore;
    }

    public async Task<MobileLoginAccount[]> GetLoginAccountsAsync(CancellationToken ct = default)
    {
        using HttpResponseMessage response = await _transport.GetAsync(MobileApiRoutes.LoginAccounts, ct);
        return await MobileApiTransport.ReadResponseAsync<MobileLoginAccount[]>(
            response, "Сервер вернул некорректный список пользователей.", ct);
    }

    public async Task<MobileCurrentUserResponse> LoginAsync(
        string email,
        string password,
        CancellationToken ct = default)
    {
        using HttpResponseMessage response = await _transport.PostAsync(
            MobileApiRoutes.Login,
            new MobileLoginRequest(email, password),
            ct);
        var session = await MobileAuthenticationHandler.ReadSessionAsync(response, ct);
        await _sessionStore.SaveAsync(session);
        return await GetCurrentUserAsync(ct);
    }

    public async Task<MobileCurrentUserResponse> GetCurrentUserAsync(
        CancellationToken ct = default)
    {
        using HttpResponseMessage response = await _transport.GetAsync(MobileApiRoutes.Me, ct);
        return await MobileApiTransport.ReadResponseAsync<MobileCurrentUserResponse>(
            response, "Сервер вернул некорректные сведения о пользователе.", ct).ConfigureAwait(false);
    }

    public void Logout() => _sessionStore.Clear();
}
