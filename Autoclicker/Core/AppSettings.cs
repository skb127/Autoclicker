using System.Text.Json.Serialization;

namespace Autoclicker.Core;

/// <summary>
/// Serializable model representing user settings and the saved step sequence
/// persisted on disk in <c>settings.json</c>.
/// </summary>
public sealed record AppSettings(
    int MinIntervalMs = 1000,
    int MaxIntervalMs = 1000,
    bool RandomizeInterval = false,
    int Repetitions = 0,
    MouseButtonKind Button = MouseButtonKind.Left,
    ClickActionKind Action = ClickActionKind.Click,
    int HoldMs = 200,
    int StepRepeatCount = 1,
    int StepDelayAfterMs = 0,
    int JitterPx = 0,
    bool HumanMovement = false,
    MovementSpeedKind MovementSpeed = MovementSpeedKind.Normal,
    ClickStep[]? Steps = null,
    ThemePreference Theme = ThemePreference.System,
    int StartDelaySeconds = 0,
    bool AlwaysOnTop = false);

[JsonSourceGenerationOptions(
    WriteIndented = true,
    UseStringEnumConverter = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ClickStep))]
[JsonSerializable(typeof(ClickStep[]))]
internal partial class AppSettingsJsonContext : JsonSerializerContext;
