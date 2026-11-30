namespace RufusMapEditor.App.ViewModels;

public sealed partial class MainViewModel
{
    public Task ReloadObjectPlacementsAsync() =>
        SoftReloadGfxCatalogAsync("Objects", waitIfBusy: true);
}
