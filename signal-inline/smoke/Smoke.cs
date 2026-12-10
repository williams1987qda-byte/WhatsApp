using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ChatTranslator
{
    internal sealed class TranslationProviders { }
    internal sealed class SignalTranslationPanel : Panel
    {
        internal SignalTranslationPanel(TranslationProviders providers) { }
    }
    internal sealed class SignalTranslationBridge : IDisposable
    {
        internal string Name = "ctsignal-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        internal bool Active;
        internal SignalTranslationBridge(TranslationProviders providers) { }
        public void Dispose() { }
    }
    internal static class Smoke
    {
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr handle, uint flags);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int length);
        private static T Read<T>(SignalWorkspace work, string name)
        {
            return (T)typeof(SignalWorkspace).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(work);
        }

        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Application.EnableVisualStyles();
            var separate = args.Length > 0 && args[0] == "standalone";
            var result = 1;
            using (var form = new Form { Text = "Translator test workspace", Width = 1050, Height = 750 })
            using (var work = new SignalWorkspace(new TranslationProviders()))
            using (var timer = new Timer { Interval = 500 })
            {
                form.Controls.Add(work);
                var began = DateTime.UtcNow;
                var confirmed = 0;
                var moved = false;
                form.Shown += (sender, e) =>
                {
                    form.BeginInvoke((Action)(() =>
                    {
                        SetForegroundWindow(form.Handle);
                        var button = Read<Button>(work, "connect");
                        if (separate)
                            foreach (Control child in button.Parent.Controls)
                                if (child is Button && child != button) { button = (Button)child; break; }
                        button.PerformClick();
                        timer.Start();
                    }));
                };
                timer.Tick += (sender, e) =>
                {
                    var window = Read<IntPtr>(work, "signalWindow");
                    var host = Read<Panel>(work, "host");
                    var status = Read<Label>(work, "status");
                    var elapsed = (DateTime.UtcNow - began).TotalSeconds;
                    var point = host.PointToScreen(new Point(host.Width / 2, host.Height / 2));
                    var hit = WindowFromPoint(point);
                    var standalone = Read<bool>(work, "standalone");
                    var visible = window != IntPtr.Zero && IsWindowVisible(window);
                    var docked = visible && (hit == window || GetAncestor(hit, 2) == window);
                    if (visible && (separate ? standalone : docked && !standalone))
                    {
                        if (++confirmed >= 4)
                        {
                            if (!separate && !moved)
                            {
                                moved = true;
                                confirmed = 0;
                                form.Location = new Point(form.Left + 70, form.Top + 45);
                                form.Size = new Size(form.Width - 65, form.Height - 40);
                                return;
                            }
                            var title = new StringBuilder(250);
                            GetWindowText(window, title, title.Capacity);
                            Console.WriteLine("PASS mode=" + (standalone ? "standalone" : "workspace") + " title=" + title + " status=" + status.Text);
                            result = 0;
                            form.Close();
                        }
                    }
                    else confirmed = 0;
                    if (elapsed >= 55)
                    {
                        Console.WriteLine("FAIL visible=" + visible + " standalone=" + standalone + " status=" + status.Text);
                        form.Close();
                    }
                };
                form.FormClosed += (sender, e) => work.CloseWorkspace();
                Application.Run(form);
            }
            return result;
        }
    }
}
