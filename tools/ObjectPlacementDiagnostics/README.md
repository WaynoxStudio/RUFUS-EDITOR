# Objects placement diagnostic

Run `dotnet build src/RufusMapEditor.Admin/RufusMapEditor.Admin.csproj` first, then `dotnet run --project tools/ObjectPlacementDiagnostics/ObjectPlacementDiagnostics.csproj`.

The diagnostic references the compiled Debug assemblies. It creates an STA dispatcher and the real ObjectPlacementView without showing a window. Its PNG/XML fixtures live in a temporary directory and are removed afterwards. No installed Library, game, database or Flash Player is opened.

Acceptance checks exercise debounce, full-resolution frozen images, cache reuse and eviction, stable visual instances through 200 edits, rapid A/B selections, root changes and stale completion, unloading, exact fixture image/XML fingerprints, and save rejection after an external same-size/same-timestamp byte edit. The current run passes 15 checks.

The production image cache is bounded to eight entries and 64 MiB of decoded pixel estimates. A larger individual image is loaded at its full resolution but is not retained in that cache. Metadata is a preview-cache key; source SHA remains the save authority and is recomputed by the unchanged SaveObject. No preview is downsampled for saving.

This verifies isolated native WPF behavior, not an authenticated application session. It does not exercise the SaveCopy confirmation dialog or publication. The complete SaveObject implementation is unchanged against the pre-change HEAD.
