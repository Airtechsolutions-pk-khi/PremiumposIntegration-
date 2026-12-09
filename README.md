# Premium POS Integration API

An ASP.NET Core API that connects Premium POS orders to:

- **MyFatoorah** for hosted payments in Saudi Arabia and Bahrain.
- **Moyassar** for the existing Saudi payment flow.
- **Redbox** for shipment creation and delivery-status webhooks.

The API currently stores payment, shipment, and payment-log records in an EF Core in-memory database. Data is lost whenever the application restarts.

## Prerequisites

- [.NET SDK 10](https://dotnet.microsoft.com/download)
- MyFatoorah API keys and webhook secure keys for each enabled country
- Moyassar API key and webhook secret for the existing provider flow
- Redbox API credentials for real shipment requests

## Run locally

```powershell
dotnet restore
dotnet run --project .\PremiumposIntegrationApi
```

The development launch profile exposes the service at:

- HTTP: `http://localhost:5137`
- HTTPS: `https://localhost:7196`

In the Development environment, the OpenAPI document is available at `/openapi/v1.json`.

## Configuration

Country-specific MyFatoorah base URLs are configured in `appsettings.json`. Development overrides both countries with MyFatoorah's sandbox endpoint. Configure API and webhook keys outside source control using environment variables or user secrets:

| Setting | Purpose |
| --- | --- |
| `Moyassar:BaseUrl` | Moyassar API base URL |
| `Moyassar:ApiKey` | Moyassar secret API key |
| `Moyassar:WebhookSecret` | Shared secret for validating `X-Moyassar-Signature` |
| `MyFatoorah:Countries:SA:BaseUrl` | Saudi API base URL |
| `MyFatoorah:Countries:SA:ApiKey` | Saudi API bearer token |
| `MyFatoorah:Countries:SA:WebhookSecret` | Saudi webhook secure key |
| `MyFatoorah:Countries:BH:BaseUrl` | Bahrain API base URL |
| `MyFatoorah:Countries:BH:ApiKey` | Bahrain API bearer token |
| `MyFatoorah:Countries:BH:WebhookSecret` | Bahrain webhook secure key |
| `Redbox:BaseUrl` | Redbox API base URL |
| `Redbox:ApiKey` | Redbox bearer token |
| `Redbox:WebhookSecret` | Shared secret for validating `X-Redbox-Signature` |
| `ConnectionStrings:PremiumPos` | SQL Server connection string used to validate integration secret keys |
| `Cors:AllowedOrigins` | Explicit browser origins allowed to call the API |

For local overrides, use environment variables with double underscores:

```powershell
$env:Moyassar__ApiKey = "your-moyassar-test-key"
$env:Moyassar__WebhookSecret = "your-moyassar-webhook-secret"
$env:MyFatoorah__Countries__SA__ApiKey = "your-saudi-test-token"
$env:MyFatoorah__Countries__SA__WebhookSecret = "your-saudi-webhook-secure-key"
$env:MyFatoorah__Countries__BH__ApiKey = "your-bahrain-test-token"
$env:MyFatoorah__Countries__BH__WebhookSecret = "your-bahrain-webhook-secure-key"
$env:Cors__AllowedOrigins__0 = "https://pos.example.com"
$env:ConnectionStrings__PremiumPos = "Data Source=your-server;Initial Catalog=your-database;User ID=your-user;Password=your-password;Encrypt=True;TrustServerCertificate=False"
```

For Visual Studio debugging, user secrets can store the same keys without adding them to the repository:

```powershell
dotnet user-secrets set "MyFatoorah:Countries:SA:ApiKey" "your-saudi-test-token" --project .\PremiumposIntegrationApi
dotnet user-secrets set "MyFatoorah:Countries:SA:WebhookSecret" "your-saudi-webhook-secure-key" --project .\PremiumposIntegrationApi
dotnet user-secrets set "Moyassar:ApiKey" "your-moyassar-test-key" --project .\PremiumposIntegrationApi
dotnet user-secrets set "Moyassar:WebhookSecret" "your-moyassar-webhook-secret" --project .\PremiumposIntegrationApi
```

Use the token belonging to the selected country; MyFatoorah documents separate tokens for enabled countries. Keep production credentials and webhook secrets in a deployment secret store, not in client applications or source control.

The validation stored procedure must accept `@SecretKey` and return the authenticated tenant ID as the first column of one row. Returning no row denies the request.

## Payment API

Payment creation and payment-method lookup require the `X-Secret-Key` integration header. The API derives the tenant ID from the authenticated key; the browser must not contain a shared production integration secret.

### Get available payment methods

`GET /api/payments/methods?provider=myfatoorah&countryCode=SA`

Supported providers are `moyassar` and `myfatoorah`. MyFatoorah supports `SA` (SAR) and `BH` (BHD), returning the methods enabled for that account and currency. Moyassar currently exposes its existing Saudi/SAR credit-card flow. Use the returned `apiName` when creating a MyFatoorah payment.

The existing Moyassar adapter still uses the configured server-side test-card values. Treat that path as a development/test flow until it is replaced with a customer-facing Moyassar checkout that does not store card details in server configuration.

### Create hosted checkout

`POST /api/payments/create`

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

`provider` selects the gateway and is optional for existing callers; omitted values continue to use Moyassar. For MyFatoorah, the API creates a v3 payment, stores its invoice against the local payment, and returns a hosted `redirectUrl`. Redirect the customer to that URL. Do not mark an order paid based on the browser redirect alone.

```json
{
  "success": true,
  "status": "pending",
  "provider": "myfatoorah",
  "paymentId": "local-payment-guid",
  "invoiceId": "myfatoorah-invoice-id",
  "providerPaymentId": null,
  "orderId": "ORDER-1001",
  "amount": 125.50,
  "currency": "SAR",
  "redirectUrl": "https://..."
}
```

### Verify payment after customer redirection

`POST /api/payments/verify`

```json
{
  "paymentId": "local-payment-guid",
  "providerPaymentId": "myfatoorah-payment-id-from-return-url"
}
```

The backend fetches payment details from the selected provider before updating the local status. MyFatoorah invoice, currency, and amount are checked against the stored payment. The local payment ID must belong to the authenticated tenant.

### MyFatoorah webhook

`POST /api/webhooks/myfatoorah`

Configure this HTTPS URL in MyFatoorah's webhook settings and enable the **Payment Status Changed** event with webhook signature security enabled. The API validates the `MyFatoorah-Signature` header using the documented HMAC-SHA256/base64 canonical fields, then applies verified status changes. Duplicate webhook deliveries are safe; a successful payment will not be downgraded by a later failure notification.

### Moyassar webhook

`POST /api/payments/webhook`

This existing endpoint remains available and validates `X-Moyassar-Signature` using the configured Moyassar webhook secret.

### Official MyFatoorah references

- [Hosted Payment Page (v3)](https://docs.myfatoorah.com/docs/v3-hosted-payment-page)
- [Payment methods API](https://docs.myfatoorah.com/reference/get-payment-methods)
- [Get payment details](https://docs.myfatoorah.com/docs/get-payment-details)
- [Webhook signature](https://docs.myfatoorah.com/docs/webhook-signature)
- [Payment status update guidelines](https://docs.myfatoorah.com/docs/v3-updating-payment-status-guidelines)
- [Country-specific API URLs and API keys](https://docs.myfatoorah.com/docs/api-key)

For a developer-oriented implementation guide covering the code flow, configuration, status mapping, webhook verification, and testing, see [MyFatoorah Implementation Guide](MYFATOORAH_IMPLEMENTATION.md).

### Client integration outline

The same REST API can be used by Android, React, Angular, or another client:

1. Select the tenant's configured provider and retrieve its payment methods.
2. Send the provider, selected method, and order details to `POST /api/payments/create`.
3. Open the returned `redirectUrl` in the customer's browser or supported in-app browser.
4. On return, send the local payment ID and returned MyFatoorah `paymentId` to `POST /api/payments/verify`.
5. Render the backend's verified payment status. Treat provider webhooks as the reliable server-to-server status path.

MyFatoorah API tokens and webhook secure keys must stay on the backend. The current API authenticates integrations using `X-Secret-Key`; do not embed this shared integration key in browser or mobile application packages. Use an authenticated POS backend/BFF or your products' existing user-token authentication before exposing payment creation to end-user clients.

CORS is opt-in and applies to browser-based clients only; native Android/React Native clients do not rely on browser CORS. Configure exact browser origins for deployment. CORS does not protect secrets embedded in client applications.

## Delivery API

### Create a shipment

`POST /api/deliveries/create`

Supply `X-Secret-Key` with the 20-character integration secret.

```json
{
  "orderId": "ORDER-1001",
  "recipient": "Customer name",
  "address": "Full delivery address",
  "weightKg": 1.5
}
```

The API forwards the request to Redbox and returns local/provider shipment IDs and the tracking URL.

### Redbox webhook

`POST /api/deliveries/webhook`

Provide `X-Redbox-Signature` using the configured HMAC-SHA256 signing scheme. A payload with `status` set to `delivered` marks the matching shipment as delivered.

## Production notes

- Replace EF Core's in-memory database with a persistent provider before production; current records disappear on restart.
- Cashier/kitchen SignalR notifications, order finalization/printing, and refunds are not implemented in this payment-provider phase. Add these once tenant-scoped browser authentication and the order database contract are defined.
- Configure public HTTPS webhook URLs with the providers and verify their exact event settings.
- Store and rotate all API and webhook secrets outside the repository.
- Add authentication/authorization and validation appropriate to your POS and tenant model. Payment and delivery creation use database-backed secret-key authentication; provider webhooks use their respective signature schemes.

## Project layout

```text
PremiumposIntegrationApi/
  Controllers/       Payment and delivery HTTP endpoints
  Services/          MyFatoorah, Moyassar, Redbox, payment, and delivery workflows
  Models.cs          Payment, shipment, and log entities
  AppDbContext.cs    EF Core data context
  Program.cs         Service registration, middleware, and routes
```
