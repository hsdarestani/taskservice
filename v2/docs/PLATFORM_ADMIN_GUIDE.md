# TaskService platform administrator guide

Use the Platform Admin workspace at `/plattform` with an authorized platform account and the required MFA. Company staff and technicians use their own workspaces. Company records are handled through the company’s permitted staff roles.

## Provision a company

1. In **Companies** (*Unternehmen*), enter the portal slug, display name and brand color. Check the customer portal preview before creating the company.
2. The new company opens with initial setup expanded. Create the first administrator invitation for the intended verified address. If an open invitation needs replacement, revoke it and issue a new invitation. Use the environment’s authorized invitation channel.
3. Set the plan and the required company features. Review the effective states in the company card after saving.
4. Configure the required locations, assign staff to the appropriate location and check effective feature restrictions before handing the company over.
5. Publish the approved company logo and adjust the accent as needed. Open the customer portal and verify the brand, catalog and forms, including the language, required fields and public services.

In native identity mode, a recipient with a new address can open the private
invitation link, select **Set up workforce account**, choose a password and
confirm their authenticator. The invitation is consumed when the account and
tenant membership are created. A recipient who already has a workforce account
signs in and accepts the invitation with that account. The hosted synthetic
demo holds outgoing mail. Verify delivery through the approved channel before
relying on a real invitation.

## Manage features and access

Use **Feature management** (*Funktionsverwaltung*) for global and plan policy. Use the company’s configuration for its feature values and scope restrictions. Search for a feature by its visible title or registered key. Review the target scope before a bulk change. Parent restrictions and global or plan exclusions apply to dependent features. A feature setting cannot grant permission to an individual record.

Use **Company chat** (*Unternehmenschat*) to control the shared workforce room. Apply a company, location, role or individual restriction as needed. When access is restored, eligible staff can read the preserved room history. Customer conversations and internal notes keep their request-level access controls.

Use the company’s workforce administration to review memberships and role-specific report and invoice rights. Independent review and publication require the applicable company permissions. Use the platform audit to verify changes to onboarding, lifecycle, plans and company controls.

## Set up operational working availability

In **Dispatch** (*Disposition*), company administrators and dispatchers can open **Working hours and absences** (*Arbeitszeiten und Abwesenheiten*) and choose an active technician. Define repeating daily windows in Berlin time, enable the option to apply those hours to appointments, and add dated absences. A technician can view their own schedule in **Daily schedule** (*Tagesplan*).

When assigning a technician, you can book an appointment in the same step. The slot check shows bookings, absences and times outside configured hours. Reschedule existing appointments before saving a working-hours edit that would make them unavailable. For dates when Berlin clocks repeat an hour, select the intended occurrence before saving an ambiguous local time.

## Readiness and escalation

Use the Super Admin system status panel to confirm readiness and check the demo delivery holds. Review the company lifecycle and its audit history before suspension, reactivation or deactivation. Follow agreed retention, recovery and customer notification procedures before changing access. Domain, offboarding and off-host recovery scope is recorded in the [release acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md).

For a release, verify exact API and worker revisions, authenticated access, operational readiness and the backup/restore result in [Publisher](https://github.com/hsdarestani/publisher). The [operations guide](../ops/README.md) describes the application-level commands. The [Publisher recovery guide](https://github.com/hsdarestani/publisher/blob/main/ops/taskservice/README.md) covers the encrypted checkpoint, isolated restore and application rollback.
