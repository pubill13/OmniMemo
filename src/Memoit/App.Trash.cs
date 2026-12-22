using System.Windows;
using Memoit.Services;
using Memoit.Views;

namespace Memoit;

public partial class App
{
    private async Task DeleteNotesAsync(Window owner, IReadOnlyList<Guid> ids)
    {
        var selected = ids.Distinct().Where(id => notes.TryGetValue(id, out var vm) && vm.Snapshot.DeletedAt is null)
            .Select(id => notes[id]).ToArray();
        var targets = selected.Where(vm => vm.CanDelete).ToArray();
        if (targets.Length == 0) return;

        string summary = string.Join(", ", targets.Take(3).Select(vm => vm.Title));
        if (targets.Length > 3) summary += $" 외 {targets.Length - 3}개";
        int locked = selected.Length - targets.Length;
        string question = locked > 0 ? $"잠긴 메모 {locked}개를 제외하고 {targets.Length}개를 삭제할까요?"
            : targets.Length == 1 ? "이 메모를 삭제할까요?" : $"선택한 메모 {targets.Length}개를 삭제할까요?";
        if (MessageBox.Show(owner, $"{question}\n{summary}\n\n삭제한 메모는 휴지통에서 복원할 수 있습니다.",
            "메모 삭제", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            if (owner is NoteWindow { IsVisible: true } note)
            {
                // RunOperation disables existing windows until this task returns.
                note.IsEnabled = true;
                note.Activate();
                if (!note.IsCollapsed) note.Editor.Focus();
            }
            return;
        }

        var result = await TrashOperations.DeleteAsync(targets);
        foreach (var item in result.Succeeded)
            if (windows.TryGetValue(item.Before.Id, out var window)) window.Hide();
        if (result.Failed.Count > 0) ArrangementNotice($"{result.Failed.Count}개 메모를 삭제하지 못했습니다. 해당 메모는 이전 상태로 유지됩니다. 저장 상태에서 원인을 확인하세요.", true);
    }

    private async Task RestoreTrashAsync(Guid id)
    {
        if (!notes.TryGetValue(id, out var vm) || vm.Snapshot.DeletedAt is null) return;
        if (await TrashOperations.RestoreAsync(vm, vm.Snapshot with { DeletedAt = null, IsVisible = true }))
            ShowNote(vm);
        else ArrangementNotice("메모를 복원하지 못했습니다. 휴지통에서 다시 시도하세요.", true);
    }
}
