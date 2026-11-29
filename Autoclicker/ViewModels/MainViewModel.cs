using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autoclicker.Core;
using Autoclicker.Platforms.Common;
using Autoclicker.Services;
using Autoclicker.Views.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Autoclicker.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private const int WindowHideSettleDelayMs = 120;

    private readonly IInputSimulator _inputSimulator;
    private readonly ICoordinatePicker _coordinatePicker;
    private readonly IHotkeyListener _hotkeyListener;
    private readonly ISettingsStore _settingsStore;
    private readonly IScreenBoundsProvider _screenBoundsProvider;
    private readonly ILogger<MainViewModel> _logger;
    private readonly ClickEngine _clickEngine;

    private CancellationTokenSource? _clickCts;
    private bool _isLoadingSettings;
    private bool _isSyncingStepSelection;
    private bool _isUpdatingSelectedStep;

    public event EventHandler<int>? CoordinateAdded;

    internal Func<TimeSpan, CancellationToken, Task>? CountdownDelayOverride { get; set; }

    internal int FinishClickingCallCount { get; private set; }

    public SettingsViewModel Settings { get; }

    [ObservableProperty] private bool _isClicking;

    [ObservableProperty] private bool _isCountingDown;

    [ObservableProperty] private int _countdownSeconds;

    // ─── Interval & Randomization ──────────────────────────────────────

    [ObservableProperty] private int _minIntervalMs = 1000;

    [ObservableProperty] private int _maxIntervalMs = 1000;

    [ObservableProperty] private bool _randomizeInterval;

    [ObservableProperty] private int _repetitions;

    // ─── Action & Button Types ─────────────────────────────────────────

    [ObservableProperty] private MouseButtonKind _selectedButton = MouseButtonKind.Left;

    [ObservableProperty] private ClickActionKind _selectedAction = ClickActionKind.Click;

    [ObservableProperty] private int _holdMs = 200;

    [ObservableProperty] private int _stepRepeatCount = 1;

    [ObservableProperty] private int _stepDelayAfterMs;

    // ─── Movement & Jitter ─────────────────────────────────────────────

    [ObservableProperty] private int _jitterPx;

    [ObservableProperty] private bool _humanMovement;

    [ObservableProperty] private MovementSpeedKind _movementSpeed = MovementSpeedKind.Normal;

    // ─── Pattern Selection & Manual Entry ──────────────────────────────

    [ObservableProperty] private int _selectedPatternIndex = -1;

    [ObservableProperty] private int _manualX;

    [ObservableProperty] private int _manualY;

    // ─── Status & Modals ───────────────────────────────────────────────

    [ObservableProperty] private DialogMessage? _activeDialog;

    [ObservableProperty] private bool _canStartAutoclick;

    public ObservableCollection<ClickStep> ClickPatterns { get; } = [];

    // ─── ComboBox Option Lists ─────────────────────────────────────────

    public IReadOnlyList<MouseButtonKind> AvailableButtons { get; } =
    [
        MouseButtonKind.Left,
        MouseButtonKind.Right,
        MouseButtonKind.Middle
    ];

    public IReadOnlyList<ClickActionKind> AvailableActions { get; } =
    [
        ClickActionKind.Click,
        ClickActionKind.DoubleClick,
        ClickActionKind.Hold,
        ClickActionKind.Drag
    ];

    public IReadOnlyList<MovementSpeedKind> AvailableSpeeds { get; } =
    [
        MovementSpeedKind.Slow,
        MovementSpeedKind.Normal,
        MovementSpeedKind.Fast
    ];

    // ─── Computed UI Visibility / Enablement Properties ────────────────

    /// <summary>True when the user selects Hold as the click action.</summary>
    public bool IsHoldSelected => SelectedAction == ClickActionKind.Hold;

    /// <summary>True when the user selects Drag as the click action.</summary>
    public bool IsDragSelected => SelectedAction == ClickActionKind.Drag;

    /// <summary>True when manual 1-point coordinate entry should be displayed.</summary>
    public bool IsManualCoordinateEntryVisible => !IsDragSelected;

    /// <summary>True when at least one step exists in the sequence.</summary>
    public bool HasSteps => ClickPatterns.Count > 0;

    /// <summary>Human-readable step count badge shown in the sequence header.</summary>
    public string SequenceCountText =>
        ClickPatterns.Count == 1 ? "1 step" : $"{ClickPatterns.Count} steps";

    /// <summary>True when the sequence can be cleared.</summary>
    public bool CanClearSteps => !IsClicking && ClickPatterns.Count > 0;

    /// <summary>True when an existing step in the sequence is selected for live editing.</summary>
    public bool IsEditingStep =>
        SelectedPatternIndex >= 0 && SelectedPatternIndex < ClickPatterns.Count;

    /// <summary>Header text displayed in the step builder panel.</summary>
    public string EditingStepHeaderText =>
        IsEditingStep ? $"Editing Step #{SelectedPatternIndex + 1}" : "New Step";

    /// <summary>Label for the primary screen capture button based on the selected action.</summary>
    public string CaptureButtonText =>
        IsDragSelected ? "Capture Drag (Start → End)" : "Capture Step Coordinate";

    /// <summary>Label for the primary re-capture button while editing an existing step.</summary>
    public string RecaptureButtonText =>
        IsDragSelected
            ? "Re-capture Drag (Start → End)"
            : $"Re-capture Step #{SelectedPatternIndex + 1}";

    /// <summary>Label for the manual coordinate submit button (Add vs. updating selected step).</summary>
    public string ManualSubmitButtonText =>
        IsEditingStep ? "Set Coords" : "Add Step";

    /// <summary>Tooltip for the manual coordinate submit button.</summary>
    public string ManualSubmitToolTip =>
        IsEditingStep ? "Update (X, Y) of the selected step" : "Add manual (X, Y) step to sequence";

    /// <summary>
    /// True when the Mouse Button selector should be enabled.
    /// Drag action is restricted to the Left mouse button.
    /// </summary>
    public bool CanSelectMouseButton => !IsClicking && SelectedAction != ClickActionKind.Drag;

    /// <summary>True when the selected step's coordinates can be re-captured on screen.</summary>
    public bool CanRecaptureSelectedStep => !IsClicking && IsEditingStep;

    /// <summary>True when current single-point action settings can be applied across all steps.</summary>
    public bool CanApplyToAllSteps =>
        !IsClicking && ClickPatterns.Count > 0 && SelectedAction != ClickActionKind.Drag;

    /// <summary>
    /// True when human-like movement is active and the configured minimum interval is below the warning threshold,
    /// warning the user that the trajectory travel time may exceed the nominal interval.
    /// </summary>
    public bool IsShortIntervalWarningVisible =>
        HumanMovement && MinIntervalMs < SettingLimits.ShortIntervalWarningThresholdMs;

    /// <summary>True when an item is selected and can be moved up in the pattern list.</summary>
    public bool CanMovePatternUp =>
        !IsClicking && SelectedPatternIndex > 0 && SelectedPatternIndex < ClickPatterns.Count;

    /// <summary>True when an item is selected and can be moved down in the pattern list.</summary>
    public bool CanMovePatternDown =>
        !IsClicking && SelectedPatternIndex >= 0 && SelectedPatternIndex < ClickPatterns.Count - 1;

    /// <summary>True when an item is selected and can be removed from the pattern list.</summary>
    public bool CanRemoveSelectedPattern =>
        !IsClicking && SelectedPatternIndex >= 0 && SelectedPatternIndex < ClickPatterns.Count;

    // ─── Wayland-specific properties (read from the hotkey listener) ───

    /// <summary>True if the platform requires explicit hotkey setup (Wayland only).</summary>
    public bool RequiresManualSetup => _hotkeyListener.RequiresManualSetup;

    /// <summary>True if the emergency hotkey is configured and ready.</summary>
    public bool IsHotkeyReady => _hotkeyListener.IsHotkeyConfigured;

    /// <summary>
    /// True on Wayland when the emergency stop shortcut has not yet been verified in the current session.
    /// Drives the prominent orange main-screen banner and the gear button badge.
    /// </summary>
    public bool IsEmergencyKeyPending => RequiresManualSetup && !IsHotkeyReady;

    /// <summary>
    /// True on Wayland once the emergency stop shortcut has been verified for the current session.
    /// Drives the compact green status bar above the Start button.
    /// </summary>
    public bool IsWaylandEmergencyKeyReady => RequiresManualSetup && IsHotkeyReady;

    /// <summary>
    /// Tooltip shown on the disabled Start button when the Wayland emergency shortcut is still unverified.
    /// </summary>
    public string? StartDisabledReason =>
        IsEmergencyKeyPending
            ? "Verify your emergency stop shortcut first (Wayland): press it once"
            : null;

    public MainViewModel(
        IInputSimulator inputSimulator,
        ICoordinatePicker coordinatePicker,
        IHotkeyListener hotkeyListener,
        ISettingsStore settingsStore,
        IScreenBoundsProvider screenBoundsProvider,
        ILogger<MainViewModel>? logger = null,
        ILogger<ClickEngine>? clickEngineLogger = null,
        SettingsViewModel? settings = null)
    {
        _inputSimulator = inputSimulator;
        _coordinatePicker = coordinatePicker;
        _hotkeyListener = hotkeyListener;
        _settingsStore = settingsStore;
        _screenBoundsProvider = screenBoundsProvider;
        _logger = logger ?? NullLogger<MainViewModel>.Instance;
        _clickEngine = new ClickEngine(_inputSimulator, logger: clickEngineLogger);

        Settings = settings ?? new SettingsViewModel(
            hotkeyListener,
            NullDesktopIntegration.Instance,
            logDirectory: null);

        Settings.DialogRequested += (_, dialog) => ActiveDialog = dialog;
        Settings.PreferencesChanged += (_, _) => SaveCurrentSettings();
        Settings.RestoreDefaultsRequested += (_, _) => RestoreDefaultSettings();

        ClickPatterns.CollectionChanged += (_, _) => RefreshPatternButtonsState();

        // Load persisted user settings and pattern from disk
        LoadSavedSettings();

        // Connect our native emergency key to handle both startup verification and stopping the loop
        _hotkeyListener.OnStopRequested += OnHotkeyStopRequested;

        // Initialize Wayland services asynchronously (fire-and-forget on startup)
        _ = InitializeHotkeyAsync();
    }

    /// <summary>
    /// Initializes the hotkey listener (starts D-Bus service, probes portal availability).
    /// Called once on app startup. Updates UI state when complete.
    /// </summary>
    private async Task InitializeHotkeyAsync()
    {
        try
        {
            await _hotkeyListener.InitializeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Hotkey initialization warning");
        }

        // RefreshWaylandState calls OnPropertyChanged, which MUST run on the UI thread.
        // InitializeAsync runs on a background thread (fire-and-forget from constructor),
        // so we marshal the notification back to the UI thread here.
        await Dispatcher.UIThread.InvokeAsync(RefreshWaylandState);
    }

    // ─── Persistence ───────────────────────────────────────────────────

    private void LoadSavedSettings()
    {
        _isLoadingSettings = true;
        try
        {
            var saved = _settingsStore.Load();

            ApplyClickAndMovementValues(saved, resetStepBuilderToDefaults: true);

            ClickPatterns.Clear();
            if (saved.Steps is { Length: > 0 })
            {
                foreach (var step in saved.Steps)
                {
                    ClickPatterns.Add(step);
                }
            }

            Settings.LoadPreferences(saved);
        }
        finally
        {
            _isLoadingSettings = false;
            RefreshPatternButtonsState();
            RefreshWaylandState();
            NotifyComputedActionProperties();
        }
    }

    /// <summary>
    /// Resets click interval, repetitions, button/action, hold duration, step repeat/delay,
    /// jitter, and human movement back to factory defaults while preserving the user's step sequence
    /// and General preferences.
    /// </summary>
    public void RestoreDefaultSettings()
    {
        if (IsClicking) return;

        var defaults = new AppSettings();
        _isLoadingSettings = true;
        try
        {
            ApplyClickAndMovementValues(defaults, resetStepBuilderToDefaults: true);
        }
        finally
        {
            _isLoadingSettings = false;
            NotifyComputedActionProperties();
        }

        SaveCurrentSettings();
        _logger.LogInformation(
            "Restored default click and movement settings (preserved {StepCount} step(s))",
            ClickPatterns.Count);
    }

    private void ApplyClickAndMovementValues(AppSettings source, bool resetStepBuilderToDefaults = false)
    {
        MinIntervalMs = SettingLimits.ClampIntervalMs(source.MinIntervalMs);
        MaxIntervalMs = SettingLimits.ClampMaxIntervalMs(source.MaxIntervalMs, MinIntervalMs);
        RandomizeInterval = source.RandomizeInterval;
        if (!RandomizeInterval)
        {
            MaxIntervalMs = MinIntervalMs;
        }

        Repetitions = SettingLimits.ClampRepetitions(source.Repetitions);

        if (resetStepBuilderToDefaults)
        {
            SelectedAction = ClickActionKind.Click;
            SelectedButton = MouseButtonKind.Left;
            HoldMs = SettingLimits.ClampHoldMs(200);
            StepRepeatCount = 1;
            StepDelayAfterMs = 0;
        }
        else
        {
            SelectedAction = source.Action;
            SelectedButton = source.Action == ClickActionKind.Drag ? MouseButtonKind.Left : source.Button;
            HoldMs = SettingLimits.ClampHoldMs(source.HoldMs);
            StepRepeatCount = SettingLimits.ClampStepRepeatCount(source.StepRepeatCount);
            StepDelayAfterMs = SettingLimits.ClampStepDelayAfterMs(source.StepDelayAfterMs);
        }

        JitterPx = SettingLimits.ClampJitterPx(source.JitterPx);
        HumanMovement = source.HumanMovement;
        MovementSpeed = source.MovementSpeed;
    }

    private void NotifyComputedActionProperties()
    {
        OnPropertyChanged(nameof(IsHoldSelected));
        OnPropertyChanged(nameof(IsDragSelected));
        OnPropertyChanged(nameof(IsManualCoordinateEntryVisible));
        OnPropertyChanged(nameof(CaptureButtonText));
        OnPropertyChanged(nameof(RecaptureButtonText));
        OnPropertyChanged(nameof(CanSelectMouseButton));
        OnPropertyChanged(nameof(CanApplyToAllSteps));
        OnPropertyChanged(nameof(IsShortIntervalWarningVisible));
    }

    /// <summary>
    /// Saves the current UI settings and step sequence to disk.
    /// Called automatically when starting the autoclicker, changing preferences, and closing the main window.
    /// </summary>
    public void SaveCurrentSettings()
    {
        if (_isLoadingSettings) return;

        var settings = new AppSettings(
            MinIntervalMs: MinIntervalMs,
            MaxIntervalMs: MaxIntervalMs,
            RandomizeInterval: RandomizeInterval,
            Repetitions: Repetitions,
            Button: SelectedButton,
            Action: SelectedAction,
            HoldMs: HoldMs,
            StepRepeatCount: StepRepeatCount,
            StepDelayAfterMs: StepDelayAfterMs,
            JitterPx: JitterPx,
            HumanMovement: HumanMovement,
            MovementSpeed: MovementSpeed,
            Steps: [.. ClickPatterns],
            Theme: Settings.Theme,
            StartDelaySeconds: Settings.StartDelaySeconds,
            AlwaysOnTop: Settings.AlwaysOnTop);

        _settingsStore.Save(settings);
    }

    // ─── Pattern Management Commands ───────────────────────────────────

    [RelayCommand]
    private void DeselectStep()
    {
        if (SelectedPatternIndex != -1)
        {
            SelectedPatternIndex = -1;
        }
    }

    [RelayCommand]
    private async Task CaptureCoordinateAsync()
    {
        if (IsClicking) return;

        ActiveDialog = null;
        try
        {
            var screens = _screenBoundsProvider.GetScreens();
            ClickStep candidate;

            if (SelectedAction == ClickActionKind.Drag)
            {
                var dragCoords = await _coordinatePicker.PickDragCoordinatesAsync();
                if (dragCoords is not { } pickedDrag)
                {
                    return;
                }

                candidate = new ClickStep(
                    X: pickedDrag.Start.StartX,
                    Y: pickedDrag.Start.StartY,
                    Action: ClickActionKind.Drag,
                    Button: MouseButtonKind.Left,
                    EndX: pickedDrag.End.EndX,
                    EndY: pickedDrag.End.EndY,
                    HoldMs: HoldMs,
                    RepeatCount: StepRepeatCount,
                    DelayAfterMs: StepDelayAfterMs);
            }
            else
            {
                var coordinate = await _coordinatePicker.PickCoordinateAsync();
                if (coordinate is not { } picked)
                {
                    return;
                }

                candidate = new ClickStep(
                    X: picked.X,
                    Y: picked.Y,
                    Action: SelectedAction,
                    Button: SelectedButton,
                    EndX: null,
                    EndY: null,
                    HoldMs: HoldMs,
                    RepeatCount: StepRepeatCount,
                    DelayAfterMs: StepDelayAfterMs);
            }

            var validation = AutoclickerValidator.ValidateCandidateStep(
                candidate,
                [.. ClickPatterns],
                editingIndex: null,
                screens,
                singleMonitorOnly: _hotkeyListener.RequiresManualSetup,
                validateManualBounds: false);
            if (!validation.IsValid)
            {
                HandleValidationFailure(validation);
                return;
            }

            AppendNewStep(candidate);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Coordinate capture failed");
            ShowWarning("Coordinate Capture Failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task RecaptureSelectedStepAsync()
    {
        if (IsClicking || !IsEditingStep) return;

        int index = SelectedPatternIndex;
        ClickStep current = ClickPatterns[index];
        ActiveDialog = null;

        try
        {
            var screens = _screenBoundsProvider.GetScreens();
            ClickStep updated;

            if (current.Action == ClickActionKind.Drag)
            {
                var dragCoords = await _coordinatePicker.PickDragCoordinatesAsync();
                if (dragCoords is not { } pickedDrag)
                {
                    return;
                }

                updated = current with
                {
                    X = pickedDrag.Start.StartX,
                    Y = pickedDrag.Start.StartY,
                    EndX = pickedDrag.End.EndX,
                    EndY = pickedDrag.End.EndY
                };
            }
            else
            {
                var coordinate = await _coordinatePicker.PickCoordinateAsync();
                if (coordinate is not { } picked)
                {
                    return;
                }

                updated = current with
                {
                    X = picked.X,
                    Y = picked.Y,
                    EndX = null,
                    EndY = null
                };
            }

            var validation = AutoclickerValidator.ValidateCandidateStep(
                updated,
                [.. ClickPatterns],
                editingIndex: index,
                screens,
                singleMonitorOnly: _hotkeyListener.RequiresManualSetup,
                validateManualBounds: false);
            if (!validation.IsValid)
            {
                HandleValidationFailure(validation);
                return;
            }

            ReplaceStepPreservingSelection(index, updated);

            if (updated.Action != ClickActionKind.Drag)
            {
                ManualX = updated.X ?? 0;
                ManualY = updated.Y ?? 0;
            }

            _logger.LogInformation(
                "Re-captured coordinates for step #{StepNumber}: {CoordinatesSummary}",
                index + 1,
                updated.CoordinatesSummary);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Step coordinate re-capture failed");
            ShowWarning("Coordinate Capture Failed", ex.Message);
        }
    }

    [RelayCommand]
    private void SubmitManualCoordinates()
    {
        if (IsClicking || SelectedAction == ClickActionKind.Drag) return;

        int? editingIndex = IsEditingStep ? SelectedPatternIndex : null;
        var candidate = new ClickStep(
            X: ManualX,
            Y: ManualY,
            Action: SelectedAction,
            Button: SelectedButton,
            EndX: null,
            EndY: null,
            HoldMs: HoldMs,
            RepeatCount: StepRepeatCount,
            DelayAfterMs: StepDelayAfterMs);

        var validation = AutoclickerValidator.ValidateCandidateStep(
            candidate,
            [.. ClickPatterns],
            editingIndex,
            _screenBoundsProvider.GetScreens(),
            singleMonitorOnly: _hotkeyListener.RequiresManualSetup,
            validateManualBounds: true);
        if (!validation.IsValid)
        {
            HandleValidationFailure(validation);
            return;
        }

        if (editingIndex is { } idx)
        {
            ReplaceStepPreservingSelection(idx, candidate);
            _logger.LogInformation(
                "Updated manual coordinates for step #{StepNumber} to ({X}, {Y})",
                idx + 1,
                ManualX,
                ManualY);
        }
        else
        {
            AppendNewStep(candidate);
        }
    }

    [RelayCommand]
    private void ApplyToAllSteps()
    {
        if (IsClicking || ClickPatterns.Count == 0 || SelectedAction == ClickActionKind.Drag)
        {
            return;
        }

        int selectedIndex = SelectedPatternIndex;
        _isUpdatingSelectedStep = true;
        try
        {
            for (int i = 0; i < ClickPatterns.Count; i++)
            {
                var existing = ClickPatterns[i];
                bool wasDrag = existing.Action == ClickActionKind.Drag;

                ClickPatterns[i] = new ClickStep(
                    X: wasDrag ? null : existing.X,
                    Y: wasDrag ? null : existing.Y,
                    Action: SelectedAction,
                    Button: SelectedButton,
                    EndX: null,
                    EndY: null,
                    HoldMs: HoldMs,
                    RepeatCount: StepRepeatCount,
                    DelayAfterMs: StepDelayAfterMs);
            }

            if (selectedIndex >= 0 && selectedIndex < ClickPatterns.Count && SelectedPatternIndex != selectedIndex)
            {
                SelectedPatternIndex = selectedIndex;
            }
        }
        finally
        {
            _isUpdatingSelectedStep = false;
        }

        if (selectedIndex >= 0 && selectedIndex < ClickPatterns.Count)
        {
            OnPropertyChanged(nameof(SelectedPatternIndex));
            var selected = ClickPatterns[selectedIndex];
            ManualX = selected.X ?? 0;
            ManualY = selected.Y ?? 0;
        }

        RefreshPatternButtonsState();
        _logger.LogInformation(
            "Applied {Action} ({Button}, Repeat={RepeatCount}, DelayAfterMs={DelayAfterMs}) to all {Count} step(s)",
            SelectedAction,
            SelectedButton,
            StepRepeatCount,
            StepDelayAfterMs,
            ClickPatterns.Count);
    }

    private void AppendNewStep(ClickStep step)
    {
        ClickPatterns.Add(step);
        int addedIndex = ClickPatterns.Count - 1;
        if (SelectedPatternIndex != -1)
        {
            SelectedPatternIndex = -1;
        }

        CoordinateAdded?.Invoke(this, addedIndex);
        RefreshPatternButtonsState();
        _logger.LogInformation(
            "Added step #{StepNumber}: {ActionSummary} {CoordinatesSummary} (Total={Count})",
            addedIndex + 1,
            step.ActionSummary,
            step.CoordinatesSummary,
            ClickPatterns.Count);
    }

    [RelayCommand]
    private void ClearPattern()
    {
        int removedCount = ClickPatterns.Count;
        ClickPatterns.Clear();
        SelectedPatternIndex = -1;
        ActiveDialog = null;

        if (removedCount > 0)
        {
            _logger.LogInformation("Cleared step sequence ({RemovedCount} step(s) removed)", removedCount);
        }
    }

    [RelayCommand]
    private void MovePatternUp()
    {
        MovePattern(SelectedPatternIndex, SelectedPatternIndex - 1);
    }

    [RelayCommand]
    private void MovePatternDown()
    {
        MovePattern(SelectedPatternIndex, SelectedPatternIndex + 1);
    }

    [RelayCommand]
    private void RemoveSelectedPattern()
    {
        if (IsClicking || SelectedPatternIndex < 0 || SelectedPatternIndex >= ClickPatterns.Count)
        {
            return;
        }

        int removedIndex = SelectedPatternIndex;
        var removed = ClickPatterns[removedIndex];
        ClickPatterns.RemoveAt(removedIndex);

        _logger.LogInformation(
            "Removed step #{StepNumber} ({ActionSummary} {CoordinatesSummary}, Remaining={Count})",
            removedIndex + 1,
            removed.ActionSummary,
            removed.CoordinatesSummary,
            ClickPatterns.Count);

        if (ClickPatterns.Count == 0)
        {
            SelectedPatternIndex = -1;
        }
        else
        {
            int nextIndex = Math.Min(removedIndex, ClickPatterns.Count - 1);
            SelectedPatternIndex = nextIndex;
            SyncControlsFromSelectedStep(nextIndex);
        }
    }

    /// <summary>
    /// Moves a step inside <see cref="ClickPatterns"/> from <paramref name="fromIndex"/>
    /// to <paramref name="toIndex"/>. Used by both the Up/Down buttons and ListBox Drag &amp; Drop.
    /// </summary>
    public void MovePattern(int fromIndex, int toIndex)
    {
        if (IsClicking) return;
        if (fromIndex == toIndex) return;
        if (fromIndex < 0 || fromIndex >= ClickPatterns.Count) return;
        if (toIndex < 0 || toIndex >= ClickPatterns.Count) return;

        ClickPatterns.Move(fromIndex, toIndex);
        SelectedPatternIndex = toIndex;
        RefreshPatternButtonsState();
    }

    // ─── Start / Stop Commands ─────────────────────────────────────────

    [RelayCommand]
    private async Task StartAutoclick()
    {
        if (IsClicking) return;

        ClickStep[] stepsSnapshot = [.. ClickPatterns];
        var screens = _screenBoundsProvider.GetScreens();

        var preStartValidation = AutoclickerValidator.ValidatePreStart(
            stepsSnapshot,
            screens,
            _hotkeyListener.RequiresManualSetup,
            _hotkeyListener.IsHotkeyConfigured);
        if (!preStartValidation.IsValid)
        {
            HandleValidationFailure(preStartValidation);
            return;
        }

        ActiveDialog = null;
        Settings.CloseCommand.Execute(null);
        SaveCurrentSettings();

        Window? mainWindow = null;
        FullScreenCountdownOverlay? countdownOverlay = null;
        bool wasWindowVisible = false;
        WindowState savedWindowState = WindowState.Normal;
        PixelPoint? savedPosition = null;
        bool enteredClickingPhase = false;
        bool handedOffToBackgroundLoop = false;

        try
        {
            await _inputSimulator.InitializeAsync();

            var targets = new List<(int X, int Y)>(stepsSnapshot.Length * 2);
            for (int i = 0; i < stepsSnapshot.Length; i++)
            {
                var step = stepsSnapshot[i];
                if (step.HasStartCoordinate)
                {
                    targets.Add((step.X!.Value, step.Y!.Value));
                }

                if (step.Action == ClickActionKind.Drag && step.HasEndCoordinate)
                {
                    targets.Add((step.EndX!.Value, step.EndY!.Value));
                }
            }

            // Verify that all step points fall inside the shared monitor (relevant on multi-monitor Wayland)
            var targetValidation = AutoclickerValidator.ValidateSharedMonitorTargets(
                _inputSimulator.ValidateTargets(targets));
            if (!targetValidation.IsValid)
            {
                HandleValidationFailure(targetValidation);
                return;
            }

            await _hotkeyListener.StartListening();

            var settingsSnapshot = new ClickSettings(
                MinIntervalMs: MinIntervalMs,
                MaxIntervalMs: MaxIntervalMs,
                RandomizeInterval: RandomizeInterval,
                Repetitions: Repetitions,
                JitterPx: JitterPx,
                HumanMovement: HumanMovement,
                MovementSpeed: MovementSpeed);

            _clickCts?.Cancel();
            _clickCts?.Dispose();
            var cts = new CancellationTokenSource();
            _clickCts = cts;

            IsClicking = true;
            enteredClickingPhase = true;

            mainWindow = GetMainWindow();
            countdownOverlay = Settings.StartDelaySeconds > 0 && mainWindow is not null
                ? FullScreenCountdownOverlay.Create(
                    mainWindow,
                    stepsSnapshot,
                    singleMonitorTargetOnly: _hotkeyListener.RequiresManualSetup,
                    onCancelRequested: StopAutoclick,
                    logger: _logger)
                : null;

            if (mainWindow is { IsVisible: true })
            {
                wasWindowVisible = true;
                savedWindowState = mainWindow.WindowState;
                if (savedWindowState == WindowState.Normal)
                {
                    savedPosition = mainWindow.Position;
                }

                // Hide the app window so the target desktop is visible underneath the full-screen countdown
                // and targets underneath can be clicked reliably.
                mainWindow.Hide();
                await Task.Delay(WindowHideSettleDelayMs, cts.Token);
            }

            if (Settings.StartDelaySeconds > 0)
            {
                _logger.LogInformation("Countdown of {Delay}s before starting", Settings.StartDelaySeconds);
                await RunCountdownAsync(
                    Settings.StartDelaySeconds,
                    cts.Token,
                    delayAsync: CountdownDelayOverride,
                    overlay: countdownOverlay);
                await Task.Delay(WindowHideSettleDelayMs, cts.Token);
            }

            handedOffToBackgroundLoop = true;

            _logger.LogInformation(
                "Starting autoclicker: Steps={StepCount}, MinIntervalMs={MinIntervalMs}, MaxIntervalMs={MaxIntervalMs}, Randomize={RandomizeInterval}, Repetitions={Repetitions}, JitterPx={JitterPx}, HumanMovement={HumanMovement}, Speed={MovementSpeed}",
                stepsSnapshot.Length,
                settingsSnapshot.MinIntervalMs,
                settingsSnapshot.MaxIntervalMs,
                settingsSnapshot.RandomizeInterval,
                settingsSnapshot.Repetitions,
                settingsSnapshot.JitterPx,
                settingsSnapshot.HumanMovement,
                settingsSnapshot.MovementSpeed);

            _ = Task.Run(async () =>
            {
                try
                {
                    await _clickEngine.RunAsync(stepsSnapshot, settingsSnapshot, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    // Expected when the user stops the loop via button or emergency hotkey
                    _logger.LogInformation("Autoclick loop canceled");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Autoclick loop error");
                    await Dispatcher.UIThread.InvokeAsync(() =>
                        ShowError("Autoclick Loop Error", ex.Message));
                }
                finally
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                        FinishClicking(mainWindow, wasWindowVisible, savedWindowState, savedPosition));
                }
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Expected if the user cancels during the countdown or the brief hide-settle delay.
            _logger.LogInformation("Autoclick start canceled before background loop began");
        }
        catch (InputPermissionException ex)
        {
            _logger.LogWarning("Input permission not granted while starting autoclicker: {Title} - {Message}", ex.Title, ex.Message);
            ShowWarning(ex.Title, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Input initialization failed while starting autoclicker");
            ShowError("Input Initialization Failed", $"Could not start event injection. {ex.Message}");
        }
        finally
        {
            if (!handedOffToBackgroundLoop)
            {
                if (enteredClickingPhase || wasWindowVisible)
                {
                    // Restore and activate MainWindow before closing the topmost countdown overlay
                    // so the OS/compositor preserves foreground activation and taskbar visibility.
                    FinishClicking(mainWindow, wasWindowVisible, savedWindowState, savedPosition);
                }

                countdownOverlay?.Close();

                if (mainWindow is not null && wasWindowVisible)
                {
                    mainWindow.Activate();
                }
            }
            else
            {
                countdownOverlay?.Close();
            }
        }
    }

    /// <summary>
    /// Runs the full-screen countdown sequence (<c>N .. 1</c>) after the main window hides.
    /// </summary>
    internal async Task RunCountdownAsync(
        int seconds,
        CancellationToken token,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        FullScreenCountdownOverlay? overlay = null)
    {
        if (seconds <= 0)
        {
            return;
        }

        var waitAsync = delayAsync ?? Task.Delay;
        IsCountingDown = true;
        try
        {
            overlay?.Show(seconds);

            for (int remaining = seconds; remaining > 0; remaining--)
            {
                token.ThrowIfCancellationRequested();
                CountdownSeconds = remaining;
                overlay?.UpdateSeconds(remaining);
                await waitAsync(TimeSpan.FromSeconds(1), token);
            }

            overlay?.Close();
        }
        finally
        {
            IsCountingDown = false;
            CountdownSeconds = 0;
        }
    }

    [RelayCommand]
    private void StopAutoclick()
    {
        _logger.LogInformation("Stopping autoclicker");

        try
        {
            _clickCts?.Cancel();
        }
        catch (Exception ex)
        {
            // Ignore if already disposed
            _logger.LogWarning(ex, "CancellationTokenSource already disposed when stopping autoclicker");
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            IsCountingDown = false;
            CountdownSeconds = 0;
            IsClicking = false;
            _hotkeyListener.StopListening();
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                IsCountingDown = false;
                CountdownSeconds = 0;
                IsClicking = false;
                _hotkeyListener.StopListening();
            });
        }
    }

    private void FinishClicking(
        Window? mainWindow,
        bool wasWindowVisible,
        WindowState savedWindowState,
        PixelPoint? savedPosition)
    {
        FinishClickingCallCount++;
        IsCountingDown = false;
        CountdownSeconds = 0;
        IsClicking = false;
        _hotkeyListener.StopListening();

        WindowRestoreHelper.RestoreWindow(
            mainWindow,
            wasWindowVisible,
            savedWindowState,
            savedPosition);
    }

    private static Window? GetMainWindow()
    {
        return Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
    }

    // ─── Settings & Modal Dialog Commands ──────────────────────────────

    [RelayCommand]
    private void OpenSettings()
    {
        if (IsClicking) return;

        ActiveDialog = null;
        if (IsEmergencyKeyPending)
        {
            Settings.Open(SettingsTab.EmergencyKey, showVerificationRequired: true);
        }
        else
        {
            Settings.Open();
        }
    }

    [RelayCommand]
    private void OpenEmergencyKeySettings()
    {
        if (IsClicking) return;

        ActiveDialog = null;
        Settings.Open(SettingsTab.EmergencyKey, showVerificationRequired: IsEmergencyKeyPending);
    }

    private void OnHotkeyStopRequested()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            HandleHotkeyStopOnUiThread();
        }
        else
        {
            Dispatcher.UIThread.Post(HandleHotkeyStopOnUiThread);
        }
    }

    private void HandleHotkeyStopOnUiThread()
    {
        if (IsClicking)
        {
            StopAutoclick();
        }

        RefreshWaylandState();
    }

    [RelayCommand]
    private void CloseDialog()
    {
        ActiveDialog = null;
    }

    private void HandleValidationFailure(ValidationResult result)
    {
        if (result.IsValid) return;

        _logger.LogWarning("{ValidationMessage}", result.LogMessage);

        if (result.Code == ValidationErrorCode.WaylandHotkeyNotVerified)
        {
            Settings.Open(SettingsTab.EmergencyKey, showVerificationRequired: true);
            return;
        }

        ShowWarning(result.Title, result.UserMessage);
    }

    private void ShowInfo(string title, string message, string confirmText = "OK") =>
        ActiveDialog = new DialogMessage(DialogSeverity.Info, title, message, confirmText);

    private void ShowWarning(string title, string message, string confirmText = "OK") =>
        ActiveDialog = new DialogMessage(DialogSeverity.Warning, title, message, confirmText);

    private void ShowError(string title, string message, string confirmText = "OK") =>
        ActiveDialog = new DialogMessage(DialogSeverity.Error, title, message, confirmText);

    // ─── Property Change Callbacks & State Synchronization ─────────────

    partial void OnMinIntervalMsChanged(int value)
    {
        if (_isLoadingSettings) return;

        int clamped = SettingLimits.ClampIntervalMs(value);
        if (clamped != value)
        {
            OnPropertyChanged(nameof(MinIntervalMs));
            MinIntervalMs = clamped;
            return;
        }

        // Notify MinIntervalMs listeners before updating dependent MaxIntervalMs.
        OnPropertyChanged(nameof(MinIntervalMs));

        if (!RandomizeInterval || MaxIntervalMs < value)
        {
            MaxIntervalMs = value;
        }

        OnPropertyChanged(nameof(IsShortIntervalWarningVisible));
    }

    partial void OnMaxIntervalMsChanged(int value)
    {
        if (_isLoadingSettings) return;

        int clamped = SettingLimits.ClampMaxIntervalMs(value, MinIntervalMs);
        if (clamped != value)
        {
            OnPropertyChanged(nameof(MaxIntervalMs));
            MaxIntervalMs = clamped;
        }
    }

    partial void OnRandomizeIntervalChanged(bool value)
    {
        if (_isLoadingSettings) return;

        if (!value)
        {
            MaxIntervalMs = MinIntervalMs;
        }
        else if (MaxIntervalMs <= MinIntervalMs)
        {
            MaxIntervalMs = Math.Min(
                SettingLimits.MaxIntervalMs,
                MinIntervalMs + SettingLimits.DefaultRandomMaxStepMs);
        }
    }

    partial void OnSelectedActionChanged(ClickActionKind value)
    {
        if (!_isSyncingStepSelection && value == ClickActionKind.Drag && SelectedButton != MouseButtonKind.Left)
        {
            _isSyncingStepSelection = true;
            try
            {
                SelectedButton = MouseButtonKind.Left;
            }
            finally
            {
                _isSyncingStepSelection = false;
            }
        }

        NotifyComputedActionProperties();
        ApplyLiveEditToSelectedStep();
    }

    partial void OnSelectedButtonChanged(MouseButtonKind value)
    {
        if (_isLoadingSettings || _isSyncingStepSelection) return;
        ApplyLiveEditToSelectedStep();
    }

    partial void OnHoldMsChanged(int value)
    {
        if (_isLoadingSettings) return;

        int clamped = SettingLimits.ClampHoldMs(value);
        if (clamped != value)
        {
            OnPropertyChanged(nameof(HoldMs));
            HoldMs = clamped;
            return;
        }

        if (!_isSyncingStepSelection)
        {
            ApplyLiveEditToSelectedStep();
        }
    }

    partial void OnStepRepeatCountChanged(int value)
    {
        if (_isLoadingSettings) return;

        int clamped = SettingLimits.ClampStepRepeatCount(value);
        if (clamped != value)
        {
            OnPropertyChanged(nameof(StepRepeatCount));
            StepRepeatCount = clamped;
            return;
        }

        if (!_isSyncingStepSelection)
        {
            ApplyLiveEditToSelectedStep();
        }
    }

    partial void OnStepDelayAfterMsChanged(int value)
    {
        if (_isLoadingSettings) return;

        int clamped = SettingLimits.ClampStepDelayAfterMs(value);
        if (clamped != value)
        {
            OnPropertyChanged(nameof(StepDelayAfterMs));
            StepDelayAfterMs = clamped;
            return;
        }

        if (!_isSyncingStepSelection)
        {
            ApplyLiveEditToSelectedStep();
        }
    }

    partial void OnHumanMovementChanged(bool value)
    {
        OnPropertyChanged(nameof(IsShortIntervalWarningVisible));
    }

    partial void OnSelectedPatternIndexChanged(int value)
    {
        if (_isUpdatingSelectedStep)
        {
            return;
        }

        if (value >= 0 && value < ClickPatterns.Count)
        {
            SyncControlsFromSelectedStep(value);
        }

        RefreshPatternButtonsState();
    }

    partial void OnIsClickingChanged(bool value)
    {
        UpdateCanStart();
        RefreshPatternButtonsState();
        OnPropertyChanged(nameof(CanSelectMouseButton));
    }

    private void SyncControlsFromSelectedStep(int index)
    {
        if (index < 0 || index >= ClickPatterns.Count)
        {
            return;
        }

        var step = ClickPatterns[index];
        _isSyncingStepSelection = true;
        try
        {
            SelectedAction = step.Action;
            SelectedButton = step.EffectiveButton;
            HoldMs = step.EffectiveHoldMs;
            StepRepeatCount = step.EffectiveRepeatCount;
            StepDelayAfterMs = step.EffectiveDelayAfterMs;

            if (step.Action != ClickActionKind.Drag)
            {
                ManualX = step.X ?? 0;
                ManualY = step.Y ?? 0;
            }
        }
        finally
        {
            _isSyncingStepSelection = false;
        }

        NotifyComputedActionProperties();
    }

    private void ApplyLiveEditToSelectedStep()
    {
        if (_isLoadingSettings || _isSyncingStepSelection || _isUpdatingSelectedStep || !IsEditingStep)
        {
            return;
        }

        int index = SelectedPatternIndex;
        ClickStep current = ClickPatterns[index];

        bool geometryChanged = (current.Action == ClickActionKind.Drag) != (SelectedAction == ClickActionKind.Drag);
        int? x = geometryChanged ? null : current.X;
        int? y = geometryChanged ? null : current.Y;
        int? endX = geometryChanged || SelectedAction != ClickActionKind.Drag ? null : current.EndX;
        int? endY = geometryChanged || SelectedAction != ClickActionKind.Drag ? null : current.EndY;

        if (geometryChanged)
        {
            ManualX = 0;
            ManualY = 0;
        }

        MouseButtonKind effectiveButton = SelectedAction == ClickActionKind.Drag
            ? MouseButtonKind.Left
            : SelectedButton;

        var updated = new ClickStep(
            X: x,
            Y: y,
            Action: SelectedAction,
            Button: effectiveButton,
            EndX: endX,
            EndY: endY,
            HoldMs: HoldMs,
            RepeatCount: StepRepeatCount,
            DelayAfterMs: StepDelayAfterMs);

        if (updated != current)
        {
            ReplaceStepPreservingSelection(index, updated);
        }
    }

    private void ReplaceStepPreservingSelection(int index, ClickStep updatedStep)
    {
        bool restoreSelection = SelectedPatternIndex == index;
        _isUpdatingSelectedStep = true;
        try
        {
            ClickPatterns[index] = updatedStep;
            if (restoreSelection && SelectedPatternIndex != index)
            {
                SelectedPatternIndex = index;
            }
        }
        finally
        {
            _isUpdatingSelectedStep = false;
        }

        if (restoreSelection)
        {
            OnPropertyChanged(nameof(SelectedPatternIndex));
        }

        RefreshPatternButtonsState();
    }

    private void RefreshPatternButtonsState()
    {
        OnPropertyChanged(nameof(HasSteps));
        OnPropertyChanged(nameof(SequenceCountText));
        OnPropertyChanged(nameof(CanClearSteps));
        OnPropertyChanged(nameof(CanMovePatternUp));
        OnPropertyChanged(nameof(CanMovePatternDown));
        OnPropertyChanged(nameof(CanRemoveSelectedPattern));
        OnPropertyChanged(nameof(IsEditingStep));
        OnPropertyChanged(nameof(EditingStepHeaderText));
        OnPropertyChanged(nameof(RecaptureButtonText));
        OnPropertyChanged(nameof(ManualSubmitButtonText));
        OnPropertyChanged(nameof(ManualSubmitToolTip));
        OnPropertyChanged(nameof(CanRecaptureSelectedStep));
        OnPropertyChanged(nameof(CanApplyToAllSteps));
    }

    /// <summary>Updates CanStartAutoclick based on current state.</summary>
    private void UpdateCanStart()
    {
        // On Win32/X11: RequiresManualSetup=false -> always allowed (just !IsClicking)
        // On Wayland: also requires IsHotkeyConfigured
        CanStartAutoclick = !IsClicking && (!_hotkeyListener.RequiresManualSetup || _hotkeyListener.IsHotkeyConfigured);
    }

    /// <summary>Refreshes all Wayland-related UI bindings after state changes.</summary>
    private void RefreshWaylandState()
    {
        OnPropertyChanged(nameof(RequiresManualSetup));
        OnPropertyChanged(nameof(IsHotkeyReady));
        OnPropertyChanged(nameof(IsEmergencyKeyPending));
        OnPropertyChanged(nameof(IsWaylandEmergencyKeyReady));
        OnPropertyChanged(nameof(StartDisabledReason));
        Settings.RefreshHotkeyState();
        UpdateCanStart();
    }
}
