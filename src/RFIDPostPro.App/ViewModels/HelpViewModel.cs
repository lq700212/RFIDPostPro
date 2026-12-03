using System;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 使用帮助页 VM（设计稿 page=help）。
    ///
    /// <para>
    /// 【内容口径】设计稿的三步上手 + 常见问题 + 快捷键，
    /// 全部是<b>静态文案</b>——它们是从现场真实痛点写的（Docs/07 §三之二），
    /// 不是功能说明书的复述。
    /// </para>
    ///
    /// <para>
    /// 【为什么帮助页要单独存在】<br/>
    /// 现场新人 30 秒要能开工，而"打电话问工程师"的成本很高。
    /// 这页只回答三个问题：怎么开始、出问题先看哪、快捷键是什么。
    /// 不写"系统架构"——那是给工程师看的，进 Docs。
    /// </para>
    /// </summary>
    public class HelpViewModel : ViewModelBase
    {
        /// <summary>版本号（页脚显示）。</summary>
        public string VersionText
        {
            get
            {
                try
                {
                    return "v" + System.Reflection.Assembly.GetExecutingAssembly()
                        .GetName().Version.ToString(3);
                }
                catch
                {
                    return "v0.0.2";
                }
            }
        }
    }
}
