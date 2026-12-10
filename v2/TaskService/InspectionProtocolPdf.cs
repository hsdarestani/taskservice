using System.Globalization;
using System.Text.Json;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using TaskService.Database;

namespace TaskService;

internal sealed record ProtocolAttestation(string Name, DateTimeOffset At, string Reason, string QualificationTitle,
    string EvidenceReference, int QualificationRevision, DateOnly ValidFrom, DateOnly ValidUntil);

internal static class InspectionProtocolPdf
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    private static string Day(DateOnly value) => value.ToString("dd.MM.yyyy", German);
    private static string Time(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value,
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")).ToString("dd.MM.yyyy HH:mm zzz", German);

    internal static byte[] Render(Guid request, int revision, string company, string asset, string reference,
        string template, InspectionEvidence evidence, InstrumentSnapshot? instrument, InspectionFollowUp? follow,
        ProtocolAttestation author, ProtocolAttestation approval, ProtocolAttestation? correctionApproval, string? correctionAuthor, bool customerCopy = false)
    {
        ReportPdf.EnsureFonts();
        var doc = new Document();
        doc.Info.Title = "Elektroprüfprotokoll";
        var style = doc.Styles["Normal"]!;
        style.Font.Name = "DejaVu Sans";
        style.Font.Size = 10;
        style.Font.Color = Color.FromRgb(30, 43, 61);
        style.ParagraphFormat.SpaceAfter = Unit.FromPoint(5);
        var section = doc.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.LeftMargin = Unit.FromCentimeter(2);
        section.PageSetup.RightMargin = Unit.FromCentimeter(2);
        section.PageSetup.TopMargin = Unit.FromCentimeter(2);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(2);
        void Lines(string value)
        {
            foreach (var line in value.ReplaceLineEndings("\n").Split('\n'))
                section.AddParagraph(line.Length == 0 ? " " : line);
        }
        void Heading(string value)
        {
            var p = section.AddParagraph(value);
            p.Format.Font.Bold = true;
            p.Format.Font.Size = 12;
            p.Format.Font.Color = Color.FromRgb(24, 75, 137);
            p.Format.SpaceBefore = Unit.FromPoint(12);
            p.Format.KeepWithNext = true;
        }
        void Field(string label, string value)
        {
            var p = section.AddParagraph();
            p.AddFormattedText(label + ": ", TextFormat.Bold);
            p.AddText(value);
        }
        void Proof(string label, ProtocolAttestation proof)
        {
            Heading(label);
            if (!customerCopy) Field("Person", proof.Name);
            Field("Erfasst am", Time(proof.At));
            if (customerCopy) return;
            Field("Qualifikation", proof.QualificationTitle);
            Field("Nachweis", proof.EvidenceReference + " · Version " + proof.QualificationRevision);
            Field("Dokumentierte Gültigkeit", Day(proof.ValidFrom) + " – " + Day(proof.ValidUntil));
            if (!string.IsNullOrWhiteSpace(proof.Reason)) Lines(proof.Reason);
        }
        var brand = section.AddParagraph(company);
        brand.Format.Font.Bold = true;
        var title = section.AddParagraph("Elektroprüfprotokoll");
        title.Format.Font.Size = 23;
        title.Format.Font.Bold = true;
        Field("Vorgang", request.ToString("D"));
        Field("Dokumentversion", revision.ToString(German));
        if (customerCopy) section.AddParagraph("Kundenfassung · ohne interne Qualifikations- und Freigabenachweise");
        Field("Anlage", asset);
        Field("Anlagenreferenz", reference);
        Field("Prüfart", template switch { "initial" => "Erstprüfung", "periodic" => "Wiederholungsprüfung",
            "repair" => "Prüfung nach Instandsetzung", _ => "Sonstige Prüfung" });
        var result = section.AddParagraph("Fachliche Beurteilung: " + (evidence.Assessment switch {
            "pass" => "Bestanden", "fail" => "NICHT BESTANDEN", _ => "Nicht abschließend beurteilbar" }));
        result.Format.Font.Bold = true;
        result.Format.Font.Color = evidence.Assessment == "pass" ? Color.FromRgb(20, 96, 68) : Color.FromRgb(148, 42, 50);
        section.AddParagraph("Dokumentation geprüft. Keine automatische Normkonformität oder Sicherheitsfreigabe.");
        Heading("Prüfgrundlage und Prüfmittel");
        Lines(evidence.Basis);
        Field("Messgerät", evidence.Instrument);
        Field("Gerätekennung", evidence.InstrumentId);
        if (instrument is not null)
        {
            if (!customerCopy) Field("Kalibriernachweis", instrument.CertificateReference);
            Field("Kalibrierdaten", Day(instrument.CalibratedOn) + " – " + Day(instrument.ValidUntil));
            Field("Messdatum", Day(instrument.MeasuredOn));
            Field("Registerversion", instrument.Revision.ToString(German));
        }
        else section.AddParagraph("Manuelle Geräteangabe; nicht mit dem Kalibrierregister abgeglichen.");
        Heading("Messwerte");
        int number = 0;
        foreach (var value in evidence.Measurements)
        {
            if (value is null) continue;
            Field((++number).ToString(German) + ". " + value.Label, value.Value.ToString(German) + " " + value.Unit);
            if (!customerCopy && !string.IsNullOrWhiteSpace(value.Note)) Lines(value.Note);
        }
        Heading("Prüfbedingungen und fachliche Feststellungen");
        Lines(evidence.Notes);
        Heading("Mängel");
        Lines(string.IsNullOrWhiteSpace(evidence.Defects) ? "Keine Mängel dokumentiert." : evidence.Defects);
        Proof("Prüfende Person · Einreichung", author);
        Proof("Unabhängige Prüfung der Dokumentation", approval);
        if (follow is { Status: "reviewed" } && correctionApproval is not null)
        {
            Heading("Dokumentierte Mängelbeseitigung");
            if (!customerCopy) Field("Dokumentiert durch", correctionAuthor ?? "");
            Field("Erfasst am", Time(follow.RecordedAt));
            Lines(follow.Correction);
            Proof("Unabhängige Prüfung der Maßnahmen", correctionApproval);
            section.AddParagraph("Die ursprüngliche Beurteilung bleibt unverändert. Keine erneute Prüfung oder Sicherheitsfreigabe.");
        }
        Heading("Bestätigung und Integrität");
        Lines(customerCopy ? "Diese Kundenfassung enthält die geprüfte fachliche Dokumentation. Die Freigabe ist keine qualifizierte elektronische Signatur. Die Datei wird serverseitig durch einen SHA-256-Prüfwert auf Integrität kontrolliert." : "Die Freigabe wurde im angemeldeten Arbeitskonto ausdrücklich bestätigt und im Änderungsverlauf dokumentiert. Die personenbezogene Bestätigung ist keine qualifizierte elektronische Signatur. Die archivierte PDF-Datei wird serverseitig durch einen SHA-256-Prüfwert auf Integrität kontrolliert.");
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 8;
        footer.AddText("TaskService · Prüfprotokoll · Revision " + revision + " · Seite ");
        footer.AddPageField();
        footer.AddText(" von ");
        footer.AddNumPagesField();
        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        using var output = new MemoryStream();
        renderer.PdfDocument.Save(output, false);
        return output.ToArray();
    }

    internal static ProtocolAttestation ReadAttestation(InspectionHistory history)
    {
        using var snapshot = JsonDocument.Parse(history.Snapshot);
        return snapshot.RootElement.GetProperty("attestation").Deserialize<ProtocolAttestation>(ReportPdf.Json)
            ?? throw new InvalidOperationException("Missing inspection attestation.");
    }
}
