using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace WGestures.Core
{
    /// <summary>
    /// 支持精确路径优先、MSIX/Electron 版本路径归一化、以及按进程文件名回退匹配。
    /// </summary>
    public static class AppPathMatcher
    {
        private static readonly Regex WindowsAppsVersionRegex = new Regex(
            @"(?<=\\windowsapps\\)([^\\]+?)_\d+(?:\.\d+)+[^\\]*(?=\\|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SquirrelAppVersionRegex = new Regex(
            @"(?<=\\)app-\d+(?:\.\d+)*(?:-[^\\]+)?(?=\\|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MultipleBackslashesRegex = new Regex(
            @"\\{2,}",
            RegexOptions.Compiled);

        public static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            var normalized = path.Trim().Replace('/', '\\').ToLowerInvariant();
            var isUnc = normalized.StartsWith(@"\\", StringComparison.Ordinal);
            normalized = MultipleBackslashesRegex.Replace(normalized, @"\");
            if (isUnc)
            {
                normalized = @"\" + normalized;
            }
            return normalized;
        }

        public static string NormalizeDynamicPath(string path)
        {
            var normalized = NormalizePath(path);
            if (normalized.Length == 0) return string.Empty;

            normalized = WindowsAppsVersionRegex.Replace(normalized, "$1_*");
            normalized = SquirrelAppVersionRegex.Replace(normalized, "app-*");
            return normalized;
        }

        public static bool IsDynamicVersionedPath(string path)
        {
            var normalized = NormalizePath(path);
            if (normalized.Length == 0) return false;
            return !string.Equals(normalized, NormalizeDynamicPath(normalized), StringComparison.Ordinal);
        }

        public static string GetProcessFileName(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            var normalized = NormalizePath(path);
            try
            {
                return Path.GetFileName(normalized) ?? string.Empty;
            }
            catch (ArgumentException)
            {
                var idx = normalized.LastIndexOf('\\');
                return idx >= 0 ? normalized.Substring(idx + 1) : normalized;
            }
        }

        public static bool TryMatch(string executablePath, IDictionary<string, ExeApp> apps, out ExeApp found)
        {
            found = null;
            if (apps == null || apps.Count == 0 || string.IsNullOrWhiteSpace(executablePath))
            {
                return false;
            }

            var exactKey = NormalizePath(executablePath);

            // 1. 精确完整路径优先匹配（先直接查字典，再兼容旧配置中含重复反斜杠的键）
            if (apps.TryGetValue(exactKey, out found))
            {
                return true;
            }

            foreach (var app in apps.Values)
            {
                if (app == null || string.IsNullOrWhiteSpace(app.ExecutablePath)) continue;
                if (string.Equals(NormalizePath(app.ExecutablePath), exactKey, StringComparison.Ordinal))
                {
                    found = app;
                    return true;
                }
            }

            // 2. 自动归一化版本路径段匹配（WindowsApps\<Pkg>_* 或 app-*）
            var targetDynamic = NormalizeDynamicPath(exactKey);
            if (!string.Equals(targetDynamic, exactKey, StringComparison.Ordinal))
            {
                foreach (var app in apps.Values)
                {
                    if (app == null || string.IsNullOrWhiteSpace(app.ExecutablePath)) continue;

                    var appDynamic = NormalizeDynamicPath(app.ExecutablePath);
                    if (string.Equals(appDynamic, targetDynamic, StringComparison.Ordinal))
                    {
                        found = app;
                        return true;
                    }
                }
            }

            // 3. 按进程文件名回退匹配（仅对启用了 MatchByProcessName 的配置项生效）
            var targetFileName = GetProcessFileName(exactKey);
            if (!string.IsNullOrEmpty(targetFileName))
            {
                foreach (var app in apps.Values)
                {
                    if (app == null || !app.MatchByProcessName || string.IsNullOrWhiteSpace(app.ExecutablePath)) continue;

                    var appFileName = GetProcessFileName(app.ExecutablePath);
                    if (string.Equals(appFileName, targetFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        found = app;
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
