using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Memoit;
using Memoit.Models;
using Memoit.Services;
using Memoit.ViewModels;
using Memoit.Views;

internal sealed class VerificationApp : App
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly string output = Path.GetFullPath("artifacts/verification/delete-confirmation.json");
    private readonly List<string> checks = [];
    private Dictionary<Guid, NoteViewModel> Notes => (Dictionary<Guid, NoteViewModel>)Field("notes")!;
    private Dictionary<Guid, NoteWindow> WindowsById => (Dictionary<Guid, NoteWindow>)Field("windows")!;
    protected override async void OnStartup(StartupEventArgs e)
    {
        string data = Path.Combine(Path.GetDirectoryName(output)!, "undo-anchor-data-" + Guid.NewGuid().ToString("N"));
        string? error = null;
        try
        {
            Directory.CreateDirectory(data);
            Set("dataDirectory", data);
            var store = new NoteStore(Path.Combine(data, "notes.db"));
            Set("store", store);
            Set("backupAttempt", DateOnly.FromDateTime(DateTime.Now));
            await store.InitializeAsync();
            var monitor = MonitorCatalog.All().First();
            var options = new MonitorLayout { X = monitor.WorkArea.Width / monitor.Scale - 44, Y = 40 };
            typeof(MonitorLayout).GetProperty("NewNoteX")!.SetValue(options, 120d);
            typeof(MonitorLayout).GetProperty("NewNoteY")!.SetValue(options, 140d);
            var settings = new LayoutSettings { Monitors = new() { [monitor.Id] = options } };
            settings.Save(Path.Combine(data, "layout.json"));
            Set("layoutSettings", LayoutSettings.Load(Path.Combine(data, "layout.json")));
            Set("lastActiveNoteMonitor", monitor.Id);
            Call("CreateList");
            var first = await NewNote();
            var origin = WindowPlacement.GetBounds(first);
            Require(Math.Abs(origin.Left - monitor.WorkArea.Left - 120 * monitor.Scale) < 2
                && Math.Abs(origin.Top - monitor.WorkArea.Top - 140 * monitor.Scale) < 2, "New note did not use separately saved origin.");
            var second = await NewNote();
            Require((WindowPlacement.GetBounds(second).Location - origin.Location - new Vector(24 * monitor.Scale, 24 * monitor.Scale)).Length < 2,
                "Second note did not cascade from independent origin.");
            Require(WindowPlacement.GetBounds(first) == origin, "Existing note moved.");
            checks.Add("Separate monitor origin survives JSON reload and controls actual creation; second note cascades 24 DIP and first stays fixed.");

            var list = (Memoit.Views.MainWindow)Field("list")!;
            foreach (string context in new[] { "cross", "tile", "panel", "mini" })
            {
                if (Field("overlayPanel") is OverlayPanelWindow previous) previous.Hide();
                if (context is "panel" or "mini")
                {
                    Call("ShowOverlayPanel", false);
                    ((OverlayPanelWindow)Field("overlayPanel")!).SetCompact(context == "mini");
                }
                var note = await NewNote();
                var vm = (NoteViewModel)note.DataContext;
                var id = vm.Snapshot.Id;
                string body = $"{context} 메모\n삭제 직전에 입력한 내용";
                note.Editor.Text = body;
                Action request;
                if (context == "cross")
                {
                    note.Activate();
                    note.Editor.Focus();
                    note.Editor.Select(1, 2);
                    var cross = Buttons(note).Single(b => Equals(b.Content, "×"));
                    request = () => cross.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else
                {
                    note.ToggleCollapsed(false);
                    if (context == "tile")
                        WindowPlacement.Move(note, new Point(monitor.WorkArea.Right - 36 * monitor.Scale, monitor.WorkArea.Bottom - 36 * monitor.Scale));
                    var menu = ((Button)note.FindName("CollapsedTile")).ContextMenu!;
                    var delete = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "휴지통으로 이동"));
                    request = () => delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                var before = vm.Snapshot;
                await RespondToDelete(note, request, confirm: false);
                Require(note.IsVisible && vm.Snapshot.DeletedAt is null && vm.Body == body &&
                    vm.IsCollapsed == before.IsCollapsed, "Cancel lost note content or visibility.");
                if (context == "cross")
                    Require(note.EditorHasFocus && note.Editor.SelectionStart == 1 && note.Editor.SelectionLength == 2,
                        "Cancel did not return focus and selection to the editor.");
                await RespondToDelete(note, request, confirm: true);
                Require(!note.IsVisible && vm.Snapshot.DeletedAt is not null, "Confirmed deletion did not move the note to trash.");
                var stored = (await store.LoadAsync()).Single(n => n.Id == id);
                Require(stored.DeletedAt is not null && !stored.IsVisible && stored.Body == body, "Trash did not persist the latest content.");
                await (Task)Call("RestoreTrashAsync", id)!;
                await Settle();
                Require(vm.Snapshot.DeletedAt is null && WindowsById[id].IsVisible &&
                    vm.IsCollapsed == before.IsCollapsed && vm.Body == body, "Trash restore lost state or text.");
                checks.Add(context + ": cancel preserves the note, confirm persists the move without an undo notice, trash restore recovers the original.");
            }

            if (Field("overlayPanel") is OverlayPanelWindow overlay) overlay.Hide();
            Call("ShowList", false);
            await Settle();
            var rows = (ListBox)list.FindName("NoteList");
            rows.SelectedItems.Add(rows.Items[0]);
            rows.SelectedItems.Add(rows.Items[1]);
            var selected = list.SelectedIds.ToHashSet();
            Require(selected.Count == 2, "Expected two notes selected for the bulk operation.");
            var deleteSelection = (Button)list.FindName("DeleteSelectedButton");
            void DeleteSelection() => deleteSelection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await RespondToDelete(list, DeleteSelection, confirm: false);
            Require(selected.SetEquals(list.SelectedIds) && Notes.Values.All(vm => vm.Snapshot.DeletedAt is null),
                "Cancelling list deletion changed the selection or deleted a note.");
            await RespondToDelete(list, DeleteSelection, confirm: true);
            Require(selected.SetEquals((await store.LoadAsync()).Where(n => n.DeletedAt is not null).Select(n => n.Id)),
                "Bulk deletion did not persist exactly the selected notes.");
            Require(selected.All(id => !WindowsById[id].IsVisible) && rows.Items.Count == Notes.Count - selected.Count,
                "Bulk deletion did not refresh notes and list.");
            checks.Add("List selection survives cancellation. One confirmation moves exactly the selected notes without an undo notice.");

            rows.SelectAll();
            var protectedId = list.SelectedIds.First();
            var protectedNote = Notes[protectedId];
            protectedNote.IsDeleteLocked = true;
            Require(await protectedNote.FlushAsync(), "Could not save the deletion lock.");
            await Settle();
            Require(list.SelectedIds.Count == rows.Items.Count && rows.Items.Count > 1, "Lock changed the selection.");
            await RespondToDelete(list, DeleteSelection, confirm: true);
            var remaining = (await store.LoadAsync()).Single(n => n.DeletedAt is null);
            Require(remaining.Id == protectedId && remaining.IsDeleteLocked && WindowsById[protectedId].IsVisible,
                "Select-all deletion did not preserve the locked note.");
            Require(rows.Items.Count == 1 && !deleteSelection.IsEnabled, "Locked selection should disable deletion.");
            protectedNote.IsDeleteLocked = false;
            Require(deleteSelection.IsEnabled, "Unlock did not re-enable deletion.");
            await RespondToDelete(list, DeleteSelection, confirm: true);
            Require((await store.LoadAsync()).All(n => n.DeletedAt is not null), "Unlocked note did not move to trash.");
            checks.Add("Select-all keeps the locked note visible and saved. Unlocking enables deletion immediately.");
        }
        catch (Exception ex) { error = ex.ToString(); }
        finally
        {
            foreach (var window in WindowsById.Values.ToArray()) { window.AllowClose = true; window.Close(); }
            if (Field("overlayPanel") is OverlayPanelWindow panel) { panel.AllowClose = true; panel.Close(); }
            if (Field("list") is Memoit.Views.MainWindow list) { list.AllowClose = true; list.Close(); }
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, JsonSerializer.Serialize(new { success = error is null, error, dataDirectory = data, checks,
                limitations = "WPF routed commands in isolated windows with native confirmation dialogs. No personal database opened." }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine(File.ReadAllText(output));
            Shutdown(error is null ? 0 : 1);
        }
    }
    private async Task<NoteWindow> NewNote()
    {
        var before = WindowsById.Keys.ToHashSet();
        var method = typeof(App).GetMethod("NewNoteAsync", Private, null, [typeof(NoteWindow), typeof(string)], null)!;
        await (Task)method.Invoke(this, [null, null])!;
        await Settle();
        return WindowsById.Single(pair => !before.Contains(pair.Key)).Value;
    }
    private async Task RespondToDelete(Window owner, Action request, bool confirm)
    {
        // Only respond to the native modal dialog owned by this isolated test window.
        var handle = new WindowInteropHelper(owner).Handle;
        var reply = Task.Run(async () =>
        {
            const int yes = 6, no = 7;
            const uint enabledPopup = 6, getDefaultId = 0x400, click = 0x00F5;
            for (int attempt = 0; attempt < 200; attempt++)
            {
                await Task.Delay(25);
                var dialog = GetWindow(handle, enabledPopup);
                if (dialog == IntPtr.Zero || dialog == handle || !IsWindowVisible(dialog)) continue;
                GetWindowThreadProcessId(dialog, out var pid);
                if (pid != Environment.ProcessId) continue;
                var title = new StringBuilder(64);
                GetWindowText(dialog, title, title.Capacity);
                var cancel = GetDlgItem(dialog, no);
                if (cancel == IntPtr.Zero) continue;
                bool valid = title.ToString() == "메모 삭제" &&
                    (SendMessage(dialog, getDefaultId, 0, 0).ToInt64() & 0xffff) == no;
                var button = valid && confirm ? GetDlgItem(dialog, yes) : cancel;
                return button != IntPtr.Zero && PostMessage(button, click, 0, 0) && valid;
            }
            return false;
        });
        request();
        Require(await reply, "Expected an owned delete confirmation with No as the default.");
        await Until(() => !(bool)Field("busy")!);
        foreach (Window window in Windows)
        {
            if (!window.IsVisible) continue;
            Require(window.Title != "OmniMemo · 삭제 실행 취소" &&
                !Buttons(window).Any(b => b.IsVisible && (Equals(b.Content, "실행 취소") ||
                    System.Windows.Automation.AutomationProperties.GetName(b) == "삭제 실행 취소")),
                "Unexpected deletion undo notice in " + window.Title);
        }
    }

    private static IEnumerable<Button> Buttons(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button button) yield return button;
            foreach (var nested in Buttons(child)) yield return nested;
        }
    }
    private async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 100 && !condition(); i++) await Task.Delay(25);
        Require(condition(), "Timed out waiting for application operation.");
        await Settle();
    }
    private Task Settle() => Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task;
    private object? Field(string name) => typeof(App).GetField(name, Private)!.GetValue(this);
    private void Set(string name, object value) => typeof(App).GetField(name, Private)!.SetValue(this, value);
    private object? Call(string name, params object[] args) => typeof(App).GetMethod(name, Private)!.Invoke(this, args);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder title, int length);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint dialog, int id);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
}
internal static class Program
{
    [STAThread] private static int Main() => new VerificationApp { ShutdownMode = ShutdownMode.OnExplicitShutdown }.Run();
}
