using System.Text.Json.Serialization;

namespace Autoclicker.Core;

/// <summary>
/// Immutable value-type step in a mixed autoclicker sequence.
/// Stored contiguously in <see cref="ClickStep"/> arrays for zero per-step heap allocations.
/// </summary>
public readonly record struct ClickStep(
    int? X = null,
    int? Y = null,
    ClickActionKind Action = ClickActionKind.Click,
    MouseButtonKind Button = MouseButtonKind.Left,
    int? EndX = null,
    int? EndY = null,
    int HoldMs = 200,
    int RepeatCount = 1,
    int DelayAfterMs = 0)
{
    public ClickStep Normalize() => new(
        X: X,
        Y: Y,
        Action: Action,
        Button: EffectiveButton,
        EndX: Action == ClickActionKind.Drag ? EndX : null,
        EndY: Action == ClickActionKind.Drag ? EndY : null,
        HoldMs: EffectiveHoldMs,
        RepeatCount: EffectiveRepeatCount,
        DelayAfterMs: EffectiveDelayAfterMs);

    [JsonIgnore]
    public MouseButtonKind EffectiveButton =>
        Action == ClickActionKind.Drag ? MouseButtonKind.Left : Button;

    [JsonIgnore]
    public int EffectiveHoldMs => HoldMs <= 0 ? 200 : SettingLimits.ClampHoldMs(HoldMs);

    [JsonIgnore]
    public int EffectiveRepeatCount =>
        RepeatCount <= 0 ? 1 : SettingLimits.ClampStepRepeatCount(RepeatCount);

    [JsonIgnore]
    public int EffectiveDelayAfterMs => SettingLimits.ClampStepDelayAfterMs(DelayAfterMs);

    [JsonIgnore]
    public bool HasStartCoordinate => X.HasValue && Y.HasValue;

    [JsonIgnore]
    public bool HasEndCoordinate => EndX.HasValue && EndY.HasValue;

    [JsonIgnore]
    public bool HasCompleteCoordinates =>
        Action == ClickActionKind.Drag
            ? HasStartCoordinate && HasEndCoordinate
            : HasStartCoordinate;

    [JsonIgnore]
    public bool IsZeroLengthDrag =>
        Action == ClickActionKind.Drag &&
        HasCompleteCoordinates &&
        X == EndX &&
        Y == EndY;

    [JsonIgnore]
    public bool HasCustomDelay => EffectiveDelayAfterMs > 0;

    [JsonIgnore]
    public string ActionSummary
    {
        get
        {
            string baseLabel = Action switch
            {
                ClickActionKind.Drag => "Drag",
                ClickActionKind.Hold => $"{EffectiveButton} · Hold ({EffectiveHoldMs} ms)",
                _ => $"{EffectiveButton} · {Action}"
            };

            return EffectiveRepeatCount > 1
                ? $"{baseLabel} ×{EffectiveRepeatCount}"
                : baseLabel;
        }
    }

    [JsonIgnore]
    public string CoordinatesSummary
    {
        get
        {
            string start = HasStartCoordinate ? $"({X!.Value}, {Y!.Value})" : "(?, ?)";
            if (Action != ClickActionKind.Drag)
            {
                return start;
            }

            string end = HasEndCoordinate ? $"({EndX!.Value}, {EndY!.Value})" : "(?, ?)";
            return $"{start} → {end}";
        }
    }

    [JsonIgnore]
    public string DelaySummary =>
        HasCustomDelay ? $"+{EffectiveDelayAfterMs} ms" : string.Empty;
}
