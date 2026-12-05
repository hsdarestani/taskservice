using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapInspections(RouteGroupBuilder group)
    {
        MapInstruments(group);
        MapQualifications(group);
        MapInspectionSchedules(group);
        MapInspectionPublications(group);
        group.MapGet("/requests/{id:guid}/inspection", ReadInspection);
        group.MapGet("/requests/{id:guid}/inspection/protocols/{revision:int}/pdf", DownloadInspectionProtocol);
        group.MapPost("/requests/{id:guid}/inspection/commands", ChangeInspection)
            .WithMetadata(new RequestSizeLimitAttribute(65536));
        group.MapGet("/requests/{id:guid}/inspection/assets", InspectionAssets);
    }

    private static bool InspectionStaff(Actor actor, ServiceRequest request) =>
        actor.IsCompany || actor.IsTechnician && actor.Membership!.Id == request.TechnicianId;

    private static async Task<bool> InspectionReviewer(ServiceDb db, Tenant tenant, Actor actor, CancellationToken ct) =>
        actor.IsCompany && await db.ReportPermissions.AnyAsync(x => x.TenantId == tenant.Id &&
            x.MemberId == actor.Membership!.Id && x.Permission == "report.approve", ct);

    private static async Task<string[]> InspectionActions(ServiceDb db, Tenant tenant, Actor actor,
        ServiceRequest request, Inspection? row, FeaturePolicy policy, CancellationToken ct)
    {
        if (!policy.AvailableFor(actor, ElectricalFeatures.Inspections, false)) return [];
        if (row is null)
            return actor.Membership?.Role == "admin" && policy.AvailableFor(actor, ElectricalFeatures.Register, false) &&
                request.State is not ("cancelled" or "completed") ? ["create"] : [];
        if (row.Status is "draft" or "returned" && request.State is not ("cancelled" or "completed") &&
            (actor.Membership?.Role == "admin" || actor.IsTechnician && actor.Membership!.Id == request.TechnicianId))
            return ["save", "submit"];
        if (row.Status == "approved" && JsonSerializer.Deserialize<InspectionEvidence>(row.Evidence, Json) is { } evidence &&
            !string.IsNullOrWhiteSpace(evidence.Defects))
        {
            var follow = ReadFollowUp(row);
            if (follow?.Status is null or "returned" && (actor.Membership?.Role == "admin" || actor.IsTechnician && actor.Membership!.Id == request.TechnicianId))
                return ["record_correction"];
            if (follow is { Status: "recorded" } && follow.AuthorId != actor.Membership!.Id && await InspectionReviewer(db, tenant, actor, ct))
                return ["review_correction", "return_correction"];
        }
        if (row.Status == "submitted" && row.AuthorId != actor.Membership!.Id &&
            await InspectionReviewer(db, tenant, actor, ct))
            return ["approve", "return"];
        return [];
    }

    private static async Task<IResult> ReadInspection(ServiceDb db, string slug, Guid id, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || !InspectionStaff(actor, request))
            return ApiProblem.NotFound();
        var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
        if (!policy.AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        var row = await db.Set<Inspection>().AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenant.Id && x.RequestId == id, ct);
        var actions = await InspectionActions(db, tenant, actor, request, row, policy, ct);
        var history = await db.Set<InspectionHistory>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.RequestId == id)
            .OrderByDescending(x => x.Revision).Take(30).Select(x => new { x.Revision, x.Action, x.At, x.Snapshot }).ToListAsync(ct);
        var asset = row is null ? null : await db.Set<RegisterEntry>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.Id == row.AssetId)
            .Select(x => new { x.Id, x.Label, x.Reference }).SingleAsync(ct);
        var qualification = await LatestQualifications(db, tenant.Id).SingleOrDefaultAsync(x => x.MemberId == actor.Membership!.Id, ct);
        var today = InspectionToday();
        var protocols = await db.Set<InspectionProtocolFile>().AsNoTracking()
            .Where(x => x.TenantId == tenant.Id && x.RequestId == id)
            .OrderByDescending(x => x.Revision).Take(30).Select(x => new { x.Revision, x.CreatedAt, x.Checksum }).ToListAsync(ct);
        http.Response.Headers.ETag = Tag(row?.Revision ?? 0);
        return Results.Ok(new { revision = row?.Revision ?? 0, status = row?.Status, template = row?.Template,
            asset, passportAvailable = row is not null && request.State != "cancelled" &&
                policy.AvailableFor(actor, ElectricalFeatures.Register, false),
            evidence = row is null ? null : JsonSerializer.Deserialize<InspectionEvidence>(row.Evidence, Json),
            instrument = row?.InstrumentSnapshot is { } instrumentJson ? JsonSerializer.Deserialize<InstrumentSnapshot>(instrumentJson, Json) : null,
            followUp = row is null ? null : ReadFollowUp(row),
            qualification = new { required = true, mayInspect = row is not null && Covers(qualification, row.Template, false, today), mayReview = row is not null && Covers(qualification, row.Template, true, today) },
            protocols = protocols.Select(x => new { x.Revision, x.CreatedAt, sha256 = Convert.ToHexString(x.Checksum).ToLowerInvariant() }),
            actions, history = history.Select(x => new { x.Revision, x.Action, x.At,
                snapshot = JsonSerializer.Deserialize<JsonElement>(x.Snapshot, Json) }) });
    }

    private static async Task<IResult> InspectionAssets(ServiceDb db, string slug, Guid id, string? q, Guid? cursor, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (actor.Membership?.Role != "admin") return ApiProblem.Denied();
        if (await FindRequest(db, tenant, id, ct) is not { } request) return ApiProblem.NotFound();
        var policy = await ElectricalFeatures.LoadPolicy(db, tenant, ct);
        if (!policy.AvailableFor(actor, ElectricalFeatures.Inspections, false) ||
            !policy.AvailableFor(actor, ElectricalFeatures.Register, false)) return ApiProblem.NotFound();
        if (q?.Length > 120) return ApiProblem.Error(422, "invalid_search", "Der Suchbegriff ist zu lang.");
        var rows = db.Set<RegisterEntry>().AsNoTracking().Where(x => x.TenantId == tenant.Id && x.Kind == "asset");
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            rows = rows.Where(x => x.Label.ToLower().Contains(term) || x.Reference.ToLower().Contains(term));
        }
        if (cursor is Guid after) rows = rows.Where(x => x.Id.CompareTo(after) > 0);
        var items = await rows.OrderBy(x => x.Id).Take(51).Select(x => new { x.Id, x.Label, x.Reference }).ToListAsync(ct);
        return Results.Ok(new { items = items.Take(50), next = items.Count > 50 ? items[49].Id : (Guid?)null });
    }

    private static async Task<IResult> ChangeInspection(ServiceDb db, string slug, Guid id, InspectionCommand body, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended('electrical:policy',0))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({"platform:" + slug},0))", ct);
        await Lock(db, $"{tenant.Id}:request:{id}", ct);
        if (await FindTenant(db, slug, ct) is not { } current) return ApiProblem.NotFound();
        var actor = await Actor.Read(db, current, http, ct);
        if (await FindRequest(db, current, id, ct) is not { } request || !InspectionStaff(actor, request))
            return ApiProblem.NotFound();
        var policy = await ElectricalFeatures.LoadPolicy(db, current, ct);
        if (!policy.AvailableFor(actor, ElectricalFeatures.Inspections, false)) return ApiProblem.NotFound();
        var tag = http.Request.Headers.IfMatch.ToString();
        if (tag.Length == 0) return ApiProblem.Error(428, "precondition_required", "Bitte laden Sie den aktuellen Stand.");
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out _)) return ApiProblem.Error(400, "invalid_idempotency_key", "Ein gültiger Idempotenzschlüssel ist erforderlich.");
        var operation = $"inspection:{id}";
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { body, tag }, Json));
        if (await db.Commands.FindAsync([tenant.Id, actor.Key, operation, key], ct) is { } previous) return Replay(http, previous, hash);
        var row = await db.Set<Inspection>().FindAsync([tenant.Id, id], ct);
        if (tag != Tag(row?.Revision ?? 0)) return ApiProblem.Error(412, "stale_revision", "Der Eintrag wurde inzwischen geändert.");
        if (!(await InspectionActions(db, current, actor, request, row, policy, ct)).Contains(body.Action))
            return ApiProblem.Error(409, "inspection_transition", "Diese Änderung ist im aktuellen Zustand nicht möglich.");
        var member = actor.Membership!.Id;
        var now = DateTimeOffset.UtcNow;
        var created = row is null;
        QualificationVersion? qualificationEvidence = null;
        if (body.Action is "submit" or "approve" or "review_correction")
        {
            await Lock(db, $"{tenant.Id}:qualifications", ct);
            qualificationEvidence = await LatestQualifications(db, tenant.Id).SingleOrDefaultAsync(x => x.MemberId == member, ct);
            var review = body.Action != "submit";
            if (!Covers(qualificationEvidence, row!.Template, review, InspectionToday()) ||
                (!review && body.RegisteredInstrument is { } measured && !Covers(qualificationEvidence, row.Template, false, measured.MeasuredOn)))
                return ApiProblem.Error(403, "qualification_required", "Eine gültige dokumentierte Qualifikation für diesen Prüfbereich ist erforderlich.");
        }
        if (body.Action is "approve" or "review_correction" && body.Attested != true)
            return ApiProblem.Error(422, "inspection_attestation_required", "Bitte bestätigen Sie die Freigabe ausdrücklich.");
        ProtocolAttestation? attestation = qualificationEvidence is null ? null : new(
            actor.Membership!.Name, now, body.Reason ?? "", qualificationEvidence.Title, qualificationEvidence.EvidenceReference,
            qualificationEvidence.Revision, qualificationEvidence.ValidFrom, qualificationEvidence.ValidUntil);
        if (body.Action == "create")
        {
            if (body.AssetId is not Guid asset || body.Template is not ("initial" or "periodic" or "repair" or "other") ||
                !await db.Set<RegisterEntry>().AnyAsync(x => x.TenantId == tenant.Id && x.Id == asset && x.Kind == "asset", ct))
                return ApiProblem.Error(422, "invalid_inspection_asset", "Bitte wählen Sie eine Anlage und eine Prüfart.");
            row = new(tenant.Id, id, asset, body.Template, member,
                JsonSerializer.Serialize(new InspectionEvidence("", "", "", "", null, [], ""), Json), now);
            db.Add(row);
        }
        else
        {
            if (body.Action is "save" or "submit")
            {
                if (!ValidInspectionEvidence(body.Evidence, body.Action == "submit"))
                    return ApiProblem.Error(422, "invalid_inspection_evidence", "Bitte prüfen Sie Messwerte, Prüfmittel und fachliche Beurteilung.");
                var evidence = body.Evidence!;
                InstrumentSnapshot? snapshotInstrument = null;
                if (body.RegisteredInstrument is { } link)
                {
                    await Lock(db, $"{tenant.Id}:instruments", ct);
                    var tool = await LatestInstruments(db, tenant.Id).SingleOrDefaultAsync(x => x.Id == link.Id, ct);
                    if (tool is null || tool.Revision != link.Revision)
                        return ApiProblem.Error(409, "instrument_changed", "Das Messgerät wurde inzwischen geändert. Bitte wählen Sie es erneut.");
                    if (!tool.Active || link.MeasuredOn > InspectionToday() || link.MeasuredOn < tool.CalibratedOn || link.MeasuredOn > tool.ValidUntil)
                        return ApiProblem.Error(422, "instrument_calibration", "Das Messgerät ist für das angegebene Messdatum nicht freigegeben.");
                    snapshotInstrument = new(tool.Id, tool.Revision, tool.Name, tool.Serial, tool.CertificateReference,
                        tool.CalibratedOn, tool.ValidUntil, link.MeasuredOn);
                    evidence = evidence with { Instrument = tool.Name, InstrumentId = tool.Serial };
                }
                row!.InstrumentSnapshot = snapshotInstrument is null ? null : JsonSerializer.Serialize(snapshotInstrument, Json);
                row.Evidence = JsonSerializer.Serialize(evidence, Json);
                row.AuthorId = member;
                row.Status = body.Action == "submit" ? "submitted" : "draft";
            }
            else if (body.Action == "record_correction")
            {
                if (!ValidMultilineText(body.Correction, 3000))
                    return ApiProblem.Error(422, "invalid_correction", "Bitte dokumentieren Sie die Maßnahmen zur Mängelbeseitigung.");
                row!.FollowUp = JsonSerializer.Serialize(new InspectionFollowUp("recorded", body.Correction!, member, now, null, null, null), Json);
            }
            else if (body.Action is "review_correction" or "return_correction")
            {
                if (!ValidMultilineText(body.Reason, 1000))
                    return ApiProblem.Error(422, "invalid_inspection_reason", "Bitte dokumentieren Sie die fachliche Prüfentscheidung.");
                var follow = ReadFollowUp(row!)!;
                row!.FollowUp = JsonSerializer.Serialize(follow with { Status = body.Action == "review_correction" ? "reviewed" : "returned", ReviewNote = body.Reason, ReviewerId = member, ReviewedAt = now }, Json);
            }
            else
            {
                if (!ValidMultilineText(body.Reason, 1000))
                    return ApiProblem.Error(422, "invalid_inspection_reason", "Bitte dokumentieren Sie die fachliche Prüfentscheidung.");
                row!.Status = body.Action == "approve" ? "approved" : "returned";
            }
            row!.Revision++;
            row.UpdatedAt = now;
        }
        var snapshot = JsonSerializer.Serialize(new { row!.AssetId, row.Template, row.Status, row.AuthorId,
            Evidence = JsonSerializer.Deserialize<InspectionEvidence>(row.Evidence, Json), FollowUp = ReadFollowUp(row), Instrument = row.InstrumentSnapshot is { } savedInstrument ? JsonSerializer.Deserialize<InstrumentSnapshot>(savedInstrument, Json) : null, Qualification = qualificationEvidence is null ? null : QualificationView(qualificationEvidence), Attestation = attestation, body.Reason }, Json);
        db.Add(new InspectionHistory(tenant.Id, id, row.Revision, member, body.Action, snapshot, now));
        if (body.Action is "approve" or "review_correction")
        {
            var submitted = await db.Set<InspectionHistory>().AsNoTracking()
                .Where(x => x.TenantId == tenant.Id && x.RequestId == id && x.Action == "submit")
                .OrderByDescending(x => x.Revision).FirstAsync(ct);
            var author = InspectionProtocolPdf.ReadAttestation(submitted);
            var approval = body.Action == "approve" ? attestation! : InspectionProtocolPdf.ReadAttestation(
                await db.Set<InspectionHistory>().AsNoTracking().SingleAsync(x => x.TenantId == tenant.Id && x.RequestId == id && x.Action == "approve", ct));
            var asset = await db.Set<RegisterEntry>().AsNoTracking().SingleAsync(x => x.TenantId == tenant.Id && x.Id == row.AssetId, ct);
            var follow = ReadFollowUp(row);
            var correctionAuthor = follow is null ? null : await db.Members.AsNoTracking()
                .Where(x => x.TenantId == tenant.Id && x.Id == follow.AuthorId).Select(x => x.Name).SingleAsync(ct);
            var pdf = InspectionProtocolPdf.Render(id, row.Revision, current.Name, asset.Label, asset.Reference,
                row.Template, JsonSerializer.Deserialize<InspectionEvidence>(row.Evidence, Json)!,
                row.InstrumentSnapshot is { } instrumentJson ? JsonSerializer.Deserialize<InstrumentSnapshot>(instrumentJson, Json) : null,
                follow, author, approval, body.Action == "review_correction" ? attestation : null, correctionAuthor);
            if (pdf.Length is < 1 or > 1048576)
                return ApiProblem.Error(503, "document_unavailable", "Der Beleg ist vorübergehend nicht verfügbar.");
            var customerPdf = InspectionProtocolPdf.Render(id, row.Revision, current.Name, asset.Label, asset.Reference,
                row.Template, JsonSerializer.Deserialize<InspectionEvidence>(row.Evidence, Json)!,
                row.InstrumentSnapshot is { } customerInstrument ? JsonSerializer.Deserialize<InstrumentSnapshot>(customerInstrument, Json) : null,
                follow, author, approval, body.Action == "review_correction" ? attestation : null, correctionAuthor, customerCopy: true);
            if (customerPdf.Length is < 1 or > 1048576)
                return ApiProblem.Error(503, "document_unavailable", "Der Beleg ist vorübergehend nicht verfügbar.");
            db.Add(new InspectionProtocolFile(tenant.Id, id, row.Revision, SHA256.HashData(pdf), pdf, now));
            db.Add(new InspectionCustomerFile(tenant.Id, id, row.Revision, SHA256.HashData(customerPdf), customerPdf, now));
        }
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, "inspection." + body.Action, id, now));
        var command = new Command(tenant.Id, actor.Key, operation, key, hash, id,
            JsonSerializer.Serialize(new { row.Revision, row.Status }, Json), null, row.Revision, created ? 201 : 200);
        db.Commands.Add(command);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Replay(http, command, hash);
    }

    private static async Task<IResult> DownloadInspectionProtocol(ServiceDb db, string slug, Guid id, int revision, HttpContext http, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant) return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var actor = await Actor.Read(db, tenant, http, ct);
        if (await FindRequest(db, tenant, id, ct) is not { } request || !InspectionStaff(actor, request) ||
            !(await ElectricalFeatures.LoadPolicy(db, tenant, ct)).AvailableFor(actor, ElectricalFeatures.Inspections, false))
            return ApiProblem.NotFound();
        var file = await db.Set<InspectionProtocolFile>().AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == tenant.Id && x.RequestId == id && x.Revision == revision, ct);
        if (file is null) return ApiProblem.NotFound();
        if (!CryptographicOperations.FixedTimeEquals(file.Checksum, SHA256.HashData(file.Content)))
            return ApiProblem.Error(503, "document_unavailable", "Der Beleg ist vorübergehend nicht verfügbar.");
        http.Response.Headers.CacheControl = "private, no-store";
        db.Audit.Add(new(tenant.Id, Guid.NewGuid(), actor.Key, $"inspection.protocol.download.v{revision}", id, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Results.File(file.Content, "application/pdf", $"Elektropruefprotokoll-{id:N}-V{revision}.pdf");
    }

    private static InspectionFollowUp? ReadFollowUp(Inspection row) => row.FollowUp is null ? null : JsonSerializer.Deserialize<InspectionFollowUp>(row.FollowUp, Json);

    internal static bool ValidInspectionEvidence(InspectionEvidence? value, bool submit)
    {
        if (value is null || !OptionalInspectionText(value.Basis, 300) || !OptionalInspectionText(value.Instrument, 160) ||
            !OptionalInspectionText(value.InstrumentId, 120) || !OptionalInspectionText(value.Notes, 3000) ||
            !OptionalInspectionText(value.Defects, 3000) ||
            value.Assessment is not (null or "pass" or "fail" or "inconclusive") ||
            value.Measurements is not { Length: <= 40 } ||
            value.Measurements.Any(m => m is null || !Valid(m.Label, 160) || !Valid(m.Unit, 24) ||
                m.Value is < -1000000000000m or > 1000000000000m || !OptionalInspectionText(m.Note, 300)))
            return false;
        return !submit || Valid(value.Basis, 300) && Valid(value.Instrument, 160) && Valid(value.InstrumentId, 120) &&
            value.Assessment is not null && value.Measurements.Length > 0 && ValidMultilineText(value.Notes, 3000) &&
            (value.Assessment != "fail" || ValidMultilineText(value.Defects, 3000));
    }

    private static bool OptionalInspectionText(string? value, int max) => value is not null &&
        value.Length <= max && !value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));
}

public sealed record InspectionMeasurement(string Label, decimal Value, string Unit, string Note);
public sealed record InspectionEvidence(string Basis, string Instrument, string InstrumentId, string Notes,
    string? Assessment, InspectionMeasurement?[] Measurements, string Defects);
public sealed record InspectionCommand(string Action, Guid? AssetId = null, string? Template = null,
    InspectionEvidence? Evidence = null, string? Reason = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Correction = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] InstrumentLink? RegisteredInstrument = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? Attested = null);
public sealed record InstrumentLink(Guid Id, int Revision, DateOnly MeasuredOn);
public sealed record InspectionFollowUp(string Status, string Correction, Guid AuthorId, DateTimeOffset RecordedAt,
    string? ReviewNote, Guid? ReviewerId, DateTimeOffset? ReviewedAt);
