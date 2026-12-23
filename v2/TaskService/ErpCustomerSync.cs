using System.Net.Mail;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static Task<IResult> SyncErpCustomers(ServiceDb db, Guid tenantId, ErpCustomerBatch body, HttpContext http,
        CancellationToken ct) => UseErpExchange(db, tenantId, null, http, ct, async _ =>
    {
        if (body.Customers is not { Length: > 0 and <= 50 } input || input.Any(x => !ValidErpCustomer(x)) ||
            input.Sum(x => x!.Contacts?.Length ?? 0) > 200 ||
            input.Select(x => x!.CustomerNumber).Distinct(StringComparer.Ordinal).Count() != input.Length)
            return InvalidErpInput("Supply up to 50 distinct customers and 200 contacts with valid references and revisions.");
        var entries = input.Select(x => x!).ToArray();
        var numbers = entries.Select(x => x.CustomerNumber!).ToArray();
        var customers = db.Set<ErpCustomer>();
        var existing = await customers.Where(x => x.TenantId == tenantId && numbers.Contains(x.ExternalNumber))
            .ToDictionaryAsync(x => x.ExternalNumber, ct);
        var selectedIds = existing.Values.Select(x => x.Id).ToArray();
        var contactReferences = entries.SelectMany(x => x.Contacts ?? []).Select(x => x!.ContactReference!).Distinct().ToArray();
        var contacts = db.Set<ErpContact>();
        var existingContacts = await contacts.Where(x => x.TenantId == tenantId && selectedIds.Contains(x.CustomerId) &&
            contactReferences.Contains(x.ExternalId)).ToDictionaryAsync(x => (x.CustomerId, x.ExternalId), ct);
        var customersApplied = 0;
        var contactsApplied = 0;
        foreach (var item in entries)
        {
            var name = item.Name!.Trim();
            var active = item.Active!.Value;
            if (!existing.TryGetValue(item.CustomerNumber!, out var customer))
            {
                customer = new(tenantId, Guid.NewGuid(), item.CustomerNumber!, name, active);
                customers.Add(customer);
            }
            if (item.Revision < customer.SourceRevision) return StaleErpCustomer();
            if (item.Revision == customer.SourceRevision && (name != customer.Name || active != customer.Active))
                return ConflictingErpCustomer();
            if (item.Revision > customer.SourceRevision)
            {
                customer.Name = name;
                customer.Active = active;
                customer.SourceRevision = item.Revision;
                customersApplied++;
            }
            foreach (var value in item.Contacts ?? [])
            {
                var entry = value!;
                var contactName = entry.Name!.Trim();
                var contactActive = entry.Active!.Value;
                if (!existingContacts.TryGetValue((customer.Id, entry.ContactReference!), out var contact))
                {
                    contact = new(tenantId, customer.Id, Guid.NewGuid(), entry.ContactReference!, contactName, entry.Email, contactActive);
                    contacts.Add(contact);
                }
                if (entry.Revision < contact.SourceRevision) return StaleErpCustomer();
                if (entry.Revision == contact.SourceRevision &&
                    (contactName != contact.Name || entry.Email != contact.Email || contactActive != contact.Active))
                    return ConflictingErpCustomer();
                if (entry.Revision == contact.SourceRevision) continue;
                contact.Name = contactName;
                contact.Email = entry.Email;
                contact.Active = contactActive;
                contact.SourceRevision = entry.Revision;
                contactsApplied++;
            }
        }
        return Results.Ok(new { customersApplied, contactsApplied });
    });

    private static bool ValidErpCustomer(ErpCustomerInput? customer) =>
        customer is { CustomerNumber: { } number, Revision: > 0, Active: not null } && ValidExternalId(number) &&
        ValidErpName(customer.Name) && (customer.Contacts is null || customer.Contacts.Length <= 200 &&
            customer.Contacts.All(contact => contact is { ContactReference: { } reference, Revision: > 0, Active: not null } &&
                ValidExternalId(reference) && ValidErpName(contact.Name) &&
                (contact.Email is null || contact.Email.Length <= 254 && MailAddress.TryCreate(contact.Email, out var address) && address.Address == contact.Email)) &&
            customer.Contacts.Select(contact => contact!.ContactReference).Distinct(StringComparer.Ordinal).Count() == customer.Contacts.Length);

    private static bool ValidErpName(string? name) => Valid(name, 160) && !name!.Any(char.IsControl);

    private static IResult StaleErpCustomer() => ErpExchangeConflict("erp_stale_customer", "The batch contains an older customer or contact revision.");
    private static IResult ConflictingErpCustomer() => ErpExchangeConflict("erp_customer_conflict", "A customer or contact revision already has different data.");

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ErpCustomerBatch(ErpCustomerInput?[]? Customers);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ErpCustomerInput(string? CustomerNumber, int Revision, string? Name, bool? Active, ErpContactInput?[]? Contacts);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ErpContactInput(string? ContactReference, int Revision, string? Name, string? Email, bool? Active);
}
