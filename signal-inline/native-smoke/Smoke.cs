using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace ChatTranslator
{
    internal sealed class TranslationProviders
    {
        internal System.Threading.Tasks.Task<string> Translate(string text, string source, string target) =>
            System.Threading.Tasks.Task.FromResult(text == "signal 123" ? "Olá" : "Unexpected");
    }
    internal sealed class SignalTranslationBridge : IDisposable
    {
        internal SignalTranslationBridge(TranslationProviders providers) { }
        internal string Name = "ctsignal-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        internal bool Active;
        internal string CurrentConversation => Active ? "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa" : null;
        private string applied;
        internal bool HasDraft(string conversation) => false;
        internal string QueueDraft(string conversation, string text)
        {
            if (conversation != CurrentConversation || text != "Olá") return null;
            return applied = "test";
        }
        internal bool WasApplied(string id) => applied == id;
        internal void CancelDraft(string id) { }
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
        private static T Read<T>(SignalWorkspace view, string field) =>
            (T)typeof(SignalWorkspace).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);

        [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
        [STAThread]
        private static int Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Application.EnableVisualStyles();
            using (var form = new Form { Width = 1000, Height = 690, StartPosition = FormStartPosition.CenterScreen })
            using (var view = new SignalWorkspace(new TranslationProviders(), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"))
            using (var second = new SignalWorkspace(new TranslationProviders(), "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"))
            using (var timer = new Timer { Interval = 500 })
            {
                var phase = 0;
                var confirmations = 0;
                var checkedTyping = false;
                var typingRequested = false;
                var clicked = false;
                var result = 1;
                var deadline = DateTime.UtcNow.AddSeconds(58);
                var active = view;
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
                    var draft = Read<TextBox>(view, "replyDraft");
                    var replyStatus = Read<Label>(view, "replyStatus");
                    if (typingRequested && !checkedTyping)
                    {
                        if (!clicked && draft.Text == "signal 123")
                        {
                            Console.WriteLine("PASS: Windows keystrokes entered the native Signal composer");
                            clicked = true;
                            keybd_event(13, 0, 0, UIntPtr.Zero);
                            keybd_event(13, 0, 2, UIntPtr.Zero);
                        }
                        if (clicked && replyStatus.Text.Contains("请确认译文后发送"))
                        {
                            checkedTyping = true;
                            Console.WriteLine("PASS: Enter from the native composer translated and received the draft acknowledgement");
                        }
                    }
                    var panel = Read<Panel>(active, "host");
                    var child = Read<IntPtr>(active, "child");
                    var status = Read<Label>(active, "status");
                    var center = panel.PointToScreen(new Point(panel.Width / 2, panel.Height / 2));
                    var hit = WindowFromPoint(center);
                    if (child != IntPtr.Zero && GetParent(child) == panel.Handle &&
                        (GetWindowLong(child, -16) & 0x40000000) != 0 &&
                        IsWindowVisible(child) && (hit == child || IsChild(child, hit)))
                    {
                        if (++confirmations >= 3)
                        {
                            if (!typingRequested)
                            {
                                typingRequested = true;
                                draft.Focus();
                                form.BeginInvoke((Action)(() =>
                                {
                                    foreach (var key in "SIGNAL 123")
                                    {
                                        keybd_event((byte)key, 0, 0, UIntPtr.Zero);
                                        keybd_event((byte)key, 0, 2, UIntPtr.Zero);
                                    }
                                }));
                            }
                            if (!checkedTyping && DateTime.UtcNow <= deadline) return;
                            if (!checkedTyping) { Console.WriteLine("FAIL: native input was not verified, draft=" + draft.Text); form.Close(); return; }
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
                                    GetParent(firstChild) != Read<Panel>(view, "host").Handle)
                                {
                                    Console.WriteLine("FAIL: original profile child disappeared after switching");
                                    form.Close();
                                    return;
                                }
                                Console.WriteLine("PASS: a second independent Signal instance is visible and the first remains attached");
                                result = 0;
                                form.Close();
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
