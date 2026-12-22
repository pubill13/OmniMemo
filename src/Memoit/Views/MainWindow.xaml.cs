using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using Memoit.Models;

namespace Memoit.Views;

public partial class MainWindow : Window
{
    private List<Note> _notes = [];
    private bool refreshingSelection;
    public bool AllowClose { get; set; }
    public string SearchText => SearchBox.Text;
    public bool ShowingTrash => false;
    public event Action? RefreshRequested;
    public event Action? NewNoteRequested;
    public event Action? SettingsRequested;
    public event Action? TrashRequested;
    public event Action<Guid>? OpenNoteRequested;
    public event Action<Guid>? DeleteRequested;
    public event Action<Guid>? HideRequested;
    public event Action<IReadOnlyList<Guid>>? DeleteSelectedRequested;
    public event Action? SearchChanged;
    public IReadOnlyList<Guid> SelectedIds => NoteList.SelectedItems.Cast<NoteRow>().Select(row => row.Id).ToArray();

    public MainWindow()
    {
        InitializeComponent();
        Closing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } };
    }

    public void SetNotes(IEnumerable<Note> notes, bool trash = false)
    {
        _notes = notes.Where(n => n.DeletedAt is null).OrderByDescending(n => n.UpdatedAt).ToList();
        RefreshList();
    }

    public void FocusSearch() { SearchBox.Focus(); SearchBox.SelectAll(); }

    private void RefreshList()
    {
        if (NoteList is null) return;
        var focused = Keyboard.FocusedElement as FrameworkElement;
        Guid? focusedId = NoteList.IsKeyboardFocusWithin && focused?.DataContext is NoteRow focusedRow ? focusedRow.Id : null;
        var selected = SelectedIds.ToHashSet();
        var query = SearchText.Trim();
        var items = new List<NoteRow>();
        foreach (var note in _notes)
        {
            int match = note.Body.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (match >= 0) items.Add(new NoteRow(note, match, query.Length));
        }

        refreshingSelection = true;
        try
        {
            NoteList.ItemsSource = items;
            foreach (var row in items.Where(row => selected.Contains(row.Id))) NoteList.SelectedItems.Add(row);
        }
        finally { refreshingSelection = false; }
        if (focusedId is Guid id && items.FirstOrDefault(row => row.Id == id) is { } replacement)
            FocusRow(replacement);
        EmptyLabel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyLabel.Text = query.Length > 0 ? "검색 결과가 없습니다. 다른 검색어를 입력해 보세요." : "새 메모를 눌러 시작하세요.";
        UpdateSelection();
    }

    private void FocusRow(NoteRow row)
    {
        NoteList.ScrollIntoView(row);
        NoteList.UpdateLayout();
        if (NoteList.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem container) container.Focus();
    }

    private void UpdateSelection()
    {
        int count = NoteList.SelectedItems.Count;
        int locked = NoteList.SelectedItems.Cast<NoteRow>().Count(row => !row.CanDelete);
        DeleteSelectedButton.IsEnabled = count > locked;
        string status = string.IsNullOrWhiteSpace(SearchText)
            ? $"전체 메모 {_notes.Count}개" : $"검색 결과 {NoteList.Items.Count}개 / 전체 {_notes.Count}개";
        if (count > 0) status += $" · {count}개 선택";
        if (locked > 0) status += $" · 잠금 {locked}개 제외";
        if (SectionLabel.Text == status) return;
        SectionLabel.Text = status;
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(SectionLabel)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e) { RefreshList(); SearchChanged?.Invoke(); }
    private void OnClearSearch(object sender, RoutedEventArgs e) { SearchBox.Clear(); SearchBox.Focus(); }
    private void OnActive(object sender, RoutedEventArgs e)
    {
        RefreshRequested?.Invoke();
        SearchChanged?.Invoke();
    }
    private void OnTrash(object sender, RoutedEventArgs e) => TrashRequested?.Invoke();
    private void OnNew(object sender, RoutedEventArgs e) => NewNoteRequested?.Invoke();
    private void OnSettings(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void OnDeleteSelected(object sender, RoutedEventArgs e)
    {
        if (DeleteSelectedButton.IsEnabled) DeleteSelectedRequested?.Invoke(SelectedIds);
    }
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!refreshingSelection) UpdateSelection();
    }

    private void OnRowPressed(object sender, MouseButtonEventArgs e)
    {
        // Listen on the card so double-clicks on a checkbox or scrollbar never open an unrelated selection.
        if (e.ClickCount != 2) return;
        OpenNoteRequested?.Invoke(RowId(sender));
        e.Handled = true;
    }
    private void OnRowRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NoteRow row } && !NoteList.SelectedItems.Contains(row))
            NoteList.SelectedItems.Add(row);
    }
    private static Guid RowId(object sender) => ((NoteRow)((FrameworkElement)sender).DataContext).Id;
    private void OnOpenButton(object sender, RoutedEventArgs e) => OpenNoteRequested?.Invoke(RowId(sender));
    private void OnContextHide(object sender, RoutedEventArgs e) => HideRequested?.Invoke(RowId(sender));
    private void OnContextDelete(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NoteRow { CanDelete: true } row }) DeleteRequested?.Invoke(row.Id);
    }
    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not ListBoxItem { DataContext: NoteRow row }) return;
        OpenNoteRequested?.Invoke(row.Id);
        e.Handled = true;
    }
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.N) { NewNoteRequested?.Invoke(); e.Handled = true; }
            if (e.Key == Key.F) { FocusSearch(); e.Handled = true; }
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None || !SearchBox.IsKeyboardFocused) return;
        if (e.Key == Key.Escape && SearchText.Length > 0) { SearchBox.Clear(); e.Handled = true; }
        if (NoteList.Items.Count == 0 || NoteList.Items[0] is not NoteRow first) return;
        if (e.Key == Key.Enter) { OpenNoteRequested?.Invoke(first.Id); e.Handled = true; }
        if (e.Key == Key.Down) { FocusRow(first); e.Handled = true; }
    }

    private sealed class NoteRow(Note note, int match, int length)
    {
        public Guid Id => note.Id;
        public string Title => note.Title;
        public string Color => note.Color;
        public bool CanHide => note.IsVisible;
        public bool CanDelete => note.CanDelete;
        public string Details => note.UpdatedAt.ToLocalTime().ToString("yyyy.MM.dd HH:mm")
            + (note.IsVisible ? "" : " · 숨김") + (note.IsCollapsed ? " · 접힘" : "") + (note.IsPinned ? " · 항상 위" : "");

        // Only realized cards need an excerpt. Bound the work even for multi-megabyte, single-line notes.
        private (string Before, string Match, string After)? preview;
        private (string Before, string Match, string After) Preview => preview ??= GetPreview();
        public string Before => Preview.Before;
        public string Match => Preview.Match;
        public string After => Preview.After;
        public Visibility PreviewVisibility => Before.Length + Match.Length + After.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        private (string, string, string) GetPreview()
        {
            const int limit = 140;
            string body = note.Body;
            int start = Math.Max(0, match - 12);
            if (start > 0 && char.IsLowSurrogate(body[start])) start--;
            int end = start + Math.Min(limit, body.Length - start);
            if (end < body.Length && char.IsHighSurrogate(body[end - 1])) end--;
            string excerpt = body[start..end];
            string tail = end < body.Length ? "…" : "";
            if (length == 0)
            {
                var content = excerpt.AsSpan().TrimStart();
                int firstLine = content.IndexOfAny('\r', '\n');
                if (firstLine >= 0) content = content[(firstLine + 1)..].TrimStart();
                else if (content.Length <= 80 && tail.Length == 0) return ("", "", "");
                return (content.ToString() + tail, "", "");
            }

            excerpt = excerpt.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            int from = match - start;
            int to = Math.Min(end, match + length) - start;
            return ((start > 0 ? "…" : "") + excerpt[..from], excerpt[from..to], excerpt[to..] + tail);
        }
    }
}
