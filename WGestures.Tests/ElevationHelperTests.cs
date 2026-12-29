using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using WGestures.App;
using Xunit;

namespace WGestures.Tests
{
    public class ElevationHelperTests
    {
        [Fact]
        public void ElevatedWindowHintCoordinator_NotifiesAtMostOncePerSession()
        {
            var probeCount = 0;
            var notifyCount = 0;
            var coordinator = new ElevatedWindowHintCoordinator(
                isCurrentProcessElevated: () => false,
                isHintEnabled: () => true,
                isTargetProcessElevated: pid =>
                {
                    probeCount++;
                    return pid == 4242;
                },
                showHintAction: () => notifyCount++);

            // Non-elevated target does not notify and does not consume the one-shot slot
            Assert.False(coordinator.TryNotifyIfElevatedTarget(1001));
            Assert.Equal(1, probeCount);
            Assert.Equal(0, notifyCount);
            Assert.False(coordinator.HasShownInSession);

            // First elevated target notifies once
            Assert.True(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.Equal(2, probeCount);
            Assert.Equal(1, notifyCount);
            Assert.True(coordinator.HasShownInSession);

            // Subsequent calls short-circuit without probing or notifying again
            Assert.False(coordinator.TryNotifyIfElevatedTarget(4242));
            Assert.Equal(2, probeCount);
            Assert.Equal(1, notifyCount);
        }

        [Fact]
        public void ElevatedWindowHintCoordinator_SkipsWhenAlreadyElevatedOrDisabled()
        {
            var probeCount = 0;
            var notifyCount = 0;

            var alreadyElevated = new ElevatedWindowHintCoordinator(
                isCurrentProcessElevated: () => true,
                isHintEnabled: () => true,
                isTargetProcessElevated: _ => { probeCount++; return true; },
                showHintAction: () => notifyCount++);

            Assert.False(alreadyElevated.TryNotifyIfElevatedTarget(4242));
            Assert.Equal(0, probeCount);
            Assert.Equal(0, notifyCount);

            var disabledByConfig = new ElevatedWindowHintCoordinator(
                isCurrentProcessElevated: () => false,
                isHintEnabled: () => false,
                isTargetProcessElevated: _ => { probeCount++; return true; },
                showHintAction: () => notifyCount++);

            Assert.False(disabledByConfig.TryNotifyIfElevatedTarget(4242));
            Assert.Equal(0, probeCount);
            Assert.Equal(0, notifyCount);
        }

        [Fact]
        public void ElevatedWindowHintCoordinator_HandlesProbeExceptionAndConcurrencySafely()
        {
            var notifyCount = 0;
            var shouldThrow = true;
            var coordinator = new ElevatedWindowHintCoordinator(
                isCurrentProcessElevated: () => false,
                isHintEnabled: () => true,
                isTargetProcessElevated: _ =>
                {
                    if (shouldThrow) throw new InvalidOperationException("probe failed");
                    return true;
                },
                showHintAction: () => Interlocked.Increment(ref notifyCount));

            Assert.False(coordinator.TryNotifyIfElevatedTarget(1234));
            Assert.False(coordinator.HasShownInSession);
            Assert.Equal(0, notifyCount);

            shouldThrow = false;
            Parallel.For(0, 16, _ => coordinator.TryNotifyIfElevatedTarget(1234));

            Assert.True(coordinator.HasShownInSession);
            Assert.Equal(1, notifyCount);
        }

        [Fact]
        public void ScheduledTaskArguments_BuildAndEscapePathsWithSpaces()
        {
            var createArgs = ElevationHelper.BuildCreateScheduledTaskArguments(
                "WGesturesElevatedAutoStart",
                @"C:\Program Files\WGestures\WGestures.exe");

            Assert.Equal(
                "/Create /TN \"WGesturesElevatedAutoStart\" /TR \"\\\"C:\\Program Files\\WGestures\\WGestures.exe\\\"\" /SC ONLOGON /RL HIGHEST /F",
                createArgs);

            Assert.Equal(
                "/Delete /TN \"WGesturesElevatedAutoStart\" /F",
                ElevationHelper.BuildDeleteScheduledTaskArguments("WGesturesElevatedAutoStart"));

            Assert.Equal(
                "/Query /TN \"WGesturesElevatedAutoStart\"",
                ElevationHelper.BuildQueryScheduledTaskArguments("WGesturesElevatedAutoStart"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("Bad Name")]
        [InlineData("Task&calc")]
        [InlineData("Task\"Quote")]
        [InlineData("Task|Pipe")]
        public void ScheduledTaskArguments_RejectsUnsafeTaskNames(string badTaskName)
        {
            Assert.Throws<ArgumentException>(() =>
                ElevationHelper.BuildQueryScheduledTaskArguments(badTaskName));
        }

        [Theory]
        [InlineData("")]
        [InlineData("relative\\WGestures.exe")]
        [InlineData(@"C:\Tools\script.bat")]
        [InlineData(@"C:\Tools\WGestures.exe & calc.exe")]
        [InlineData("C:\\Tools\\\"WGestures.exe")]
        [InlineData("C:\\Tools\\WGestures.exe\r\n")]
        [InlineData(@"C:\Tools\%TEMP%\WGestures.exe")]
        public void ScheduledTaskArguments_RejectsUnsafeExecutablePaths(string badPath)
        {
            Assert.Throws<ArgumentException>(() =>
                ElevationHelper.BuildCreateScheduledTaskArguments("WGesturesElevatedAutoStart", badPath));
        }

        [Fact]
        public void ScheduledTaskOperations_HandleRunnerSuccessFailureAndExceptions()
        {
            Assert.True(ElevationHelper.IsElevatedAutoStartRegistered(
                "WGesturesElevatedAutoStart",
                _ => new ElevationHelper.SchtasksResult { ExitCode = 0 }));

            Assert.False(ElevationHelper.IsElevatedAutoStartRegistered(
                "WGesturesElevatedAutoStart",
                _ => new ElevationHelper.SchtasksResult { ExitCode = 1 }));

            Assert.False(ElevationHelper.IsElevatedAutoStartRegistered(
                "WGesturesElevatedAutoStart",
                _ => throw new InvalidOperationException("boom")));

            string err;
            Assert.True(ElevationHelper.RegisterElevatedAutoStart(
                @"C:\Program Files\WGestures\WGestures.exe",
                "WGesturesElevatedAutoStart",
                args =>
                {
                    Assert.Contains("/RL HIGHEST", args);
                    return new ElevationHelper.SchtasksResult { ExitCode = 0 };
                },
                out err));
            Assert.Null(err);

            Assert.False(ElevationHelper.UnregisterElevatedAutoStart(
                "WGesturesElevatedAutoStart",
                _ => new ElevationHelper.SchtasksResult { ExitCode = 5, ErrorOutput = "Access is denied." },
                out err));
            Assert.Equal("Access is denied.", err);
        }

        [Fact]
        public void ProcessElevationFallbackLogic_EvaluatesAllBranchesSafely()
        {
            // Invalid handles / PIDs safely return false
            Assert.False(ElevationHelper.IsProcessElevated(0));
            Assert.False(ElevationHelper.IsWindowElevated(IntPtr.Zero));
            Assert.False(ElevationHelper.IsProcessElevated(uint.MaxValue));
            Assert.Equal(
                ElevationHelper.IsCurrentProcessElevated(),
                ElevationHelper.IsProcessElevated((uint)Process.GetCurrentProcess().Id));

            // OpenProcess failure always falls back to false
            Assert.False(ElevationHelper.EvaluateProcessElevationResult(
                openProcessSucceeded: false,
                openProcessError: ElevationHelper.ErrorAccessDenied,
                openTokenSucceeded: false,
                openTokenError: 0,
                queryTokenSucceeded: false,
                tokenIsElevated: false,
                currentProcessIsElevated: false));

            // Direct TokenElevation results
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

            // GetTokenInformation failure falls back to false
            Assert.False(ElevationHelper.EvaluateProcessElevationResult(
                openProcessSucceeded: true,
                openProcessError: 0,
                openTokenSucceeded: true,
                openTokenError: 0,
                queryTokenSucceeded: false,
                tokenIsElevated: true,
                currentProcessIsElevated: false));

            // Non-elevated process denied TOKEN_QUERY on an existing process indicates UIPI-elevated target
            Assert.True(ElevationHelper.EvaluateProcessElevationResult(
                openProcessSucceeded: true,
                openProcessError: 0,
                openTokenSucceeded: false,
                openTokenError: ElevationHelper.ErrorAccessDenied,
                queryTokenSucceeded: false,
                tokenIsElevated: false,
                currentProcessIsElevated: false));

            // Already-elevated process or non-AccessDenied token errors fall back to false
            Assert.False(ElevationHelper.EvaluateProcessElevationResult(
                openProcessSucceeded: true,
                openProcessError: 0,
                openTokenSucceeded: false,
                openTokenError: ElevationHelper.ErrorAccessDenied,
                queryTokenSucceeded: false,
                tokenIsElevated: false,
                currentProcessIsElevated: true));

            Assert.False(ElevationHelper.EvaluateProcessElevationResult(
                openProcessSucceeded: true,
                openProcessError: 0,
                openTokenSucceeded: false,
                openTokenError: 87,
                queryTokenSucceeded: false,
                tokenIsElevated: false,
                currentProcessIsElevated: false));
        }

        [Fact]
        public void TryRestartAsAdministrator_HandlesStartUacCancelAndErrorsGracefully()
        {
            ProcessStartInfo capturedPsi = null;
            string err;

            var started = ElevationHelper.TryRestartAsAdministrator(
                @"C:\Program Files\WGestures\WGestures.exe",
                psi => capturedPsi = psi,
                out err);

            Assert.Equal(ElevationRestartResult.Started, started);
            Assert.Null(err);
            Assert.NotNull(capturedPsi);
            Assert.True(capturedPsi.UseShellExecute);
            Assert.Equal("runas", capturedPsi.Verb);
            Assert.Equal(ElevationHelper.WaitForRestartArg, capturedPsi.Arguments);

            var cancelled = ElevationHelper.TryRestartAsAdministrator(
                @"C:\Program Files\WGestures\WGestures.exe",
                _ => throw new Win32Exception(ElevationHelper.ErrorCancelled),
                out err);
            Assert.Equal(ElevationRestartResult.CancelledByUser, cancelled);
            Assert.Null(err);

            var failed = ElevationHelper.TryRestartAsAdministrator(
                @"C:\Program Files\WGestures\WGestures.exe",
                _ => throw new InvalidOperationException("launch failed"),
                out err);
            Assert.Equal(ElevationRestartResult.Failed, failed);
            Assert.Equal("launch failed", err);

            Assert.True(ElevationHelper.HasWaitForRestartArg(new[] { "--WAIT-FOR-RESTART" }));
            Assert.False(ElevationHelper.HasWaitForRestartArg(new[] { "--other" }));
            Assert.False(ElevationHelper.HasWaitForRestartArg(null));
        }
    }
}
