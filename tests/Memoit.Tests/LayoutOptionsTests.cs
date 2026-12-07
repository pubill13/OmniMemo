using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Memoit.Services;
using Memoit.Views;
using Memoit.Models;
using Xunit;

namespace Memoit.Tests;

[Collection("WPF")]
public sealed class LayoutOptionsTests
{
    [Fact]
    public void NewNoteFontSizeLoadsValidatesAndApplies()
    {
        Sta(() =>
        {
            var window = new LayoutOptionsWindow(new LayoutSettings { NewNoteFontSize = 18.5 }, []);
            try
            {
                window.Left = 0;
                window.Top = 0;
                LayoutSettings? applied = null;
                window.ApplyRequested += (value, _) => applied = value;
                var fontSize = Field<TextBox>(window, "newNoteFontSize");
                Assert.Equal("18.5", fontSize.Text);
                var dispatch = typeof(LayoutOptionsWindow).GetMethod("Dispatch", BindingFlags.NonPublic | BindingFlags.Instance)!;
                foreach (var invalid in new[] { "", "abc", "NaN", "Infinity", "9", "73" })
                {
                    fontSize.Text = invalid;
                    dispatch.Invoke(window, null);
                    Assert.Null(applied);
                }
                foreach (var (input, expected) in new[] { ("10", 10.0), ("24.5", 24.5), ("72", 72.0) })
                {
                    fontSize.Text = input;
                    dispatch.Invoke(window, null);
                    Assert.Equal(expected, applied!.NewNoteFontSize);
                }
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }

    [Fact]
    public void NewNoteSizeAppliesValidatesAndResetsWithoutChangingMonitorSettings()
    {
        Sta(() =>
        {
            var window = new LayoutOptionsWindow(new LayoutSettings { NewNoteWidth = 450, NewNoteHeight = 250 },
                [new("A", "A", new Rect(0, 0, 1920, 1080), 1)]);
            try
            {
                window.Left = 0; window.Top = 0;
                LayoutSettings? applied = null;
                window.ApplyRequested += (value, _) => applied = value;
                var width = Field<TextBox>(window, "newNoteWidth");
                var height = Field<TextBox>(window, "newNoteHeight");
                Assert.Equal("450", width.Text); Assert.Equal("250", height.Text);
                void Apply() => typeof(LayoutOptionsWindow).GetMethod("Dispatch", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                foreach (var invalid in new[] { "", "abc", "NaN", "Infinity", "199" })
                {
                    width.Text = invalid; Apply(); Assert.Null(applied);
                }
                width.Text = "500.5"; height.Text = "149"; Apply(); Assert.Null(applied);
                height.Text = "200"; Apply(); Assert.NotNull(applied);
                Assert.Equal(500.5, applied.NewNoteWidth); Assert.Equal(200, applied.NewNoteHeight);
                typeof(LayoutOptionsWindow).GetMethod("ResetNewNoteSize", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                Apply(); Assert.Equal(320, applied!.NewNoteWidth); Assert.Equal(300, applied.NewNoteHeight);
                Assert.Equal(8, applied.GetMonitor("A").X);
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }

    [Fact]
    public void NewNoteOriginsSurviveMonitorSwitchAndResetIndependently()
    {
        Sta(() =>
        {
            var settings = new LayoutSettings { Monitors = new() { ["A"] = new MonitorLayout { X = 750, Y = 30, IncludeExpanded = true } } };
            var window = new LayoutOptionsWindow(settings,
                [new("A", "A", new Rect(0, 0, 1000, 800), 1), new("B", "B", new Rect(-1000, 0, 1000, 800), 1)]);
            try
            {
                Field<TextBox>(window, "newNoteX").Text = "120";
                Field<TextBox>(window, "newNoteY").Text = "140";
                var monitors = Field<ComboBox>(window, "monitorBox");
                monitors.SelectedIndex = 1;
                Assert.Equal("", Field<TextBox>(window, "newNoteX").Text);
                Field<TextBox>(window, "newNoteX").Text = "240";
                Field<TextBox>(window, "newNoteY").Text = "260";
                monitors.SelectedIndex = 0;
                Assert.Equal("120", Field<TextBox>(window, "newNoteX").Text);
                Assert.Equal("140", Field<TextBox>(window, "newNoteY").Text);
                Assert.Equal("750", Field<TextBox>(window, "x").Text);
                Assert.Null(settings.GetMonitor("A").NewNoteX);
                typeof(LayoutOptionsWindow).GetMethod("ResetNewNoteAnchor", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                LayoutSettings? applied = null;
                window.ApplyRequested += (value, _) => applied = value;
                window.Left = 0; window.Top = 0;
                typeof(LayoutOptionsWindow).GetMethod("Dispatch", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                Assert.NotNull(applied);
                Assert.Null(applied.GetMonitor("A").NewNoteX);
                Assert.True(applied.GetMonitor("A").IncludeExpanded);
                Assert.Equal(240d, applied.GetMonitor("B").NewNoteX);
                Assert.Equal(260d, applied.GetMonitor("B").NewNoteY);
                Assert.Equal(750, applied.GetMonitor("A").X);
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }

    [Fact]
    public void ExpandedPreviewShowsChosenPageWithoutMovingSourceNotes()
    {
        Sta(() =>
        {
            var notes = Enumerable.Range(0, 3).Select(i => new Note { Body = $"page {i}", Width = 300, Height = 200,
                Left = 123, Top = 456, CreatedAt = DateTimeOffset.UnixEpoch.AddSeconds(i) }).ToArray();
            var window = new LayoutOptionsWindow(new LayoutSettings(),
                [new MonitorDescriptor("A", "화면", new Rect(-500, -300, 400, 300), 1)], previewNotes: _ => notes);
            try
            {
                Field<ComboBox>(window, "previewMode").SelectedIndex = 1;
                Assert.Equal(" 1 / 3 ", Field<TextBlock>(window, "previewPageLabel").Text);
                Assert.Equal(Visibility.Visible, Field<StackPanel>(window, "previewPager").Visibility);
                typeof(LayoutOptionsWindow).GetField("previewPage", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, 1);
                window.RefreshPreview();
                Assert.Equal(" 2 / 3 ", Field<TextBlock>(window, "previewPageLabel").Text);
                Assert.Equal(notes[1].Title, Assert.Single(Field<Canvas>(window, "preview").Children.OfType<Border>()).ToolTip);
                Assert.All(notes, n => { Assert.Equal(123, n.Left); Assert.Equal(456, n.Top); });
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }

    [Fact]
    public void PreviewUsesSavedExpandedOrderAndDoesNotMutateNotes()
    {
        Sta(() =>
        {
            var first = new Note { Body = "first", Width = 200, Height = 150, IsCollapsed = true, CreatedAt = DateTimeOffset.UnixEpoch };
            var second = new Note { Body = "second", Width = 200, Height = 150, IsCollapsed = true, CreatedAt = DateTimeOffset.UnixEpoch.AddSeconds(1) };
            var settings = new LayoutSettings { ArrangementOrder = new() { ["A"] = [second.Id, first.Id] } };
            var monitor = new MonitorDescriptor("A", "화면", new Rect(-1920, 0, 1920, 1080), 1.5);
            var window = new LayoutOptionsWindow(settings, [monitor], previewNotes: _ => [first, second]);
            try
            {
                Field<ComboBox>(window, "previewMode").SelectedIndex = 1;
                var expected = NoteArrangement.ArrangeExpanded([first with { IsCollapsed = false }, second with { IsCollapsed = false }],
                    monitor.WorkArea, new MonitorLayout(), scale: monitor.Scale, orderedIds: [second.Id, first.Id]);
                var canvas = Field<Canvas>(window, "preview");
                var ratio = canvas.Width / monitor.WorkArea.Width;
                foreach (var note in new[] { first, second })
                {
                    var tile = canvas.Children.OfType<Border>().Single(b => Equals(b.ToolTip, note.Title));
                    Assert.Equal((expected.Bounds[note.Id].Left - monitor.WorkArea.Left) * ratio, Canvas.GetLeft(tile), 6);
                    Assert.Equal(expected.Bounds[note.Id].Width * ratio, tile.Width, 6);
                }
                Assert.True(first.IsCollapsed); Assert.True(second.IsCollapsed);
                Field<ComboBox>(window, "shape").SelectedIndex = (int)LayoutShape.Horizontal;
                Assert.Equal(Visibility.Collapsed, Field<StackPanel>(window, "columnFields").Visibility);
                Field<TextBox>(window, "x").Text = "1.7e308";
                Assert.Empty(canvas.Children);
                Assert.Contains("너무", Field<TextBlock>(window, "previewStatus").Text);
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }

    [Fact]
    public void EmptyPreviewIsClearlySampleAndInvalidInputClearsIt()
    {
        Sta(() =>
        {
            var window = new LayoutOptionsWindow(new LayoutSettings(), [new MonitorDescriptor("A", "화면", new Rect(0, 0, 1920, 1080), 1)]);
            try
            {
                Assert.Contains("예시", Field<TextBlock>(window, "previewStatus").Text);
                Assert.Equal(6, Field<Canvas>(window, "preview").Children.Count);
                Field<TextBox>(window, "gap").Text = "oops";
                Assert.Empty(Field<Canvas>(window, "preview").Children);
                Assert.Contains("확인", Field<TextBlock>(window, "previewStatus").Text);
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }

    [Fact]
    public void MonitorDraftsSurviveSwitchAndDoNotMutateSavedSettings()
    {
        Sta(() =>
        {
            var saved = new LayoutSettings();
            var monitors = new[] { new MonitorDescriptor("A", "첫 화면", new Rect(0, 0, 1920, 1080), 1), new MonitorDescriptor("B", "둘째 화면", new Rect(1920, 0, 1920, 1080), 1) };
            var window = new LayoutOptionsWindow(saved, monitors);
            try
            {
                Field<TextBox>(window, "x").Text = "123";
                Assert.Equal(ExpandedCorner.TopRight, Field<ComboBox>(window, "corner").SelectedItem);
                Assert.Equal("펼친 메모 시작 방향", System.Windows.Automation.AutomationProperties.GetName(Field<ComboBox>(window, "corner")));
                Field<ComboBox>(window, "corner").SelectedItem = ExpandedCorner.BottomLeft;
                Field<ComboBox>(window, "monitorBox").SelectedIndex = 1;
                Assert.Equal(ExpandedCorner.TopRight, Field<ComboBox>(window, "corner").SelectedItem);
                Field<TextBox>(window, "x").Text = "456";
                Field<ComboBox>(window, "monitorBox").SelectedIndex = 0;
                Assert.Equal("123", Field<TextBox>(window, "x").Text);
                Assert.Equal(ExpandedCorner.BottomLeft, Field<ComboBox>(window, "corner").SelectedItem);
                Assert.Equal(ExpandedCorner.BottomLeft, Field<LayoutSettings>(window, "draft").Monitors["A"].ExpandedCorner);
                Assert.Equal(ExpandedCorner.TopRight, Field<LayoutSettings>(window, "draft").Monitors["B"].ExpandedCorner);
                Assert.Empty(saved.Monitors);
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }
    [Fact]
    public void InvalidLayoutDoesNotDispatchApply()
    {
        Sta(() =>
        {
            var window = new LayoutOptionsWindow(new LayoutSettings(), [new MonitorDescriptor("A", "화면", new Rect(0, 0, 1920, 1080), 1)]);
            try
            {
                bool called = false; window.ApplyRequested += (_, _) => called = true;
                Field<TextBox>(window, "gap").Text = "-1";
                typeof(LayoutOptionsWindow).GetMethod("Dispatch", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.False(called);
                Assert.NotEmpty(Field<TextBlock>(window, "status").Text);
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }
    [Fact]
    public void UnifiedSettingsExposeHelpAndVersionTabsAndStartupOnlyOnApply()
    {
        Sta(() =>
        {
            var window = new LayoutOptionsWindow(new LayoutSettings { OverlayOpacity = .55 }, [], "C:/data", true);
            try
            {
                var tabs = Field<TabControl>(window, "tabs");
                Assert.Equal(new[] { "배치", "단축키", "일반", "백업", "도움말", "버전" }, tabs.Items.Cast<TabItem>().Select(t => t.Header));
                Assert.Contains("단축키", FindText(tabs.Items[4]));
                var help = FindText(tabs.Items[4]);
                foreach (var pair in HotkeyDefaults.Create())
                    Assert.Contains($"{HotkeyDefaults.Labels[pair.Key]}\n{(string.IsNullOrEmpty(pair.Value) ? "미지정" : pair.Value)}", help);
                Assert.Contains("현재 페이지 구성을 유지", help);
                Assert.Contains("모두 접기·모두 펼치기는 현재 위치를 유지", FindText(tabs.Items[0]));
                Assert.Contains(typeof(LayoutOptionsWindow).Assembly.GetName().Version!.ToString(3), FindText(tabs.Items[5]));
                window.SelectTab(SettingsTab.General); Assert.Equal(2, tabs.SelectedIndex);
                window.SetAutoStart(false);
                Field<CheckBox>(window, "autoStart").IsChecked = true;
                Assert.DoesNotContain("ToggleAuto", Field<Dictionary<string, TextBox>>(window, "recorders").Keys);
                LayoutSettings? candidate = null; window.ApplyRequested += (value, startup) => { candidate = value; Assert.True(startup); };
                Assert.Null(typeof(LayoutOptionsWindow).GetField("opacity", BindingFlags.Instance | BindingFlags.NonPublic)); window.Left = 0; window.Top = 0;
                typeof(LayoutOptionsWindow).GetMethod("Dispatch", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.NotNull(candidate); Assert.Equal(.55, candidate.OverlayOpacity);
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }
    private static string FindText(object tab)
    {
        var root = ((TabItem)tab).Content as DependencyObject;
        return root is null ? "" : string.Join("\n", Descendants<TextBlock>(root).Select(t => t.Text));
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T value) yield return value;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    [Fact]
    public void ColumnModeValidatesManualCountAndPreviewIsNotEmbedded()
    {
        Sta(() =>
        {
            var window = new LayoutOptionsWindow(new LayoutSettings(), [new MonitorDescriptor("A", "화면", new Rect(0, 0, 1920, 1080), 1)]);
            try
            {
                Assert.Null(Field<Canvas>(window, "preview").Parent);
                Assert.Equal(8, Field<Dictionary<string, TextBox>>(window, "recorders").Count);
                var mode = Field<ComboBox>(window, "columnMode"); var count = Field<TextBox>(window, "columns");
                Assert.Equal(Visibility.Collapsed, count.Visibility);
                mode.SelectedIndex = 1; count.Text = "0";
                Assert.Contains("확인", Field<TextBlock>(window, "previewStatus").Text);
                count.Text = "3";
                Assert.NotEmpty(Field<Canvas>(window, "preview").Children);
                LayoutSettings? applied = null; window.ApplyRequested += (value, _) => applied = value;
                window.Left = 0; window.Top = 0;
                typeof(LayoutOptionsWindow).GetMethod("Dispatch", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.Equal(3, applied!.GetMonitor("A").Columns);
                mode.SelectedIndex = 0;
                typeof(LayoutOptionsWindow).GetMethod("Dispatch", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.Equal(0, applied.GetMonitor("A").Columns);
                mode.SelectedIndex = 1; count.Text = "invalid"; Field<ComboBox>(window, "shape").SelectedIndex = (int)LayoutShape.Horizontal;
                typeof(LayoutOptionsWindow).GetMethod("Dispatch", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.Equal(LayoutShape.Horizontal, applied.GetMonitor("A").Shape);
                Assert.Equal(0, applied.GetMonitor("A").Columns);
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    [Fact]
    public void RecorderCancelRestoresDraftGestureAndReleasesCapture()
    {
        Sta(() =>
        {
            var settings = new LayoutSettings();
            var window = new LayoutOptionsWindow(settings, []);
            try
            {
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(LayoutOptionsWindow).GetField("capturing", flags)!.SetValue(window, true);
                typeof(LayoutOptionsWindow).GetField("captureId", flags)!.SetValue(window, "ToggleCurrent");
                typeof(LayoutOptionsWindow).GetField("captureOriginal", flags)!.SetValue(window, "Ctrl+Shift+Space");
                typeof(LayoutOptionsWindow).GetMethod("SetGesture", flags)!.Invoke(window, ["ToggleCurrent", "Ctrl+Alt+X"]);
                bool? capture = null; window.CaptureChanged += value => capture = value;
                typeof(LayoutOptionsWindow).GetMethod("CancelCapture", flags)!.Invoke(window, null);
                Assert.Equal("Ctrl+Shift+Space", Field<LayoutSettings>(window, "draft").Hotkeys["ToggleCurrent"]);
                Assert.False(capture);
            }
            finally { window.AllowClose = true; window.Close(); }
        });
    }
    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
