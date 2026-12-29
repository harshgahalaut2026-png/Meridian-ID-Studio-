using System.Windows;
using Meridian.Core.Projects;
using Microsoft.Win32;

namespace Meridian.Desktop.Services;

public enum SavePromptResult { Save, Discard, Cancel }

/// <summary>Dialogs used by the project commands. Kept behind an interface so the view model has no direct dialog calls.</summary>
public interface IProjectPrompts
{
    SavePromptResult AskSaveChanges(string projectName);
    string? PickProjectToOpen();
    string? PickProjectToSave(string suggestedName);
    bool AskRecover(RecoverableProject project);
    void ShowWarnings(string title, IReadOnlyList<string> lines);
}

public sealed class ProjectPrompts : IProjectPrompts
{
    private const string Filter = "Meridian project (*.meridian)|*.meridian|All files (*.*)|*.*";

    public SavePromptResult AskSaveChanges(string projectName)
    {
        var answer = MessageBox.Show($"Save changes to \"{projectName}\" before continuing?", "Meridian",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
        {
            MessageBoxResult.Yes => SavePromptResult.Save,
            MessageBoxResult.No => SavePromptResult.Discard,
            _ => SavePromptResult.Cancel
        };
    }

    public string? PickProjectToOpen()
    {
        var dialog = new OpenFileDialog { Filter = Filter, CheckFileExists = true, Title = "Open Meridian project" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickProjectToSave(string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            Filter = Filter, FileName = suggestedName, DefaultExt = ProjectFormat.Extension,
            AddExtension = true, OverwritePrompt = true, Title = "Save Meridian project"
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public bool AskRecover(RecoverableProject project) =>
        MessageBox.Show(
            $"Meridian did not close normally last time. A recovery copy of \"{project.Name}\" was saved at {project.SavedUtc.ToLocalTime():g}.\n\nRecover it now?",
            "Recover unsaved work", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public void ShowWarnings(string title, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return;
        var shown = lines.Take(12).ToList();
        var text = string.Join(Environment.NewLine, shown.Select(l => "- " + l));
        if (lines.Count > shown.Count) text += $"{Environment.NewLine}... and {lines.Count - shown.Count} more.";
        MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
