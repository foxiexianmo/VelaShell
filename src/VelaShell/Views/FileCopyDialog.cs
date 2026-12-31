using Avalonia.Controls;
using VelaShell.Core.Resources;
using VelaShell.ViewModels;

namespace VelaShell.Views;

internal static class FileCopyDialog
{
    internal static async Task<CopyChoice> ChooseAsync(Control pane, object expected, CopyConflict conflict)
    {
        if (pane.DataContext != expected || TopLevel.GetTopLevel(pane) is not Window { IsVisible: true } owner)
            throw new InvalidOperationException(Strings.Get("Sftp_ConfirmUnavailable"));

        string body = !conflict.CanOverwrite ? Strings.Format("FileCopy_KeepOnly", conflict.Path)
            : conflict.Directory ? Strings.Format("FileCopy_Merge", conflict.Path)
            : Strings.Format("FileCopy_Replace", conflict.Path);
        string duplicate = Strings.Get("FileCopy_Create");
        string[] choices = conflict.CanOverwrite
            ? [Strings.Get("Sftp_ConflictOverwrite"), duplicate, Strings.Cancel]
            : [duplicate, Strings.Cancel];
        int result = await MessageDialog.ChooseAsync(owner, Strings.Get("Sftp_FileExistsTitle"), body,
            choices, primaryIndex: choices.Length - 2, cancelResult: choices.Length - 1,
            kind: MessageDialogKind.Warning, focusPrimary: true);
        if (pane.DataContext != expected || !owner.IsVisible) return CopyChoice.Cancel;
        if (result == choices.Length - 2) return CopyChoice.Duplicate;
        return result == 0 && conflict.CanOverwrite ? CopyChoice.Overwrite : CopyChoice.Cancel;
    }
}
