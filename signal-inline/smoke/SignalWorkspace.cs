using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ChatTranslator
{
    internal sealed class SignalWorkspace : UserControl
    {
        private const int WindowStyle = -16;
        private const int Child = 0x40000000;
        private const int Popup = unchecked((int)0x80000000);
        private const int Frame = 0x00C40000;
        private readonly Panel host = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(590, 0) };
        private readonly Button connect = new Button { Text = "打开 Signal", AutoSize = true };
        private static readonly string InlineSignal = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "SignalInline", "ChatTranslatorSignal.exe");
        private SignalTranslationBridge translationBridge;
        private Process inlineProcess;
        private readonly Timer rediscover = new Timer { Interval = 150 };
        private bool positionedWindow;
        private bool standalone;
        private int checkedPlacement;
        private IntPtr lastForeground;
        private Form layoutForm;
        private bool positionedVisible;
        private Rectangle positionedBounds;
        private string activeExecutable;
        private int windowError;
        private IntPtr signalWindow;
        private int originalStyle;
        private Rectangle originalBounds;

        public SignalWorkspace(TranslationProviders providers)
        {
            Dock = DockStyle.Fill;
            var toolbar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10), WrapContents = true
            };
            toolbar.Controls.Add(connect);
            if (File.Exists(InlineSignal))
            {
                var separate = new Button { Text = "单独窗口打开", AutoSize = true };
                separate.Click += async (_, __) =>
                {
                    if (!connect.Enabled) return;
                    if (IsWindow(signalWindow)) Detach();
                    standalone = true;
                    await Connect();
                };
                toolbar.Controls.Add(separate);
            }
            var download = new LinkLabel { Text = "安装官方 Signal Desktop", AutoSize = true, Margin = new Padding(10, 7, 10, 0) };
            download.LinkClicked += (_, __) => OpenDownload();
            if (!File.Exists(InlineSignal)) toolbar.Controls.Add(download);
            else download.Dispose();
            toolbar.Controls.Add(status);
            Controls.Add(host);
            if (File.Exists(InlineSignal))
                translationBridge = new SignalTranslationBridge(providers);
            else
                Controls.Add(new SignalTranslationPanel(providers));
            VisibleChanged += (_, __) =>
            {
                if (translationBridge != null) translationBridge.Active = Visible || standalone;
            };
            Disposed += (_, __) =>
            {
                if (layoutForm != null)
                {
                    layoutForm.LocationChanged -= ParentBoundsChanged;
                    layoutForm.SizeChanged -= ParentBoundsChanged;
                }
                rediscover.Dispose();
                translationBridge?.Dispose();
                inlineProcess?.Dispose();
            };
            Controls.Add(toolbar);
            status.Text = "首次使用请打开 Signal，再用手机 Signal 的「已连接的设备」扫描二维码。";
            UpdateConnectButton();
            connect.Click += async (_, __) =>
            {
                if (standalone && IsWindow(signalWindow)) Detach();
                standalone = false;
                checkedPlacement = 0;
                positionedVisible = false;
                await Connect();
            };
            host.Resize += (_, __) => FitWindow();
            ParentChanged += (_, __) =>
            {
                if (layoutForm != null)
                {
                    layoutForm.LocationChanged -= ParentBoundsChanged;
                    layoutForm.SizeChanged -= ParentBoundsChanged;
                }
                layoutForm = FindForm();
                if (layoutForm != null)
                {
                    layoutForm.LocationChanged += ParentBoundsChanged;
                    layoutForm.SizeChanged += ParentBoundsChanged;
                }
            };
            host.VisibleChanged += (_, __) => FitWindow();
            host.HandleDestroyed += (_, __) => Detach();
            rediscover.Tick += (_, __) =>
            {
                if (IsWindow(signalWindow))
                {
                    if (positionedWindow) FitWindow();
                    return;
                }
                if (!Visible || activeExecutable == null) return;
                var candidate = FindWindow(activeExecutable, inlineProcess);
                if (candidate != IntPtr.Zero && Attach(candidate)) ShowAttached();
            };
        }

        private void OpenDownload()
        {
            try { Process.Start(new ProcessStartInfo("https://signal.org/download/") { UseShellExecute = true }); }
            catch (Exception) { status.Text = "无法打开下载页，请在浏览器访问 signal.org/download。"; }
        }

        private static string FindSignal()
        {
            if (File.Exists(InlineSignal)) return InlineSignal;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var paths = new[] { Path.Combine(local, "Programs", "signal-desktop", "Signal.exe"),
                                Path.Combine(programs, "Signal", "Signal.exe") };
            return Array.Find(paths, File.Exists);
        }

        private void UpdateConnectButton()
        {
            connect.Text = FindSignal() == null ? "安装并打开 Signal" : "打开 Signal";
        }

        private async Task<bool> InstallSignal()
        {
            var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "winget.exe");
            if (!File.Exists(alias))
            {
                status.Text = "此电脑缺少 Windows 应用安装程序。请使用上方官方 Signal 安装链接。";
                return false;
            }
            status.Text = "正在通过 Windows 下载并安装官方 Signal…";
            using (var installer = Process.Start(new ProcessStartInfo(alias,
                "install --id OpenWhisperSystems.Signal --exact --source winget --silent --accept-source-agreements --accept-package-agreements --disable-interactivity")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            }))
            {
                if (installer != null) await Task.Run(() => installer.WaitForExit());
            }
            if (IsDisposed) return false;
            if (FindSignal() != null) return true;
            status.Text = "Signal 安装未完成。可以重试，或使用上方官方安装链接。";
            return false;
        }

        private async Task Connect()
        {
            if (IsWindow(signalWindow))
            {
                FitWindow();
                if (positionedWindow) SetForegroundWindow(signalWindow);
                return;
            }
            connect.Enabled = false;
            try
            {
                var executable = FindSignal();
                if (executable == null)
                {
                    if (!await InstallSignal() || IsDisposed) return;
                    executable = FindSignal();
                    if (executable == null) return;
                }
                if (!Visible) return;
                status.Text = "正在打开 Signal…";
                activeExecutable = executable;
                windowError = 0;
                if (executable != InlineSignal || inlineProcess == null || inlineProcess.HasExited)
                {
                    var start = new ProcessStartInfo(executable)
                    {
                        UseShellExecute = false,
                        WorkingDirectory = Path.GetDirectoryName(executable)
                    };
                    if (executable == InlineSignal && translationBridge != null)
                    {
                        start.EnvironmentVariables.Remove("ELECTRON_RUN_AS_NODE");
                        start.EnvironmentVariables["CHATTRANSLATOR_SIGNAL_PIPE"] = translationBridge.Name;
                    }
                    var launched = Process.Start(start);
                    if (executable == InlineSignal)
                    {
                        inlineProcess?.Dispose();
                        inlineProcess = launched;
                        translationBridge.Active = true;
                    }
                    else launched?.Dispose();
                }
                for (var attempt = 0; attempt < 90 && !IsDisposed && Visible; attempt++)
                {
                    await Task.Delay(500);
                    if (IsDisposed || !Visible) return;
                    var candidate = FindWindow(executable, inlineProcess);
                    if (candidate != IntPtr.Zero && Attach(candidate))
                    {
                        ShowAttached();
                        rediscover.Start();
                        return;
                    }
                    if (executable == InlineSignal && inlineProcess != null && inlineProcess.HasExited &&
                        inlineProcess.ExitCode != 0 && candidate == IntPtr.Zero)
                    {
                        status.Text = "定制 Signal 启动后退出，退出码 " + inlineProcess.ExitCode + "。";
                        return;
                    }
                }
                if (Visible) status.Text = windowError != 0
                    ? "Signal 已打开，但嵌入失败（Windows 错误 " + windowError + "）。"
                    : "未找到 Signal 聊天窗口（45 秒）。请重试。";
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                if (!IsDisposed) status.Text = "无法启动 Signal（Windows 错误 " + error.NativeErrorCode + "）。";
            }
            catch (Exception)
            {
                if (!IsDisposed) status.Text = "无法启动 Signal。请关闭翻译器后重新打开。";
            }
            finally
            {
                if (!IsDisposed)
                {
                    UpdateConnectButton();
                    connect.Enabled = true;
                }
            }
        }

        private void ShowAttached()
        {
            status.Text = activeExecutable == InlineSignal
                ? (standalone ? "已打开独立的定制 Signal 窗口。可在窗口内扫码和翻译。" : "正在将 Signal 放入工作区…")
                : "Signal 从手机扫码绑定。可在右侧翻译消息或回复。";
        }

        private static IntPtr FindWindow(string executable, Process launched)
        {
            var processIds = new System.Collections.Generic.HashSet<uint>();
            if (launched != null && !launched.HasExited) processIds.Add((uint)launched.Id);
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
            {
                using (process)
                {
                    try
                    {
                        if (string.Equals(process.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase))
                            processIds.Add((uint)process.Id);
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
            var best = IntPtr.Zero;
            long area = 0;
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out var pid);
                if (!processIds.Contains(pid) || !IsWindowVisible(window) || !GetWindowRect(window, out var bounds))
                    return true;
                var name = new StringBuilder(64);
                GetClassName(window, name, name.Capacity);
                var size = (long)(bounds.Right - bounds.Left) * (bounds.Bottom - bounds.Top);
                if (name.ToString() == "Chrome_WidgetWin_1" && size > area)
                {
                    best = window;
                    area = size;
                }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        private bool Attach(IntPtr candidate)
        {
            if (!GetWindowRect(candidate, out var bounds)) return false;
            originalBounds = Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            originalStyle = GetWindowLong(candidate, WindowStyle);
            if (originalStyle == 0) return false;
            var parent = host.Handle;
            if (standalone && activeExecutable == InlineSignal)
            {
                signalWindow = candidate;
                positionedWindow = false;
                if (translationBridge != null) translationBridge.Active = true;
                ShowWindowAsync(candidate, 9);
                SetForegroundWindow(candidate);
                return true;
            }
            if (IsIconic(candidate)) ShowWindow(candidate, 9);
            positionedWindow = activeExecutable == InlineSignal;
            if (!positionedWindow)
            {
                SetWindowLong(candidate, WindowStyle, (originalStyle & ~(Popup | Frame)) | Child);
                SetParent(candidate, parent);
                var error = Marshal.GetLastWin32Error();
                if (GetParent(candidate) != parent)
                {
                    windowError = error == 0 ? 87 : error;
                    SetWindowLong(candidate, WindowStyle, originalStyle);
                    return false;
                }
            }
            else
            {
                SetWindowLong(candidate, WindowStyle, originalStyle & ~Frame);
                if ((GetWindowLong(candidate, WindowStyle) & Frame) != 0)
                {
                    windowError = 5;
                    SetWindowLong(candidate, WindowStyle, originalStyle);
                    return false;
                }
                positionedVisible = false;
                positionedBounds = Rectangle.Empty;
            }
            signalWindow = candidate;
            FitWindow();
            return true;
        }

        private void ParentBoundsChanged(object sender, EventArgs e) => FitWindow();

        private void FitWindow()
        {
            if (!IsWindow(signalWindow) || standalone) return;
            if (!positionedWindow)
            {
                SetWindowPos(signalWindow, IntPtr.Zero, 0, 0, host.ClientSize.Width, host.ClientSize.Height, 0x4034);
                return;
            }
            var form = FindForm();
            if (form == null || form.IsDisposed) return;
            var foreground = GetForegroundWindow();
            var root = GetAncestor(foreground, 2);
            var inWorkspace = foreground == form.Handle || root == form.Handle ||
                foreground == signalWindow || root == signalWindow;
            var foregroundChanged = lastForeground != foreground;
            lastForeground = foreground;
            var visible = host.Visible && form.Visible && form.WindowState != FormWindowState.Minimized &&
                host.ClientSize.Width > 1 && host.ClientSize.Height > 1;
            if (!visible)
            {
                if (positionedVisible)
                    SetWindowPos(signalWindow, IntPtr.Zero, 0, 0, 0, 0, 0x4097);
                positionedVisible = false;
                return;
            }
            var bounds = host.RectangleToScreen(host.ClientRectangle);
            if (!positionedVisible || positionedBounds != bounds || foregroundChanged || !IsWindowVisible(signalWindow))
            {
                var flags = inWorkspace ? 0x4070u : 0x4074u;
                if (SetWindowPos(signalWindow, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags))
                {
                    positionedBounds = bounds;
                    positionedVisible = true;
                }
            }
            if (!inWorkspace) return;
            var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            var hit = WindowFromPoint(center);
            if (hit == signalWindow || GetAncestor(hit, 2) == signalWindow)
            {
                checkedPlacement = 0;
                status.Text = "首次使用请在 Signal 窗口扫码绑定。";
            }
            else if (++checkedPlacement == 12)
            {
                var window = signalWindow;
                Detach();
                standalone = true;
                Attach(window);
                ShowAttached();
            }
        }

        internal void CloseWorkspace()
        {
            Detach();
            if (inlineProcess == null) return;
            try { inlineProcess.CloseMainWindow(); }
            catch (InvalidOperationException) { }
        }

        public void Detach()
        {
            if (!IsWindow(signalWindow)) return;
            if (standalone)
            {
                signalWindow = IntPtr.Zero;
                return;
            }
            if (!positionedWindow) SetParent(signalWindow, IntPtr.Zero);
            SetWindowLong(signalWindow, WindowStyle, originalStyle);
            SetWindowPos(signalWindow, IntPtr.Zero, originalBounds.X, originalBounds.Y,
                Math.Max(600, originalBounds.Width), Math.Max(400, originalBounds.Height), 0x4074);
            signalWindow = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect bounds);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr window, IntPtr parent);
        private delegate bool WindowVisitor(IntPtr window, IntPtr context);
        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visitor, IntPtr context);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flag);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
