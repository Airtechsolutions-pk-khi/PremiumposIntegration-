using System.Net.Http.Json;

namespace PremiumposIntegrationApi.Services;

public class PaymentService
{
    private readonly PaymentRepository _payments;
    private readonly MoyassarClient _moyassarClient;
    private readonly MyFatoorahClient _myFatoorahClient;
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly HttpClient _foodCarrierClient;

    public PaymentService(
        PaymentRepository payments,
        MoyassarClient moyassarClient,
        MyFatoorahClient myFatoorahClient,
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory)
    {
        _payments = payments;
        _moyassarClient = moyassarClient;
        _myFatoorahClient = myFatoorahClient;
        _configuration = configuration;
        _httpClientFactory = httpClientFactory;

        _foodCarrierClient = _httpClientFactory.CreateClient("foodCarrier");
        _foodCarrierClient.BaseAddress = new Uri(_configuration["FoodCarrier:BaseUrl"]);
        _foodCarrierClient.DefaultRequestHeaders.Add("X-Internal-Secret", _configuration["FoodCarrier:ApiKey"]);
    }


    ///// ////////////My Fatoorah/////////////////////////



    public async Task<(string PaymentId, string RedirectUrl)> CreateInvoiceForOrderAsync(
      string orderId, decimal amountSar, string currency,
      string? successUrlOverride = null,
      string? backUrlOverride = null)
    {
        long amountHalalas = (long)(amountSar * 100);

        var successUrl = !string.IsNullOrWhiteSpace(successUrlOverride)
            ? successUrlOverride
            : $"{_configuration["Moyassar:FrontendBaseUrl"]}/payment/result?orderId={orderId}";

        var backUrl = !string.IsNullOrWhiteSpace(backUrlOverride)
            ? backUrlOverride
            : $"{_configuration["Moyassar:FrontendBaseUrl"]}/payment/result?orderId={orderId}";

        var invoice = await _moyassarClient.CreateInvoiceAsync(
            amountHalalas,
            currency,
            $"Order {orderId}",
            callbackUrl: $"{_configuration["Moyassar:BaseUrl"]}/api/payments/webhook",
            successUrl: successUrl,
            backUrl: backUrl,
            expiredAtUtc: DateTime.UtcNow.AddMinutes(30),
            metadata: new Dictionary<string, string> { ["order_id"] = orderId });

        var payment = new Payment
        {
            OrderId = orderId,
            ProviderInvoiceId = invoice.Id,
            Amount = amountSar,
            Status = PaymentStatus.Initiated,
            CreatedAt = DateTime.UtcNow
        };

        var newId = await _payments.CreateAsync(payment);
        payment.Id = newId;

        return (payment.Id.ToString(), invoice.Url);
    }

    public async Task SyncFromVerifiedMyFatoorahPaymentAsync(MyFatoorahClient.PaymentDetails details)
    {
        // Prefer InvoiceId (stable), fall back to paymentId.
        var payment = await _payments.GetByProviderInvoiceIdAsync(details.InvoiceId);

        if (payment == null) return;

        // Never downgrade a Paid payment (doc golden rule).
        if (payment.Status == PaymentStatus.Paid) return;

        var newStatus = MapMyFatoorahStatus(details.InvoiceStatus, details.TransactionStatus);

        // Amount/currency sanity check — only mark Paid if it matches what we stored.
        if (newStatus == PaymentStatus.Paid &&
     (details.Amount is null || details.Amount.Value != payment.Amount))
        {
            return; // don't flip to Paid on amount mismatch
        }

        payment.Status = newStatus;
        await _payments.UpdateStatusAsync(payment.Id, newStatus);

        var orderId = payment.OrderId;
        await _foodCarrierClient.PutAsync(
            $"orders/{orderId}/payment-status",
            JsonContent.Create(new { ProviderPaymentId = details.PaymentId, Status = newStatus.ToString().ToLower() }));
    }

    private static PaymentStatus MapMyFatoorahStatus(string? invoiceStatus, string? transactionStatus) =>
        (string.Equals(invoiceStatus, "PAID", StringComparison.OrdinalIgnoreCase) &&
         string.Equals(transactionStatus, "SUCCESS", StringComparison.OrdinalIgnoreCase))
            ? PaymentStatus.Paid
            : (string.Equals(transactionStatus, "FAILED", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(transactionStatus, "CANCELED", StringComparison.OrdinalIgnoreCase))
                ? PaymentStatus.Failed
                : PaymentStatus.Pending;





    ///// ////////////Moyassar /////////////////////////

    public async Task<(string PaymentId, string RedirectUrl)> CreateMyFatoorahPaymentForOrderAsync(
    string orderId,
    decimal amountSar,
    string currency,          // "SAR"
    string paymentMethod,     // ApiName from GET /v3/payment-methods, e.g. "CARD"
    string countryCode,       // "SA"
    string? returnUrlOverride = null)
    {
        var returnUrl = !string.IsNullOrWhiteSpace(returnUrlOverride)
            ? returnUrlOverride
            : $"{_configuration["Moyassar:FrontendBaseUrl"]}/payment/result?orderId={orderId}";

        // Use a stable external identifier = your orderId, so webhook can map back.
        var checkout = await _myFatoorahClient.CreatePaymentAsync(
            countryCode: countryCode,
            externalIdentifier: orderId,
            amount: amountSar,
            currency: currency,
            paymentMethod: paymentMethod,
            returnUrl: returnUrl);

        var payment = new Payment
        {
            OrderId = orderId,
            ProviderInvoiceId = checkout.InvoiceId,
            Amount = amountSar,
            Status = PaymentStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        var newId = await _payments.CreateAsync(payment);
        payment.Id = newId;

        return (payment.Id.ToString(), checkout.PaymentUrl);
    }
    public async Task SyncFromVerifiedInvoiceAsync(MoyasarInvoice invoice)
    {
        var payment = await _payments.GetByProviderInvoiceIdAsync(invoice.Id);
        if (payment == null) return;

        // Idempotency: already terminal, nothing to do.
        if (payment.Status == PaymentStatus.Paid || payment.Status == PaymentStatus.Failed)
            return;

        payment.Status = invoice.Status switch
        {
            "paid" => PaymentStatus.Paid,
            "failed" => PaymentStatus.Failed,
            "expired" => PaymentStatus.Expired,
            "canceled" => PaymentStatus.Cancelled,
            "refunded" => PaymentStatus.Refunded,
            _ => PaymentStatus.Pending
        };

        await _payments.UpdateStatusAsync(payment.Id, payment.Status);

        var orderId = invoice.Metadata != null && invoice.Metadata.TryGetValue("order_id", out var oid)
            ? oid : payment.OrderId;

        // Sync back to FoodCarrier — the actual order confirmation lives there.
        var content = JsonContent.Create(new
        {
            ProviderPaymentId = invoice.Id,
            Status = payment.Status.ToString().ToLower()
        });

        await _foodCarrierClient.PutAsync(
            $"orders/{orderId}/payment-status",
            content);
    }

    public async Task<Payment> GetLatestPaymentForOrderAsync(string orderId)
    {
        return await _payments.GetLatestByOrderIdAsync(orderId);
    }

    public async Task<bool> RefundPaymentAsync(string orderId, string? providerPaymentId, string reason)
    {
        var payment = await _payments.GetByOrderIdAndProviderIdAsync(orderId, providerPaymentId);

        if (payment == null) return false;

        // Call Moyasar refund API
        var refundResult = await _moyassarClient.RefundInvoiceAsync(payment.ProviderInvoiceId, reason);

        if (refundResult)
        {
            await _payments.UpdateStatusAsync(payment.Id, PaymentStatus.Refunding);

            // Notify FoodCarrier
            var content = JsonContent.Create(new
            {
                ProviderPaymentId = payment.ProviderInvoiceId,
                Status = "refunding"
            });

            await _foodCarrierClient.PutAsync(
                $"orders/{orderId}/payment-status",
                content);
        }

        return refundResult;
    }
}