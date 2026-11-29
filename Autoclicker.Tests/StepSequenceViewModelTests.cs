using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Autoclicker.Core;
using Autoclicker.Services;
using Autoclicker.ViewModels;
using Xunit;

namespace Autoclicker.Tests;

public sealed class StepSequenceViewModelTests
{
    [Fact]
    public async Task ChainingSteps_DoesNotAutoSelect_AndNeverOverwritesPreviousSteps()
    {
        // Arrange
        var picker = new QueueCoordinatePicker();
        picker.PointResults.Enqueue((100, 100));
        picker.PointResults.Enqueue((200, 200));
        picker.PointResults.Enqueue((300, 300));
        picker.DragResults.Enqueue(((400, 400), (600, 500)));

        var vm = CreateViewModel(picker: picker);

        // Act - Step 1: Right Click
        vm.SelectedButton = MouseButtonKind.Right;
        vm.SelectedAction = ClickActionKind.Click;
        vm.StepRepeatCount = 1;
        await vm.CaptureCoordinateCommand.ExecuteAsync(null);

        // Act - Step 2: Left DoubleClick
        vm.SelectedButton = MouseButtonKind.Left;
        vm.SelectedAction = ClickActionKind.DoubleClick;
        await vm.CaptureCoordinateCommand.ExecuteAsync(null);

        // Act - Step 3: Left Click x2 with post-step delay
        vm.SelectedAction = ClickActionKind.Click;
        vm.StepRepeatCount = 2;
        vm.StepDelayAfterMs = 250;
        await vm.CaptureCoordinateCommand.ExecuteAsync(null);

        // Act - Step 4: Drag
        vm.SelectedAction = ClickActionKind.Drag;
        vm.StepRepeatCount = 1;
        vm.StepDelayAfterMs = 0;
        await vm.CaptureCoordinateCommand.ExecuteAsync(null);

        // Assert - Selection stayed at -1 and all 4 steps preserved their own settings
        Assert.Equal(-1, vm.SelectedPatternIndex);
        Assert.False(vm.IsEditingStep);
        Assert.Equal(4, vm.ClickPatterns.Count);

        Assert.Equal(new ClickStep(100, 100, ClickActionKind.Click, MouseButtonKind.Right, RepeatCount: 1, DelayAfterMs: 0), vm.ClickPatterns[0]);
        Assert.Equal(new ClickStep(200, 200, ClickActionKind.DoubleClick, MouseButtonKind.Left, RepeatCount: 1, DelayAfterMs: 0), vm.ClickPatterns[1]);
        Assert.Equal(new ClickStep(300, 300, ClickActionKind.Click, MouseButtonKind.Left, RepeatCount: 2, DelayAfterMs: 250), vm.ClickPatterns[2]);
        Assert.Equal(new ClickStep(400, 400, ClickActionKind.Drag, MouseButtonKind.Left, EndX: 600, EndY: 500, RepeatCount: 1, DelayAfterMs: 0), vm.ClickPatterns[3]);
    }

    [Fact]
    public async Task EditingStep_PreservesCoordsAmongSinglePointActions_ResetsBothWhenSwitchingToDrag_AndRecaptures()
    {
        // Arrange
        var picker = new QueueCoordinatePicker();
        picker.DragResults.Enqueue(((50, 60), (350, 260)));

        var initialStep = new ClickStep(120, 240, ClickActionKind.Click, MouseButtonKind.Right);
        var vm = CreateViewModel(
            picker: picker,
            initialSettings: new AppSettings(Steps: [initialStep]),
            requiresWaylandHotkey: false);

        // Act 1 - Select step 0 and switch Click -> DoubleClick (same 1-point geometry)
        vm.SelectedPatternIndex = 0;
        Assert.True(vm.IsEditingStep);
        Assert.Equal("Editing Step #1", vm.EditingStepHeaderText);
        Assert.Equal("Set Coords", vm.ManualSubmitButtonText);
        Assert.Equal(120, vm.ManualX);
        Assert.Equal(240, vm.ManualY);

        vm.SelectedAction = ClickActionKind.DoubleClick;

        // Assert 1 - Coordinates preserved
        Assert.Equal(0, vm.SelectedPatternIndex);
        Assert.Equal(120, vm.ClickPatterns[0].X);
        Assert.Equal(240, vm.ClickPatterns[0].Y);

        // Act 2 - Switch DoubleClick -> Drag (geometry changed: reset origin and destination)
        vm.SelectedAction = ClickActionKind.Drag;

        // Assert 2 - Both origin and destination reset, manual entry hidden, Start blocked
        Assert.Equal(0, vm.SelectedPatternIndex);
        Assert.False(vm.IsManualCoordinateEntryVisible);
        Assert.Null(vm.ClickPatterns[0].X);
        Assert.Null(vm.ClickPatterns[0].Y);
        Assert.Null(vm.ClickPatterns[0].EndX);
        Assert.Null(vm.ClickPatterns[0].EndY);
        Assert.False(vm.ClickPatterns[0].HasCompleteCoordinates);
        Assert.Equal(0, vm.ManualX);
        Assert.Equal(0, vm.ManualY);

        await vm.StartAutoclickCommand.ExecuteAsync(null);
        Assert.False(vm.IsClicking);
        Assert.NotNull(vm.ActiveDialog);
        Assert.Equal("Incomplete Step Coordinates", vm.ActiveDialog!.Title);

        // Act 3 - Re-capture Drag coordinates in-place, then finish editing
        await vm.RecaptureSelectedStepCommand.ExecuteAsync(null);
        vm.DeselectStepCommand.Execute(null);

        // Assert 3 - Coordinates populated, selection cleared
        Assert.Equal(-1, vm.SelectedPatternIndex);
        Assert.False(vm.IsEditingStep);
        Assert.Equal(50, vm.ClickPatterns[0].X);
        Assert.Equal(60, vm.ClickPatterns[0].Y);
        Assert.Equal(350, vm.ClickPatterns[0].EndX);
        Assert.Equal(260, vm.ClickPatterns[0].EndY);
    }

    [Fact]
    public void SubmitManualCoordinates_AddsWhenUnselected_UpdatesWhenEditing_AndIgnoresWhenDragSelected()
    {
        // Arrange
        var screens = new List<ScreenArea> { new("DP-1", 0, 0, 1920, 1080) };
        var vm = CreateViewModel(screens: screens);

        // Act 1 - Add manual step while unselected (Add Step)
        Assert.Equal("New Step", vm.EditingStepHeaderText);
        Assert.Equal("Add Step", vm.ManualSubmitButtonText);
        vm.SelectedButton = MouseButtonKind.Middle;
        vm.ManualX = 500;
        vm.ManualY = 300;
        vm.SubmitManualCoordinatesCommand.Execute(null);

        // Assert 1 - Added at index 0 and selection remains -1
        Assert.Single(vm.ClickPatterns);
        Assert.True(vm.HasSteps);
        Assert.Equal("1 step", vm.SequenceCountText);
        Assert.Equal(-1, vm.SelectedPatternIndex);
        Assert.Equal(new ClickStep(500, 300, ClickActionKind.Click, MouseButtonKind.Middle), vm.ClickPatterns[0]);

        // Act 2 - Select step 0 and update coordinates via Set Coords
        vm.SelectedPatternIndex = 0;
        Assert.Equal("Set Coords", vm.ManualSubmitButtonText);
        vm.ManualX = 505;
        vm.ManualY = 310;
        vm.SubmitManualCoordinatesCommand.Execute(null);

        // Assert 2 - Updated in place without adding a duplicate row
        Assert.Single(vm.ClickPatterns);
        Assert.Equal(0, vm.SelectedPatternIndex);
        Assert.Equal(505, vm.ClickPatterns[0].X);
        Assert.Equal(310, vm.ClickPatterns[0].Y);

        // Act 3 - Switch to Drag (where manual entry is hidden/disallowed) and call SubmitManualCoordinates
        vm.DeselectStepCommand.Execute(null);
        vm.SelectedAction = ClickActionKind.Drag;
        vm.ManualX = 999;
        vm.ManualY = 999;
        vm.SubmitManualCoordinatesCommand.Execute(null);

        // Assert 3 - No drag step created from manual boxes
        Assert.Single(vm.ClickPatterns);
    }

    [Fact]
    public async Task WaylandMultiMonitor_RejectsCrossMonitorStepOrDragWithWarningDialog()
    {
        // Arrange
        var screens = new List<ScreenArea>
        {
            new("DP-1", 0, 0, 1920, 1080),
            new("HDMI-1", 1920, 0, 1920, 1080)
        };
        var picker = new QueueCoordinatePicker();
        picker.PointResults.Enqueue((2200, 400)); // HDMI-1 while existing step is on DP-1
        picker.DragResults.Enqueue(((500, 500), (2400, 500))); // Cross-monitor drag DP-1 -> HDMI-1

        var vm = CreateViewModel(
            picker: picker,
            screens: screens,
            initialSettings: new AppSettings(Steps: [new ClickStep(400, 400)]),
            requiresWaylandHotkey: true);

        // Act 1 - Capture point on second monitor
        await vm.CaptureCoordinateCommand.ExecuteAsync(null);

        // Assert 1 - Rejected and warning shown
        Assert.Single(vm.ClickPatterns);
        Assert.NotNull(vm.ActiveDialog);
        Assert.Equal("Multiple Monitors Not Supported on Wayland", vm.ActiveDialog!.Title);

        // Act 2 - Capture cross-monitor Drag
        vm.SelectedAction = ClickActionKind.Drag;
        await vm.CaptureCoordinateCommand.ExecuteAsync(null);

        // Assert 2 - Rejected with cross-monitor drag warning
        Assert.Single(vm.ClickPatterns);
        Assert.NotNull(vm.ActiveDialog);
        Assert.Equal("Cross-Monitor Drag Not Supported on Wayland", vm.ActiveDialog!.Title);
    }

    [Fact]
    public void Startup_WhenSavedSettingsHadDragAction_AlwaysResetsStepBuilderToLeftClickAndPreservesSteps()
    {
        // Arrange
        var savedDragStep = new ClickStep(1564, 670, ClickActionKind.Drag, MouseButtonKind.Left, EndX: 2129, EndY: 681);
        var savedSettings = new AppSettings(
            MinIntervalMs: 1500,
            MaxIntervalMs: 2000,
            RandomizeInterval: true,
            Action: ClickActionKind.Drag,
            Button: MouseButtonKind.Left,
            StepRepeatCount: 5,
            StepDelayAfterMs: 400,
            JitterPx: 3,
            HumanMovement: true,
            Steps: [savedDragStep]);

        // Act
        var vm = CreateViewModel(initialSettings: savedSettings);

        // Assert - Builder starts ready in Left · Click with manual entry visible, while saved sequence & globals stay intact
        Assert.Equal(ClickActionKind.Click, vm.SelectedAction);
        Assert.Equal(MouseButtonKind.Left, vm.SelectedButton);
        Assert.Equal(1, vm.StepRepeatCount);
        Assert.Equal(0, vm.StepDelayAfterMs);
        Assert.True(vm.CanSelectMouseButton);
        Assert.True(vm.IsManualCoordinateEntryVisible);
        Assert.Equal("Capture Step Coordinate", vm.CaptureButtonText);

        Assert.Equal(1500, vm.MinIntervalMs);
        Assert.Equal(2000, vm.MaxIntervalMs);
        Assert.True(vm.RandomizeInterval);
        Assert.Equal(3, vm.JitterPx);
        Assert.True(vm.HumanMovement);
        Assert.Single(vm.ClickPatterns);
        Assert.Equal(savedDragStep, vm.ClickPatterns[0]);
    }

    [Fact]
    public void ApplyToAllSteps_UpdatesSinglePointSteps_AndResetsDragCoordinates()
    {
        // Arrange
        ClickStep[] initialSteps =
        [
            new ClickStep(100, 100, ClickActionKind.Click, MouseButtonKind.Left),
            new ClickStep(200, 200, ClickActionKind.Drag, MouseButtonKind.Left, EndX: 400, EndY: 400)
        ];
        var vm = CreateViewModel(initialSettings: new AppSettings(Steps: initialSteps));

        // Act
        vm.SelectedAction = ClickActionKind.Hold;
        vm.SelectedButton = MouseButtonKind.Right;
        vm.HoldMs = 450;
        vm.StepRepeatCount = 3;
        vm.StepDelayAfterMs = 150;
        vm.ApplyToAllStepsCommand.Execute(null);

        // Assert
        Assert.Equal(2, vm.ClickPatterns.Count);
        Assert.Equal(
            new ClickStep(100, 100, ClickActionKind.Hold, MouseButtonKind.Right, null, null, 450, 3, 150),
            vm.ClickPatterns[0]);
        Assert.Equal(
            new ClickStep(null, null, ClickActionKind.Hold, MouseButtonKind.Right, null, null, 450, 3, 150),
            vm.ClickPatterns[1]);
    }

    [Fact]
    public async Task StartAutoclick_WhenInputSimulatorThrowsInputPermissionException_ShowsWarningDialogWithFriendlyMessage()
    {
        // Arrange
        var simulator = new ThrowingPermissionSimulator(
            "Permission Required",
            "Screen sharing and pointer control permission was canceled or denied.");
        var vm = new MainViewModel(
            simulator,
            new QueueCoordinatePicker(),
            new StubHotkeyListener(requiresManualSetup: true),
            new InMemorySettingsStore(new AppSettings(Steps: [new ClickStep(100, 100)])),
            new StubScreenBoundsProvider([]));

        // Act
        await vm.StartAutoclickCommand.ExecuteAsync(null);

        // Assert
        Assert.False(vm.IsClicking);
        Assert.NotNull(vm.ActiveDialog);
        Assert.Equal(DialogSeverity.Warning, vm.ActiveDialog!.Severity);
        Assert.Equal("Permission Required", vm.ActiveDialog.Title);
        Assert.Contains("canceled or denied", vm.ActiveDialog.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static MainViewModel CreateViewModel(
        QueueCoordinatePicker? picker = null,
        IReadOnlyList<ScreenArea>? screens = null,
        AppSettings? initialSettings = null,
        bool requiresWaylandHotkey = false)
    {
        return new MainViewModel(
            new NoOpInputSimulator(),
            picker ?? new QueueCoordinatePicker(),
            new StubHotkeyListener(requiresWaylandHotkey),
            new InMemorySettingsStore(initialSettings ?? new AppSettings()),
            new StubScreenBoundsProvider(screens ?? []));
    }

    private sealed class QueueCoordinatePicker : ICoordinatePicker
    {
        public Queue<(int X, int Y)?> PointResults { get; } = new();
        public Queue<((int StartX, int StartY) Start, (int EndX, int EndY) End)?> DragResults { get; } = new();

        public Task<(int X, int Y)?> PickCoordinateAsync() =>
            Task.FromResult(PointResults.Count > 0 ? PointResults.Dequeue() : null);

        public Task<((int StartX, int StartY) Start, (int EndX, int EndY) End)?> PickDragCoordinatesAsync() =>
            Task.FromResult(DragResults.Count > 0 ? DragResults.Dequeue() : null);
    }

    private sealed class StubHotkeyListener(bool requiresManualSetup) : IHotkeyListener
    {
        public event Action? OnStopRequested
        {
            add { }
            remove { }
        }

        public bool RequiresManualSetup => requiresManualSetup;
        public bool IsHotkeyConfigured => true;

        public Task StartListening() => Task.CompletedTask;
        public void StopListening() { }
    }

    private sealed class InMemorySettingsStore(AppSettings initial) : ISettingsStore
    {
        private AppSettings _current = initial;
        public AppSettings Load() => _current;
        public void Save(AppSettings settings) => _current = settings;
    }

    private sealed class StubScreenBoundsProvider(IReadOnlyList<ScreenArea> screens) : IScreenBoundsProvider
    {
        public IReadOnlyList<ScreenArea> GetScreens() => screens;
    }

    private sealed class NoOpInputSimulator : IInputSimulator
    {
        public Task InitializeAsync() => Task.CompletedTask;
        public Task MoveToAsync(int x, int y) => Task.CompletedTask;
        public Task ButtonAsync(MouseButtonKind button, bool isDown) => Task.CompletedTask;

        public bool TryGetCursorPosition(out int x, out int y)
        {
            x = 0;
            y = 0;
            return false;
        }
    }

    private sealed class ThrowingPermissionSimulator(string title, string message) : IInputSimulator
    {
        public Task InitializeAsync() => Task.FromException(new InputPermissionException(title, message));
        public Task MoveToAsync(int x, int y) => Task.CompletedTask;
        public Task ButtonAsync(MouseButtonKind button, bool isDown) => Task.CompletedTask;

        public bool TryGetCursorPosition(out int x, out int y)
        {
            x = 0;
            y = 0;
            return false;
        }
    }
}
