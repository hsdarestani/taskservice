using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private const string InspectionReviewQueue = "inspection-review";
    private const string InspectionPublicationQueue = "inspection-publication";
    private const string ReportPublicationQueue = "report-publication";
    private const string InvoicePublicationQueue = "invoice-publication";

    private sealed record DocumentQueues(string[] InspectionScopes, bool Protocols, bool Reports, bool Invoices)
    {
        public string[] Available =>
        [
            .. (InspectionScopes.Length > 0 ? new[] { InspectionReviewQueue } : []),
            .. (Protocols ? new[] { InspectionPublicationQueue } : []),
            .. (Reports ? new[] { ReportPublicationQueue } : []),
            .. (Invoices ? new[] { InvoicePublicationQueue } : [])
        ];
    }

    private static async Task<DocumentQueues> ReadDocumentQueues(ServiceDb db, Tenant tenant, Actor actor,
        FeaturePolicy policy, CancellationToken ct)
    {
        if (!actor.IsCompany) return new([], false, false, false);

        var memberId = actor.Membership!.Id;
        var inspections = policy.AvailableFor(actor, ElectricalFeatures.Inspections, false);
        var reports = policy.AvailableFor(actor, ElectricalFeatures.ReportProcessing, true);
        var invoices = policy.AvailableFor(actor, ElectricalFeatures.InvoiceProcessing, true);
        var reportGrants = inspections || reports
            ? await db.ReportPermissions.Where(x => x.TenantId == tenant.Id && x.MemberId == memberId)
                .Select(x => x.Permission).ToArrayAsync(ct)
            : [];
        string[] scopes = [];
        if (inspections && reportGrants.Contains("report.approve"))
        {
            var qualification = await LatestQualifications(db, tenant.Id).SingleOrDefaultAsync(x => x.MemberId == memberId, ct);
            var today = InspectionToday();
            scopes = qualification?.Scopes.Where(scope => Covers(qualification, scope, true, today)).ToArray() ?? [];
        }

        var canPublishReport = reportGrants.Contains("report.publish");
        var canPublishInvoice = invoices && await db.InvoicePermissions.AnyAsync(x =>
            x.TenantId == tenant.Id && x.MemberId == memberId && x.Permission == "invoice.publish", ct);
        return new(scopes, inspections && canPublishReport, reports && canPublishReport, canPublishInvoice);
    }

    private static IQueryable<ServiceRequest> InspectionReviewRequests(ServiceDb db, IQueryable<ServiceRequest> requests,
        string[] scopes, Guid member)
    {
        var history = db.Set<InspectionHistory>();
        return requests.Where(request => db.Set<Inspection>().Any(inspection =>
            inspection.TenantId == request.TenantId && inspection.RequestId == request.Id && scopes.Contains(inspection.Template) &&
            (inspection.Status == "submitted" && inspection.AuthorId != member ||
             inspection.Status == "approved" && history.Any(change =>
                 change.TenantId == inspection.TenantId && change.RequestId == inspection.RequestId &&
                 change.Revision == inspection.Revision && change.Action == "record_correction" && change.MemberId != member))));
    }

    private static IQueryable<ServiceRequest> InspectionPublicationRequests(ServiceDb db, IQueryable<ServiceRequest> requests)
    {
        var files = db.Set<InspectionCustomerFile>();
        var publications = db.Set<InspectionPublication>();
        // An explicitly revoked revision stays out of the queue until a new customer copy exists.
        return requests.Where(request => request.CustomerKey != null && files.Any(file =>
            file.TenantId == request.TenantId && file.RequestId == request.Id &&
            !files.Any(newer => newer.TenantId == file.TenantId && newer.RequestId == file.RequestId && newer.Revision > file.Revision) &&
            !publications.Where(x => x.TenantId == file.TenantId && x.RequestId == file.RequestId)
                .OrderByDescending(x => x.Sequence).Take(1).Any(latest =>
                    latest.Revision == file.Revision && (latest.Action == "revoke" || latest.RecipientKey == request.CustomerKey))));
    }

    private static IQueryable<ServiceRequest> ReportPublicationRequests(ServiceDb db, IQueryable<ServiceRequest> requests)
    {
        var ready = from report in db.Reports
                    join version in db.ReportVersions
                        on new { report.TenantId, report.RequestId, Version = report.CurrentVersion }
                        equals new { version.TenantId, version.RequestId, version.Version }
                    where version.Status == "approved" && db.ReportFiles.Any(file => file.TenantId == version.TenantId &&
                        file.RequestId == version.RequestId && file.Version == version.Version)
                    select report;
        return requests.Where(request => request.CustomerKey != null &&
            ready.Any(report => report.TenantId == request.TenantId && report.RequestId == request.Id));
    }

    private static IQueryable<ServiceRequest> InvoicePublicationRequests(ServiceDb db, IQueryable<ServiceRequest> requests)
    {
        var ready = from invoice in db.Invoices
                    join version in db.InvoiceVersions
                        on new { invoice.TenantId, InvoiceId = invoice.Id, Version = invoice.CurrentVersion }
                        equals new { version.TenantId, version.InvoiceId, version.Version }
                    where version.Status == "approved" && version.ScanStatus == "clean"
                    select invoice;
        return requests.Where(request => request.CustomerKey != null &&
            ready.Any(invoice => invoice.TenantId == request.TenantId && invoice.RequestId == request.Id));
    }
}
