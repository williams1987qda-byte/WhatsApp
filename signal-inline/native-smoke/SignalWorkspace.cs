using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ChatTranslator
{
    internal sealed class SignalWorkspace : UserControl
    {
        private static readonly string Executable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "SignalInline", "ChatTranslatorSignal.exe");
        private readonly Panel host = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(600, 0) };
        private readonly Button connect = new Button { Text = "打开 Signal", AutoSize = true };
        private readonly string profileId;
        private readonly SignalTranslationBridge bridge;
        private Process process;
        private IntPtr child;
        private bool opening;
        private readonly string languagePath;
        private readonly Dictionary<string, int> savedLanguages = new Dictionary<string, int>();
        private readonly Dictionary<string, string> sessionDrafts = new Dictionary<string, string>();
        private string selectedConversation;
        private bool loadingLanguage;

        private readonly ChineseDraftBox replyDraft = new ChineseDraftBox
        {
            Dock = DockStyle.Fill, Multiline = true, MaxLength = 4000, ScrollBars = ScrollBars.Vertical,
            AcceptsReturn = true, ImeMode = ImeMode.On, AccessibleName = "Signal 中文回复"
        };
        private sealed class ChineseDraftBox : TextBox
        {
            internal bool Composing { get; private set; }
            protected override void WndProc(ref Message message)
            {
                if (message.Msg == 0x010D) Composing = true;
                base.WndProc(ref message);
                if (message.Msg == 0x010E || message.Msg == 0x0008) Composing = false;
            }
        }
        private readonly Label replyStatus = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
        private readonly Button fillReply = new Button { AutoSize = true, Text = "翻译并填入" };
        private readonly ComboBox replyLanguage = new ComboBox { Width = 105, DropDownStyle = ComboBoxStyle.DropDownList };

        public SignalWorkspace(TranslationProviders providers, string profileId = null, string languagePath = null)
        {
            this.profileId = profileId;
            this.languagePath = languagePath;
            if (languagePath != null && File.Exists(languagePath))
            {
                try
                {
                    var stored = new JavaScriptSerializer().Deserialize<Dictionary<string, int>>(File.ReadAllText(languagePath));
                    if (stored != null)
                        foreach (var entry in stored) savedLanguages[entry.Key] = entry.Value;
                }
                catch (IOException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            bridge = new SignalTranslationBridge(providers);
            Dock = DockStyle.Fill;
            var toolbar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10), WrapContents = true
            };
            toolbar.Controls.Add(connect);
            toolbar.Controls.Add(status);
            Controls.Add(host);
            Controls.Add(BuildReplyBar(providers));
            Controls.Add(toolbar);
            connect.Enabled = File.Exists(Executable);
            status.Text = connect.Enabled ? "首次使用请扫描 Signal 连接二维码。" : "没有找到随安装包提供的 Signal 组件。";
            connect.Click += async (_, __) => await OpenIfNeeded();
            host.Resize += (_, __) => FitWindow();
            VisibleChanged += (_, __) =>
            {
                bridge.Active = Visible;
                if (Visible) FitWindow();
            };
            Disposed += (_, __) =>
            {
                CloseWorkspace();
                bridge.Dispose();
                process?.Dispose();
            };
        }

        private Control BuildReplyBar(TranslationProviders providers)
        {
            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom, Height = 42, ColumnCount = 4, RowCount = 1,
                Padding = new Padding(4), BackColor = Color.FromArgb(245, 250, 249)
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            bar.Controls.Add(replyDraft, 0, 0);
            var hint = new ToolTip();
            hint.SetToolTip(replyDraft, "输入中文，按 Enter 翻译并填入，Shift+Enter 换行");
            Disposed += (_, __) => hint.Dispose();
            var languageNames = new[] { "英语", "葡萄牙语", "西班牙语", "法语", "德语", "日语", "韩语", "阿拉伯语" };
            var languageCodes = new[] { "en", "pt", "es", "fr", "de", "ja", "ko", "ar" };
            replyLanguage.Items.AddRange(languageNames);
            replyLanguage.SelectedIndex = 0;
            bar.Controls.Add(replyLanguage, 1, 0);
            bar.Controls.Add(fillReply, 2, 0);
            bar.Controls.Add(replyStatus, 3, 0);
            var conversationClock = new Timer { Interval = 275 };
            conversationClock.Tick += (_, __) => SyncConversation();
            conversationClock.Start();
            Disposed += (_, __) => conversationClock.Dispose();
            replyLanguage.SelectedIndexChanged += (_, __) =>
            {
                if (loadingLanguage || selectedConversation == null || replyLanguage.SelectedIndex < 0) return;
                savedLanguages[selectedConversation] = replyLanguage.SelectedIndex;
                if (languagePath == null) return;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(languagePath));
                    var temp = languagePath + ".tmp";
                    File.WriteAllText(temp, new JavaScriptSerializer().Serialize(savedLanguages));
                    if (File.Exists(languagePath)) File.Replace(temp, languagePath, null);
                    else File.Move(temp, languagePath);
                }
                catch (IOException) { replyStatus.Text = "当前语言已选定，暂时无法保存到本机"; }
                catch (UnauthorizedAccessException) { replyStatus.Text = "当前语言已选定，暂时无法保存到本机"; }
            };
            replyDraft.KeyDown += (_, key) =>
            {
                if (key.KeyCode != Keys.Enter || key.Shift || key.Control || key.Alt || replyDraft.Composing) return;
                key.SuppressKeyPress = true;
                if (fillReply.Enabled) fillReply.PerformClick();
            };
            fillReply.Click += async (_, __) =>
            {
                var text = replyDraft.Text.Trim();
                var conversation = bridge.CurrentConversation;
                if (text.Length == 0) { replyStatus.Text = "请先输入中文回复"; return; }
                if (conversation == null) { replyStatus.Text = "请先在 Signal 打开一个聊天"; return; }
                if (bridge.HasDraft(conversation))
                {
                    replyStatus.Text = "请先处理 Signal 消息框中的草稿";
                    return;
                }
                var target = languageCodes[replyLanguage.SelectedIndex];
                fillReply.Enabled = false;
                replyStatus.Text = "正在翻译…";
                try
                {
                    var translated = await providers.Translate(text, "zh", target);
                    if (IsDisposed) return;
                    if (bridge.CurrentConversation != conversation || replyDraft.Text.Trim() != text)
                    {
                        replyStatus.Text = "聊天或草稿已变更，请重新翻译";
                        return;
                    }
                    if (bridge.HasDraft(conversation))
                    {
                        replyStatus.Text = "请先处理 Signal 消息框中的草稿";
                        return;
                    }
                    var id = bridge.QueueDraft(conversation, translated);
                    if (id != null)
                    {
                        for (var attempt = 0; attempt < 15 && !IsDisposed; attempt++)
                        {
                            await Task.Delay(450);
                            if (bridge.WasApplied(id))
                            {
                                if (!IsDisposed && replyDraft.Text.Trim() == text) replyDraft.Clear();
                                if (!IsDisposed) replyStatus.Text = "请确认译文后发送";
                                return;
                            }
                        }
                        bridge.CancelDraft(id);
                    }
                    if (!IsDisposed)
                    {
                        replyStatus.Text = "未填入消息框，请重试";
                    }
                }
                catch (Exception error)
                {
                    if (!IsDisposed) replyStatus.Text = error is InvalidOperationException
                        ? error.Message : "翻译失败，请检查设置中的翻译接口";
                }
                finally { if (!IsDisposed) fillReply.Enabled = true; }
            };
            return bar;
        }

        private void SyncConversation()
        {
            if (!Visible || IsDisposed) return;
            var current = bridge.CurrentConversation;
            if (current == null || current == selectedConversation) return;
            var previous = selectedConversation;
            if (previous != null)
            {
                if (replyDraft.TextLength > 0) sessionDrafts[previous] = replyDraft.Text;
                else sessionDrafts.Remove(previous);
                replyDraft.Text = sessionDrafts.TryGetValue(current, out var draft) ? draft : "";
                replyStatus.Text = "";
            }
            selectedConversation = current;
            loadingLanguage = true;
            replyLanguage.SelectedIndex = savedLanguages.TryGetValue(current, out var language) &&
                language >= 0 && language < replyLanguage.Items.Count ? language : 0;
            loadingLanguage = false;
        }

        internal async Task OpenIfNeeded()
        {
            if (opening || IsDisposed || !Visible || !File.Exists(Executable)) return;
            if (IsWindow(child))
            {
                FitWindow();
                return;
            }

            opening = true;
            connect.Enabled = false;
            status.Text = "正在打开 Signal…";
            try
            {
                bridge.Active = true;
                if (process == null || process.HasExited)
                {
                    var start = new ProcessStartInfo(Executable)
                    {
                        UseShellExecute = false,
                        WorkingDirectory = Path.GetDirectoryName(Executable)
                    };
                    start.EnvironmentVariables.Remove("ELECTRON_RUN_AS_NODE");
                    start.EnvironmentVariables.Remove("CHATTRANSLATOR_SIGNAL_PROFILE");
                    if (profileId != null)
                        start.EnvironmentVariables["CHATTRANSLATOR_SIGNAL_PROFILE"] = profileId;
                    start.EnvironmentVariables["CHATTRANSLATOR_SIGNAL_PIPE"] = bridge.Name;
                    start.EnvironmentVariables["CHATTRANSLATOR_HOST_HWND"] = host.Handle.ToInt64().ToString("X", CultureInfo.InvariantCulture);
                    using (var parent = Process.GetCurrentProcess())
                        start.EnvironmentVariables["CHATTRANSLATOR_HOST_PID"] = parent.Id.ToString(CultureInfo.InvariantCulture);
                    process?.Dispose();
                    process = Process.Start(start);
                }

                for (var attempt = 0; attempt < 100 && !IsDisposed; attempt++)
                {
                    await Task.Delay(500);
                    if (IsDisposed) return;
                    if (process == null || process.HasExited)
                    {
                        status.Text = process?.ExitCode == 74
                            ? "Windows 无法将 Signal 放入工作区。"
                            : "Signal 启动时退出（代码 " + (process?.ExitCode.ToString() ?? "未知") + "）。";
                        return;
                    }
                    var panel = host.Handle;
                    EnumChildWindows(panel, (window, _) =>
                    {
                        GetWindowThreadProcessId(window, out var pid);
                        if (pid != (uint)process.Id || GetParent(window) != panel) return true;
                        child = window;
                        return false;
                    }, IntPtr.Zero);
                    if (child != IntPtr.Zero)
                    {
                        FitWindow();
                        status.Text = "在聊天输入区设置译文语言。";
                        return;
                    }
                }
                if (!IsDisposed) status.Text = "50 秒内未检测到 Signal 工作区，可以再试一次。";
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                if (!IsDisposed) status.Text = "无法启动 Signal（Windows 错误 " + error.NativeErrorCode + "）。";
            }
            catch (InvalidOperationException)
            {
                if (!IsDisposed) status.Text = "Signal 启动中断，请重试。";
            }
            finally
            {
                opening = false;
                if (!IsDisposed) connect.Enabled = true;
            }
        }

        private void FitWindow()
        {
            if (!IsWindow(child)) return;
            SetWindowPos(child, IntPtr.Zero, 0, 0, host.ClientSize.Width, host.ClientSize.Height, 0x4014);
        }

        internal void CloseWorkspace()
        {
            if (IsWindow(child))
            {
                PostMessage(child, 0x0010, IntPtr.Zero, IntPtr.Zero);
                child = IntPtr.Zero;
            }
        }

        private delegate bool WindowVisitor(IntPtr window, IntPtr context);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, WindowVisitor visitor, IntPtr context);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    }
}
