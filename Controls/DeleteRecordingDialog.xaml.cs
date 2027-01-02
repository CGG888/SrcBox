using System.Windows;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Controls
{
    public partial class DeleteRecordingDialog : Window
    {
        public string Choice { get; private set; } = "";
        public DeleteRecordingDialog()
        {
            InitializeComponent();
            try { Title = Helpers.ResxLocalizer.Get("Dialog_Delete_Title", "删除录播"); } catch { Title = "删除录播"; }
            try { TxtTitle.Text = Helpers.ResxLocalizer.Get("Dialog_Delete_Title", "删除录播"); } catch { TxtTitle.Text = "删除录播"; }
            try { TxtDesc.Text = Helpers.ResxLocalizer.Get("Dialog_Delete_Desc", "选择要删除的对象"); } catch { TxtDesc.Text = "选择要删除的对象"; }
            try { BtnDeleteLocal.Content = Helpers.ResxLocalizer.Get("Dialog_Delete_Local", "仅删除本地"); } catch { BtnDeleteLocal.Content = "仅删除本地"; }
            try { BtnDeleteRemote.Content = Helpers.ResxLocalizer.Get("Dialog_Delete_Remote", "仅删除网络"); } catch { BtnDeleteRemote.Content = "仅删除网络"; }
            try { BtnDeleteBoth.Content = Helpers.ResxLocalizer.Get("Dialog_Delete_Both", "全部删除"); } catch { BtnDeleteBoth.Content = "全部删除"; }
            BtnDeleteLocal.Click += (s, e) => { Choice = "local"; try { Logger.Info("[Recording] 用户选择仅删除本地录制"); } catch { } DialogResult = true; Close(); };
            BtnDeleteRemote.Click += (s, e) => { Choice = "remote"; try { Logger.Info("[Recording] 用户选择仅删除远程录制"); } catch { } DialogResult = true; Close(); };
            BtnDeleteBoth.Click += (s, e) => { Choice = "both"; try { Logger.Info("[Recording] 用户选择删除本地和远程录制"); } catch { } DialogResult = true; Close(); };
        }
    }
}
