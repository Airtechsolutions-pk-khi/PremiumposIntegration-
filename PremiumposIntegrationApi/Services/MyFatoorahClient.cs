using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PremiumposIntegrationApi.Services;

public sealed class MyFatoorahClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;

    public MyFatoorahClient(IHttpClientFactory httpClientFactory, IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
    }

    public sealed record PaymentMethod(string Name, string ApiName, string CurrencyIso, string? LogoUrl);

    public sealed record CheckoutResult(string InvoiceId, string? PaymentId, string PaymentUrl);

    public sealed record PaymentDetails(
        string InvoiceId,
        string InvoiceStatus,
        string? PaymentId,
        string? TransactionStatus,
        string? Currency,
        decimal? Amount);

    public sealed record WebhookNotice(
        string CountryCode,
        string EventName,
        string? InvoiceId,
        string? InvoiceStatus,
        string? ExternalIdentifier,
        string? PaymentId,
        string? TransactionStatus);

    public async Task<IReadOnlyList<PaymentMethod>> GetPaymentMethodsAsync(
        string countryCode,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync<PaymentMethodsResponse>(
            countryCode,
            HttpMethod.Get,
            "/v3/payment-methods",
            null,
            cancellationToken);

        if (response.Data?.PaymentMethods is null)
        {
            throw new MyFatoorahApiException(
                "MyFatoorah returned a successful response without payment methods.",
                HttpStatusCode.BadGateway);
        }

        return response.Data.PaymentMethods
            .Select(method => new PaymentMethod(
                method.Name ?? string.Empty,
                method.ApiName ?? string.Empty,
                method.CurrencyIso ?? string.Empty,
                method.LogoUrl))
            .Where(method => !string.IsNullOrWhiteSpace(method.ApiName))
            .ToArray();
    }

    public async Task<CheckoutResult> CreatePaymentAsync(
        string countryCode,
        string externalIdentifier,
        decimal amount,
        string currency,
        string paymentMethod,
        string returnUrl,
        CancellationToken cancellationToken = default)
    {
        var requestBody = new
        {
            PaymentMethod = paymentMethod,
            Order = new
            {
                Amount = amount,
                Currency = currency,
                ExternalIdentifier = externalIdentifier
            },
            IntegrationUrls = new
            {
                Redirection = returnUrl
            }
        };

        var response = await SendAsync<CreatePaymentResponse>(
            countryCode,
            HttpMethod.Post,
            "/v3/payments",
            requestBody,
            cancellationToken);

        var data = response.Data;
        if (data is null ||
            string.IsNullOrWhiteSpace(data.InvoiceId) ||
            string.IsNullOrWhiteSpace(data.PaymentUrl) ||
            !Uri.TryCreate(data.PaymentUrl, UriKind.Absolute, out var paymentUri) ||
            paymentUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new MyFatoorahApiException(
                "MyFatoorah returned an incomplete or invalid checkout response.",
                HttpStatusCode.BadGateway);
        }

        return new CheckoutResult(data.InvoiceId, data.PaymentId, data.PaymentUrl);
    }

    public async Task<PaymentDetails> GetPaymentDetailsAsync(
        string countryCode,
        string paymentId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(paymentId) || paymentId.Length > 100)
        {
            throw new ArgumentException("A valid MyFatoorah payment ID is required.", nameof(paymentId));
        }

        var response = await SendAsync<PaymentDetailsResponse>(
            countryCode,
            HttpMethod.Get,
            $"/v3/payments/{Uri.EscapeDataString(paymentId)}",
            null,
            cancellationToken);

        var data = response.Data;
        if (data?.Invoice is null)
        {
            throw new MyFatoorahApiException(
                "MyFatoorah returned payment details without invoice information.",
                HttpStatusCode.BadGateway);
        }

        return new PaymentDetails(
            data.Invoice.Id ?? string.Empty,
            data.Invoice.Status ?? string.Empty,
            data.Transaction?.PaymentId,
            data.Transaction?.Status,
            data.Amount?.BaseCurrency,
            ParseAmount(data.Amount?.ValueInBaseCurrency));
    }

    public bool TryVerifyWebhook(
        byte[] payload,
        string signature,
        out WebhookNotice? notice)
    {
        notice = null;
        if (string.IsNullOrWhiteSpace(signature))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (!TryGet(root, "Event", out var eventElement) ||
                !TryGet(eventElement, "Name", out var eventNameElement) ||
                !TryGet(eventElement, "CountryIsoCode", out var countryElement) ||
                !TryGet(root, "Data", out var dataElement) ||
                !TryGet(dataElement, "Invoice", out var invoiceElement) ||
                !TryGet(dataElement, "Transaction", out var transactionElement))
            {
                return false;
            }

            var countryCode = NormalizeWebhookCountry(countryElement.ToString());
            var eventName = eventNameElement.ToString();
            if (countryCode is null ||
                !string.Equals(eventName, "PAYMENT_STATUS_CHANGED", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var invoiceId = ReadString(invoiceElement, "Id");
            var invoiceStatus = ReadString(invoiceElement, "Status");
            var externalIdentifier = ReadString(invoiceElement, "ExternalIdentifier");
            var paymentId = ReadString(transactionElement, "PaymentId");
            var transactionStatus = ReadString(transactionElement, "Status");

            var canonical = string.Join(",",
                $"Invoice.Id={invoiceId ?? string.Empty}",
                $"Invoice.Status={invoiceStatus ?? string.Empty}",
                $"Transaction.Status={transactionStatus ?? string.Empty}",
                $"Transaction.PaymentId={paymentId ?? string.Empty}",
                $"Invoice.ExternalIdentifier={externalIdentifier ?? string.Empty}");

            var secret = GetCountrySetting(countryCode, "WebhookSecret");
            if (string.IsNullOrWhiteSpace(secret))
            {
                return false;
            }

            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            var expected = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical)));
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(expected),
                    Encoding.UTF8.GetBytes(signature.Trim())))
            {
                return false;
            }

            notice = new WebhookNotice(
                countryCode,
                eventName,
                invoiceId,
                invoiceStatus,
                externalIdentifier,
                paymentId,
                transactionStatus);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<TResponse> SendAsync<TResponse>(
        string countryCode,
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken)
        where TResponse : MyFatoorahResponse
    {
        var normalizedCountry = NormalizeCountry(countryCode);
        var baseUrl = GetCountrySetting(normalizedCountry, "BaseUrl");
        var apiKey = GetCountrySetting(normalizedCountry, "ApiKey");

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrWhiteSpace(apiKey))
        {
            throw new MyFatoorahConfigurationException(
                $"MyFatoorah is not configured for country '{normalizedCountry}'.");
        }

        var client = _httpClientFactory.CreateClient("myfatoorah");
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new MyFatoorahTransportException("MyFatoorah could not be reached.", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MyFatoorahTransportException("MyFatoorah request timed out.", ex);
        }

        using (response)
        {
            string responseBody;
            try
            {
                responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                throw new MyFatoorahTransportException("MyFatoorah response could not be read.", ex);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new MyFatoorahApiException(
                    $"MyFatoorah request failed with HTTP {(int)response.StatusCode}.",
                    HttpStatusCode.BadGateway);
            }

            TResponse? result;
            try
            {
                result = JsonSerializer.Deserialize<TResponse>(responseBody, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new MyFatoorahApiException(
                    "MyFatoorah returned an invalid response.",
                    HttpStatusCode.BadGateway,
                    ex);
            }

            if (result is null || !result.IsSuccess)
            {
                var message = result?.Message;
                var validationErrors = result?.ValidationErrors?
                    .Where(error => !string.IsNullOrWhiteSpace(error.Error))
                    .Select(error => error.Error);
                var details = validationErrors is null ? null : string.Join("; ", validationErrors);
                var errorMessage = string.Join(" ", new[] { message, details }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));

                throw new MyFatoorahApiException(
                    string.IsNullOrWhiteSpace(errorMessage)
                        ? "MyFatoorah could not complete the request."
                        : errorMessage,
                    HttpStatusCode.BadGateway);
            }

            return result;
        }
    }

    private string GetCountrySetting(string countryCode, string setting)
    {
        return _configuration[$"MyFatoorah:Countries:{countryCode}:{setting}"] ?? string.Empty;
    }

    private static string NormalizeCountry(string? countryCode)
    {
        return countryCode?.Trim().ToUpperInvariant() switch
        {
            "SA" or "SAU" => "SA",
            "BH" or "BHR" => "BH",
            "KW" or "KWT" => "KW", // <-- ADD THIS FOR YOUR TEST
            _ => throw new ArgumentException("Supported MyFatoorah countries are SA, BH, and KW.", nameof(countryCode))
        };
    }

    private static string? NormalizeWebhookCountry(string? countryCode)
    {
        return countryCode?.Trim().ToUpperInvariant() switch
        {
            "SA" or "SAU" => "SA",
            "BH" or "BHR" => "BH",
            "KW" or "KWT" => "KW", // <-- ADD THIS
            _ => null
        };
    }

    private static bool TryGet(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            value = default;
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        return TryGet(element, propertyName, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ToString()
            : null;
    }

    private static decimal? ParseAmount(string? value)
    {
        return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
            ? amount
            : null;
    }

    public class MyFatoorahResponse
    {
        public bool IsSuccess { get; set; }
        public string? Message { get; set; }
        public List<ValidationError>? ValidationErrors { get; set; }
    }

    public sealed class PaymentMethodsResponse : MyFatoorahResponse
    {
        public PaymentMethodsData? Data { get; set; }
    }

    public sealed class PaymentMethodsData
    {
        public List<PaymentMethodItem>? PaymentMethods { get; set; }
    }

    public sealed class PaymentMethodItem
    {
        public string? Name { get; set; }
        public string? ApiName { get; set; }
        public string? CurrencyIso { get; set; }
        public string? LogoUrl { get; set; }
    }

    public sealed class CreatePaymentResponse : MyFatoorahResponse
    {
        public CheckoutData? Data { get; set; }
    }

    public sealed class CheckoutData
    {
        public string? InvoiceId { get; set; }
        public string? PaymentId { get; set; }

        [JsonPropertyName("PaymentURL")]
        public string? PaymentUrl { get; set; }
    }

    public sealed class PaymentDetailsResponse : MyFatoorahResponse
    {
        public PaymentDetailsData? Data { get; set; }
    }

    public sealed class PaymentDetailsData
    {
        public InvoiceData? Invoice { get; set; }
        public TransactionData? Transaction { get; set; }
        public AmountData? Amount { get; set; }
    }

    public sealed class InvoiceData
    {
        public string? Id { get; set; }
        public string? Status { get; set; }
    }

    public sealed class TransactionData
    {
        public string? PaymentId { get; set; }
        public string? Status { get; set; }
    }

    public sealed class AmountData
    {
        public string? BaseCurrency { get; set; }
        public string? ValueInBaseCurrency { get; set; }
    }

    public sealed class ValidationError
    {
        public string? Name { get; set; }
        public string? Error { get; set; }
    }
}

public sealed class MyFatoorahApiException : Exception
{
    public MyFatoorahApiException(
        string message,
        HttpStatusCode statusCode,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }

    public HttpStatusCode StatusCode { get; }
}

public sealed class MyFatoorahConfigurationException : Exception
{
    public MyFatoorahConfigurationException(string message) : base(message)
    {
    }
}

public sealed class MyFatoorahTransportException : Exception
{
    public MyFatoorahTransportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
