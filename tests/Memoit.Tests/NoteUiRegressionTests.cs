using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Rendering;
using Memoit.Models;
using Memoit.ViewModels;
using Memoit.Views;
using Memoit.Services;
using Xunit;

namespace Memoit.Tests;

[Collection("WPF")]
public sealed class NoteUiRegressionTests
{
    [Theory]
    [InlineData(430)]
    [InlineData(580)]
    public void ListSearchShowsMatchedExcerptAndKeepsActionsVisible(int width) => Sta(() =>
    {
        var window = new MainWindow { AllowClose = true, Width = width };
        try
        {
            var matching = new Note
            {
                Body = "주간 회의\n" + new string('가', 100_000) + "😊이번 주 배포 Release 일정\n추가 사항",
                IsVisible = false, IsCollapsed = true, IsPinned = true
            };
            window.SetNotes([new Note { Body = "다른 메모" }, matching, new Note { Body = "Release", DeletedAt = DateTimeOffset.UtcNow }]);
            window.Show(); Pump();
            var search = (TextBox)window.FindName("SearchBox");
            var clear = (Button)window.FindName("ClearSearchButton");
            var list = (ListBox)window.FindName("NoteList");
            Assert.False(clear.IsVisible);
            search.Text = " release "; Pump();
            Assert.True(clear.IsVisible);
            Assert.Single(list.Items.Cast<object>());
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.Equal("주간 회의", System.Windows.Automation.AutomationProperties.GetName(row));
            Render(window, $"memo-search-{width}.png");
            var previewBlock = Assert.Single(Descendants<TextBlock>(row), text => text.Inlines.Count == 3);
            var runs = previewBlock.Inlines.OfType<System.Windows.Documents.Run>().ToArray();
            Assert.Equal("Release", runs[1].Text);
            Assert.NotNull(runs[1].Background);
            string preview = string.Concat(runs.Select(run => run.Text));
            Assert.Contains("배포 Release 일정", preview);
            Assert.True(preview.Length < 160);
            Assert.Contains(Descendants<TextBlock>(row), text => text.Text.Contains("숨김 · 접힘 · 항상 위"));
            Assert.Equal("검색 결과 1개 / 전체 2개", ((TextBlock)window.FindName("SectionLabel")).Text);
            var root = (FrameworkElement)window.Content;
            foreach (var button in Descendants<Button>(root))
            {
                var bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
                Assert.True(bounds.Left >= 0 && bounds.Right <= root.ActualWidth);
            }
            Guid? opened = null;
            window.OpenNoteRequested += id => opened = id;
            Assert.Single(Descendants<Button>(row), button => Equals(button.Content, "열기"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(matching.Id, opened);
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Assert.Equal("", window.SearchText);
            Assert.Equal(2, list.Items.Count);
            Assert.False(clear.IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ListCheckboxesTrackOnlyVisibleSelectionAfterFilteringAndRefresh() => Sta(() =>
    {
        var window = new MainWindow { AllowClose = true };
        try
        {
            var first = new Note { Body = "발주 목록\n수요일까지 확인", Color = "#FFDDE7" };
            var second = new Note { Body = "프로젝트 일정", Color = "#DCEBFA" };
            window.SetNotes([first, second]);
            window.Show(); Pump();
            var list = (ListBox)window.FindName("NoteList");
            var status = (TextBlock)window.FindName("SectionLabel");
            var delete = (Button)window.FindName("DeleteSelectedButton");
            foreach (var box in Descendants<CheckBox>(list))
            {
                var toggle = (System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(box);
                toggle.Toggle();
            }
            Pump();
            Assert.Equal(2, window.SelectedIds.Count);
            Assert.Equal(2, list.SelectedItems.Count);
            Assert.Contains("2개 선택", status.Text);
            Assert.True(delete.IsEnabled);
            Render(window, "memo-selected.png");
            ((TextBox)window.FindName("SearchBox")).Text = "수요일";
            window.SetNotes([second, first with { Body = "수요일까지 확인 완료" }]); Pump();
            Assert.True(Assert.Single(Descendants<CheckBox>(list)).IsChecked);
            Assert.Contains("1개 선택", status.Text);
            IReadOnlyList<Guid>? removed = null;
            window.DeleteSelectedRequested += ids => removed = ids;
            delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(first.Id, Assert.Single(removed!));
            ((TextBox)window.FindName("SearchBox")).Text = "결과 없음"; Pump();
            Assert.Empty(window.SelectedIds);
            Assert.False(delete.IsEnabled);
            Assert.True(((TextBlock)window.FindName("EmptyLabel")).IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DeleteLockDisablesCrossAndBothMenusAtMinimumWidth() => Sta(() =>
    {
        using var vm = new NoteViewModel(new Note { Width = 200, Body = "중요한 메모" }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm) { AllowClose = true };
        int requests = 0;
        window.DeleteRequested += () => requests++;
        try
        {
            window.Show(); Pump();
            var toggle = (ToggleButton)window.FindName("DeleteLockToggle");
            var provider = (System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(toggle);
            var cross = Descendants<Button>(window).Single(b => Equals(b.Content, "×"));
            var more = Descendants<Button>(window).Single(b => Equals(b.Content, "⋯"));
            Assert.False(toggle.IsChecked);
            Assert.True(cross.IsEnabled);
            Render(window, "unlocked.png");
            provider.Toggle(); Pump();
            Assert.True(vm.IsDeleteLocked);
            Assert.False(cross.IsEnabled);
            Assert.Contains("잠금 해제", toggle.ToolTip.ToString());
            cross.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.Editor.IsReadOnly);
            Render(window, "locked.png");
            foreach (var button in new[] { more, (Button)window.FindName("CollapsedTile") })
            {
                if (button != more) window.ToggleCollapsed(false);
                var menu = button.ContextMenu!;
                menu.PlacementTarget = button;
                menu.IsOpen = true; Pump();
                var delete = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "휴지통으로 이동"));
                Assert.False(delete.IsEnabled);
                delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.IsOpen = false; Pump();
            }
            Assert.Equal(0, requests);
            window.ToggleCollapsed(false);
            provider.Toggle(); Pump();
            Assert.False(vm.IsDeleteLocked);
            Assert.True(cross.IsEnabled);
            cross.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, requests);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void LockedListRowsDisableSingleDeletionAndOnlyAllowMixedSelectionDeletion() => Sta(() =>
    {
        var window = new MainWindow { AllowClose = true, Width = 430 };
        try
        {
            var locked = new Note { Body = "보관", IsDeleteLocked = true };
            var other = new Note { Body = "일반", UpdatedAt = locked.UpdatedAt.AddDays(-1) };
            window.SetNotes([locked, other]);
            window.Show(); Pump();
            var list = (ListBox)window.FindName("NoteList");
            var delete = (Button)window.FindName("DeleteSelectedButton");
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var card = Descendants<Grid>(row).Single(g => g.ContextMenu is not null);
            var menu = card.ContextMenu!;
            menu.PlacementTarget = card;
            list.SelectedIndex = 0;
            menu.IsOpen = true; Pump();
            var commands = menu.Items.OfType<MenuItem>().Where(i => i.Header.ToString()!.Contains("휴지통")).ToArray();
            Assert.Equal(2, commands.Length);
            Assert.All(commands, item => Assert.False(item.IsEnabled));
            Assert.False(delete.IsEnabled);
            list.SelectAll(); Pump();
            Assert.False(commands[0].IsEnabled);
            Assert.True(commands[1].IsEnabled);
            menu.IsOpen = false; Pump();
            Assert.True(delete.IsEnabled);
            Assert.Contains("잠금 1개 제외", ((TextBlock)window.FindName("SectionLabel")).Text);
            Render(window, "locked-list.png");
        }
        finally { window.Close(); }
    });

    [Fact]
    public void NoteCrossRequestsDeletionAndHideRemainsASeparateMenuCommand() => Sta(() =>
    {
        using var vm = new NoteViewModel(new Note { Body = "보관할 메모" }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        int deletes = 0, hides = 0;
        window.DeleteRequested += () => deletes++;
        window.HideRequested += (_, _) => hides++;
        try
        {
            window.Show(); Pump();
            var cross = Assert.Single(Descendants<Button>(window), b => Equals(b.Content, "×"));
            Assert.Equal("메모 삭제", System.Windows.Automation.AutomationProperties.GetName(cross));
            cross.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, deletes);
            Assert.Equal(0, hides);
            Assert.True(window.IsVisible);
            Assert.Null(vm.Snapshot.DeletedAt);
            Assert.Equal("보관할 메모", vm.Body);

            var more = Assert.Single(Descendants<Button>(window), b => Equals(b.Content, "⋯"));
            var items = more.ContextMenu!.Items.OfType<MenuItem>();
            Assert.Single(items, i => Equals(i.Header, "휴지통으로 이동")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(2, deletes);
            Assert.Equal(0, hides);
            Assert.Single(items, i => Equals(i.Header, "메모 숨기기")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(1, hides);
            Assert.Equal(2, deletes);
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Fact]
    public void OpeningFromListExpandsTileAndMovesCaretWithoutSelectingOrChangingContent() => Sta(() =>
    {
        string body = "업무 메모\n" + string.Concat(Enumerable.Repeat("일정\r\n", 100)) + "배포 Release";
        using var vm = new NoteViewModel(new Note { Body = body, IsCollapsed = true }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm) { AllowClose = true };
        try
        {
            window.Show(); Pump();
            window.OpenFromList(" release "); Pump();
            Assert.False(window.IsCollapsed);
            Assert.Equal(body.IndexOf("Release", StringComparison.Ordinal), window.Editor.CaretOffset);
            Assert.Equal(0, window.Editor.SelectionLength);
            Assert.True(window.Editor.VerticalOffset > 0);
            window.Editor.Select(1, 2);
            window.OpenFromList(""); Pump();
            Assert.Equal(1, window.Editor.SelectionStart);
            Assert.Equal(2, window.Editor.SelectionLength);
            Assert.Equal(body, vm.Body);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void BundledFontsResolveRealKoreanGlyphsAndMenuSelection() => Sta(() =>
    {
        using var vm = new NoteViewModel(new Note(), _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            var menu = (MenuItem)window.FindName("FontFamilyMenu");
            foreach (var font in NoteFonts.Bundled)
            {
                var family = NoteFonts.Create(font.Name);
                Assert.True(new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var glyph), font.Name + " available: " + string.Join(";", Fonts.GetFontFamilies(new Uri("pack://application:,,,/OmniMemo;component/Assets/Fonts/")).SelectMany(f => f.FamilyNames.Values)));
                Assert.Contains("omnimemo", glyph.FontUri.ToString().ToLowerInvariant());
                Assert.True(glyph.CharacterToGlyphMap.ContainsKey('한'));
                var item = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Tag, font.Name));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump();
                Assert.Equal(font.Name, vm.Snapshot.FontFamily);
                Assert.Equal(NoteFonts.Resolve(font.Name), vm.EffectiveFontFamily);
                Assert.True(new Typeface(window.Editor.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var editorGlyph));
                Assert.Equal(glyph.FontUri, editorGlyph.FontUri);
            }
            Assert.Contains(menu.Items.OfType<MenuItem>(), i => Equals(i.Header, "설치된 글꼴 더 보기…"));
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Fact]
    public void FontMenuSupportsFineStepsAndBounds() => Sta(() =>
    {
        using var vm = new NoteViewModel(new Note { FontSize = 15 }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            var menu = (MenuItem)window.FindName("FontSizeMenu");
            var sizes = menu.Items.OfType<MenuItem>().Where(item => item.IsCheckable).ToArray();
            Assert.Equal(Enumerable.Range(10, 23).Concat([36, 40, 48, 56, 64, 72]), sizes.Select(item => (int)item.Tag));
            Assert.Equal(15, (int)Assert.Single(sizes, item => item.IsChecked).Tag);
            sizes.Single(item => (int)item.Tag == 17).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(17, vm.FontSize);
            Assert.Equal(17, (int)Assert.Single(sizes, item => item.IsChecked).Tag);
            var smaller = (MenuItem)menu.Items[0];
            var larger = (MenuItem)menu.Items[1];
            larger.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(18, vm.FontSize);
            vm.FontSize = 10;
            smaller.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(10, vm.FontSize); Assert.False(smaller.IsEnabled);
            vm.FontSize = 72;
            larger.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(72, vm.FontSize); Assert.False(larger.IsEnabled);
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Fact]
    public void IndividualExpandUsesClickedTileAndCollapseReturnsToTile() => Sta(() =>
    {
        using var vm = new NoteViewModel(new Note { Left = 160, Top = 170, IsCollapsed = true,
            ExpandedLeft = 600, ExpandedTop = 500, Width = 300, Height = 220 }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            window.Show(); Pump();
            var tile = WindowPlacement.GetPosition(window);
            window.ToggleCollapsed(false); Pump();
            Assert.Equal(tile, WindowPlacement.GetPosition(window));
            window.Left += 100; window.Top += 80; Pump();
            var moved = WindowPlacement.GetPosition(window);
            window.ToggleCollapsed(false); Pump();
            Assert.Equal(moved, WindowPlacement.GetPosition(window));
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void EdgeTileExpandsInsideItsMonitorAndReturnsToItsOriginalSpot(bool right, bool bottom) => Sta(() =>
    {
        using var vm = new NoteViewModel(new Note { IsCollapsed = true, Width = 310, Height = 230 }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            window.Show(); Pump();
            var work = WindowPlacement.GetWorkArea(window);
            var tileSize = WindowPlacement.GetSize(window);
            var tile = new Point(right ? work.Right - tileSize.Width : work.Left + 10,
                bottom ? work.Bottom - tileSize.Height : work.Top + 10);
            WindowPlacement.Move(window, tile); Pump();
            for (int i = 0; i < 3; i++)
            {
                window.ToggleCollapsed(false); Pump();
                Assert.True(work.Contains(WindowPlacement.GetBounds(window)));
                Assert.NotEqual(tile, WindowPlacement.GetPosition(window));
                window.Editor.Text += "편집";
                window.ToggleCollapsed(false); Pump();
                Assert.Equal(tile, WindowPlacement.GetPosition(window));
            }
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Theory]
    [InlineData("move")]
    [InlineData("resize")]
    [InlineData("arrange")]
    public void EditingExpandedGeometryDiscardsEdgeReturn(string action) => Sta(() =>
    {
        using var vm = new NoteViewModel(new Note { IsCollapsed = true, Width = 310, Height = 230 }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            window.Show(); Pump();
            var work = WindowPlacement.GetWorkArea(window);
            var tile = new Point(work.Right - WindowPlacement.GetSize(window).Width, work.Top + 10);
            WindowPlacement.Move(window, tile); Pump();
            window.ToggleCollapsed(false); Pump();
            if (action == "move") window.Left -= 24;
            else if (action == "resize") window.Width -= 24;
            else
            {
                var bounds = WindowPlacement.GetBounds(window);
                window.PrepareState(false, bounds);
                window.EndArrangement();
            }
            Pump();
            var expanded = WindowPlacement.GetPosition(window);
            Assert.NotEqual(tile, expanded);
            window.ToggleCollapsed(false); Pump();
            Assert.Equal(expanded, WindowPlacement.GetPosition(window));
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Fact]
    public void BatchStateWaitsForFinalNativeBoundsAndDoesNotFocusEditor() => Sta(() =>
    {
        using var vm = new NoteViewModel(new Note { Left = 160, Top = 170, IsCollapsed = true,
            ExpandedLeft = 700, ExpandedTop = 500, Width = 400, Height = 300 }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            window.Show(); Pump();
            ((UIElement)window.FindName("CollapsedTile")).Focus();
            var original = WindowPlacement.GetPosition(window);
            var originalBounds = WindowPlacement.GetBounds(window);
            int sizeChanges = 0;
            window.SizeChanged += (_, _) => sizeChanges++;
            var dpi = VisualTreeHelper.GetDpi(window);
            var target = new Rect(original.X + 40, original.Y + 50, 380 * dpi.DpiScaleX, 280 * dpi.DpiScaleY);
            window.PrepareState(false, target);
            Assert.Equal(original, WindowPlacement.GetPosition(window));
            Assert.Equal(originalBounds, WindowPlacement.GetBounds(window));
            Assert.False(window.EditorHasFocus);
            WindowPlacement.MoveTogether([(window, target)]);
            window.EndArrangement(); Pump();
            Assert.Equal(target, WindowPlacement.GetBounds(window));
            Assert.Equal(380, window.Width); Assert.Equal(280, window.Height);
            Assert.Equal(window.Left, vm.Snapshot.Left); Assert.Equal(window.Top, vm.Snapshot.Top);
            Assert.Equal(380, vm.Snapshot.Width); Assert.Equal(280, vm.Snapshot.Height);
            Assert.True(window.IsEnabled); Assert.False(window.EditorHasFocus);
            Assert.Equal(1, sizeChanges);
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Fact]
    public void CollapsedMoveReopenAndExpandKeepActualSizeAndContent() => Sta(() =>
    {
        var note = new Note { Body = "업무 메모 😊\n접어도 그대로 유지", Width = 410, Height = 370, IsCollapsed = true, FontFamily = "Consolas", FontSize = 20 };
        using var vm = new NoteViewModel(note, _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            window.Show(); Pump();
            Assert.Equal(36, window.ActualWidth); Assert.Equal(36, window.ActualHeight);
            Assert.False(window.Editor.IsVisible);
            window.Left = 430; window.Top = 250; Pump();
            Assert.Equal(430, vm.Snapshot.Left); Assert.Equal(250, vm.Snapshot.Top);
            Assert.Equal(410, vm.Snapshot.Width); Assert.Equal(370, vm.Snapshot.Height);
            window.Hide(); window.Show(); Pump();
            Assert.Equal(36, window.ActualWidth);
            window.ToggleCollapsed(); Pump();
            Assert.Equal(410, window.ActualWidth); Assert.Equal(370, window.ActualHeight);
            Assert.Equal(430, window.Left); Assert.Equal(250, window.Top);
            Assert.Equal(note.Body, window.Editor.Text);
            Assert.Equal(20, window.Editor.FontSize);
            Assert.Equal("Consolas", window.Editor.FontFamily.Source);
            window.Editor.CaretOffset = 3;
            window.ToggleCollapsed(); window.ToggleCollapsed(); Pump();
            Assert.Equal(3, window.Editor.CaretOffset);
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Fact]
    public void DirectCollapseUsesCurrentExpandedPositionInsteadOfOldArrangeAnchor() => Sta(() =>
    {
        using var vm = new NoteViewModel(new Note
        {
            Left = 180, Top = 140, Width = 360, Height = 260,
            CollapsedLeft = 40, CollapsedTop = 50
        }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            window.Show(); Pump();
            window.Left = 620; window.Top = 280; Pump();
            window.ToggleCollapsed(false); Pump();
            Assert.True(window.IsCollapsed);
            Assert.InRange(window.Left, 619, 621);
            Assert.InRange(window.Top, 279, 281);
            Assert.InRange(vm.Snapshot.CollapsedLeft ?? double.NaN, 619, 621);
            Assert.InRange(vm.Snapshot.CollapsedTop ?? double.NaN, 279, 281);
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Fact]
    public void ThinScrollbarHasWorkingTrackAndThemeAndFailureDot() => Sta(() =>
    {
        bool fail = false;
        using var vm = new NoteViewModel(new Note
        {
            Body = "작은 생각을 놓치지 않도록\n\n" + string.Join("\n", Enumerable.Range(1, 25).Select(i => $"{i:00}  오늘의 할 일과 아이디어")),
            Color = "#DCEBFA", FontSize = 16
        }, _ => fail ? Task.FromException(new IOException("테스트 저장 오류")) : Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            window.Show(); Pump();
            var root = (Grid)window.FindName("Root");
            Assert.Equal(22, root.RowDefinitions[0].ActualHeight);
            Assert.Equal(new Thickness(8, 7, 8, 7), window.Editor.Padding);
            var pin = Assert.Single(Descendants<ToggleButton>(root), button => button.Name == "PinToggle");
            var head = (System.Windows.Shapes.Path)pin.Template.FindName("PinHead", pin);
            Assert.Equal(Colors.Transparent, ((SolidColorBrush)head.Fill).Color);
            pin.IsChecked = true; Pump();
            Assert.True(vm.IsPinned);
            Assert.True(window.Topmost);
            Assert.NotEqual(Colors.Transparent, ((SolidColorBrush)head.Fill).Color);
            pin.IsChecked = false; Pump();
            Assert.False(window.Topmost);
            Assert.Empty(Descendants<CheckBox>(root));
            Assert.Equal(2, root.RowDefinitions.Count);
            var viewer = Descendants<ScrollViewer>(window.Editor).Single();
            var bar = Descendants<ScrollBar>(window.Editor).Single(b => b.Orientation == Orientation.Vertical);
            Assert.Equal(6, bar.ActualWidth);
            Assert.True(bar.Maximum > 0);
            var track = (Track)bar.Template.FindName("PART_Track", bar);
            Assert.True(track.IsDirectionReversed);
            Assert.True(track.ViewportSize > 0);
            viewer.ScrollToVerticalOffset(90); Pump();
            Assert.True(bar.Value > 0); Assert.Equal(bar.Value, track.Value);
            viewer.ScrollToVerticalOffset(0); Pump();
            var thumb = track.Thumb;
            var surface = (Border)thumb.Template.FindName("ThumbSurface", thumb);
            var first = ((SolidColorBrush)surface.Background).Color;
            vm.Color = "#FFDDE7"; Pump();
            Assert.NotEqual(first, ((SolidColorBrush)surface.Background).Color);
            thumb.Tag = true; Pump();
            Assert.Equal(SystemColors.WindowTextColor, ((SolidColorBrush)surface.Background).Color);
            Assert.Equal(1, surface.Opacity);
            thumb.ClearValue(FrameworkElement.TagProperty); Pump();
            Assert.Equal(.3, surface.Opacity);
            Assert.True(vm.FlushAsync().GetAwaiter().GetResult()); Pump();
            Render(window, "expanded.png");
            window.ToggleCollapsed(); Pump(); Render(window, "collapsed.png");
            window.ToggleCollapsed();
            fail = true; vm.Body += "\n저장 실패 검증";
            Assert.False(vm.FlushAsync().GetAwaiter().GetResult()); Pump();
            var dot = Descendants<Ellipse>(root).Single();
            Assert.Equal(Color.FromRgb(193, 61, 61), ((SolidColorBrush)dot.Fill).Color);
            Assert.Contains("테스트 저장 오류", dot.ToolTip.ToString());
            Render(window, "save-error.png");
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Fact]
    public void PlainTextInputPreservesWhitespaceSelectionAndUndoAfterSave() => Sta(() =>
    {
        using var vm = new NoteViewModel(new Note { Body = "  한글\r\n둘째 😊" }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            window.Show(); Pump();
            Assert.True(window.Editor.WordWrap);
            Assert.Null(window.Editor.TextArea.IndentationStrategy);
            Assert.False(window.Editor.Options.ConvertTabsToSpaces);
            Assert.False(window.Editor.Options.EnableHyperlinks);
            window.Editor.Select(4, 0);
            window.Editor.TextArea.PerformTextInput("\n");
            Assert.Equal("  한글\r\n\r\n둘째 😊", vm.Body);
            window.Editor.Select(0, 4);
            window.Editor.TextArea.PerformTextInput("교체😊");
            Assert.StartsWith("교체😊\r\n", vm.Body);
            window.Editor.Document.UndoStack.ClearAll();
            window.Editor.Select(window.Editor.Document.TextLength, 0);
            string before = vm.Body;
            window.Editor.TextArea.PerformTextInput("\t추가");
            int caret = window.Editor.CaretOffset;
            Assert.True(vm.FlushAsync().GetAwaiter().GetResult());
            Assert.Equal(caret, window.Editor.CaretOffset);
            window.Editor.Undo();
            Assert.Equal(before, vm.Body);
            window.Editor.Redo();
            Assert.Equal(before + "\t추가", vm.Body);
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void KoreanCompositionMakesRoomWithoutChangingTheDocument(int offset) => Sta(() =>
    {
        const string body = "앞쪽뒤쪽";
        using var vm = new NoteViewModel(new Note { Body = body, FontSize = 24 }, _ => Task.CompletedTask);
        var window = new NoteWindow(vm);
        try
        {
            var editor = window.Editor;
            var view = editor.TextArea.TextView;
            var composition = Assert.Single(view.ElementGenerators, generator => generator.GetType().Name == "KoreanImeComposition");
            var updatePreview = composition.GetType().GetMethod("UpdatePreview", BindingFlags.Instance | BindingFlags.NonPublic)!;
            window.Show(); Pump();
            editor.CaretOffset = offset;
            var originalLine = Assert.Single(view.VisualLines);
            double originalEnd = originalLine.GetVisualPosition(originalLine.VisualLength, VisualYPosition.LineTop).X;

            updatePreview.Invoke(composition, ["한"]);
            Pump();
            var line = Assert.Single(view.VisualLines);
            var inline = Assert.Single(line.Elements.OfType<InlineObjectElement>());
            var text = Assert.IsType<TextBlock>(inline.Element);
            Assert.Equal("한", text.Text);
            Assert.Equal(editor.FontSize, text.FontSize);
            Assert.Equal(offset, inline.RelativeTextOffset);
            Assert.True(line.GetVisualPosition(line.VisualLength, VisualYPosition.LineTop).X > originalEnd);
            Assert.Equal(body, vm.Body);
            Assert.Equal(offset, editor.CaretOffset);
            Assert.False(editor.CanUndo);

            updatePreview.Invoke(composition, [""]);
            Pump();
            Assert.Empty(Assert.Single(view.VisualLines).Elements.OfType<InlineObjectElement>());
            editor.TextArea.PerformTextInput("한");
            Assert.Equal(body.Insert(offset, "한"), vm.Body);
            editor.Undo();
            Assert.Equal(body, vm.Body);
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Render(Window window, string name)
    {
        var directory = Environment.GetEnvironmentVariable("OMNIMEMO_VISUAL_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        Directory.CreateDirectory(directory);
        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(System.IO.Path.Combine(directory, name)); encoder.Save(file);
    }
    private static void Sta(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception ex) { error = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "WPF test timed out");
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
