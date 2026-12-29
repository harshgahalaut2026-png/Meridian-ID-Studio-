using System.Windows;
using Meridian.Core.Reconstruction;

namespace Meridian.Desktop.Services;

/// <summary>Asks the user, on the UI thread, before an image is uploaded. Nothing is uploaded unless the answer is Yes.</summary>
public sealed class UploadConsentService : IUploadConsent
{
    private readonly IDialogService _dialogs;

    public UploadConsentService(IDialogService dialogs) => _dialogs = dialogs;

    public Task<bool> ConfirmUploadAsync(UploadDisclosure d, CancellationToken ct)
    {
        var text =
            $"Cloud AI will upload a copy of this image to:\n\n    {d.EndpointHost}\n    model: {d.Model}\n    {d.WidthPx} x {d.HeightPx} px, about {Math.Max(1, d.ApproximateBytes / 1024)} KB\n\n" +
            "The image will leave this PC. What the provider does with it is governed by that provider's terms, not by Meridian. " +
            "Do not upload images you are not allowed to share (for example photos of people who have not agreed, or confidential documents).\n\n" +
            "Upload this image now?";
        return Application.Current.Dispatcher.InvokeAsync(() => _dialogs.Confirm("Upload image to cloud AI?", text)).Task;
    }
}
