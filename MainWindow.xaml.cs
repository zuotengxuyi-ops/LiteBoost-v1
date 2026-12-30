
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using LibreHardwareMonitor.Hardware;

namespace LiteBoost
{
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer timer = new();
        private readonly Computer hardwareComputer = new();

        private ulong previousIdle;
        private ulong previousKernel;
        private ulong previousUser;
        private bool cpuTimeInitialized;

        public MainWindow()
        {
            InitializeComponent();

            CpuModelText.Text = "CPU: " + GetCpuModel();

            hardwareComputer.IsCpuEnabled = true;
            hardwareComputer.IsGpuEnabled = true;

            try
            {
                hardwareComputer.Open();
            }
            catch (Exception ex)
            {
                SystemStatusText.Text =
                    "センサー初期化エラー: " + ex.Message;
            }

            timer.Interval = TimeSpan.FromSeconds(1);
            timer.Tick += UpdateStats;
            timer.Start();

            UpdateStats(null, EventArgs.Empty);
            ShowPage("Dashboard");
        }

        // =========================================
        // NAVIGATION
        // =========================================

        private void ShowPage(string page)
        {
            DashboardPage.Visibility = Visibility.Collapsed;
            MemoryPage.Visibility = Visibility.Collapsed;
            JunkPage.Visibility = Visibility.Collapsed;
            StartupPage.Visibility = Visibility.Collapsed;
            PCPage.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Collapsed;

            NavDashboard.Background = Brushes.Transparent;
            NavMemory.Background = Brushes.Transparent;
            NavJunk.Background = Brushes.Transparent;
            NavStartup.Background = Brushes.Transparent;
            NavPC.Background = Brushes.Transparent;
            NavSettings.Background = Brushes.Transparent;

            var activeBrush =
                new SolidColorBrush(Color.FromRgb(55, 91, 135));

            switch (page)
            {
                case "Dashboard":
                    DashboardPage.Visibility = Visibility.Visible;
                    PageTitle.Text = "System Overview";
                    NavDashboard.Background = activeBrush;
                    break;

                case "Memory":
                    MemoryPage.Visibility = Visibility.Visible;
                    PageTitle.Text = "Memory Management";
                    NavMemory.Background = activeBrush;
                    RefreshMemoryPage();
                    break;

                case "Junk":
                    JunkPage.Visibility = Visibility.Visible;
                    PageTitle.Text = "Junk File Scanner";
                    NavJunk.Background = activeBrush;
                    break;

                case "Startup":
                    StartupPage.Visibility = Visibility.Visible;
                    PageTitle.Text = "Startup Manager";
                    NavStartup.Background = activeBrush;
                    LoadStartupEntries();
                    break;

                case "PC":
                    PCPage.Visibility = Visibility.Visible;
                    PageTitle.Text = "PC Information";
                    NavPC.Background = activeBrush;
                    LoadPCInfo();
                    break;

                case "Settings":
                    SettingsPage.Visibility = Visibility.Visible;
                    PageTitle.Text = "Settings";
                    NavSettings.Background = activeBrush;
                    break;
            }
        }

        private void NavDashboard_Click(object sender, RoutedEventArgs e)
            => ShowPage("Dashboard");

        private void NavMemory_Click(object sender, RoutedEventArgs e)
            => ShowPage("Memory");

        private void NavJunk_Click(object sender, RoutedEventArgs e)
            => ShowPage("Junk");

        private void NavStartup_Click(object sender, RoutedEventArgs e)
            => ShowPage("Startup");

        private void NavPC_Click(object sender, RoutedEventArgs e)
            => ShowPage("PC");

        private void NavSettings_Click(object sender, RoutedEventArgs e)
            => ShowPage("Settings");

        // =========================================
        // CPU INFORMATION
        // =========================================

        private string GetCpuModel()
        {
            try
            {
                using var searcher =
                    new ManagementObjectSearcher(
                        "SELECT Name FROM Win32_Processor");

                using var results = searcher.Get();

                foreach (ManagementObject item in results)
                {
                    using (item)
                    {
                        return item["Name"]?.ToString()
                            ?? "CPU情報なし";
                    }
                }
            }
            catch { }

            return "CPU情報なし";
        }

        // =========================================
        // CPU / RAM MONITOR
        // =========================================

        private void UpdateStats(object? sender, EventArgs e)
        {
            try
            {
                if (TryGetCpuUsage(out double cpu))
                {
                    CpuText.Text = $"CPU使用率: {cpu:F1}%";
                    CpuBar.Value = Math.Clamp(cpu, 0, 100);
                }

                MEMORYSTATUSEX memory = new();
                memory.dwLength =
                    (uint)Marshal.SizeOf<MEMORYSTATUSEX>();

                if (GlobalMemoryStatusEx(ref memory))
                {
                    double total =
                        memory.ullTotalPhys / 1073741824.0;

                    double available =
                        memory.ullAvailPhys / 1073741824.0;

                    double used = total - available;

                    RamText.Text =
                        $"RAM使用率: {memory.dwMemoryLoad}%";

                    RamBar.Value = memory.dwMemoryLoad;

                    using Process process = Process.GetCurrentProcess();
                    process.Refresh();

                    double appMB =
                        process.WorkingSet64 / 1048576.0;

                    RamDetail.Text =
                        $"使用中: {used:F2} GB / {total:F2} GB\n" +
                        $"空き: {available:F2} GB\n" +
                        $"LiteBoost使用メモリ: {appMB:F1} MB";

                    if (MemoryPage.IsVisible)
                        RefreshMemoryPage();
                }

                UpdateHardwareTree();

                double? cpuTemp =
                    GetHardwareTemperature(false);

                CpuTempText.Text = cpuTemp.HasValue
                    ? $"CPU温度: {cpuTemp.Value:F1} ℃"
                    : "CPU温度: センサー未検出";

                double? gpuTemp =
                    GetHardwareTemperature(true);

                GpuTempText.Text = gpuTemp.HasValue
                    ? $"GPU温度: {gpuTemp.Value:F1} ℃"
                    : "GPU温度: センサー未検出";

                SystemStatusText.Text = "状態: 正常動作中";
            }
            catch (Exception ex)
            {
                SystemStatusText.Text =
                    "状態: 更新エラー - " + ex.Message;
            }
        }

        private bool TryGetCpuUsage(out double usage)
        {
            usage = 0;

            if (!GetSystemTimes(
                out FILETIME idleTime,
                out FILETIME kernelTime,
                out FILETIME userTime))
                return false;

            ulong idle = ToUInt64(idleTime);
            ulong kernel = ToUInt64(kernelTime);
            ulong user = ToUInt64(userTime);

            if (!cpuTimeInitialized)
            {
                previousIdle = idle;
                previousKernel = kernel;
                previousUser = user;
                cpuTimeInitialized = true;
                return false;
            }

            ulong idleDelta = idle - previousIdle;

            ulong totalDelta =
                (kernel - previousKernel) +
                (user - previousUser);

            previousIdle = idle;
            previousKernel = kernel;
            previousUser = user;

            if (totalDelta == 0 || idleDelta > totalDelta)
                return false;

            usage =
                (double)(totalDelta - idleDelta) /
                totalDelta * 100.0;

            return true;
        }

        private static ulong ToUInt64(FILETIME value)
        {
            return ((ulong)value.dwHighDateTime << 32)
                | value.dwLowDateTime;
        }

        // =========================================
        // HARDWARE SENSORS
        // =========================================

        private void UpdateHardwareTree()
        {
            foreach (IHardware hardware in hardwareComputer.Hardware)
                UpdateHardwareRecursive(hardware);
        }

        private void UpdateHardwareRecursive(IHardware hardware)
        {
            try
            {
                hardware.Update();
            }
            catch { }

            foreach (IHardware child in hardware.SubHardware)
                UpdateHardwareRecursive(child);
        }

        private double? GetHardwareTemperature(bool gpu)
        {
            foreach (IHardware hardware in hardwareComputer.Hardware)
            {
                string type = hardware.HardwareType.ToString();

                bool match = gpu
                    ? type.Contains(
                        "Gpu",
                        StringComparison.OrdinalIgnoreCase)
                    : type.Equals(
                        "Cpu",
                        StringComparison.OrdinalIgnoreCase);

                if (match)
                {
                    double? result = FindTemperature(hardware);

                    if (result.HasValue)
                        return result;
                }
            }

            return null;
        }

        private double? FindTemperature(IHardware hardware)
        {
            ISensor? fallback = null;

            foreach (ISensor sensor in hardware.Sensors)
            {
                if (sensor.SensorType != SensorType.Temperature
                    || !sensor.Value.HasValue)
                    continue;

                string name = sensor.Name.ToLowerInvariant();

                if (name.Contains("package") ||
                    name.Contains("core") ||
                    name.Contains("gpu"))
                {
                    return sensor.Value.Value;
                }

                fallback ??= sensor;
            }

            if (fallback != null)
                return fallback.Value;

            foreach (IHardware child in hardware.SubHardware)
            {
                double? result = FindTemperature(child);

                if (result.HasValue)
                    return result;
            }

            return null;
        }

        private void CpuTempText_MouseLeftButtonUp(
            object sender, MouseButtonEventArgs e)
        {
            StringBuilder report = new();

            report.AppendLine("LiteBoost Sensor Diagnostic");

            foreach (IHardware hardware in hardwareComputer.Hardware)
                AppendHardwareReport(report, hardware, 0);

            MessageBox.Show(
                report.ToString(),
                "センサー診断",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void AppendHardwareReport(
            StringBuilder report,
            IHardware hardware,
            int depth)
        {
            string indent = new(' ', depth * 2);

            report.AppendLine(indent + hardware.Name);

            foreach (ISensor sensor in hardware.Sensors)
            {
                report.AppendLine(
                    indent + "  " + sensor.Name + ": " +
                    (sensor.Value?.ToString("F1") ?? "未取得") +
                    " " + sensor.SensorType);
            }

            foreach (IHardware child in hardware.SubHardware)
                AppendHardwareReport(report, child, depth + 1);
        }

        // =========================================
        // MEMORY MANAGEMENT
        // =========================================

        private void RefreshMemoryPage_Click(
            object sender, RoutedEventArgs e)
        {
            RefreshMemoryPage();
        }

        private void RefreshMemory_Click(
            object sender, RoutedEventArgs e)
        {
            RefreshMemoryPage();
        }

        private void RefreshMemoryPage()
        {
            MEMORYSTATUSEX memory = new();

            memory.dwLength =
                (uint)Marshal.SizeOf<MEMORYSTATUSEX>();

            if (!GlobalMemoryStatusEx(ref memory))
                return;

            double total =
                memory.ullTotalPhys / 1073741824.0;

            double available =
                memory.ullAvailPhys / 1073741824.0;

            double used = total - available;

            using Process process = Process.GetCurrentProcess();
            process.Refresh();

            double appMB =
                process.WorkingSet64 / 1048576.0;

            MemoryPageUsage.Text =
                $"{memory.dwMemoryLoad}% 使用中";

            MemoryPageBar.Value = memory.dwMemoryLoad;

            MemoryPageDetail.Text =
                $"合計メモリ: {total:F2} GB\n" +
                $"使用中: {used:F2} GB\n" +
                $"空き容量: {available:F2} GB\n" +
                $"LiteBoost使用量: {appMB:F1} MB\n\n" +
                "Windowsはメモリキャッシュを自動管理します。";
        }

        private void ClearCache_Click(
            object sender, RoutedEventArgs e)
        {
            RefreshMemoryPage();

            MessageBox.Show(
                "RAM情報を更新しました。\n\n" +
                "Windowsのメモリキャッシュは自動管理されるため、" +
                "LiteBoostでは強制削除しません。",
                "LiteBoost RAM診断",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        // =========================================
        // JUNK FILE SCANNER
        // BACKGROUND / READ ONLY / SAFE
        // =========================================

        private async void ScanJunk_Click(
            object sender, RoutedEventArgs e)
        {
            if (sender is not Button button)
                return;

            button.IsEnabled = false;

            JunkResult.Text = "スキャン中...";
            JunkDetail.Text =
                "バックグラウンドで一時ファイルを確認しています。";

            try
            {
                var result = await Task.Run(() =>
                {
                    long totalBytes = 0;
                    int fileCount = 0;
                    int skipped = 0;

                    const int maxFiles = 50000;

                    string[] folders =
                    {
                        Path.GetTempPath(),

                        Path.Combine(
                            Environment.GetFolderPath(
                                Environment.SpecialFolder.Windows),
                            "Temp")
                    };

                    var pending = new Stack<string>();

                    foreach (string folder in folders)
                    {
                        try
                        {
                            if (Directory.Exists(folder))
                                pending.Push(folder);
                        }
                        catch
                        {
                            skipped++;
                        }
                    }

                    while (pending.Count > 0 &&
                           fileCount < maxFiles)
                    {
                        string current = pending.Pop();

                        try
                        {
                            var directoryInfo =
                                new DirectoryInfo(current);

                            if ((directoryInfo.Attributes &
                                 FileAttributes.ReparsePoint) != 0)
                            {
                                continue;
                            }

                            foreach (string file in
                                     Directory.EnumerateFiles(current))
                            {
                                if (fileCount >= maxFiles)
                                    break;

                                try
                                {
                                    var info = new FileInfo(file);

                                    if (!info.Exists)
                                        continue;

                                    if ((info.Attributes &
                                         FileAttributes.ReparsePoint) != 0)
                                    {
                                        continue;
                                    }

                                    totalBytes += info.Length;
                                    fileCount++;
                                }
                                catch
                                {
                                    skipped++;
                                }
                            }

                            foreach (string directory in
                                     Directory.EnumerateDirectories(current))
                            {
                                try
                                {
                                    var info =
                                        new DirectoryInfo(directory);

                                    if ((info.Attributes &
                                         FileAttributes.ReparsePoint) != 0)
                                    {
                                        continue;
                                    }

                                    pending.Push(directory);
                                }
                                catch
                                {
                                    skipped++;
                                }
                            }
                        }
                        catch
                        {
                            skipped++;
                        }
                    }

                    return (
                        Bytes: totalBytes,
                        Files: fileCount,
                        Skipped: skipped,
                        Limited: fileCount >= maxFiles
                    );
                });

                double sizeMB =
                    result.Bytes / 1048576.0;

                JunkResult.Text =
                    $"検出ファイル: {result.Files:N0} 件";

                JunkDetail.Text =
                    $"検出サイズ: {sizeMB:F2} MB\n" +
                    $"アクセスできなかった項目: {result.Skipped}\n" +
                    "最大スキャン数: 50,000ファイル\n\n" +
                    (result.Limited
                        ? "安全のため上限に達した時点で終了しました。\n"
                        : "スキャンが完了しました。\n") +
                    "ファイルの削除は実行していません。";
            }
            catch (Exception ex)
            {
                JunkResult.Text = "スキャンに失敗しました";
                JunkDetail.Text = ex.Message;
            }
            finally
            {
                button.IsEnabled = true;
            }
        }

        // =========================================
        // STARTUP MANAGER
        // READ ONLY
        // =========================================

        private void RefreshStartup_Click(
            object sender, RoutedEventArgs e)
        {
            LoadStartupEntries();
        }

        private void LoadStartupEntries()
        {
            StartupList.Items.Clear();

            ReadStartupKey(
                Registry.CurrentUser,
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                "現在のユーザー");

            ReadStartupKey(
                Registry.LocalMachine,
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                "すべてのユーザー");

            ReadStartupKey(
                Registry.LocalMachine,
                @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
                "32bitアプリ");

            string startupFolder =
                Environment.GetFolderPath(
                    Environment.SpecialFolder.Startup);

            ReadStartupFolder(startupFolder);

            if (StartupList.Items.Count == 0)
            {
                StartupList.Items.Add(
                    "登録項目は見つかりませんでした。");
            }
        }

        private void ReadStartupKey(
            RegistryKey root,
            string path,
            string label)
        {
            try
            {
                using RegistryKey? key = root.OpenSubKey(path);

                if (key == null)
                    return;

                foreach (string name in key.GetValueNames())
                {
                    string value =
                        key.GetValue(name)?.ToString() ?? "";

                    StartupList.Items.Add(
                        $"[{label}] {name}\n{value}");
                }
            }
            catch
            {
                StartupList.Items.Add(
                    $"[{label}] 読み取りできませんでした");
            }
        }

        private void ReadStartupFolder(string folder)
        {
            try
            {
                if (!Directory.Exists(folder))
                    return;

                foreach (string file in Directory.GetFiles(folder))
                {
                    StartupList.Items.Add(
                        $"[スタートアップフォルダ] " +
                        $"{Path.GetFileName(file)}\n{file}");
                }
            }
            catch
            {
                StartupList.Items.Add(
                    "スタートアップフォルダを読み取れませんでした。");
            }
        }

        // =========================================
        // PC INFORMATION
        // =========================================

        private void RefreshPCInfo_Click(
            object sender, RoutedEventArgs e)
        {
            LoadPCInfo();
        }

        private void LoadPCInfo()
        {
            StringBuilder info = new();

            info.AppendLine("SYSTEM INFORMATION");
            info.AppendLine("------------------------------");
            info.AppendLine("CPU: " + GetCpuModel());
            info.AppendLine("OS: " + Environment.OSVersion);
            info.AppendLine(
                "64-bit OS: " + Environment.Is64BitOperatingSystem);
            info.AppendLine(
                "64-bit Process: " + Environment.Is64BitProcess);
            info.AppendLine("PC名: " + Environment.MachineName);
            info.AppendLine("ユーザー: " + Environment.UserName);

            MEMORYSTATUSEX memory = new();

            memory.dwLength =
                (uint)Marshal.SizeOf<MEMORYSTATUSEX>();

            if (GlobalMemoryStatusEx(ref memory))
            {
                info.AppendLine(
                    $"物理メモリ: " +
                    $"{memory.ullTotalPhys / 1073741824.0:F2} GB");
            }

            info.AppendLine();
            info.AppendLine("LiteBoost Liquid Glass v1.1");

            PCInfoText.Text = info.ToString();
        }

        // =========================================
        // WINDOWS API
        // =========================================

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(
            out FILETIME idleTime,
            out FILETIME kernelTime,
            out FILETIME userTime);

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(
            ref MEMORYSTATUSEX buffer);

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        // =========================================
        // CLEANUP
        // =========================================

        protected override void OnClosed(EventArgs e)
        {
            timer.Stop();
            timer.Tick -= UpdateStats;

            try
            {
                hardwareComputer.Close();
            }
            catch { }

            base.OnClosed(e);
        }
    }
}
