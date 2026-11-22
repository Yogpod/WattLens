using System.Globalization;
using System.Runtime.CompilerServices;

namespace WattLens.Tests;

internal static class TestSetup
{
    /// <summary>Runs before any test, so nothing (including Log.Write) can reach the real profile.</summary>
    [ModuleInitializer]
    internal static void Init()
    {
        string folder = Path.Combine(Path.GetTempPath(), "WattLens-tests-" + Guid.NewGuid().ToString("N"));
        AppSettings.UseFolder(folder);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }
        };
    }
}

internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WattLens-test-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}
