using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using WGestures.App.Gui.Model;
using WGestures.Common.OsSpecific.Windows;
using WGestures.Core;
using WGestures.Core.Commands.Impl;
using WGestures.Core.Persistence.Impl;
using Xunit;

namespace WGestures.Tests
{
    public class LegacyCompatibilityTests
    {
        [Fact]
        public void DefaultsGesturesWg2_RoundtripDeserializesAndSerializesLosslessly()
        {
            var defaultPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "defaults", "gestures.wg2");
            Assert.True(File.Exists(defaultPath), "Expected defaults/gestures.wg2 in test output: " + defaultPath);

            var tempFile = Path.Combine(Path.GetTempPath(), "wg2_roundtrip_" + Guid.NewGuid().ToString("N") + ".wg2");
            try
            {
                File.Copy(defaultPath, tempFile, true);

                var store1 = new JsonGestureIntentStore(tempFile, "3");
                Assert.Equal("3", store1.FileVersion);
                Assert.NotNull(store1.GlobalApp);
                Assert.True(store1.GlobalApp.GestureIntents.Count >= 50);
                Assert.Equal(3, store1.Apps.Count);
                Assert.Equal(8, store1.HotCornerCommands.Length);

                // Verify legacy $type classes resolved to exact expected types and assembly names
                var cmdApp = store1.GetExeApp(@"c:\windows\system32\cmd.exe");
                Assert.IsType<OrderableExeApp>(cmdApp);
                Assert.Equal("WGestures", cmdApp.GetType().Assembly.GetName().Name);
                Assert.False(cmdApp.MatchByProcessName); // default backward-compatible value

                var firstGlobalIntent = store1.GlobalApp.GestureIntents.Values.First();
                Assert.IsType<OrderableIntent>(firstGlobalIntent);
                Assert.Equal("WGestures", firstGlobalIntent.GetType().Assembly.GetName().Name);
                Assert.Equal("WGestures.Core", firstGlobalIntent.Command.GetType().Assembly.GetName().Name);

                // Roundtrip save & reload
                store1.Save();
                var store2 = new JsonGestureIntentStore(tempFile, "3");

                Assert.Equal(store1.FileVersion, store2.FileVersion);
                Assert.Equal(store1.GlobalApp.GestureIntents.Count, store2.GlobalApp.GestureIntents.Count);
                Assert.Equal(store1.Apps.Count, store2.Apps.Count);
                Assert.Equal(store1.HotCornerCommands.Count(c => c != null), store2.HotCornerCommands.Count(c => c != null));

                foreach (var kv in store1.Apps)
                {
                    Assert.True(store2.TryGetExeApp(kv.Key, out var reloadedApp));
                    Assert.Equal(kv.Value.Name, reloadedApp.Name);
                    Assert.Equal(kv.Value.GestureIntents.Count, reloadedApp.GestureIntents.Count);
                    Assert.IsType<OrderableExeApp>(reloadedApp);
                }
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void LegacyV184Json_WithLegacyTypesAndWithoutNewFields_LoadsAndSavesCleanly()
        {
            const string legacyJson = @"{
  ""FileVersion"": ""3"",
  ""Apps"": {
    ""c:\\program files\\windowsapps\\openai.chatgpt-desktop_1.2024.300.0_x64__2p2nqsd0c76g0\\app\\chatgpt.exe"": {
      ""$type"": ""WGestures.App.Gui.Model.OrderableExeApp, WGestures"",
      ""Order"": 1,
      ""Exists"": true,
      ""InheritGlobalGestures"": true,
      ""ExecutablePath"": ""c:\\program files\\windowsapps\\openai.chatgpt-desktop_1.2024.300.0_x64__2p2nqsd0c76g0\\app\\chatgpt.exe"",
      ""Name"": ""ChatGPT"",
      ""GestureIntents"": [
        {
          ""$type"": ""WGestures.App.Gui.Model.OrderableIntent, WGestures"",
          ""Order"": 0,
          ""Gesture"": { ""GestureButton"": 1, ""Dirs"": [4, 2], ""Modifier"": 0 },
          ""Command"": { ""$type"": ""WGestures.Core.Commands.Impl.HotKeyCommand, WGestures.Core"", ""Modifiers"": [162], ""Keys"": [87] },
          ""ExecuteOnModifier"": false,
          ""Name"": ""关闭""
        }
      ],
      ""IsGesturingEnabled"": true
    }
  },
  ""Global"": {
    ""Name"": ""(Global)"",
    ""GestureIntents"": [
      {
        ""$type"": ""WGestures.App.Gui.Model.OrderableIntent, WGestures"",
        ""Order"": 0,
        ""Gesture"": { ""GestureButton"": 1, ""Dirs"": [0], ""Modifier"": 0 },
        ""Command"": { ""$type"": ""WGestures.Core.Commands.Impl.HotKeyCommand, WGestures.Core"", ""Modifiers"": [162], ""Keys"": [67] },
        ""ExecuteOnModifier"": false,
        ""Name"": ""复制""
      }
    ],
    ""IsGesturingEnabled"": true
  },
  ""HotCornerCommands"": [null, null, null, null, null, null, null, null]
}";

            var tempFile = Path.Combine(Path.GetTempPath(), "wg2_legacy_" + Guid.NewGuid().ToString("N") + ".wg2");
            try
            {
                File.WriteAllText(tempFile, legacyJson, Encoding.UTF8);

                var store = new JsonGestureIntentStore(tempFile, "3");
                Assert.Equal("3", store.FileVersion);
                Assert.Single(store.Apps);

                // Even without MatchByProcessName in legacy JSON, upgraded MSIX path matches automatically!
                Assert.True(store.TryMatchExeApp(
                    @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2025.410.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
                    out var matched));
                Assert.Equal("ChatGPT", matched.Name);
                Assert.IsType<OrderableExeApp>(matched);
                Assert.Single(matched.GestureIntents);
                Assert.IsType<HotKeyCommand>(matched.GestureIntents.Values.First().Command);

                // Roundtrip save preserves $type
                store.Save();
                var savedJson = File.ReadAllText(tempFile, Encoding.UTF8);
                Assert.Contains("WGestures.App.Gui.Model.OrderableExeApp, WGestures", savedJson);
                Assert.Contains("WGestures.App.Gui.Model.OrderableIntent, WGestures", savedJson);
                Assert.Contains("WGestures.Core.Commands.Impl.HotKeyCommand, WGestures.Core", savedJson);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }
    }

    public class DynamicPathMatchingTests
    {
        private static Dictionary<string, ExeApp> CreateAppMap(params ExeApp[] apps)
        {
            var dict = new Dictionary<string, ExeApp>();
            foreach (var app in apps)
            {
                var key = AppPathMatcher.NormalizePath(app.ExecutablePath);
                app.ExecutablePath = key;
                dict[key] = app;
            }
            return dict;
        }

        [Fact]
        public void ExactPath_TakesPriorityOverDynamicAndProcessNameFallback()
        {
            var oldChatGpt = new ExeApp
            {
                Name = "ChatGPT-Old",
                ExecutablePath = @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2024.100.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
                MatchByProcessName = true
            };
            var exactChatGpt = new ExeApp
            {
                Name = "ChatGPT-Exact",
                ExecutablePath = @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2025.200.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
                MatchByProcessName = false
            };

            var apps = CreateAppMap(oldChatGpt, exactChatGpt);

            Assert.True(AppPathMatcher.TryMatch(
                @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2025.200.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
                apps, out var found));
            Assert.Same(exactChatGpt, found);
        }

        [Fact]
        public void MsixVersionUpgradePath_MatchesAutomatically()
        {
            var chatGpt = new ExeApp
            {
                Name = "ChatGPT",
                ExecutablePath = @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2024.100.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
                MatchByProcessName = false
            };
            var apps = CreateAppMap(chatGpt);

            Assert.True(AppPathMatcher.TryMatch(
                @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2026.50.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
                apps, out var found));
            Assert.Same(chatGpt, found);
        }

        [Fact]
        public void ElectronSquirrelAppVersionPath_MatchesAutomatically()
        {
            var discord = new ExeApp
            {
                Name = "Discord",
                ExecutablePath = @"C:\Users\Alice\AppData\Local\Discord\app-1.0.9001\Discord.exe",
                MatchByProcessName = false
            };
            var apps = CreateAppMap(discord);

            Assert.True(AppPathMatcher.TryMatch(
                @"C:\Users\Alice\AppData\Local\Discord\app-1.0.9120\Discord.exe",
                apps, out var found));
            Assert.Same(discord, found);
        }

        [Fact]
        public void LegacyDuplicateBackslashPath_MatchesCleanWindowsProcessPath()
        {
            var orca = new ExeApp
            {
                Name = "Orca",
                ExecutablePath = @"c:\\users\\administrator\\appdata\local\programs\orca\orca.exe",
                MatchByProcessName = false
            };
            var apps = new Dictionary<string, ExeApp>
            {
                [orca.ExecutablePath] = orca
            };

            Assert.True(AppPathMatcher.TryMatch(
                @"C:\Users\Administrator\AppData\Local\Programs\orca\orca.exe",
                apps, out var found));
            Assert.Same(orca, found);
        }

        [Fact]
        public void ProcessNameFallback_MatchesWhenEnabled_AndExactStillWins()
        {
            var fallbackApp = new ExeApp
            {
                Name = "Tool-Fallback",
                ExecutablePath = @"C:\Tools\v1\mytool.exe",
                MatchByProcessName = true
            };
            var exactApp = new ExeApp
            {
                Name = "Tool-Exact",
                ExecutablePath = @"D:\Special\mytool.exe",
                MatchByProcessName = false
            };
            var apps = CreateAppMap(fallbackApp, exactApp);

            Assert.True(AppPathMatcher.TryMatch(@"E:\Portable\v3\MyTool.exe", apps, out var matchedFallback));
            Assert.Same(fallbackApp, matchedFallback);

            Assert.True(AppPathMatcher.TryMatch(@"D:\Special\mytool.exe", apps, out var matchedExact));
            Assert.Same(exactApp, matchedExact);
        }

        [Fact]
        public void UnrelatedProcesses_DoNotFalseMatch()
        {
            var staticApp = new ExeApp
            {
                Name = "StaticApp",
                ExecutablePath = @"C:\Apps\Static\foo.exe",
                MatchByProcessName = false
            };
            var msixApp = new ExeApp
            {
                Name = "ChatGPT",
                ExecutablePath = @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2024.100.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
                MatchByProcessName = false
            };
            var electronApp = new ExeApp
            {
                Name = "Discord",
                ExecutablePath = @"C:\Users\Alice\AppData\Local\Discord\app-1.0.9001\Discord.exe",
                MatchByProcessName = false
            };
            var apps = CreateAppMap(staticApp, msixApp, electronApp);

            // Different directory for static app with MatchByProcessName = false
            Assert.False(AppPathMatcher.TryMatch(@"D:\Other\foo.exe", apps, out _));
            // Different MSIX package
            Assert.False(AppPathMatcher.TryMatch(
                @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_1.21.0.0_x64__8wekyb3d8bbwe\WindowsTerminal.exe",
                apps, out _));
            // Different Electron app
            Assert.False(AppPathMatcher.TryMatch(
                @"C:\Users\Alice\AppData\Local\Slack\app-4.38.0\Slack.exe",
                apps, out _));
            // Completely unrelated exe
            Assert.False(AppPathMatcher.TryMatch(@"C:\Windows\System32\notepad.exe", apps, out _));
        }

        [Fact]
        public void OrderableExeApp_Exists_DoesNotMisreportDynamicAppsAsMissing()
        {
            var msixApp = new OrderableExeApp
            {
                ExecutablePath = @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_0.0.0.1_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
                MatchByProcessName = false
            };
            var electronApp = new OrderableExeApp
            {
                ExecutablePath = @"C:\NonExistent\Discord\app-0.0.1\Discord.exe",
                MatchByProcessName = false
            };
            var processNameApp = new OrderableExeApp
            {
                ExecutablePath = @"C:\NonExistent\v1\custom.exe",
                MatchByProcessName = true
            };
            var missingStaticApp = new OrderableExeApp
            {
                ExecutablePath = @"C:\NonExistent\Static\missing.exe",
                MatchByProcessName = false
            };

            Assert.True(msixApp.Exists);
            Assert.True(electronApp.Exists);
            Assert.True(processNameApp.Exists);
            Assert.False(missingStaticApp.Exists);
        }
    }

    public class NativeProcessTests
    {
        [Fact]
        public void GetProcessFile_ForCurrentProcess_ReturnsValidExistingPath()
        {
            uint pid;
            using (var proc = Process.GetCurrentProcess())
            {
                pid = (uint)proc.Id;
            }

            var path = Native.GetProcessFile(pid);
            Assert.False(string.IsNullOrWhiteSpace(path));
            Assert.True(File.Exists(path), "Expected process executable to exist: " + path);
            Assert.EndsWith(".exe", path, StringComparison.OrdinalIgnoreCase);
        }
    }
}
