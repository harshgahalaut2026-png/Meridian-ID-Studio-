using Meridian.Core.Batch;
using Meridian.Core.Configuration;

namespace Meridian.Desktop.Services;

/// <summary>Offers to remove unfinished files left by interrupted jobs. Nothing is deleted without confirmation.</summary>
internal static class JobRecoveryPrompt
{
    public static void Run(AppPaths paths, IDialogService dialogs)
    {
        var jobs = JobRecovery.LoadAll(Path.Combine(paths.Root, "jobs")).Where(j => !j.IsRunning && j.Temps.Count > 0).ToList();
        if (jobs.Count == 0) return;
        var files = jobs.SelectMany(j => j.Temps).Distinct().ToList();
        var list = string.Join("\n", files.Take(15)) + (files.Count > 15 ? $"\nand {files.Count - 15} more" : string.Empty);
        if (!dialogs.Confirm("Unfinished files found",
                $"An earlier generation stopped before finishing. These temporary files are not usable outputs:\n\n{list}\n\nDelete them? Completed files are not touched.")) return;
        var failed = jobs.SelectMany(JobRecovery.DeleteTemps).Distinct().ToList();
        if (failed.Count > 0) Serilog.Log.Warning("Temporary files left in place: {Files}", failed);
    }
}
