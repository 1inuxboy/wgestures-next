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
        public const string ElevatedAutoStartTaskName = "WGesturesElevatedAutoStart";
        public const string ElevatedWindowHintMessage = "当前窗口为管理员权限，如需在此窗口使用手势，可在托盘菜单选择「以管理员身份重启」。";

        internal const int ErrorAccessDenied = 5;
        internal const int ErrorCancelled = 1223;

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

        public static ProcessStartInfo CreateElevatedRestartStartInfo(string executablePath, string arguments = WaitForRestartArg)
        {
            ValidateExecutablePath(executablePath);

            var workingDir = Path.GetDirectoryName(executablePath);
            return new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = arguments ?? string.Empty,
                WorkingDirectory = string.IsNullOrEmpty(workingDir) ? string.Empty : workingDir,
                UseShellExecute = true,
                Verb = "runas"
            };
        }

        public static ElevationRestartResult TryRestartAsAdministrator(string executablePath, out string errorMessage)
        {
            return TryRestartAsAdministrator(
                executablePath,
                psi => Process.Start(psi),
                out errorMessage);
        }

        internal static ElevationRestartResult TryRestartAsAdministrator(
            string executablePath,
            Action<ProcessStartInfo> processStarter,
            out string errorMessage)
        {
            errorMessage = null;
            if (processStarter == null) throw new ArgumentNullException(nameof(processStarter));

            try
            {
                var startInfo = CreateElevatedRestartStartInfo(executablePath);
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

        internal static void ValidateTaskName(string taskName)
        {
            if (string.IsNullOrWhiteSpace(taskName))
            {
                throw new ArgumentException("Task name must not be empty.", nameof(taskName));
            }

            for (var i = 0; i < taskName.Length; i++)
            {
                var ch = taskName[i];
                var valid = (ch >= 'a' && ch <= 'z')
                    || (ch >= 'A' && ch <= 'Z')
                    || (ch >= '0' && ch <= '9')
                    || ch == '_' || ch == '-' || ch == '.';
                if (!valid)
                {
                    throw new ArgumentException("Task name contains invalid characters.", nameof(taskName));
                }
            }
        }

        internal static void ValidateExecutablePath(string executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                throw new ArgumentException("Executable path must not be empty.", nameof(executablePath));
            }

            if (!Path.IsPathRooted(executablePath))
            {
                throw new ArgumentException("Executable path must be an absolute path.", nameof(executablePath));
            }

            if (!executablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Executable path must point to an .exe file.", nameof(executablePath));
            }

            for (var i = 0; i < executablePath.Length; i++)
            {
                var ch = executablePath[i];
                if (char.IsControl(ch)
                    || ch == '"' || ch == '\'' || ch == '&' || ch == '|'
                    || ch == ';' || ch == '<' || ch == '>' || ch == '%'
                    || ch == '^' || ch == '`')
                {
                    throw new ArgumentException("Executable path contains disallowed characters.", nameof(executablePath));
                }
            }
        }

        internal static string BuildCreateScheduledTaskArguments(string taskName, string executablePath)
        {
            ValidateTaskName(taskName);
            ValidateExecutablePath(executablePath);

            // Wrap executablePath in escaped quotes for schtasks /TR so paths with spaces execute safely.
            var escapedTaskRun = "\\\"" + executablePath + "\\\"";
            return string.Format("/Create /TN \"{0}\" /TR \"{1}\" /SC ONLOGON /RL HIGHEST /F", taskName, escapedTaskRun);
        }

        internal static string BuildDeleteScheduledTaskArguments(string taskName)
        {
            ValidateTaskName(taskName);
            return string.Format("/Delete /TN \"{0}\" /F", taskName);
        }

        internal static string BuildQueryScheduledTaskArguments(string taskName)
        {
            ValidateTaskName(taskName);
            return string.Format("/Query /TN \"{0}\"", taskName);
        }

        public static bool IsElevatedAutoStartRegistered(string taskName = ElevatedAutoStartTaskName)
        {
            return IsElevatedAutoStartRegistered(taskName, RunSchtasks);
        }

        internal static bool IsElevatedAutoStartRegistered(
            string taskName,
            Func<string, SchtasksResult> runner)
        {
            try
            {
                var args = BuildQueryScheduledTaskArguments(taskName);
                var result = runner(args);
                return result.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool RegisterElevatedAutoStart(
            string executablePath,
            out string errorMessage,
            string taskName = ElevatedAutoStartTaskName)
        {
            return RegisterElevatedAutoStart(executablePath, taskName, RunSchtasks, out errorMessage);
        }

        internal static bool RegisterElevatedAutoStart(
            string executablePath,
            string taskName,
            Func<string, SchtasksResult> runner,
            out string errorMessage)
        {
            errorMessage = null;
            try
            {
                var args = BuildCreateScheduledTaskArguments(taskName, executablePath);
                var result = runner(args);
                if (result.ExitCode == 0)
                {
                    return true;
                }

                errorMessage = string.IsNullOrWhiteSpace(result.ErrorOutput)
                    ? string.Format("schtasks 退出码: {0}", result.ExitCode)
                    : result.ErrorOutput.Trim();
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        public static bool UnregisterElevatedAutoStart(
            out string errorMessage,
            string taskName = ElevatedAutoStartTaskName)
        {
            return UnregisterElevatedAutoStart(taskName, RunSchtasks, out errorMessage);
        }

        internal static bool UnregisterElevatedAutoStart(
            string taskName,
            Func<string, SchtasksResult> runner,
            out string errorMessage)
        {
            errorMessage = null;
            try
            {
                var args = BuildDeleteScheduledTaskArguments(taskName);
                var result = runner(args);
                if (result.ExitCode == 0)
                {
                    return true;
                }

                errorMessage = string.IsNullOrWhiteSpace(result.ErrorOutput)
                    ? string.Format("schtasks 退出码: {0}", result.ExitCode)
                    : result.ErrorOutput.Trim();
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        internal struct SchtasksResult
        {
            public int ExitCode;
            public string StandardOutput;
            public string ErrorOutput;
        }

        private static SchtasksResult RunSchtasks(string arguments)
        {
            var schtasksPath = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            var psi = new ProcessStartInfo
            {
                FileName = schtasksPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using (var process = Process.Start(psi))
            {
                if (process == null)
                {
                    return new SchtasksResult { ExitCode = -1, ErrorOutput = "无法启动 schtasks.exe" };
                }

                var stdOut = process.StandardOutput.ReadToEnd();
                var stdErr = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(10000))
                {
                    try { process.Kill(); } catch { }
                    return new SchtasksResult { ExitCode = -1, ErrorOutput = "执行 schtasks.exe 超时" };
                }

                return new SchtasksResult
                {
                    ExitCode = process.ExitCode,
                    StandardOutput = stdOut,
                    ErrorOutput = stdErr
                };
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
        private readonly Func<uint, bool> _isTargetProcessElevated;
        private readonly Action _showHintAction;
        private int _hasShownInSession;

        public bool HasShownInSession => Volatile.Read(ref _hasShownInSession) != 0;

        public ElevatedWindowHintCoordinator(
            Func<bool> isCurrentProcessElevated,
            Func<bool> isHintEnabled,
            Func<uint, bool> isTargetProcessElevated,
            Action showHintAction)
        {
            _isCurrentProcessElevated = isCurrentProcessElevated ?? throw new ArgumentNullException(nameof(isCurrentProcessElevated));
            _isHintEnabled = isHintEnabled ?? throw new ArgumentNullException(nameof(isHintEnabled));
            _isTargetProcessElevated = isTargetProcessElevated ?? throw new ArgumentNullException(nameof(isTargetProcessElevated));
            _showHintAction = showHintAction ?? throw new ArgumentNullException(nameof(showHintAction));
        }

        public bool TryNotifyIfElevatedTarget(uint targetProcessId)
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

            bool targetElevated;
            try
            {
                targetElevated = _isTargetProcessElevated(targetProcessId);
            }
            catch
            {
                return false;
            }

            if (!targetElevated)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _hasShownInSession, 1, 0) != 0)
            {
                return false;
            }

            _showHintAction();
            return true;
        }
    }
}
