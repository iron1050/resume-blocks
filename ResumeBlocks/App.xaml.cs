using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;

namespace ResumeBlocks;

public partial class App : Application
{
    Mutex? _single;

    // Switches, mostly for testing:
    //   --data <folder>   use another library folder
    //   --export <file>   write the last open resume as a PDF and quit
    //   --mcp             let Claude read the library and save resumes, over standard input and output
    //   --theme <light|dark>
    //   --api <address>   send imports to a stand-in server on this computer
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string? Arg(string name) => Array.IndexOf(e.Args, name) is >= 0 and var i && i + 1 < e.Args.Length ? e.Args[i + 1] : null;

        if (Arg("--theme") is { } theme) ThemeMode = theme == "light" ? ThemeMode.Light : ThemeMode.Dark;
        if (Arg("--api") is { } api && Uri.TryCreate(api, UriKind.Absolute, out var uri) && uri.IsLoopback) Importer.Base = uri;
        var dir = Arg("--data") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Resume Blocks");

        var key = "ResumeBlocks-" + Hash(dir);
        if (e.Args.Contains("--mcp")) { ServeMcp(dir, key); return; }

        // Two copies saving to one library would overwrite each other. A change from Claude holds this only for a moment.
        _single = new Mutex(false, key);
        if (!Enter(_single, 1000))
        {
            MessageBox.Show("Resume Blocks is already open.", "Resume Blocks");
            Shutdown();
            return;
        }

        var store = new Store(dir);
        try
        {
            if (Arg("--export") is { } file)
            {
                var db = store.Load(out _);
                var id = store.LoadPrefs().ResumeId;
                var r = db.Resumes.FirstOrDefault(x => x.Id == id) ?? db.Resumes[0];
                File.WriteAllBytes(file, Pdf.Write(LayoutEngine.Build(db.Contact, r), r.Name, db.Contact.Name));
                Shutdown();
                return;
            }
            var window = new MainWindow(store);
            window.Show();
            _ = Mcp.Listen(key, window.Answer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Your library folder can't be used:\n{dir}\n\n{ex.Message}", "Resume Blocks");
            Shutdown(1);
        }
    }

    async void ServeMcp(string dir, string key)
    {
        try { await Mcp.Serve(dir, key); }
        catch (IOException) { } // the other side is gone
        Shutdown();
    }

    public static bool Enter(Mutex mutex, int milliseconds)
    {
        try { return mutex.WaitOne(milliseconds); }
        catch (AbandonedMutexException) { return true; } // its last owner quit without letting go
    }

    static string Hash(string dir) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(dir).ToLowerInvariant())))[..16];
}

/// <summary>Visible when the value is true, a non-empty string, or a non-zero count. Parameter "not" flips it.</summary>
public class ShowConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c)
    {
        bool on = value switch { bool b => b, string s => s.Length > 0, int n => n > 0, null => false, _ => true };
        return on != (parameter as string == "not") ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}
