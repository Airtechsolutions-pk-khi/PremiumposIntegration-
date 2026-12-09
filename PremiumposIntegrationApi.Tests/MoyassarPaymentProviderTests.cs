using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Http;
using PremiumposIntegrationApi.Services;
using Xunit;

namespace PremiumposIntegrationApi.Tests;

public sealed class MoyassarPaymentProviderTests
{
    private const string WebhookSecret = "moyassar-test-webhook-secret";

    [Fact]
    public void TryVerifyWebhook_AcceptsExistingMoyassarSignature()
    {
        var provider = CreateProvider();
        const string payload = """{"id":"pay-1","status":"paid"}""";
        var signature = Sign(payload);

        var isValid = provider.TryVerifyWebhook(Encoding.UTF8.GetBytes(payload), signature, out var notice);

        Assert.True(isValid);
        Assert.NotNull(notice);
        Assert.Equal("pay-1", notice.ProviderPaymentId);
        Assert.Equal("paid", notice.Status);
    }

    [Fact]
    public void TryVerifyWebhook_RejectsTamperedMoyassarPayload()
    {
        var provider = CreateProvider();
        const string payload = """{"id":"pay-1","status":"failed"}""";
        var signature = Sign("""{"id":"pay-1","status":"paid"}""");

        var isValid = provider.TryVerifyWebhook(Encoding.UTF8.GetBytes(payload), signature, out var notice);

        Assert.False(isValid);
        Assert.Null(notice);
    }

    private static MoyassarPaymentProvider CreateProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Moyassar:WebhookSecret"] = WebhookSecret
            })
            .Build();

        var client = new MoyassarClient(new UnusedHttpClientFactory(), configuration);
        return new MoyassarPaymentProvider(client);
    }

    private static string Sign(string payload)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(WebhookSecret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private sealed class UnusedHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            throw new InvalidOperationException("The webhook verifier does not make HTTP requests.");
    }
}
