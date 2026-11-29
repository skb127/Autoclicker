using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autoclicker.Core;
using Autoclicker.Services;
using Xunit;

namespace Autoclicker.Tests;

public sealed class ClickEngineTests
{
    [Fact]
    public async Task RunAsync_MixedSequence_ExecutesAllOperationsInOrderAcrossRepetitions()
    {
        // Arrange
        var simulator = new RecordingInputSimulator();
        var engine = new ClickEngine(simulator, new Random(42));

        ClickStep[] steps =
        [
            new ClickStep(100, 100, ClickActionKind.Click, MouseButtonKind.Right, RepeatCount: 1),
            new ClickStep(200, 200, ClickActionKind.DoubleClick, MouseButtonKind.Left, RepeatCount: 1),
            new ClickStep(300, 300, ClickActionKind.Click, MouseButtonKind.Left, RepeatCount: 2),
            new ClickStep(400, 400, ClickActionKind.Drag, MouseButtonKind.Left, EndX: 520, EndY: 460, RepeatCount: 1)
        ];

        var settings = new ClickSettings(
            MinIntervalMs: 1,
            MaxIntervalMs: 1,
            RandomizeInterval: false,
            Repetitions: 2,
            JitterPx: 0,
            HumanMovement: false,
            MovementSpeed: MovementSpeedKind.Fast);

        // Act
        await engine.RunAsync(steps, settings, CancellationToken.None);

        // Assert - Verify 2 full cycles of the exact mixed sequence without drag intermediate moves noise
        var actionsPerCycle = CollapseDragMoves(simulator.Events);

        List<string> expectedSingleCycle =
        [
            "Move(100,100)",
            "Down(Right)",
            "Up(Right)",
            "Move(200,200)",
            "Down(Left)",
            "Up(Left)",
            "Down(Left)",
            "Up(Left)",
            "Move(300,300)",
            "Down(Left)",
            "Up(Left)",
            "Move(300,300)",
            "Down(Left)",
            "Up(Left)",
            "Move(400,400)",
            "Down(Left)",
            "DragMoveEnd(520,460)",
            "Up(Left)"
        ];

        var expectedTwoCycles = expectedSingleCycle.Concat(expectedSingleCycle).ToList();
        Assert.Equal(expectedTwoCycles, actionsPerCycle);
    }

    [Fact]
    public async Task RunAsync_HybridTiming_WaitsFullDelayAfterWhenSet_AndUsesStartToStartWhenZero()
    {
        // Arrange - Case A: DelayAfterMs = 0 with HoldMs (100ms) > MinIntervalMs (40ms) -> start-to-start deadline already passed
        var startToStartSim = new RecordingInputSimulator();
        var startToStartEngine = new ClickEngine(startToStartSim, new Random(1));
        ClickStep[] startToStartSteps =
        [
            new ClickStep(100, 100, ClickActionKind.Hold, MouseButtonKind.Left, HoldMs: 100, DelayAfterMs: 0),
            new ClickStep(200, 200, ClickActionKind.Click, MouseButtonKind.Left)
        ];
        var fastSettings = new ClickSettings(
            MinIntervalMs: 40,
            MaxIntervalMs: 40,
            RandomizeInterval: false,
            Repetitions: 1,
            JitterPx: 0,
            HumanMovement: false,
            MovementSpeed: MovementSpeedKind.Fast);

        // Arrange - Case B: DelayAfterMs = 120 with same HoldMs (100ms) -> waits full 120ms AFTER button release
        var postDelaySim = new RecordingInputSimulator();
        var postDelayEngine = new ClickEngine(postDelaySim, new Random(1));
        ClickStep[] postDelaySteps =
        [
            new ClickStep(100, 100, ClickActionKind.Hold, MouseButtonKind.Left, HoldMs: 100, DelayAfterMs: 120),
            new ClickStep(200, 200, ClickActionKind.Click, MouseButtonKind.Left)
        ];

        // Act
        await startToStartEngine.RunAsync(startToStartSteps, fastSettings, CancellationToken.None);
        await postDelayEngine.RunAsync(postDelaySteps, fastSettings, CancellationToken.None);

        // Assert
        double startToStartPostReleaseGapMs = MeasureGapBetweenStep1ReleaseAndStep2MoveMs(startToStartSim);
        double explicitDelayPostReleaseGapMs = MeasureGapBetweenStep1ReleaseAndStep2MoveMs(postDelaySim);

        Assert.True(
            startToStartPostReleaseGapMs < 40.0,
            $"Expected start-to-start gap < 40 ms when HoldMs exceeded interval, got {startToStartPostReleaseGapMs:F1} ms");
        Assert.True(
            explicitDelayPostReleaseGapMs >= 105.0,
            $"Expected post-action DelayAfterMs >= 105 ms after release, got {explicitDelayPostReleaseGapMs:F1} ms");
    }

    [Fact]
    public async Task RunAsync_WhenCancelledMidHoldOrMidDrag_AlwaysReleasesPressedButton()
    {
        // Arrange - Cancel mid-Hold (Right button)
        using var holdCts = new CancellationTokenSource();
        var holdSim = new RecordingInputSimulator
        {
            OnButtonChanged = (button, isDown) =>
            {
                if (button == MouseButtonKind.Right && isDown)
                {
                    holdCts.Cancel();
                }
            }
        };
        var holdEngine = new ClickEngine(holdSim, new Random(7));
        ClickStep[] holdSteps = [new ClickStep(100, 100, ClickActionKind.Hold, MouseButtonKind.Right, HoldMs: 5000)];
        var settings = new ClickSettings(
            MinIntervalMs: 10,
            MaxIntervalMs: 10,
            RandomizeInterval: false,
            Repetitions: 1,
            JitterPx: 0,
            HumanMovement: false,
            MovementSpeed: MovementSpeedKind.Fast);

        // Arrange - Cancel mid-Drag (Left button)
        using var dragCts = new CancellationTokenSource();
        bool leftPressedInDrag = false;
        var dragSim = new RecordingInputSimulator
        {
            OnButtonChanged = (button, isDown) =>
            {
                if (button == MouseButtonKind.Left && isDown)
                {
                    leftPressedInDrag = true;
                }
            },
            OnMoved = (_, _) =>
            {
                if (leftPressedInDrag)
                {
                    dragCts.Cancel();
                }
            }
        };
        var dragEngine = new ClickEngine(dragSim, new Random(7));
        ClickStep[] dragSteps =
        [
            new ClickStep(100, 100, ClickActionKind.Drag, MouseButtonKind.Left, EndX: 400, EndY: 400)
        ];

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            holdEngine.RunAsync(holdSteps, settings, holdCts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            dragEngine.RunAsync(dragSteps, settings, dragCts.Token));

        // Assert - Both buttons received matching Up(false) releases in finally blocks
        Assert.Contains(holdSim.Events, e => e.Label == "Down(Right)");
        Assert.Equal("Up(Right)", holdSim.Events[^1].Label);

        Assert.Contains(dragSim.Events, e => e.Label == "Down(Left)");
        Assert.Equal("Up(Left)", dragSim.Events[^1].Label);
    }

    private static double MeasureGapBetweenStep1ReleaseAndStep2MoveMs(RecordingInputSimulator sim)
    {
        var releaseEvent = sim.Events.First(e => e.Label == "Up(Left)");
        int releaseIndex = sim.Events.IndexOf(releaseEvent);
        var nextMoveEvent = sim.Events.Skip(releaseIndex + 1).First(e => e.Label.StartsWith("Move(", StringComparison.Ordinal));
        return (nextMoveEvent.Ticks - releaseEvent.Ticks) * 1000.0 / Stopwatch.Frequency;
    }

    private static List<string> CollapseDragMoves(List<RecordedEvent> events)
    {
        var result = new List<string>(events.Count);
        bool isLeftHeld = false;
        string? lastDragMove = null;

        foreach (var ev in events)
        {
            if (ev.Label == "Down(Left)")
            {
                isLeftHeld = true;
                lastDragMove = null;
                result.Add(ev.Label);
            }
            else if (ev.Label == "Up(Left)")
            {
                if (lastDragMove is not null)
                {
                    result.Add(lastDragMove.Replace("Move(", "DragMoveEnd(", StringComparison.Ordinal));
                    lastDragMove = null;
                }

                isLeftHeld = false;
                result.Add(ev.Label);
            }
            else if (isLeftHeld && ev.Label.StartsWith("Move(", StringComparison.Ordinal))
            {
                lastDragMove = ev.Label;
            }
            else
            {
                result.Add(ev.Label);
            }
        }

        return result;
    }

    private readonly record struct RecordedEvent(string Label, long Ticks);

    private sealed class RecordingInputSimulator : IInputSimulator
    {
        public List<RecordedEvent> Events { get; } = [];
        public Action<MouseButtonKind, bool>? OnButtonChanged { get; init; }
        public Action<int, int>? OnMoved { get; init; }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task MoveToAsync(int x, int y)
        {
            Events.Add(new RecordedEvent($"Move({x},{y})", Stopwatch.GetTimestamp()));
            OnMoved?.Invoke(x, y);
            return Task.CompletedTask;
        }

        public Task ButtonAsync(MouseButtonKind button, bool isDown)
        {
            string label = isDown ? $"Down({button})" : $"Up({button})";
            Events.Add(new RecordedEvent(label, Stopwatch.GetTimestamp()));
            OnButtonChanged?.Invoke(button, isDown);
            return Task.CompletedTask;
        }

        public bool TryGetCursorPosition(out int x, out int y)
        {
            x = 0;
            y = 0;
            return false;
        }
    }
}
