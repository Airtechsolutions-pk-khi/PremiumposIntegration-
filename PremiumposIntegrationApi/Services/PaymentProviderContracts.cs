namespace PremiumposIntegrationApi.Services;

public sealed record PaymentProviderMethod(
    string Name,
    string ApiName,
    string CurrencyIso,
    string? LogoUrl);

public sealed record PaymentProviderCheckout(
    string? InvoiceId,
    string? ProviderPaymentId,
    string RedirectUrl,
    string? SerializedLog = null);

public sealed record PaymentProviderStatus(
    string? InvoiceId,
    string Status,
    string? ProviderPaymentId,
    string? Currency,
    decimal? Amount);

public sealed record PaymentProviderWebhook(
    string CountryCode,
    string? InvoiceId,
    string? ExternalIdentifier,
    string? ProviderPaymentId,
    string Status);

public sealed record PaymentProviderCreateRequest(
    string OrderId,
    string ExternalIdentifier,
    decimal Amount,
    string CountryCode,
    string Currency,
    string? PaymentMethod,
    string ReturnUrl,
    string TenantId);

public interface IPaymentProvider
{
    string Name { get; }

    bool RequiresPaymentMethod { get; }

    bool SupportsCountry(string countryCode);

    Task<IReadOnlyList<PaymentProviderMethod>> GetPaymentMethodsAsync(
        string countryCode,
        CancellationToken cancellationToken = default);

    Task<PaymentProviderCheckout> CreatePaymentAsync(
        PaymentProviderCreateRequest request,
        CancellationToken cancellationToken = default);

    Task<PaymentProviderStatus> GetPaymentStatusAsync(
        string countryCode,
        string providerPaymentId,
        CancellationToken cancellationToken = default);

    bool TryVerifyWebhook(
        byte[] payload,
        string signature,
        out PaymentProviderWebhook? notice);
}

public sealed class PaymentProviderException : Exception
{
    public PaymentProviderException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public sealed class PaymentProviderConfigurationException : Exception
{
    public PaymentProviderConfigurationException(string message) : base(message)
    {
    }
}
