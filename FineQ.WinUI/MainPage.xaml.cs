using Microsoft.UI.Xaml.Controls;
using FineQ_WinUI.ViewModels;
using FineQ.Windows.Platform;
using uniffi.fineq_ffi;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace FineQ_WinUI;

/// <summary>
/// The main content page displayed inside the application window.
/// </summary>
public sealed partial class MainPage : Page
{
    public MainPageViewModel ViewModel { get; } = new();

    private Core? _core;
    private WindowsOutputSink? _sink;

    public MainPage()
    {
        InitializeComponent();

        try
        {
            _sink = new WindowsOutputSink();
            _core = Core.Live(_sink);
            _sink.AttachCore(_core);
            var snapshot = _core.Snapshot();
            FfiStatusText.Text = "FFI: Core.Live succeeded";
            SnapshotText.Text = $"Cues: {snapshot.Cues.Length}, title: {snapshot.Title}";
        }
        catch (Exception error)
        {
            var cause = error;
            while (cause.InnerException is not null)
            {
                cause = cause.InnerException;
            }

            FfiStatusText.Text = "FFI: failed with " + cause.GetType().Name;
            SnapshotText.Text = cause.Message;
        }
    }
}
