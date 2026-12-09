using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PremiumposIntegrationApi.Services;

namespace PremiumposIntegrationApi.Controllers;

[ApiController]
[Route("api/odoo/accounting")]
[Authorize]
public class OdooAccountingController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly AccountingService _service;

    public OdooAccountingController(AppDbContext db, AccountingService service)
    {
        _db = db;
        _service = service;
    }

    [HttpGet("tenants")]
    public async Task<ActionResult<IEnumerable<AccountingTenant>>> GetTenants(CancellationToken ct) =>
        await _db.AccountingTenants.AsNoTracking().OrderBy(x => x.Code).ToListAsync(ct);

    [HttpPost("tenants")]
    public async Task<ActionResult<AccountingTenant>> CreateTenant(AccountingTenant value, CancellationToken ct)
    {
        _db.AccountingTenants.Add(value);
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(GetTenants), new { id = value.Id }, value);
    }

    [HttpPut("tenants/{id:guid}")]
    public async Task<ActionResult<AccountingTenant>> UpdateTenant(Guid id, AccountingTenant value, CancellationToken ct)
    {
        var current = await _db.AccountingTenants.FindAsync(new object[] { id }, ct);
        if (current == null) return NotFound();
        value.Id = id;
        value.CreatedAtUtc = current.CreatedAtUtc;
        value.UpdatedAtUtc = DateTime.UtcNow;
        _db.Entry(current).CurrentValues.SetValues(value);
        await _db.SaveChangesAsync(ct);
        return current;
    }

    [HttpGet("connections/{tenantId:guid}")]
    public async Task<IActionResult> Connections(Guid tenantId, CancellationToken ct)
    {
        var items = await _db.OdooConnections.AsNoTracking().Where(x => x.TenantId == tenantId)
            .Select(x => new {
                x.Id, x.TenantId, x.BaseUrl, x.Database, x.ApiUserReference, x.Environment,
                x.Enabled, SecretConfigured = !string.IsNullOrEmpty(x.SecretReference)
            }).ToListAsync(ct);
        return Ok(items);
    }

    [HttpPost("connections")]
    public async Task<ActionResult<object>> CreateConnection(OdooConnectionRequest request, CancellationToken ct)
    {
        if (!request.SecretReference.StartsWith("Odoo:", StringComparison.OrdinalIgnoreCase))
            return BadValidation("SecretReference must point to a configuration or secret-store key beginning with 'Odoo:'.");
        if (!Uri.TryCreate(request.BaseUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
            return BadValidation("BaseUrl must be an absolute HTTP(S) URL.");

        var item = new OdooConnection
        {
            TenantId = request.TenantId,
            BaseUrl = request.BaseUrl.TrimEnd('/'),
            Database = request.Database,
            ApiUserReference = request.ApiUserReference,
            SecretReference = request.SecretReference,
            Environment = request.Environment,
            Enabled = request.Enabled
        };
        _db.OdooConnections.Add(item);
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Connections), new { tenantId = item.TenantId }, new { item.Id });
    }

    [HttpPut("connections/{id:guid}")]
    public async Task<IActionResult> UpdateConnection(Guid id, OdooConnectionRequest request, CancellationToken ct)
    {
        var current = await _db.OdooConnections.FindAsync(new object[] { id }, ct);
        if (current == null) return NotFound();
        if (!request.SecretReference.StartsWith("Odoo:", StringComparison.OrdinalIgnoreCase))
            return BadValidation("SecretReference must point to a key beginning with 'Odoo:'.");
        current.BaseUrl = request.BaseUrl.TrimEnd('/');
        current.Database = request.Database;
        current.ApiUserReference = request.ApiUserReference;
        current.SecretReference = request.SecretReference;
        current.Environment = request.Environment;
        current.Enabled = request.Enabled;
        current.UpdatedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpGet("mappings/locations/{tenantId:guid}")]
    public async Task<ActionResult<IEnumerable<PosLocationMapping>>> Locations(Guid tenantId, CancellationToken ct) =>
        await _db.PosLocationMappings.AsNoTracking().Where(x => x.TenantId == tenantId).ToListAsync(ct);

    [HttpPost("mappings/locations")]
    public async Task<ActionResult<PosLocationMapping>> CreateLocation(PosLocationMapping value, CancellationToken ct)
    {
        _db.PosLocationMappings.Add(value);
        await _db.SaveChangesAsync(ct);
        return Ok(value);
    }

    [HttpPut("mappings/locations/{id:guid}")]
    public async Task<IActionResult> UpdateLocation(Guid id, PosLocationMapping value, CancellationToken ct) =>
        await ReplaceAsync(id, value, ct);

    [HttpGet("mappings/partners/{tenantId:guid}")]
    public async Task<ActionResult<IEnumerable<AccountingPartnerMapping>>> Partners(Guid tenantId, CancellationToken ct) =>
        await _db.AccountingPartnerMappings.AsNoTracking().Where(x => x.TenantId == tenantId).ToListAsync(ct);

    [HttpPost("mappings/partners")] public async Task<IActionResult> CreatePartner(AccountingPartnerMapping value, CancellationToken ct) => await AddAsync(value, ct);
    [HttpPut("mappings/partners/{id:guid}")] public async Task<IActionResult> UpdatePartner(Guid id, AccountingPartnerMapping value, CancellationToken ct) => await ReplaceAsync(id, value, ct);

    [HttpGet("mappings/products/{tenantId:guid}")]
    public async Task<ActionResult<IEnumerable<AccountingProductMapping>>> Products(Guid tenantId, CancellationToken ct) =>
        await _db.AccountingProductMappings.AsNoTracking().Where(x => x.TenantId == tenantId).ToListAsync(ct);

    [HttpPost("mappings/products")] public async Task<IActionResult> CreateProduct(AccountingProductMapping value, CancellationToken ct) => await AddAsync(value, ct);
    [HttpPut("mappings/products/{id:guid}")] public async Task<IActionResult> UpdateProduct(Guid id, AccountingProductMapping value, CancellationToken ct) => await ReplaceAsync(id, value, ct);

    [HttpGet("mappings/taxes/{tenantId:guid}")]
    public async Task<ActionResult<IEnumerable<AccountingTaxMapping>>> Taxes(Guid tenantId, CancellationToken ct) =>
        await _db.AccountingTaxMappings.AsNoTracking().Where(x => x.TenantId == tenantId).ToListAsync(ct);

    [HttpPost("mappings/taxes")] public async Task<IActionResult> CreateTax(AccountingTaxMapping value, CancellationToken ct) => await AddAsync(value, ct);
    [HttpPut("mappings/taxes/{id:guid}")] public async Task<IActionResult> UpdateTax(Guid id, AccountingTaxMapping value, CancellationToken ct) => await ReplaceAsync(id, value, ct);

    [HttpGet("mappings/payments/{tenantId:guid}")]
    public async Task<ActionResult<IEnumerable<AccountingPaymentMapping>>> Payments(Guid tenantId, CancellationToken ct) =>
        await _db.AccountingPaymentMappings.AsNoTracking().Where(x => x.TenantId == tenantId).ToListAsync(ct);

    [HttpPost("mappings/payments")] public async Task<IActionResult> CreatePayment(AccountingPaymentMapping value, CancellationToken ct) => await AddAsync(value, ct);
    [HttpPut("mappings/payments/{id:guid}")] public async Task<IActionResult> UpdatePayment(Guid id, AccountingPaymentMapping value, CancellationToken ct) => await ReplaceAsync(id, value, ct);

    [HttpGet("mappings/accounts/{tenantId:guid}")]
    public async Task<ActionResult<IEnumerable<AccountingAccountMapping>>> Accounts(Guid tenantId, CancellationToken ct) =>
        await _db.AccountingAccountMappings.AsNoTracking().Where(x => x.TenantId == tenantId).ToListAsync(ct);

    [HttpPost("mappings/accounts")] public async Task<IActionResult> CreateAccount(AccountingAccountMapping value, CancellationToken ct) => await AddAsync(value, ct);
    [HttpPut("mappings/accounts/{id:guid}")] public async Task<IActionResult> UpdateAccount(Guid id, AccountingAccountMapping value, CancellationToken ct) => await ReplaceAsync(id, value, ct);

    [HttpGet("mappings/deals/{tenantId:guid}")]
    public async Task<ActionResult<IEnumerable<AccountingDealMapping>>> Deals(Guid tenantId, CancellationToken ct) =>
        await _db.AccountingDealMappings.AsNoTracking().Where(x => x.TenantId == tenantId).ToListAsync(ct);

    [HttpPost("mappings/deals")] public async Task<IActionResult> CreateDeal(AccountingDealMapping value, CancellationToken ct) => await AddAsync(value, ct);
    [HttpPut("mappings/deals/{id:guid}")] public async Task<IActionResult> UpdateDeal(Guid id, AccountingDealMapping value, CancellationToken ct) => await ReplaceAsync(id, value, ct);

    [HttpGet("outbox")]
    public async Task<ActionResult<IEnumerable<AccountingOutbox>>> Outbox([FromQuery] AccountingOutboxStatus? status, CancellationToken ct)
    {
        var query = _db.AccountingOutboxes.AsNoTracking();
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        return await query.OrderByDescending(x => x.CreatedAtUtc).Take(500).ToListAsync(ct);
    }

    [HttpPost("outbox")]
    public async Task<ActionResult<AccountingOutbox>> Enqueue(AccountingOutbox value, CancellationToken ct)
    {
        try
        {
            var item = await _service.EnqueueAsync(value, ct);
            return Created($"/api/odoo/accounting/outbox/{item.Id}", item);
        }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("outbox/{id:guid}/process")]
    public async Task<IActionResult> Process(Guid id, CancellationToken ct)
    {
        var item = await _service.ProcessAsync(id, ct);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpPost("outbox/{id:guid}/retry")]
    public async Task<IActionResult> Retry(Guid id, CancellationToken ct)
    {
        var item = await _service.RetryAsync(id, ct);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpPost("outbox/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var item = await _db.AccountingOutboxes.FindAsync(new object[] { id }, ct);
        if (item == null) return NotFound();
        if (item.Status == AccountingOutboxStatus.Posted)
            return Conflict(new { message = "A posted event cannot be cancelled." });
        item.Status = AccountingOutboxStatus.Cancelled;
        item.UpdatedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(item);
    }

    [HttpGet("documents")]
    public async Task<ActionResult<IEnumerable<PostedAccountingDocument>>> Documents([FromQuery] string? sourceId, CancellationToken ct)
    {
        var query = _db.PostedAccountingDocuments.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(sourceId)) query = query.Where(x => x.SourceId == sourceId);
        return await query.OrderByDescending(x => x.PostedAtUtc).Take(500).ToListAsync(ct);
    }

    [HttpGet("users/{tenantId:guid}")]
    public async Task<ActionResult<IEnumerable<AccountingIntegrationUser>>> Users(Guid tenantId, CancellationToken ct) =>
        await _db.AccountingIntegrationUsers.AsNoTracking().Where(x => x.TenantId == tenantId).ToListAsync(ct);

    [HttpPost("users")]
    public async Task<IActionResult> CreateUser(AccountingIntegrationUser value, CancellationToken ct)
    {
        if (!new[] { "viewer", "operator", "administrator", "accountant approver" }.Contains(value.Role))
            return BadValidation("Role must be viewer, operator, administrator, or accountant approver.");
        _db.AccountingIntegrationUsers.Add(value);
        await _db.SaveChangesAsync(ct);
        return Ok(value);
    }

    [HttpPut("users/{id:guid}")]
    public async Task<IActionResult> UpdateUser(Guid id, AccountingIntegrationUser value, CancellationToken ct) =>
        await ReplaceAsync(id, value, ct);

    [HttpGet("audit")]
    public async Task<ActionResult<IEnumerable<AccountingAuditEvent>>> Audit([FromQuery] Guid? tenantId, CancellationToken ct)
    {
        var query = _db.AccountingAuditEvents.AsNoTracking();
        if (tenantId.HasValue) query = query.Where(x => x.TenantId == tenantId);
        return await query.OrderByDescending(x => x.CreatedAtUtc).Take(500).ToListAsync(ct);
    }

    [HttpPost("audit")]
    public async Task<IActionResult> AddAudit(AccountingAuditEvent value, CancellationToken ct)
    {
        value.Actor = User.Identity?.Name ?? User.FindFirst("tenant_id")?.Value ?? "unknown";
        _db.AccountingAuditEvents.Add(value);
        await _db.SaveChangesAsync(ct);
        return Ok(value);
    }

    [HttpGet("reconciliation/{tenantId:guid}")]
    public async Task<ActionResult<IEnumerable<AccountingReconciliationException>>> Reconciliation(Guid tenantId, CancellationToken ct) =>
        await _db.AccountingReconciliationExceptions.AsNoTracking().Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.BusinessDateUtc).ToListAsync(ct);

    [HttpPost("reconciliation")]
    public async Task<IActionResult> AddReconciliationException(AccountingReconciliationException value, CancellationToken ct)
    {
        value.Status = "open";
        _db.AccountingReconciliationExceptions.Add(value);
        await _db.SaveChangesAsync(ct);
        return Ok(value);
    }

    [HttpPut("reconciliation/{id:guid}")]
    public async Task<IActionResult> ResolveReconciliation(Guid id, AccountingReconciliationException value, CancellationToken ct) =>
        await ReplaceAsync(id, value, ct);

    private async Task<IActionResult> AddAsync(object value, CancellationToken ct)
    {
        _db.Add(value);
        await _db.SaveChangesAsync(ct);
        return Ok(value);
    }

    private async Task<IActionResult> ReplaceAsync(Guid id, object value, CancellationToken ct)
    {
        var current = await _db.FindAsync(value.GetType(), new object[] { id }, ct);
        if (current == null) return NotFound();
        _db.Entry(current).CurrentValues.SetValues(value);
        await _db.SaveChangesAsync(ct);
        return Ok(current);
    }

    private BadRequestObjectResult BadValidation(string message) => BadRequest(new { message });

    public record OdooConnectionRequest(
        Guid TenantId, string BaseUrl, string Database, string ApiUserReference,
        string SecretReference, OdooEnvironment Environment, bool Enabled = true);
}
