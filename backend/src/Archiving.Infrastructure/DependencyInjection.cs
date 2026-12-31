using Archiving.Application.Common.Interfaces;
using Archiving.Infrastructure.Auth;
using Archiving.Infrastructure.EventHandlers;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Persistence.Interceptors;
using Archiving.Infrastructure.Security;
using Archiving.Infrastructure.Security.KeyManagement;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Archiving.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var conn = config.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is not configured.");
        // MySQL or SQL Server, from Database:Provider — or read off the connection string when
        // that setting is absent, so existing deployments need no config change.
        var provider = DatabaseProviders.Parse(config["Database:Provider"], conn);

        services.AddScoped<AuditableEntityInterceptor>();

        services.AddDbContext<AppDbContext>((sp, options) =>
        {
            options.UseArchivingDatabase(provider, conn);
            options.AddInterceptors(sp.GetRequiredService<AuditableEntityInterceptor>());
        });

        // ---- In-process domain event bus (MediatR) ----
        // The assembly scan also registers open-generic handlers (e.g. EventLogHandler<>), so it must
        // NOT be registered again manually or every event would be logged twice.
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly);  // Infrastructure handlers
            cfg.RegisterServicesFromAssembly(typeof(ICurrentUser).Assembly);          // Application handlers
        });

        // Security & auth
        services.Configure<JwtOptions>(config.GetSection(JwtOptions.SectionName));
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IAuthService, AuthService>();

        // ---- Key management (envelope encryption) ----
        // Registered before storage: the object store will not construct without a working KMS, which is
        // what guarantees there is no code path that archives a document unencrypted.
        services.AddKeyManagement(config);

        // ---- Object storage: encrypted file server ----
        // LocalFileStorage stays registered as a concrete type, not as IFileStorage. It is no longer the
        // store — it is the reader for AENC1/AENC2/plaintext objects written before this change, so an
        // existing archive keeps opening while migration runs.
        services.AddSingleton<Storage.LocalFileStorage>();
        services.AddSingleton<IFileStorage, Storage.EncryptedFileServerStorage>();

        // Retrieval gate: RBAC + ABAC + clearance, all of it before a data key is ever unwrapped.
        services.AddScoped<Security.ISecureArchiveReader, Security.SecureArchiveReader>();

        // Licensing: offline, signature-verified, bound to this machine's fingerprint.
        // Singleton because the fingerprint and the verified licence are process-wide facts.
        services.Configure<Licensing.LicenseOptions>(config.GetSection(Licensing.LicenseOptions.SectionName));
        services.AddSingleton<ILicenseService, Licensing.LicenseService>();

        // Cross-cutting + modules
        services.AddScoped<IAuditWriter, Services.AuditWriter>();
        // Scoped, not transient: it caches the caller's roles and department for the request.
        services.AddScoped<IAccessScope, Services.AccessScope>();
        services.AddScoped<IOrganizationService, Services.OrganizationService>();
        services.AddScoped<Archiving.Application.Features.Organization.IOrgStructureImportService, Services.OrgStructureImportService>();
        services.AddScoped<Archiving.Application.Features.Organization.IOrgStructureService, Services.OrgStructureService>();
        // Shared core: the employee register and work sites every module points at.
        services.AddScoped<Archiving.Application.Features.Core.ISiteService, Services.Core.SiteService>();
        services.AddScoped<Archiving.Application.Features.Core.IEmployeeService, Services.Core.EmployeeService>();
        services.AddScoped<Archiving.Application.Features.Core.ILookupService, Services.Core.LookupService>();
        // Approval layer over the workflow engine: the engine calls the outcome handler, which calls
        // the effect registered for the request type.
        services.AddScoped<Archiving.Application.Features.Core.IApprovalService, Services.Core.ApprovalService>();
        services.AddScoped<Archiving.Application.Features.Core.IApprovalOutcomeHandler, Services.Core.ApprovalOutcomeHandler>();
        services.AddScoped<Archiving.Application.Features.Core.IApprovalEffect, Services.Hr.PersonnelActionEffectHandler>();
        services.AddScoped<ISensitiveDataProtector, Security.Crypto.SensitiveDataProtector>();
        // HR
        services.AddScoped<Archiving.Application.Features.Hr.IActionTypeService, Services.Hr.ActionTypeService>();
        services.AddScoped<Archiving.Application.Features.Hr.IEmployeeFileService, Services.Hr.EmployeeFileService>();
        services.AddScoped<Archiving.Application.Features.Hr.IEmployeeImportService, Services.Hr.EmployeeImportService>();
        services.AddScoped<Archiving.Application.Features.Hr.IPersonnelActionService, Services.Hr.PersonnelActionService>();
        services.AddScoped<Archiving.Application.Features.Hr.IClearanceService, Services.Hr.ClearanceService>();
        services.AddScoped<Archiving.Application.Features.Hr.IHrCalendarService, Services.Hr.HrCalendarService>();
        services.AddScoped<Archiving.Application.Features.Hr.ILeaveTypeService, Services.Hr.LeaveTypeService>();
        services.AddScoped<Archiving.Application.Features.Hr.ILeaveService, Services.Hr.LeaveService>();
        services.AddScoped<Archiving.Application.Features.Core.IApprovalEffect, Services.Hr.LeaveEffectHandler>();
        services.AddScoped<Archiving.Application.Features.Hr.IPunchCorrectionService, Services.Hr.PunchCorrectionService>();
        services.AddScoped<Archiving.Application.Features.Core.IApprovalEffect, Services.Hr.PunchCorrectionEffectHandler>();
        services.AddScoped<Archiving.Application.Features.Core.IApprovalEffect, Services.MailExceptionEffectHandler>();
        services.AddScoped<Archiving.Application.Features.InternalMail.IMailHierarchyService, Services.MailHierarchyService>();
        services.AddScoped<Archiving.Application.Features.Core.IRequestForm, Services.Hr.LeaveForms>();
        services.AddScoped<Archiving.Application.Features.Hr.IShiftService, Services.Hr.ShiftService>();
        services.AddScoped<Archiving.Application.Features.Hr.IAttendanceService, Services.Hr.AttendanceService>();
        services.AddScoped<Archiving.Application.Features.Hr.IPayrollSettingsService, Services.Hr.PayrollSettingsService>();
        services.AddScoped<Archiving.Application.Features.Hr.IPayrollService, Services.Hr.PayrollService>();
        // Supply (اللوازم والمخازن)
        services.AddScoped<Archiving.Application.Features.Supply.ISupplyCatalogService, Services.Supply.SupplyCatalogService>();
        services.AddScoped<Archiving.Application.Features.Supply.IItemImportService, Services.Supply.ItemImportService>();
        services.AddScoped<Archiving.Application.Features.Supply.ISupplyStockService, Services.Supply.SupplyStockService>();
        services.AddScoped<Archiving.Application.Features.Supply.ISupplyDocumentService, Services.Supply.SupplyDocumentService>();
        services.AddScoped<Archiving.Application.Features.Core.IApprovalEffect, Services.Supply.SupplyDocumentEffectHandler>();
        services.AddScoped<Archiving.Application.Features.Supply.IIssueRequestService, Services.Supply.IssueRequestService>();
        services.AddScoped<Archiving.Application.Features.Core.IApprovalEffect, Services.Supply.IssueRequestEffectHandler>();
        services.AddScoped<Archiving.Application.Features.Supply.ISupplyCountService, Services.Supply.SupplyCountService>();
        services.AddScoped<Archiving.Application.Features.Supply.IMaintenanceService, Services.Supply.MaintenanceService>();
        services.AddScoped<Archiving.Application.Features.Supply.IOpeningBalanceService, Services.Supply.OpeningBalanceService>();
        // Finance: the shared cash desk. ICashDesk is what parking and taxis collect through.
        services.AddScoped<Archiving.Application.Features.Finance.ITariffService, Services.Finance.TariffService>();
        services.AddScoped<Archiving.Application.Features.Finance.ICashShiftService, Services.Finance.CashShiftService>();
        services.AddScoped<Archiving.Application.Features.Finance.ICashDesk, Services.Finance.CashDesk>();
        services.AddScoped<Archiving.Application.Features.Finance.IReceiptService, Services.Finance.ReceiptService>();
        services.AddScoped<Archiving.Application.Features.Finance.IBankDepositService, Services.Finance.BankDepositService>();
        // Taxis (التكاسي والعمومي): the departure permit, paid for through ICashDesk. Voiding its receipt cancels it.
        services.AddScoped<Archiving.Application.Features.Finance.IReceiptSource, Services.Taxi.PermitReceiptSource>();
        services.AddScoped<Archiving.Application.Features.Taxi.IPermitDeskService, Services.Taxi.PermitDeskService>();
        services.AddScoped<Archiving.Application.Features.Taxi.IGateService, Services.Taxi.GateService>();
        services.AddScoped<Archiving.Application.Features.Taxi.IPermitService, Services.Taxi.PermitService>();
        services.AddScoped<Archiving.Application.Features.Taxi.IPermitReportService, Services.Taxi.PermitReportService>();
        // Parking (المبيت): taking cars in, the website's bookings, and the reports.
        services.AddScoped<Services.Parking.DocumentHasher>();
        services.AddScoped<Services.Parking.CarForm>();
        services.AddScoped<Archiving.Application.Features.Parking.IParkingIntakeService, Services.Parking.ParkingIntakeService>();
        services.AddScoped<Archiving.Application.Features.Parking.IParkingRequestService, Services.Parking.ParkingRequestService>();
        services.AddScoped<Archiving.Application.Features.Parking.IParkingLotService, Services.Parking.ParkingLotService>();
        services.AddScoped<Archiving.Application.Features.Parking.IBookingGateway, Services.Parking.BookingGateway>();
        services.AddScoped<Archiving.Application.Features.Parking.IBookingService, Services.Parking.BookingService>();
        services.AddScoped<Archiving.Application.Features.Parking.IParkingReportService, Services.Parking.ParkingReportService>();
        services.AddScoped<IReportTemplateService, Services.ReportTemplateService>();
        services.AddScoped<IGroupService, Services.GroupService>();
        services.AddScoped<IDiwanService, Services.DiwanService>();
        services.AddScoped<IInternalMailService, Services.InternalMailService>();
        services.AddScoped<IDocumentService, Services.DocumentService>();
        // The engine, and the piece that turns its decisions into internal correspondence. The router
        // deliberately does not depend on IInternalMailService: composing is what starts a workflow, so
        // generated step mail must not go back through it.
        services.AddScoped<IWorkflowMailRouter, Services.WorkflowMailRouter>();
        services.AddScoped<Services.WorkflowService>();
        services.AddScoped<IWorkflowService>(sp => sp.GetRequiredService<Services.WorkflowService>());
        services.AddScoped<IApproverAbsence, Services.Hr.ApproverAbsenceService>();
        services.AddScoped<INotificationService, Services.NotificationService>();
        services.AddScoped<IPhysicalArchiveService, Services.PhysicalArchiveService>();
        services.AddScoped<IArchiveTreeService, Services.ArchiveTreeService>();
        services.AddScoped<ILocationService, Services.LocationService>();
        services.AddScoped<ILifecycleService, Services.LifecycleService>();
        services.AddScoped<IDestructionEligibilityService, Services.DestructionEligibilityService>();
        services.AddScoped<ILegalHoldService, Services.LegalHoldService>();
        services.AddScoped<IDispositionService, Services.DispositionService>();
        services.AddScoped<ICertificateService, Services.CertificateService>();
        services.AddScoped<IDestructionService, Services.DestructionService>();
        services.AddScoped<IReportService, Services.ReportService>();
        services.AddScoped<IUserAdminService, Services.UserAdminService>();
        services.AddScoped<IDelegationService, Services.DelegationService>();
        services.AddScoped<IEscalationService, Services.EscalationService>();
        services.AddScoped<IDocumentTimelineService, Services.DocumentTimelineService>();
        services.AddScoped<INumberingService, Services.NumberingService>();
        services.AddScoped<IIntegrationHookService, Services.IntegrationHookService>();
        services.AddScoped<IExternalDirectoryService, Services.ExternalDirectoryService>();
        services.AddHttpClient("webhooks", c => c.Timeout = TimeSpan.FromSeconds(15));

        // Preservation / integrity (ISO 16363, 15489, 19005)
        services.AddScoped<IFixityService, Services.FixityService>();
        services.AddScoped<IAuditVerificationService, Services.AuditVerificationService>();
        services.AddScoped<IPdfaValidator, Services.VeraPdfValidator>();
        services.AddScoped<IPreservationService, Services.PreservationService>();
        services.AddScoped<IPreservationPackageService, Services.PreservationPackageService>();
        services.AddScoped<IDesignatedCommunityService, Services.DesignatedCommunityService>();
        services.AddScoped<IRecordMetadataService, Services.RecordMetadataService>();
        services.AddScoped<IPreservationPolicyService, Services.PreservationPolicyService>();

        // Full-text search (extract words inside files): managed PDF text + Tesseract OCR for scans.
        services.AddSingleton<ITextExtractionService, Services.TextExtractionService>();
        services.AddScoped<ITextIndexingService, Services.TextIndexingService>();

        // QuestPDF runs under the Community License (see docs/iso-compliance.md — confirm eligibility).
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        // Must happen before the first render: without the vendored Arabic faces QuestPDF falls
        // back to a Latin font and Arabic prints as blank boxes.
        Services.LetterheadRenderer.RegisterFonts();

        // Slot-based letterhead for outgoing correspondence.
        services.AddSingleton<ILetterheadRenderer, Services.LetterheadRenderer>();
        services.AddScoped<ILetterheadService, Services.LetterheadService>();
        services.AddScoped<Services.LetterheadMigrator>();

        // Background jobs. Each one runs on a single node at a time (SQL lease), so two application
        // servers behind the load balancer do not both send the same notifications or webhooks.
        services.AddSingleton<Cluster.IJobLease, Cluster.SqlJobLease>();
        services.AddHostedService<Services.EscalationBackgroundService>();
        services.AddHostedService<Services.RetentionDispositionBackgroundService>();
        services.AddHostedService<Services.DelegationExpiryBackgroundService>();
        services.AddHostedService<Services.HrDailyBackgroundService>();
        services.AddHostedService<Services.MetricsSnapshotBackgroundService>();
        services.AddHostedService<Services.WebhookDeliveryBackgroundService>();
        services.AddHostedService<Services.FixityVerificationBackgroundService>();
        services.AddHostedService<Services.TextExtractionBackgroundService>();

        // ---- E-mail notifications ----
        services.Configure<Email.EmailOptions>(config.GetSection(Email.EmailOptions.SectionName));
        services.AddSingleton<Email.IEmailTransport, Email.SmtpEmailTransport>();
        services.AddScoped<Email.EmailDispatcher>();
        services.AddScoped<Archiving.Application.Features.Email.IEmailAdminService, Email.EmailAdminService>();
        services.AddHostedService<Email.EmailDeliveryBackgroundService>();

        return services;
    }
}
