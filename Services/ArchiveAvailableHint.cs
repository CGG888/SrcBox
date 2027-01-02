using System;
using System.Globalization;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Formats the opt-in "catch-up available back to" hint shown next to the playback meter.
    /// It uses the same configured-window clamp (1..168h) as ArchiveRequestGuard; when window
    /// learning lands this start instant can be fed from the learned effective window.
    /// </summary>
    public static class ArchiveAvailableHint
    {
        public static DateTime WindowStart(DateTime now, int configuredHours)
        {
            var clamped = Math.Clamp(configuredHours, 1, ArchiveWindow.MaxHours);
            if (clamped != configuredHours)
            {
                Logger.Debug($"[Playback] 归档可用提示窗口越界已钳制 configuredHours={configuredHours} effectiveHours={clamped} range=[1,{ArchiveWindow.MaxHours}]");
            }
            return now.AddHours(-clamped);
        }

        public static string Build(DateTime windowStart, string? template)
        {
            if (string.IsNullOrWhiteSpace(template))
            {
                Logger.Debug("[Playback] 归档可用提示构建跳过 reason=empty_template");
                return "";
            }
            try
            {
                var text = string.Format(CultureInfo.CurrentCulture, template!, windowStart);
                Logger.Debug($"[Playback] 归档可用提示构建完成 windowStart={windowStart:yyyy-MM-dd HH:mm:ss} text={text}");
                return text;
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Playback] 归档可用提示格式化失败 windowStart={windowStart:yyyy-MM-dd HH:mm:ss} template={template}: {ex.GetType().Name}: {ex.Message}");
                return "";
            }
        }
    }
}
