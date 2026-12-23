using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Tests.Support;

namespace ExpenseTrackerAPI.Tests.Api;

// 60 auth requests a minute per IP. An empty refresh token is the cheapest request that counts.
public abstract class RateLimitTestBase(ApiFactory factory)
{
    protected const string Proxy = "10.0.0.1";

    protected async Task<List<Reply<AuthResponse>>> SendAsync(int count, string clientIp, Func<int, string>? forwardedFor = null)
    {
        var client = new ApiClient(factory.CreateClient());
        var replies = new List<Reply<AuthResponse>>();
        for (var i = 0; i < count; i++)
        {
            var headers = new List<(string, string)> { (ApiFactory.ClientIpHeader, clientIp) };
            if (forwardedFor != null)
                headers.Add(("X-Forwarded-For", forwardedFor(i)));
            replies.Add(await client.SendAsync<AuthResponse>(HttpMethod.Post, "auth/refresh", new RefreshRequest { RefreshToken = "" }, headers.ToArray()));
        }

        return replies;
    }
}

public sealed class RateLimitTests(ApiFactory factory) : RateLimitTestBase(factory), IClassFixture<ApiFactory>
{
    [Fact]
    public async Task The_61st_request_in_a_minute_gets_429_with_Retry_After()
    {
        var replies = await SendAsync(61, "20.0.0.1");

        Assert.All(replies.Take(60), r => Assert.Equal(HttpStatusCode.Unauthorized, r.Status));
        var last = replies[60].Expect(HttpStatusCode.TooManyRequests);
        Assert.InRange(last.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);

        // Another IP isn't affected.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(1, "20.0.0.2"))[0].Status);
    }

    [Fact]
    public async Task A_client_cannot_dodge_the_limit_by_sending_X_Forwarded_For()
    {
        var replies = await SendAsync(61, "20.0.0.3", i => $"30.0.0.{i + 1}");
        Assert.Equal(HttpStatusCode.TooManyRequests, replies[60].Status);
    }
}

public sealed class ProxyApiFactory : ApiFactory
{
    protected override IReadOnlyDictionary<string, string> ExtraSettings =>
        new Dictionary<string, string> { ["ForwardedHeaders:KnownProxies:0"] = "10.0.0.1" };
}

public sealed class RateLimitBehindProxyTests(ProxyApiFactory factory) : RateLimitTestBase(factory), IClassFixture<ProxyApiFactory>
{
    [Fact]
    public async Task Clients_behind_the_configured_proxy_are_limited_separately()
    {
        var replies = await SendAsync(61, Proxy, i => $"30.0.0.{i + 1}");
        Assert.All(replies, r => Assert.Equal(HttpStatusCode.Unauthorized, r.Status));

        var oneClient = await SendAsync(61, Proxy, _ => "40.0.0.1");
        Assert.Equal(HttpStatusCode.TooManyRequests, oneClient[60].Status);
    }

    [Fact]
    public async Task The_header_is_ignored_from_any_other_address()
    {
        var replies = await SendAsync(61, "20.0.0.4", i => $"50.0.0.{i + 1}");
        Assert.Equal(HttpStatusCode.TooManyRequests, replies[60].Status);
    }
}
