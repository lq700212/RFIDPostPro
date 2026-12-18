using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Business
{
    /// <summary>
    /// 现场反馈：一条过账有了最终结果之后，用声音和/或读写器命令告诉操作员。
    ///
    /// <para>
    /// 【声音】成功 = 系统提示音，失败 = 系统关键停止音（更刺耳，隔着车间也听得见）。
    /// 默认只在<b>失败</b>时响：产线每分钟几十次过账，每成功一次响一声等于噪音，
    /// 操作员很快就麻木了；"不响 = 正常，响了 = 要处理"才是有效的信号。
    /// </para>
    ///
    /// <para>
    /// 【命令】把结果回写给来源读写器：点亮指示灯、让蜂鸣器响一声、驱动输出口接三色灯。
    /// 命令是十六进制模板（<c>feedback.successCommand</c> / <c>failureCommand</c>），
    /// 可带 <c>{result}</c>（1 = 成功，0 = 失败）等占位符，帧头、长度、地址、校验自动补。
    /// 读写器型号不同，指示灯/蜂鸣器命令也不同，所以不内置任何具体命令——
    /// 现场按厂家手册填（填法见 <c>Docs/00_项目总纲.md</c> §七 第 8 步）。
    /// </para>
    ///
    /// <para>
    /// 【为什么要节流】MES 断线时重发用尽的记录会一条接一条地判死，
    /// 不节流就是连续蜂鸣 + 一秒钟几十条命令砸向读写器。
    /// <c>feedback.commandThrottleMs</c> 是全局反馈间隔，声音与命令共用。
    /// </para>
    ///
    /// <para>
    /// 【线程】由上报线程调用；声音播放本身是异步的，命令只写 socket，都不阻塞上报。
    /// </para>
    /// </summary>
    public sealed class FeedbackService
    {
        private readonly FeedbackSettings _cfg;
        private readonly ReaderSettings _reader;
        private readonly FrameFormatSettings _format;
        private readonly Func<string, IReaderClient> _finder;
        private readonly IFrameChecksum _checksum;
        private readonly Action<string> _warn;
        private readonly object _lock = new object();

        private long _soundPlayed;
        private long _commandSent;
        private long _commandFailed;
        private long _lastFeedbackTick;

        /// <summary>累计：播放声音 / 下发命令 / 命令下发失败的次数。</summary>
        public long SoundPlayed { get { return Interlocked.Read(ref _soundPlayed); } }
        public long CommandSent { get { return Interlocked.Read(ref _commandSent); } }
        public long CommandFailed { get { return Interlocked.Read(ref _commandFailed); } }

        /// <param name="cfg">反馈配置</param>
        /// <param name="reader">读写器段（帧格式、设备地址，用来拼命令）</param>
        /// <param name="finder">按设备 Id 取客户端（宿主注入，避免本类持有设备表）</param>
        /// <param name="warn">告警回调（命令模板非法等）</param>
        public FeedbackService(FeedbackSettings cfg, ReaderSettings reader,
            Func<string, IReaderClient> finder, Action<string> warn)
        {
            _cfg = cfg ?? new FeedbackSettings();
            _reader = reader ?? new ReaderSettings();
            _format = _reader.Frame ?? new FrameFormatSettings();
            _finder = finder;
            _warn = warn;
            _checksum = FrameChecksum.Create(_format.ChecksumAlgorithm);
        }

        /// <summary>是否配了任何反馈动作（声音或命令）。宿主据此决定要不要订阅状态更新。</summary>
        public bool HasAction
        {
            get
            {
                if (_cfg.ResultSoundValue != RFIDPostPro.Domain.Configuration.ResultSound.None) return true;
                return !string.IsNullOrWhiteSpace(_cfg.SuccessCommand)
                    || !string.IsNullOrWhiteSpace(_cfg.FailureCommand);
            }
        }

        /// <summary>
        /// 记录状态变化（由宿主在每次 <c>RecordUpdated</c> 时调）。
        /// 只在终态上动作：成功（Acked）、拒绝（Rejected）、判死（Failed）。
        /// </summary>
        public void OnRecordUpdated(ReadRecord record)
        {
            if (record == null) return;

            bool ok;
            switch (record.Status)
            {
                case ReadStatus.Acked: ok = true; break;
                case ReadStatus.Rejected:
                case ReadStatus.Failed: ok = false; break;
                default: return;
            }

            long now = Environment.TickCount;
            if (!AcquireFeedbackSlot(now)) return;

            if (WantsSound(ok)) Play(ok);
            SendCommand(record, ok);
        }

        private bool WantsSound(bool ok)
        {
            switch (_cfg.ResultSoundValue)
            {
                case RFIDPostPro.Domain.Configuration.ResultSound.Success: return ok;
                case RFIDPostPro.Domain.Configuration.ResultSound.Failure: return !ok;
                case RFIDPostPro.Domain.Configuration.ResultSound.Both: return true;
                default: return false;
            }
        }

        /// <summary>反馈间隔内只放行一次（全局串行，天然不会并发）。</summary>
        private bool AcquireFeedbackSlot(long now)
        {
            int throttle = Math.Max(0, _cfg.CommandThrottleMs);
            if (throttle == 0) return true;

            lock (_lock)
            {
                long last = _lastFeedbackTick;
                if (last != 0 && unchecked(now - last) < throttle) return false;
                _lastFeedbackTick = now;
                return true;
            }
        }

        private void Play(bool success)
        {
            Interlocked.Increment(ref _soundPlayed);

            try
            {
                Task.Run(() =>
                {
                    try
                    {
                        if (success) System.Media.SystemSounds.Asterisk.Play();
                        else System.Media.SystemSounds.Hand.Play();
                    }
                    catch { }
                });
            }
            catch { }
        }

        /// <summary>
        /// 向来源读写器下发结果命令。读写器不在线、模板为空都静默跳过——
        /// 反馈失败不能反过来影响过账本身。
        /// </summary>
        private void SendCommand(ReadRecord record, bool success)
        {
            string template = success ? _cfg.SuccessCommand : _cfg.FailureCommand;
            if (string.IsNullOrWhiteSpace(template) || _finder == null) return;

            try
            {
                IReaderClient client = _finder(record.ReaderId);
                if (client == null || !client.IsConnected || client.Config == null) return;

                Dictionary<string, int> vars = ReaderCommandSet.BaseVariables(
                    client.Config.EffectiveAddress(_reader.Address), _reader);
                vars["result"] = success ? 1 : 0;

                string error;
                byte[] frame = ReaderCommandSet.BuildFrame(template, vars, _format, _checksum, out error);
                if (frame == null)
                {
                    Interlocked.Increment(ref _commandFailed);
                    RaiseWarn(LocCore.F("反馈命令「{0}」无效：{1}", template, error));
                    return;
                }

                if (client.SendOnly(frame)) Interlocked.Increment(ref _commandSent);
                else Interlocked.Increment(ref _commandFailed);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _commandFailed);
                RaiseWarn(LocCore.F("反馈命令下发失败：{0}", ex.Message));
            }
        }

        private void RaiseWarn(string message)
        {
            Action<string> handler = _warn;
            if (handler == null) return;
            try { handler(message); }
            catch { }
        }
    }
}
