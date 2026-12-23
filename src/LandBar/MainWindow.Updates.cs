using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using LandBar.Plugins;
using LandBar.Services;

namespace LandBar;

public partial class MainWindow
{
    private static readonly Version AppVersion = new(typeof(MainWindow).Assembly.GetName().Version!.ToString(3));
    private static readonly ReleaseClient Releases = new(new HttpClient(new SocketsHttpHandler
    {
        UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }));
    private static string UpdateDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LandBar", "Updates");
    private PluginResources? _resources;
    private ReleaseCatalog? _releases;
    private System.Windows.Forms.ToolStripItem? _trayUpdates;
    private string? _downloadedApp;
    private bool _updateBusy;
    private string _updateStatus = "尚未检查";
    private ReleaseAsset? NewApplication => _releases?.Application is { } app && app.Version > AppVersion ? app : null;
    private ReleaseAsset? NewPack => _releases?.Plugins is { } pack &&
        (_resources is null || pack.Version > _resources.Version) ? pack : null;

    private void LoadPluginResources(string examples)
    {
        if (Version.TryParse(_settings.PluginPackVersion, out var cached) && cached > AppVersion &&
            _settings.PluginPackSha256 is { } digest)
        {
            try
            {
                _resources = PluginResources.FromArchive(Path.Combine(UpdateDirectory, $"LandBar-plugins-v{cached}.zip"), cached, digest);
            }
            catch (Exception ex) { AppSettings.WriteDiagnostic("Plugin pack: " + ex.GetType().Name); }
        }
        try { _resources ??= PluginResources.Bundled(examples, AppVersion); }
        catch (Exception ex) { AppSettings.WriteDiagnostic("Bundled resources: " + ex.GetType().Name); }
        RefreshUpdateChoices();
    }

    private async Task RunUpdateChecksAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(12), _stop.Token);
            while (!_closing)
            {
                if (_settings.CheckForUpdates && !_updateBusy) await CheckForUpdatesAsync();
                await Task.Delay(TimeSpan.FromDays(1), _stop.Token);
            }
        }
        catch (OperationCanceledException) when (_closing) { }
    }

    private void Updates_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenUpdates();
    }

    private void OpenUpdates()
    {
        RefreshUpdateChoices();
        ChangeView(IslandView.Updates);
    }

    private async void AutoUpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_demo || _smoke) return;
        _settings.CheckForUpdates = AutoUpdateCheck.IsChecked == true;
        _settings.Save();
        if (_settings.CheckForUpdates && !_updateBusy) await CheckForUpdatesAsync();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync();

    private Task CheckForUpdatesAsync() => RunUpdateAsync("正在检查 GitHub 发布…", async () =>
    {
        var catalog = await Releases.CheckAsync(_stop.Token);
        if (_releases?.Application?.Sha256 != catalog.Application?.Sha256) _downloadedApp = null;
        _releases = catalog;
        return $"上次检查  {DateTime.Now:MM-dd HH:mm}";
    });

    private async Task RunUpdateAsync(string status, Func<Task<string>> action)
    {
        if (_updateBusy || _closing || _demo || _smoke) return;
        _updateBusy = true;
        _updateStatus = status;
        RefreshUpdateChoices();
        try { _updateStatus = await action(); }
        catch (Exception ex) when (!_closing)
        {
            _updateStatus = ex switch
            {
                OperationCanceledException => "请求超时，请重试",
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests }
                    => "GitHub 暂时限制访问，请稍后重试",
                HttpRequestException => "连接 GitHub 失败，请检查网络",
                UnauthorizedAccessException or IOException => "文件读写失败，请检查权限和磁盘空间",
                _ => "更新数据校验失败，请稍后重试"
            };
            AppSettings.WriteDiagnostic("Update: " + ex.GetType().Name);
        }
        catch (Exception) when (_closing) { }
        finally
        {
            _updateBusy = false;
            if (!_closing) RefreshUpdateChoices();
        }
    }

    private void RefreshUpdateChoices()
    {
        var upgrades = _plugins is null ? [] : _resources?.FindUpgrades(_plugins) ?? [];
        var available = upgrades.Where(item => !item.Modified).ToArray();
        bool app = NewApplication is not null;
        bool pack = NewPack is not null;
        bool any = app || pack || available.Length > 0;
        UpdateEntry.Content = any ? "●  版本更新" : "版本更新";
        UpdateEntry.Foreground = Brush(any ? "#BEDDC9" : "#D4D4DC");
        if (_trayUpdates is not null) _trayUpdates.Text = any ? "版本更新 · 有可用更新" : "版本更新";
        ApplicationVersion.Text = app ? $"v{AppVersion}  →  v{NewApplication!.Version}" :
            $"v{AppVersion}" + (_releases is null ? "" : _releases.Application is null ? "  ·  发布信息异常" : "  ·  已是最新");
        PluginPackVersion.Text = _resources is null ? "本地资源不可用" : pack
            ? $"v{_resources.Version}  →  v{NewPack!.Version}"
            : $"v{_resources.Version}" + (_releases?.InvalidPack == true ? "  ·  发布信息异常" :
                _releases?.Plugins is null ? "  ·  本地资源" : "  ·  已是最新");
        bool downloaded = app && File.Exists(_downloadedApp);
        SetVisible(DownloadApp, app);
        DownloadApp.Content = downloaded ? "打开目录" : "下载新版";
        SetVisible(ApplicationUpdateHint, app);
        ApplicationUpdateHint.Text = downloaded ? "校验通过。退出 LandBar，完整解压后运行“安装并启动.cmd”。"
            : "下载 Windows x64 压缩包并校验 SHA-256。";
        SetVisible(UpdatePlugins, pack || available.Length > 0);
        UpdatePlugins.Content = pack ? "更新资源包" : $"更新 {available.Length} 项";
        PluginUpdateHint.Text = pack ? "更新原版插件，自动重启已运行的插件。"
            : available.Length > 0 ? string.Join("、", available.Select(item => $"{item.Name} v{item.Target}")) + " 可更新。运行中的相关插件将重启。"
            : _resources is null ? "请检查更新或重新解压完整发布包。" : "已安装的官方插件暂无可用更新。";
        if (available.Length < upgrades.Count)
            PluginUpdateHint.Text += " 已保留" + string.Join("、", upgrades.Where(item => item.Modified).Select(item => item.Name)) + "的本地改动。";
        AutoUpdateCheck.IsEnabled = !_demo && !_smoke;
        DownloadApp.IsEnabled = CheckUpdates.IsEnabled = UpdatePlugins.IsEnabled = !_updateBusy && !_demo && !_smoke;
        UpdateStatus.Text = _demo || _smoke ? "预览模式已停用更新" : _updateStatus;
    }

    private void ReleaseNotes_Click(object sender, RoutedEventArgs e) =>
        OpenUpdateLocation(NewApplication?.NotesUrl ?? NewPack?.NotesUrl ?? _releases?.Application?.NotesUrl ??
            "https://github.com/LeoAndJellyfish/LandBar/releases");

    private void OpenUpdateLocation(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception) { UpdateStatus.Text = "打开失败，请检查默认应用"; }
    }

    private async void DownloadApp_Click(object sender, RoutedEventArgs e)
    {
        if (NewApplication is not { } app) return;
        if (File.Exists(_downloadedApp)) { OpenUpdateLocation(UpdateDirectory); return; }
        await RunUpdateAsync("正在下载主程序…", async () =>
        {
            var progress = new Progress<int>(percent =>
            {
                if (_updateBusy && !_closing) UpdateStatus.Text = $"正在下载主程序  {percent}%";
            });
            _downloadedApp = await Releases.DownloadAsync(app, UpdateDirectory, progress, _stop.Token);
            return "主程序已下载";
        });
    }

    private async void UpdatePlugins_Click(object sender, RoutedEventArgs e)
    {
        await RunUpdateAsync("正在更新插件…", async () =>
        {
            if (NewPack is { } pack)
            {
                string file = await Releases.DownloadAsync(pack, UpdateDirectory, null, _stop.Token);
                var updated = PluginResources.FromArchive(file, pack.Version, pack.Sha256);
                _settings.PluginPackVersion = pack.Version.ToString();
                _settings.PluginPackSha256 = pack.Sha256;
                _settings.Save();
                _resources = updated;
            }
            if (_plugins is null || _resources is null) return "插件目录不可用";
            int changed = 0, failed = 0;
            foreach (var upgrade in _resources.FindUpgrades(_plugins).Where(item => !item.Modified))
            {
                if (_closing) break;
                if (!_changingPlugins.Add(upgrade.Id)) { failed++; continue; }
                RenderPluginManagement();
                try { await _resources.UpgradeAsync(_plugins, upgrade.Id); changed++; }
                catch (Exception ex) { AppSettings.WriteDiagnostic("Plugin upgrade: " + ex.GetType().Name); failed++; }
                finally { _changingPlugins.Remove(upgrade.Id); }
            }
            if (!_closing) Render();
            return failed > 0 ? $"已更新 {changed} 项，{failed} 项失败，请重试" :
                changed == 0 ? "资源包已更新" : $"已更新 {changed} 个插件";
        });
    }
}
