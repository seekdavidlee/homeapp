using Microsoft.JSInterop;

namespace HomeApp;

public partial class SoundControls
{
    protected override void OnInitialized() => Monitoring.SoundRequested += Play;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender) await JS.InvokeVoidAsync("initializeDeviceSound");
    }

    private void Play(long deviceId, RecordingActionBinding binding) => _ = InvokeAsync(async () =>
    {
        var sound = binding.Sound!;
        try
        {
            await JS.InvokeVoidAsync("playDeviceSound", sound.Key, sound.Volume, binding.DurationSeconds,
                $"{deviceId}:{binding.ActionId}");
        }
        catch (JSDisconnectedException) { /* This tab is no longer connected. */ }
        catch (JSException ex) { await DispatchExceptionAsync(ex); }
    });

    public void Dispose() => Monitoring.SoundRequested -= Play;
}
