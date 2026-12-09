# MyFatoorah Implementation Guide

This document explains how MyFatoorah is implemented in this repository. It is intended for developers integrating, changing, or operating the API.

## Scope

The implementation supports:

- Hosted MyFatoorah checkout for Saudi Arabia (`SA`) and Bahrain (`BH`)
- Payment-method discovery
- Checkout creation
- Server-side payment verification
- Signed MyFatoorah webhook processing
- Tenant-scoped local payment records

Supported MyFatoorah values are:

| Country code | Currency | API environment setting |
| --- | --- | --- |
| `SA` or `SAU` | `SAR` | `MyFatoorah:Countries:SA` |
| `BH` or `BHR` | `BHD` | `MyFatoorah:Countries:BH` |

The API normalizes `SAU` to `SA` and `BHR` to `BH`. It rejects every other country.

## Main components

| File | Responsibility |
| --- | --- |
| `PremiumposIntegrationApi/Controllers/PaymentsController.cs` | REST endpoints, authentication, request validation, and provider exception responses |
| `PremiumposIntegrationApi/Services/PaymentService.cs` | Provider selection, local payment persistence, status verification, and webhook matching |
| `PremiumposIntegrationApi/Services/MyFatoorahPaymentProvider.cs` | Adapter between the generic payment-provider contract and MyFatoorah |
| `PremiumposIntegrationApi/Services/MyFatoorahClient.cs` | MyFatoorah HTTP calls, response parsing, country configuration, and webhook HMAC verification |
| `PremiumposIntegrationApi/Services/PaymentProviderContracts.cs` | Provider-neutral checkout, status, method, and webhook records |
| `PremiumposIntegrationApi/Models.cs` | Local `Payment`, `PaymentStatus`, and `PaymentLog` entities |
| `PremiumposIntegrationApi/Program.cs` | Dependency injection and named HTTP client registration |
| `PremiumposIntegrationApi/appsettings.json` | Default country API URLs and empty secret placeholders |
| `PremiumposIntegrationApi/appsettings.Development.json` | Development/test API URLs and CORS origins |

## Configuration

Configure separate API and webhook secrets for each country:

```json
{
  "MyFatoorah": {
    "Countries": {
      "SA": {
        "BaseUrl": "https://api-sa.myfatoorah.com/",
        "ApiKey": "<saudi-api-token>",
        "WebhookSecret": "<saudi-webhook-secure-key>"
      },
      "BH": {
        "BaseUrl": "https://api.myfatoorah.com/",
        "ApiKey": "<bahrain-api-token>",
        "WebhookSecret": "<bahrain-webhook-secure-key>"
      }
    }
  }
}
```

Development overrides the URLs to `https://apitest.myfatoorah.com/`. Keep API tokens and webhook secrets out of source control.

PowerShell environment-variable example:

```powershell
$env:MyFatoorah__Countries__SA__ApiKey = "<saudi-api-token>"
$env:MyFatoorah__Countries__SA__WebhookSecret = "<saudi-webhook-secure-key>"
$env:MyFatoorah__Countries__BH__ApiKey = "<bahrain-api-token>"
$env:MyFatoorah__Countries__BH__WebhookSecret = "<bahrain-webhook-secure-key>"
```

User-secrets example:

```powershell
dotnet user-secrets set "MyFatoorah:Countries:SA:ApiKey" "<saudi-api-token>" --project .\PremiumposIntegrationApi
dotnet user-secrets set "MyFatoorah:Countries:SA:WebhookSecret" "<saudi-webhook-secure-key>" --project .\PremiumposIntegrationApi
dotnet user-secrets set "MyFatoorah:Countries:BH:ApiKey" "<bahrain-api-token>" --project .\PremiumposIntegrationApi
dotnet user-secrets set "MyFatoorah:Countries:BH:WebhookSecret" "<bahrain-webhook-secure-key>" --project .\PremiumposIntegrationApi
```

The named `myfatoorah` HTTP client in `Program.cs` uses a 30-second timeout. The API validates that the configured base URL is absolute and uses HTTPS.

## Authentication

Payment-method, checkout, and verification endpoints require `X-Secret-Key`. The authentication handler validates the key through the configured tenant database and sets the tenant ID as `ClaimTypes.NameIdentifier`.

The webhook endpoint is anonymous and authenticates the payload using `MyFatoorah-Signature` instead.

Never expose the integration secret, MyFatoorah API token, or webhook secret to browser or mobile code.

## Client flow

```text
POS/client
  1. GET payment methods
  2. POST checkout request
  3. Redirect customer to MyFatoorah

MyFatoorah
  4. Process the hosted payment
  5. Return the customer to returnUrl

POS/client
  6. POST payment verification

MyFatoorah
  7. Send Payment Status Changed webhook independently
```

The browser return must not be used as the only proof of payment. The backend performs a server-side verification and processes signed webhooks.

### 1. Discover payment methods

```http
GET /api/payments/methods?provider=myfatoorah&countryCode=SA
X-Secret-Key: <tenant-integration-key>
```

The API:

1. Normalizes the country and determines `SAR` or `BHD`.
2. Calls `GET {BaseUrl}/v3/payment-methods` with the country-specific bearer token.
3. Removes methods with no `apiName`.
4. Filters methods to the selected country's currency.

Example response:

```json
{
  "provider": "myfatoorah",
  "countryCode": "SA",
  "paymentMethods": [
    {
      "name": "Visa / MasterCard",
      "apiName": "CARD",
      "currencyIso": "SAR",
      "logoUrl": "https://..."
    }
  ]
}
```

Use the returned `apiName` as `paymentMethod` during checkout.

### 2. Create hosted checkout

```http
POST /api/payments/create
X-Secret-Key: <tenant-integration-key>
Content-Type: application/json
```

```json
{
  "orderId": "ORDER-1001",
  "amount": 125.50,
  "provider": "myfatoorah",
  "countryCode": "SA",
  "paymentMethod": "CARD",
  "returnUrl": "https://pos.example.com/payment/complete"
}
```

Request validation rules:

- `orderId`: 1–100 characters
- `amount`: between `0.01` and `9999999.99`
- `provider`: `moyassar` or `myfatoorah`
- `countryCode`: `SA`, `SAU`, `BH`, or `BHR`
- `paymentMethod`: required for MyFatoorah
- `returnUrl`: absolute HTTPS URL, except HTTP loopback URLs are allowed for local development

The payment service:

1. Normalizes the country and currency.
2. Allows at most two decimal places for SAR and three for BHD.
3. Creates a local `Payment` record with `Pending` status.
4. Uses the local payment GUID as MyFatoorah's `ExternalIdentifier`.
5. Calls MyFatoorah and stores the returned invoice/payment IDs.
6. Returns the MyFatoorah hosted payment URL.

The MyFatoorah checkout request sent to `POST /v3/payments` is:

```json
{
  "PaymentMethod": "CARD",
  "Order": {
    "Amount": 125.50,
    "Currency": "SAR",
    "ExternalIdentifier": "<local-payment-guid>"
  },
  "IntegrationUrls": {
    "Redirection": "https://pos.example.com/payment/complete"
  }
}
```

The API sends the API token as:

```text
Authorization: Bearer <country-api-token>
```

Successful response:

```json
{
  "success": true,
  "status": "pending",
  "provider": "myfatoorah",
  "paymentId": "<local-payment-guid>",
  "invoiceId": "<myfatoorah-invoice-id>",
  "providerPaymentId": null,
  "orderId": "ORDER-1001",
  "amount": 125.50,
  "currency": "SAR",
  "redirectUrl": "https://..."
}
```

`redirectUrl` must be opened in a browser or supported in-app browser.

### 3. Verify after redirect

```http
POST /api/payments/verify
X-Secret-Key: <tenant-integration-key>
Content-Type: application/json
```

```json
{
  "paymentId": "<local-payment-guid>",
  "providerPaymentId": "<myfatoorah-payment-id>"
}
```

The client obtains the MyFatoorah payment ID from the return flow/query data used by your configured return URL. The backend then calls:

```text
GET {BaseUrl}/v3/payments/{providerPaymentId}
```

Before changing the local status, `PaymentService` verifies that:

- The local payment exists and belongs to the authenticated tenant.
- The returned invoice ID matches the stored invoice ID.
- The returned currency matches the stored currency.
- The returned amount matches the stored amount.

The status mapping is:

| MyFatoorah values | Local status |
| --- | --- |
| Invoice `PAID` and transaction `SUCCESS` | `Paid` |
| Transaction `FAILED` or `CANCELED` | `Failed` |
| Every other combination | `Pending` |

A local payment that is already `Paid` is not downgraded to a later `Failed` status.

## Webhook processing

Configure MyFatoorah to send `Payment Status Changed` events to:

```text
POST https://<public-api-host>/api/webhooks/myfatoorah
```

The endpoint requires HTTPS and signature security. Enable:

- Event: `Payment Status Changed` (`PAYMENT_STATUS_CHANGED`)
- Signature/security: enabled
- URL: the public API webhook route above

### Signature verification

The implementation reads the raw request body and the `MyFatoorah-Signature` header. It validates that:

- The body is valid JSON.
- The event name is `PAYMENT_STATUS_CHANGED`.
- The country is `SA`, `SAU`, `BH`, or `BHR`.
- The country-specific `WebhookSecret` is configured.
- The HMAC-SHA256/base64 signature matches the canonical fields.

The canonical fields are joined in this exact order with commas:

```text
Invoice.Id=<invoice-id>,
Invoice.Status=<invoice-status>,
Transaction.Status=<transaction-status>,
Transaction.PaymentId=<payment-id>,
Invoice.ExternalIdentifier=<external-identifier>
```

Conceptually:

```text
HMAC-SHA256(
  key = UTF8(countryWebhookSecret),
  data = UTF8(canonicalFields)
) -> Base64
```

Signature comparison is constant-time.

Payload example:

```json
{
  "Event": {
    "Name": "PAYMENT_STATUS_CHANGED",
    "CountryIsoCode": "SAU"
  },
  "Data": {
    "Invoice": {
      "Id": "1001",
      "Status": "PAID",
      "ExternalIdentifier": "2a94f0dd-0a99-4f79-8b9d-2e6f0a1c1234"
    },
    "Transaction": {
      "Status": "SUCCESS",
      "PaymentId": "2001"
    }
  }
}
```

An invalid signature or unsupported country/payload returns `401 Unauthorized`.

### Local payment matching

The webhook service matches the local payment in this order:

1. Invoice ID plus provider/country.
2. External identifier as the local payment GUID.
3. Provider payment ID plus provider/country.

It also rejects mismatched external identifiers and invoice IDs. A matching payment is updated using the same status mapping as verification.

Duplicate deliveries are safe because the service does not change an already-paid payment to failed/pending and only saves when relevant values or status change.

## Local persistence

The implementation uses EF Core's in-memory database by default:

```text
Payment
  Id
  OrderId
  Provider
  ProviderInvoiceId
  ProviderPaymentId
  CountryCode
  Amount
  Currency
  TenantId
  Status

PaymentLog
  PaymentId
  Operation
  Status
  Message
  SerializedLog
```

Checkout and status operations create or update `PaymentLog` entries. Replace the in-memory database with a persistent database and add migrations before production use.

## Error handling

Common HTTP responses:

| Status | Meaning |
| --- | --- |
| `400 Bad Request` | Invalid country, provider, amount, payment method, return URL, or mismatched provider ID |
| `401 Unauthorized` | Missing/invalid integration key or invalid webhook signature |
| `404 Not Found` | Local payment is not found for the tenant |
| `502 Bad Gateway` | MyFatoorah rejected an API call, returned an invalid response, or could not be reached |
| `503 Service Unavailable` | The selected country is missing API configuration |

For checkout creation, transport failures leave the local payment as `Pending` and create a pending payment log instead of marking the payment paid or failed. Check status before retrying a checkout.

When MyFatoorah returns an unsuccessful API response, the client checks `IsSuccess`, `Message`, and `ValidationErrors`, then returns an appropriate 502 response.

## Testing

Run all tests:

```powershell
dotnet test .\PremiumposIntegrationApi.Tests
```

Existing MyFatoorah tests cover:

- Valid webhook signature acceptance
- Tampered payload rejection
- Unsupported-country rejection

When changing MyFatoorah behavior, add focused tests for:

- SA and BH country normalization
- Currency filtering
- Checkout request/response parsing
- Missing or malformed MyFatoorah responses
- Invoice, currency, or amount mismatch
- Duplicate webhook delivery
- Paid-payment downgrade prevention

## Production checklist

- Replace EF Core in-memory storage.
- Store API and webhook secrets in a secret manager.
- Use separate production API tokens for SA and BH.
- Configure a public HTTPS webhook URL.
- Restrict CORS to exact production frontend origins.
- Keep integration and provider secrets out of browser/mobile code.
- Verify MyFatoorah's exact production URLs and webhook event documentation.
- Confirm the payment ID returned to the browser from MyFatoorah's return flow.
- Monitor `PaymentLog` records for create, verify, and webhook operations.
- Add reconciliation for pending payments and provider outages.
- Add idempotency and persistent transaction handling for production concurrency.

## Official references

- [Hosted Payment Page (v3)](https://docs.myfatoorah.com/docs/v3-hosted-payment-page)
- [Payment methods API](https://docs.myfatoorah.com/reference/get-payment-methods)
- [Get payment details](https://docs.myfatoorah.com/docs/get-payment-details)
- [Webhook signature](https://docs.myfatoorah.com/docs/webhook-signature)
- [Payment status update guidelines](https://docs.myfatoorah.com/docs/v3-updating-payment-status-guidelines)
- [Country-specific API URLs and API keys](https://docs.myfatoorah.com/docs/api-key)
