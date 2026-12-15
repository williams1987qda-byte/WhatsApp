using System;
using System.Drawing;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace ChatTranslator
{
    internal sealed class TranslationProviders { }
    internal sealed class SignalTranslationBridge : IDisposable
    {
        internal SignalTranslationBridge(TranslationProviders providers) { }
        internal string Name = "ctsignal-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        internal bool Active;
        public void Dispose() { }
    }
    internal static class Smoke
    {
        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr child);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr child);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr child, uint flags);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr child, int index);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam,
            IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        private static T Read<T>(SignalWorkspace view, string field) =>
            (T)typeof(SignalWorkspace).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);

        [STAThread]
        private static int Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Application.EnableVisualStyles();
            var standaloneStart = new ProcessStartInfo(
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SignalInline", "ChatTranslatorSignal.exe"))
            { UseShellExecute = false, CreateNoWindow = true };
            standaloneStart.EnvironmentVariables.Remove("CHATTRANSLATOR_HOST_HWND");
            standaloneStart.EnvironmentVariables.Remove("CHATTRANSLATOR_HOST_PID");
            using (var standalone = Process.Start(standaloneStart))
            {
                if (!standalone.WaitForExit(12000)) { standalone.Kill(); Console.WriteLine("FAIL: standalone Signal kept running"); return 1; }
                if (standalone.ExitCode != 74) { Console.WriteLine("FAIL: standalone exit code " + standalone.ExitCode); return 1; }
                Console.WriteLine("PASS: bundled Signal cannot run as an independent Windows app");
            }
            using (var form = new Form { Width = 1000, Height = 690, StartPosition = FormStartPosition.CenterScreen })
            using (var view = new SignalWorkspace(new TranslationProviders(), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"))
            using (var second = new SignalWorkspace(new TranslationProviders(), "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"))
            using (var timer = new Timer { Interval = 500 })
            {
                var phase = 0;
                var confirmations = 0;
                var result = 1;
                var originalSecondPid = 0;
                var deadline = DateTime.UtcNow.AddSeconds(58);
                var active = view;
                int idleMinutes;
                if (!int.TryParse(Environment.GetEnvironmentVariable("SIGNAL_IDLE_MINUTES"), out idleMinutes) ||
                    idleMinutes < 1 || idleMinutes > 15) idleMinutes = 0;
                IntPtr idleChild = IntPtr.Zero;
                int idlePid = 0;
                TimeSpan idleCpu = TimeSpan.Zero;
                var idleClock = new Stopwatch();
                form.Controls.Add(view);
                form.Controls.Add(second);
                second.Visible = false;
                form.Shown += (_, __) =>
                {
                    timer.Start();
                    _ = view.OpenIfNeeded();
                };
                timer.Tick += (_, __) =>
                {
                    if (phase == 8 || phase == 9)
                    {
                        var currentChild = Read<IntPtr>(second, "child");
                        var currentProcess = Read<Process>(second, "process");
                        IntPtr reply;
                        if (currentChild != idleChild || currentProcess.Id != idlePid || currentProcess.HasExited ||
                            !IsWindowVisible(currentChild) ||
                            SendMessageTimeout(currentChild, 0, IntPtr.Zero, IntPtr.Zero, 2, 3000, out reply) == IntPtr.Zero)
                        {
                            Console.WriteLine("FAIL: Signal child failed window check after idle or restore");
                            form.Close();
                            return;
                        }
                        if (phase == 8)
                        {
                            Console.WriteLine("PASS: same child responds after idle seconds=" +
                                idleClock.Elapsed.TotalSeconds.ToString("F0") + ", process CPU seconds=" +
                                (currentProcess.TotalProcessorTime - idleCpu).TotalSeconds.ToString("F2"));
                            form.WindowState = FormWindowState.Minimized;
                            timer.Interval = 1000;
                            phase = 10;
                            return;
                        }
                        Console.WriteLine("PASS: same child responds after minimize and restore");
                        result = 0;
                        form.Close();
                        return;
                    }
                    if (phase == 10)
                    {
                        form.WindowState = FormWindowState.Normal;
                        form.Activate();
                        phase = 9;
                        return;
                    }
                    if (phase == 3)
                    {
                        if (IsWindowVisible(Read<IntPtr>(active, "child"))) { Console.WriteLine("FAIL: Signal remains visible while Translator is hidden"); form.Close(); return; }
                        Console.WriteLine("PASS: hiding Translator hides Signal");
                        form.Show();
                        form.Activate();
                        phase = 4;
                        confirmations = 0;
                        return;
                    }
                    var panel = Read<Panel>(active, "host");
                    var child = Read<IntPtr>(active, "child");
                    var status = Read<Label>(active, "status");
                    var center = panel.PointToScreen(new Point(panel.Width / 2, panel.Height / 2));
                    var hit = WindowFromPoint(center);
                    if (child != IntPtr.Zero && GetParent(child) == panel.Handle &&
                        (GetWindowLong(child, -16) & 0x40000000) != 0 &&
                        IsWindowVisible(child) && (hit == child || IsChild(child, hit)) &&
                        (phase != 6 || Read<Process>(active, "process").Id != originalSecondPid))
                    {
                        if (++confirmations >= 3)
                        {
                            if (phase++ == 0)
                            {
                                confirmations = 0;
                                Console.WriteLine("PASS: visible Signal window is a true Win32 child of the workspace");
                                form.Left += 70;
                                form.Top += 45;
                                form.Width -= 80;
                                form.Height -= 35;
                            }
                            else if (phase == 2)
                            {
                                Console.WriteLine("PASS: same child window stays visible after moving and resizing");
                                form.Hide();
                                phase = 3;
                            }
                            else if (phase == 5)
                            {
                                Console.WriteLine("PASS: the same Signal child reappears with Translator");
                                confirmations = 0;
                                view.Visible = false;
                                active = second;
                                second.Visible = true;
                                second.BringToFront();
                                _ = second.OpenIfNeeded();
                            }
                            else
                            {
                                var firstChild = Read<IntPtr>(view, "child");
                                if (firstChild == IntPtr.Zero || firstChild == child ||
                                    IsWindowVisible(firstChild) || GetParent(firstChild) != Read<Panel>(view, "host").Handle)
                                {
                                    Console.WriteLine("FAIL: original profile child disappeared after switching");
                                    form.Close();
                                    return;
                                }
                                Console.WriteLine("PASS: a second independent Signal instance is visible and the first remains attached");
                                if (phase == 6)
                                {
                                    originalSecondPid = Read<Process>(second, "process").Id;
                                    if (!Read<Button>(second, "refresh").Enabled) { form.Close(); return; }
                                    confirmations = 0;
                                    Read<Button>(second, "refresh").PerformClick();
                                }
                                else
                                {
                                    Console.WriteLine("PASS: refreshing Signal replaced the current process and kept the other workspace attached");
                                    if (idleMinutes == 0)
                                    {
                                        result = 0;
                                        form.Close();
                                        return;
                                    }
                                    var refreshed = Read<Process>(second, "process");
                                    idlePid = refreshed.Id;
                                    idleCpu = refreshed.TotalProcessorTime;
                                    idleChild = child;
                                    phase = 8;
                                    idleClock.Start();
                                    timer.Interval = idleMinutes * 60000;
                                    Console.WriteLine("Starting uninterrupted native idle: " + idleMinutes + " minutes");
                                    return;
                                }
                            }
                        }
                    }
                    else confirmations = 0;
                    if (DateTime.UtcNow > deadline)
                    {
                        Console.WriteLine("FAIL: " + status.Text + " child=" + child);
                        form.Close();
                    }
                };
                form.FormClosing += (_, __) => { view.CloseWorkspace(); second.CloseWorkspace(); };
                Application.Run(form);
                return result;
            }
        }
    }
}
