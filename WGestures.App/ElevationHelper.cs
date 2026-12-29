// WGestures Next — Modified/Added 2026-12-29: On-demand UAC elevation, restart handoff, and UIPI hint coordinator.
// Licensed under GNU GPL v2.0 (see LICENSE).

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace WGestures.App
{
    internal enum ElevationRestartResult
    {
        Started,
        CancelledByUser,
        Failed
    }

    internal static class ElevationHelper
    {
        public const string WaitForRestartArg = "--wait-for-restart";
        public const string WaitPidArg = "--wait-pid";
        public const string ElevatedWindowHintMessage = "当前窗口为管理员权限，如需在此窗口使用手势，可在托盘菜单选择「以管理员身份重启」。";

        internal const int ErrorAccessDenied = 5;
        internal const int ErrorCancelled = 1223;
        internal const int DefaultRestartWaitTimeoutMs = 15000;

        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const uint TokenQuery = 0x0008;
        private const int TokenInformationClassElevation = 20;

        public static bool IsCurrentProcessElevated()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    if (identity == null) return false;
                    var principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public static string BuildWaitForRestartArguments(int previousProcessId)
        {
            if (previousProcessId > 0)
            {
                return string.Format("{0} {1} {2}", WaitForRestartArg, WaitPidArg, previousProcessId);
            }

            return WaitForRestartArg;
        }

        public static bool HasWaitForRestartArg(string[] args)
        {
            if (args == null || args.Length == 0) return false;

            for (var i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], WaitForRestartArg, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool TryGetWaitPidArg(string[] args, out int pid)
        {
            pid = 0;
            if (args == null || args.Length == 0) return false;

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (string.IsNullOrEmpty(arg)) continue;

                if (string.Equals(arg, WaitPidArg, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out var parsed) && parsed > 0)
                    {
                        pid = parsed;
                        return true;
                    }

                    return false;
                }

                var prefix = WaitPidArg + "=";
                if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var value = arg.Substring(prefix.Length);
                    if (int.TryParse(value, out var parsed) && parsed > 0)
                    {
                        pid = parsed;
                        return true;
                    }

                    return false;
                }
            }

            return false;
        }

        public static bool WaitForProcessExit(int processId, int timeoutMs = DefaultRestartWaitTimeoutMs)
        {
            if (processId <= 0) return true;
            if (timeoutMs < 0) timeoutMs = 0;

            try
            {
                using (var proc = Process.GetProcessById(processId))
                {
                    if (proc.HasExited) return true;
                    return proc.WaitForExit(timeoutMs);
                }
            }
            catch (ArgumentException)
            {
                // Process already exited.
                return true;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
            catch
            {
                // Access denied or transient failure: fall back to mutex polling.
                return false;
            }
        }

        public static bool IsForegroundWindowElevated()
        {
            try
            {
                var hwnd = NativeMethods.GetForegroundWindow();
                return IsWindowElevated(hwnd);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsWindowElevated(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;

            try
            {
                uint processId;
                NativeMethods.GetWindowThreadProcessId(hwnd, out processId);
                return IsProcessElevated(processId);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsProcessElevated(uint processId)
        {
            if (processId == 0) return false;

            try
            {
                var currentPid = (uint)Process.GetCurrentProcess().Id;
                if (processId == currentPid)
                {
                    return IsCurrentProcessElevated();
                }

                var currentElevated = IsCurrentProcessElevated();
                IntPtr hProcess = IntPtr.Zero;
                IntPtr hToken = IntPtr.Zero;
                IntPtr elevationBuffer = IntPtr.Zero;

                try
                {
                    hProcess = NativeMethods.OpenProcess(ProcessQueryLimitedInformation, false, processId);
                    var openProcessError = hProcess == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
                    if (hProcess == IntPtr.Zero)
                    {
                        return EvaluateProcessElevationResult(
                            openProcessSucceeded: false,
                            openProcessError: openProcessError,
                            openTokenSucceeded: false,
                            openTokenError: 0,
                            queryTokenSucceeded: false,
                            tokenIsElevated: false,
                            currentProcessIsElevated: currentElevated);
                    }

                    var openTokenOk = NativeMethods.OpenProcessToken(hProcess, TokenQuery, out hToken);
                    var openTokenError = openTokenOk ? 0 : Marshal.GetLastWin32Error();
                    if (!openTokenOk || hToken == IntPtr.Zero)
                    {
                        return EvaluateProcessElevationResult(
                            openProcessSucceeded: true,
                            openProcessError: 0,
                            openTokenSucceeded: false,
                            openTokenError: openTokenError,
                            queryTokenSucceeded: false,
                            tokenIsElevated: false,
                            currentProcessIsElevated: currentElevated);
                    }

                    var structSize = Marshal.SizeOf(typeof(NativeMethods.TOKEN_ELEVATION));
                    elevationBuffer = Marshal.AllocHGlobal(structSize);
                    int returnLength;
                    var queryOk = NativeMethods.GetTokenInformation(
                        hToken,
                        TokenInformationClassElevation,
                        elevationBuffer,
                        structSize,
                        out returnLength);

                    var tokenIsElevated = false;
                    if (queryOk)
                    {
                        var elevation = (NativeMethods.TOKEN_ELEVATION)Marshal.PtrToStructure(
                            elevationBuffer,
                            typeof(NativeMethods.TOKEN_ELEVATION));
                        tokenIsElevated = elevation.TokenIsElevated != 0;
                    }

                    return EvaluateProcessElevationResult(
                        openProcessSucceeded: true,
                        openProcessError: 0,
                        openTokenSucceeded: true,
                        openTokenError: 0,
                        queryTokenSucceeded: queryOk,
                        tokenIsElevated: tokenIsElevated,
                        currentProcessIsElevated: currentElevated);
                }
                finally
                {
                    if (elevationBuffer != IntPtr.Zero) Marshal.FreeHGlobal(elevationBuffer);
                    if (hToken != IntPtr.Zero) NativeMethods.CloseHandle(hToken);
                    if (hProcess != IntPtr.Zero) NativeMethods.CloseHandle(hProcess);
                }
            }
            catch
            {
                return false;
            }
        }

        internal static bool EvaluateProcessElevationResult(
            bool openProcessSucceeded,
            int openProcessError,
            bool openTokenSucceeded,
            int openTokenError,
            bool queryTokenSucceeded,
            bool tokenIsElevated,
            bool currentProcessIsElevated)
        {
            if (!openProcessSucceeded)
            {
                return false;
            }

            if (openTokenSucceeded)
            {
                return queryTokenSucceeded && tokenIsElevated;
            }

            // When a non-elevated process can open a target process with
            // PROCESS_QUERY_LIMITED_INFORMATION but is denied TOKEN_QUERY,
            // the target typically runs at a higher integrity level (UIPI).
            if (!currentProcessIsElevated && openTokenError == ErrorAccessDenied)
            {
                return true;
            }

            return false;
        }

        public static ProcessStartInfo CreateElevatedRestartStartInfo(string executablePath, int? previousProcessId = null)
        {
            ValidateExecutablePath(executablePath);

            var pid = previousProcessId.HasValue ? previousProcessId.Value : Process.GetCurrentProcess().Id;
            var workingDir = Path.GetDirectoryName(executablePath);
            return new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = BuildWaitForRestartArguments(pid),
                WorkingDirectory = string.IsNullOrEmpty(workingDir) ? string.Empty : workingDir,
                UseShellExecute = true,
                Verb = "runas"
            };
        }

        public static ElevationRestartResult TryRestartAsAdministrator(string executablePath, int previousProcessId, out string errorMessage)
        {
            return TryRestartAsAdministrator(
                executablePath,
                previousProcessId,
                psi => Process.Start(psi),
                out errorMessage);
        }

        internal static ElevationRestartResult TryRestartAsAdministrator(
            string executablePath,
            int previousProcessId,
            Action<ProcessStartInfo> processStarter,
            out string errorMessage)
        {
            errorMessage = null;
            if (processStarter == null) throw new ArgumentNullException(nameof(processStarter));

            try
            {
                var startInfo = CreateElevatedRestartStartInfo(executablePath, previousProcessId);
                processStarter(startInfo);
                return ElevationRestartResult.Started;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return ElevationRestartResult.CancelledByUser;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return ElevationRestartResult.Failed;
            }
        }

        /// <summary>
        /// Checks whether a Windows path is fully qualified (drive + separator like C:\ or UNC \\server\share),
        /// rejecting relative and drive-relative paths such as "C:foo.exe" or "\foo.exe".
        /// </summary>
        internal static bool IsFullyQualifiedWindowsPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;

            var trimmed = path.Trim();
            if (trimmed.Length < 3) return false;

            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            {
                // Require at least \\server\share
                var rest = trimmed.Substring(2);
                var sep = rest.IndexOfAny(new[] { '\\', '/' });
                return sep > 0 && sep + 1 < rest.Length;
            }

            var drive = trimmed[0];
            var isLetter = (drive >= 'A' && drive <= 'Z') || (drive >= 'a' && drive <= 'z');
            return isLetter && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/');
        }

        internal static void ValidateExecutablePath(string executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                throw new ArgumentException("Executable path must not be empty.", nameof(executablePath));
            }

            if (!IsFullyQualifiedWindowsPath(executablePath))
            {
                throw new ArgumentException("Executable path must be a fully qualified path.", nameof(executablePath));
            }

            var invalidChars = Path.GetInvalidPathChars();
            for (var i = 0; i < executablePath.Length; i++)
            {
                var ch = executablePath[i];
                if (char.IsControl(ch) || Array.IndexOf(invalidChars, ch) >= 0)
                {
                    throw new ArgumentException("Executable path contains invalid characters.", nameof(executablePath));
                }
            }

            if (!executablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Executable path must point to an .exe file.", nameof(executablePath));
            }
        }

        private static class NativeMethods
        {
            [StructLayout(LayoutKind.Sequential)]
            internal struct TOKEN_ELEVATION
            {
                public uint TokenIsElevated;
            }

            [DllImport("user32.dll")]
            internal static extern IntPtr GetForegroundWindow();

            [DllImport("user32.dll", SetLastError = true)]
            internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern IntPtr OpenProcess(
                uint dwDesiredAccess,
                [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
                uint dwProcessId);

            [DllImport("advapi32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool OpenProcessToken(
                IntPtr ProcessHandle,
                uint DesiredAccess,
                out IntPtr TokenHandle);

            [DllImport("advapi32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool GetTokenInformation(
                IntPtr TokenHandle,
                int TokenInformationClass,
                IntPtr TokenInformation,
                int TokenInformationLength,
                out int ReturnLength);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool CloseHandle(IntPtr hObject);
        }
    }

    internal sealed class ElevatedWindowHintCoordinator
    {
        private readonly Func<bool> _isCurrentProcessElevated;
        private readonly Func<bool> _isHintEnabled;
        private readonly Func<bool> _canShowHint;
        private readonly Func<uint, bool> _isTargetProcessElevated;
        private readonly Func<Action<bool>, bool> _showHintWithAck;
        private int _hasShownInSession;

        public bool HasShownInSession => Volatile.Read(ref _hasShownInSession) != 0;

        public ElevatedWindowHintCoordinator(
            Func<bool> isCurrentProcessElevated,
            Func<bool> isHintEnabled,
            Func<uint, bool> isTargetProcessElevated,
            Action showHintAction)
            : this(
                isCurrentProcessElevated,
                isHintEnabled,
                () => true,
                isTargetProcessElevated,
                showHintAction == null
                    ? (Func<Action<bool>, bool>)null
                    : onCompleted =>
                    {
                        showHintAction();
                        onCompleted(true);
                        return true;
                    })
        {
        }

        public ElevatedWindowHintCoordinator(
            Func<bool> isCurrentProcessElevated,
            Func<bool> isHintEnabled,
            Func<bool> canShowHint,
            Func<uint, bool> isTargetProcessElevated,
            Func<bool> showHintAction)
            : this(
                isCurrentProcessElevated,
                isHintEnabled,
                canShowHint,
                isTargetProcessElevated,
                showHintAction == null
                    ? (Func<Action<bool>, bool>)null
                    : onCompleted =>
                    {
                        var ok = showHintAction();
                        onCompleted(ok);
                        return ok;
                    })
        {
        }

        public ElevatedWindowHintCoordinator(
            Func<bool> isCurrentProcessElevated,
            Func<bool> isHintEnabled,
            Func<bool> canShowHint,
            Func<uint, bool> isTargetProcessElevated,
            Func<Action<bool>, bool> showHintWithAck)
        {
            _isCurrentProcessElevated = isCurrentProcessElevated ?? throw new ArgumentNullException(nameof(isCurrentProcessElevated));
            _isHintEnabled = isHintEnabled ?? throw new ArgumentNullException(nameof(isHintEnabled));
            _canShowHint = canShowHint ?? throw new ArgumentNullException(nameof(canShowHint));
            _isTargetProcessElevated = isTargetProcessElevated ?? throw new ArgumentNullException(nameof(isTargetProcessElevated));
            _showHintWithAck = showHintWithAck ?? throw new ArgumentNullException(nameof(showHintWithAck));
        }

        public bool TryNotifyIfElevatedTarget(uint targetProcessId)
        {
            try
            {
                if (Volatile.Read(ref _hasShownInSession) != 0)
                {
                    return false;
                }

                if (_isCurrentProcessElevated())
                {
                    return false;
                }

                if (!_isHintEnabled())
                {
                    return false;
                }

                if (!_canShowHint())
                {
                    return false;
                }

                if (!_isTargetProcessElevated(targetProcessId))
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref _hasShownInSession, 1, 0) != 0)
                {
                    return false;
                }

                var ackResetCalled = 0;
                Action<bool> onCompleted = actuallyShown =>
                {
                    if (!actuallyShown && Interlocked.CompareExchange(ref ackResetCalled, 1, 0) == 0)
                    {
                        Interlocked.Exchange(ref _hasShownInSession, 0);
                    }
                };

                bool dispatched;
                try
                {
                    dispatched = _showHintWithAck(onCompleted);
                }
                catch
                {
                    onCompleted(false);
                    return false;
                }

                if (!dispatched)
                {
                    onCompleted(false);
                    return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
