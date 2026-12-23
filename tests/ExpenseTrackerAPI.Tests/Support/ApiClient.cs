using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Email;

namespace ExpenseTrackerAPI.Tests.Support;

public sealed record Reply<T>(HttpStatusCode Status, ApiResponse<T> Body, HttpResponseHeaders Headers)
{
    // The data of a successful reply; fails the test, showing the message, otherwise.
    public T Data
    {
        get
        {
            Assert.True(Body.Success, $"{(int)Status}: {Body.Message}");
            return Body.Data!;
        }
    }

    public Reply<T> Expect(HttpStatusCode status)
    {
        Assert.True(status == Status, $"Expected {(int)status} but got {(int)Status}: {Body.Message}");
        Assert.Equal((int)status < 400, Body.Success);
        return this;
    }
}

// Calls the API as one signed-in user (or nobody) and reads the standard response shape.
public sealed class ApiClient(HttpClient http, string? accessToken = null)
{
    public const string Password = "Passw0rd-1";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public AuthResponse Session { get; private init; } = new();
    public string Email => Session.User.Email;
    public Guid WorkspaceId => Session.User.Workspace.Id;
    public Guid UserId => Session.User.UserId;

    public static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    // Signs up, and verifies the email with the code that was sent.
    public static async Task<ApiClient> RegisterAsync(ApiFactory factory, string? email = null, string? timeZone = null)
    {
        var http = factory.CreateClient();
        var anonymous = new ApiClient(http);
        email ??= NewEmail();
        var earlier = factory.Emails.CodesTo(email, EmailTemplates.VerifyEmailSubject);
        (await anonymous.PostAsync<bool>("auth/register", new RegisterRequest
        {
            Email = email,
            Password = Password,
            FullName = "Test User",
            TimeZone = timeZone
        })).Expect(HttpStatusCode.Created);
        var code = await factory.Emails.CodeAsync(email, earlier + 1, EmailTemplates.VerifyEmailSubject);
        var reply = await anonymous.PostAsync<AuthResponse>("auth/verify-email", new VerifyEmailRequest { Email = email, Code = code });
        return new ApiClient(http, reply.Data.AccessToken) { Session = reply.Data };
    }

    public async Task<HttpResponseMessage> GetFileAsync(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await http.SendAsync(request);
    }

    // The same connection with another access token.
    public ApiClient With(string? token) => new(http, token);

    public Task<Reply<T>> GetAsync<T>(string path) => SendAsync<T>(HttpMethod.Get, path);
    public Task<Reply<T>> PostAsync<T>(string path, object? body) => SendAsync<T>(HttpMethod.Post, path, body);
    public Task<Reply<T>> PutAsync<T>(string path, object? body) => SendAsync<T>(HttpMethod.Put, path, body);
    public Task<Reply<T>> DeleteAsync<T>(string path) => SendAsync<T>(HttpMethod.Delete, path);

    public Task<Reply<T>> SendAsync<T>(HttpMethod method, string path, object? body = null, params (string Name, string Value)[] headers) =>
        SendContentAsync<T>(method, path, body == null ? null : JsonContent.Create(body, options: Json), headers);

    public async Task<Reply<T>> SendContentAsync<T>(HttpMethod method, string path, HttpContent? content, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, "/api/v1/" + path) { Content = content };
        if (accessToken != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        foreach (var (name, value) in headers)
            request.Headers.Add(name, value);

        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(text.StartsWith('{'), $"{(int)response.StatusCode} without the standard body: '{text}'");
        return new Reply<T>(response.StatusCode, JsonSerializer.Deserialize<ApiResponse<T>>(text, Json)!, response.Headers);
    }
}
