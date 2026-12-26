#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property UseWindowsForms=true
#:property PublishAot=false
// Checks on Windows what no unit test can: the new window (src/CutSight.Desktop) in the panel of the real Notepad++. The mouse and the
// keys are those of Windows, and what the window shows is read through UI Automation, as a screen reader does. Pictures of each step
// go into a folder.
//
//   dotnet run tools/docked-check.cs -- <folder with notepad++.exe> <program.nc> <folder for the pictures>
//
// It needs a desktop that nobody uses meanwhile, and OpenGL (on a server: opengl32.dll of Mesa beside the viewer).
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;

string folder = Path.GetFullPath(args[0]), program = Path.GetFullPath(args[1]), pictures = Path.GetFullPath(args[2]);
Directory.CreateDirectory(pictures);
int step = 0, failed = 0;
Win.SetProcessDpiAwarenessContext(-4);
using var editor = Process.Start(new ProcessStartInfo(Path.Combine(folder, "notepad++.exe"), $"-nosession \"{program}\"") { WorkingDirectory = folder })!;
Process? viewer = null;
try
{
    nint main = Until("Notepad++ has its window", () => Win.FindWindow("Notepad++", null), w => w != 0);
    Win.ShowWindow(main, 3); // maximised
    Win.SetForegroundWindow(main);
    uint command = Until("the menu has the viewer", () => Win.Command(Win.GetMenu(main), "CutSight viewer"), c => c != 0);
    Win.PostMessageW(main, 0x0111, (nint)command, 0);

    viewer = Until("the viewer has started", () => Process.GetProcessesByName("CutSight").FirstOrDefault(), p => p is not null)!;
    nint docked = Until("it is in the panel", () => Win.ChildOf(main, viewer.Id), w => w != 0);
    var view = AutomationElement.FromHandle(docked);
    Until("the program came over", () => Name(view, "FileTitle"), t => t == Path.GetFileName(program));
    Picture("started");

    // At the first start the panel has almost half of Notepad++, not the 200 pixels that Notepad++ gives. Its edge is then pulled to the left.
    Win.GetWindowRect(docked, out var narrow);
    Win.GetWindowRect(main, out var whole);
    Check($"the panel starts wide enough ({narrow.Right - narrow.Left} of {whole.Right - whole.Left})", (narrow.Right - narrow.Left) * 5 > (whole.Right - whole.Left) * 2);
    int middle = (narrow.Top + narrow.Bottom) / 2;
    Win.Drag(narrow.Left - 3, middle, narrow.Left - 160, middle);
    Until("the view follows the panel", () => { Win.GetWindowRect(docked, out var r); return r.Right - r.Left; }, w => w > narrow.Right - narrow.Left + 100);
    Thread.Sleep(1500);
    Picture("wider");
    Check("there is a 3D view", !Seen(view, "NoGraphics"));

    // Keys to a field of the docked window.
    Click(Find(view, "SectionButton"));
    var field = Until("the page of the section opens", () => view.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)), f => f is not null)!;
    Click(field);
    Win.Press(0x41, control: true);
    Win.Type("12.5");
    Until("a number is typed in the docked window", () => Value(field), v => v == "12.5");
    Win.Press(0x0D);
    Picture("section");
    Click(Find(view, "SectionButton"));

    // A menu is a window of its own, and goes away with a click in Notepad++.
    AutomationElement? Item() => Popups(viewer.Id).Select(w => w.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "SheetItem"))).FirstOrDefault(e => e is not null);
    Click(Find(view, "FileMenuButton"));
    Until("the menu opens", Item, f => f is not null);
    Picture("menu");
    var text = Win.ChildOfClass(main, "Scintilla");
    Win.GetWindowRect(text, out var place);
    string status = Name(view, "SelectionStatus");
    Win.Click((place.Left + place.Right) / 2, (place.Top + place.Bottom) / 2);
    Until("a click in Notepad++ closes it", Item, f => f is null);
    Until("the line of the caret is shown in the view", () => Name(view, "SelectionStatus"), t => t != status);

    // Back to Notepad++: the keys are its own again, and what is typed is read by the viewer.
    string before = Name(view, "NextCaption");
    Win.Press(0x23); // End
    Win.Type(" X"); // without its number: an error, which the panel shows
    Until("typed in Notepad++, read by the viewer", () => Name(view, "NextCaption"), t => t != before);
    Picture("typed");

    // Simulation with the keys, after a click in the 3D view.
    Win.GetWindowRect(docked, out var area);
    Win.Click(area.Left + (area.Right - area.Left) * 2 / 5, area.Top + (area.Bottom - area.Top) * 2 / 3);
    string clock = Name(view, "SimClock");
    Win.Press(0x20);
    Until("Space starts the simulation", () => Name(view, "SimClock"), t => t != clock);
    Thread.Sleep(1500);
    Win.Press(0x20);
    Picture("simulation");

    // The other window, over that of Notepad++.
    Click(Find(view, "ToolsButton"));
    Until("the window of the tools opens", () => Win.WindowsOf(viewer.Id).Count, n => n > 0);
    Thread.Sleep(1000);
    Picture("tools");
    Win.Press(0x1B);
    Until("Esc closes it", () => Win.WindowsOf(viewer.Id).Count, n => n == 0);

    editor.Kill();
    Until("without Notepad++ the viewer ends", () => viewer.HasExited, gone => gone);
}
catch (Exception ex)
{
    Console.WriteLine(ex);
    failed++;
    Picture("failed");
}
finally
{
    if (!editor.HasExited) editor.Kill();
    if (viewer is { HasExited: false }) viewer.Kill();
}
return failed == 0 ? 0 : 1;

void Check(string what, bool good)
{
    Console.WriteLine($"{(good ? "ok    " : "FAILED")}  {what}");
    if (!good) failed++;
}

T Until<T>(string what, Func<T> look, Func<T, bool> good)
{
    var clock = Stopwatch.StartNew();
    while (true)
    {
        T now = look();
        if (good(now))
        {
            Check(what, true);
            return now;
        }
        if (clock.Elapsed > TimeSpan.FromSeconds(25))
        {
            Check($"{what} (is: {now})", false);
            Picture("failed");
            return now;
        }
        Thread.Sleep(100);
    }
}

AutomationElement Find(AutomationElement view, string id)
{
    var clock = Stopwatch.StartNew();
    while (true)
    {
        if (view.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id)) is { } found)
            return found;
        if (clock.Elapsed > TimeSpan.FromSeconds(25))
            throw new InvalidOperationException($"{id} is not in the window");
        Thread.Sleep(100);
    }
}

bool Seen(AutomationElement view, string id) => view.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id)) is { } found && !found.Current.IsOffscreen;

string Name(AutomationElement view, string id) => Find(view, id).Current.Name;

string Value(AutomationElement field) => ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;

void Click(AutomationElement on)
{
    var r = on.Current.BoundingRectangle;
    Win.Click((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
}

IEnumerable<AutomationElement> Popups(int process) =>
    AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, process)).Cast<AutomationElement>()
        .Concat(Win.WindowsOf(process).Select(AutomationElement.FromHandle));

void Picture(string name)
{
    var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
    using var image = new Bitmap(screen.Width, screen.Height);
    using (var g = Graphics.FromImage(image)) g.CopyFromScreen(screen.Location, Point.Empty, screen.Size);
    image.Save(Path.Combine(pictures, $"{++step:00}-{name}.png"));
}

#pragma warning disable CS0649 // fields that Windows reads, left at zero
static class Win
{
    public struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool Each(nint window, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public int Type;
        public Data Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct Data
    {
        [FieldOffset(0)] public Mouse Mouse;
        [FieldOffset(0)] public Key Key;
    }

    private struct Mouse { public int X, Y, Wheel; public uint Flags, Time; public nint Extra; }

    private struct Key { public ushort Code, Scan; public uint Flags, Time; public nint Extra; }

    public static nint ChildOf(nint window, int process) => Children(window).FirstOrDefault(w => ProcessOf(w) == process);

    public static nint ChildOfClass(nint window, string name) => Children(window).FirstOrDefault(w => IsWindowVisible(w) && ClassOf(w) == name);

    public static List<nint> WindowsOf(int process)
    {
        var found = new List<nint>();
        EnumWindows((w, _) => { if (IsWindowVisible(w) && ProcessOf(w) == process) found.Add(w); return true; }, 0);
        return found;
    }

    /// <summary>The number of a command in a menu or in one of its submenus.</summary>
    public static uint Command(nint menu, string text)
    {
        for (int i = 0; i < GetMenuItemCount(menu); i++)
        {
            if (GetSubMenu(menu, i) is var inner and not 0)
            {
                if (Command(inner, text) is var there and not 0) return there;
                continue;
            }
            var name = new char[200];
            int length = GetMenuStringW(menu, (uint)i, name, name.Length, 0x400);
            if (new string(name, 0, length).Split('\t')[0].Replace("&", "") == text) return GetMenuItemID(menu, i);
        }
        return 0;
    }

    public static void Click(int x, int y)
    {
        SetCursorPos(x, y);
        Thread.Sleep(80);
        Send(0x0002);
        Thread.Sleep(40);
        Send(0x0004);
        Thread.Sleep(250);
    }

    public static void Drag(int x, int y, int toX, int toY)
    {
        SetCursorPos(x, y);
        Thread.Sleep(200);
        Send(0x0002);
        for (int i = 1; i <= 20; i++)
        {
            SetCursorPos(x + (toX - x) * i / 20, y + (toY - y) * i / 20);
            Send(0x0001); // a move, so that the window hears of it
            Thread.Sleep(25);
        }
        Send(0x0004);
    }

    /// <summary>Real keys, as the keyboard sends them: digits, capital letters, space, minus and point.</summary>
    public static void Type(string text)
    {
        foreach (char c in text)
        {
            Press(c switch { '-' => (ushort)0xBD, '.' => (ushort)0xBE, _ => c }, shift: char.IsLetter(c));
            Thread.Sleep(30);
        }
    }

    public static void Press(ushort key, bool shift = false, bool control = false)
    {
        if (control) Send(0x11, up: false);
        if (shift) Send(0x10, up: false);
        Send(key, up: false);
        Send(key, up: true);
        if (shift) Send(0x10, up: true);
        if (control) Send(0x11, up: true);
        Thread.Sleep(30);
    }

    private static void Send(uint mouse) => SendInput(1, [new Input { Type = 0, Data = new Data { Mouse = new Mouse { Flags = mouse } } }], Marshal.SizeOf<Input>());

    private static void Send(ushort key, bool up) =>
        SendInput(1, [new Input { Type = 1, Data = new Data { Key = new Key { Code = key, Scan = (ushort)MapVirtualKeyW(key, 0), Flags = up ? 2u : 0 } } }], Marshal.SizeOf<Input>());

    private static List<nint> Children(nint window)
    {
        var found = new List<nint>();
        EnumChildWindows(window, (w, _) => { found.Add(w); return true; }, 0);
        return found;
    }

    private static int ProcessOf(nint window)
    {
        _ = GetWindowThreadProcessId(window, out int process);
        return process;
    }

    private static string ClassOf(nint window)
    {
        var name = new char[200];
        return new string(name, 0, GetClassNameW(window, name, name.Length));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindow(string? name, string? title);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint window, int how);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] public static extern nint GetMenu(nint window);
    [DllImport("user32.dll")] public static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] public static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint window, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Each each, nint data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, Each each, nint data);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, char[] name, int length);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] private static extern nint GetSubMenu(nint menu, int at);
    [DllImport("user32.dll")] private static extern uint GetMenuItemID(nint menu, int at);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetMenuStringW(nint menu, uint item, char[] text, int length, uint how);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint how);
}
