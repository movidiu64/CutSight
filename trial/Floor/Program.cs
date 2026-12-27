using Avalonia; using Avalonia.Controls; using Avalonia.Controls.ApplicationLifetimes; using Avalonia.OpenGL; using Avalonia.Themes.Fluent;
if (args.Contains("console")) { Thread.Sleep(-1); }
bool soft = args.Contains("soft");
AppBuilder.Configure<A>().UsePlatformDetect().With(new Win32PlatformOptions { RenderingMode = soft ? [Win32RenderingMode.Software] : [Win32RenderingMode.Wgl], WglProfiles = [new GlVersion(GlProfileType.OpenGL, 4, 0)] })
    .StartWithClassicDesktopLifetime([]);
class A : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).MainWindow = new Window { Title = "Floor", Width = 1500, Height = 900, Content = new Button { Content = "Text" } };
        base.OnFrameworkInitializationCompleted();
    }
}
