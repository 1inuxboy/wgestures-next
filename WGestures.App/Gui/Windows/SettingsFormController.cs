// WGestures Next — Modified 2026-12-29: Transactional ZIP backup/restore with full snapshot replacement and runtime re-apply.
// Based on WGestures by YingDev (GNU GPL v2.0, see LICENSE).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using WGestures.App.Gui.Windows.CommandViews;
using WGestures.App.Migrate;
using WGestures.Common;
using WGestures.Common.Annotation;
using WGestures.Common.Config;
using WGestures.Common.OsSpecific.Windows;
using WGestures.Common.Product;
using WGestures.Core;
using WGestures.Core.Annotations;
using WGestures.Core.Commands.Impl;
using WGestures.Core.Impl.Windows;
using WGestures.Core.Persistence;
using WGestures.Core.Persistence.Impl;
using WGestures.View.Impl.Windows;

namespace WGestures.App.Gui.Windows
{
    internal class SettingsFormController : IDisposable, INotifyPropertyChanged
    {
        private Form _form;

        public bool IsDisposed { get; private set; }

        private IConfig _config;
        private GestureParser _parser;
        private Win32MousePathTracker2 _pathTracker;
        private JsonGestureIntentStore _intentStore;
        private CanvasWindowGestureView _gestureView;
        private GlobalHotKeyManager _hotkeyMgr;

        public SettingsFormController(IConfig config, GestureParser parser,
            Win32MousePathTracker2 pathTracker, JsonGestureIntentStore intentStore,
            CanvasWindowGestureView gestureView, GlobalHotKeyManager hotkeyMgr)
        {
            _config = config;
            _parser = parser;
            _pathTracker = pathTracker;
            _intentStore = intentStore;
            _gestureView = gestureView;
            _hotkeyMgr = hotkeyMgr;

            #region 初始化支持的命令和命令视图
            //Add Command Types
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(DoNothingCommand)), typeof(DoNothingCommand));
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(HotKeyCommand)), typeof(HotKeyCommand));
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(WebSearchCommand)), typeof(WebSearchCommand));
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(WindowControlCommand)), typeof(WindowControlCommand));
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(TaskSwitcherCommand)), typeof(TaskSwitcherCommand));
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(OpenFileCommand)), typeof(OpenFileCommand));
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(SendTextCommand)), typeof(SendTextCommand));
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(GotoUrlCommand)), typeof(GotoUrlCommand));
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(CmdCommand)), typeof(CmdCommand));
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(ScriptCommand)), typeof(ScriptCommand));

            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(PauseWGesturesCommand)), typeof(PauseWGesturesCommand));
            SupportedCommands.Add(NamedAttribute.GetNameOf(typeof(ChangeAudioVolumeCommand)), typeof(ChangeAudioVolumeCommand));
            
            CommandViewFactory.Register<OpenFileCommand, OpenFileCommandView>();
            CommandViewFactory.Register<DoNothingCommand, GeneralNoParameterCommandView>();
            CommandViewFactory.Register<HotKeyCommand, HotKeyCommandView>();
            CommandViewFactory.Register<GotoUrlCommand, GotoUrlCommandView>();
            CommandViewFactory.Register<PauseWGesturesCommand, GeneralNoParameterCommandView>();
            CommandViewFactory.Register<WebSearchCommand, WebSearchCommandView>();
            CommandViewFactory.Register<WindowControlCommand, WindowControlCommandView>();
            CommandViewFactory.Register<CmdCommand, CmdCommandView>();
            CommandViewFactory.Register<SendTextCommand, SendTextCommandView>();
            CommandViewFactory.Register<TaskSwitcherCommand, TaskSwitcherCommandView>();
            CommandViewFactory.Register<ScriptCommand, ScriptCommandView>();
            CommandViewFactory.Register<ChangeAudioVolumeCommand, GeneralNoParameterCommandView>();
            #endregion

            #region Hotcorner 
            SupportedHotCornerCommands.Add(NamedAttribute.GetNameOf(typeof(DoNothingCommand)), typeof(DoNothingCommand));
            SupportedHotCornerCommands.Add(NamedAttribute.GetNameOf(typeof(HotKeyCommand)), typeof(HotKeyCommand));
            SupportedHotCornerCommands.Add(NamedAttribute.GetNameOf(typeof(CmdCommand)), typeof(CmdCommand));

            HotCornerCommandViewFactory.Register<DoNothingCommand, GeneralNoParameterCommandView>();
            HotCornerCommandViewFactory.Register<HotKeyCommand, HotKeyCommandView>();
            HotCornerCommandViewFactory.Register<CmdCommand, CmdCommandView>();
            #endregion

            _form = new SettingsForm(this);
        }


        #region tab1 Config Items
        
        public IConfig Config { get { return _config; } }

        public GlobalHotKeyManager.HotKey? PauseResumeHotkey
        {
            get
            {
                return _hotkeyMgr.GetRegisteredHotKeyById(ConfigKeys.PauseResumeHotKey);
            }

            set
            {
                try
                {
                    ApplyPauseResumeHotKey(
                        value,
                        PauseResumeHotkey,
                        hk => _hotkeyMgr.RegisterHotKey(ConfigKeys.PauseResumeHotKey, hk, null),
                        () => _hotkeyMgr.UnRegisterHotKey(ConfigKeys.PauseResumeHotKey),
                        bytes => _config.Set(ConfigKeys.PauseResumeHotKey, bytes),
                        throwOnConflict: true);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        ex.Message,
                        Application.ProductName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }

                OnPropertyChanged("PauseResumeHotKey");
            }
        }

        internal static void ApplyPauseResumeHotKey(
            GlobalHotKeyManager.HotKey? target,
            GlobalHotKeyManager.HotKey? current,
            Func<GlobalHotKeyManager.HotKey, bool> registerHotKey,
            Action unregisterHotKey,
            Action<byte[]> setConfigBytes,
            bool throwOnConflict)
        {
            if (target != null)
            {
                if (current != null && target.Value.Equals(current.Value))
                {
                    setConfigBytes(target.Value.ToBytes());
                    return;
                }

                if (!registerHotKey(target.Value))
                {
                    // GlobalHotKeyManager unregisters the old key before attempting the new one; restore prior key if any.
                    var restoredOld = true;
                    if (current != null)
                    {
                        restoredOld = registerHotKey(current.Value);
                    }

                    var message = restoredOld
                        ? "暂停/继续快捷键已被其他程序占用，注册失败。"
                        : "暂停/继续快捷键已被其他程序占用，且恢复原快捷键失败。";
                    if (throwOnConflict)
                    {
                        throw new InvalidOperationException(message);
                    }
                    return;
                }

                setConfigBytes(target.Value.ToBytes());
            }
            else
            {
                if (current != null)
                {
                    unregisterHotKey();
                }

                setConfigBytes(new byte[0]);
            }
        }

        /// <summary>
        /// 获取或设置是否开机自动运行
        /// </summary>
        public bool AutoStart
        {
            get
            {
                var config = _config.Get<bool>(ConfigKeys.AutoStart, true);
                return config;
            }
            set
            {
                if (value == AutoStart) return;

                try
                {
                    if (value) AutoStarter.Register(Constants.Identifier, Application.ExecutablePath);
                    else AutoStarter.Unregister(Constants.Identifier);

                    _config.Set(ConfigKeys.AutoStart, value);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        "更新开机自启动状态失败：" + ex.Message,
                        Application.ProductName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }

                OnPropertyChanged("AutoStart");
            }
        }
        /// <summary>
        /// 获取或设置是否自动检查更新
        /// </summary>
        public bool AutoCheckForUpdate
        {
            get { return _config.Get<bool>(ConfigKeys.AutoCheckForUpdate, false); }
            set
            {
                if (value == AutoCheckForUpdate) return;

                _config.Set(ConfigKeys.AutoCheckForUpdate, value);

                OnPropertyChanged("AutoCheckForUpdate");
            }
        }
        /// <summary>
        /// 获取或设置哪一个鼠标按键作为手势键
        /// </summary>
        public GestureTriggerButton PathTrackerTriggerButton
        {
            get
            {
                return _pathTracker.TriggerButton;
            }

            set
            {
                if (value == PathTrackerTriggerButton) return;
                _pathTracker.TriggerButton = value;

                _config.Set(ConfigKeys.PathTrackerTriggerButton, (int)_pathTracker.TriggerButton);

                OnPropertyChanged("PathTrackerTriggerButton");
            }
        }

        public bool PathTrackerEnableWinKeyGesturing
        {
            get { return _pathTracker.EnableWindowsKeyGesturing; }
            set
            {
                Debug.WriteLine("Win: " + value);
                if (value == PathTrackerEnableWinKeyGesturing) return;
                _pathTracker.EnableWindowsKeyGesturing = value;

                _config.Set(ConfigKeys.EnableWindowsKeyGesturing, value);
                OnPropertyChanged("PathTrackerEnableWinKeyGesturing");
            }
        }

        public bool GestureParserEnable8DirGesture
        {
            get { return _parser.Enable8DirGesture; }
            set
            {
                if (value == _parser.Enable8DirGesture) return;
                _parser.Enable8DirGesture = value;
                _config.Set(ConfigKeys.GestureParserEnable8DirGesture, value);
                OnPropertyChanged("GestureParserEnable8DirGesture");
            }
        }

        /// <summary>
        /// 获取或设置出示有效移动距离
        /// </summary>
        public int PathTrackerInitialValidMove
        {
            get { return _pathTracker.InitialValidMove; }
            set
            {
                if (value == PathTrackerInitialValidMove) return;

                _pathTracker.InitialValidMove = value;
                _config.Set(ConfigKeys.PathTrackerInitialValidMove, _pathTracker.InitialValidMove);

                OnPropertyChanged("PathTrackerInitialValidMove");
            }
        }

        public bool PathTrackerInitialStayTimeout
        {
            get { return _pathTracker.InitialStayTimeout; }
            set
            {
                if (value == PathTrackerInitialStayTimeout) return;

                _pathTracker.InitialStayTimeout = value;
                _config.Set(ConfigKeys.PathTrackerInitialStayTimeout, value);

                OnPropertyChanged("PathTrackerInitialStayTimeout");
            }
        }

        public int PathTrackerInitalStayTimeoutMillis
        {
            get { return _pathTracker.InitialStayTimeoutMillis; }
            set
            {
                if (value == PathTrackerInitalStayTimeoutMillis) return;

                _pathTracker.InitialStayTimeoutMillis = value;
                _config.Set(ConfigKeys.PathTrackerInitialStayTimoutMillis, value);

                OnPropertyChanged("PathTrackerInitalStayTimeoutMillis");
            }
        }

        public bool PathTrackerDisableInFullScreen
        {
            get { return _pathTracker.DisableInFullscreen; }
            set
            {
                if (value == PathTrackerDisableInFullScreen) return;

                _pathTracker.DisableInFullscreen = value;
                _config.Set(ConfigKeys.PathTrackerDisableInFullScreen, value);

                OnPropertyChanged("PathTrackerDisableInFullScreen");
            }
        }

        /// <summary>
        /// 获取或设置鼠标是否允许停留超时
        /// </summary>
        public bool PathTrackerStayTimeout
        {
            get { return _pathTracker.StayTimeout; }
            set
            {
                if (value == PathTrackerStayTimeout) return;

                _pathTracker.StayTimeout = value;
                _config.Set(ConfigKeys.PathTrackerStayTimeout, _pathTracker.StayTimeout);

                OnPropertyChanged("PathTrackerStayTimeout");
            }
        }
        /// <summary>
        /// 获取或设置停留超时的时间（毫秒）
        /// </summary>
        public int PathTrackerStayTimeoutMillis
        {
            get { return _pathTracker.StayTimeoutMillis; }
            set
            {
                if (value == PathTrackerStayTimeoutMillis) return;

                _pathTracker.StayTimeoutMillis = value;
                _config.Set(ConfigKeys.PathTrackerStayTimeoutMillis, _pathTracker.StayTimeoutMillis);

                OnPropertyChanged("PathTrackerStayTimeoutMillis");
            }
        }

        public bool PathTrackerPreferCursorWindow
        {
            get 
            {
                return _pathTracker.PreferWindowUnderCursorAsTarget;
            }
            set 
            {
                if (value == PathTrackerPreferCursorWindow) return;
                _pathTracker.PreferWindowUnderCursorAsTarget = value;
                _config.Set(ConfigKeys.PathTrackerPreferCursorWindow, value);

                OnPropertyChanged("PathTrackerPreferCursorWindow");
            }
        }
        /// <summary>
        /// 获取或设置是否显示手势路径
        /// </summary>
        public bool GestureViewShowPath
        {
            get { return _gestureView.ShowPath; }
            set
            {
                if (value == GestureViewShowPath) return;

                _gestureView.ShowPath = value;
                _config.Set(ConfigKeys.GestureViewShowPath, value);

                OnPropertyChanged("GestureViewShowPath");
            }
        }
        /// <summary>
        /// 获取或设置是否显示手示意图名称
        /// </summary>
        public bool GestureViewShowCommandName
        {
            get { return _gestureView.ShowCommandName; }
            set
            {
                if (value == GestureViewShowCommandName) return;

                _gestureView.ShowCommandName = value;
                _config.Set(ConfigKeys.GestureViewShowCommandName, value);

                OnPropertyChanged("GestureViewShowCommandName");
            }
        }
        /// <summary>
        /// 获取或设置是否在手势执行后视图淡出
        /// </summary>
        public bool GestureViewFadeOut
        {
            get { return _gestureView.ViewFadeOut; }
            set
            {
                if (value == GestureViewFadeOut) return;

                _gestureView.ViewFadeOut = value;
                _config.Set(ConfigKeys.GestureViewFadeOut, value);

                OnPropertyChanged("GestureViewFadeOut");
            }
        }
        /// <summary>
        /// 获取或设置手势被识别时轨迹显示的颜色
        /// </summary>
        public Color GestureViewMainPathColor
        {
            get { return _gestureView.PathMainColor; }
            set
            {
                if (value == GestureViewMainPathColor) return;

                _gestureView.PathMainColor = value;
                _config.Set(ConfigKeys.GestureViewMainPathColor, value.ToArgb());

                OnPropertyChanged("GestureViewMainPathColor");
            }
        }
        /// <summary>
        /// 获取或设置手势为被识别时轨迹的颜色
        /// </summary>
        public Color GestureViewAlternativePathColor
        {
            get { return _gestureView.PathAlternativeColor; }
            set
            {
                if (value == GestureViewAlternativePathColor) return;

                _gestureView.PathAlternativeColor = value;
                _config.Set(ConfigKeys.GestureViewAlternativePathColor, value.ToArgb());

                OnPropertyChanged("GestureViewAlternativePathColor");
            }
        }

        public Color GestureViewMiddleBtnMainColor
        {
            get { return _gestureView.PathMiddleBtnMainColor; }
            set
            {
                if (value == GestureViewMiddleBtnMainColor) return;

                _gestureView.PathMiddleBtnMainColor = value;
                _config.Set(ConfigKeys.GestureViewMiddleBtnMainColor, value.ToArgb());

                OnPropertyChanged("GestureViewMiddleBtnMainColor");
            }
        }

        public Color GestureVieXBtnMainColor
        {
            get { return _gestureView.PathXBtnMainColor; }
            set
            {
                if (value == GestureVieXBtnMainColor) return;

                _gestureView.PathXBtnMainColor = value;
                _config.Set(ConfigKeys.GestureViewXBtnPathColor, value.ToArgb());

                OnPropertyChanged("GestureVieXBtnMainColor");
            }
        }
        #endregion

        #region migrate methods

        internal void ExportTo(string filePath)
        {
            MigrateService.ExportTo(filePath);
        }

        internal void ExportZipBackup(string zipFilePath)
        {
            ConfigBackupService.ExportZipBackup(zipFilePath);
        }

        internal ZipRestoreResult RestoreFromZipBackup(string zipFilePath)
        {
            return RestoreAndApplyTransaction(
                zipFilePath,
                AppSettings.ConfigFilePath,
                AppSettings.GesturesFilePath,
                AppSettings.ConfigFileVersion,
                AppSettings.GesturesFileVersion,
                _config,
                _intentStore,
                () => ReApplyConfig(forceSyncAutoStart: true, throwOnAutoStartError: true),
                () => _config.Save(),
                () => _intentStore.Save(),
                () => OnPropertyChanged("IntentStore"));
        }

        internal static ZipRestoreResult RestoreAndApplyTransaction(
            string zipFilePath,
            string targetConfigPath,
            string targetGesturesPath,
            string expectedConfigVersion,
            string expectedGesturesVersion,
            IConfig liveConfig,
            JsonGestureIntentStore liveIntentStore,
            Action reApplyConfig,
            Action saveConfig,
            Action saveIntentStore,
            Action onIntentStoreChanged,
            DateTime? timestamp = null,
            Func<string, Dictionary<string, object>, JsonGestureIntentStore, DateTime, string> inMemoryBackupWriter = null)
        {
            // 1. Validate ZIP before writing any backup or touching active files
            try
            {
                ConfigBackupService.ValidateZipBackup(zipFilePath, expectedConfigVersion, expectedGesturesVersion);
            }
            catch (Exception ex)
            {
                throw new ZipRestoreException(
                    "validation",
                    ex.Message,
                    diskModified: false,
                    rollbackAttempted: false,
                    rollbackSucceeded: true,
                    previousConfigBackupPath: null,
                    previousGesturesBackupPath: null,
                    innerException: ex);
            }

            var now = timestamp ?? DateTime.Now;
            var dictConfig = liveConfig as WGestures.Common.Config.AbstractDictConfig;
            var previousConfigSnapshot = dictConfig != null ? dictConfig.CloneEntries() : null;

            JsonGestureIntentStore previousIntentSnapshot = null;
            if (liveIntentStore != null)
            {
                previousIntentSnapshot = liveIntentStore.CreateDeepSnapshot();
            }

            // 2. Write BOTH user-facing in-memory backup snapshots BEFORE touching active disk files.
            //    If either snapshot write fails, abort immediately without modifying active files or swallowing the error.
            var writer = inMemoryBackupWriter ?? ((path, cfg, store, ts) =>
                ConfigBackupService.CreateInMemoryBackupFile(path, cfg, store, ts));

            string userConfigBackupPath = null;
            string userGesturesBackupPath = null;
            try
            {
                if (previousConfigSnapshot != null)
                {
                    userConfigBackupPath = writer(targetConfigPath, previousConfigSnapshot, null, now);
                }

                if (previousIntentSnapshot != null)
                {
                    userGesturesBackupPath = writer(targetGesturesPath, null, previousIntentSnapshot, now);
                }
            }
            catch (Exception ex)
            {
                ConfigBackupService.SafeDeleteFile(userConfigBackupPath);
                ConfigBackupService.SafeDeleteFile(userGesturesBackupPath);
                throw new ZipRestoreException(
                    "backup",
                    "备份当前内存配置失败：" + ex.Message,
                    diskModified: false,
                    rollbackAttempted: false,
                    rollbackSucceeded: true,
                    previousConfigBackupPath: null,
                    previousGesturesBackupPath: null,
                    innerException: ex);
            }

            // 3. Replace active disk files using separate internal on-disk rollback copies so they never collide with user backups.
            ZipRestoreResult diskResult;
            try
            {
                diskResult = ConfigBackupService.RestoreFromZipBackup(
                    zipFilePath,
                    targetConfigPath,
                    targetGesturesPath,
                    expectedConfigVersion,
                    expectedGesturesVersion,
                    now,
                    useTempRollbackBackups: true);
            }
            catch (ZipRestoreException zex)
            {
                throw new ZipRestoreException(
                    zex.Phase,
                    zex.Message,
                    zex.DiskModified,
                    zex.RollbackAttempted,
                    zex.RollbackSucceeded,
                    previousConfigBackupPath: userConfigBackupPath ?? zex.PreviousConfigBackupPath,
                    previousGesturesBackupPath: userGesturesBackupPath ?? zex.PreviousGesturesBackupPath,
                    innerException: zex.InnerException ?? zex);
            }

            // 4. Apply restored config & gestures to runtime/memory; roll back both disk (from untouched internal rollback copies)
            //    and memory (from deep snapshots) if any step fails.
            try
            {
                if (dictConfig != null)
                {
                    dictConfig.ReplaceWith(diskResult.Config);
                }
                else
                {
                    liveConfig.Import(diskResult.Config);
                }

                reApplyConfig?.Invoke();
                saveConfig?.Invoke();

                liveIntentStore.Import(diskResult.IntentStore, replace: true);
                saveIntentStore?.Invoke();
                onIntentStoreChanged?.Invoke();

                // Clean up internal on-disk rollback copies now that the transaction committed.
                ConfigBackupService.SafeDeleteFile(diskResult.PreviousConfigBackupPath);
                ConfigBackupService.SafeDeleteFile(diskResult.PreviousGesturesBackupPath);

                return new ZipRestoreResult(
                    diskResult.Config,
                    diskResult.IntentStore,
                    userConfigBackupPath,
                    userGesturesBackupPath,
                    diskResult.ConfigOriginallyExisted,
                    diskResult.GesturesOriginallyExisted);
            }
            catch (Exception ex)
            {
                var rollbackSucceeded = true;
                string rollbackError = null;

                try
                {
                    if (dictConfig != null && previousConfigSnapshot != null)
                    {
                        dictConfig.RestoreEntries(previousConfigSnapshot);
                    }

                    if (previousIntentSnapshot != null)
                    {
                        liveIntentStore.Import(previousIntentSnapshot, replace: true);
                    }
                    else if (diskResult.GesturesOriginallyExisted &&
                             !string.IsNullOrEmpty(diskResult.PreviousGesturesBackupPath) &&
                             System.IO.File.Exists(diskResult.PreviousGesturesBackupPath))
                    {
                        var rebuilt = new JsonGestureIntentStore(diskResult.PreviousGesturesBackupPath, expectedGesturesVersion);
                        liveIntentStore.Import(rebuilt, replace: true);
                    }

                    reApplyConfig?.Invoke();
                }
                catch (Exception memEx)
                {
                    rollbackSucceeded = false;
                    rollbackError = "内存/运行状态回滚失败: " + memEx.Message;
                }

                string diskRollbackError;
                if (!ConfigBackupService.TryRollbackFiles(
                    targetConfigPath,
                    diskResult.ConfigOriginallyExisted,
                    diskResult.PreviousConfigBackupPath,
                    targetGesturesPath,
                    diskResult.GesturesOriginallyExisted,
                    diskResult.PreviousGesturesBackupPath,
                    out diskRollbackError))
                {
                    rollbackSucceeded = false;
                    rollbackError = string.IsNullOrEmpty(rollbackError)
                        ? diskRollbackError
                        : rollbackError + "; " + diskRollbackError;
                }

                if (rollbackSucceeded)
                {
                    ConfigBackupService.SafeDeleteFile(diskResult.PreviousConfigBackupPath);
                    ConfigBackupService.SafeDeleteFile(diskResult.PreviousGesturesBackupPath);
                }

                var detail = ex.Message;
                if (!rollbackSucceeded && !string.IsNullOrEmpty(rollbackError))
                {
                    detail += "；回滚失败：" + rollbackError;
                }

                throw new ZipRestoreException(
                    "apply",
                    detail,
                    diskModified: true,
                    rollbackAttempted: true,
                    rollbackSucceeded: rollbackSucceeded,
                    previousConfigBackupPath: userConfigBackupPath,
                    previousGesturesBackupPath: userGesturesBackupPath,
                    innerException: ex);
            }
        }

        internal void RestoreDefaultGestures()
        {
            _intentStore.Import(MigrateService.Import(AppSettings.DefaultGesturesFilePath).GestureIntentStore, replace: true);
            OnPropertyChanged("IntentStore");
        }

        internal void Import(ConfigAndGestures configAndGestures, bool importConfig, bool importGestures, bool mergeGestures)
        {
            //config 必然是合并
            if (importConfig)
            {
                _config.Import(configAndGestures.Config);
                ReApplyConfig(forceSyncAutoStart: true);
            }

            if (importGestures)
            {
                _intentStore.Import(configAndGestures.GestureIntentStore, replace: !mergeGestures);
                OnPropertyChanged("IntentStore");
            }

        }

        private void ReApplyConfig(bool forceSyncAutoStart = false, bool throwOnAutoStartError = false)
        {
            var targetAutoStart = _config.Get<bool>(ConfigKeys.AutoStart, true);
            if (forceSyncAutoStart)
            {
                try
                {
                    if (targetAutoStart) AutoStarter.Register(Constants.Identifier, Application.ExecutablePath);
                    else AutoStarter.Unregister(Constants.Identifier);
                }
                catch (Exception ex)
                {
                    if (throwOnAutoStartError) throw;
                    MessageBox.Show(
                        "同步开机自启动状态失败：" + ex.Message,
                        Application.ProductName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
                OnPropertyChanged("AutoStart");
            }
            else
            {
                AutoStart = targetAutoStart;
            }

            var hotKeyBytes = _config.Get<byte[]>(ConfigKeys.PauseResumeHotKey, null);
            GlobalHotKeyManager.HotKey? targetHotKey = (hotKeyBytes != null && hotKeyBytes.Length == 8)
                ? (GlobalHotKeyManager.HotKey?)GlobalHotKeyManager.HotKey.FromBytes(hotKeyBytes)
                : null;
            ApplyPauseResumeHotKey(
                targetHotKey,
                PauseResumeHotkey,
                hk => _hotkeyMgr.RegisterHotKey(ConfigKeys.PauseResumeHotKey, hk, null),
                () => _hotkeyMgr.UnRegisterHotKey(ConfigKeys.PauseResumeHotKey),
                bytes => _config.Set(ConfigKeys.PauseResumeHotKey, bytes),
                throwOnConflict: throwOnAutoStartError);
            OnPropertyChanged("PauseResumeHotKey");

            AutoCheckForUpdate = _config.Get<bool>(ConfigKeys.AutoCheckForUpdate, false);

            PathTrackerTriggerButton = (GestureTriggerButton)_config.Get(ConfigKeys.PathTrackerTriggerButton, (int)GestureTriggerButton.Right);
            PathTrackerEnableWinKeyGesturing = _config.Get<bool>(ConfigKeys.EnableWindowsKeyGesturing, false);

            PathTrackerInitialValidMove = _config.Get<int>(ConfigKeys.PathTrackerInitialValidMove, 4);
            PathTrackerInitialStayTimeout = _config.Get<bool>(ConfigKeys.PathTrackerInitialStayTimeout, true);
            PathTrackerInitalStayTimeoutMillis = _config.Get<int>(ConfigKeys.PathTrackerInitialStayTimoutMillis, 150);
            PathTrackerPreferCursorWindow = _config.Get<bool>(ConfigKeys.PathTrackerPreferCursorWindow, false);

            PathTrackerDisableInFullScreen = _config.Get<bool>(ConfigKeys.PathTrackerDisableInFullScreen, true);

            PathTrackerStayTimeout = _config.Get<bool>(ConfigKeys.PathTrackerStayTimeout, true);
            PathTrackerStayTimeoutMillis = _config.Get<int>(ConfigKeys.PathTrackerStayTimeoutMillis, 500);

            GestureViewShowPath = _config.Get<bool>(ConfigKeys.GestureViewShowPath, true);
            GestureViewShowCommandName = _config.Get<bool>(ConfigKeys.GestureViewShowCommandName, true);
            GestureViewFadeOut = _config.Get<bool>(ConfigKeys.GestureViewFadeOut, true);
            GestureViewMainPathColor = Color.FromArgb(_config.Get<int>(ConfigKeys.GestureViewMainPathColor, GestureViewMainPathColor.ToArgb()));
            GestureViewAlternativePathColor = Color.FromArgb(_config.Get<int>(ConfigKeys.GestureViewAlternativePathColor, GestureViewAlternativePathColor.ToArgb()));
            GestureViewMiddleBtnMainColor = Color.FromArgb(_config.Get<int>(ConfigKeys.GestureViewMiddleBtnMainColor, GestureViewMiddleBtnMainColor.ToArgb()));
            GestureVieXBtnMainColor = Color.FromArgb(_config.Get<int>(ConfigKeys.GestureViewXBtnPathColor, GestureVieXBtnMainColor.ToArgb()));

            GestureParserEnableHotCorners = _config.Get(ConfigKeys.GestureParserEnableHotCorners, true);
            GestureParserEnableRubEdges = _config.Get(ConfigKeys.GestureParserEnableRubEdges, true);
            GestureParserEnable8DirGesture = _config.Get(ConfigKeys.GestureParserEnable8DirGesture, true);

        }

        #endregion

        #region tab2 props
        /// <summary>
        /// 获取支持的命令类型字典
        /// </summary>
        public Dictionary<string, Type> SupportedCommands { get; private set; } = new Dictionary<string, Type>();
        /// <summary>
        /// 获取命令视图工厂
        /// </summary>
        public ICommandViewFactory<CommandViewUserControl> CommandViewFactory { get; private set; } = new CommandViewFactory<CommandViewUserControl>() { EnableCaching = false };
        /// <summary>
        /// 获取内存中的手示意图存储结构
        /// </summary>
        public IGestureIntentStore IntentStore
        {
            get { return _intentStore; }
        }
        /// <summary>
        /// 获取手势解析器
        /// </summary>
        public GestureParser GestureParser { get { return _parser; } }

        #endregion

        #region hotcorners & edges
        public Dictionary<string, Type> SupportedHotCornerCommands { get; private set; } = new Dictionary<string, Type>();
        public ICommandViewFactory<CommandViewUserControl> HotCornerCommandViewFactory { get; private set; } = new CommandViewFactory<CommandViewUserControl>() { EnableCaching = false };

        public bool GestureParserEnableHotCorners
        {
            get { return _parser.EnableHotCorners; }
            set
            {
                if (value == _parser.EnableHotCorners) return;
                _parser.EnableHotCorners = value;
                Config.Set(ConfigKeys.GestureParserEnableHotCorners, value);
                OnPropertyChanged("GestureParserEnableHotCorners");
            }
        }

        public bool GestureParserEnableRubEdges
        {
            get { return _parser.EnableRubEdge; }
            set
            {
                if (value == _parser.EnableRubEdge) return;
                _parser.EnableRubEdge = value;
                Config.Set(ConfigKeys.GestureParserEnableRubEdges, value);
                OnPropertyChanged("GestureParserEnableRubEdges");
            }
        }

        #endregion
        /// <summary>
        /// 以Modal方式呈现主设置窗口
        /// </summary>
        public void ShowDialog()
        {
            _form.ShowDialog();

            _config.Save();
            _intentStore.Save();

            using (var proc = Process.GetCurrentProcess())
            {
                Native.SetProcessWorkingSetSize(proc.Handle, -1, -1);
            }
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
            GC.WaitForPendingFinalizers();

        }

        public void BringToFront()
        {
            _form.WindowState = FormWindowState.Normal;
            _form.Activate();
            _form.BringToFront();

        }


        public event PropertyChangedEventHandler PropertyChanged;

        [NotifyPropertyChangedInvocator]
        protected virtual void OnPropertyChanged(string propertyName)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(propertyName));
        }


        public void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }

            IsDisposed = true;

            if (CommandViewFactory != null)
            {
                CommandViewFactory.Dispose();
            }

            _config = null;
            _parser = null;
            _gestureView = null;
            _intentStore = null;
            _pathTracker = null;

            SupportedCommands.Clear();
            SupportedCommands = null;
            CommandViewFactory = null;

            _form.Dispose();
            _form = null;

            //GC.Collect();
        }


    }
}
