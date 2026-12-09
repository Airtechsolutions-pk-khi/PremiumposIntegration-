using System.ComponentModel.DataAnnotations;

namespace PremiumposIntegrationApi;

public enum AccountingOutboxStatus { Pending = 1, Processing = 2, Posted = 3, Failed = 4, Cancelled = 5 }
public enum OdooEnvironment { Development = 1, Staging = 2, Production = 3 }

public class AccountingTenant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [Required] public string Code { get; set; } = string.Empty;
    [Required] public string LegalName { get; set; } = string.Empty;
    public string CountryCode { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    public string? TaxRegistration { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class OdooConnection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    [Required] public string BaseUrl { get; set; } = string.Empty;
    [Required] public string Database { get; set; } = string.Empty;
    public string ApiUserReference { get; set; } = string.Empty;
    public string SecretReference { get; set; } = string.Empty;
    public OdooEnvironment Environment { get; set; } = OdooEnvironment.Production;
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class PosLocationMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid ConnectionId { get; set; }
    [Required] public string PosCompanyId { get; set; } = string.Empty;
    [Required] public string PosLocationId { get; set; } = string.Empty;
    public int OdooCompanyId { get; set; }
    public int? OdooBranchId { get; set; }
    public int? OdooWarehouseId { get; set; }
    public int? OdooSaleJournalId { get; set; }
    public bool Enabled { get; set; } = true;
}

public class AccountingPartnerMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    [Required] public string ExternalPartyId { get; set; } = string.Empty;
    public int OdooPartnerId { get; set; }
    public int? OdooReceivableAccountId { get; set; }
    public int? OdooPayableAccountId { get; set; }
    public bool Enabled { get; set; } = true;
}

public class AccountingProductMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    [Required] public string PosItemId { get; set; } = string.Empty;
    public string? PosVariantId { get; set; }
    public int OdooProductId { get; set; }
    public string? OdooUomCode { get; set; }
    public int? OdooIncomeAccountId { get; set; }
    public bool Enabled { get; set; } = true;
}

public class AccountingTaxMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string PosTaxKey { get; set; } = string.Empty;
    public int OdooTaxId { get; set; }
    public decimal Amount { get; set; }
    public string AmountType { get; set; } = "percent";
    public DateTime EffectiveFromUtc { get; set; } = DateTime.UtcNow;
    public DateTime? EffectiveToUtc { get; set; }
    public bool Enabled { get; set; } = true;
}

public class AccountingPaymentMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string PosPaymentMethodId { get; set; } = string.Empty;
    public int OdooJournalId { get; set; }
    public int? OdooClearingAccountId { get; set; }
    public bool Enabled { get; set; } = true;
}

public class AccountingAccountMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string Type { get; set; } = string.Empty;
    public string PosCode { get; set; } = string.Empty;
    public int OdooAccountId { get; set; }
    public bool Enabled { get; set; } = true;
}

public class AccountingDealMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string PosDealId { get; set; } = string.Empty;
    public int? OdooAllocationAccountId { get; set; }
    public string AllocationJson { get; set; } = "{}";
    public int Version { get; set; } = 1;
    public bool Enabled { get; set; } = true;
}

public class AccountingOutbox
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string EventKey { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string PosLocationId { get; set; } = string.Empty;
    public int PayloadVersion { get; set; } = 1;
    public string Payload { get; set; } = "{}";
    public string PayloadHash { get; set; } = string.Empty;
    public AccountingOutboxStatus Status { get; set; } = AccountingOutboxStatus.Pending;
    public int Attempts { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public string? ErrorCategory { get; set; }
    public string? Error { get; set; }
    public string? CallbackStatus { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class AccountingOutboxAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OutboxId { get; set; }
    public int AttemptNumber { get; set; }
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public int? ResponseStatus { get; set; }
    public string? ErrorCategory { get; set; }
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAtUtc { get; set; }
}

public class PostedAccountingDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid? OutboxId { get; set; }
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string DocumentType { get; set; } = string.Empty;
    public int OdooDocumentId { get; set; }
    public string? OdooDocumentNumber { get; set; }
    public decimal Amount { get; set; }
    public DateTime PostedAtUtc { get; set; } = DateTime.UtcNow;
}

public class AccountingIntegrationUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    [Required] public string Email { get; set; } = string.Empty;
    [Required] public string Role { get; set; } = "viewer";
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class AccountingAuditEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? TenantId { get; set; }
    public string Actor { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string? Details { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class AccountingReconciliationException
{
    public Guid Id { set; get; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string PosLocationId { get; set; } = string.Empty;
    public DateTime BusinessDateUtc { get; set; }
    public decimal PosTotal { get; set; }
    public decimal AccountingTotal { get; set; }
    public string Status { get; set; } = "open";
    public string? AssignedTo { get; set; }
    public string? Resolution { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
