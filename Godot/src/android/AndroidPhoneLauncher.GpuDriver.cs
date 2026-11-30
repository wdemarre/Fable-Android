using Godot;

namespace Refii.AndroidRuntime;

/// <summary>The installer's GPU driver section: install an AdrenoTools package and choose it or the phone's own (AndroidGpuDriver).</summary>
public partial class AndroidPhoneLauncher
{
    private Label? _gpuDriverStatus;
    private Button? _gpuDriverInstall, _gpuDriverUse, _gpuDriverSystem;
    private string _gpuDriverMessage = "";

    /// <summary>Adds the section under the installer's buttons.</summary>
    private void AddGpuDriverControls(VBoxContainer box)
    {
        box.AddChild(new HSeparator());
        box.AddChild(new Label { Text = "GPU driver (Adreno only, experimental)", ThemeTypeVariation = "HeaderSmall" });
        _gpuDriverStatus = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        box.AddChild(_gpuDriverStatus);
        _gpuDriverInstall = Button(box, "Install a GPU driver (AdrenoTools .zip)", PickGpuDriver);
        _gpuDriverUse = Button(box, "Use the installed GPU driver", () => ShowGpuDriver(AndroidGpuDriver.UseInstalled()));
        _gpuDriverSystem = Button(box, "Use the phone's own GPU driver", () => ShowGpuDriver(AndroidGpuDriver.UseSystem()));
        ShowGpuDriver("");
    }

    /// <summary>Picks a driver package in Android's document picker and installs it.</summary>
    private void PickGpuDriver()
    {
        Error error = DisplayServer.FileDialogShow("Install a GPU driver", "", "", false,
            DisplayServer.FileDialogMode.OpenFile,
            // Some file managers report no MIME type for a zip: show every document and let the installer check it.
            new[] { "*.zip;AdrenoTools driver package;*/*" },
            Callable.From<bool, string[], int>((selected, paths, _) =>
            {
                if (!selected || paths.Length != 1) return;
                string uri = paths[0];
                Callable.From(() => ShowGpuDriver(AndroidGpuDriver.Install(uri))).CallDeferred();
            }));
        if (error != Error.Ok) ShowGpuDriver("The Android document picker could not open: " + error);
    }

    /// <summary>States the driver in use and the next start's, after <paramref name="message"/>, and enables what applies.</summary>
    private void ShowGpuDriver(string message)
    {
        _gpuDriverMessage = message;
        if (_gpuDriverStatus == null) return;
        string state = AndroidGpuDriver.Describe();
        _gpuDriverStatus.Text = _gpuDriverMessage.Length > 0 ? _gpuDriverMessage + "\n" + state : state;
        bool installed = AndroidGpuDriver.Installed != null;
        bool chosen = AndroidGpuDriver.Chosen;
        if (_gpuDriverUse != null) _gpuDriverUse.Disabled = !installed || chosen;
        if (_gpuDriverSystem != null) _gpuDriverSystem.Disabled = !chosen;
    }
}
