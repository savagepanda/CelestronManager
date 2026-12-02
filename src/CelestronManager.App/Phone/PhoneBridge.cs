using System.Windows.Threading;
using CelestronManager.App.ViewModels;
using CelestronManager.Core.Mount;
using CelestronManager.Core.Phone;

namespace CelestronManager.App.Phone;

/// <summary>Connects the phone page's web server (background threads) to the view model (UI thread).</summary>
internal sealed class PhoneBridge(MainViewModel vm, Dispatcher dispatcher) : IPhoneBridge
{
    private Task<T> OnUi<T>(Func<T> f) => dispatcher.InvokeAsync(f).Task;
    private Task<T> OnUi<T>(Func<Task<T>> f) => dispatcher.InvokeAsync(f).Task.Unwrap();
    private Task OnUi(Func<Task> f) => dispatcher.InvokeAsync(f).Task.Unwrap();

    public Task<PhoneState> GetStateAsync() => OnUi(vm.GetPhoneState);

    public async Task<PhoneSky> GetSkyAsync()
    {
        var (site, synced, horizon) = await OnUi(() => (vm.Site, vm.SyncedPositions(), vm.Horizon));
        return await Task.Run(() => PhoneSkyBuilder.Build(vm.Catalog, site, DateTime.UtcNow, synced, horizon));
    }

    public Task MoveAsync(MountAxis axis, int direction) => OnUi(() => vm.PhoneMoveAsync(axis, direction));
    public Task SetRateAsync(int rate) => OnUi(() => { vm.PhoneSetRate(rate); return Task.CompletedTask; });
    public Task<PhoneResult> GotoAsync(string id) => OnUi(() => vm.PhoneGotoAsync(id));
    public Task<PhoneResult> SelectAsync(string id) => OnUi(() => vm.PhoneSelect(id));
    public Task<PhoneResult> SyncAsync(string id) => OnUi(() => vm.PhoneSyncAsync(id));
    public Task AbortAsync() => OnUi(vm.PhoneAbortAsync);
    public Task<PhoneResult> SetHorizonAsync(IReadOnlyList<double?> altitudes) => OnUi(() => vm.PhoneSetHorizon(altitudes));

    public Task<IReadOnlyList<PhoneObjectRow>> SearchAsync(string query) => OnUi(() => vm.PhoneSearch(query));
    public Task<PhoneTonight> GetTonightAsync(bool refresh, PhoneTonightFilters? filters) => OnUi(() => vm.PhoneTonight(refresh, filters));
    public Task<PhoneWeather> GetWeatherAsync(bool refresh) => OnUi(() => vm.PhoneWeatherAsync(refresh));
    public Task<PhoneAlignment> GetAlignmentAsync() => OnUi(vm.PhoneAlignment);
    public Task<PhoneResult> ClearAlignmentAsync() => OnUi(vm.PhoneClearAlignment);
    public Task<PhoneResult> ClearHorizonAsync() => OnUi(vm.PhoneClearHorizon);
    public Task<PhoneSettings> GetSettingsAsync() => OnUi(vm.PhoneSettings);
    public Task<PhoneResult> SaveSettingsAsync(PhoneSettingsUpdate update) => OnUi(() => vm.PhoneSaveSettings(update));
    public Task<PhoneResult> SetTrackingAsync(bool on) => OnUi(() => vm.PhoneSetTrackingAsync(on));
    public Task<PhoneResult> ConnectAsync(PhoneConnectRequest request) => OnUi(() => vm.PhoneConnectAsync(request));
    public Task<PhoneResult> DisconnectAsync() => OnUi(vm.PhoneDisconnectAsync);
    public Task<IReadOnlyList<PhoneLogEntry>> GetLogAsync() => OnUi(vm.PhoneLog);
}
