using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Autoclicker.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Autoclicker.Core;

/// <summary>
/// Executes mixed mouse action steps (movement, jitter, click, double-click, hold, and drag)
/// with per-step repeat counts and hybrid timing: global start-to-start cadence when
/// <see cref="ClickStep.DelayAfterMs"/> is 0, or a full post-action delay when greater than 0.
/// </summary>
public sealed partial class ClickEngine
{
    // Short pauses (in ms) after pressing and before releasing during a drag so the target
    // application and window manager reliably register the grab and drop events.
    private const int DragGrabSettleMs = 35;
    private const int DragDropSettleMs = 35;

    // Default number of interpolated steps and total duration when dragging with WindMouse disabled,
    // ensuring the OS drag distance/time threshold is always crossed.
    private const int LinearDragSteps = 14;
    private const double LinearDragDurationMs = 110.0;

    private readonly IInputSimulator _simulator;
    private readonly Random _rng;
    private readonly ILogger<ClickEngine> _logger;

    public ClickEngine(
        IInputSimulator simulator,
        Random? rng = null,
        ILogger<ClickEngine>? logger = null)
    {
        _simulator = simulator;
        _rng = rng ?? Random.Shared;
        _logger = logger ?? NullLogger<ClickEngine>.Instance;
    }

    /// <summary>
    /// Runs the autoclicker step loop until <paramref name="ct"/> is cancelled or
    /// the configured number of global repetitions is reached.
    /// <para>
    /// When a step's <see cref="ClickStep.EffectiveDelayAfterMs"/> is 0, timing uses the global
    /// <b>start-to-start</b> interval. When greater than 0, the engine waits that exact duration
    /// <b>after</b> completing the step (post-action / end-to-start).
    /// </para>
    /// </summary>
    public async Task RunAsync(
        ClickStep[] steps,
        ClickSettings settings,
        CancellationToken ct)
    {
        if (steps.Length == 0) return;

        LogLoopStarted(_logger, steps.Length, settings.Repetitions);

        var intervalProvider = new IntervalProvider(
            settings.EffectiveMinIntervalMs,
            settings.EffectiveMaxIntervalMs,
            settings.Distribution,
            _rng);

        int completedRepeats = 0;

        while (!ct.IsCancellationRequested)
        {
            for (int i = 0; i < steps.Length; i++)
            {
                ClickStep step = steps[i];
                if (!step.HasCompleteCoordinates)
                {
                    continue;
                }

                int repeatCount = step.EffectiveRepeatCount;
                for (int r = 0; r < repeatCount; r++)
                {
                    ct.ThrowIfCancellationRequested();

                    long actionStartTicks = Stopwatch.GetTimestamp();
                    int delayAfterMs = step.EffectiveDelayAfterMs;
                    long nextDeadlineTicks = delayAfterMs == 0
                        ? actionStartTicks + PreciseWait.MsToTicks(intervalProvider.NextIntervalMs())
                        : 0;

                    if (step.Action == ClickActionKind.Drag)
                    {
                        await ExecuteDragStepAsync(step, settings, ct);
                    }
                    else
                    {
                        await ExecutePointStepAsync(step, settings, ct);
                    }

                    if (delayAfterMs > 0)
                    {
                        PreciseWait.ForMs(delayAfterMs, ct);
                    }
                    else
                    {
                        // Wait until the start-to-start deadline (if the action already exceeded it, Until returns immediately)
                        PreciseWait.Until(nextDeadlineTicks, ct);
                    }
                }
            }

            completedRepeats++;
            if (settings.Repetitions > 0 && completedRepeats >= settings.Repetitions)
            {
                break;
            }
        }

        LogLoopCompleted(_logger, completedRepeats);
    }

    private async Task ExecutePointStepAsync(
        ClickStep step,
        ClickSettings settings,
        CancellationToken ct)
    {
        // 1. Apply optional coordinate jitter (+/- JitterPx)
        var (targetX, targetY) = ApplyJitter(step.X!.Value, step.Y!.Value, settings.JitterPx);
        MouseButtonKind button = step.EffectiveButton;

        LogPointAction(_logger, step.Action, button, targetX, targetY);

        // 2. Move cursor to target (human trajectory if enabled and starting position is known, otherwise direct jump)
        await MoveCursorAsync(targetX, targetY, settings, ct);

        // 3. Execute button action (Click, DoubleClick, or Hold)
        switch (step.Action)
        {
            case ClickActionKind.Click:
                await PressAndReleaseAsync(button, holdMs: 0, ct);
                break;

            case ClickActionKind.DoubleClick:
                await PressAndReleaseAsync(button, holdMs: 0, ct);
                // Natural inter-click gap (40..75 ms), well below OS double-click threshold (~500 ms)
                int gapMs = _rng.Next(40, 76);
                PreciseWait.ForMs(gapMs, ct);
                await PressAndReleaseAsync(button, holdMs: 0, ct);
                break;

            case ClickActionKind.Hold:
                await PressAndReleaseAsync(button, step.EffectiveHoldMs, ct);
                break;
        }
    }

    /// <summary>
    /// Executes a drag step from (<see cref="ClickStep.X"/>, <see cref="ClickStep.Y"/>) to
    /// (<see cref="ClickStep.EndX"/>, <see cref="ClickStep.EndY"/>) using the left mouse button.
    /// Guarantees inside a <c>finally</c> block that the left mouse button is always released
    /// even if cancellation occurs mid-drag.
    /// </summary>
    private async Task ExecuteDragStepAsync(
        ClickStep step,
        ClickSettings settings,
        CancellationToken ct)
    {
        var (startX, startY) = ApplyJitter(step.X!.Value, step.Y!.Value, settings.JitterPx);
        var (endX, endY) = ApplyJitter(step.EndX!.Value, step.EndY!.Value, settings.JitterPx);

        LogDragStep(_logger, startX, startY, endX, endY);

        // 1. Move to the starting coordinate (with the mouse button released)
        await MoveCursorAsync(startX, startY, settings, ct);

        // 2. Press and hold the Left mouse button (Drag is restricted to the left button)
        ct.ThrowIfCancellationRequested();
        await _simulator.ButtonAsync(MouseButtonKind.Left, isDown: true);

        try
        {
            // Brief settle pause so the target window registers the button press at the origin
            PreciseWait.ForMs(DragGrabSettleMs, ct);

            // 3. Drag smoothly to the destination coordinate
            await DragSegmentAsync(startX, startY, endX, endY, settings, ct);

            // Brief settle pause at the final coordinate before releasing the button
            PreciseWait.ForMs(DragDropSettleMs, ct);
        }
        finally
        {
            // Always release the left button so it never remains stuck after emergency stop
            try
            {
                await _simulator.ButtonAsync(MouseButtonKind.Left, isDown: false);
            }
            catch (Exception ex)
            {
                // Best-effort release on shutdown
                LogButtonReleaseFailed(_logger, ex, MouseButtonKind.Left);
            }
        }
    }

    /// <summary>
    /// Moves the pointer from (<paramref name="startX"/>, <paramref name="startY"/>) to
    /// (<paramref name="destX"/>, <paramref name="destY"/>) while the mouse button is held down.
    /// Uses <see cref="WindMouse"/> when human movement is enabled, or linear multi-step
    /// interpolation when disabled so OS drag thresholds are always satisfied.
    /// </summary>
    private async Task DragSegmentAsync(
        int startX,
        int startY,
        int destX,
        int destY,
        ClickSettings settings,
        CancellationToken ct)
    {
        double dist = double.Hypot(destX - startX, destY - startY);
        if (dist < 1.0)
        {
            await _simulator.MoveToAsync(destX, destY);
            return;
        }

        if (settings.HumanMovement)
        {
            var trajectory = WindMouse.GenerateTrajectory(
                startX,
                startY,
                destX,
                destY,
                settings.MovementSpeed,
                _rng);

            foreach (var step in trajectory)
            {
                ct.ThrowIfCancellationRequested();
                await _simulator.MoveToAsync(step.X, step.Y);
                if (step.DelayMs > 0)
                {
                    PreciseWait.ForMs(step.DelayMs, ct);
                }
            }
        }
        else
        {
            int steps = Math.Clamp((int)Math.Round(dist / 12.0), 6, LinearDragSteps);
            double stepDelayMs = LinearDragDurationMs / steps;

            for (int step = 1; step <= steps; step++)
            {
                ct.ThrowIfCancellationRequested();
                double t = (double)step / steps;
                int ix = (int)Math.Round(startX + (destX - startX) * t);
                int iy = (int)Math.Round(startY + (destY - startY) * t);

                await _simulator.MoveToAsync(ix, iy);
                PreciseWait.ForMs(stepDelayMs, ct);
            }
        }
    }

    private (int X, int Y) ApplyJitter(int baseX, int baseY, int jitterPx)
    {
        if (jitterPx <= 0)
        {
            return (baseX, baseY);
        }

        int j = jitterPx;
        int x = Math.Max(0, baseX + _rng.Next(-j, j + 1));
        int y = Math.Max(0, baseY + _rng.Next(-j, j + 1));
        return (x, y);
    }

    private async Task MoveCursorAsync(
        int targetX,
        int targetY,
        ClickSettings settings,
        CancellationToken ct)
    {
        if (settings.HumanMovement && _simulator.TryGetCursorPosition(out int startX, out int startY))
        {
            double dist = double.Hypot(targetX - startX, targetY - startY);
            if (dist >= 2.0)
            {
                var trajectory = WindMouse.GenerateTrajectory(
                    startX,
                    startY,
                    targetX,
                    targetY,
                    settings.MovementSpeed,
                    _rng);

                foreach (var step in trajectory)
                {
                    ct.ThrowIfCancellationRequested();
                    await _simulator.MoveToAsync(step.X, step.Y);
                    if (step.DelayMs > 0)
                    {
                        PreciseWait.ForMs(step.DelayMs, ct);
                    }
                }

                return;
            }
        }

        // Instant jump when human movement is disabled, distance is negligible,
        // or on the very first move in Wayland when no prior position exists.
        ct.ThrowIfCancellationRequested();
        await _simulator.MoveToAsync(targetX, targetY);
    }

    /// <summary>
    /// Presses the specified button, waits for <paramref name="holdMs"/> if greater than zero,
    /// and guarantees inside a <c>finally</c> block that the button is always released even if
    /// cancellation is triggered mid-hold.
    /// </summary>
    private async Task PressAndReleaseAsync(
        MouseButtonKind button,
        int holdMs,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await _simulator.ButtonAsync(button, isDown: true);
        try
        {
            if (holdMs > 0)
            {
                PreciseWait.ForMs(holdMs, ct);
            }
        }
        finally
        {
            // Always release the button so it never stays stuck after emergency stop
            try
            {
                await _simulator.ButtonAsync(button, isDown: false);
            }
            catch (Exception ex)
            {
                // Best-effort release on shutdown
                LogButtonReleaseFailed(_logger, ex, button);
            }
        }
    }

    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Information,
        Message = "Click engine started: Steps={StepCount}, Repetitions={Repetitions}")]
    private static partial void LogLoopStarted(
        ILogger logger,
        int stepCount,
        int repetitions);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Information,
        Message = "Click engine completed {CompletedRepeats} repetition(s)")]
    private static partial void LogLoopCompleted(ILogger logger, int completedRepeats);

    [LoggerMessage(
        EventId = 1003,
        Level = LogLevel.Debug,
        Message = "Executing {Action} ({Button}) at ({X}, {Y})")]
    private static partial void LogPointAction(
        ILogger logger,
        ClickActionKind action,
        MouseButtonKind button,
        int x,
        int y);

    [LoggerMessage(
        EventId = 1004,
        Level = LogLevel.Debug,
        Message = "Executing drag step from ({StartX}, {StartY}) to ({EndX}, {EndY})")]
    private static partial void LogDragStep(
        ILogger logger,
        int startX,
        int startY,
        int endX,
        int endY);

    [LoggerMessage(
        EventId = 1005,
        Level = LogLevel.Warning,
        Message = "Best-effort release of {Button} button failed during shutdown")]
    private static partial void LogButtonReleaseFailed(
        ILogger logger,
        Exception ex,
        MouseButtonKind button);
}
