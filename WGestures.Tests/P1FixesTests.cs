using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using WGestures.App;
using WGestures.App.Gui.Windows;
using WGestures.Common.OsSpecific.Windows;
using WGestures.Core;
using WGestures.Core.Commands.Impl;
using WGestures.Core.Impl.Windows;
using WGestures.Core.Persistence;
using WGestures.Core.Persistence.Impl;
using WGestures.View.Impl.Windows;
using Xunit;

namespace WGestures.Tests
{
    public class MultiMonitorAndFullscreenTests
    {
        [Fact]
        public void IsWindowRectFullScreen_DetectsFullscreenOnSecondaryMonitor()
        {
            var secondaryMonitor = new Rectangle(-1920, 0, 1920, 1080);
            var fullScreenWindow = new Rectangle(-1920, 0, 1920, 1080);
            var normalWindow = new Rectangle(-1800, 100, 1200, 800);

            Assert.True(Win32MousePathTracker2.IsWindowRectFullScreen(fullScreenWindow, secondaryMonitor, "ApplicationFrameWindow"));
            Assert.False(Win32MousePathTracker2.IsWindowRectFullScreen(normalWindow, secondaryMonitor, "ApplicationFrameWindow"));
            Assert.False(Win32MousePathTracker2.IsWindowRectFullScreen(fullScreenWindow, secondaryMonitor, "WorkerW"));
            Assert.False(Win32MousePathTracker2.IsWindowRectFullScreen(fullScreenWindow, secondaryMonitor, "CanvasWindow"));
        }

        [Fact]
        public void ResolveScreenBounds_FallsBackSafelyWhenPointOutsideCachedScreens()
        {
            var known = new[] { new Rectangle(0, 0, 1920, 1080) };
            var fallbackMonitor = new Rectangle(1920, 0, 2560, 1440);

            var resolved = Screen.ResolveScreenBounds(
                new Point(2500, 500),
                known,
                _ => fallbackMonitor);

            Assert.Equal(fallbackMonitor, resolved);
        }

        [Fact]
        public void CalculateLabelPosition_CentersInsideSecondaryMonitorLocalWorkingArea()
        {
            var screenBounds = new Rectangle(-1920, 0, 1920, 1080);
            var workingArea = new Rectangle(-1920, 0, 1920, 1040);
            var labelSize = new SizeF(200f, 60f);

            var pos = CanvasWindowGestureView.CalculateLabelPosition(screenBounds, workingArea, labelSize, 1.0f);

            Assert.Equal(860f, pos.X, 1);
            Assert.True(pos.Y >= 0f && pos.Y + labelSize.Height <= 1040f,
                "Label Y should remain inside local working area: " + pos.Y);
        }
    }

    public class TimedPauseControllerTests
    {
        [Fact]
        public void PauseFor_AutoResumesAfterDuration()
        {
            var pauseCount = 0;
            var resumeCount = 0;
            using (var resumedEvent = new ManualResetEventSlim(false))
            using (var controller = new TimedPauseController(
                () => Interlocked.Increment(ref pauseCount),
                () =>
                {
                    Interlocked.Increment(ref resumeCount);
                    resumedEvent.Set();
                }))
            {
                controller.PauseFor(TimeSpan.FromMilliseconds(80));
                Assert.Equal(1, pauseCount);
                Assert.True(controller.HasPendingResume);

                Assert.True(resumedEvent.Wait(TimeSpan.FromSeconds(3)), "Expected timed pause to auto-resume.");
                Assert.Equal(1, resumeCount);
                Assert.False(controller.HasPendingResume);
            }
        }

        [Fact]
        public void CancelPendingResume_PreventsScheduledAutoResume()
        {
            var resumeCount = 0;
            using (var controller = new TimedPauseController(
                () => { },
                () => Interlocked.Increment(ref resumeCount)))
            {
                controller.PauseFor(TimeSpan.FromMilliseconds(120));
                Assert.True(controller.HasPendingResume);

                controller.CancelPendingResume();
                Assert.False(controller.HasPendingResume);
                Assert.Null(controller.ResumeAtUtc);

                Thread.Sleep(220);
                Assert.Equal(0, resumeCount);
            }
        }
    }

    public class GestureParserDiagonalAndOverrideTests
    {
        private sealed class FakePathTracker : IPathTracker
        {
            public event BeforePathStartEventHandler BeforePathStart;
            public event PathTrackEventHandler PathStart;
            public event PathTrackEventHandler PathGrow;
            public event PathTrackEventHandler EffectivePathGrow;
            public event PathTrackEventHandler PathEnd;
            public event PathTrackEventHandler PathTimeout;
            public event PathTrackEventHandler PathModifier;
            public event Action<ScreenCorner> HotCornerTriggered;
            public event Action<ScreenEdge> EdgeRubbed;

            public bool Paused { get; set; }
            public bool IsSuspended { get; set; }

            public void Start() { }
            public void Stop() { }
            public void SuspendTemprarily(GestureModifier filteredModifiers) { IsSuspended = true; }
            public void Dispose() { }

            public void EmitPathStart(PathEventArgs args) { PathStart?.Invoke(args); }
            public void EmitEffectivePathGrow(PathEventArgs args) { EffectivePathGrow?.Invoke(args); }
            public void EmitPathEnd(PathEventArgs args) { PathEnd?.Invoke(args); }

            // Suppress unused event warnings
            public void TouchEvents()
            {
                BeforePathStart?.Invoke(null);
                PathGrow?.Invoke(null);
                PathTimeout?.Invoke(null);
                PathModifier?.Invoke(null);
                HotCornerTriggered?.Invoke(ScreenCorner.LeftTop);
                EdgeRubbed?.Invoke(ScreenEdge.Top);
            }
        }

        private sealed class StubIntentFinder : AbstractGestureIntentFinder
        {
            public StubIntentFinder(IGestureIntentStore store) : base(store) { }
            public override ExeApp GetExeAppByContext(GestureContext context) => null;
        }

        private sealed class TestGestureContext : GestureContext
        {
            public override void ActivateTargetWindow() { }
        }

        [Fact]
        public void GestureParser_8DirDiagonalStroke_WithNonEqualStartXY_DoesNotDegenerate()
        {
            var tracker = new FakePathTracker();
            var store = new JsonGestureIntentStore(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wg2_nonexistent_" + Guid.NewGuid().ToString("N") + ".wg2"),
                "3");
            var finder = new StubIntentFinder(store);

            var prevSyncCtx = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(null);
                using (var parser = new GestureParser(tracker, finder))
                {
                    parser.Enable8DirGesture = true;
                    parser.IsInCaptureMode = true;

                    Gesture captured = null;
                    parser.GestureCaptured += g => captured = g;

                    // StartPoint.X (1500) != StartPoint.Y (100): previously caused _firstStrokeEndPoint.Y - StartPoint.X bug
                    var start = new Point(1500, 100);
                    var ctx = new TestGestureContext
                    {
                        GestureButton = GestureTriggerButton.Right,
                        StartPoint = start
                    };

                    tracker.EmitPathStart(new PathEventArgs { Context = ctx, Location = start });
                    // First diagonal segment: RightDown (+50, +50 in screen coords => vector (+50, -50))
                    tracker.EmitEffectivePathGrow(new PathEventArgs { Context = ctx, Location = new Point(1550, 150) });
                    // Second segment slightly tilted right (+60, +30 in screen coords): ~18.4 deg from (+50,+50), < 36 deg threshold
                    // Get8DirectionDir((60, -30)) is Right (2 != RightDown 3), so angle check MUST trigger and keep RightDown!
                    tracker.EmitEffectivePathGrow(new PathEventArgs { Context = ctx, Location = new Point(1610, 180) });
                    tracker.EmitPathEnd(new PathEventArgs { Context = ctx, Location = new Point(1610, 180) });

                    Assert.NotNull(captured);
                    Assert.Single(captured.Dirs);
                    Assert.Equal(Gesture.GestureDir.RightDown, captured.Dirs[0]);
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevSyncCtx);
            }
        }

        [Fact]
        public void EditGestureForm_BuildOverrideHints_ReportsAppAndGlobalOverridesWithoutBlocking()
        {
            var store = new JsonGestureIntentStore(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wg2_hint_" + Guid.NewGuid().ToString("N") + ".wg2"),
                "3");

            var gesture = new Gesture(GestureTriggerButton.Right);
            gesture.Add(Gesture.GestureDir.Down);
            gesture.Add(Gesture.GestureDir.Right);

            var globalIntent = new GestureIntent
            {
                Name = "关闭标签",
                Gesture = gesture,
                Command = new DoNothingCommand()
            };
            store.GlobalApp.Add(globalIntent);

            var chromeApp = new ExeApp
            {
                Name = "Chrome",
                ExecutablePath = @"c:\program files\google\chrome\application\chrome.exe",
                InheritGlobalGestures = true
            };
            store.Add(chromeApp);

            // 1. Editing app-specific gesture that overrides global gesture
            var hintForApp = EditGestureForm.BuildGestureConflictOrOverrideHint(
                store, chromeApp, gesture, null, out var isConflictApp);
            Assert.False(isConflictApp);
            Assert.Contains("关闭标签", hintForApp);

            // 2. If app does NOT inherit global gestures, no global override hint
            chromeApp.InheritGlobalGestures = false;
            var hintNoInherit = EditGestureForm.BuildGestureConflictOrOverrideHint(
                store, chromeApp, gesture, null, out _);
            Assert.Null(hintNoInherit);

            // 3. Editing global gesture when an app has overridden it
            chromeApp.Add(new GestureIntent { Name = "Chrome关闭", Gesture = gesture, Command = new DoNothingCommand() });
            var hintForGlobal = EditGestureForm.BuildGestureConflictOrOverrideHint(
                store, store.GlobalApp, gesture, globalIntent, out var isConflictGlobal);
            Assert.False(isConflictGlobal);
            Assert.Contains("Chrome", hintForGlobal);
        }
    }
}
