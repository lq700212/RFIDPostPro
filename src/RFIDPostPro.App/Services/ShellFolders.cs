using System.Diagnostics;
using System.IO;

namespace RFIDPostPro.App.Services
{
    /// <summary>
    /// 用系统资源管理器打开目录（全项目唯一入口）。
    ///
    /// <para>
    /// 【为什么不拼 explorer.exe 参数】旧实现是
    /// <c>Process.Start("explorer.exe", "\"" + dir + "\"")</c>，实测有两个坑：
    /// ① 配置里日志目录写的是 <c>data/logs</c>，<c>Path.Combine</c> 会原样保留正斜杠，
    ///    而 explorer.exe 的命令行解析不接受混斜杠路径，会静默打开"文档"
    ///    （v0.0.56 现场 bug："打开目录"点开的是文档，不是日志目录）；
    /// ② 目录以反斜杠结尾时，<c>"...\logs\"</c> 的引号会被当成转义字符，参数被吃掉。
    /// 这里改成 ShellExecute 直接打开目录（FileName = 目录、UseShellExecute = true），
    /// 由系统外壳解析路径，不经过命令行参数，斜杠与尾部分隔符都不会出问题。
    /// </para>
    ///
    /// <para>
    /// 打开前统一 <see cref="Path.GetFullPath(string)"/> 规范化：正斜杠转反斜杠、
    /// 去掉末尾分隔符。调用方负责判断目录是否存在（语义不同：日志目录不存在要提示，
    /// 数据目录不存在要先创建）。
    /// </para>
    /// </summary>
    public static class ShellFolders
    {
        /// <summary>用资源管理器打开目录。目录必须已存在；失败抛异常由调用方提示。</summary>
        public static void Open(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return;

            string full = Path.GetFullPath(directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = full,
                UseShellExecute = true,
                Verb = "open"
            });
        }
    }
}
