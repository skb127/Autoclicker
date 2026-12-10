using System;
using System.Collections.Generic;
using System.Linq;
using Autoclicker.Services;

namespace Autoclicker.Core;

/// <summary>
/// Categorizes validation failures across autoclicker actions so callers can handle
/// each case uniformly (for example, opening Wayland shortcut setup vs. showing a warning dialog).
/// </summary>
public enum ValidationErrorCode
{
    None = 0,
    WaylandHotkeyNotVerified,
    EmptyPattern,
    StepMissingCoordinates,
    DragStepZeroLength,
    WaylandCrossMonitorDrag,
    WaylandCrossMonitorSequence,
    TargetOutsideSharedMonitor,
    CoordinateOutsideAllMonitors,
    NegativeCoordinateWithoutMonitors
}

/// <summary>
/// Immutable result returned by <see cref="AutoclickerValidator"/> containing both
/// user-facing dialog strings and a structured diagnostic message for logging.
/// </summary>
public sealed record ValidationResult(
    bool IsValid,
    ValidationErrorCode Code,
    string Title,
    string UserMessage,
    string LogMessage)
{
    public static ValidationResult Success { get; } =
        new(true, ValidationErrorCode.None, string.Empty, string.Empty, string.Empty);

    public static ValidationResult Failure(
        ValidationErrorCode code,
        string title,
        string userMessage,
        string logMessage) =>
        new(false, code, title, userMessage, logMessage);
}

/// <summary>
/// Centralized numeric limits and clamping helpers for autoclicker and general preferences.
/// </summary>
public static class SettingLimits
{
    public const int MinIntervalMs = 1;
    public const int MaxIntervalMs = 300000;
    public const int DefaultRandomMaxStepMs = 50;
    public const int ShortIntervalWarningThresholdMs = 300;

    public const int MinRepetitions = 0;
    public const int MaxRepetitions = 9999;

    public const int MinHoldMs = 1;
    public const int MaxHoldMs = 60000;

    public const int MinStepRepeatCount = 1;
    public const int MaxStepRepeatCount = 999;

    public const int MinStepDelayAfterMs = 0;
    public const int MaxStepDelayAfterMs = 300000;

    public const int MinJitterPx = 0;
    public const int MaxJitterPx = 50;

    public const int MinStartDelaySeconds = 0;
    public const int MaxStartDelaySeconds = 60;

    public static int ClampIntervalMs(int value) =>
        Math.Clamp(value, MinIntervalMs, MaxIntervalMs);

    public static int ClampMaxIntervalMs(int maxIntervalMs, int minIntervalMs) =>
        Math.Clamp(maxIntervalMs, ClampIntervalMs(minIntervalMs), MaxIntervalMs);

    public static int ClampRepetitions(int value) =>
        Math.Clamp(value, MinRepetitions, MaxRepetitions);

    public static int ClampHoldMs(int value) =>
        Math.Clamp(value, MinHoldMs, MaxHoldMs);

    public static int ClampStepRepeatCount(int value) =>
        Math.Clamp(value, MinStepRepeatCount, MaxStepRepeatCount);

    public static int ClampStepDelayAfterMs(int value) =>
        Math.Clamp(value, MinStepDelayAfterMs, MaxStepDelayAfterMs);

    public static int ClampJitterPx(int value) =>
        Math.Clamp(value, MinJitterPx, MaxJitterPx);

    public static int ClampStartDelaySeconds(int value) =>
        Math.Clamp(value, MinStartDelaySeconds, MaxStartDelaySeconds);
}

/// <summary>
/// Centralized pure domain validator for autoclicker step candidates, pre-start preconditions,
/// shared-monitor target checks, and manual coordinate entry.
/// </summary>
public static class AutoclickerValidator
{
    /// <summary>
    /// Validates a candidate step before adding it to or updating it in the sequence.
    /// Enforces complete coordinates, non-zero drag distance, optional manual monitor bounds,
    /// and single-monitor consistency when running under Wayland with multiple monitors.
    /// </summary>
    public static ValidationResult ValidateCandidateStep(
        ClickStep candidate,
        ReadOnlySpan<ClickStep> existingSteps,
        int? editingIndex,
        IReadOnlyList<ScreenArea> screens,
        bool singleMonitorOnly,
        bool validateManualBounds)
    {
        if (!candidate.HasCompleteCoordinates)
        {
            return ValidationResult.Failure(
                ValidationErrorCode.StepMissingCoordinates,
                "Incomplete Step Coordinates",
                "This step does not have complete coordinates yet. Capture or enter valid coordinates first.",
                "Rejected candidate step: coordinates are incomplete");
        }

        if (validateManualBounds)
        {
            var boundsValidation = ValidateManualCoordinate(
                candidate.X!.Value,
                candidate.Y!.Value,
                screens);
            if (!boundsValidation.IsValid)
            {
                return boundsValidation;
            }
        }

        if (candidate.IsZeroLengthDrag)
        {
            return ValidationResult.Failure(
                ValidationErrorCode.DragStepZeroLength,
                "Invalid Drag Coordinates",
                "Drag start and end coordinates cannot be identical. Pick two distinct points on screen.",
                $"Rejected zero-length drag step at ({candidate.X!.Value}, {candidate.Y!.Value})");
        }

        if (singleMonitorOnly && screens.Count > 1)
        {
            if (candidate.Action == ClickActionKind.Drag &&
                IsCrossMonitorDrag(candidate, screens))
            {
                return CreateCrossMonitorDragFailure(
                    stepNumber: editingIndex is { } idx ? idx + 1 : null,
                    candidate);
            }

            if (IsCrossMonitorSequenceWithCandidate(candidate, existingSteps, editingIndex, screens))
            {
                return CreateCrossMonitorSequenceFailure();
            }
        }

        return ValidationResult.Success;
    }

    /// <summary>
    /// Evaluates preconditions required before initializing input simulation or starting a click loop:
    /// 1) Wayland emergency shortcut verification, 2) non-empty step sequence,
    /// 3) complete coordinates and valid drags per step, 4) single-monitor consistency on Wayland.
    /// </summary>
    public static ValidationResult ValidatePreStart(
        ReadOnlySpan<ClickStep> steps,
        IReadOnlyList<ScreenArea> screens,
        bool requiresManualHotkeySetup,
        bool isHotkeyConfigured)
    {
        if (requiresManualHotkeySetup && !isHotkeyConfigured)
        {
            return ValidationResult.Failure(
                ValidationErrorCode.WaylandHotkeyNotVerified,
                "Emergency Key Required",
                "Press your emergency stop shortcut once to verify it for this session before starting.",
                "Cannot start autoclicker: Wayland emergency hotkey is not configured");
        }

        if (steps.Length == 0)
        {
            return ValidationResult.Failure(
                ValidationErrorCode.EmptyPattern,
                "No Coordinates in Pattern",
                "Add at least one coordinate to the click sequence before starting (use 'Capture Step Coordinate' or enter X and Y manually).",
                "Cannot start autoclicker: step sequence is empty (Count=0)");
        }

        for (int i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            int stepNumber = i + 1;

            if (!step.HasCompleteCoordinates)
            {
                string message = step.Action == ClickActionKind.Drag
                    ? $"Step #{stepNumber} (Drag) has no coordinates yet. Select it and click '↻ Re-capture' to pick its start and end points."
                    : $"Step #{stepNumber} has no coordinates yet. Select it and use '↻ Re-capture' or '✓ Set Coords' to set its position.";

                return ValidationResult.Failure(
                    ValidationErrorCode.StepMissingCoordinates,
                    "Incomplete Step Coordinates",
                    message,
                    $"Cannot start autoclicker: Step #{stepNumber} ({step.Action}) has incomplete coordinates");
            }

            if (step.IsZeroLengthDrag)
            {
                return ValidationResult.Failure(
                    ValidationErrorCode.DragStepZeroLength,
                    "Invalid Drag Coordinates",
                    $"Step #{stepNumber} (Drag) has identical start and end coordinates ({step.X!.Value}, {step.Y!.Value}). Select it and re-capture two distinct points.",
                    $"Cannot start autoclicker: Step #{stepNumber} is a zero-length drag at ({step.X!.Value}, {step.Y!.Value})");
            }

            if (requiresManualHotkeySetup &&
                screens.Count > 1 &&
                step.Action == ClickActionKind.Drag &&
                IsCrossMonitorDrag(step, screens))
            {
                return CreateCrossMonitorDragFailure(stepNumber, step);
            }
        }

        if (requiresManualHotkeySetup &&
            screens.Count > 1 &&
            IsCrossMonitorSequence(steps, screens))
        {
            return CreateCrossMonitorSequenceFailure();
        }

        return ValidationResult.Success;
    }

    /// <summary>
    /// Validates target-bounds issues returned by <see cref="IInputSimulator.ValidateTargets"/>.
    /// </summary>
    public static ValidationResult ValidateSharedMonitorTargets(IReadOnlyList<string> validationIssues)
    {
        if (validationIssues.Count == 0)
        {
            return ValidationResult.Success;
        }

        string details = validationIssues.Count == 1
            ? validationIssues[0]
            : $"{validationIssues[0]}\n\n({validationIssues.Count - 1} more coordinate(s) outside the shared monitor.)";

        return ValidationResult.Failure(
            ValidationErrorCode.TargetOutsideSharedMonitor,
            "Coordinate Outside Shared Monitor",
            details,
            $"Cannot start autoclicker: {validationIssues.Count} coordinate(s) outside shared monitor ({validationIssues[0]})");
    }

    /// <summary>
    /// Validates manually entered screen coordinates against detected monitor rectangles,
    /// or rejects negative coordinates when monitor bounds are unavailable.
    /// </summary>
    public static ValidationResult ValidateManualCoordinate(
        int x,
        int y,
        IReadOnlyList<ScreenArea> screens)
    {
        if (screens.Count > 0)
        {
            bool isInsideAnyScreen = screens.Any(s => s.Contains(x, y));
            if (!isInsideAnyScreen)
            {
                string monitorList = string.Join(
                    "\n",
                    screens.Select(s =>
                        $"• {s.Name}: X [{s.X}..{s.Right - 1}], Y [{s.Y}..{s.Bottom - 1}] ({s.Width}×{s.Height})"));

                return ValidationResult.Failure(
                    ValidationErrorCode.CoordinateOutsideAllMonitors,
                    "Coordinate Out of Bounds",
                    $"The coordinate (X: {x}, Y: {y}) is outside all connected monitors.\n\nAvailable monitors:\n{monitorList}",
                    $"Rejected manual coordinate ({x}, {y}): outside all {screens.Count} connected monitor(s)");
            }
        }
        else if (x < 0 || y < 0)
        {
            return ValidationResult.Failure(
                ValidationErrorCode.NegativeCoordinateWithoutMonitors,
                "Invalid Coordinate",
                $"Monitor bounds could not be detected, and negative coordinates (X: {x}, Y: {y}) are not allowed.",
                $"Rejected negative manual coordinate ({x}, {y}) with no detected monitors");
        }

        return ValidationResult.Success;
    }

    private static bool IsCrossMonitorDrag(ClickStep dragStep, IReadOnlyList<ScreenArea> screens)
    {
        if (!dragStep.HasCompleteCoordinates)
        {
            return false;
        }

        int sx = dragStep.X!.Value;
        int sy = dragStep.Y!.Value;
        int ex = dragStep.EndX!.Value;
        int ey = dragStep.EndY!.Value;

        bool startInKnownScreen = AnyScreenContains(screens, sx, sy);
        bool endInKnownScreen = AnyScreenContains(screens, ex, ey);
        if (!startInKnownScreen || !endInKnownScreen)
        {
            return false;
        }

        return !screens.Any(s => s.Contains(sx, sy) && s.Contains(ex, ey));
    }

    private static bool IsCrossMonitorSequenceWithCandidate(
        ClickStep candidate,
        ReadOnlySpan<ClickStep> existingSteps,
        int? editingIndex,
        IReadOnlyList<ScreenArea> screens)
    {
        var points = new List<(int X, int Y)>(existingSteps.Length * 2 + 2);
        for (int i = 0; i < existingSteps.Length; i++)
        {
            if (editingIndex == i)
            {
                continue;
            }

            AppendDefinedPoints(existingSteps[i], points);
        }

        AppendDefinedPoints(candidate, points);
        return PointsSpanMultipleMonitors(points, screens);
    }

    private static bool IsCrossMonitorSequence(
        ReadOnlySpan<ClickStep> steps,
        IReadOnlyList<ScreenArea> screens)
    {
        var points = new List<(int X, int Y)>(steps.Length * 2);
        for (int i = 0; i < steps.Length; i++)
        {
            AppendDefinedPoints(steps[i], points);
        }

        return PointsSpanMultipleMonitors(points, screens);
    }

    private static void AppendDefinedPoints(ClickStep step, List<(int X, int Y)> points)
    {
        if (step.HasStartCoordinate)
        {
            points.Add((step.X!.Value, step.Y!.Value));
        }

        if (step.Action == ClickActionKind.Drag && step.HasEndCoordinate)
        {
            points.Add((step.EndX!.Value, step.EndY!.Value));
        }
    }

    private static bool PointsSpanMultipleMonitors(
        IReadOnlyList<(int X, int Y)> points,
        IReadOnlyList<ScreenArea> screens)
    {
        if (points.Count < 2 || screens.Count <= 1)
        {
            return false;
        }

        foreach (var (x, y) in points)
        {
            if (!AnyScreenContains(screens, x, y))
            {
                return false;
            }
        }

        foreach (var screen in screens)
        {
            bool containsAll = true;
            foreach (var (x, y) in points)
            {
                if (!screen.Contains(x, y))
                {
                    containsAll = false;
                    break;
                }
            }

            if (containsAll)
            {
                return false;
            }
        }

        return true;
    }

    private static bool AnyScreenContains(IReadOnlyList<ScreenArea> screens, int x, int y)
    {
        foreach (var screen in screens)
        {
            if (screen.Contains(x, y))
            {
                return true;
            }
        }

        return false;
    }

    private static ValidationResult CreateCrossMonitorDragFailure(int? stepNumber, ClickStep step)
    {
        string stepPrefix = stepNumber is { } num ? $"Step #{num}: " : string.Empty;
        return ValidationResult.Failure(
            ValidationErrorCode.WaylandCrossMonitorDrag,
            "Cross-Monitor Drag Not Supported on Wayland",
            $"{stepPrefix}On Wayland, input injection targets one shared monitor at a time. Drag start ({step.X!.Value}, {step.Y!.Value}) and end ({step.EndX!.Value}, {step.EndY!.Value}) must be on the same monitor.",
            $"Rejected cross-monitor drag on Wayland ({step.X!.Value}, {step.Y!.Value}) -> ({step.EndX!.Value}, {step.EndY!.Value})");
    }

    private static ValidationResult CreateCrossMonitorSequenceFailure() =>
        ValidationResult.Failure(
            ValidationErrorCode.WaylandCrossMonitorSequence,
            "Multiple Monitors Not Supported on Wayland",
            "On Wayland, Autoclicker can target only one shared monitor at a time. Keep all steps in the sequence on the same monitor.",
            "Rejected step sequence spanning multiple monitors on Wayland");
}
