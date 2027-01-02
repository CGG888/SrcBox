using System;
using System.Windows;
using System.Windows.Controls;
using LibmpvIptvClient.Diagnostics;
using UserControl = System.Windows.Controls.UserControl;

namespace LibmpvIptvClient.Controls
{
    public partial class LogoDrawer : UserControl
    {
        private LogoConfig _config;

        public LogoDrawer()
        {
            InitializeComponent();
        }

        public void Load(LogoConfig config)
        {
            _config = config;
            CbEnabled.IsChecked = config.Enabled;
            TbUrl.Text = config.Url;
            try
            {
                CbCache.IsChecked = config.EnableCache;
                var oldDefault = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SrcBox", "logo-cache");
                if (string.IsNullOrWhiteSpace(config.CacheDir) || string.Equals(config.CacheDir, oldDefault, StringComparison.OrdinalIgnoreCase))
                {
                    string exeDir = "";
                    try { exeDir = System.IO.Path.GetDirectoryName(System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "") ?? ""; } catch { }
                    if (string.IsNullOrWhiteSpace(exeDir))
                    {
                        try { exeDir = AppContext.BaseDirectory; } catch { }
                    }
                    TbCacheDir.Text = System.IO.Path.Combine(exeDir, "logo-cache");
                }
                else
                {
                    TbCacheDir.Text = config.CacheDir;
                }
                TbCacheTtl.Text = config.CacheTtlHours.ToString(System.Globalization.CultureInfo.InvariantCulture);
                TbCacheMax.Text = config.CacheMaxMiB.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Logo] 台标设置加载失败 error={ex.GetType().Name} message={ex.Message}");
            }
        }

        public void Save(LogoConfig config)
        {
            config.Enabled = CbEnabled.IsChecked == true;
            config.Url = TbUrl.Text;
            config.EnableCache = CbCache.IsChecked == true;
            config.CacheDir = (TbCacheDir.Text ?? "").Trim();
            if (double.TryParse(TbCacheTtl.Text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var ttl))
                config.CacheTtlHours = Math.Max(1, ttl);
            if (int.TryParse(TbCacheMax.Text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var max))
                config.CacheMaxMiB = Math.Max(50, max);
            Logger.Info($"[Logo] 台标设置已保存 enabled={config.Enabled} cache={config.EnableCache} ttl={config.CacheTtlHours}h max={config.CacheMaxMiB}MiB cacheDir={config.CacheDir}");
        }

        public bool HasChanges(LogoConfig original)
        {
            if (original.Enabled != (CbEnabled.IsChecked == true)) return true;
            if (original.Url != TbUrl.Text) return true;
            if (original.EnableCache != (CbCache.IsChecked == true)) return true;
            if ((original.CacheDir ?? "") != (TbCacheDir.Text ?? "")) return true;
            if (original.CacheTtlHours.ToString() != (TbCacheTtl.Text ?? "")) return true;
            if (original.CacheMaxMiB.ToString() != (TbCacheMax.Text ?? "")) return true;
            return false;
        }
        void BtnClearLogoCache_Click(object sender, RoutedEventArgs e)
        {
            var dir = (TbCacheDir.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(dir))
            {
                Logger.Debug("[Logo] 清空台标缓存跳过 reason=empty-cache-dir");
                return;
            }
            int deleted = 0, failed = 0;
            try
            {
                if (System.IO.Directory.Exists(dir))
                {
                    foreach (var f in System.IO.Directory.EnumerateFiles(dir, "*", System.IO.SearchOption.AllDirectories))
                    {
                        try
                        {
                            System.IO.File.Delete(f);
                            deleted++;
                        }
                        catch (Exception ex)
                        {
                            failed++;
                            Logger.Debug($"[Logo] 台标缓存文件删除失败 file={f} error={ex.GetType().Name} message={ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Logo] 清空台标缓存失败 dir={dir} deleted={deleted} failed={failed} error={ex.GetType().Name} message={ex.Message}");
                return;
            }
            if (failed > 0)
                Logger.Warn($"[Logo] 清空台标缓存部分失败 dir={dir} deleted={deleted} failed={failed}");
            else
                Logger.Info($"[Logo] 清空台标缓存完成 dir={dir} deleted={deleted}");
        }
    }
}
