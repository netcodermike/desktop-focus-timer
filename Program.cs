using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

public sealed class Session
{
    public int FocusMinutes { get; set; } = 25;
    public int BreakMinutes { get; set; } = 5;
    public int Completed { get; set; }
    public bool IsBreak { get; private set; }
    public bool Running { get; private set; }
    public TimeSpan Remaining { get; private set; } = TimeSpan.FromMinutes(25);
    internal TimeSpan Duration => TimeSpan.FromMinutes(IsBreak ? BreakMinutes : FocusMinutes);
    internal double Progress => Math.Clamp(1 - Remaining.TotalSeconds / Duration.TotalSeconds, 0, 1);

    private DateTimeOffset? deadline;

    public void Start(DateTimeOffset now)
    {
        if (Running) return;
        deadline = now + Remaining;
        Running = true;
    }

    public bool Pause(DateTimeOffset now)
    {
        bool completed = Tick(now);
        Running = false;
        deadline = null;
        return completed;
    }

    public void Reset()
    {
        Running = false;
        deadline = null;
        Remaining = Duration;
    }

    public bool Tick(DateTimeOffset now)
    {
        if (!Running || deadline is null) return false;
        Remaining = deadline.Value - now;
        if (Remaining > TimeSpan.Zero) return false;
        if (!IsBreak) Completed++;
        IsBreak = !IsBreak;
        Reset();
        return true;
    }
}

class Program
{
    static string ClockText(TimeSpan remaining)
    {
        int seconds = (int)Math.Ceiling(remaining.TotalSeconds);
        return $"{seconds / 60:00}:{seconds % 60:00}";
    }

    static int SelfTest()
    {
        var session = new Session();
        var now = DateTimeOffset.UnixEpoch;
        session.Start(now);
        if (session.Pause(now.AddMinutes(10)) || session.Remaining != TimeSpan.FromMinutes(15)
            || Math.Abs(session.Progress - .4) > 1e-12)
            return 1;
        session.Start(now.AddHours(1));
        if (!session.Pause(now.AddHours(1).AddMinutes(15)) || !session.IsBreak || session.Completed != 1
            || session.Running || session.Progress != 0 || session.Remaining != TimeSpan.FromMinutes(5))
            return 1;
        if (session.Pause(now.AddHours(1).AddMinutes(16)) || session.Completed != 1
            || ClockText(TimeSpan.FromMilliseconds(1)) != "00:01"
            || ClockText(TimeSpan.FromMinutes(25) - TimeSpan.FromMilliseconds(200)) != "25:00")
            return 1;
        var copy = JsonSerializer.Deserialize<Session>(JsonSerializer.Serialize(session));
        return copy?.Completed == 1 ? 0 : 1;
    }

    static Window CreateWindow(Session session, string path)
    {
        var window = new Window { Title = "Focus Timer", Width = 480, Height = 540, MinWidth = 420,
            MinHeight = 480, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var panel = new StackPanel { Margin = new Thickness(28) };
        window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var phase = new TextBlock { FontSize = 26 };
        var clock = new TextBlock { FontSize = 72, Margin = new Thickness(0, 20, 0, 10) };
        var progress = new ProgressBar { Height = 8, Margin = new Thickness(0, 0, 0, 12), Minimum = 0, Maximum = 1 };
        AutomationProperties.SetName(progress, "Phase progress");
        var total = new TextBlock();
        panel.Children.Add(phase);
        panel.Children.Add(clock);
        panel.Children.Add(progress);
        panel.Children.Add(total);
        var focus = new TextBox { Text = session.FocusMinutes.ToString(), Margin = new Thickness(0, 6, 0, 10) };
        var rest = new TextBox { Text = session.BreakMinutes.ToString(), Margin = new Thickness(0, 6, 0, 10) };
        AutomationProperties.SetName(focus, "Focus minutes");
        AutomationProperties.SetName(rest, "Break minutes");
        panel.Children.Add(new TextBlock { Text = "Focus minutes (1–180)" });
        panel.Children.Add(focus);
        panel.Children.Add(new TextBlock { Text = "Break minutes (1–60)" });
        panel.Children.Add(rest);

        void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(session));
                File.Move(temporary, path, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(window, "Save failed: " + error.Message);
            }
        }

        void Complete()
        {
            Save();
            System.Media.SystemSounds.Asterisk.Play();
            window.Activate();
        }

        void Draw()
        {
            phase.Text = session.IsBreak ? "Take a break" : "Time to focus";
            clock.Text = ClockText(session.Remaining);
            progress.Value = session.Progress;
            total.Text = $"Completed focus sessions: {session.Completed}";
            focus.IsEnabled = rest.IsEnabled = !session.Running;
        }

        void AddButton(string label, Action action)
        {
            var button = new Button { Content = label, Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(0, 8, 0, 0) };
            button.Click += (_, _) => { action(); Draw(); };
            panel.Children.Add(button);
        }

        AddButton("Start / resume", () => session.Start(DateTimeOffset.UtcNow));
        AddButton("Pause", () =>
        {
            if (session.Pause(DateTimeOffset.UtcNow)) Complete();
        });
        AddButton("Apply durations and reset", () =>
        {
            if (!int.TryParse(focus.Text, out var focusMinutes) || focusMinutes is < 1 or > 180
                || !int.TryParse(rest.Text, out var breakMinutes) || breakMinutes is < 1 or > 60)
            {
                MessageBox.Show(window, "Enter whole minutes in the displayed ranges.");
                return;
            }
            session.FocusMinutes = focusMinutes;
            session.BreakMinutes = breakMinutes;
            session.Reset();
            Save();
        });
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            if (session.Tick(DateTimeOffset.UtcNow)) Complete();
            Draw();
        };
        window.Loaded += (_, _) => timer.Start();
        window.Closed += (_, _) => { timer.Stop(); Save(); };
        Draw();
        return window;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--self-test")) return SelfTest();

        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NetCoderMike", "FocusTimer", "settings.json");
        Session session;
        try
        {
            session = File.Exists(path) ? JsonSerializer.Deserialize<Session>(File.ReadAllText(path)) ?? new() : new();
            if (session.FocusMinutes is < 1 or > 180 || session.BreakMinutes is < 1 or > 60 || session.Completed < 0)
                throw new InvalidDataException("Invalid settings");
            session.Reset();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            MessageBox.Show("Cannot read saved settings: " + error.Message);
            return 1;
        }
        var app = new Application();
        app.Run(CreateWindow(session, path));
        return 0;
    }
}
