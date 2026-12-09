
### 27.5 Required administration modules in the separate integration project

The integration project is the correct place for Odoo-facing CRUD:

| Module | Required form/list | CRUD |
|---|---|---|
| Tenant/Company | Legal company, country, currency, tax registration, enablement | Create/Read/Update/Disable |
| Odoo connection | Odoo URL, database, API user reference, environment, enabled modules | Create/Read/Update; secrets in secret store, not displayed |
| POS location mapping | POS company/location to Odoo company/branch/warehouse/journal | Create/Read/Update/Disable |
| Partner mapping | POS customer/supplier to Odoo partner and AR/AP account | Create/Read/Update/Resolve duplicate |
| Product mapping | POS item/variant to Odoo product, UOM, income account | Create/Read/Update/Resolve duplicate/Disable |
| Category mapping | POS category/subcategory to Odoo product/account/tax | Create/Read/Update |
| Tax mapping | POS VAT/tax combination to Odoo tax ID and amount/type | Create/Read/Update/Disable; effective dates required |
| Payment mapping | POS payment method to Odoo journal, bank/clearing, and account | Create/Read/Update/Disable |
| Charge/discount mapping | service charge, delivery, tip, cashback, rounding, discount to account | Create/Read/Update/Disable |
| Deal/recipe mapping | deal allocation and optional component product allocation | Create/Read/Update/Version |
| Accounting event outbox | inbound POS event, source ID, payload version, status, attempts | Read-only + Retry/Cancel/Resolve |
| Posted documents | Odoo invoice, credit note, bill, payment, journal move IDs | Read-only; linked source POS ID |
| Retry/dead-letter | failed and retry-exhausted events | Read-only list + Retry/Ignore/Archive after approval |
| Reconciliation | POS vs integration/Odoo totals by company/location/date | Read-only dashboard + exception assignment |
| Integration users/roles | viewer, operator, administrator, accountant approver | Create/Read/Update/Disable |
| Audit log | mapping, retry, configuration, cancellation, and callback history | Read-only/Export |

### 27.6 New database objects in PremiumPOS

The minimum database additions are:

- `AccountingDeliveryOutbox` - event ID/key, source type, source ID, company/location, payload version, payload/hash, status, attempts, next retry, callback status, error, timestamps;
- `AccountingDeliveryAttempt` - delivery outbox ID, attempt number, request/correlation ID, response status, error category, timestamps;
- `AccountingSourceSnapshot` - optional immutable normalized snapshot, or a pointer to existing immutable checkout data;
- `AccountingStatus` or equivalent fields on checkout/refund/payment records - current state, document reference, posted time, and last error;
- `AccountingRefundEvent` - unique refund event ID linked to the original checkout/payment, with line details or a snapshot reference.

Mappings and credentials must remain in the integration project's database. They should not be duplicated in POS operational tables except for cached/denormalized external IDs required by an API response.

### 27.7 UI sequence

Recommended order for UI/API development:

1. add POS accounting status, callback, immutable snapshot, and delivery-outbox APIs;
2. add integration service configuration, mappings, outbox, and health UI;
3. add POS accounting status list/detail and failed-event retry screen;
4. add reconciliation dashboard and exception queue;
5. add customer/partner, item/product, tax, payment, and supplier mapping screens to the integration project;
6. add refund/cancellation/credit accounting screens after checkout posting passes;
7. add purchase/vendor bill screens only after the purchase scope is approved;
8. add shift summary and inventory accounting only after a stable accounting movement ledger exists.

### 27.8 Recommended final CRUD scope for the first release

**PremiumPOS user CRUD:**

- no new Odoo accounting master-data CRUD;
- small field/status extensions on existing Company, Location, Customer, Supplier, Item, Variant/Modifier, Order, Refund, Payment, Purchase, and Shift modules;
- one accounting status/outbox monitoring module;
- one reconciliation and exception module;
- retry actions only, with audit logging.

**Integration-project CRUD:**

- tenant/legal entity and Odoo connection;
- location, partner, product, tax, payment, charge, deal, and journal mappings;
- event outbox and posted document monitoring;
- retry/dead-letter handling;
- reconciliation exceptions;
- users and audit log.

This keeps daily POS operation simple while giving accounting staff and administrators the controlled tools needed to maintain Odoo mappings and resolve posting failures.

## Odoo accounting implementation

This API follows the existing integration architecture:

- `Controllers/OdooAccountingController.cs` exposes tenant, connection, mapping, outbox and posted-document APIs.
- `Services/OdooClient.cs` calls Odoo's JSON-RPC 2.0 API.
- `Services/AccountingService.cs` creates immutable, deduplicated accounting outbox events and posts Odoo `account.move` invoices/credit notes.
- `Models/OdooModels.cs` contains integration configuration and accounting entities.
- `AppDbContext.cs` stores these entities when the project is configured with EF Core persistence.

### Required configuration

Do not put API keys or passwords in Git. Store the Odoo secret in the environment, ASP.NET Core User Secrets, or a secret manager. The secret name configured in the connection's `secretReference` must begin with `Odoo:`.

For local development:

```powershell
dotnet user-secrets set "Odoo:ProductionApiKey" "<odoo-api-key>"
dotnet user-secrets set "Odoo:StagingApiKey" "<odoo-api-key>"
```

Use these connection values in `POST /api/odoo/accounting/connections`:

- `baseUrl`: public Odoo HTTPS URL, for example `https://odoo.example.com`
- `database`: exact Odoo database/company database name
- `apiUserReference`: Odoo login or API-user email (never the password)
- `secretReference`: `Odoo:ProductionApiKey` or the matching secret-store key
- `environment`: `Development`, `Staging`, or `Production`
- `tenantId`: ID returned by `POST /api/odoo/accounting/tenants`

### Required Odoo setup

Create in Odoo:

1. A dedicated integration/API user with least-privilege accounting access.
2. API access enabled for that user. Prefer API keys over the login password.
3. One Odoo company and branch/warehouse per PremiumPOS tenant/location mapping.
4. A sale journal for customer invoices and a refund/credit-note journal where required.
5. Customer partners and receivable accounts.
6. POS product records, unit-of-measure codes and income accounts.
7. Odoo taxes matching the PremiumPOS effective-dated tax mappings.
8. Odoo journals for every POS payment method, including clearing/bank accounts.
9. Income, delivery, service-charge, discount, cashback, tip and rounding accounts.
10. Sale and refund sequence codes appropriate to the operating company.

PremiumPOS accounting posting should send:

- normalized checkout or refund payload to `POST /api/odoo/accounting/outbox`;
- event processing to `POST /api/odoo/accounting/outbox/{id}/process`;
- retry handling to `POST /api/odoo/accounting/outbox/{id}/retry`;
- cancellation, posted-document and reconciliation monitoring through the accounting API.

The integration project must never send or expose Odoo credentials. Odoo connection records return configuration metadata only; secrets stay in the configured secret store.