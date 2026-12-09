using Microsoft.EntityFrameworkCore; 

namespace PremiumposIntegrationApi;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentLog> PaymentLogs => Set<PaymentLog>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<AccountingTenant> AccountingTenants => Set<AccountingTenant>();
    public DbSet<OdooConnection> OdooConnections => Set<OdooConnection>();
    public DbSet<PosLocationMapping> PosLocationMappings => Set<PosLocationMapping>();
    public DbSet<AccountingPartnerMapping> AccountingPartnerMappings => Set<AccountingPartnerMapping>();
    public DbSet<AccountingProductMapping> AccountingProductMappings => Set<AccountingProductMapping>();
    public DbSet<AccountingTaxMapping> AccountingTaxMappings => Set<AccountingTaxMapping>();
    public DbSet<AccountingPaymentMapping> AccountingPaymentMappings => Set<AccountingPaymentMapping>();
    public DbSet<AccountingAccountMapping> AccountingAccountMappings => Set<AccountingAccountMapping>();
    public DbSet<AccountingDealMapping> AccountingDealMappings => Set<AccountingDealMapping>();
    public DbSet<AccountingOutbox> AccountingOutboxes => Set<AccountingOutbox>();
    public DbSet<AccountingOutboxAttempt> AccountingOutboxAttempts => Set<AccountingOutboxAttempt>();
    public DbSet<PostedAccountingDocument> PostedAccountingDocuments => Set<PostedAccountingDocument>();
    public DbSet<AccountingIntegrationUser> AccountingIntegrationUsers => Set<AccountingIntegrationUser>();
    public DbSet<AccountingAuditEvent> AccountingAuditEvents => Set<AccountingAuditEvent>();
    public DbSet<AccountingReconciliationException> AccountingReconciliationExceptions => Set<AccountingReconciliationException>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AccountingTenant>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<AccountingOutbox>().HasIndex(x => new { x.TenantId, x.EventKey }).IsUnique();
        modelBuilder.Entity<PosLocationMapping>().HasIndex(x => new { x.TenantId, x.PosLocationId }).IsUnique();
    }
}
