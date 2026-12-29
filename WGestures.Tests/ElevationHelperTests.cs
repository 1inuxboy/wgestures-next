// WGestures Next — Modified/Added 2026-12-29: Regression tests for on-demand UAC elevation, restart handoff, and UIPI hint isolation.
// Licensed under GNU GPL v2.0 (see LICENSE).

using System;
using System.ComponentModel;
using System.Diagnostics;
using WGestures.App;
using Xunit;

namespace WGestures.Tests
{
    public class ElevationHelperTests
    {
        [Fact]
        public void ElevatedWindowHintCoordinator_NotifiesOnlyOncePerSession()
        {
            var notifyCount = 0;
            var coordinator = new ElevatedWindowHintCoordinator(
                isCurrentProcessElevated: () => false,
                isHintEnabled: () => true,
                canShowHint: () => true,
                isTargetProcessElevated: pid => pid == 4242,
                showHintAction: () => { notifyCount++; return true; });

            Assert.False(coordinator.TryNotifyIfElevatedTarget(1000));
            Assert.Equal(0, notifyCount);
            Assert.False(coordinator.HasShownInSession);

            Assert.True(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.Equal(1, notifyCount);
            Assert.True(coordinator.HasShownInSession);

            Assert.False(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.Equal(1, notifyCount);
        }

        [Fact]
        public void ElevatedWindowHintCoordinator_DoesNotNotify_WhenCurrentProcessIsAlreadyElevated()
        {
            var notifyCount = 0;
            var probeCalled = false;
            var coordinator = new ElevatedWindowHintCoordinator(
                isCurrentProcessElevated: () => true,
                isHintEnabled: () => true,
                canShowHint: () => true,
                isTargetProcessElevated: pid => { probeCalled = true; return true; },
                showHintAction: () => { notifyCount++; return true; });

            Assert.False(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.False(probeCalled);
            Assert.Equal(0, notifyCount);
            Assert.False(coordinator.HasShownInSession);
        }

        [Fact]
        public void ElevatedWindowHintCoordinator_DoesNotNotify_WhenHintIsDisabled()
        {
            var notifyCount = 0;
            var probeCalled = false;
            var coordinator = new ElevatedWindowHintCoordinator(
                isCurrentProcessElevated: () => false,
                isHintEnabled: () => false,
                canShowHint: () => true,
                isTargetProcessElevated: pid => { probeCalled = true; return true; },
                showHintAction: () => { notifyCount++; return true; });

            Assert.False(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.False(probeCalled);
            Assert.Equal(0, notifyCount);
            Assert.False(coordinator.HasShownInSession);
        }

        [Fact]
        public void ElevatedWindowHintCoordinator_DoesNotConsumeOpportunity_WhenTrayHiddenOrExiting()
        {
            var trayVisible = false;
            var notifyCount = 0;
            var coordinator = new ElevatedWindowHintCoordinator(
                isCurrentProcessElevated: () => false,
                isHintEnabled: () => true,
                canShowHint: () => trayVisible,
                isTargetProcessElevated: pid => true,
                showHintAction: () => { notifyCount++; return true; });

            Assert.False(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.Equal(0, notifyCount);
            Assert.False(coordinator.HasShownInSession);

            trayVisible = true;
            Assert.True(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.Equal(1, notifyCount);
            Assert.True(coordinator.HasShownInSession);
        }

        [Fact]
        public void ElevatedWindowHintCoordinator_IsolatesExceptionsInAllDelegates_AndAllowsRetryAfterShowFailure()
        {
            var throwingElevated = new ElevatedWindowHintCoordinator(
                () => { throw new InvalidOperationException("elevated check failed"); },
                () => true,
                () => true,
                pid => true,
                () => true);
            Assert.False(throwingElevated.TryNotifyIfElevatedTarget(4242));

            var throwingConfig = new ElevatedWindowHintCoordinator(
                () => false,
                () => { throw new InvalidOperationException("config read failed"); },
                () => true,
                pid => true,
                () => true);
            Assert.False(throwingConfig.TryNotifyIfElevatedTarget(4242));

            var throwingCanShow = new ElevatedWindowHintCoordinator(
                () => false,
                () => true,
                () => { throw new ObjectDisposedException("trayIcon"); },
                pid => true,
                () => true);
            Assert.False(throwingCanShow.TryNotifyIfElevatedTarget(4242));

            var throwingProbe = new ElevatedWindowHintCoordinator(
                () => false,
                () => true,
                () => true,
                pid => { throw new InvalidOperationException("probe failed"); },
                () => true);
            Assert.False(throwingProbe.TryNotifyIfElevatedTarget(4242));

            var shouldThrowOnShow = true;
            var showCount = 0;
            var coordinator = new ElevatedWindowHintCoordinator(
                () => false,
                () => true,
                () => true,
                pid => true,
                () =>
                {
                    if (shouldThrowOnShow) throw new ObjectDisposedException("trayIcon");
                    showCount++;
                    return true;
                });

            Assert.False(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.False(coordinator.HasShownInSession);
            Assert.Equal(0, showCount);

            shouldThrowOnShow = false;
            Assert.True(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.True(coordinator.HasShownInSession);
            Assert.Equal(1, showCount);
        }

        [Fact]
        public void ElevatedWindowHintCoordinator_AsyncAckFailure_ResetsOpportunityForNextTrigger()
        {
            Action<bool> pendingAck = null;
            var dispatchCount = 0;

            var coordinator = new ElevatedWindowHintCoordinator(
                isCurrentProcessElevated: () => false,
                isHintEnabled: () => true,
                canShowHint: () => true,
                isTargetProcessElevated: pid => pid == 4242,
                showHintWithAck: onCompleted =>
                {
                    dispatchCount++;
                    pendingAck = onCompleted;
                    return true;
                });

            // First async dispatch claims slot while UI callback is in flight
            Assert.True(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.True(coordinator.HasShownInSession);
            Assert.Equal(1, dispatchCount);
            Assert.NotNull(pendingAck);

            // Simulate tray hidden or UI callback failure on UI thread -> releases slot
            pendingAck(false);
            Assert.False(coordinator.HasShownInSession);

            // Next trigger succeeds and UI callback confirms shown
            Assert.True(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.Equal(2, dispatchCount);
            pendingAck(true);
            Assert.True(coordinator.HasShownInSession);

            // Subsequent trigger does not fire again
            Assert.False(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.Equal(2, dispatchCount);
        }

        [Fact]
        public void EvaluateProcessElevationResult_HandlesElevatedNormalAndAccessDeniedCases()
        {
            Assert.True(ElevationHelper.EvaluateProcessElevationResult(
                openProcessSucceeded: true,
                openProcessError: 0,
                openTokenSucceeded: true,
                openTokenError: 0,
                queryTokenSucceeded: true,
                tokenIsElevated: true,
                currentProcessIsElevated: false));

            Assert.False(ElevationHelper.EvaluateProcessElevationResult(
                openProcessSucceeded: true,
                openProcessError: 0,
                openTokenSucceeded: true,
                openTokenError: 0,
                queryTokenSucceeded: true,
                tokenIsElevated: false,
                currentProcessIsElevated: false));

            Assert.True(ElevationHelper.EvaluateProcessElevationResult(
                openProcessSucceeded: true,
                openProcessError: 0,
                openTokenSucceeded: false,
                openTokenError: ElevationHelper.ErrorAccessDenied,
                queryTokenSucceeded: false,
                tokenIsElevated: false,
                currentProcessIsElevated: false));

            Assert.False(ElevationHelper.EvaluateProcessElevationResult(
                openProcessSucceeded: true,
                openProcessError: 0,
                openTokenSucceeded: false,
                openTokenError: ElevationHelper.ErrorAccessDenied,
                queryTokenSucceeded: false,
                tokenIsElevated: false,
                currentProcessIsElevated: true));

            Assert.False(ElevationHelper.EvaluateProcessElevationResult(
                openProcessSucceeded: false,
                openProcessError: ElevationHelper.ErrorAccessDenied,
                openTokenSucceeded: false,
                openTokenError: 0,
                queryTokenSucceeded: false,
                tokenIsElevated: false,
                currentProcessIsElevated: false));
        }

        [Fact]
        public void WaitForRestartAndWaitPidArgs_ParseCorrectly()
        {
            var args = ElevationHelper.BuildWaitForRestartArguments(12345);
            Assert.Equal("--wait-for-restart --wait-pid 12345", args);

            Assert.True(ElevationHelper.HasWaitForRestartArg(new[] { "--wait-for-restart" }));
            Assert.True(ElevationHelper.HasWaitForRestartArg(new[] { "--foo", "--WAIT-FOR-RESTART" }));
            Assert.False(ElevationHelper.HasWaitForRestartArg(Array.Empty<string>()));
            Assert.False(ElevationHelper.HasWaitForRestartArg(null));

            Assert.True(ElevationHelper.TryGetWaitPidArg(new[] { "--wait-for-restart", "--wait-pid", "12345" }, out var pid1));
            Assert.Equal(12345, pid1);

            Assert.True(ElevationHelper.TryGetWaitPidArg(new[] { "--wait-pid=9876" }, out var pid2));
            Assert.Equal(9876, pid2);

            Assert.False(ElevationHelper.TryGetWaitPidArg(new[] { "--wait-pid", "0" }, out _));
            Assert.False(ElevationHelper.TryGetWaitPidArg(new[] { "--wait-pid", "-5" }, out _));
            Assert.False(ElevationHelper.TryGetWaitPidArg(new[] { "--wait-pid", "abc" }, out _));
            Assert.False(ElevationHelper.TryGetWaitPidArg(new[] { "--wait-pid" }, out _));
        }

        [Fact]
        public void ValidateExecutablePath_AllowsAmpersandAndApostrophe_RejectsDriveRelativeAndInvalidPaths()
        {
            var validWithSpecialChars = @"C:\Tools\R&D's Apps\WGestures.exe";
            var psi = ElevationHelper.CreateElevatedRestartStartInfo(validWithSpecialChars, 4321);

            Assert.Equal(validWithSpecialChars, psi.FileName);
            Assert.Equal("--wait-for-restart --wait-pid 4321", psi.Arguments);
            Assert.Equal(@"C:\Tools\R&D's Apps", psi.WorkingDirectory);
            Assert.True(psi.UseShellExecute);
            Assert.Equal("runas", psi.Verb);

            Assert.True(ElevationHelper.IsFullyQualifiedWindowsPath(@"\\server\share\WGestures.exe"));
            Assert.False(ElevationHelper.IsFullyQualifiedWindowsPath(@"C:WGestures.exe"));
            Assert.False(ElevationHelper.IsFullyQualifiedWindowsPath(@"\WGestures.exe"));
            Assert.False(ElevationHelper.IsFullyQualifiedWindowsPath(@"WGestures.exe"));

            Assert.Throws<ArgumentException>(() => ElevationHelper.ValidateExecutablePath(@"C:WGestures.exe"));
            Assert.Throws<ArgumentException>(() => ElevationHelper.ValidateExecutablePath(@"\WGestures.exe"));
            Assert.Throws<ArgumentException>(() => ElevationHelper.ValidateExecutablePath(@"C:\Apps\WGestures.bat"));
            Assert.Throws<ArgumentException>(() => ElevationHelper.ValidateExecutablePath(""));
        }

        [Fact]
        public void TryRestartAsAdministrator_HandlesStartUacCancelAndErrorsGracefully()
        {
            ProcessStartInfo captured = null;
            string error;

            var started = ElevationHelper.TryRestartAsAdministrator(
                @"C:\Apps\WGestures\WGestures.exe",
                2026,
                psi => captured = psi,
                out error);

            Assert.Equal(ElevationRestartResult.Started, started);
            Assert.Null(error);
            Assert.NotNull(captured);
            Assert.Equal("runas", captured.Verb);
            Assert.Equal("--wait-for-restart --wait-pid 2026", captured.Arguments);

            var cancelled = ElevationHelper.TryRestartAsAdministrator(
                @"C:\Apps\WGestures\WGestures.exe",
                2026,
                psi => { throw new Win32Exception(ElevationHelper.ErrorCancelled); },
                out error);

            Assert.Equal(ElevationRestartResult.CancelledByUser, cancelled);
            Assert.Null(error);

            var failed = ElevationHelper.TryRestartAsAdministrator(
                @"C:\Apps\WGestures\WGestures.exe",
                2026,
                psi => { throw new InvalidOperationException("boom"); },
                out error);

            Assert.Equal(ElevationRestartResult.Failed, failed);
            Assert.Equal("boom", error);
        }
    }
}
