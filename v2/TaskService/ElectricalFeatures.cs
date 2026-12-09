using TaskService.Database;
using Microsoft.EntityFrameworkCore;

namespace TaskService;

// Keys are stable stored identifiers. Legacy category identifiers retain their original meaning.
public sealed record ElectricalService(string Id, string Label, string English, string SearchTerms, bool DefaultEnabled)
{
    public string Key => "service." + Id;
}

public static class ElectricalFeatures
{
    public const string Dispatch = "dispatch.calendar";
    public const string IntegrationInbox = "integrations.inbox";
    public const string IntegrationOutbound = "integrations.outbound";
    public const string Register = "assets.register";
    public const string Search = "workspace.search";
    public const string Intake = "requests.intake";
    public const string Inspections = "electrical.inspections";
    public const string ReportProcessing = "reports.processing";
    public const string InvoiceProcessing = "invoices.processing";
    public const string CompanyRoom = "conversations.company";
    public const string CompanyHandover = "company.handover";
    public static IReadOnlyList<ElectricalService> Services { get; } = [
        new("installation", "Elektroinstallation", "Electrical installation", "Steckdose Leitung Neubau", true),
        new("fault", "Störungsbehebung", "Fault diagnosis", "Fehlersuche Stromausfall Sicherung", true),
        new("inspection", "Elektroprüfung", "Electrical inspection", "Anlagenprüfung Messung Prüfprotokoll", true),
        new("lighting", "Beleuchtungstechnik", "Lighting", "Leuchten Licht LED", true),
        new("e-check", "E-CHECK", "E-CHECK", "Elektroprüfung", false),
        new("dguv", "DGUV-Prüfung", "DGUV inspection", "Betriebsmittel Wiederholungsprüfung", false),
        new("building", "Gebäudetechnik", "Building systems", "Gebäudeautomation Steuerung", false),
        new("network", "Netzwerktechnik", "Network cabling", "LAN Datenverkabelung", false),
        new("smart-home", "Smart Home", "Smart home", "KNX Hausautomation", false),
        new("solar", "Photovoltaik", "Solar photovoltaics", "PV Solaranlage Wechselrichter", false),
        new("wallbox", "Wallbox-Installation", "EV charger installation", "Ladestation Elektromobilität", false),
        new("distribution", "Stromverteilung", "Power distribution", "Verteiler Unterverteilung", false),
        new("switchgear", "Schaltschrankbau", "Control panel construction", "Steuerung Schaltanlage", false),
        new("maintenance", "Elektrowartung", "Electrical maintenance", "Instandhaltung Wartung", false),
        new("emergency", "Elektro-Notdienst", "Emergency electrical service", "Notfall Bereitschaft", false),
        new("industrial", "Industrieelektrik", "Industrial electrical services", "Produktion Maschinen", false),
        new("commercial", "Gewerbeelektrik", "Commercial electrical services", "Büro Gewerbe Geschäft", false),
        new("residential", "Wohngebäudeinstallation", "Residential electrical services", "Wohnung Wohnhaus", false)
    ];

    public static IReadOnlyList<FeatureDefinition> Registry { get; } = [
        new(Inspections, "Elektroprüfungen dokumentieren", "Document electrical inspections", false),
        new(ReportProcessing, "Arbeitsberichte bearbeiten", "Process work reports", true),
        new(InvoiceProcessing, "Rechnungen bearbeiten", "Process invoices", true),
        new(IntegrationInbox, "Integrationseingang", "Integration inbox", true),
        new(IntegrationOutbound, "Ausgehende Serviceereignisse", "Outbound service events", false),
        new(Register, "Kunden- und Anlagenregister", "Customer and asset register", false),
        new(Search, "Arbeitsbereich durchsuchen", "Workspace search", true),
        new(Intake, "Kundenanfragen", "Customer intake", true),
        new(Dispatch, "Einsatzkalender", "Dispatch calendar", true),
        new(CompanyRoom, "Unternehmenschat", "Company chat", true),
        new(CompanyHandover, "Übergabeverzeichnis", "Handover inventory", false),
        .. Services.Select(s => new FeatureDefinition(s.Key, s.Label, s.English, s.DefaultEnabled, Intake))
    ];

    public static bool SupportsEdition(Tenant tenant, string feature) => SupportsEdition(tenant.Company.Edition, feature);

    internal static bool SupportsEdition(string edition, string feature) =>
        edition != Editions.Erp || feature is not (Dispatch or Inspections or ReportProcessing or InvoiceProcessing or Register);

    public static bool IsWorkforceScoped(string key) => key is Inspections or Dispatch or Register or Search or
        IntegrationInbox or IntegrationOutbound or ReportProcessing or InvoiceProcessing or CompanyRoom or CompanyHandover;
    public static bool IsWorkforceRole(string role) => role is "admin" or "dispatcher" or "technician";
    public static string RoleDenial(string role, string key) => $"role:{role}:{key}";
    public static string MemberDenial(Guid member, string key) => $"member:{member:D}:{key}";
    public static string BranchDenial(Guid branch, string key) => $"branch:{branch:D}:{key}";

    public static bool IsKnown(string key) => Registry.Any(x => x.Key == key);

    public static bool Configured(Tenant tenant, string key, bool fallback) =>
        tenant.FeatureOverrides.Contains("+" + key) || (!tenant.FeatureOverrides.Contains("-" + key) && fallback);

    public static async Task<FeaturePolicy> LoadPolicy(ServiceDb db, Tenant tenant, CancellationToken ct)
    {
        var rows = await db.Set<FeaturePlan>().AsNoTracking()
            .Where(p => p.Code == "global" || p.Code == tenant.PlanCode).ToDictionaryAsync(p => p.Code, ct);
        return new(tenant, rows["global"].Withheld, rows[tenant.PlanCode].Withheld);
    }

    public static string? CategoryLabel(string? id) => Services.FirstOrDefault(s => s.Id == id)?.Label ?? id switch
    {
        "repair" => "Reparaturen", "cleaning" => "Reinigung", "electric" => "Elektro & Sanitär",
        "garden" => "Haus & Garten", "furniture" => "Möbelmontage", "other" => "Weitere Services", _ => id
    };
}

public sealed record FeatureDefinition(string Key, string Label, string English, bool DefaultEnabled, string? Parent = null);

public sealed record FeaturePolicy(Tenant Tenant, string[] GloballyDisabled, string[] Unlicensed)
{
    public bool Available(string key, bool fallback) => ElectricalFeatures.SupportsEdition(Tenant, key) &&
        !GloballyDisabled.Contains(key) && !Unlicensed.Contains(key) &&
        ElectricalFeatures.Configured(Tenant, key, fallback);
    public bool AvailableFor(Actor actor, string key, bool fallback) => Available(key, fallback) &&
        (actor.Membership is not { } member || !ElectricalFeatures.IsWorkforceScoped(key) ||
         (!Tenant.ScopedFeatureDenials.Contains(ElectricalFeatures.RoleDenial(member.Role, key)) &&
          !Tenant.ScopedFeatureDenials.Contains(ElectricalFeatures.MemberDenial(member.Id, key)) &&
          (actor.BranchId is not Guid branch || !Tenant.ScopedFeatureDenials.Contains(ElectricalFeatures.BranchDenial(branch, key)))));
    public bool IntakeEnabled => Available(ElectricalFeatures.Intake, true);
    public bool Offered(ElectricalService service) => IntakeEnabled && Available(service.Key, service.DefaultEnabled);
    public bool CanSubmit(string? category) => ElectricalFeatures.Services.Any(
        service => (category is null || service.Id == category) && Offered(service));
}
