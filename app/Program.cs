//
// TrayIP — a tiny Windows tray utility that shows your public IP address.
//
// License: MIT
// Author: https://github.com/jjakub-cz/
// Repository: https://github.com/jjakub-cz/trayip
//

using System;
using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Program
{
    private static Mutex? _instanceMutex;

    // App-wide constants
    private const string AppMutexName = @"Global\TrayIP";
    private const int BalloonDurationMs = 600;

    [STAThread]
    private static void Main()
    {
        bool createdNew;
        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, name: AppMutexName, createdNew: out createdNew);
        }
        catch (AbandonedMutexException)
        {
            createdNew = true; // previous instance died ungracefully, allow startup
        }

        if (!createdNew)
        {
            // Show a quick balloon and exit
            NotifyIcon startupNotify = new NotifyIcon
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath),
                Visible = true,
                Text = "TrayIP is already running."
            };

            startupNotify.BalloonTipTitle = "TrayIP";
            startupNotify.BalloonTipText = "Already running.";
            startupNotify.ShowBalloonTip(BalloonDurationMs);

            // Give the OS a moment to show the balloon before disposing
            System.Threading.Thread.Sleep(300);
            startupNotify.Visible = false;
            startupNotify.Dispose();
            return;
        }

        ApplicationConfiguration.Initialize();
        using (TrayApp app = new TrayApp())
        {
            Application.Run();
        }

        // Release the mutex on exit
        try
        {
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
        }
        catch (ApplicationException)
        {
            // Releasing a mutex not owned or already released — ignore
        }
    }
}

sealed class TrayApp : IDisposable
{
    // UI + networking
    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly HttpClient _http;

    // State
    private string _currentIp = "…";
    private string _resolvedWith = string.Empty;
    private DateTime _lastUpdate = DateTime.MinValue;
    private int _startEndpointIndex = 0;
    private bool _refreshing = false;
    private ToolStripMenuItem _startupItem;

    // Configuration
    private const int TimerIntervalMs = 5 * 60 * 1000;       // 5 minutes
    private const int TooltipMaxLen = 63;                    // legacy OS limit
    private const int RequestTimeoutSeconds = 3;
    private const int BalloonDurationMs = 600;
    private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "TrayIP";


    private static readonly string[] Endpoints =
    {
        // IPv4/IPv6 public IP endpoints
        "https://api.ipify.org",
        "https://api64.ipify.org",
        "https://ifconfig.me/ip",
        "https://ifconfig.co/ip",
        "https://ipv4.icanhazip.com"
    };

    public TrayApp()
    {
        _http = new HttpClient(); // per-request CTS enforces timeout

        _tray = new NotifyIcon
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath),
            Visible = true,
            Text = "TrayIP"
        };

        ContextMenuStrip menu = BuildMenu();
        _tray.ContextMenuStrip = menu;

        _tray.MouseClick += (object? _, MouseEventArgs e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                CopyIp();
            }
        };

        _timer = new System.Windows.Forms.Timer { Interval = TimerIntervalMs };
        _timer.Tick += async (object? _, EventArgs __) => await RefreshIp();
        _timer.Start();

        // Trigger first IP check (fire-and-forget)
        _ = RefreshIp();
    }

    private ContextMenuStrip BuildMenu()
    {
        ContextMenuStrip menu = new ContextMenuStrip();

        // NEW: Run at startup checkbox
        _startupItem = new ToolStripMenuItem("Run at startup")
        {
            Checked = IsStartupEnabled(),
            CheckOnClick = false // budeme řídit ručně, aby odrazilo reálný stav
        };
        _startupItem.Click += (object? _, EventArgs __) =>
        {
            bool target = !IsStartupEnabled();
            try
            {
                SetStartup(target);
                ShowTip("TrayIP", target ? "Will run at Windows startup." : "Won't run at Windows startup.");
            }
            catch (Exception ex)
            {
                ShowTip("TrayIP", $"Failed to change startup ({ex.GetType().Name}).");
            }
            finally
            {
                _startupItem.Checked = IsStartupEnabled();
            }
        };

        // Při každém otevření menu znovu ověř stav v registru
        menu.Opening += (object? _, System.ComponentModel.CancelEventArgs __) =>
        {
            _startupItem.Checked = IsStartupEnabled();
        };

        ToolStripMenuItem copyItem = new ToolStripMenuItem("Copy IP", null, (object? _, EventArgs __) => CopyIp());
        ToolStripMenuItem refreshItem = new ToolStripMenuItem("Refresh", null, async (object? _, EventArgs __) => await RefreshIp());
        ToolStripMenuItem checkWith = new ToolStripMenuItem("Check with");

        for (int i = 0; i < Endpoints.Length; i++)
        {
            int idx = i;
            string host = new Uri(Endpoints[i]).Host;

            ToolStripMenuItem item = new ToolStripMenuItem(host);
            item.ToolTipText = Endpoints[i];
            item.Click += async (object? _, EventArgs __) => await RefreshIpSingle(idx);
            checkWith.DropDownItems.Add(item);
        }

        ToolStripMenuItem aboutItem = new ToolStripMenuItem("About", null, (object? _, EventArgs __) =>
        {
            using (AboutForm dlg = new AboutForm())
            {
                dlg.ShowDialog();
            }
        });

        ToolStripMenuItem exitItem = new ToolStripMenuItem("Exit", null, (object? _, EventArgs __) => Exit());

        // Sestavení menu – startup dáme nahoru
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(copyItem);
        menu.Items.Add(checkWith);
        menu.Items.Add(refreshItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(aboutItem);
        menu.Items.Add(exitItem);

        return menu;
    }


    private string BuildTooltipLong()
    {
        string age = _lastUpdate == DateTime.MinValue ? "-" : $"{(int)(DateTime.Now - _lastUpdate).TotalMinutes} min";
        string host = string.IsNullOrEmpty(_resolvedWith) ? "-" : new Uri(_resolvedWith).Host;
        return $"Public IP: {_currentIp} (age {age}){Environment.NewLine}Resolved with: {host}";
    }

    private string BuildTooltipShort()
    {
        string age = _lastUpdate == DateTime.MinValue ? "-" : $"{(int)(DateTime.Now - _lastUpdate).TotalMinutes} min";
        string host = string.IsNullOrEmpty(_resolvedWith) ? "-" : new Uri(_resolvedWith).Host;
        return $"IP: {_currentIp} ({age}) via {host}";
    }

    private void SetTrayTextSafely()
    {
        string longText = BuildTooltipLong();
        string shortText = BuildTooltipShort();

        try
        {
            _tray.Text = longText;
            return;
        }
        catch (ArgumentOutOfRangeException)
        {
            // Fallback to a shorter text
        }

        try
        {
            _tray.Text = shortText;
            return;
        }
        catch (ArgumentOutOfRangeException)
        {
            // Final hard cut below
        }

        string cut = shortText.Length > TooltipMaxLen ? shortText.Substring(0, TooltipMaxLen) : shortText;
        _tray.Text = cut;
    }
    private static bool IsStartupEnabled()
    {
        try
        {
            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, writable: false))
            {
                if (key is null) return false;
                object? val = key.GetValue(StartupValueName);
                return val is string s && !string.IsNullOrWhiteSpace(s);
            }
        }
        catch (Exception)
        {
            // Fallback: if we can't read, report as disabled
            return false;
        }
    }

    private static void SetStartup(bool enable)
    {
        string exeQuoted = $"\"{Application.ExecutablePath}\"";

        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(StartupRegistryPath, writable: true)!)
            {
                if (enable)
                {
                    key.SetValue(StartupValueName, exeQuoted, RegistryValueKind.String);
                }
                else
                {
                    try
                    {
                        key.DeleteValue(StartupValueName, throwOnMissingValue: false);
                    }
                    catch (ArgumentException)
                    {
                        // Value didn't exist — that's fine
                    }
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch (System.Security.SecurityException)
        {
            throw;
        }
        catch (IOException)
        {
            throw;
        }
    }

    private async Task RefreshIpSingle(int index)
    {
        string url = Endpoints[index];
        string host = new Uri(url).Host;

        try
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(RequestTimeoutSeconds)))
            {
                string resp = await _http.GetStringAsync(url, cts.Token);
                string candidate = resp.Trim();

                if (IsLikelyIp(candidate))
                {
                    bool changed = !string.Equals(candidate, _currentIp, StringComparison.Ordinal);
                    _currentIp = candidate;
                    _resolvedWith = url;
                    _lastUpdate = DateTime.Now;
                    SetTrayTextSafely();

                    if (changed)
                    {
                        ShowTip("Public IP", _currentIp);
                    }
                    else
                    {
                        ShowTip("Public IP", $"No change ({_currentIp})");
                    }
                    return;
                }

                ShowTip("Check failed", $"Invalid IP from {host}");
            }
        }
        catch (OperationCanceledException)
        {
            ShowTip("Check failed", $"Timeout with {host}");
        }
        catch (HttpRequestException)
        {
            ShowTip("Check failed", $"Network error with {host}");
        }
        catch (Exception ex)
        {
            ShowTip("Check failed", $"{ex.GetType().Name} at {host}");
        }
    }

    private async Task RefreshIp()
    {
        if (_refreshing) return;
        _refreshing = true;

        try
        {
            int start = _startEndpointIndex;

            for (int attempt = 0; attempt < Endpoints.Length; attempt++)
            {
                int idx = (start + attempt) % Endpoints.Length;
                string url = Endpoints[idx];
                string host = new Uri(url).Host;

                try
                {
                    using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(RequestTimeoutSeconds)))
                    {
                        string resp = await _http.GetStringAsync(url, cts.Token);
                        string candidate = resp.Trim();

                        if (IsLikelyIp(candidate))
                        {
                            bool changed = !string.Equals(candidate, _currentIp, StringComparison.Ordinal);
                            _currentIp = candidate;
                            _resolvedWith = url;
                            _lastUpdate = DateTime.Now;
                            SetTrayTextSafely();

                            _startEndpointIndex = (idx + 1) % Endpoints.Length;

                            if (changed)
                            {
                                ShowTip("Public IP", _currentIp);
                            }
                            return;
                        }

                        ShowTip("Public IP", $"Invalid response from {host}");
                    }
                }
                catch (OperationCanceledException)
                {
                    ShowTip("Public IP", $"Timeout with {host}");
                }
                catch (HttpRequestException)
                {
                    ShowTip("Public IP", $"Network error with {host}");
                }
                catch (Exception ex)
                {
                    ShowTip("Public IP", $"{ex.GetType().Name} at {host}");
                }
            }

            // All endpoints failed
            _currentIp = "unavailable";
            _resolvedWith = string.Empty;
            SetTrayTextSafely();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ShowTip(string title, string text)
    {
        _tray.BalloonTipTitle = title;
        _tray.BalloonTipText = text;
        _tray.ShowBalloonTip(BalloonDurationMs);
    }

    private static bool IsLikelyIp(string s)
    {
        IPAddress _;
        return IPAddress.TryParse(s, out _);
    }

    private void CopyIp()
    {
        try
        {
            Clipboard.SetText(_currentIp);
            ShowTip("TrayIP", $"Copied: {_currentIp}");
        }
        catch (ExternalException)
        {
            ShowTip("TrayIP", "Clipboard is busy. Try again.");
        }
        catch (ThreadStateException)
        {
            ShowTip("TrayIP", "Clipboard not available in current thread state.");
        }
        catch (Exception ex)
        {
            ShowTip("TrayIP", $"Failed to copy IP ({ex.GetType().Name}).");
        }
    }

    private void Exit()
    {
        _timer.Stop();
        _tray.Visible = false;
        Application.Exit();
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _tray?.Dispose();
        _http?.Dispose();
    }
}

sealed class AboutForm : Form
{
    public AboutForm()
    {
        Text = "About TrayIP";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(560, 280);

        string ver =
            Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? Application.ProductVersion;

        // Layout through TableLayoutPanel for text wrapping
        TableLayoutPanel layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 5,
            Padding = new Padding(16),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56)); // icon column
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        PictureBox iconBox = new PictureBox
        {
            Image = Icon.ToBitmap(),
            SizeMode = PictureBoxSizeMode.CenterImage,
            Width = 48,
            Height = 48,
            Margin = new Padding(0, 0, 8, 8)
        };

        Label title = new Label
        {
            Text = $"TrayIP v{ver}",
            Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8)
        };

        Label desc = new Label
        {
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8),
            MaximumSize = new Size(ClientSize.Width - 56 - 32, 0),
            Text =
@"A tiny Windows tray utility that shows your public IP address.
Privacy: no telemetry. The app only calls a public IP endpoint.
License: MIT — provided AS IS, without warranties."
        };

        Label author = new Label
        {
            Text = "Author:",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4)
        };

        LinkLabel linkAuthor = new LinkLabel
        {
            Text = "https://github.com/jjakub-cz/",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8),
            Tag = "https://github.com/jjakub-cz/"
        };
        linkAuthor.LinkClicked += OpenLink;

        Label repo = new Label
        {
            Text = "GitHub repository:",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4)
        };

        LinkLabel linkRepo = new LinkLabel
        {
            Text = "https://github.com/jjakub-cz/trayip",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8),
            Tag = "https://github.com/jjakub-cz/trayip"
        };
        linkRepo.LinkClicked += OpenLink;

        Button ok = new Button
        {
            Text = "OK",
            DialogResult = DialogResult.OK,
            Anchor = AnchorStyles.Right,
            Width = 96,
            Height = 28,
            Margin = new Padding(0, 16, 0, 0)
        };
        AcceptButton = ok;

        // Layout structure
        layout.Controls.Add(iconBox, 0, 0);
        layout.SetRowSpan(iconBox, 2);
        layout.Controls.Add(title, 1, 0);
        layout.Controls.Add(desc, 1, 1);
        layout.Controls.Add(author, 1, 2);
        layout.Controls.Add(linkAuthor, 1, 3);
        layout.Controls.Add(repo, 1, 4);
        layout.Controls.Add(linkRepo, 1, 5);

        layout.RowCount = 7;
        layout.RowStyles.Clear();
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // title
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // desc
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // "Author:"
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // author link
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // "GitHub repository:"
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // repo link
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // filler

        // Bottom OK button panel
        FlowLayoutPanel bottom = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Bottom,
            Padding = new Padding(16, 8, 16, 16),
            Height = 64
        };
        bottom.Controls.Add(ok);

        Controls.Add(layout);
        Controls.Add(bottom);
    }

    private static void OpenLink(object? sender, LinkLabelLinkClickedEventArgs e)
    {
        if (sender is LinkLabel ll && ll.Tag is string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Shell execute not available or URL handler missing
            }
            catch (InvalidOperationException)
            {
                // Process start invalid state
            }
            catch (Exception)
            {
                // Fallback: swallow as we cannot report inside modal dialog nicely
            }
        }
    }
}
