# TaskService platform administrator guide

Use the Platform Admin workspace at `/plattform` with an authorized platform account and the required MFA. Company staff and technicians use their own workspaces. Company records are handled through the company’s permitted staff roles.

## Provision a company

1. In **Companies** (*Unternehmen*), create the company with its portal slug and display name. Check the portal address before sharing it.
2. In initial setup, create the first administrator invitation for the intended verified address. Check the invitation and company lifecycle state. Use the environment’s authorized invitation channel.
3. Set the plan and the required company features. Review the effective states in the company card after saving.
4. Configure the required locations, assign staff to the appropriate location and check effective feature restrictions before handing the company over.
5. Verify the customer catalog and forms, including the language, required fields and public services.

## Manage features and access

Use **Feature management** (*Funktionsverwaltung*) for global and plan policy. Use the company’s configuration for its feature values and scope restrictions. Search for a feature by its visible title or registered key. Review the target scope before a bulk change. Parent restrictions and global or plan exclusions apply to dependent features. A feature setting cannot grant permission to an individual record.

Use the company’s workforce administration to review memberships and role-specific report and invoice rights. Independent review and publication require the applicable company permissions. Use the platform audit to verify changes to onboarding, lifecycle, plans and company controls.

## Readiness and escalation

Review the company lifecycle before suspension, reactivation or deactivation. Follow agreed retention, recovery and customer notification procedures before an operation that affects access or data. Domain, offboarding and off-host recovery scope is recorded in the [release acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md).

For a release, verify exact API and worker revisions, authenticated access, operational readiness and the backup/restore result in [Publisher](https://github.com/hsdarestani/publisher). The [operations guide](../ops/README.md) describes the application-level commands. The [Publisher recovery guide](https://github.com/hsdarestani/publisher/blob/main/ops/taskservice/README.md) covers the encrypted checkpoint, isolated restore and application rollback.
