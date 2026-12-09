using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace PremiumposIntegrationApi.Services;

public sealed class AccountingService
{
    private readonly AppDbContext _db;
    private readonly OdooClient _odoo;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AccountingService> _logger;

    public AccountingService(AppDbContext db, OdooClient odoo, IConfiguration configuration, ILogger<AccountingService> logger)
    {
        _db = db;
        _odoo = odoo;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<AccountingOutbox> EnqueueAsync(AccountingOutbox item, CancellationToken ct)
    {
        item.EventKey = string.IsNullOrWhiteSpace(item.EventKey)
            ? $"{item.SourceType}:{item.SourceId}"
            : item.EventKey;
        var payloadBytes = Encoding.UTF8.GetBytes(item.Payload);
        item.PayloadHash = Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant();

        var exists = await _db.AccountingOutboxes.AnyAsync(x =>
            x.TenantId == item.TenantId && x.EventKey == item.EventKey, ct);
        if (exists) throw new InvalidOperationException("An accounting event with this key already exists.");

        _db.AccountingOutboxes.Add(item);
        await _db.SaveChangesAsync(ct);
        return item;
    }

    public async Task<AccountingOutbox?> ProcessAsync(Guid id, CancellationToken ct)
    {
        var item = await _db.AccountingOutboxes.FindAsync(new object[] { id }, ct);
        if (item == null || item.Status is AccountingOutboxStatus.Posted or AccountingOutboxStatus.Cancelled)
            return item;

        var connection = await _db.OdooConnections.FirstOrDefaultAsync(x =>
            x.TenantId == item.TenantId && x.Enabled, ct);
        if (connection == null) throw new InvalidOperationException("No enabled Odoo connection exists for this tenant.");
        var location = await _db.PosLocationMappings.FirstOrDefaultAsync(x =>
            x.TenantId == item.TenantId && x.PosLocationId == item.PosLocationId && x.Enabled, ct);
        if (location == null) throw new InvalidOperationException("No enabled location mapping exists for this POS location.");

        var apiKey = _configuration[connection.SecretReference];
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException($"Odoo secret '{connection.SecretReference}' is not configured.");

        item.Status = AccountingOutboxStatus.Processing;
        item.Attempts++;
        var attempt = new AccountingOutboxAttempt { OutboxId = item.Id, AttemptNumber = item.Attempts };
        _db.AccountingOutboxAttempts.Add(attempt);
        await _db.SaveChangesAsync(ct);

        try
        {
            var uid = await _odoo.AuthenticateAsync(connection.BaseUrl, connection.Database,
                connection.ApiUserReference, apiKey, ct);
            var payload = JsonDocument.Parse(item.Payload).RootElement;
            var documentType = item.SourceType.Equals("refund", StringComparison.OrdinalIgnoreCase)
                ? "account.move" : "account.move";
            var moveType = item.SourceType.Equals("refund", StringComparison.OrdinalIgnoreCase)
                ? "out_refund" : "out_invoice";
            var move = BuildMove(payload, location, moveType);

            var result = await _odoo.ExecuteAsync(connection.BaseUrl, uid, connection.Database, apiKey,
                documentType, "create", new object[] { move }, null, ct);
            var odooId = result.ValueKind == JsonValueKind.Number ? result.GetInt32()
                : throw new InvalidOperationException("Odoo did not return an accounting document ID.");

            await _odoo.ExecuteAsync(connection.BaseUrl, uid, connection.Database, apiKey,
                documentType, "action_post", new object[] { new[] { odooId } }, null, ct);

            item.Status = AccountingOutboxStatus.Posted;
            item.Error = null;
            item.ErrorCategory = null;
            item.CallbackStatus = "posted";
            item.UpdatedAtUtc = DateTime.UtcNow;
            attempt.ResponseStatus = 200;
            attempt.CompletedAtUtc = DateTime.UtcNow;
            _db.PostedAccountingDocuments.Add(new PostedAccountingDocument
            {
                TenantId = item.TenantId,
                OutboxId = item.Id,
                SourceType = item.SourceType,
                SourceId = item.SourceId,
                DocumentType = moveType,
                OdooDocumentId = odooId,
                Amount = payload.TryGetProperty("total", out var total) ? total.GetDecimal() : 0m
            });
            await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to post accounting outbox event {OutboxId}", item.Id);
            item.Status = AccountingOutboxStatus.Failed;
            item.ErrorCategory = ex is HttpRequestException ? "network" : "odoo";
            item.Error = ex.Message;
            item.NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(Math.Min(60, Math.Pow(2, item.Attempts)));
            item.UpdatedAtUtc = DateTime.UtcNow;
            attempt.ResponseStatus = 0;
            attempt.ErrorCategory = item.ErrorCategory;
            attempt.CompletedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
        return item;
    }

    public async Task<AccountingOutbox?> RetryAsync(Guid id, CancellationToken ct)
    {
        var item = await _db.AccountingOutboxes.FindAsync(new object[] { id }, ct);
        if (item != null && item.Status != AccountingOutboxStatus.Posted)
        {
            item.Status = AccountingOutboxStatus.Pending;
            item.NextAttemptAtUtc = DateTime.UtcNow;
            item.UpdatedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
        return item;
    }

    private static Dictionary<string, object?> BuildMove(JsonElement payload, PosLocationMapping location, string moveType)
    {
        var partnerId = payload.TryGetProperty("partnerId", out var partner) ? partner.GetInt32() : 0;
        var invoiceLines = new List<object>();
        if (payload.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array)
        {
            foreach (var line in lines.EnumerateArray())
            {
                invoiceLines.Add(new Dictionary<string, object?>
                {
                    ["name"] = line.GetProperty("name").GetString(),
                    ["quantity"] = line.GetProperty("quantity").GetDecimal(),
                    ["price_unit"] = line.GetProperty("unitPrice").GetDecimal(),
                    ["product_id"] = line.TryGetProperty("productId", out var productId) ? productId.GetInt32() : null,
                    ["tax_ids"] = line.TryGetProperty("taxIds", out var taxIds)
                        ? taxIds.EnumerateArray().Select(x => x.GetInt32()).ToArray() : Array.Empty<int>()
                });
            }
        }

        return new Dictionary<string, object?>
        {
            ["move_type"] = moveType,
            ["partner_id"] = partnerId > 0 ? partnerId : null,
            ["company_id"] = location.OdooCompanyId,
            ["journal_id"] = location.OdooSaleJournalId,
            ["ref"] = payload.TryGetProperty("sourceReference", out var reference) ? reference.GetString() : null,
            ["invoice_line_ids"] = invoiceLines.Select(x => new object[] { 0, 0, x }).ToArray()
        };
    }
}
