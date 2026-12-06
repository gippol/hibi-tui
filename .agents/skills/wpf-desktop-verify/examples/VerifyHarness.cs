// Template for an in-process STA WPF verification harness.
// Copy into <scratch-dir>/VerifyDesktop/Program.cs and adapt assertions to the target app.

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

var outDir = Path.Combine(AppContext.BaseDirectory, "shots");
Directory.CreateDirectory(outDir);

var failures = new List<string>();
void Check(string name, bool condition, string detail = "")
{
    if (condition) Console.WriteLine($"[PASS] {name}");
    else
    {
        Console.WriteLine($"[FAIL] {name} {detail}");
        failures.Add($"{name}: {detail}");
    }
}

T NewInternal<T>(params object?[] args)
{
    var ctors = typeof(T).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    foreach (var c in ctors)
    {
        var ps = c.GetParameters();
        if (ps.Length != args.Length) continue;
        var ok = true;
        for (var i = 0; i < ps.Length; i++)
        {
            if (args[i] is null)
            {
                if (ps[i].ParameterType.IsValueType && Nullable.GetUnderlyingType(ps[i].ParameterType) is null) { ok = false; break; }
            }
            else if (!ps[i].ParameterType.IsAssignableFrom(args[i]!.GetType())) { ok = false; break; }
        }
        if (ok) return (T)c.Invoke(args);
    }
    throw new InvalidOperationException($"Constructor not found for {typeof(T).Name}");
}

object? Call(object obj, string method, params object?[] args) =>
    obj.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(obj, args);

void Pump()
{
    var frame = new DispatcherFrame();
    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
    Dispatcher.PushFrame(frame);
}

void SaveShot(FrameworkElement el, string fileName)
{
    el.UpdateLayout();
    Pump();
    var w = Math.Max(1, (int)Math.Ceiling(el.ActualWidth));
    var h = Math.Max(1, (int)Math.Ceiling(el.ActualHeight));
    var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
    rtb.Render(el);
    var enc = new PngBitmapEncoder();
    enc.Frames.Add(BitmapFrame.Create(rtb));
    using var fs = File.Create(Path.Combine(outDir, fileName));
    enc.Save(fs);
}

var thread = new Thread(() =>
{
    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
    // Load the target assembly's theme dictionary:
    // app.Resources.MergedDictionaries.Add(new ResourceDictionary
    // {
    //     Source = new Uri("pack://application:,,,/<AssemblyName>;component/Theme.xaml", UriKind.Absolute),
    // });

    try
    {
        // Add window instantiation, Check(...), and SaveShot(...) calls here.
        Check("Harness initialized", true);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[EXCEPTION] {ex}");
        failures.Add(ex.ToString());
    }
    finally
    {
        app.Shutdown();
    }
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();

Console.WriteLine($"Total failures: {failures.Count}");
Environment.Exit(failures.Count == 0 ? 0 : 1);
