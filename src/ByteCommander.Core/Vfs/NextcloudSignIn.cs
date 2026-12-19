using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ByteCommander.Core.Vfs;

/// <summary>Обліковий запис Nextcloud: ім’я для входу, пароль застосунку та ідентифікатор користувача (тека файлів).</summary>
public sealed class NextcloudAccount(string user, string password, string userId)
{
    public string User { get; } = user;
    public string Password { get; } = password;
    public string UserId { get; } = userId;
}

/// <summary>Вхід у Nextcloud: через браузер (Login Flow v2) і визначення ідентифікатора користувача.</summary>
public static class NextcloudSignIn
{
    /// <summary>Під цією назвою пароль видно в налаштуваннях безпеки Nextcloud.</summary>
    const string Agent = "ByteCommander";

    static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(2);
    static readonly TimeSpan LoginLifetime = TimeSpan.FromMinutes(20);

    /// <summary>Відкриває сторінку входу й чекає, поки користувач підтвердить доступ.</summary>
    /// <exception cref="RemoteTrustException">Сертифікат ще не прийнятий: прийняти й викликати знову.</exception>
    /// <exception cref="IOException">Сервер не Nextcloud, недоступний або час входу минув.</exception>
    public static Task<NextcloudAccount> InBrowserAsync(NextcloudAddress address, Action<Uri> openBrowser, string trustFile,
        CancellationToken ct) => WithClientAsync(address, trustFile, client => InBrowserAsync(client, address, openBrowser, PollEvery, ct), ct);

    /// <summary>Ідентифікатор користувача: він може відрізнятися від імені для входу (пошта, LDAP).</summary>
    /// <exception cref="RemoteAuthException">Пароль не прийнято.</exception>
    public static Task<string> UserIdAsync(NextcloudAddress address, string user, string password, string trustFile,
        CancellationToken ct) => WithClientAsync(address, trustFile, client => UserIdAsync(client, address, user, password, ct), ct);

    static async Task<T> WithClientAsync<T>(NextcloudAddress address, string trustFile, Func<HttpClient, Task<T>> action, CancellationToken ct)
    {
        RemoteTrustException? refused = null;
        using var client = new HttpClient(WebDavHandler.Create(address.Host, address.Port, trustFile, ex => refused = ex));
        client.Timeout = TimeSpan.FromSeconds(60);
        client.MaxResponseContentBufferSize = 1024 * 1024;
        try
        {
            return await action(client).ConfigureAwait(false);
        }
        catch (Exception ex) when (refused != null && ex is HttpRequestException or IOException)
        {
            throw refused;
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException)
        {
            throw new IOException("Не вдалося підключитися: " + ex.Message, ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new IOException("Сервер не відповідає.", ex);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new IOException("Відповідь сервера не схожа на Nextcloud. Перевірте адресу.", ex);
        }
    }

    internal static async Task<NextcloudAccount> InBrowserAsync(HttpClient client, NextcloudAddress address, Action<Uri> openBrowser,
        TimeSpan pollEvery, CancellationToken ct)
    {
        string token;
        Uri poll, login;
        using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address.BaseUri, "index.php/login/v2")))
        {
            request.Headers.UserAgent.ParseAdd(Agent);
            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            using var json = await JsonAsync(response, ct).ConfigureAwait(false);
            token = json.RootElement.GetProperty("poll").GetProperty("token").GetString() ?? "";
            poll = SameServer(address, json.RootElement.GetProperty("poll").GetProperty("endpoint").GetString());
            login = SameServer(address, json.RootElement.GetProperty("login").GetString());
        }
        openBrowser(login);

        var started = TimeProvider.System.GetTimestamp();
        while (TimeProvider.System.GetElapsedTime(started) < LoginLifetime)
        {
            await Task.Delay(pollEvery, ct).ConfigureAwait(false);
            using var content = new FormUrlEncodedContent([new("token", token)]);
            using var response = await client.PostAsync(poll, content, ct).ConfigureAwait(false);
            // 404 — користувач ще не підтвердив вхід.
            if (response.StatusCode == HttpStatusCode.NotFound) continue;
            using var json = await JsonAsync(response, ct).ConfigureAwait(false);
            var user = json.RootElement.GetProperty("loginName").GetString() ?? "";
            var password = json.RootElement.GetProperty("appPassword").GetString() ?? "";
            var id = await UserIdAsync(client, address, user, password, ct).ConfigureAwait(false);
            return new NextcloudAccount(user, password, id);
        }
        throw new IOException("Час на вхід минув. Спробуйте ще раз.");
    }

    internal static async Task<string> UserIdAsync(HttpClient client, NextcloudAddress address, string user, string password,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address.BaseUri, "ocs/v2.php/cloud/user?format=json"));
        request.Headers.Add("OCS-APIRequest", "true");
        request.Headers.UserAgent.ParseAdd(Agent);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password)));
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new RemoteAuthException("Сервер відхилив вхід.");
        using var json = await JsonAsync(response, ct).ConfigureAwait(false);
        var id = json.RootElement.GetProperty("ocs").GetProperty("data").GetProperty("id").GetString();
        // Ідентифікатор стає частиною шляху.
        if (string.IsNullOrEmpty(id) || id is "." or ".." || id.Contains('/') || id.Contains('\\'))
            throw new IOException("Сервер повернув непридатний ідентифікатор користувача.");
        return id;
    }

    static async Task<JsonDocument> JsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode != HttpStatusCode.OK)
            throw new IOException($"Сервер відповів {(int)response.StatusCode} {response.ReasonPhrase}. Перевірте адресу.");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Токен і браузер ідуть лише на той сервер, який ввів користувач.</summary>
    static Uri SameServer(NextcloudAddress address, string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || Uri.Compare(uri, address.BaseUri, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0)
            throw new IOException($"Сервер пропонує вхід за іншою адресою ({url}). Вкажіть її як адресу сервера.");
        return uri;
    }
}
