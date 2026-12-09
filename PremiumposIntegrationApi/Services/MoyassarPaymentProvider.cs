using PremiumposIntegrationApi.Services;
using System.Text.Json;

public sealed class MoyassarPaymentProvider : IPaymentProvider
{
    private readonly MoyassarClient _client;
    private readonly ILogger<MoyassarPaymentProvider> _logger; // optional

    public MoyassarPaymentProvider(MoyassarClient client)
    {
        _client = client;
    }

    public string Name => "moyassar";
    public bool RequiresPaymentMethod => false;
    public bool SupportsCountry(string countryCode) =>
        string.Equals(countryCode, "SA", StringComparison.OrdinalIgnoreCase);

    public Task<IReadOnlyList<PaymentProviderMethod>> GetPaymentMethodsAsync(
        string countryCode, CancellationToken cancellationToken = default)
    {
        if (!string.Equals(countryCode, "SA", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Moyassar payments are currently configured for Saudi Arabia only.", nameof(countryCode));

        IReadOnlyList<PaymentProviderMethod> methods = [new PaymentProviderMethod("Credit Card", "creditcard", "SAR", null)];
        return Task.FromResult(methods);
    }

    public async Task<PaymentProviderCheckout> CreatePaymentAsync(
        PaymentProviderCreateRequest request, CancellationToken cancellationToken = default)
    {
        if (request.CountryCode != "SA" || request.Currency != "SAR")
            throw new ArgumentException("Moyassar payments are currently configured for SAR in Saudi Arabia.", nameof(request));

        var amountInHalalas = (long)Math.Round(request.Amount * 100m, MidpointRounding.AwayFromZero);

        var invoice = await _client.CreateInvoiceAsync(
            amountInHalalas,
            "SAR",
            $"Order {request.OrderId}",
            callbackUrl: request.ReturnUrl,
            successUrl: request.ReturnUrl,
            backUrl: request.ReturnUrl,
            expiredAtUtc: DateTime.UtcNow.AddHours(1),
            metadata: new Dictionary<string, string>
            {
                ["order_id"] = request.OrderId,
                ["tenant_id"] = request.TenantId ?? ""
            });

        if (string.IsNullOrWhiteSpace(invoice.Id) || string.IsNullOrWhiteSpace(invoice.Url))
            throw new PaymentProviderException("Moyassar invoice creation returned no id/url.");

        return new PaymentProviderCheckout(
            null,
            invoice.Id,
            invoice.Url,
            null);
    }

    public async Task<PaymentProviderStatus> GetPaymentStatusAsync(
        string countryCode, string providerPaymentId, CancellationToken cancellationToken = default)
    {
        if (countryCode != "SA")
            throw new ArgumentException("Moyassar payments are currently configured for Saudi Arabia only.", nameof(countryCode));

        var invoice = await _client.FetchInvoiceAsync(providerPaymentId);
        if (string.IsNullOrWhiteSpace(invoice.Status))
            throw new PaymentProviderException("Moyassar invoice status could not be retrieved.");

        return new PaymentProviderStatus(null, invoice.Status, providerPaymentId, invoice.Currency ?? "SAR", null);
    }

    public bool TryVerifyWebhook(byte[] payload, string signature, out PaymentProviderWebhook? notice)
    {
        notice = null;
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;

            // Moyasar webhooks are secured via secret_token in the body
            if (!_client.VerifyWebhookSecret(root))
                return false;

            if (!TryGetString(root, "id", out var paymentId) ||
                !TryGetString(root, "status", out var status))
                return false;

            notice = new PaymentProviderWebhook("SA", null, null, paymentId, status);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetString(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind != JsonValueKind.Null)
            {
                value = property.Value.ToString();
                return !string.IsNullOrWhiteSpace(value);
            }
        }
        return false;
    }
}