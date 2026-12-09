using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PremiumposIntegrationApi.Services;

public class MoyassarClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;

    public MoyassarClient(IHttpClientFactory httpClientFactory, IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
    }

    public record CreatePaymentResult(bool IsSuccess, string? ProviderPaymentId, string? RedirectUrl, string? ErrorMessage, string SerializedLog);

    public async Task<CreatePaymentResult> CreatePaymentAsync(
        string orderId,
        decimal amount,
        string returnUrl,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        var client = _httpClientFactory.CreateClient("moyassar");
        var apiKey = GetApiKey();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(apiKey)));

        var cardName = _configuration["Moyassar:TestCard:Name"] ?? "Test User";
        var cardNumber = _configuration["Moyassar:TestCard:Number"] ?? "4111111111111111";
        var cardCvc = _configuration["Moyassar:TestCard:Cvc"] ?? "123";
        var cardMonth = _configuration["Moyassar:TestCard:Month"] ?? "05";
        var cardYear = _configuration["Moyassar:TestCard:Year"] ?? "2026";

        var payload = new
        {
            amount = (int)(amount * 100),
            currency = "SAR",
            description = $"Payment for order {orderId}",
            callback_url = returnUrl,
            metadata = new { orderId, tenantId },
            source = new
            {
                type = "creditcard",
                name = cardName,
                number = cardNumber,
                cvc = cardCvc,
                month = cardMonth,
                year = cardYear
            }
        };

        var requestLog = new
        {
            operation = "create_payment",
            provider = "moyassar",
            endpoint = "/v1/payments",
            tenantId,
            orderId,
            amount,
            currency = "SAR",
            timestamp = DateTime.UtcNow
        };

        try
        {
            var response = await client.PostAsJsonAsync("/v1/payments", payload, cancellationToken);
            using (response)
            {
                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    var failureLog = new
                    {
                        requestLog,
                        statusCode = (int)response.StatusCode,
                        result = "failed",
                        errorMessage = "Moyassar rejected the payment creation request."
                    };

                    return new CreatePaymentResult(false, null, null, "Payment creation failed", JsonSerializer.Serialize(failureLog));
                }

                var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(responseBody);
                var providerId = GetStringValue(json, "id");
                var redirect = GetStringValue(json, "checkout_url") ?? returnUrl;
                if (string.IsNullOrWhiteSpace(providerId))
                {
                    return new CreatePaymentResult(
                        false,
                        null,
                        null,
                        "Moyassar response did not include a payment ID.",
                        JsonSerializer.Serialize(new { requestLog, result = "failed", statusCode = (int)response.StatusCode }));
                }

                var successLog = new
                {
                    requestLog,
                    statusCode = (int)response.StatusCode,
                    result = "success",
                    providerPaymentId = providerId
                };

                return new CreatePaymentResult(true, providerId, redirect, null, JsonSerializer.Serialize(successLog));
            }
        }
        catch (HttpRequestException ex)
        {
            var errorLog = new
            {
                requestLog,
                result = "failed",
                error = ex.GetType().Name
            };

            return new CreatePaymentResult(false, null, null, "Payment creation failed", JsonSerializer.Serialize(errorLog));
        }
        catch (JsonException)
        {
            return new CreatePaymentResult(
                false,
                null,
                null,
                "Moyassar returned an invalid response.",
                JsonSerializer.Serialize(new { requestLog, result = "failed", error = "invalid_response" }));
        }
    }

    public async Task<string?> GetPaymentStatusAsync(
        string providerPaymentId,
        CancellationToken cancellationToken = default)
    {
        var client = _httpClientFactory.CreateClient("moyassar");
        var apiKey = GetApiKey();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(apiKey)));

        using var response = await client.GetAsync(
            $"/v1/payments/{Uri.EscapeDataString(providerPaymentId)}",
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await response.Content.ReadFromJsonAsync<Dictionary<string, object?>>(
            cancellationToken: cancellationToken);
        return json?.GetValueOrDefault("status")?.ToString();
    }

    public bool VerifyWebhook(byte[] payloadBody, string signatureHeader)
    {
        var secret = _configuration["Moyassar:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(signatureHeader))
        {
            return false;
        }

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = Convert.ToHexString(hmac.ComputeHash(payloadBody)).ToLowerInvariant();
        var normalizedSignature = signatureHeader.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)
            ? signatureHeader["sha256=".Length..]
            : signatureHeader;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(hash),
            Encoding.UTF8.GetBytes(normalizedSignature.ToLowerInvariant()));
    }

    private string GetApiKey()
    {
        var apiKey = _configuration["Moyassar:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            apiKey = Environment.GetEnvironmentVariable("MOYASAR_API_KEY");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new PaymentProviderConfigurationException("Moyassar API key is not configured.");
        }

        return apiKey;
    }

    private static string? GetStringValue(Dictionary<string, JsonElement>? json, string key)
    {
        if (json is null || !json.TryGetValue(key, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }
}
