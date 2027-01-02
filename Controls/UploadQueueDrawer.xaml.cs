using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Controls
{
    public partial class UploadQueueDrawer : System.Windows.Controls.UserControl
    {
        public UploadQueueDrawer()
        {
            InitializeComponent();
            Loaded += (_, __) => Refresh();
        }
        void Refresh()
        {
            try
            {
                var items = LibmpvIptvClient.Services.UploadQueueService.Instance.GetSnapshot();
                GridQueue.ItemsSource = items;
                var running = items.Count(i => i.Status == "running");
                var failed = items.Count(i => i.Status == "failed");
                TxtSummary.Text = $"Total: {items.Count}, running: {running}, failed: {failed}";
                try { Logger.Debug($"[WebDAV] 上传队列面板已刷新 total={items.Count} running={running} failed={failed} pending={items.Count(i => i.Status == "pending")} done={items.Count(i => i.Status == "done")}"); } catch { }
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[WebDAV] 刷新上传队列面板失败 error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }
        void BtnRefresh_Click(object sender, RoutedEventArgs e) => Refresh();
        void BtnRetry_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var btn = sender as System.Windows.Controls.Button; var id = btn?.Tag?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(id))
                {
                    try { Logger.Warn("[WebDAV] 重试上传被忽略：按钮未绑定任务 id"); } catch { }
                    return;
                }
                try { Logger.Info($"[WebDAV] 用户从面板重试上传 id={id}"); } catch { }
                LibmpvIptvClient.Services.UploadQueueService.Instance.Retry(id);
                Refresh();
            }
            catch (Exception ex)
            {
                try { Logger.Error($"[WebDAV] 面板重试上传异常 error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }
        void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var btn = sender as System.Windows.Controls.Button; var id = btn?.Tag?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(id))
                {
                    try { Logger.Warn("[WebDAV] 移除上传任务被忽略：按钮未绑定任务 id"); } catch { }
                    return;
                }
                try { Logger.Info($"[WebDAV] 用户从面板移除上传任务 id={id}"); } catch { }
                LibmpvIptvClient.Services.UploadQueueService.Instance.Remove(id);
                Refresh();
            }
            catch (Exception ex)
            {
                try { Logger.Error($"[WebDAV] 面板移除上传任务异常 error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }
    }
}
