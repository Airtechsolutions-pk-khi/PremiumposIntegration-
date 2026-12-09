namespace PremiumposIntegrationApi.Services;

public sealed class MyFatoorahPaymentProvider : IPaymentProvider
{
    private readonly MyFatoorahClient _client;

    public MyFatoorahPaymentProvider(MyFatoorahClient client)
    {
        _client = client;
    }

    public string Name => "myfatoorah";

    public bool RequiresPaymentMethod => true;

    public bool SupportsCountry(string countryCode) =>
        countryCode is "SA" or "BH";

    public async Task<IReadOnlyList<PaymentProviderMethod>> GetPaymentMethodsAsync(
        string countryCode,
        CancellationToken cancellationToken = default)
    {
        var methods = await _client.GetPaymentMethodsAsync(countryCode, cancellationToken);
        return methods
            .Select(method => new PaymentProviderMethod(
                method.Name,
                method.ApiName,
                method.CurrencyIso,
                method.LogoUrl))
            .ToArray();
    }

    public async Task<PaymentProviderCheckout> CreatePaymentAsync(
        PaymentProviderCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.PaymentMethod))
        {
            throw new ArgumentException("A MyFatoorah payment method is required.", nameof(request));
        }

        var checkout = await _client.CreatePaymentAsync(
            request.CountryCode,
            request.ExternalIdentifier,
            request.Amount,
            request.Currency,
            request.PaymentMethod,
            request.ReturnUrl,
            cancellationToken);

        return new PaymentProviderCheckout(
            checkout.InvoiceId,
            checkout.PaymentId,
            checkout.PaymentUrl);
    }

    public async Task<PaymentProviderStatus> GetPaymentStatusAsync(
        string countryCode,
        string providerPaymentId,
        CancellationToken cancellationToken = default)
    {
        var details = await _client.GetPaymentDetailsAsync(countryCode, providerPaymentId, cancellationToken);
        var status = string.Equals(details.InvoiceStatus, "PAID", StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(details.TransactionStatus, "SUCCESS", StringComparison.OrdinalIgnoreCase)
            ? "paid"
            : string.Equals(details.TransactionStatus, "FAILED", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(details.TransactionStatus, "CANCELED", StringComparison.OrdinalIgnoreCase)
                ? "failed"
                : "pending";

        return new PaymentProviderStatus(
            details.InvoiceId,
            status,
            details.PaymentId,
            details.Currency,
            details.Amount);
    }

    public bool TryVerifyWebhook(byte[] payload, string signature, out PaymentProviderWebhook? notice)
    {
        notice = null;
        if (!_client.TryVerifyWebhook(payload, signature, out var verified) || verified is null)
        {
            return false;
        }

        var status = string.Equals(verified.InvoiceStatus, "PAID", StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(verified.TransactionStatus, "SUCCESS", StringComparison.OrdinalIgnoreCase)
            ? "paid"
            : string.Equals(verified.TransactionStatus, "FAILED", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(verified.TransactionStatus, "CANCELED", StringComparison.OrdinalIgnoreCase)
                ? "failed"
                : "pending";

        notice = new PaymentProviderWebhook(
            verified.CountryCode,
            verified.InvoiceId,
            verified.ExternalIdentifier,
            verified.PaymentId,
            status);
        return true;
    }
}
