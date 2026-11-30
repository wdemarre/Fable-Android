using Godot;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace Refii.AndroidRuntime;

/// <summary>
/// A Vulkan driver the player installs in place of the phone's (docs/android.md, "GPU driver"): an
/// AdrenoTools package, the zip of a driver library and its <c>meta.json</c> that Turnip builds ship as.
/// </summary>
/// <remarks>
/// Godot opens Vulkan before any game code runs, so the choice takes effect at the next start: the
/// engine asks the app's <c>librefii_gpu_driver.so</c> (src/gpu_driver/gpu_driver_android.cpp, engine
/// patch 0018) for the driver, and it reads this class's files in <c>user://gpu-driver/</c>:
/// <c>current/</c> holds the installed driver, <c>active</c> names its library while it is chosen.
///
/// A START THAT DOES NOT GET FAR SETS THE DRIVER ASIDE. The native side writes <c>launching</c> before it
/// opens the driver and the game removes it once it has drawn for a few seconds (<see cref="ConfirmStarted"/>);
/// a start that finds it still there uses the phone's driver and leaves <c>failed</c> naming the
/// library, which <see cref="Describe"/> reports and <see cref="UseInstalled"/> clears.
///
/// One driver is installed at a time: installing another replaces it.
/// </remarks>
internal static class AndroidGpuDriver
{
    /// <summary>How long the game draws before a start with the custom driver counts as good.</summary>
    public const double ConfirmSeconds = 5.0;

    private const long MaxLibraryBytes = 256L * 1024 * 1024;

    private static string Root => Path.Combine(OS.GetUserDataDir(), "gpu-driver");
    private static string Current => Path.Combine(Root, "current");
    private static string ActiveFile => Path.Combine(Root, "active");
    private static string FailedFile => Path.Combine(Root, "failed");
    private static string LaunchingFile => Path.Combine(Root, "launching");

    /// <summary>An installed driver as its <c>meta.json</c> names it.</summary>
    public sealed record Package(string Name, string Library, string Version);

    /// <summary>The installed driver, or null when there is none or its files are damaged.</summary>
    public static Package? Installed
    {
        get
        {
            try
            {
                string meta = Path.Combine(Current, "meta.json");
                if (!File.Exists(meta)) return null;
                Package? package = Parse(File.ReadAllText(meta));
                return package != null && File.Exists(Path.Combine(Current, package.Library)) ? package : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>Whether the next start loads the installed driver.</summary>
    public static bool Chosen => File.Exists(ActiveFile);

    /// <summary>The library a start with the custom driver did not get past, or null.</summary>
    public static string? Failed => ReadLine(FailedFile);

    /// <summary>
    /// Removes the start marker once the game has drawn for <see cref="ConfirmSeconds"/>: a start with
    /// the custom driver got this far. Called by the Android host at every start; never throws.
    /// </summary>
    public static void ConfirmStarted()
    {
        try
        {
            if (File.Exists(LaunchingFile))
            {
                File.Delete(LaunchingFile);
                GD.Print("[gpu-driver] the custom driver started: " + RenderingServer.GetVideoAdapterName());
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning("[gpu-driver] cannot confirm the start: " + error.Message);
        }
    }

    /// <summary>
    /// Installs the AdrenoTools package at <paramref name="uri"/> (a document the picker gave) in place of
    /// any earlier one and chooses it for the next start.
    /// </summary>
    /// <returns>What happened, for the launcher to show.</returns>
    public static string Install(string uri)
    {
        string download = Path.Combine(Root, "download.zip");
        string staging = Path.Combine(Root, "current.new");
        try
        {
            Directory.CreateDirectory(Root);
            File.Delete(download);
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            AndroidModPicker.CopyDocument(uri, download);
            Package package;
            using (ZipArchive zip = ZipFile.OpenRead(download))
            {
                ZipArchiveEntry meta = zip.Entries
                    .Where(entry => entry.Name == "meta.json")
                    .OrderBy(entry => entry.FullName.Count(c => c == '/'))
                    .FirstOrDefault()
                    ?? throw new InvalidDataException("The zip has no meta.json: it is not an AdrenoTools driver package");
                string folder = meta.FullName[..^meta.Name.Length];
                string text;
                using (var reader = new StreamReader(meta.Open())) text = reader.ReadToEnd();
                package = Parse(text) ?? throw new InvalidDataException("meta.json names no usable libraryName");
                ZipArchiveEntry library = zip.GetEntry(folder + package.Library)
                    ?? throw new InvalidDataException("The zip has no " + package.Library + ", which meta.json names");
                if (library.Length <= 0 || library.Length > MaxLibraryBytes)
                    throw new InvalidDataException(package.Library + " has an unsupported size");
                Directory.CreateDirectory(staging);
                File.WriteAllText(Path.Combine(staging, "meta.json"), text);
                library.ExtractToFile(Path.Combine(staging, package.Library));
            }
            if (!IsElf(Path.Combine(staging, package.Library)))
                throw new InvalidDataException(package.Library + " is not a driver library");
            if (Directory.Exists(Current)) Directory.Delete(Current, true);
            Directory.Move(staging, Current);
            Choose(package);
            return Label(package) + " is installed. It is used from the next start: close the app and open it again.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return "The GPU driver was not installed: " + error.Message;
        }
        finally
        {
            try
            {
                File.Delete(download);
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Chooses the installed driver for the next start, also after it was set aside.</summary>
    /// <returns>What happened, for the launcher to show.</returns>
    public static string UseInstalled()
    {
        Package? package = Installed;
        if (package == null) return "No GPU driver is installed.";
        try
        {
            Choose(package);
            return Label(package) + " is used from the next start: close the app and open it again.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "The GPU driver was not chosen: " + error.Message;
        }
    }

    /// <summary>Goes back to the phone's own driver from the next start. The installed one stays.</summary>
    /// <returns>What happened, for the launcher to show.</returns>
    public static string UseSystem()
    {
        try
        {
            File.Delete(ActiveFile);
            File.Delete(LaunchingFile);
            return "The phone's own GPU driver is used from the next start: close the app and open it again.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "The GPU driver was not changed: " + error.Message;
        }
    }

    /// <summary>What the launcher says about the driver: the one drawing now and the next start's.</summary>
    public static string Describe()
    {
        string running = RenderingServer.GetVideoAdapterName() + " (Vulkan " + RenderingServer.GetVideoAdapterApiVersion() + ")";
        Package? package = Installed;
        string next = package == null ? "No custom driver is installed."
            : Chosen ? "Next start: " + Label(package) + "."
            : "Next start: the phone's own driver. Installed: " + Label(package) + ".";
        string? failed = Failed;
        if (failed != null && !Chosen)
            next += " The last start with " + failed + " did not get far, so the phone's driver came back.";
        return "Drawing with " + running + ". " + next;
    }

    private static void Choose(Package package)
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(ActiveFile, package.Library + "\n");
        File.Delete(FailedFile);
        File.Delete(LaunchingFile);
    }

    private static Package? Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        string library = Text(root, "libraryName");
        if (library.Length == 0 || library.Length > 127 || library != Path.GetFileName(library) ||
            library is "." or ".." || !library.EndsWith(".so", StringComparison.Ordinal) ||
            library.Equals("meta.json", StringComparison.OrdinalIgnoreCase))
            return null;
        string name = Text(root, "name");
        return new Package(name.Length > 0 ? name : library, library, Text(root, "driverVersion"));
    }

    private static string Text(JsonElement root, string property) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out JsonElement value) &&
        value.ValueKind == JsonValueKind.String ? (value.GetString() ?? "").Trim() : "";

    private static string Label(Package package) =>
        package.Version.Length > 0 && !package.Name.Contains(package.Version, StringComparison.Ordinal)
            ? package.Name + " (" + package.Version + ")" : package.Name;

    private static bool IsElf(string path)
    {
        Span<byte> header = stackalloc byte[4];
        using FileStream stream = File.OpenRead(path);
        return stream.Read(header) == 4 && header[0] == 0x7F && header[1] == (byte)'E' && header[2] == (byte)'L' && header[3] == (byte)'F';
    }

    private static string? ReadLine(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string line = File.ReadAllText(path).Trim();
            return line.Length > 0 ? line : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
