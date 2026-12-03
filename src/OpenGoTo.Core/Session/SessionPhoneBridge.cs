using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Phone;

namespace OpenGoTo.Core.Session;

/// <summary>Connects the phone page's web server (background threads) to the session (its own thread).</summary>
public sealed class SessionPhoneBridge : IPhoneBridge, IPhoneEvents, IDisposable
{
    private readonly TelescopeSession vm;
    private readonly SynchronizationContext context;

    public SessionPhoneBridge(TelescopeSession session, SynchronizationContext context)
    {
        vm = session;
        this.context = context;
        vm.PropertyChanged += OnSessionChanged;
        vm.Log.CollectionChanged += OnSessionChanged;
        if (vm.Prompt is WebPrompt web) web.Changed += OnSessionChanged;
    }

    /// <summary>Raised when anything in the session changes, so the API can push the new state.</summary>
    public event EventHandler? Changed;

    private void OnSessionChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        vm.PropertyChanged -= OnSessionChanged;
        vm.Log.CollectionChanged -= OnSessionChanged;
        if (vm.Prompt is WebPrompt web) web.Changed -= OnSessionChanged;
    }

    public Task<PhoneResult> AnswerPromptAsync(int id, bool yes) =>
        Task.FromResult(vm.Prompt is WebPrompt web && web.Answer(id, yes)
            ? new PhoneResult(true, "")
            : new PhoneResult(false, "That question has already been answered."));

    private Task<T> OnUi<T>(Func<T> f) => context.InvokeAsync(f);
    private Task<T> OnUi<T>(Func<Task<T>> f) => context.InvokeAsync(f);
    private Task OnUi(Func<Task> f) => context.InvokeAsync(f);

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
    public Task<PhoneResult> AimAsync(double altDeg, double azDeg, bool track) => OnUi(() => vm.PhoneAimAsync(altDeg, azDeg, track));
    public Task AbortAsync() => OnUi(vm.PhoneAbortAsync);
    public Task<PhoneResult> SetHorizonAsync(IReadOnlyList<double?> altitudes) => OnUi(() => vm.PhoneSetHorizon(altitudes));

    public Task<IReadOnlyList<PhoneObjectRow>> SearchAsync(string query) => OnUi(() => vm.PhoneSearch(query));
    public Task<PhoneTonight> GetTonightAsync(bool refresh, PhoneTonightFilters? filters) => OnUi(() => vm.PhoneTonight(refresh, filters));
    public Task<PhoneDarkness?> GetDarknessAsync() => OnUi<PhoneDarkness?>(vm.PhoneDarkness);
    public Task<PhoneResult> StarCountAsync(double faintestSeen, double altDeg, double azDeg) => OnUi(() => vm.PhoneStarCount(faintestSeen, altDeg, azDeg));
    public Task<PhoneResult> UseAtlasSkyAsync() => OnUi(vm.PhoneUseAtlasSky);

    public async Task<PhoneCameraSky> CameraSkyAsync(DarkSky.SkyCapture capture)
    {
        var (site, folder) = await OnUi(() => (vm.Site, vm.SkyCaptureFolder));
        var reading = await Task.Run(() =>
        {
            DarkSky.CameraSkyReading r;
            try { r = DarkSky.CameraSkyMeter.Measure(capture, site); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
            {
                r = new DarkSky.CameraSkyReading { Problem = "The picture couldn't be measured: " + e.Message };
            }
            string? saved = null;
            try { if (folder is not null) saved = Path.Combine(folder, DarkSky.SkyCaptureStore.Save(capture, r, folder)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return (Reading: r, Saved: saved);
        });
        return await OnUi(() => vm.PhoneCameraSky(reading.Reading, reading.Saved));
    }

    public Task<PhoneResult> UseCameraSkyAsync() => OnUi(vm.PhoneUseCameraSky);
    public Task<PhoneWeather> GetWeatherAsync(bool refresh) => OnUi(() => vm.PhoneWeatherAsync(refresh));
    public Task<PhoneSatellites> GetSatellitesAsync() => OnUi(() => vm.PhoneSatellites());
    public Task<PhoneAlignment> GetAlignmentAsync() => OnUi(vm.PhoneAlignment);
    public Task<PhoneResult> ClearAlignmentAsync() => OnUi(vm.PhoneClearAlignment);
    public Task<PhoneResult> ClearHorizonAsync() => OnUi(vm.PhoneClearHorizon);
    public Task<PhoneLandmarks> GetLandmarksAsync() => OnUi(vm.PhoneLandmarks);
    public Task<PhoneResult> AddLandmarkAsync(PhoneLandmarkRequest request) => OnUi(() => vm.PhoneAddLandmarkAsync(request));
    public Task<PhoneResult> RemoveLandmarkAsync(string id) => OnUi(() => vm.PhoneRemoveLandmark(id));
    public Task<PhoneResult> AlignOnLandmarkAsync(string id) => OnUi(() => vm.PhoneAlignOnLandmarkAsync(id));
    public Task<PhoneResult> GotoLandmarkAsync(string id) => OnUi(() => vm.PhoneGotoLandmarkAsync(id));
    public Task<PhoneSettings> GetSettingsAsync() => OnUi(vm.PhoneSettings);
    public Task<PhoneResult> SaveSettingsAsync(PhoneSettingsUpdate update) => OnUi(() => vm.PhoneSaveSettings(update));
    public Task<PhoneResult> SetTrackingAsync(bool on) => OnUi(() => vm.PhoneSetTrackingAsync(on));
    public Task<PhoneResult> ConnectAsync(PhoneConnectRequest request) => OnUi(() => vm.PhoneConnectAsync(request));
    public Task<PhoneResult> DisconnectAsync() => OnUi(vm.PhoneDisconnectAsync);
    public Task<IReadOnlyList<PhoneLogEntry>> GetLogAsync() => OnUi(vm.PhoneLog);

    public async Task<Info.ObjectInfo> GetObjectInfoAsync(string id) =>
        await OnUi(() => vm.InfoQueryFor(id)) is { } query
            ? await Info.ObjectInfoLookup.Shared.GetAsync(query)
            : Info.ObjectInfo.Nothing("It is no longer listed.");
}
