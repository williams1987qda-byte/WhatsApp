using System;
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

        private readonly ChineseDraftBox replyDraft = new ChineseDraftBox
        {
            Dock = DockStyle.Fill, Multiline = true, MaxLength = 4000, ScrollBars = ScrollBars.Vertical,
            AcceptsReturn = true, ImeMode = ImeMode.On, AccessibleName = "Signal 中文回复"
        };
        private readonly TextBox translatedPreview = new TextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, AccessibleName = "Signal 回复译文"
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
        private readonly Label replyStatus = new Label { AutoSize = true };
        private readonly Button fillReply = new Button { AutoSize = true, Text = "翻译并填入" };
        private readonly ComboBox replyLanguage = new ComboBox { Width = 105, DropDownStyle = ComboBoxStyle.DropDownList };

        public SignalWorkspace(TranslationProviders providers, string profileId = null)
        {
            this.profileId = profileId;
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
            var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 142, ColumnCount = 1, RowCount = 4, Padding = new Padding(8), BackColor = Color.FromArgb(245, 250, 249) };
            bar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            bar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bar.Controls.Add(new Label { Text = "中文回复　Enter 翻译并填入 · Shift+Enter 换行", AutoSize = true }, 0, 0);
            bar.Controls.Add(replyDraft, 0, 1);
            bar.Controls.Add(translatedPreview, 0, 2);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            var languageNames = new[] { "英语", "葡萄牙语", "西班牙语", "法语", "德语", "日语", "韩语", "阿拉伯语" };
            var languageCodes = new[] { "en", "pt", "es", "fr", "de", "ja", "ko", "ar" };
            replyLanguage.Items.AddRange(languageNames);
            replyLanguage.SelectedIndex = 0;
            actions.Controls.Add(replyLanguage);
            actions.Controls.Add(fillReply);
            actions.Controls.Add(replyStatus);
            bar.Controls.Add(actions, 0, 3);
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
                var target = languageCodes[replyLanguage.SelectedIndex];
                fillReply.Enabled = false;
                translatedPreview.Clear();
                replyStatus.Text = "正在翻译…";
                try
                {
                    var translated = await providers.Translate(text, "zh", target);
                    if (IsDisposed) return;
                    if (replyDraft.Text.Trim() != text)
                    {
                        replyStatus.Text = "草稿已修改，请重新翻译";
                        return;
                    }
                    translatedPreview.Text = translated;
                    if (bridge.HasDraft(conversation))
                    {
                        replyStatus.Text = "Signal 消息框已有草稿，译文已保留在上方";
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
                                if (!IsDisposed) replyStatus.Text = "已填进 Signal 消息框，请确认后发送";
                                return;
                            }
                        }
                        bridge.CancelDraft(id);
                    }
                    if (!IsDisposed)
                    {
                        replyStatus.Text = "未填入原消息框，译文已保留在上方";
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
