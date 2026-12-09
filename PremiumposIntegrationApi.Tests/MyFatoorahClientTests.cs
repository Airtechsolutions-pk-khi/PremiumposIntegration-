using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Http;
using PremiumposIntegrationApi.Services;
using Xunit;

namespace PremiumposIntegrationApi.Tests;

public sealed class MyFatoorahClientTests
{
    private const string WebhookSecret = "test-webhook-secure-key";

    [Fact]
    public void TryVerifyWebhook_AcceptsDocumentedSignature()
    {
        var client = CreateClient();
        var payload = CreatePayload("SAU", "PAID", "SUCCESS");
        var signature = Sign("Invoice.Id=1001,Invoice.Status=PAID,Transaction.Status=SUCCESS,Transaction.PaymentId=2001,Invoice.ExternalIdentifier=local-payment-1");

        var isValid = client.TryVerifyWebhook(Encoding.UTF8.GetBytes(payload), signature, out var notice);

        Assert.True(isValid);
        Assert.NotNull(notice);
        Assert.Equal("SA", notice.CountryCode);
        Assert.Equal("1001", notice.InvoiceId);
        Assert.Equal("2001", notice.PaymentId);
    }

    [Fact]
    public void TryVerifyWebhook_RejectsTamperedPayload()
    {
        var client = CreateClient();
        var payload = CreatePayload("SAU", "PAID", "FAILED");
        var signature = Sign("Invoice.Id=1001,Invoice.Status=PAID,Transaction.Status=SUCCESS,Transaction.PaymentId=2001,Invoice.ExternalIdentifier=local-payment-1");

        var isValid = client.TryVerifyWebhook(Encoding.UTF8.GetBytes(payload), signature, out var notice);

        Assert.False(isValid);
        Assert.Null(notice);
    }

    [Fact]
    public void TryVerifyWebhook_RejectsUnsupportedCountry()
    {
        var client = CreateClient();
        var payload = CreatePayload("KWT", "PAID", "SUCCESS");
        var signature = Sign("Invoice.Id=1001,Invoice.Status=PAID,Transaction.Status=SUCCESS,Transaction.PaymentId=2001,Invoice.ExternalIdentifier=local-payment-1");

        var isValid = client.TryVerifyWebhook(Encoding.UTF8.GetBytes(payload), signature, out var notice);

        Assert.False(isValid);
        Assert.Null(notice);
    }

    private static MyFatoorahClient CreateClient()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MyFatoorah:Countries:SA:WebhookSecret"] = WebhookSecret
            })
            .Build();

        return new MyFatoorahClient(new UnusedHttpClientFactory(), configuration);
    }

    private static string Sign(string canonicalFields)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(WebhookSecret));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(canonicalFields)));
    }

    private static string CreatePayload(string countryCode, string invoiceStatus, string transactionStatus)
    {
        return $$"""
            {
              "Event": {
                "Name": "PAYMENT_STATUS_CHANGED",
                "CountryIsoCode": "{{countryCode}}"
              },
              "Data": {
                "Invoice": {
                  "Id": "1001",
                  "Status": "{{invoiceStatus}}",
                  "ExternalIdentifier": "local-payment-1"
                },
                "Transaction": {
                  "Status": "{{transactionStatus}}",
                  "PaymentId": "2001"
                }
              }
            }
            """;
    }

    private sealed class UnusedHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            throw new InvalidOperationException("The webhook verifier does not make HTTP requests.");
    }
}
