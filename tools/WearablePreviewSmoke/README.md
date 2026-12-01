# Native wearable C# smoke

Default invocation is CPU-only preparation, prints source/draft/assembly hashes and does not start Player or write artifacts:

`dotnet run --project tools/WearablePreviewSmoke -- --clips <exact-clips-root> --player <FlashPlayer.exe>`

Only after the coordinator explicitly grants the exclusive native Player slot, add `--run-native --output <new-QA-directory>`. It then uses the actual NativeWearablePreviewSession C# bridge on a private desktop, body10 at256/360/150, the exact first type16/17/18 exports found by exact export names in the native accessory banks, converted by WearableDraftMovie, native slot1/2/3 anchor fields, four alpha-checked PNGs, SHA provenance and own-PID exit verification. It never starts or closes a user game client and does not write clips or profiles.

This is a small integration smoke, not proof of every animation or authenticated game behavior. A fresh output directory is required to preserve earlier evidence. No token, URL query or raw protocol body is persisted.
