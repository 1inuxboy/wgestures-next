// WGestures Next — Modified 2026-12-29: Fail-safe config recovery, restart handoff, UIPI hint, and tray pause/elevation actions.
// Based on WGestures by YingDev (GNU GPL v2.0, see LICENSE).

using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using WGestures.App.Gui.Windows;
using WGestures.App.Migrate;
using WGestures.App.Properties;
using WGestures.Common;
using WGestures.Common.Config.Impl;
using WGestures.Common.OsSpecific.Windows;
using WGestures.Common.Product;
using WGestures.Core;
using WGestures.Core.Impl.Windows;
using WGestures.Core.Persistence.Impl;
using WGestures.Core.Persistence.Impl.Windows;
using WGestures.View.Impl.Windows;
using Timer = System.Windows.Forms.Timer;

namespace WGestures.App
{
    static class Program
    {
        static Mutex mutext;
        static GestureParser gestureParser;

        static PlistConfig config;
        static CanvasWindowGestureView gestureView;

        static readonly IList<IDisposable> componentsToDispose = new List<IDisposable>();
        static SettingsFormController settingsFormController;

        static bool isFirstRun;
        static JsonGestureIntentStore intentStore;
        static Win32GestrueIntentFinder intentFinder;

        static NotifyIcon trayIcon;
        static GlobalHotKeyManager hotkeyMgr;
        static TimedPauseController timedPauseController;
        static ElevatedWindowHintCoordinator elevatedWindowHintCoordinator;
        static SynchronizationContext uiSyncContext;
        static Thread parserThread;
        static volatile bool isExiting;
        static volatile bool isDisposed;
        static readonly object ipcSync = new object();
        static System.IO.Pipes.NamedPipeServerStream activeIpcServer;
        static volatile bool ipcStopping;
        
        //for adding hotkey
        static MenuItem menuItem_pause;

        [STAThread]
        static void Main(string[] args)
        {
            Debug.Listeners.Add(new DetailedConsoleListener());

            int waitPid;
            var hasWaitPid = ElevationHelper.TryGetWaitPidArg(args, out waitPid);
            var isRestartHandoff = hasWaitPid || ElevationHelper.HasWaitForRestartArg(args);

            if (isRestartHandoff)
            {
                if (hasWaitPid && !ElevationHelper.WaitForProcessExit(waitPid, ElevationHelper.DefaultRestartWaitTimeoutMs))
                {
                    MessageBox.Show(
                        "等待旧的 WGestures 实例退出超时，请先关闭旧实例后重试。",
                        Application.ProductName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                if (IsDuplicateInstance(waitForRelease: true))
                {
                    MessageBox.Show(
                        "等待旧的 WGestures 实例退出超时，请先关闭旧实例后重试。",
                        Application.ProductName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }
            }
            else if (IsDuplicateInstance(waitForRelease: false))
            {
                //让主实例打开`设置`
                PostIpcCmd("ShowSettings");
                return;
            }

            AppWideInit();

            try
            {
                //加载配置文件，如果文件不存在或损坏，则加载默认配置文件
                LoadFailSafeConfigFile();
                
                SyncAutoStartState();
                CheckAndDoFirstRunStuff();

                ConfigureComponents();
                StartParserThread();

                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
                GC.WaitForPendingFinalizers();

                //显示托盘图标
                ShowTrayIcon();

                //监听IPC消息
                StartIpcPipe();


                Application.Run();

            }
#if !DEBUG
            catch (Exception e)
            {
                ShowFatalError(e);
            }
#endif
            finally { Dispose(); }

            

        }

        //TODO: refactor out
        static void StartIpcPipe()
        {
            //todo: impl a set of IPC APIs to perform some cmds. eg.Pause/Resume, Quit...
            //todo: Temporay IPC mechanism.
            ipcStopping = false;
            var synCtx = new WindowsFormsSynchronizationContext();//note: won't work with `SynchronizationContext.Current`
            var pipeThread = new Thread(() =>
            {
                while (!ipcStopping)
                {
                    System.IO.Pipes.NamedPipeServerStream server = null;
                    try
                    {
                        server = new System.IO.Pipes.NamedPipeServerStream("WGestures_IPC_API");
                        lock (ipcSync)
                        {
                            if (ipcStopping)
                            {
                                server.Dispose();
                                return;
                            }
                            activeIpcServer = server;
                        }

                        server.WaitForConnection();
                        if (ipcStopping) break;

                        Debug.WriteLine("Clien Connected");
                        using (var reader = new StreamReader(server))
                        {
                            var cmd = reader.ReadLine();
                            Debug.WriteLine("Pipe CMD=" + cmd);

                            if (cmd == "ShowSettings" && !isExiting)
                            {
                                synCtx.Post((s) =>
                                {
                                    if (isExiting) return;
                                    Debug.WriteLine("Thread=" + Thread.CurrentThread.ManagedThreadId);
                                    ShowSettings();
                                }, null);
                            }
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                        if (ipcStopping) break;
                    }
                    catch (IOException)
                    {
                        if (ipcStopping) break;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("IPC pipe error: " + ex.Message);
                        if (ipcStopping) break;
                        Thread.Sleep(200);
                    }
                    finally
                    {
                        lock (ipcSync)
                        {
                            if (ReferenceEquals(activeIpcServer, server))
                            {
                                activeIpcServer = null;
                            }
                        }
                        if (server != null)
                        {
                            try { server.Dispose(); } catch { }
                        }
                    }
                }
            }, maxStackSize: 1) { IsBackground = true };
            pipeThread.Start();
        }

        static void StopIpcPipe()
        {
            ipcStopping = true;
            System.IO.Pipes.NamedPipeServerStream serverToClose;
            lock (ipcSync)
            {
                serverToClose = activeIpcServer;
                activeIpcServer = null;
            }

            if (serverToClose != null)
            {
                try { serverToClose.Dispose(); } catch { }
            }
        }

        static void PostIpcCmd(string cmd, int timeoutMs = 2000)
        {
            try
            {
                using (var pipeClient = new System.IO.Pipes.NamedPipeClientStream(".", "WGestures_IPC_API", System.IO.Pipes.PipeDirection.Out))
                {
                    pipeClient.Connect(timeoutMs);
                    using (var writer = new StreamWriter(pipeClient) { AutoFlush = true })
                    {
                        writer.WriteLine(cmd);
                    }
                }
            }
            catch (TimeoutException)
            {
                Debug.WriteLine("PostIpcCmd timed out: " + cmd);
            }
            catch (IOException ex)
            {
                Debug.WriteLine("PostIpcCmd IO error: " + ex.Message);
            }
        }

        static void StartParserThread()
        {
            parserThread = new Thread(() =>
            {
#if DEBUG
                gestureParser.Start();
#else
                try
                {
                    gestureParser.Start();
                }
                catch (Exception e)
                {
                    ShowFatalError(e);
                }
#endif
            }, maxStackSize: 1) {Name = "Parser线程", Priority = ThreadPriority.Highest, IsBackground = false};
            parserThread.Start();
        }

        static bool IsDuplicateInstance(bool waitForRelease = false)
        {
            const int maxAttempts = 50;
            var attempts = waitForRelease ? maxAttempts : 1;

            for (var i = 0; i < attempts; i++)
            {
                bool createdNew;
                var candidate = new Mutex(true, Constants.Identifier, out createdNew);
                if (createdNew)
                {
                    mutext = candidate;
                    return false;
                }

                candidate.Close();
                if (i + 1 < attempts)
                {
                    Thread.Sleep(100);
                }
            }

            return true;
        }

        static void ReleaseSingleInstanceMutex()
        {
            if (mutext == null) return;
            try
            {
                mutext.ReleaseMutex();
            }
            catch
            {
            }
            finally
            {
                mutext.Close();
                mutext = null;
            }
        }

        static void ShowFatalError(Exception e)
        {
            var frm = new ErrorForm() {Text = Application.ProductName};
            frm.ErrorText = e.ToString();
            frm.ShowDialog();
            Environment.Exit(1);
        }

        static void CheckAndDoFirstRunStuff()
        {
            //是否是第一次运行
             var maybeFirstRun = config.Get<bool?>(ConfigKeys.IsFirstRun);
            isFirstRun = (!maybeFirstRun.HasValue || maybeFirstRun.Value);

            if (isFirstRun)
            {
                //默认值
                config.Set(ConfigKeys.GestureParserEnableHotCorners, true);

                ImportPrevousVersion();

                //强制值
                config.Set(ConfigKeys.IsFirstRun, false);
                config.Set(ConfigKeys.AutoCheckForUpdate, false);
                config.Set(ConfigKeys.AutoStart, true);
                config.Set(ConfigKeys.PathTrackerTriggerButton, (int)(GestureTriggerButton.Right | GestureTriggerButton.Middle | GestureTriggerButton.X));
                
                config.Save();
            
                ShowQuickStartGuide(isFirstRun: true);
            }
        }

        static void AppWideInit()
        {
            Application.EnableVisualStyles();
            Native.SetProcessDPIAware();

            Thread.CurrentThread.IsBackground = false;
            Thread.CurrentThread.Name = "入口线程";

            using (var proc = Process.GetCurrentProcess())
            {
                //高优先级
                proc.PriorityClass = ProcessPriorityClass.High;
            }

            hotkeyMgr = new GlobalHotKeyManager();
        }
        
        static void LoadFailSafeConfigFile()
        {
            var exeDir = Path.GetDirectoryName(Application.ExecutablePath);
            var defaultConfigPath = Path.Combine(exeDir, "defaults", "config.plist");
            var defaultGesturesPath = Path.Combine(exeDir, "defaults", "gestures.wg2");

            FailSafeLoadResult loadResult;
            try
            {
                loadResult = ConfigBackupService.LoadFailSafeConfigs(
                    AppSettings.ConfigFilePath,
                    AppSettings.GesturesFilePath,
                    defaultConfigPath,
                    defaultGesturesPath,
                    AppSettings.ConfigFileVersion,
                    AppSettings.GesturesFileVersion);
            }
            catch (ConfigAccessException ex)
            {
                MessageBox.Show(
                    ex.Message + "\n\n请关闭占用该文件的程序或检查目录读写权限后重新启动 WGestures。",
                    Application.ProductName + " - 无法访问配置文件",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Environment.Exit(1);
                return;
            }

            config = loadResult.Config;
            intentStore = loadResult.IntentStore;

            if (loadResult.HadRecovery)
            {
                MessageBox.Show(
                    ConfigBackupService.FormatRecoveryMessage(loadResult),
                    Application.ProductName + " - 配置文件已自动备份并重置",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }


        static void ImportPrevousVersion()
        {
            try
            {
                //导入先前版本
                var prevConfigAndGestures = MigrateService.ImportPrevousVersion();
                if (prevConfigAndGestures == null) return;

                intentStore.Import(prevConfigAndGestures.GestureIntentStore);
                config.Import(prevConfigAndGestures.Config);

                intentStore.Save();
            }
            catch (MigrateException e)
            {
                //ignore
#if DEBUG
                throw;
#endif
            }
        }

        static void ConfigureComponents()
        {
#region Create Components
            intentFinder = new Win32GestrueIntentFinder(intentStore);
            var pathTracker = new Win32MousePathTracker2();
            gestureParser = new GestureParser(pathTracker, intentFinder);

            gestureView = new CanvasWindowGestureView(gestureParser);

            componentsToDispose.Add(gestureParser);
            componentsToDispose.Add(gestureView);
            componentsToDispose.Add(pathTracker);
            componentsToDispose.Add(hotkeyMgr);
#endregion

#region pathTracker
            pathTracker.DisableInFullscreen = config.Get(ConfigKeys.PathTrackerDisableInFullScreen, true);
            pathTracker.PreferWindowUnderCursorAsTarget = config.Get(ConfigKeys.PathTrackerPreferCursorWindow, false);
            pathTracker.TriggerButton = (GestureTriggerButton)config.Get(ConfigKeys.PathTrackerTriggerButton, GestureTriggerButton.Right);
            pathTracker.InitialValidMove = config.Get(ConfigKeys.PathTrackerInitialValidMove, 4);
            pathTracker.StayTimeout = config.Get(ConfigKeys.PathTrackerStayTimeout, true);
            pathTracker.StayTimeoutMillis = config.Get(ConfigKeys.PathTrackerStayTimeoutMillis, 500);
            pathTracker.InitialStayTimeout = config.Get(ConfigKeys.PathTrackerInitialStayTimeout, true);
            pathTracker.InitialStayTimeoutMillis = config.Get(ConfigKeys.PathTrackerInitialStayTimoutMillis, 150);
            pathTracker.RequestPauseResume += paused => menuItem_pause_Click(null,EventArgs.Empty);
            pathTracker.EnableWindowsKeyGesturing = config.Get(ConfigKeys.EnableWindowsKeyGesturing, false);
            pathTracker.RequestShowHideTray += ToggleTrayIconVisibility ;

            elevatedWindowHintCoordinator = new ElevatedWindowHintCoordinator(
                ElevationHelper.IsCurrentProcessElevated,
                () => config == null || config.Get(ConfigKeys.ShowElevatedWindowHint, true),
                () => !isExiting && trayIcon != null && trayIcon.Visible,
                pid => pid != 0 ? ElevationHelper.IsProcessElevated(pid) : ElevationHelper.IsForegroundWindowElevated(),
                ShowElevatedWindowHintBalloon);
            pathTracker.PathStart += PathTracker_PathStartForElevationHint;
            
#endregion

#region gestureView
            gestureView.ShowPath = config.Get(ConfigKeys.GestureViewShowPath, true);
            gestureView.ShowCommandName = config.Get(ConfigKeys.GestureViewShowCommandName, true);
            gestureView.ViewFadeOut = config.Get(ConfigKeys.GestureViewFadeOut, true);
            gestureView.PathMainColor = Color.FromArgb(config.Get(ConfigKeys.GestureViewMainPathColor, gestureView.PathMainColor.ToArgb()));
            gestureView.PathAlternativeColor = Color.FromArgb(config.Get(ConfigKeys.GestureViewAlternativePathColor, gestureView.PathAlternativeColor.ToArgb()));
            gestureView.PathMiddleBtnMainColor = Color.FromArgb(config.Get(ConfigKeys.GestureViewMiddleBtnMainColor, gestureView.PathMiddleBtnMainColor.ToArgb()));
            gestureView.PathXBtnMainColor = Color.FromArgb(config.Get(ConfigKeys.GestureViewXBtnPathColor, gestureView.PathXBtnMainColor.ToArgb()));
            #endregion

            #region GestureParser
            gestureParser.EnableHotCorners = config.Get(ConfigKeys.GestureParserEnableHotCorners, true);
            gestureParser.Enable8DirGesture = config.Get(ConfigKeys.GestureParserEnable8DirGesture, true);
            gestureParser.EnableRubEdge = config.Get(ConfigKeys.GestureParserEnableRubEdges, true);
            
#endregion
            //HOt key
            hotkeyMgr.HotKeyPreview += HotkeyMgr_HotKeyPreview;
            hotkeyMgr.HotKeyRegistered += HotkeyMgr_Updated;
            hotkeyMgr.HotKeyUnRegistered += HotkeyMgr_Updated;
            byte[] pauseHotKey = null;

            //workaround for bug introduced last version
            try { pauseHotKey = config.Get<byte[]>(ConfigKeys.PauseResumeHotKey, null); } catch(InvalidCastException e)
            {
                Debug.WriteLine(e);
            }
            
            if (pauseHotKey != null && pauseHotKey.Length > 0)
            {
                var hotkey = GlobalHotKeyManager.HotKey.FromBytes(pauseHotKey);

                try
                {
                    hotkeyMgr.RegisterHotKey(ConfigKeys.PauseResumeHotKey, hotkey, null);
                }catch(InvalidOperationException e)
                {
                    Debug.WriteLine(e);

                    //ignore for now ?
                }
                
            }
        }

        private static void HotkeyMgr_Updated(string arg1, GlobalHotKeyManager.HotKey arg2)
        {
            UpdateTray();
        }

        static bool HotkeyMgr_HotKeyPreview(GlobalHotKeyManager mgr, string id, GlobalHotKeyManager.HotKey hk)
        {
            if(id == ConfigKeys.PauseResumeHotKey)
            {
                Debug.WriteLine("HotKey Pressed: " + hk);
                TogglePause();
                //menuItem_pause.Text = string.Format("{0} ({1})", gestureParser.IsPaused ? "继续" : "暂停" ,hk.ToString());

                return true; //Handled
            }

            return false;
        }

        static void TogglePause()
        {
            gestureParser.TogglePause();
        }

        static void ShowTrayIcon()
        {
            uiSyncContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            timedPauseController = new TimedPauseController(
                () => gestureParser.Pause(),
                () =>
                {
                    if (gestureParser != null && gestureParser.IsPaused)
                    {
                        gestureParser.Resume();
                        if (trayIcon != null && trayIcon.Visible)
                        {
                            trayIcon.ShowBalloonTip(3000, Application.ProductName, "临时暂停已到期，手势已自动恢复", ToolTipIcon.Info);
                        }
                    }
                },
                uiSyncContext);
            componentsToDispose.Add(timedPauseController);

            trayIcon = CreateNotifyIcon();
            EventHandler handleBalloon = (sender, args) =>
            {
                var timer = new Timer { Interval = 1000 };
                timer.Tick += (sender_1, args_1) =>
                {
                    timer.Stop();
                    trayIcon.Visible = config.Get(ConfigKeys.TrayIconVisible, true);
                };
                timer.Start();
            };

            trayIcon.BalloonTipClosed += handleBalloon;
            trayIcon.BalloonTipClicked += handleBalloon;
            trayIcon.DoubleClick += (sender, args) => ShowSettings();
            
            if (isFirstRun)
            {
                trayIcon.ShowBalloonTip(1000 * 10, "WGstures在这里", "双击图标打开设置，右击查看菜单", ToolTipIcon.Info);
            }
            else
            {
                var showIcon = config.Get<bool?>(ConfigKeys.TrayIconVisible);
                if (showIcon.HasValue && !showIcon.Value) //隐藏
                {
                    ToggleTrayIconVisibility();
                    //trayIcon.ShowBalloonTip(10* 1000, "WGestures图标将隐藏", "按 Shift+左键+中键 恢复\n再次运行WGestures可打开设置界面", ToolTipIcon.Info);
                }
            }
            //默认禁用向旧站 yingdev.com 的自动更新检查
            if (!string.IsNullOrWhiteSpace(AppSettings.CheckForUpdateUrl) &&
                config.Get<bool?>(ConfigKeys.AutoCheckForUpdate) == true)
            {
                var checkForUpdateTimer = new Timer { Interval = Constants.AutoCheckForUpdateInterval };

                checkForUpdateTimer.Tick += (sender, args) =>
                {
                    checkForUpdateTimer.Stop();
                    ScheduledUpdateCheck(sender, trayIcon);

                };
                checkForUpdateTimer.Start();
            }

            UpdateTray();
        }

#region event handlers
        static void menuItem_settings_Click(object sender, EventArgs eventArgs)
        {
            ShowSettings();
        }

        static void menuItem_pause_Click(object sender, EventArgs eventArgs)
        {
            TogglePause();
        }

        static void BeginGracefulExit()
        {
            isExiting = true;
            StopIpcPipe();
            try { if (gestureParser != null) gestureParser.Stop(); } catch { }
            try
            {
                if (parserThread != null && parserThread.IsAlive && Thread.CurrentThread != parserThread)
                {
                    parserThread.Join(3000);
                }
            }
            catch { }
            try
            {
                if (trayIcon != null)
                {
                    trayIcon.Visible = false;
                    trayIcon.Dispose();
                    trayIcon = null;
                }
            }
            catch { }
            // Do not dispose hotkeyMgr or release single-instance Mutex here:
            // Application.ExitThread() unwinds to Main()'s finally { Dispose(); },
            // which disposes componentsToDispose (including hotkeyMgr) once and releases Mutex last.
            Application.ExitThread();
        }

        static void menuItem_restart_Click(object sender, EventArgs eventArgs)
        {
            try
            {
                var args = ElevationHelper.BuildWaitForRestartArguments(Process.GetCurrentProcess().Id);
                Process.Start(Application.ExecutablePath, args);
                BeginGracefulExit();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "重新启动失败：" + ex.Message,
                    Application.ProductName,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        static void menuItem_restartAsAdmin_Click(object sender, EventArgs eventArgs)
        {
            RestartAsAdministrator();
        }

        static void RestartAsAdministrator()
        {
            string errorMessage;
            var result = ElevationHelper.TryRestartAsAdministrator(
                Application.ExecutablePath,
                Process.GetCurrentProcess().Id,
                out errorMessage);
            if (result == ElevationRestartResult.Started)
            {
                BeginGracefulExit();
                return;
            }

            if (result == ElevationRestartResult.Failed && !string.IsNullOrWhiteSpace(errorMessage))
            {
                MessageBox.Show(
                    "以管理员身份重启失败：" + errorMessage,
                    Application.ProductName,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        static void PathTracker_PathStartForElevationHint(PathEventArgs args)
        {
            try
            {
                if (isExiting || elevatedWindowHintCoordinator == null || args == null || args.Context == null) return;
                elevatedWindowHintCoordinator.TryNotifyIfElevatedTarget(args.Context.ProcId);
            }
            catch
            {
                // Never propagate UI hint errors back to the gesture hook/parser thread.
            }
        }

        static bool ShowElevatedWindowHintBalloon(Action<bool> onCompleted)
        {
            if (isExiting || trayIcon == null || !trayIcon.Visible)
            {
                return false;
            }

            Action show = () =>
            {
                var shown = false;
                try
                {
                    if (!isExiting && trayIcon != null && trayIcon.Visible)
                    {
                        trayIcon.ShowBalloonTip(
                            6000,
                            Application.ProductName,
                            ElevationHelper.ElevatedWindowHintMessage,
                            ToolTipIcon.Info);
                        shown = true;
                    }
                }
                catch
                {
                    // Ignore tray/UI disposal races during exit or icon hide.
                    shown = false;
                }
                finally
                {
                    try { onCompleted?.Invoke(shown); } catch { }
                }
            };

            try
            {
                if (uiSyncContext != null && SynchronizationContext.Current != uiSyncContext)
                {
                    uiSyncContext.Post(_ => show(), null);
                }
                else
                {
                    show();
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        static void menuItem_exit_Click(object sender, EventArgs e)
        {
            BeginGracefulExit();
        }


#endregion

        //仅在启动一段时间后检查一次更新，
        static void ScheduledUpdateCheck(object sender, NotifyIcon tray)
        {
            if (string.IsNullOrWhiteSpace(AppSettings.CheckForUpdateUrl)) return;
            if (!config.Get<bool>(ConfigKeys.AutoCheckForUpdate)) return;
            
            var checker = new VersionChecker(AppSettings.CheckForUpdateUrl);
            checker.Finished += info =>
            {
                var whatsNew = info.WhatsNew.Length > 50 ? info.WhatsNew.Substring(0, 50) : info.WhatsNew;
                
                if (info.Version != Application.ProductVersion)
                {
                    tray.BalloonTipClicked += (o, args) =>
                    {
                        if (info.Version == Application.ProductVersion) return;
                        using (var frm = new UpdateInfoForm(ConfigurationManager.AppSettings.Get(Constants.ProductHomePageAppSettingKey), info))
                        {
                            frm.ShowDialog();
                            tray.Visible = config.Get(ConfigKeys.TrayIconVisible, true);
                        }
                    };
                    if (!tray.Visible)
                    {
                        tray.Visible = true;
                    }
                    
                    tray.ShowBalloonTip(1000 * 15, Application.ProductName + "新版本可用!", "版本:" + info.Version + "\n" + whatsNew, ToolTipIcon.Info);
                }

                checker.Dispose();
                checker = null;

                GC.Collect();
            };
            checker.ErrorHappened += e =>
            {
                Debug.WriteLine("Program.ScheduledUpdateCheck Error:" + e.Message);
                checker.Dispose();
                checker = null;

                GC.Collect();
            };

            checker.CheckAsync();
        }

        [Obsolete]
        static void ToggleTrayIconVisibility()
        {            
            //如果图标当前可见， 而config中设置的值是不可见， 则说明是临时显示; 如果不是临时显示， 才需要修改config
            if (!(trayIcon.Visible && !config.Get(ConfigKeys.TrayIconVisible, true)))
            {
                config.Set(ConfigKeys.TrayIconVisible, !trayIcon.Visible);
                config.Save();
            }

            if(trayIcon.Visible)
            {
                trayIcon.ShowBalloonTip(10*1000, "WGestures图标将隐藏", "按 Shift+左键+中键 恢复显示\n再次运行程序可打开设置界面", ToolTipIcon.Info);
             }else
            {
                trayIcon.Visible = true;
            }
        }

        static void ShowSettings()
        {
            if (settingsFormController != null)
            {
                settingsFormController.BringToFront();
                return;
            }
            using (settingsFormController = new SettingsFormController(config, gestureParser,
                (Win32MousePathTracker2)gestureParser.PathTracker, intentStore, gestureView, hotkeyMgr))
            {
                //进程如果优先为Hight，设置窗口上执行手势会响应非常迟钝（原因不明）
               //using (var proc = Process.GetCurrentProcess()) proc.PriorityClass = ProcessPriorityClass.Normal;
                settingsFormController.ShowDialog();
                //using (var proc = Process.GetCurrentProcess()) proc.PriorityClass = ProcessPriorityClass.High;
            }
            settingsFormController = null;
        }

        //用配置信息去同步自启动
        static void SyncAutoStartState()
        {
            var conf = config.Get<bool>(ConfigKeys.AutoStart, true);

            try
            {
                //可能被杀毒软件阻止
                if (conf)
                {
                    if (isFirstRun || !AutoStarter.IsRegistered(Constants.Identifier, Application.ExecutablePath))
                    {
                        AutoStarter.Register(Constants.Identifier, Application.ExecutablePath);
                    }
                }
                else
                {
                    if (isFirstRun || AutoStarter.ShortcutExists(Constants.Identifier))
                    {
                        AutoStarter.Unregister(Constants.Identifier);
                    }
                }
            }
            catch (Exception)
            {
#if DEBUG
                throw;
#endif
            }
        }

        static void ShowQuickStartGuide(bool isFirstRun=false)
        {
            var t = new Thread(() =>
            {
                bool createdNew;
                var mut = new Mutex(true, Constants.Identifier + "QuickStartGuideWindow", out createdNew);
                if (!createdNew) return;
                
                using (var frm = new QuickStartGuideForm())
                {
                    Application.Run(frm);
                    mut.Close();
                }

                if(isFirstRun)
                {
                    //Open again to show settings
                    //Process.Start(Application.ExecutablePath);
                }

                GC.Collect();
            }) { IsBackground = true };

            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        static string GetPauseResumeHotkeyString()
        {
            var hk = hotkeyMgr.GetRegisteredHotKeyById(ConfigKeys.PauseResumeHotKey);

            if (hk != null) return hk.Value.ToString();

            return "";
        }

        static void PauseTemporarily(TimeSpan duration)
        {
            if (timedPauseController == null) return;
            timedPauseController.PauseFor(duration);
            UpdateTray();
            if (trayIcon != null && trayIcon.Visible)
            {
                trayIcon.ShowBalloonTip(3000, Application.ProductName,
                    string.Format("已临时暂停 {0} 分钟，到期后自动恢复", (int)duration.TotalMinutes),
                    ToolTipIcon.Info);
            }
        }

        static NotifyIcon CreateNotifyIcon()
        {
            var notifyIcon = new NotifyIcon();
            notifyIcon.Text = Application.ProductName + " " + Application.ProductVersion;

            var contextMenu1 = new ContextMenu();

            var menuItem_exit = new MenuItem() { Text = "退出" };
            menuItem_exit.Click += menuItem_exit_Click;

            menuItem_pause = new MenuItem() { Text = "暂停" };
            menuItem_pause.Click += menuItem_pause_Click;

            var menuItem_pause5m = new MenuItem("5 分钟");
            menuItem_pause5m.Click += (sender, args) => PauseTemporarily(TimeSpan.FromMinutes(5));
            var menuItem_pause15m = new MenuItem("15 分钟");
            menuItem_pause15m.Click += (sender, args) => PauseTemporarily(TimeSpan.FromMinutes(15));
            var menuItem_pause30m = new MenuItem("30 分钟");
            menuItem_pause30m.Click += (sender, args) => PauseTemporarily(TimeSpan.FromMinutes(30));
            var menuItem_tempPause = new MenuItem("临时暂停", new[] { menuItem_pause5m, menuItem_pause15m, menuItem_pause30m });

            var menuItem_restart = new MenuItem() { Text = "重新启动" };
            menuItem_restart.Click += menuItem_restart_Click;

            var isElevated = ElevationHelper.IsCurrentProcessElevated();
            MenuItem menuItem_elevationEntry;
            if (isElevated)
            {
                menuItem_elevationEntry = new MenuItem("当前状态: 管理员权限") { Enabled = false, Checked = true };
            }
            else
            {
                menuItem_elevationEntry = new MenuItem("以管理员身份重启 (用于高权限窗口)");
                menuItem_elevationEntry.Click += menuItem_restartAsAdmin_Click;
            }

            var menuItem_settings = new MenuItem() { Text = "设置" };
            menuItem_settings.Click += menuItem_settings_Click;

            var menuItem_showQuickStart = new MenuItem() { Text = "快速入门" };
            menuItem_showQuickStart.Click += (sender, args) => ShowQuickStartGuide();

            /*var menuItem_toggleTray = new MenuItem() { Text = "隐藏 (Shift + 左键 + 中键)" };
            menuItem_toggleTray.Click += (sender, args) =>
            {
               ToggleTrayIconVisibility();
            };*/

            contextMenu1.MenuItems.AddRange(new[] { /*menuItem_toggleTray, */
                menuItem_pause,
                menuItem_tempPause,
                new MenuItem("-"),
                menuItem_restart,
                menuItem_elevationEntry,
                new MenuItem("-"),
                menuItem_settings,
                menuItem_showQuickStart,
                new MenuItem("-"),
                menuItem_exit
            });
            notifyIcon.Icon = Resources.trayIcon;
            //notifyIcon.Text = Application.ProductName;
            notifyIcon.ContextMenu = contextMenu1;
            notifyIcon.Visible = true;
            
            //todo: move out
            gestureParser.StateChanged += GestureParser_StateChanged;


            return notifyIcon;
        }

        private static void GestureParser_StateChanged(GestureParser.State s)
        {
            if (s != GestureParser.State.PAUSED && timedPauseController != null)
            {
                timedPauseController.CancelPendingResume();
            }

            if (uiSyncContext != null && SynchronizationContext.Current != uiSyncContext)
            {
                uiSyncContext.Post(_ => UpdateTray(), null);
            }
            else
            {
                UpdateTray();
            }
        }

        private static void UpdateTray()
        {
            if (trayIcon == null) return;

            var hotKeyStr = GetPauseResumeHotkeyString();
            hotKeyStr = string.IsNullOrEmpty(hotKeyStr) ? "" : string.Format("({0})", hotKeyStr);
            var adminSuffix = ElevationHelper.IsCurrentProcessElevated() ? " [管理员]" : "";
            if (gestureParser.IsPaused)
            {
                var resumeAt = timedPauseController != null ? timedPauseController.ResumeAtUtc : null;
                if (resumeAt.HasValue)
                {
                    var localTime = resumeAt.Value.ToLocalTime().ToString("HH:mm");
                    menuItem_pause.Text = string.Format("继续 (至 {0}) {1}", localTime, hotKeyStr).TrimEnd();
                    trayIcon.Text = string.Format("{0} (已暂停至 {1}){2}", Application.ProductName, localTime, adminSuffix);
                }
                else
                {
                    menuItem_pause.Text = ("继续 " + hotKeyStr).TrimEnd();
                    trayIcon.Text = Application.ProductName + " " + Application.ProductVersion + " (已暂停)" + adminSuffix;
                }
                trayIcon.Icon = Resources.trayIcon_bw;
            }
            else
            {
                menuItem_pause.Text = ("暂停 " + hotKeyStr).TrimEnd();
                trayIcon.Text = Application.ProductName + " " + Application.ProductVersion + adminSuffix;
                trayIcon.Icon = Resources.trayIcon;
            }
        }

        static void Warning360Safe()
        {
            var proc360 = Process.GetProcessesByName("360Safe");
            var proc360Tray = Process.GetProcessesByName("360Tray");
            
            if(proc360.Length + proc360Tray.Length > 0)
            {
                using (var warn = new Warn360())
                {
                    warn.ShowDialog();
                }
            }
        }

        static void Dispose()
        {
            if (isDisposed) return;
            isDisposed = true;
            isExiting = true;
            StopIpcPipe();
            try
            {
                try { if (gestureParser != null) gestureParser.Stop(); } catch { }
                try
                {
                    if (parserThread != null && parserThread.IsAlive && Thread.CurrentThread != parserThread)
                    {
                        parserThread.Join(3000);
                    }
                }
                catch { }

                try
                {
                    if (trayIcon != null)
                    {
                        trayIcon.Visible = false;
                        trayIcon.Dispose();
                        trayIcon = null;
                    }
                }
                catch { }

                foreach (var disposable in componentsToDispose)
                {
                    if (disposable != null)
                    {
                        try { disposable.Dispose(); } catch { }
                    }
                }

                componentsToDispose.Clear();
                hotkeyMgr = null;
                Resources.ResourceManager.ReleaseAllResources();
            }
            finally
            {
                ReleaseSingleInstanceMutex();
                Environment.Exit(0);
            }
        }
    }
}
