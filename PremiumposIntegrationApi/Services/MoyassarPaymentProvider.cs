using System.Text.Json;

namespace PremiumposIntegrationApi.Services;

public sealed class MoyassarPaymentProvider : IPaymentProvider
{
    private readonly MoyassarClient _client;

    public MoyassarPaymentProvider(MoyassarClient client)
    {
        _client = client;
    }

    public string Name => "moyassar";

    public bool RequiresPaymentMethod => false;

    public bool SupportsCountry(string countryCode) =>
        string.Equals(countryCode, "SA", StringComparison.OrdinalIgnoreCase);

    public Task<IReadOnlyList<PaymentProviderMethod>> GetPaymentMethodsAsync(
        string countryCode,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(countryCode, "SA", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Moyassar payments are currently configured for Saudi Arabia only.", nameof(countryCode));
        }

        IReadOnlyList<PaymentProviderMethod> methods =
        [
            new PaymentProviderMethod("Credit Card", "creditcard", "SAR", null)
        ];
        return Task.FromResult(methods);
    }

    public async Task<PaymentProviderCheckout> CreatePaymentAsync(
        PaymentProviderCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.CountryCode != "SA" || request.Currency != "SAR")
        {
            throw new ArgumentException("Moyassar payments are currently configured for SAR in Saudi Arabia.", nameof(request));
        }

        var result = await _client.CreatePaymentAsync(
            request.OrderId,
            request.Amount,
            request.ReturnUrl,
            request.TenantId,
            cancellationToken);

        if (!result.IsSuccess || string.IsNullOrWhiteSpace(result.ProviderPaymentId) ||
            string.IsNullOrWhiteSpace(result.RedirectUrl))
        {
            throw new PaymentProviderException(result.ErrorMessage ?? "Moyassar payment creation failed.");
        }

        return new PaymentProviderCheckout(
            null,
            result.ProviderPaymentId,
            result.RedirectUrl,
            result.SerializedLog);
    }

    public async Task<PaymentProviderStatus> GetPaymentStatusAsync(
        string countryCode,
        string providerPaymentId,
        CancellationToken cancellationToken = default)
    {
        if (countryCode != "SA")
        {
            throw new ArgumentException("Moyassar payments are currently configured for Saudi Arabia only.", nameof(countryCode));
        }

        var status = await _client.GetPaymentStatusAsync(providerPaymentId, cancellationToken);
        if (string.IsNullOrWhiteSpace(status))
        {
            throw new PaymentProviderException("Moyassar payment status could not be retrieved.");
        }

        return new PaymentProviderStatus(
            null,
            status,
            providerPaymentId,
            "SAR",
            null);
    }

    public bool TryVerifyWebhook(byte[] payload, string signature, out PaymentProviderWebhook? notice)
    {
        notice = null;
        if (!_client.VerifyWebhook(payload, signature))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (!TryGetString(root, "id", out var paymentId) ||
                !TryGetString(root, "status", out var status))
            {
                return false;
            }

            notice = new PaymentProviderWebhook(
                "SA",
                null,
                null,
                paymentId,
                status);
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
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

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
