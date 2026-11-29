using System;
using System.Collections.Generic;
using Autoclicker.Core;
using Autoclicker.Services;
using Autoclicker.Views.Controls;
using Xunit;

namespace Autoclicker.Tests;

public sealed class AutoclickerValidatorTests
{
    [Fact]
    public void ValidatePreStart_WhenWaylandHotkeyUnverified_ReturnsWaylandHotkeyNotVerifiedFirst()
    {
        // Arrange
        ClickStep[] emptySteps = [];

        // Act
        var result = AutoclickerValidator.ValidatePreStart(
            emptySteps,
            screens: [],
            requiresManualHotkeySetup: true,
            isHotkeyConfigured: false);

        // Assert
        Assert.False(result.IsValid);
        Assert.Equal(ValidationErrorCode.WaylandHotkeyNotVerified, result.Code);
        Assert.NotEmpty(result.Title);
        Assert.NotEmpty(result.UserMessage);
        Assert.NotEmpty(result.LogMessage);
    }

    [Fact]
    public void ValidatePreStart_WhenStepsEmpty_ReturnsEmptyPatternFailure()
    {
        // Arrange
        ClickStep[] emptySteps = [];

        // Act
        var result = AutoclickerValidator.ValidatePreStart(
            emptySteps,
            screens: [],
            requiresManualHotkeySetup: true,
            isHotkeyConfigured: true);

        // Assert
        Assert.False(result.IsValid);
        Assert.Equal(ValidationErrorCode.EmptyPattern, result.Code);
        Assert.Equal("No Coordinates in Pattern", result.Title);
        Assert.Contains("at least one coordinate", result.UserMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("empty", result.LogMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidatePreStart_WhenPointOrDragStepHasMissingCoordinates_ReturnsStepMissingCoordinates()
    {
        // Arrange
        ClickStep[] incompletePoint = [new ClickStep(Action: ClickActionKind.Click)];
        ClickStep[] incompleteDrag =
        [
            new ClickStep(100, 200),
            new ClickStep(X: 300, Y: 400, Action: ClickActionKind.Drag, Button: MouseButtonKind.Left)
        ];

        // Act
        var pointResult = AutoclickerValidator.ValidatePreStart(
            incompletePoint,
            screens: [],
            requiresManualHotkeySetup: false,
            isHotkeyConfigured: true);
        var dragResult = AutoclickerValidator.ValidatePreStart(
            incompleteDrag,
            screens: [],
            requiresManualHotkeySetup: false,
            isHotkeyConfigured: true);

        // Assert
        Assert.False(pointResult.IsValid);
        Assert.Equal(ValidationErrorCode.StepMissingCoordinates, pointResult.Code);
        Assert.Contains("Step #1", pointResult.UserMessage, StringComparison.Ordinal);

        Assert.False(dragResult.IsValid);
        Assert.Equal(ValidationErrorCode.StepMissingCoordinates, dragResult.Code);
        Assert.Contains("Step #2", dragResult.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidatePreStart_WhenDragIsZeroLength_ReturnsDragStepZeroLength()
    {
        // Arrange
        ClickStep[] steps =
        [
            new ClickStep(100, 200, Action: ClickActionKind.Drag, Button: MouseButtonKind.Left, EndX: 100, EndY: 200)
        ];

        // Act
        var result = AutoclickerValidator.ValidatePreStart(
            steps,
            screens: [],
            requiresManualHotkeySetup: false,
            isHotkeyConfigured: true);

        // Assert
        Assert.False(result.IsValid);
        Assert.Equal(ValidationErrorCode.DragStepZeroLength, result.Code);
        Assert.Contains("Step #1", result.UserMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ClickActionKind.Click)]
    [InlineData(ClickActionKind.DoubleClick)]
    [InlineData(ClickActionKind.Hold)]
    public void ValidatePreStart_WhenValidMixedSteps_ReturnsSuccess(ClickActionKind action)
    {
        // Arrange
        ClickStep[] steps =
        [
            new ClickStep(100, 200, action, MouseButtonKind.Right),
            new ClickStep(300, 400, ClickActionKind.Drag, MouseButtonKind.Left, EndX: 500, EndY: 600)
        ];

        // Act
        var result = AutoclickerValidator.ValidatePreStart(
            steps,
            screens: [new ScreenArea("DP-1", 0, 0, 1920, 1080)],
            requiresManualHotkeySetup: true,
            isHotkeyConfigured: true);

        // Assert
        Assert.True(result.IsValid);
        Assert.Equal(ValidationErrorCode.None, result.Code);
    }

    [Fact]
    public void ValidateCandidateStep_OnWaylandMultiMonitor_RejectsCrossMonitorDragAndSequence_AllowsEditingSoleStep()
    {
        // Arrange
        IReadOnlyList<ScreenArea> monitors =
        [
            new ScreenArea("DP-1", 0, 0, 1920, 1080),
            new ScreenArea("HDMI-1", 1920, 0, 1920, 1080)
        ];

        var crossMonitorDrag = new ClickStep(
            500,
            500,
            ClickActionKind.Drag,
            MouseButtonKind.Left,
            EndX: 2200,
            EndY: 500);

        ClickStep[] existingOnDp1 = [new ClickStep(400, 400)];
        var candidateOnHdmi1 = new ClickStep(2200, 500);

        // Act
        var dragResult = AutoclickerValidator.ValidateCandidateStep(
            crossMonitorDrag,
            existingSteps: [],
            editingIndex: null,
            screens: monitors,
            singleMonitorOnly: true,
            validateManualBounds: false);

        var sequenceResult = AutoclickerValidator.ValidateCandidateStep(
            candidateOnHdmi1,
            existingSteps: existingOnDp1,
            editingIndex: null,
            screens: monitors,
            singleMonitorOnly: true,
            validateManualBounds: true);

        var editingSoleStepResult = AutoclickerValidator.ValidateCandidateStep(
            candidateOnHdmi1,
            existingSteps: existingOnDp1,
            editingIndex: 0,
            screens: monitors,
            singleMonitorOnly: true,
            validateManualBounds: true);

        var x11CrossMonitorSequenceResult = AutoclickerValidator.ValidateCandidateStep(
            candidateOnHdmi1,
            existingSteps: existingOnDp1,
            editingIndex: null,
            screens: monitors,
            singleMonitorOnly: false,
            validateManualBounds: true);

        // Assert
        Assert.False(dragResult.IsValid);
        Assert.Equal(ValidationErrorCode.WaylandCrossMonitorDrag, dragResult.Code);

        Assert.False(sequenceResult.IsValid);
        Assert.Equal(ValidationErrorCode.WaylandCrossMonitorSequence, sequenceResult.Code);

        Assert.True(editingSoleStepResult.IsValid);
        Assert.True(x11CrossMonitorSequenceResult.IsValid);
    }

    [Fact]
    public void ValidateSharedMonitorTargets_WhenIssuesPresent_FormatsSingleAndMultipleIssues()
    {
        // Arrange
        IReadOnlyList<string> noIssues = [];
        IReadOnlyList<string> singleIssue = ["(2000, 100) is outside monitor DP-1"];
        IReadOnlyList<string> multipleIssues =
        [
            "(2000, 100) is outside monitor DP-1",
            "(2500, 300) is outside monitor DP-1",
            "(3000, 400) is outside monitor DP-1"
        ];

        // Act
        var validResult = AutoclickerValidator.ValidateSharedMonitorTargets(noIssues);
        var singleResult = AutoclickerValidator.ValidateSharedMonitorTargets(singleIssue);
        var multiResult = AutoclickerValidator.ValidateSharedMonitorTargets(multipleIssues);

        // Assert
        Assert.True(validResult.IsValid);

        Assert.False(singleResult.IsValid);
        Assert.Equal(ValidationErrorCode.TargetOutsideSharedMonitor, singleResult.Code);
        Assert.Equal(singleIssue[0], singleResult.UserMessage);

        Assert.False(multiResult.IsValid);
        Assert.Equal(ValidationErrorCode.TargetOutsideSharedMonitor, multiResult.Code);
        Assert.Contains(multipleIssues[0], multiResult.UserMessage, StringComparison.Ordinal);
        Assert.Contains("2 more coordinate(s)", multiResult.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateManualCoordinate_WhenInsideOrOutsideMonitorsOrNegativeWithoutMonitors_ReturnsExpectedResult()
    {
        // Arrange
        IReadOnlyList<ScreenArea> monitors = [new ScreenArea("DP-1", 0, 0, 1920, 1080)];
        IReadOnlyList<ScreenArea> noMonitors = [];

        // Act
        var insideResult = AutoclickerValidator.ValidateManualCoordinate(500, 400, monitors);
        var outsideResult = AutoclickerValidator.ValidateManualCoordinate(2500, 400, monitors);
        var negativeNoMonitorsResult = AutoclickerValidator.ValidateManualCoordinate(-10, 50, noMonitors);
        var positiveNoMonitorsResult = AutoclickerValidator.ValidateManualCoordinate(10, 50, noMonitors);

        // Assert
        Assert.True(insideResult.IsValid);

        Assert.False(outsideResult.IsValid);
        Assert.Equal(ValidationErrorCode.CoordinateOutsideAllMonitors, outsideResult.Code);
        Assert.Contains("DP-1", outsideResult.UserMessage, StringComparison.Ordinal);

        Assert.False(negativeNoMonitorsResult.IsValid);
        Assert.Equal(ValidationErrorCode.NegativeCoordinateWithoutMonitors, negativeNoMonitorsResult.Code);

        Assert.True(positiveNoMonitorsResult.IsValid);
    }

    [Fact]
    public void SettingLimits_ClampsAllNumericRangesWithinBounds()
    {
        // Arrange
        const int belowZero = -10;
        const int aboveAll = 100_000;

        // Act
        int minIntervalLow = SettingLimits.ClampIntervalMs(belowZero);
        int minIntervalHigh = SettingLimits.ClampIntervalMs(aboveAll);
        int maxIntervalBelowMin = SettingLimits.ClampMaxIntervalMs(150, minIntervalMs: 500);
        int maxIntervalHigh = SettingLimits.ClampMaxIntervalMs(aboveAll, minIntervalMs: 500);
        int repsLow = SettingLimits.ClampRepetitions(belowZero);
        int repsHigh = SettingLimits.ClampRepetitions(aboveAll);
        int holdLow = SettingLimits.ClampHoldMs(belowZero);
        int holdHigh = SettingLimits.ClampHoldMs(aboveAll);
        int stepRepeatLow = SettingLimits.ClampStepRepeatCount(belowZero);
        int stepRepeatHigh = SettingLimits.ClampStepRepeatCount(aboveAll);
        int stepDelayLow = SettingLimits.ClampStepDelayAfterMs(belowZero);
        int stepDelayHigh = SettingLimits.ClampStepDelayAfterMs(aboveAll);
        int jitterLow = SettingLimits.ClampJitterPx(belowZero);
        int jitterHigh = SettingLimits.ClampJitterPx(aboveAll);
        int delayLow = SettingLimits.ClampStartDelaySeconds(belowZero);
        int delayHigh = SettingLimits.ClampStartDelaySeconds(aboveAll);

        // Assert
        Assert.Equal(SettingLimits.MinIntervalMs, minIntervalLow);
        Assert.Equal(SettingLimits.MaxIntervalMs, minIntervalHigh);
        Assert.Equal(500, maxIntervalBelowMin);
        Assert.Equal(SettingLimits.MaxIntervalMs, maxIntervalHigh);
        Assert.Equal(SettingLimits.MinRepetitions, repsLow);
        Assert.Equal(SettingLimits.MaxRepetitions, repsHigh);
        Assert.Equal(SettingLimits.MinHoldMs, holdLow);
        Assert.Equal(SettingLimits.MaxHoldMs, holdHigh);
        Assert.Equal(SettingLimits.MinStepRepeatCount, stepRepeatLow);
        Assert.Equal(SettingLimits.MaxStepRepeatCount, stepRepeatHigh);
        Assert.Equal(SettingLimits.MinStepDelayAfterMs, stepDelayLow);
        Assert.Equal(SettingLimits.MaxStepDelayAfterMs, stepDelayHigh);
        Assert.Equal(SettingLimits.MinJitterPx, jitterLow);
        Assert.Equal(SettingLimits.MaxJitterPx, jitterHigh);
        Assert.Equal(SettingLimits.MinStartDelaySeconds, delayLow);
        Assert.Equal(SettingLimits.MaxStartDelaySeconds, delayHigh);
    }

    [Fact]
    public void SelectTargetScreenAreas_WhenNotWayland_ReturnsAllMonitors()
    {
        // Arrange
        var screen1 = new ScreenArea("DP-1", 0, 0, 1920, 1080);
        var screen2 = new ScreenArea("HDMI-1", 1920, 0, 1920, 1080);
        IReadOnlyList<ScreenArea> allScreens = [screen1, screen2];
        IReadOnlyList<ClickStep> stepsOnSecondMonitor = [new ClickStep(2200, 500)];

        // Act
        var selected = FullScreenCountdownOverlay.SelectTargetScreenAreas(
            allScreens,
            stepsOnSecondMonitor,
            singleMonitorTargetOnly: false);

        // Assert
        Assert.Equal(2, selected.Count);
        Assert.Equal([screen1, screen2], selected);
    }

    [Fact]
    public void SelectTargetScreenAreas_WhenWayland_ReturnsOnlyMonitorContainingStepsOrDragEnd_WithFallbackToAll()
    {
        // Arrange
        var screen1 = new ScreenArea("DP-1", 0, 0, 1920, 1080);
        var screen2 = new ScreenArea("HDMI-1", 1920, 0, 1920, 1080);
        IReadOnlyList<ScreenArea> allScreens = [screen1, screen2];
        IReadOnlyList<ClickStep> dragOnSecondMonitor =
        [
            new ClickStep(2200, 500, ClickActionKind.Drag, MouseButtonKind.Left, EndX: 2500, EndY: 700)
        ];
        IReadOnlyList<ClickStep> outOfBoundsSteps = [new ClickStep(9000, 9000)];

        // Act
        var waylandMatched = FullScreenCountdownOverlay.SelectTargetScreenAreas(
            allScreens,
            dragOnSecondMonitor,
            singleMonitorTargetOnly: true);
        var waylandFallback = FullScreenCountdownOverlay.SelectTargetScreenAreas(
            allScreens,
            outOfBoundsSteps,
            singleMonitorTargetOnly: true);

        // Assert
        Assert.Single(waylandMatched);
        Assert.Equal(screen2, waylandMatched[0]);
        Assert.Equal(2, waylandFallback.Count);
        Assert.Equal([screen1, screen2], waylandFallback);
    }
}
