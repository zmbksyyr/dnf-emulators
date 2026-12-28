#if INPUT_PATCH_APP
using System;
using System.IO;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyProduct("115US 中文输入修复")]

namespace SshManager
{
    static class InputPatchApp
    {
        [STAThread]
        static int Main()
        {
            const string title = "115US 中文输入修复";
            Application.EnableVisualStyles();
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "退出游戏后，选择含 DFO.exe 和 Script.pvf 的客户端文件夹。将自动备份并关闭角色名诊断。";
                dialog.ShowNewFolderButton = false;
                if (dialog.ShowDialog() != DialogResult.OK) return 0;
                try
                {
                    string result = ChineseInputFix.Apply(dialog.SelectedPath);
                    MessageBox.Show(result, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                catch (Exception e)
                {
                    MessageBox.Show(e.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
            }
        }
    }
}
#endif
