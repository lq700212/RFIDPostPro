using System;
using System.Threading;
using System.Windows;

namespace RFIDPostPro.App.Services
{
    /// <summary>
    /// 剪贴板读写（带重试）。Windows 的 OpenClipboard 是独占的：远程桌面剪贴板同步、
    /// 输入法、聊天/办公软件短暂占用剪贴板时，WPF 的 Clipboard.SetText 会直接抛
    /// CLIPBRD_E_CANT_OPEN（0x800401D0）。旧实现只在 catch 里立刻再试一次，
    /// 两次紧挨着打开，占用还没释放就必然再次失败（现场「复制设备码」报错的根因）。
    ///
    /// <para>
    /// 这里做外层多轮重试（每轮之间给占用方释放剪贴板的时间）；粘贴同理，避免剪贴板被占用时读失败。
    /// 仍失败时把原因交回调用方（VM 会给「已选中设备码，请按 Ctrl+C」的兜底提示）。
    /// </para>
    /// </summary>
    public static class ClipboardService
    {
        /// <summary>外层尝试次数（每轮之间等待 <see cref="OuterDelayMs"/> 毫秒）。</summary>
        private const int OuterAttempts = 10;

        /// <summary>外层重试间隔（毫秒）。</summary>
        private const int OuterDelayMs = 60;

        /// <summary>
        /// 写文本到剪贴板；成功返回 true。失败时 <paramref name="error"/> 为最后一次异常消息。
        /// </summary>
        public static bool TrySetText(string text, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(text))
            {
                error = Localization.Loc.T("没有可复制的文本");
                return false;
            }

            Exception last = null;
            for (int i = 0; i < OuterAttempts; i++)
            {
                try
                {
                    // WPF 的 SetDataObject(text, copy) 没有公开重试参数；由外层循环给占用方留释放时间
                    Clipboard.SetDataObject(text, true);
                    return true;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (i < OuterAttempts - 1) Thread.Sleep(OuterDelayMs);
                }
            }

            error = last == null ? Localization.Loc.T("剪贴板被占用") : last.Message;
            return false;
        }

        /// <summary>
        /// 读剪贴板文本；成功返回 true，<paramref name="text"/> 为 null 表示剪贴板没有文本。
        /// 失败时 <paramref name="error"/> 为最后一次异常消息。
        /// </summary>
        public static bool TryGetText(out string text, out string error)
        {
            text = null;
            error = null;

            Exception last = null;
            for (int i = 0; i < OuterAttempts; i++)
            {
                try
                {
                    if (!Clipboard.ContainsText()) return true;
                    text = Clipboard.GetText();
                    return true;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (i < OuterAttempts - 1) Thread.Sleep(OuterDelayMs);
                }
            }

            error = last == null ? Localization.Loc.T("剪贴板被占用") : last.Message;
            return false;
        }
    }
}
