using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace PremiumposIntegrationApi.Services;

public sealed class PaymentService
{
    private readonly AppDbContext _dbContext;
    private readonly IReadOnlyDictionary<string, IPaymentProvider> _providers;
    private readonly ILogger<PaymentService> _logger;

    public PaymentService(
        AppDbContext dbContext,
        IEnumerable<IPaymentProvider> providers,
        ILogger<PaymentService> logger)
    {
        _dbContext = dbContext;
        _providers = providers.ToDictionary(provider => provider.Name, StringComparer.OrdinalIgnoreCase);
        _logger = logger;
    }

    public sealed record PaymentCreationResult(
        Payment Payment,
        string RedirectUrl,
        string? SerializedLog);

    public async Task<IReadOnlyList<PaymentProviderMethod>> GetPaymentMethodsAsync(
        string providerName,
        string countryCode,
        CancellationToken cancellationToken = default)
    {
        var (normalizedCountry, currency) = GetCountryAndCurrency(countryCode);
        var provider = GetProvider(providerName);
        if (!provider.SupportsCountry(normalizedCountry))
        {
            throw new ArgumentException(
                $"Payment provider '{provider.Name}' does not support country '{normalizedCountry}'.",
                nameof(countryCode));
        }

        var methods = await provider.GetPaymentMethodsAsync(normalizedCountry, cancellationToken);
        return methods
            .Where(method => string.Equals(method.CurrencyIso, currency, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public async Task<PaymentCreationResult> CreatePaymentForOrderAsync(
        string providerName,
        string orderId,
        decimal amount,
        string countryCode,
        string? paymentMethod,
        string returnUrl,
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        if (amount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "The payment amount must be greater than zero.");
        }

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw new ArgumentException("An authenticated tenant is required.", nameof(tenantId));
        }

        var (normalizedCountry, currency) = GetCountryAndCurrency(countryCode);
        var fractionalDigits = currency == "BHD" ? 3 : 2;
        if (amount != decimal.Round(amount, fractionalDigits))
        {
            throw new ArgumentException(
                $"The amount supports at most {fractionalDigits} decimal places for {currency}.",
                nameof(amount));
        }

        var provider = GetProvider(providerName);
        if (!provider.SupportsCountry(normalizedCountry))
        {
            throw new ArgumentException(
                $"Payment provider '{provider.Name}' does not support country '{normalizedCountry}'.",
                nameof(countryCode));
        }

        if (provider.RequiresPaymentMethod && string.IsNullOrWhiteSpace(paymentMethod))
        {
            throw new ArgumentException(
                $"Payment provider '{provider.Name}' requires a payment method.",
                nameof(paymentMethod));
        }

        var payment = new Payment
        {
            OrderId = orderId,
            Provider = provider.Name,
            CountryCode = normalizedCountry,
            Amount = amount,
            Currency = currency,
            TenantId = tenantId,
            Status = PaymentStatus.Pending
        };

        _dbContext.Payments.Add(payment);
        await _dbContext.SaveChangesAsync(cancellationToken);

        var request = new PaymentProviderCreateRequest(
            orderId,
            payment.Id.ToString("D"),
            amount,
            normalizedCountry,
            currency,
            paymentMethod,
            returnUrl,
            tenantId);

        try
        {
            var checkout = await provider.CreatePaymentAsync(request, cancellationToken);
            payment.ProviderInvoiceId = checkout.InvoiceId;
            payment.ProviderPaymentId = checkout.ProviderPaymentId;
            AddPaymentLog(payment, "create", "success", "Hosted checkout created.", checkout.SerializedLog);
            await _dbContext.SaveChangesAsync(cancellationToken);

            return new PaymentCreationResult(payment, checkout.RedirectUrl, checkout.SerializedLog);
        }
        catch (MyFatoorahConfigurationException ex)
        {
            MarkCreateFailed(payment, ex.Message);
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw;
        }
        catch (PaymentProviderConfigurationException ex)
        {
            MarkCreateFailed(payment, ex.Message);
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw;
        }
        catch (PaymentProviderException ex)
        {
            MarkCreateFailed(payment, ex.Message);
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw;
        }
        catch (MyFatoorahApiException ex)
        {
            MarkCreateFailed(payment, ex.Message);
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw;
        }
        catch (MyFatoorahTransportException ex)
        {
            _logger.LogError(
                ex,
                "Payment provider {Provider} could not confirm checkout for order {OrderId}.",
                provider.Name,
                orderId);
            AddPaymentLog(payment, "create", "pending", "The provider response could not be confirmed.");
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw new MyFatoorahApiException(
                "The payment provider response could not be confirmed. Check the payment status before retrying.",
                HttpStatusCode.BadGateway,
                ex);
        }
    }

    public async Task<Payment?> GetPaymentForTenantAsync(
        Guid paymentId,
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        return await _dbContext.Payments.SingleOrDefaultAsync(
            payment => payment.Id == paymentId && payment.TenantId == tenantId,
            cancellationToken);
    }

    public async Task<Payment?> VerifyPaymentAsync(
        Guid localPaymentId,
        string providerPaymentId,
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        var payment = await GetPaymentForTenantAsync(localPaymentId, tenantId, cancellationToken);
        if (payment is null)
        {
            return null;
        }

        if (payment.Provider == "moyassar" &&
            !string.Equals(payment.ProviderPaymentId, providerPaymentId, StringComparison.Ordinal))
        {
            throw new ArgumentException("The provider payment ID does not match the stored payment.");
        }

        var provider = GetProvider(payment.Provider);
        var details = await provider.GetPaymentStatusAsync(
            payment.CountryCode,
            providerPaymentId,
            cancellationToken);

        if ((!string.IsNullOrWhiteSpace(details.InvoiceId) &&
             !string.Equals(details.InvoiceId, payment.ProviderInvoiceId, StringComparison.Ordinal)) ||
            (!string.IsNullOrWhiteSpace(details.Currency) &&
             !string.Equals(details.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase)) ||
            (details.Amount.HasValue && details.Amount.Value != payment.Amount))
        {
            throw new MyFatoorahApiException(
                "The payment details do not match the stored order payment.",
                HttpStatusCode.BadGateway);
        }

        payment.ProviderPaymentId = details.ProviderPaymentId ?? providerPaymentId;
        var oldStatus = payment.Status;
        ApplyStatus(payment, details.Status);
        if (payment.Status != oldStatus)
        {
            AddPaymentLog(
                payment,
                "status-verification",
                payment.Status.ToString().ToLowerInvariant(),
                "Payment status updated from provider payment inquiry.");
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return payment;
    }

    public bool TryVerifyWebhook(
        string providerName,
        byte[] payload,
        string signature,
        out PaymentProviderWebhook? notice)
    {
        notice = null;
        return GetProvider(providerName).TryVerifyWebhook(payload, signature, out notice);
    }

    public async Task<bool> ApplyWebhookAsync(
        string providerName,
        PaymentProviderWebhook notice,
        CancellationToken cancellationToken = default)
    {
        var provider = GetProvider(providerName);
        Payment? payment = null;

        if (!string.IsNullOrWhiteSpace(notice.InvoiceId))
        {
            payment = await _dbContext.Payments.SingleOrDefaultAsync(
                item => item.Provider == provider.Name &&
                        item.ProviderInvoiceId == notice.InvoiceId &&
                        item.CountryCode == notice.CountryCode,
                cancellationToken);
        }

        if (payment is null &&
            Guid.TryParse(notice.ExternalIdentifier, out var localPaymentId))
        {
            payment = await _dbContext.Payments.SingleOrDefaultAsync(
                item => item.Provider == provider.Name &&
                        item.Id == localPaymentId &&
                        item.CountryCode == notice.CountryCode,
                cancellationToken);
        }

        if (payment is null && !string.IsNullOrWhiteSpace(notice.ProviderPaymentId))
        {
            payment = await _dbContext.Payments.SingleOrDefaultAsync(
                item => item.Provider == provider.Name &&
                        item.ProviderPaymentId == notice.ProviderPaymentId &&
                        item.CountryCode == notice.CountryCode,
                cancellationToken);
        }

        if (payment is null)
        {
            return false;
        }

        if (Guid.TryParse(notice.ExternalIdentifier, out var externalPaymentId) &&
            payment.Id != externalPaymentId)
        {
            _logger.LogWarning(
                "Ignoring {Provider} webhook with external-identifier mismatch for local payment {PaymentId}.",
                provider.Name,
                payment.Id);
            return false;
        }

        if (!string.IsNullOrWhiteSpace(notice.InvoiceId) &&
            payment.ProviderInvoiceId is not null &&
            !string.Equals(payment.ProviderInvoiceId, notice.InvoiceId, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "Ignoring {Provider} webhook with invoice mismatch for local payment {PaymentId}.",
                provider.Name,
                payment.Id);
            return false;
        }

        var oldInvoiceId = payment.ProviderInvoiceId;
        payment.ProviderInvoiceId ??= notice.InvoiceId;
        var oldPaymentId = payment.ProviderPaymentId;
        payment.ProviderPaymentId = notice.ProviderPaymentId ?? payment.ProviderPaymentId;
        var oldStatus = payment.Status;
        ApplyStatus(payment, notice.Status);
        if (payment.Status != oldStatus)
        {
            AddPaymentLog(
                payment,
                "webhook",
                payment.Status.ToString().ToLowerInvariant(),
                $"Payment status updated from a verified {provider.Name} webhook.");
        }

        if (payment.Status != oldStatus ||
            payment.ProviderPaymentId != oldPaymentId ||
            payment.ProviderInvoiceId != oldInvoiceId)
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    private IPaymentProvider GetProvider(string? providerName)
    {
        if (!string.IsNullOrWhiteSpace(providerName) &&
            _providers.TryGetValue(providerName.Trim(), out var provider))
        {
            return provider;
        }

        throw new ArgumentException(
            $"Unsupported payment provider '{providerName}'. Configured providers: {string.Join(", ", _providers.Keys)}.",
            nameof(providerName));
    }

    private void MarkCreateFailed(Payment payment, string message)
    {
        payment.Status = PaymentStatus.Failed;
        AddPaymentLog(payment, "create", "failed", message);
    }

    private void ApplyStatus(Payment payment, string status)
    {
        if (string.Equals(status, "paid", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(status, "succeeded", StringComparison.OrdinalIgnoreCase))
        {
            payment.Status = PaymentStatus.Paid;
            return;
        }

        if (payment.Status == PaymentStatus.Paid)
        {
            return;
        }

        payment.Status =
            string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(status, "canceled", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(status, "cancelled", StringComparison.OrdinalIgnoreCase)
                ? PaymentStatus.Failed
                : PaymentStatus.Pending;
    }

    private void AddPaymentLog(
        Payment payment,
        string operation,
        string status,
        string message,
        string? serializedLog = null)
    {
        _dbContext.PaymentLogs.Add(new PaymentLog
        {
            PaymentId = payment.Id,
            Provider = payment.Provider,
            Operation = operation,
            Status = status,
            Message = message,
            SerializedLog = serializedLog ?? JsonSerializer.Serialize(new
            {
                @event = $"payment.{operation}",
                provider = payment.Provider,
                paymentId = payment.Id,
                invoiceId = payment.ProviderInvoiceId,
                orderId = payment.OrderId,
                status,
                timestamp = DateTime.UtcNow
            })
        });
    }

    private static (string CountryCode, string Currency) GetCountryAndCurrency(string? countryCode)
    {
        return countryCode?.Trim().ToUpperInvariant() switch
        {
            "SA" or "SAU" => ("SA", "SAR"),
            "BH" or "BHR" => ("BH", "BHD"),
            _ => throw new ArgumentException("Supported payment countries are SA and BH.", nameof(countryCode))
        };
    }
}
