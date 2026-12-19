# Atrium

Back-office scaffolding for Blazor. Atrium itself knows no business domain. **Modules** contribute pages and actions, and Atrium provides the shell, navigation, ready-made components, permission checks, and an **audited** pipeline for running admin actions.

Use it to give your product an admin area in which every change made by a staff member is authorized and recorded.

## Install

```bash
dotnet add package Abderrelmsd.Atrium
```

## Quick start

```csharp
services.AddAtrium();                     // registry, executor, and built-in Passport and Audit modules
services.AddAdminModule<OrdersAdminModule>();   // your module: pages (Razor components) and IAdminAction implementations

// In the Blazor Router, so /admin and /admin/{*path} are found:
// AdditionalAssemblies="new[] { typeof(Atrium.Components.AdminPageHost).Assembly }"
```

## Modules

An `IAdminModule` is the only extension point. It declares an id, a title, an order, its **pages** (each a Razor component mounted under `/admin/{route}`) and its **actions**. Modules need no `@page` routes because a catch-all host renders their pages. The registry checks at startup and fails fast on duplicate module ids, routes or action ids.

Atrium references only Passport (for the built-in users and roles module) and Chronicle (for the audit module). Other packages expose services, and a host or companion module wraps them; Shield ships its own Atrium module this way.

Built-in modules: **Users & access** (users, roles, deactivate/activate, reset MFA) and **Audit** (audit log viewer, verify the chain).

## Permissions

Add `typeof(AtriumPermissions)` to your Passport catalog. It defines `atrium.access`, `atrium.users.read`, `atrium.users.manage`, `atrium.audit.read` and `atrium.audit.verify`. Navigation, pages and buttons only appear for users who hold the right permission. The check in the executor is the authoritative one; hiding things in the UI is a convenience.

## Running actions safely

Every state change goes through `IAdminActionExecutor`:

1. authorize (permission check),
2. validate parameters,
3. **record the intent in Chronicle before running**. If auditing is down, the action does not run,
4. execute,
5. record the outcome (`succeeded` or `failed`). Denials and validation failures are recorded too.

Parameters marked `Sensitive` never reach the audit record; only their names are listed. Actions marked `Destructive` ask for confirmation in the UI. Results name the affected entity (`EntityType`, `EntityId`) so `EntityHistory` can show its history.

## Components

`AdminShell`, `AdminNav`, `DataGrid<T>` (paged table with row actions), `ActionButton`, `EntityHistory` (drop it on any detail page), and the pages `UsersPage`, `RolesPage` and `AuditLogPage`.

## Testing note

Pages are checked by static rendering with `HtmlRenderer`. Interactive behaviour such as clicks and the confirmation flow is tested at the executor level rather than in a browser.

## Depends on

Passport, Bedrock, Chronicle.
