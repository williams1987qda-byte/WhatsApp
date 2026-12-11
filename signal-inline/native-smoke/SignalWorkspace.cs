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
        private Size fittedSize;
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
                        fittedSize = Size.Empty;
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
            var size = host.ClientSize;
            if (!Visible || !IsWindow(child) || size == fittedSize || size.Width == 0 || size.Height == 0) return;
            if (SetWindowPos(child, IntPtr.Zero, 0, 0, size.Width, size.Height, 0x4014)) fittedSize = size;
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
