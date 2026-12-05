using System.Diagnostics.CodeAnalysis;
using Marquee.Core;
using Marquee.Core.Screen;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Marquee.App;

// OLED care's wiring (docs/design/oled-care.md): the model (OledCare, in Core) decides; the window feeds it the scene, the
// input, the stats panel, the menu and the bar's drag, and applies its state through OledView (made with the stats panel).
public sealed partial class MainWindow
{
    // The model (made by InitOled in the constructor; its Changed comes from any thread). The user toggled the setting this
    // session, so the launch's read (on a worker) must not overwrite it (UI thread). The shift last applied, for its log line.
    OledCare _oled;
    bool _oledToggled;
    (int X, int Y) _oledShiftShown;
    int _oledApplyQueued, _oledSceneQueued;
    // Kept to remove them at teardown.
    KeyEventHandler? _oledKeyHook;
    PointerEventHandler? _oledPressHook;

    // The idle and step times: null keeps the model's own. The one spot where a Debug build may override them (the dev
    // driver's env vars, <n>s, read once, never in a check mode); Release ignores both.
#if DEBUG
    static readonly string? DevOledIdleText = Environment.GetEnvironmentVariable("MARQUEE_DEV_OLED_IDLE");
    static readonly string? DevOledStepText = Environment.GetEnvironmentVariable("MARQUEE_DEV_OLED_STEP");

    static (TimeSpan? Idle, TimeSpan? Step) DevOledTimes(LaunchArgs? launch)
    {
        if (launch is { IsCheckMode: true }) return (null, null);
        TimeSpan? One(string name, string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            if (Marquee.Core.Dev.DevScript.TryParseEnvSeconds(text, out var value)) return value;
            AppLog.Warn($"dev: {name} ignored (\"{text}\")");
            return null;
        }
        var idle = One("MARQUEE_DEV_OLED_IDLE", DevOledIdleText);
        var step = One("MARQUEE_DEV_OLED_STEP", DevOledStepText);
        if (idle is not null || step is not null)
            AppLog.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"dev: oled idle {(idle is { } i ? $"{i.TotalSeconds:0} s" : "default")}, step {(step is { } s ? $"{s.TotalSeconds:0} s" : "default")}"));
        return (idle, step);
    }
#else
    static (TimeSpan? Idle, TimeSpan? Step) DevOledTimes(LaunchArgs? launch) => (null, null);
#endif

    /// <summary>
    /// The constructor's part, once the screen, the view, the stats panel and the menu exist (and before anything can open
    /// the ready screen or the stats panel). A check mode builds the model off; it never reads or writes the setting.
    /// </summary>
    [MemberNotNull(nameof(_oled))]
    void InitOled(LaunchArgs? launch)
    {
        var (idle, step) = DevOledTimes(launch);
        _oled = new OledCare(TimeProvider.System, AppLog.Info, enabled: launch is not { IsCheckMode: true }, idle: idle, step: step);
        _oled.Changed += QueueOledApply;
        // The scene: on every screen change (any thread, queued), and every bar tick as the safety net (an item set or gone
        // with no screen change; repeats are no-ops in the model). ShowReady and Replace also refresh it at once.
        _screen.Changed += QueueOledScene;
        _view.Tick += RefreshOled;
        // The input. Keys: a root PreviewKeyDown (never handled, so the key's accelerator then acts: R3), and each root
        // accelerator's Invoked as the fallback should PreviewKeyDown not reach the root with nothing focused (a second
        // Input(Key) only restarts the count). Clicks and touch: every press, handled or not (a press that wakes a black
        // screen lands on the cover, which keeps it). Moves: the view's own real-move filter. A file dragged over the window.
        _oledKeyHook = (_, _) => _oled.Input(InputKind.Key);
        Root.AddHandler(UIElement.PreviewKeyDownEvent, _oledKeyHook, handledEventsToo: true);
        foreach (var accelerator in Root.KeyboardAccelerators) accelerator.Invoked += OnOledAccelerator;
        _oledPressHook = (_, _) => _oled.Input(InputKind.Click);
        Root.AddHandler(UIElement.PointerPressedEvent, _oledPressHook, handledEventsToo: true);
        _view.RealPointerMove += OnOledMove;
        // A step due while the bar's line is dragged waits for the drag's end; an open menu holds the count.
        _view.ScrubbingChanged += _oled.SetScrubbing;
        _menu.OpenChanged += _oled.SetMenuOpen;
        LoadOledCareAtLaunch();
    }

    void OnOledAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => _oled.Input(InputKind.Key);

    void OnOledMove() => _oled.Input(InputKind.Mouse);

    /// <summary>
    /// The stored setting, read on a worker at launch, unless this launch never touches the settings (a scripted run or a
    /// check mode). It applies only if the window is still open and the user hasn't toggled meanwhile; a stored off logs
    /// <c>oled: care off</c> once.
    /// </summary>
    async void LoadOledCareAtLaunch()
    {
        if (SettingsUntouchedWhy is not null) return;
        try
        {
            bool on = await Task.Run(_services.Settings.LoadOledCare);
            if (_closed || _oledToggled) return;
            _oled.SetEnabled(on);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"oled: reading the setting failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// OLED care on or off (UI thread). The model logs <c>oled: care on|off</c>; a detailed line (<c>--log</c>) says what
    /// toggled it (<paramref name="why"/>). Saved at once on the UI thread, so two quick toggles are saved in order, unless this launch
    /// never touches the settings.
    /// </summary>
    internal void ToggleOledCare(string why)
    {
        if (_closed) return;
        _oledToggled = true;
        AppLog.Detail($"oled: toggled by {why}");
        bool on = !_oled.Enabled;
        _oled.SetEnabled(on);
        if (SettingsUntouchedWhy is not null) return;
        if (_services.Settings.SaveOledCare(on)) AppLog.Info($"settings: oledCare={(on ? "true" : "false")} saved");
    }

    /// <summary>A screen change (any thread, often): one scene refresh queued to the UI thread.</summary>
    void QueueOledScene()
    {
        if (_closed || Interlocked.Exchange(ref _oledSceneQueued, 1) == 1) return;
        if (!_ui.TryEnqueue(RefreshOled)) Interlocked.Exchange(ref _oledSceneQueued, 0);
    }

    /// <summary>
    /// The scene into the model (UI thread). An open first-run or update card doesn't count: like the first-run card, an
    /// update card (even with a download under way) sits on the scene under it and fades with it, and any input wakes it
    /// (orchestrator ruling, OLED care Task 7).
    /// </summary>
    void RefreshOled()
    {
        Interlocked.Exchange(ref _oledSceneQueued, 0);
        if (_closed) return;
        _oled.SetScene(OledCare.SceneOf(_screen.State, ready: _ready is not null, hasItem: _pipeline is not null));
    }

    /// <summary>The model changed (any thread): one apply queued to the UI thread, even from it (the drag's and the press's own handlers raise it).</summary>
    void QueueOledApply()
    {
        if (_closed || Interlocked.Exchange(ref _oledApplyQueued, 1) == 1) return;
        if (!_ui.TryEnqueue(ApplyOled)) Interlocked.Exchange(ref _oledApplyQueued, 0);
    }

    /// <summary>
    /// The model's state onto the screen (UI thread): the cover, the stats fade and the shift; no cursor on a black screen.
    /// A shift is a detailed log line only.
    /// </summary>
    void ApplyOled()
    {
        Interlocked.Exchange(ref _oledApplyQueued, 0);
        if (_closed) return;
        var state = _oled.State;
        _oledView.Apply(state);
        _screen.SetDark(state.Dim == OledDim.Black);
        if ((state.X, state.Y) == _oledShiftShown) return;
        _oledShiftShown = (state.X, state.Y);
        AppLog.Detail($"oled: shift {state.X},{state.Y}");
    }

    /// <summary>The window's teardown: no more input or scene reaches the model, then its timers stop.</summary>
    void DisposeOled()
    {
        _oled.Changed -= QueueOledApply;
        _screen.Changed -= QueueOledScene;
        _view.Tick -= RefreshOled;
        if (_oledKeyHook is not null) Root.RemoveHandler(UIElement.PreviewKeyDownEvent, _oledKeyHook);
        foreach (var accelerator in Root.KeyboardAccelerators) accelerator.Invoked -= OnOledAccelerator;
        if (_oledPressHook is not null) Root.RemoveHandler(UIElement.PointerPressedEvent, _oledPressHook);
        _view.RealPointerMove -= OnOledMove;
        _view.ScrubbingChanged -= _oled.SetScrubbing;
        _menu.OpenChanged -= _oled.SetMenuOpen;
        _oled.Dispose();
    }
}
