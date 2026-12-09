using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PremiumposIntegrationApi.Services;

namespace PremiumposIntegrationApi.Controllers;

[ApiController]
[Route("api/payments")]
[Authorize]
public sealed class PaymentsController : ControllerBase
{
    private readonly PaymentService _paymentService;

    public PaymentsController(PaymentService paymentService)
    {
        _paymentService = paymentService;
    }

    [HttpGet("methods")]
    public async Task<IActionResult> GetPaymentMethods(
        [FromQuery] string provider = "moyassar",
        [FromQuery, Required] string countryCode = "SA",
        CancellationToken cancellationToken = default)
    {
        try
        {
            var methods = await _paymentService.GetPaymentMethodsAsync(provider, countryCode, cancellationToken);
            return Ok(new
            {
                provider = provider.ToLowerInvariant(),
                countryCode = countryCode.ToUpperInvariant(),
                paymentMethods = methods
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
        catch (MyFatoorahConfigurationException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                success = false,
                message = "MyFatoorah is not configured for the requested country."
            });
        }
        catch (PaymentProviderConfigurationException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                success = false,
                message = "The selected payment provider is not configured."
            });
        }
        catch (MyFatoorahTransportException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                success = false,
                message = "The payment provider could not be reached. Please retry."
            });
        }
        catch (PaymentProviderException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { success = false, message = ex.Message });
        }
        catch (MyFatoorahApiException ex)
        {
            return StatusCode((int)ex.StatusCode, new { success = false, message = ex.Message });
        }
    }

    [HttpPost("create")]
    public async Task<IActionResult> Create(
        [FromBody] CreatePaymentRequest request,
        CancellationToken cancellationToken)
    {
        var tenantId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return Unauthorized(new
            {
                success = false,
                message = "Unauthorized request. Send a valid X-Secret-Key header."
            });
        }

        if (!IsValidReturnUrl(request.ReturnUrl))
        {
            return BadRequest(new
            {
                success = false,
                message = "returnUrl must be an absolute HTTPS URL (HTTP is allowed for localhost development)."
            });
        }

        try
        {
            var result = await _paymentService.CreatePaymentForOrderAsync(
                request.Provider,
                request.OrderId,
                request.Amount,
                request.CountryCode,
                request.PaymentMethod,
                request.ReturnUrl,
                tenantId,
                cancellationToken);

            return Ok(new
            {
                success = true,
                status = result.Payment.Status.ToString().ToLowerInvariant(),
                message = "Payment initiated successfully.",
                provider = result.Payment.Provider,
                paymentId = result.Payment.Id,
                invoiceId = result.Payment.ProviderInvoiceId,
                providerPaymentId = result.Payment.ProviderPaymentId,
                orderId = result.Payment.OrderId,
                amount = result.Payment.Amount,
                currency = result.Payment.Currency,
                redirectUrl = result.RedirectUrl,
                serialLog = result.SerializedLog
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
        catch (MyFatoorahConfigurationException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                success = false,
                message = "MyFatoorah is not configured for the requested country."
            });
        }
        catch (PaymentProviderConfigurationException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                success = false,
                message = "The selected payment provider is not configured."
            });
        }
        catch (MyFatoorahTransportException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                success = false,
                message = "The payment provider response could not be confirmed. Check payment status before retrying."
            });
        }
        catch (MyFatoorahApiException ex)
        {
            return StatusCode((int)ex.StatusCode, new
            {
                success = false,
                status = "failed",
                message = ex.Message,
                serialLog = (string?)null
            });
        }
        catch (PaymentProviderException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                success = false,
                status = "failed",
                message = ex.Message,
                serialLog = (string?)null
            });
        }
    }

    [HttpPost("verify")]
    public async Task<IActionResult> Verify(
        [FromBody] VerifyPaymentRequest request,
        CancellationToken cancellationToken)
    {
        if (request.PaymentId == Guid.Empty)
        {
            return BadRequest(new { success = false, message = "A valid local paymentId is required." });
        }

        var tenantId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return Unauthorized(new { success = false, message = "Unauthorized request." });
        }

        try
        {
            var payment = await _paymentService.VerifyPaymentAsync(
                request.PaymentId,
                request.ProviderPaymentId,
                tenantId,
                cancellationToken);

            if (payment is null)
            {
                return NotFound(new { success = false, message = "Payment was not found for this tenant." });
            }

            return Ok(new
            {
                success = true,
                paymentId = payment.Id,
                orderId = payment.OrderId,
                provider = payment.Provider,
                status = payment.Status.ToString().ToLowerInvariant(),
                providerPaymentId = payment.ProviderPaymentId,
                invoiceId = payment.ProviderInvoiceId,
                amount = payment.Amount,
                currency = payment.Currency
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
        catch (MyFatoorahConfigurationException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                success = false,
                message = "MyFatoorah is not configured for the payment country."
            });
        }
        catch (PaymentProviderConfigurationException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                success = false,
                message = "The selected payment provider is not configured."
            });
        }
        catch (MyFatoorahTransportException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                success = false,
                message = "The payment provider could not be reached. Retry verification."
            });
        }
        catch (MyFatoorahApiException ex)
        {
            return StatusCode((int)ex.StatusCode, new { success = false, message = ex.Message });
        }
        catch (PaymentProviderException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { success = false, message = ex.Message });
        }
    }

    [HttpPost("webhook")]
    [AllowAnonymous]
    public Task<IActionResult> MoyassarWebhook(CancellationToken cancellationToken)
    {
        var signature = Request.Headers["X-Moyassar-Signature"].ToString();
        return ProcessWebhookAsync("moyassar", signature, cancellationToken);
    }

    [HttpPost("~/api/webhooks/myfatoorah")]
    [AllowAnonymous]
    public Task<IActionResult> MyFatoorahWebhook(CancellationToken cancellationToken)
    {
        var signature = Request.Headers["MyFatoorah-Signature"].ToString();
        return ProcessWebhookAsync("myfatoorah", signature, cancellationToken);
    }

    private async Task<IActionResult> ProcessWebhookAsync(
        string provider,
        string signature,
        CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        await Request.Body.CopyToAsync(stream, cancellationToken);
        var payload = stream.ToArray();

        if (!_paymentService.TryVerifyWebhook(provider, payload, signature, out var notice) || notice is null)
        {
            return Unauthorized(new { success = false, message = $"Invalid {provider} webhook signature or payload." });
        }

        var applied = await _paymentService.ApplyWebhookAsync(provider, notice, cancellationToken);
        return applied
            ? Ok(new { success = true })
            : NotFound(new { success = false, message = $"No matching {provider} payment was found." });
    }

    private static bool IsValidReturnUrl(string returnUrl)
    {
        return Uri.TryCreate(returnUrl, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttps ||
                (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));
    }

    public sealed class CreatePaymentRequest
    {
        [Required]
        [StringLength(100, MinimumLength = 1)]
        public string OrderId { get; set; } = string.Empty;

        [Range(typeof(decimal), "0.01", "9999999.99")]
        public decimal Amount { get; set; }

        [Required]
        [RegularExpression("(?i)^(moyassar|myfatoorah)$", ErrorMessage = "provider must be moyassar or myfatoorah.")]
        public string Provider { get; set; } = "moyassar";

        [Required]
        [RegularExpression("(?i)^(SA|SAU|BH|BHR)$", ErrorMessage = "countryCode must be SA or BH.")]
        public string CountryCode { get; set; } = "SA";

        [StringLength(50, MinimumLength = 1)]
        public string? PaymentMethod { get; set; }

        [Required]
        [Url]
        public string ReturnUrl { get; set; } = string.Empty;
    }

    public sealed class VerifyPaymentRequest
    {
        [Required]
        public Guid PaymentId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 1)]
        public string ProviderPaymentId { get; set; } = string.Empty;
    }
}
