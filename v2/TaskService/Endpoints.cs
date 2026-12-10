using System.Globalization;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapTaskService(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/tenants/{slug}").AddEndpointFilter<CsrfFilter>();
        group.MapGet("", TenantView);
        group.MapGet("/manifest.webmanifest", TenantManifest);
        group.MapGet("/brand/logo/{version:int}", DownloadCompanyLogo);
        group.MapGet("/requests", Requests);
        group.MapGet("/requests/{id:guid}", Request);
        group.MapPost("/requests", Submit).RequireRateLimiting("guest").WithMetadata(new RequestSizeLimitAttribute(1450000));
        group.MapGet("/catalog", ReadCatalog);
        group.MapGet("/edition", ReadTenantEdition);
        group.MapGet("/requests/{id:guid}/photos/{photoId:guid}", DownloadPhoto);
        group.MapGet("/requests/{id:guid}/work-photos", WorkPhotos);
        group.MapPost("/requests/{id:guid}/work-photos", AddWorkPhoto)
            .WithMetadata(new RequestSizeLimitAttribute(470000)).RequireRateLimiting("work-photo-upload");
        group.MapPost("/requests/{id:guid}/claim", ClaimRequest).RequireRateLimiting("guest");
        group.MapPost("/requests/{id:guid}/commands", Change);
        group.MapGet("/dispatch", DispatchCalendar);
        group.MapGet("/dispatch/availability", DispatchAvailability);
        group.MapGet("/dispatch/working-time", GetWorkingAvailability);
        group.MapGet("/dispatch/working-time/{technician:guid}", GetWorkingAvailability);
        group.MapPost("/dispatch/working-time/{technician:guid}", SaveWorkingAvailability)
            .WithMetadata(new RequestSizeLimitAttribute(16000));
        group.MapGet("/register", ReadRegister);
        group.MapGet("/register/assets/{id:guid}/passport", ReadAssetPassport);
        group.MapPost("/register", SaveRegister);
        group.MapGet("/search", SearchWorkspace);
        group.MapGet("/technicians", Technicians);
        group.MapGet("/rooms/{channel}", Messages);
        group.MapPost("/rooms/{channel}", PostMessage);
        MapInspections(group);
        MapReports(group);
        MapInvoices(group);
        MapNotificationPreferences(group);
        group.MapGet("/privacy/request-export", ExportCustomerRequests).RequireRateLimiting("customer-export");
        group.MapGet("/handover/inventory", ExportCompanyHandover).RequireRateLimiting("company-handover")
            .Produces<CompanyHandoverInventory>().ProducesProblem(403).ProducesProblem(404).Produces(429);
        MapPrivacyCases(group);
        group.MapPost("/requests/{id:guid}/contact-correction", CorrectRequestContact)
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        MapMailRecovery(group);
        MapPushSubscriptions(group);
        MapPlatform(app);
        MapErpApi(app);
        MapTeam(group);
        MapErpCustomerOnboarding(group);
        MapErpPortal(group);
        MapErpStageTwo(group);
        MapErpProspects(group);
        MapIntegrationInbox(app, group);
        group.MapGet("/integrations/erp", ReadErpSyncStatus);
    }

    internal static async Task<Tenant?> FindTenant(ServiceDb db, string slug, CancellationToken ct) =>
        slug.Length <= 63
            ? await db.ActiveTenants.AsNoTracking().SingleOrDefaultAsync(x => x.Slug == slug, ct)
            : null;

    private static async Task<IResult> TenantManifest(ServiceDb db, string slug, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var appearance = await ReadPortalAppearance(db, tenant, ct);
        var entry = $"/unternehmen/{tenant.Slug}";
        return Results.Json(new
        {
            id = entry,
            name = appearance?.Name ?? tenant.Name,
            short_name = appearance?.Name ?? tenant.Name,
            lang = "de",
            start_url = entry,
            scope = "/",
            display = "standalone",
            background_color = "#f5f8fc",
            theme_color = appearance?.Accent ?? tenant.Accent,
            icons = new[] { 192, 512 }.Select(size => new
            {
                src = $"/icons/taskservice-{size}.png", sizes = $"{size}x{size}", type = "image/png", purpose = "any maskable"
            })
        }, contentType: "application/manifest+json");
    }

    private static async Task<IResult> TenantView(ServiceDb db, string slug, HttpContext http, IConfiguration config, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
        var documentQueues = await ReadDocumentQueues(db, tenant, actor, policy, ct);
        var portal = tenant.Company.Edition == Editions.Erp ? await ErpPortals(db, tenant).AsNoTracking()
            .Select(row => new { row.AppearanceJson, row.LogoId, row.HideDefaultLogo, row.StageTwoJson, row.ProspectJson }).SingleOrDefaultAsync(ct) : null;
        var appearance = DecodePortal(portal?.AppearanceJson);
        var visibility = ErpVisibility.Read(portal?.StageTwoJson);
        return Results.Ok(new { tenant.Slug, tenant.Name, tenant.Accent, tenant.Company.Edition,
            LogoVersion = portal?.HideDefaultLogo == true ? null : tenant.LogoVersion, ErpLogoId = portal?.LogoId,
            PortalAppearance = appearance is null ? null : appearance with { Topics = null },
            ErpPortalEditing = CanEditErpPortal(config, tenant, actor),
            ErpDocuments = ErpRelay.Enabled(config, tenant.CompanyId) && actor.CustomerOrganizations.Length == 1 &&
                visibility.Allows(actor.PrimaryCustomer.HasValue ? "primary" : "contact"),
            ErpSelfRegistration = RegistrationAvailable(config, tenant) && visibility.SelfRegistration,
            ErpProspectAccess = SupportsProspects(tenant, config) && ErpProspectPolicy.Read(portal?.ProspectJson, Json).Enabled,
            ErpCustomer = tenant.Company.Edition == Editions.Erp && actor.CustomerOrganizations.Length == 1,
            TechnicianAvailable = ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.Dispatch),
            ReportsAvailable = ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.ReportProcessing),
            InvoicesAvailable = ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.InvoiceProcessing),
            IntakeAvailable = PortalServices(policy, appearance).Any(),
            ErpOnboarding = tenant.Company.Edition == Editions.Erp && TaskService.ErpOnboarding.Enabled(config),
            ErpManageCustomers = tenant.Company.Edition == Editions.Erp && TaskService.ErpOnboarding.Enabled(config) &&
                (actor.Membership?.Role == "admin" || actor.PrimaryCustomer != null && TaskService.ErpOnboarding.CompanyOption(config, tenant.CompanyId, "AllowDelegation")),
            ErpTenantSwitching = tenant.Company.Edition == Editions.Erp && TaskService.ErpOnboarding.Enabled(config) &&
                actor.CustomerOrganizations.Length != 0 && TaskService.ErpOnboarding.CompanyOption(config, tenant.CompanyId, "AllowTenantSwitching"),
            documentQueues = documentQueues.Available,
            HandoverAvailable = actor.Membership?.Role == "admin" && actor.BranchId is null &&
                policy.AvailableFor(actor, ElectricalFeatures.CompanyHandover, false),
            IntegrationsAvailable = actor.Membership?.Role == "admin" && policy.AvailableFor(actor, ElectricalFeatures.IntegrationInbox, true),
            OutboundIntegrationsAvailable = actor.Membership?.Role == "admin" && policy.AvailableFor(actor, ElectricalFeatures.IntegrationOutbound, false),
            InspectionSchedulesAvailable = actor.IsCompany && policy.AvailableFor(actor, ElectricalFeatures.Inspections, false),
            QualificationsAvailable = actor.Membership?.Role == "admin" && policy.AvailableFor(actor, ElectricalFeatures.Inspections, false),
            InstrumentsAvailable = actor.IsCompany && policy.AvailableFor(actor, ElectricalFeatures.Inspections, false),
            RegisterAvailable = actor.IsCompany && policy.AvailableFor(actor, ElectricalFeatures.Register, false),
            SearchAvailable = (actor.IsCompany || actor.IsTechnician) && policy.AvailableFor(actor, ElectricalFeatures.Search, true),
            CompanyRoomAvailable = CompanyRoomAvailable(actor, policy),
            DispatchAvailable = (actor.IsCompany || actor.IsTechnician) && policy.AvailableFor(actor, ElectricalFeatures.Dispatch, true), Role = actor.Membership?.Role, PrivacyNoticeUrl = ReleaseGate.PrivacyNotice(config) });
    }

    private static bool ValidRequestPriority(string? priority) => priority is "normal" or "high" or "urgent";

    private static bool CanPrioritize(ServiceRequest request) =>
        request.State is "verified" or "triage" or "assigned" or "scheduled" or "in_progress" or "awaiting_customer";

    private static async Task<IResult> Requests(ServiceDb db, string slug, Guid? cursor, string? view, string? q,
        string? queue, string? priority, string? origin, string? prospectState, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor == Actor.Guest)
            return ApiProblem.Denied();
        var query = db.Requests.AsNoTracking().Where(x => x.TenantId == tenant.Id &&
            (x.ProspectState == null || x.ProspectState != "unverified" && x.ProspectState != "anonymized"));
        var organizations = actor.CustomerOrganizations;
        var primary = actor.PrimaryCustomer;
        if (view == "mine")
            query = query.Where(x => x.CustomerKey == actor.Key && (x.ErpCustomerId == null || organizations.Contains(x.ErpCustomerId.Value)) ||
                primary != null && x.ErpCustomerId == primary);
        else if (!actor.IsCompany)
        {
            var technician = actor.IsTechnician ? actor.Membership!.Id : (Guid?)null;
            query = view == "staff"
                ? query.Where(x => technician != null && x.TechnicianId == technician)
                : query.Where(x => x.CustomerKey == actor.Key && (x.ErpCustomerId == null || organizations.Contains(x.ErpCustomerId.Value)) ||
                    primary != null && x.ErpCustomerId == primary || technician != null && x.TechnicianId == technician);
        }
        var companyView = view == "staff" && actor.IsCompany;
        if (origin is not null || prospectState is not null)
        {
            if (!companyView) return ApiProblem.Denied();
            if (tenant.Company.Edition != Editions.Erp || origin is not (null or "prospect" or "customer") ||
                prospectState is not (null or "review" or "accepted" or "rejected" or "spam" or "converted"))
                return ApiProblem.Error(422, "invalid_prospect_filter", "Wähle einen gültigen Interessentenfilter.");
            if (origin == "prospect") query = query.Where(r => r.ProspectState != null);
            if (origin == "customer") query = query.Where(r => r.ProspectState == null);
            if (prospectState is not null) query = query.Where(r => r.ProspectState == prospectState);
        }
        var operational = ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.Dispatch);
        var staffPolicy = companyView ? await ElectricalFeatures.LoadPolicy(db, tenant, ct) : null;
        var canUsePriority = staffPolicy?.AvailableFor(actor, ElectricalFeatures.Dispatch, true) == true;
        if (priority is not null)
        {
            if (!companyView) return ApiProblem.Denied();
            if (!canUsePriority) return ApiProblem.NotFound();
            if (!ValidRequestPriority(priority))
                return ApiProblem.Error(422, "invalid_request_priority", "Bitte wählen Sie eine gültige Priorität.");
            query = query.Where(x => x.Priority == priority);
        }
        if (queue is not null)
        {
            if (view != "staff" || !actor.IsCompany) return ApiProblem.Denied();
            switch (queue)
            {
                case "triage":
                    query = query.Where(x => x.State == "verified");
                    break;
                case "dispatch":
                    if (!canUsePriority) return ApiProblem.NotFound();
                    query = query.Where(x => x.State == "triage" || x.State == "assigned");
                    break;
                case "priority":
                    if (!canUsePriority) return ApiProblem.NotFound();
                    query = query.Where(x => x.Priority != "normal" && x.State != "completed" && x.State != "cancelled");
                    break;
                case InspectionReviewQueue or InspectionPublicationQueue or ReportPublicationQueue or InvoicePublicationQueue:
                    var documentQueues = await ReadDocumentQueues(db, tenant, actor, staffPolicy!, ct);
                    if (!documentQueues.Available.Contains(queue)) return ApiProblem.NotFound();
                    query = queue switch
                    {
                        InspectionReviewQueue => InspectionReviewRequests(db, query, documentQueues.InspectionScopes, actor.Membership!.Id),
                        InspectionPublicationQueue => InspectionPublicationRequests(db, query),
                        ReportPublicationQueue => ReportPublicationRequests(db, query),
                        _ => InvoicePublicationRequests(db, query)
                    };
                    break;
                default:
                    return ApiProblem.Error(422, "invalid_request_queue", "Wähle eine verfügbare Vorgangsliste.");
            }
        }
        if (!string.IsNullOrWhiteSpace(q))
        {
            if (q.Length > 160)
                return ApiProblem.Error(422, "invalid_search", "Der Suchbegriff darf höchstens 160 Zeichen umfassen.");
            var search = q.Trim().ToLowerInvariant();
            query = query.Where(x => x.Title.ToLower().Contains(search));
        }
        if (cursor is { } id)
            query = query.Where(x => x.Id.CompareTo(id) > 0);
        var appearance = await ReadPortalAppearance(db, tenant, ct);
        var rows = await query.OrderBy(x => x.Id).Take(51)
            .Select(x => new
            {
                x.Id, x.Title, x.State, x.Priority, x.Revision, x.CreatedAt, x.TechnicianId, x.ServiceCategory, x.ProspectState,
                Appointment = db.Appointments.Where(a => operational && a.TenantId == x.TenantId && a.RequestId == x.Id && !a.Cancelled)
                    .Select(a => new { a.StartsAt, a.EndsAt, a.ArrivalStatus, a.TimeZone }).FirstOrDefault()
            }).ToListAsync(ct);
        return Results.Ok(new
        {
            items = rows.Take(50).Select(x => new
            {
                x.Id, x.Title,
                State = view != "mine" && (actor.IsCompany || actor.IsTechnician && actor.Membership!.Id == x.TechnicianId)
                    ? x.State : Workflow.CustomerState(x.State),
                Priority = canUsePriority ? x.Priority : null,
                x.Revision, x.CreatedAt, x.ServiceCategory, x.ProspectState, ServiceLabel = PortalCategoryLabel(appearance, x.ServiceCategory), x.Appointment
            }),
            nextCursor = rows.Count > 50 ? rows[49].Id : (Guid?)null
        });
    }

    private static async Task<IResult> Request(ServiceDb db, string slug, Guid id, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || !actor.CanRead(request))
            return ApiProblem.NotFound();
        var appearance = await ReadPortalAppearance(db, tenant, ct);
        var staff = actor.IsCompany || actor.IsTechnician && actor.Membership!.Id == request.TechnicianId;
        var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
        var operational = ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.Dispatch);
        var priorityVisible = actor.IsCompany && policy.AvailableFor(actor, ElectricalFeatures.Dispatch, true);
        var history = await db.History.AsNoTracking().Where(x => x.TenantId == tenant.Id && x.RequestId == id)
            .OrderBy(x => x.Revision).Select(x => new { x.State, x.At, x.PrivateNote }).ToListAsync(ct);
        var appointment = !operational ? null : await db.Appointments.AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenant.Id && x.RequestId == id && !x.Cancelled, ct);
        http.Response.Headers.ETag = Tag(request.Revision);
        var ownContact = OwnsRequestContact(http, request);
        var erpOwned = await ErpOwnsRequest(db, tenant, request.Id, ct);
        var prospect = request.ProspectState is null ? null : new
        {
            state = request.ProspectState,
            forwarded = request.ProspectForwardedAt != null,
            conversionApproved = staff && await db.Set<ErpProspectConversion>()
                .AnyAsync(c => c.TenantId == tenant.Id && c.RequestId == id && c.CompletedAt == null, ct),
            canReview = staff && CanReviewProspect(actor, await ReadProspectPolicy(db, tenant, ct)),
            canApproveConversion = CanEditErpPortal(http.RequestServices.GetRequiredService<IConfiguration>(), tenant, actor) && erpOwned,
            canSetRetentionHold = CanEditErpPortal(http.RequestServices.GetRequiredService<IConfiguration>(), tenant, actor),
            retentionHold = staff && request.ProspectRetentionHold
        };
        return Results.Ok(new
        {
            request.Id, request.Title, request.Description, request.CreatedAt, request.Revision, prospect,
            State = staff ? request.State : Workflow.CustomerState(request.State),
            Priority = priorityVisible ? request.Priority : null,
            CanChangePriority = priorityVisible && CanPrioritize(request),
            TechnicianId = staff && operational ? request.TechnicianId : null,
            CanReadInternal = staff,
            InspectionAvailable = staff && policy.AvailableFor(actor, ElectricalFeatures.Inspections, false),
            InspectionPublicationAvailable = staff ? await CanPublishInspection(db, tenant, actor, ct) :
                request.CustomerKey == actor.Key && policy.AvailableFor(actor, ElectricalFeatures.Inspections, false),
            request.ServiceCategory, ServiceLabel = PortalCategoryLabel(appearance, request.ServiceCategory),
            IntakeAnswers = JsonSerializer.Deserialize<RecordedAnswer[]>(request.IntakeAnswersJson, Json),
            ContactName = actor.IsCompany || ownContact ? request.ContactName : null,
            ContactPhone = actor.IsCompany || ownContact ? request.ContactPhone : null,
            CanCorrectContact = ownContact && !erpOwned && ContactCorrectionOpen(request),
            Photos = await db.RequestPhotos.Where(x => x.TenantId == tenant.Id && x.RequestId == id && !x.WorkforceOnly)
                .OrderBy(x => x.Ordinal).Select(x => new { x.Id, x.Ordinal, x.ScanStatus }).ToListAsync(ct),
            History = history.Select(x => new
            {
                State = staff ? x.State : Workflow.CustomerState(x.State), x.At,
                PrivateNote = actor.IsCompany ? x.PrivateNote : null
            }),
            Appointment = appointment is null ? null : new
            {
                appointment.StartsAt, appointment.EndsAt, appointment.ArrivalStatus, appointment.TimeZone,
                appointment.UpdatedAt, appointment.CustomerConfirmedAt, appointment.CustomerNote
            },
            Actions = erpOwned ? [] : Workflow.Actions(request, actor, appointment)
                .Where(action => Workflow.SupportsEditionAction(tenant, action) && (action != "schedule" || priorityVisible)).ToArray()
        });
    }

    private static async Task<IResult> Technicians(ServiceDb db, string slug, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant || !ElectricalFeatures.SupportsEdition(tenant, ElectricalFeatures.Dispatch))
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        if (!(await Actor.Read(db, tenant, http, ct)).IsCompany)
            return ApiProblem.Denied();
        return Results.Ok(await db.Members.Where(x => x.TenantId == tenant.Id && x.Active && x.Role == "technician")
            .OrderBy(x => x.Name).Select(x => new { x.Id, x.Name }).ToListAsync(ct));
    }

    private static async Task<IResult> Submit(ServiceDb db, string slug, NewRequest body, HttpContext http,
        IConfiguration config, IDataProtectionProvider protection, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        if (!Valid(body.Title, 160) || !Valid(body.Description, 4000) || !Valid(body.Email, 254) ||
            !MailAddress.TryCreate(body.Email, out var mail) || mail.Address != body.Email)
            return ApiProblem.Error(422, "invalid_request", "Bitte ergänzen Sie Betreff, Beschreibung und eine gültige E-Mail-Adresse.");
        if (config.GetValue<bool>("Operations:RequireProductionReadiness") && !ReleaseGate.HasSettings(config))
            return ApiProblem.Error(503, "intake_unavailable", "Die Anfrage kann derzeit nicht entgegengenommen werden.");
        if (!ValidIntake(body))
            return ApiProblem.Error(422, "invalid_intake_details", "Bitte prüfen Sie Service, Kontaktdaten und die ausgewählten Fotos.");
        var native = NativeIdentity.Enabled(config);
        var holdMail = NativeIdentity.MailHeld(config);
        if (!Uri.TryCreate(config["PublicBaseUrl"], UriKind.Absolute, out var publicBase) ||
            publicBase.Scheme != "https" || !native && string.IsNullOrWhiteSpace(config["Mail:Host"]))
            return ApiProblem.Error(503, "verification_unavailable", "Die Bestätigung per E-Mail ist derzeit nicht verfügbar.");
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (body.Prospect && (!http.Request.IsHttps || !SupportsProspects(tenant, config) || IdentitySessions.IsWorkforce(http.User)))
            return ApiProblem.NotFound();
        if (!body.Prospect && native && (actor == Actor.Guest || IdentitySessions.IsWorkforce(http.User)))
            return ApiProblem.Error(401, "account_required", "Melden Sie sich mit Ihrem Kundenkonto an, um eine Demo-Anfrage zu erstellen.");
        if (!body.Prospect && native && !string.Equals(mail.Address, http.User.FindFirstValue("email"), StringComparison.OrdinalIgnoreCase))
            return ApiProblem.Error(422, "account_email_required", "Verwenden Sie die E-Mail-Adresse Ihres Kundenkontos.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _))
            return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        const string operation = "create-request";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body, Json));
        await Lock(db, $"{tenant.Id}:{actor.Key}:{operation}:{key}", ct);
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } previous)
            return Replay(http, previous, fingerprint);
        // Serialize new submissions with catalog changes, without serializing independent submissions.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended('electrical:policy',0))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock_shared(hashtextextended({"platform:" + slug}, 0))", ct);
        if (await FindTenant(db, slug, ct) is not { } current)
            return ApiProblem.NotFound();
        var policy = await ElectricalFeatures.LoadPolicy(db, current, ct);
        var appearance = await ReadPortalAppearance(db, current, ct);
        var offered = PortalServices(policy, appearance).ToArray();
        if (!offered.Any(service => body.Category is null || service.Id == body.Category))
            return ApiProblem.Error(409, "service_unavailable", "Dieser Service nimmt derzeit keine Anfragen entgegen.");
        if (!ServiceForms.TryRecord(current, offered, body, out var answers))
            return ApiProblem.Error(422, "invalid_service_form", "Bitte prüfen Sie die Zusatzangaben und Pflichtfotos für den gewählten Service.");
        Guid? organization = null;
        var prospectEmail = body.Prospect ? NativeIdentity.NormalizeEmail(mail.Address) : null;
        if (body.Prospect)
        {
            await LockCompanyForOperation(db, current.CompanyId, ct);
            if (await FindTenant(db, slug, ct) is not { Company.Edition: Editions.Erp } live || live.Id != current.Id ||
                !SupportsProspects(live, config) || !(await ReadProspectPolicy(db, live, ct)).Enabled ||
                !await ProspectMapped(db, live, ct) || prospectEmail is null)
                return ApiProblem.NotFound();

            await Lock(db, $"{live.Id}:prospect-intake", ct);
            var recent = DateTimeOffset.UtcNow.AddDays(-1);
            var submissions = db.Requests.Where(r => r.TenantId == live.Id && r.ProspectState != null && r.CreatedAt > recent);
            if (await submissions.CountAsync(r => r.ContactEmail == prospectEmail, ct) >= 3 ||
                await submissions.CountAsync(r => r.CreatedAt > recent.AddHours(23), ct) >= 100)
                return Results.StatusCode(429);
        }
        else if (current.Company.Edition == Editions.Erp && ErpOnboarding.Enabled(config))
        {
            await LockCompanyForOperation(db, current.CompanyId, ct);
            await Lock(db, $"{current.Id}:erp-exchange", ct);
            var live = await FindTenant(db, slug, ct);
            if (live is not { Company.Edition: Editions.Erp } || live.CompanyId != current.CompanyId || NativeIdentity.CustomerSubject(http.User) is null)
                return ApiProblem.Denied();
            var authorized = await ErpCustomerAccess.ActiveGrants(db, live, actor.Key).Select(x => x.CustomerId).Take(2).ToArrayAsync(ct);
            if (authorized.Length != 1) return ApiProblem.Error(403, "erp_customer_grant_required", "Für diese Anfrage ist ein freigeschalteter Kundenkontakt erforderlich.");
            organization = authorized[0];
        }
        var id = Guid.NewGuid();
        var request = new ServiceRequest
        {
            TenantId = tenant.Id, Id = id, Title = body.Title.Trim(), Description = body.Description.Trim(),
            ContactEmail = prospectEmail ?? mail.Address, CreatedAt = DateTimeOffset.UtcNow, ServiceCategory = body.Category,
            IntakeAnswersJson = JsonSerializer.Serialize(answers, Json),
            ContactName = body.Name?.Trim(), ContactPhone = body.Phone?.Trim(),
            ErpCustomerId = organization, CustomerKey = native && !body.Prospect ? actor.Key : null,
            State = native && !body.Prospect ? "verified" : "received", ProspectState = body.Prospect ? "unverified" : null
        };
        db.Requests.Add(request);
        await db.SaveChangesAsync(ct);
        QueuePhotos(db, request, body.Photos);
        Workflow.Record(db, request, actor, "request.created");
        if (native && !body.Prospect)
        {
            QueueErpRequest(db, current, request);
            var detail = new Uri(publicBase, $"/unternehmen/{tenant.Slug}/anfragen/{id}");
            Workflow.QueueMail(db, tenant.Id, protection, mail.Address, "Ihre Serviceanfrage ist eingegangen",
                $"Den aktuellen Stand sehen Sie in Ihrem Kundenkonto: {detail}", holdMail);
        }
        else
        {
            var token = RandomNumberGenerator.GetBytes(32);
            db.Claims.Add(new(tenant.Id, id, SHA256.HashData(token), request.CreatedAt.AddHours(24)));
            var mode = body.Prospect ? "?interessent=1" : "";
            var claim = new Uri(publicBase, $"/unternehmen/{tenant.Slug}/anfragen/{id}/bestaetigen{mode}#{Convert.ToHexStringLower(token)}");
            var mailId = Workflow.QueueMail(db, tenant.Id, protection, request.ContactEmail, "Bitte bestätigen Sie Ihre Serviceanfrage",
                $"Melden Sie sich über diesen Link an, um Ihre Anfrage zu bestätigen: {claim}", holdMail);
            if (body.Prospect) request.ProspectMailId = mailId;
        }
        var command = new Command(tenant.Id, actor.Key, operation, key, fingerprint, id,
            JsonSerializer.Serialize(new { id, status = request.State }, Json),
            $"/api/v1/tenants/{slug}/requests/{id}", 1, 201);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Replay(http, command, fingerprint);
    }

    private static async Task<IResult> ClaimRequest(ServiceDb db, string slug, Guid id, ClaimBody body,
        HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        var config = http.RequestServices.GetRequiredService<IConfiguration>();
        if (NativeIdentity.Enabled(config)) return await ClaimErpProspect(db, slug, tenant, id, body, http, config, ct);
        if (Actor.Subject(http.User) is not { } key || body.Token is not { Length: 64 } || !body.Token.All(Uri.IsHexDigit))
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"{tenant.Id}:request:{id}", ct);
        var claim = await db.Claims.FindAsync([tenant.Id, id], ct);
        if (claim is null || claim.ConsumedAt is not null || claim.ExpiresAt <= DateTimeOffset.UtcNow ||
            !CryptographicOperations.FixedTimeEquals(claim.Digest, SHA256.HashData(Convert.FromHexString(body.Token))) ||
            await FindRequest(db, tenant, id, ct) is not { State: "received", CustomerKey: null, ProspectState: null } request)
            return ApiProblem.NotFound();
        claim.ConsumedAt = DateTimeOffset.UtcNow;
        request.CustomerKey = key;
        request.State = "verified";
        request.Revision++;
        Workflow.Record(db, request, new(key, null), "request.claimed");
        QueueErpRequest(db, tenant, request);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Change(ServiceDb db, string slug, Guid id, RequestCommand body,
        HttpContext http, IDataProtectionProvider protection, IConfiguration config, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await Lock(db, $"{tenant.Id}:request:{id}", ct);
        await LockFeaturePolicy(db, slug, ct);
        await LockCompanyForOperation(db, tenant.CompanyId, ct);
        if (await FindTenant(db, slug, ct) is not { } currentTenant || !Workflow.SupportsEditionAction(currentTenant, body.Action))
            return ApiProblem.NotFound();
        tenant = currentTenant;
        var actor = await Actor.Read(db, tenant, http, ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || !actor.CanRead(request))
            return ApiProblem.NotFound();
        if (await ErpOwnsRequest(db, tenant, request.Id, ct))
            return ApiProblem.Error(409, "erp_request_owned", "Der ERP-Arbeitsbereich verwaltet den Status dieser Anfrage.");
        var tag = http.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrEmpty(tag))
            return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie den aktuellen Stand des Vorgangs.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _))
            return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var operation = $"request:{id}";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { body, tag }, Json));
        var combined = body.Action == "assign" &&
            (body.StartsAt is not null || body.EndsAt is not null || body.StartsAtLocal is not null || body.EndsAtLocal is not null);
        var booksAppointment = body.Action == "schedule" || combined;
        if (body.Action == "set_priority" && !actor.IsCompany) return ApiProblem.Denied();
        if ((booksAppointment || body.Action == "set_priority") &&
            (!actor.IsCompany || !await DispatchWriteAllowed(db, slug, actor, ct)))
            return ApiProblem.NotFound();
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } previous)
        {
            // State-changing retries still require a current write privilege on the resource.
            if (!(actor.IsCompany || actor.IsTechnician && actor.Membership!.Id == request.TechnicianId ||
                (body.Action is "resume" or "confirm_appointment") && request.CustomerKey == actor.Key))
                return ApiProblem.Denied();
            return Replay(http, previous, fingerprint);
        }
        if (tag != Tag(request.Revision))
            return ApiProblem.Error(412, "stale_revision", "Der Vorgang wurde inzwischen geändert.");
        var appointment = await db.Appointments.SingleOrDefaultAsync(x =>
            x.TenantId == tenant.Id && x.RequestId == id && !x.Cancelled, ct);
        if (!(body.Action == "set_priority" ? CanPrioritize(request) : Workflow.Actions(request, actor, appointment).Contains(body.Action)))
            return ApiProblem.Error(409, "invalid_transition", "Diese Änderung ist im aktuellen Zustand nicht möglich.");
        var previousCustomerState = Workflow.CustomerState(request.State);
        var previousArrival = appointment?.ArrivalStatus;
        switch (body.Action)
        {
            case "set_priority":
                if (!ValidRequestPriority(body.Priority))
                    return ApiProblem.Error(422, "invalid_request_priority", "Bitte wählen Sie eine gültige Priorität.");
                request.Priority = body.Priority!;
                break;
            case "triage": request.State = "triage"; break;
            case "request_information":
                request.ResumeState = request.State;
                request.State = "awaiting_customer";
                break;
            case "resume":
                request.State = request.ResumeState!;
                request.ResumeState = null;
                break;
            case "assign":
                if (body.TechnicianId is not { } assignee || !await ActiveTechnician(db, tenant.Id, assignee, ct))
                    return ApiProblem.Error(422, "invalid_technician", "Bitte wählen Sie eine aktive Fachkraft.");
                if (combined) goto case "schedule";
                if (appointment is not null)
                    appointment.Cancelled = true;
                request.TechnicianId = body.TechnicianId;
                request.State = "assigned";
                break;
            case "schedule":
                var useBerlin = body.StartsAtLocal is not null || body.EndsAtLocal is not null;
                var startSlot = useBerlin ? Workflow.ResolveBerlinSlot(body.StartsAtLocal, body.StartsAtFold) : body.StartsAt;
                var endSlot = useBerlin ? Workflow.ResolveBerlinSlot(body.EndsAtLocal, body.EndsAtFold) : body.EndsAt;
                var assigneeForSlot = combined ? body.TechnicianId : request.TechnicianId;
                if (body.MoveAppointment)
                {
                    if (combined || appointment is null || appointment.TechnicianId != assigneeForSlot || request.State != "scheduled")
                        return ApiProblem.Error(409, "appointment_changed", "Bitte laden Sie den Kalender erneut.");
                    endSlot = startSlot + (appointment.EndsAt - appointment.StartsAt);
                }
                if (startSlot is not { Year: >= 1900 and <= 2100 } starts || endSlot is not { Year: >= 1900 and <= 2100 } ends ||
                    starts <= DateTimeOffset.UtcNow || ends <= starts || ends - starts > TimeSpan.FromDays(1))
                    return ApiProblem.Error(422, "invalid_slot",
                        "Wählen Sie ein gültiges zukünftiges Zeitfenster. Bei der Zeitumstellung geben Sie bei doppelten Uhrzeiten die erste oder zweite Stunde an.");
                // Keep same-technician writers ordered in addition to the database exclusion constraint.
                if (assigneeForSlot is not { } selected)
                    return ApiProblem.Error(422, "invalid_technician", "Bitte wählen Sie eine aktive Fachkraft.");
                await Lock(db, $"{tenant.Id}:technician:{selected}", ct);
                if (!await ActiveTechnician(db, tenant.Id, selected, ct))
                    return ApiProblem.Error(422, "invalid_technician", "Bitte wählen Sie eine aktive Fachkraft.");
                var availability = await db.Set<WorkingAvailability>().FindAsync([tenant.Id, selected], ct);
                if (WorkingConflict(ReadSchedule(availability?.ScheduleJson), starts, ends) is { } conflict)
                    return conflict == "absence"
                        ? ApiProblem.Error(409, "technician_absent", "Die Fachkraft ist in diesem Zeitfenster abwesend.")
                        : ApiProblem.Error(409, "outside_working_hours", "Der Termin liegt außerhalb der Arbeitszeiten der Fachkraft.");
                if (appointment is not null)
                {
                    appointment.Cancelled = true;
                    await db.SaveChangesAsync(ct);
                }
                if (body.Note is { Length: > 0 } && !ValidMultilineText(body.Note, 500))
                    return ApiProblem.Error(422, "invalid_appointment_note", "Der Terminhinweis darf höchstens 500 Zeichen umfassen.");
                db.Appointments.Add(new(tenant.Id, Guid.NewGuid(), id, selected,
                    starts.ToUniversalTime(), ends.ToUniversalTime())
                {
                    UpdatedAt = DateTimeOffset.UtcNow,
                    CustomerNote = body.MoveAppointment ? appointment!.CustomerNote : body.Note?.Trim()
                });
                request.TechnicianId = selected;
                request.State = "scheduled";
                break;
            case "arrival":
                if (appointment is null || body.ArrivalStatus is not ("departed" or "delayed" or "arrived"))
                    return ApiProblem.Error(422, "invalid_arrival", "Bitte wählen Sie einen gültigen Einsatzstatus.");
                appointment.ArrivalStatus = body.ArrivalStatus;
                appointment.UpdatedAt = DateTimeOffset.UtcNow;
                break;
            case "appointment_note":
                if (appointment is null || body.Note is { Length: > 0 } && !ValidMultilineText(body.Note, 500))
                    return ApiProblem.Error(422, "invalid_appointment_note", "Der Terminhinweis darf höchstens 500 Zeichen umfassen.");
                appointment.CustomerNote = body.Note?.Trim();
                appointment.UpdatedAt = DateTimeOffset.UtcNow;
                break;
            case "confirm_appointment":
                appointment!.CustomerConfirmedAt = DateTimeOffset.UtcNow;
                appointment.UpdatedAt = appointment.CustomerConfirmedAt;
                break;
            case "start": request.State = "in_progress"; break;
            case "complete":
                if (!await db.Reports.AnyAsync(x => x.TenantId == tenant.Id && x.RequestId == id &&
                    x.PublishedVersion != null && x.CurrentVersion == x.PublishedVersion, ct))
                    return ApiProblem.Error(409, "report_publication_required", "Veröffentlichen Sie zuerst den aktuellen Arbeitsbericht.");
                request.State = "completed";
                break;
            case "cancel":
            case "reopen":
                if (body.Action == "reopen" && !ValidMultilineText(body.Note, 500))
                    return ApiProblem.Error(422, "missing_reopen_reason", "Bitte geben Sie einen Grund für die Wiedereröffnung an.");
                if (appointment is not null)
                    appointment.Cancelled = true;
                request.State = body.Action == "cancel" ? "cancelled" : "triage";
                request.ResumeState = null;
                request.TechnicianId = null;
                break;
        }

        request.Revision++;
        if (body.Action == "complete" && OutboundIntegrations.Enabled(config))
        {
            await LockFeaturePolicy(db, slug, ct);
            if (await FindTenant(db, slug, ct) is { } current &&
                (await ElectricalFeatures.LoadPolicy(db, current, ct)).Available(ElectricalFeatures.IntegrationOutbound, false))
                OutboundIntegrations.QueueCompletion(db, current, request, protection, config);
        }
        if (body.Action == "set_priority")
            db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, $"request.priority.{request.Priority}", id, DateTimeOffset.UtcNow));
        else
            Workflow.Record(db, request, actor, $"request.{body.Action}", body.Action == "reopen" ? body.Note!.Trim() : null);
        if (request.CustomerKey is not null &&
            (previousCustomerState != Workflow.CustomerState(request.State) || booksAppointment ||
             body.Action == "arrival" && previousArrival != appointment?.ArrivalStatus) &&
            Uri.TryCreate(config["PublicBaseUrl"], UriKind.Absolute, out var publicBase) && publicBase.Scheme == "https" &&
            (!string.IsNullOrWhiteSpace(config["Mail:Host"]) || NativeIdentity.MailHeld(config)))
        {
            var link = new Uri(publicBase, $"/unternehmen/{slug}/anfragen/{id}");
            Workflow.QueueMail(db, tenant.Id, protection, request.ContactEmail, "Ihre Serviceanfrage wurde aktualisiert",
                $"Melden Sie sich an, um die Änderung einzusehen: {link}", NativeIdentity.MailHeld(config));
        }
        var command = new Command(tenant.Id, actor.Key, operation, key, fingerprint, id,
            JsonSerializer.Serialize(new { id, revision = request.Revision }, Json), null, request.Revision, 200);
        db.Commands.Add(command);
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.Error(412, "stale_revision", "Der Vorgang wurde inzwischen geändert.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation })
        {
            return ApiProblem.Error(409, "appointment_conflict", "Die Fachkraft ist in diesem Zeitfenster bereits eingeplant.");
        }
        return Replay(http, command, fingerprint);
    }

    private static async Task<IResult> Messages(ServiceDb db, string slug, string channel, Guid? requestId, long? after,
        long? before, bool? recent, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!await CanReadRoom(db, tenant, actor, channel, requestId, ct))
            return ApiProblem.NotFound();
        var backwards = recent == true || before.HasValue;
        if (after is < 0 || before is <= 0 || backwards && after.HasValue)
            return ApiProblem.Error(422, "invalid_message_cursor", "Die Nachrichtenposition ist ungültig.");
        var room = db.Messages.AsNoTracking()
            .Where(x => x.TenantId == tenant.Id && x.RequestId == requestId && x.Channel == channel);
        var page = backwards
            ? room.Where(x => !before.HasValue || x.Sequence < before.Value).OrderByDescending(x => x.Sequence)
            : room.Where(x => x.Sequence > (after ?? 0)).OrderBy(x => x.Sequence);
        var rows = await page.Take(101)
            .Select(x => new { x.Sequence, x.Author, x.Body, x.SentAt }).ToListAsync(ct);
        var items = rows.Take(100);
        return Results.Ok(new { items = backwards ? items.Reverse() : items, next = rows.Count == 101 ? rows[99].Sequence : (long?)null });
    }

    private static async Task<IResult> PostMessage(ServiceDb db, string slug, string channel, Guid? requestId,
        NewMessage body, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant)
            return ApiProblem.NotFound();
        if (!Valid(body.Body, 2000))
            return ApiProblem.Error(422, "invalid_message", "Bitte geben Sie eine Nachricht ein.");
        await using var tx = await db.ForTenant(tenant.Id, ct);
        if (tenant.Company.Edition == Editions.Erp && requestId is { } id && channel is "customer" or "internal")
            await Lock(db, $"{tenant.Id}:request:{id}", ct);
        if (channel == "company")
        {
            await LockFeaturePolicy(db, slug, ct);
            if (await FindTenant(db, slug, ct) is not { } current)
                return ApiProblem.NotFound();
            tenant = current;
        }
        var actor = await Actor.Read(db, tenant, http, ct);
        if (!await CanReadRoom(db, tenant, actor, channel, requestId, ct))
            return ApiProblem.NotFound();
        if (tenant.Company.Edition == Editions.Erp && !actor.IsCompany && requestId is { } prospectId &&
            await FindRequest(db, tenant, prospectId, ct) is { ProspectState: "rejected" or "spam" })
            return ErpExchangeConflict("prospect_closed", "Die Kommunikation zu dieser Anfrage wurde beendet.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _))
            return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var operation = $"room:{channel}:{requestId}";
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body, Json));
        await Lock(db, $"{tenant.Id}:{operation}", ct);
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } previous)
            return Replay(http, previous, fingerprint);
        var message = new Message(tenant.Id, requestId, channel, actor.Membership?.Name ?? "Kunde",
            body.Body.Trim(), DateTimeOffset.UtcNow)
        {
            CustomerOrigin = tenant.Company.Edition == Editions.Erp && channel == "customer" && !IdentitySessions.IsWorkforce(http.User)
        };
        db.Messages.Add(message);
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "message.created", requestId ?? tenant.Id, message.SentAt));
        await db.SaveChangesAsync(ct);
        var command = new Command(tenant.Id, actor.Key, operation, key, fingerprint, requestId ?? tenant.Id,
            JsonSerializer.Serialize(new { message.Sequence }, Json), null, null, 201);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Replay(http, command, fingerprint);
    }

    internal static async Task<bool> CanReadRoom(ServiceDb db, Tenant tenant, Actor actor, string channel, Guid? requestId,
        CancellationToken ct)
    {
        if (channel == "company")
            return requestId is null && actor.Membership is not null &&
                CompanyRoomAvailable(actor, await ElectricalFeatures.LoadPolicy(db, tenant, ct));
        if (channel is not ("customer" or "internal") || requestId is null ||
            channel == "internal" && actor.Membership is null)
            return false;
        return await FindRequest(db, tenant, requestId.Value, ct) is { } request && actor.CanRead(request) &&
            (channel != "internal" || actor.IsCompany || actor.IsTechnician && request.TechnicianId == actor.Membership!.Id);
    }

    private static bool CompanyRoomAvailable(Actor actor, FeaturePolicy policy) =>
        (actor.IsCompany || actor.IsTechnician) && policy.AvailableFor(actor, ElectricalFeatures.CompanyRoom, true);

    private static Task<ServiceRequest?> FindRequest(ServiceDb db, Tenant tenant, Guid id, CancellationToken ct) =>
        db.Requests.SingleOrDefaultAsync(x => x.TenantId == tenant.Id && x.Id == id, ct);

    private static Task<int> Lock(ServiceDb db, string key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);

    private static bool Valid(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Contains('\0');

    private static bool ValidMultilineText(string? value, int maximum) =>
        Valid(value, maximum) && !value!.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));

    private static string Tag(int revision) => $"\"r{revision.ToString(CultureInfo.InvariantCulture)}\"";

    private static IResult Replay(HttpContext http, Command previous, byte[] fingerprint)
    {
        if (!CryptographicOperations.FixedTimeEquals(previous.Fingerprint, fingerprint))
            return ApiProblem.Error(409, "idempotency_conflict", "Dieser Schlüssel wurde bereits für eine andere Anfrage verwendet.");
        if (previous.Revision is int revision)
            http.Response.Headers.ETag = Tag(revision);
        if (previous.Location is { } location)
            http.Response.Headers.Location = location;
        return Results.Content(previous.Response, "application/json", statusCode: previous.Status);
    }
}

public sealed record NewRequest(string Title, string Description, string Email, string? Category = null,
    string? Name = null, string? Phone = null, NewRequestPhoto?[]? Photos = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Dictionary<string, string>? Answers = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? FormVersion = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool Prospect = false);
public sealed record ClaimBody(string Token, string? Password = null);
public sealed record RequestCommand(string Action, Guid? TechnicianId, DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt, string? ArrivalStatus, string? StartsAtLocal, string? EndsAtLocal, string? StartsAtFold,
    string? EndsAtFold, string? Note,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool MoveAppointment = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Priority = null);
public sealed record NewMessage(string Body);
