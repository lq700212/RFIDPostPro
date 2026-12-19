using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Infrastructure.Storage
{
    /// <summary>
    /// <c>appsettings.json</c> 的读写仓储（Docs/02 FR-06、Docs/05 §5）。
    ///
    /// <para>
    /// 【为什么自己写而不引 Microsoft.Extensions.Configuration】<br/>
    /// 本项目只有一个本地 JSON、改完提示重启即可（FR-06.3 允许）。
    /// 那个包为"多源合并/热重载/环境变量"引入一整套依赖，对绿色部署是负担
    /// （NFR-06 要求单目录绿色部署）。
    /// </para>
    ///
    /// <para>
    /// 【容错纪律（重要）】<br/>
    /// 配置文件是<b>现场工程师手改</b>的，写坏是常态（少个逗号、中文全角引号、
    /// 多删一个括号）。加载失败时<b>绝不直接崩</b>：
    /// ① 保留坏文件为 <c>appsettings.bad-{时间戳}.json</c> 便于事后对比；
    /// ② 用默认配置继续跑（至少界面能开，工程师能在界面里改回去）；
    /// ③ 把错误文本交给调用方，界面顶部提示"配置文件损坏已重置"。
    /// 旧版是 ini，写坏了会静默用默认值、现场完全无感——那更糟。
    /// </para>
    ///
    /// <para>
    /// 【缩进与中文】<br/>
    /// 写文件用缩进 + 不转义中文（<c>UnsafeRelaxedJsonEscaping</c>），
    /// 让工程师用记事本打开就能读能改。默认的 JSON 序列化器会把中文转成
    /// <c>\u7FA4\u521B</c>，现场根本没法手改。
    /// </para>
    /// </summary>
    public class JsonConfigRepository
    {
        private readonly string _path;

        private static readonly JsonSerializerOptions ReadOptions = CreateReadOptions();
        private static readonly JsonSerializerOptions WriteOptions = CreateWriteOptions();

        /// <summary>配置文件绝对路径。</summary>
        public string ConfigPath { get { return _path; } }

        /// <summary>最近一次加载的警告（null = 正常）。</summary>
        public string LastWarning { get; private set; }

        public JsonConfigRepository(string configPath)
        {
            if (string.IsNullOrWhiteSpace(configPath))
                throw new ArgumentException(LocCore.T("配置路径不能为空"), nameof(configPath));

            _path = Path.IsPathRooted(configPath)
                ? configPath
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, configPath);
        }

        private static JsonSerializerOptions CreateReadOptions()
        {
            JsonSerializerOptions o = new JsonSerializerOptions();
            o.PropertyNameCaseInsensitive = true;                  // 手改时大小写不敏感
            o.ReadCommentHandling = JsonCommentHandling.Skip;      // 允许 // 注释
            o.AllowTrailingCommas = true;                          // 允许尾逗号（手改高频错误）
            o.Converters.Add(new JsonStringEnumConverter());       // 枚举写成字符串更可读
            return o;
        }

        private static JsonSerializerOptions CreateWriteOptions()
        {
            JsonSerializerOptions o = new JsonSerializerOptions();
            o.WriteIndented = true;
            o.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;  // 中文直出
            o.Converters.Add(new JsonStringEnumConverter());

            // 只读属性不写：帧头集合 / 结束帧长度集合是"由别的字段算出来的缓存"，
            // TransportText / AddressText 之类是"给界面看的展示文本"。
            // 它们没有 setter、读了也用不上，写进配置只会让现场工程师误以为可以改。
            DefaultJsonTypeInfoResolver resolver = new DefaultJsonTypeInfoResolver();
            resolver.Modifiers.Add(IgnoreReadOnlyProperties);
            o.TypeInfoResolver = resolver;
            return o;
        }

        private static void IgnoreReadOnlyProperties(JsonTypeInfo typeInfo)
        {
            for (int i = typeInfo.Properties.Count - 1; i >= 0; i--)
            {
                if (typeInfo.Properties[i].Set == null) typeInfo.Properties.RemoveAt(i);
            }
        }

        /// <summary>
        /// 加载配置。文件不存在时生成默认配置并落盘（FR-06.2 首次启动生成默认配置）。
        /// </summary>
        /// <param name="settings">输出配置（永不为 null）</param>
        /// <returns>true = 读到了已有文件；false = 用了默认值（首次或文件损坏）</returns>
        public bool Load(out AppSettings settings)
        {
            LastWarning = null;
            settings = new AppSettings();

            try
            {
                if (!File.Exists(_path))
                {
                    // 首次启动：生成默认配置，让工程师有个可改的模板
                    AppSettings def = DefaultSettingsFactory.Create();
                    Save(def);
                    settings = def;
                    LastWarning = LocCore.F("未找到配置文件，已生成默认配置：{0}", _path);
                    return false;
                }

                string json = File.ReadAllText(_path, System.Text.Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    settings = DefaultSettingsFactory.Create();
                    Save(settings);
                    LastWarning = LocCore.T("配置文件为空，已重置为默认配置");
                    return false;
                }

                AppSettings loaded = JsonSerializer.Deserialize<AppSettings>(json, ReadOptions);
                if (loaded == null)
                {
                    settings = DefaultSettingsFactory.Create();
                    Save(settings);
                    LastWarning = LocCore.T("配置文件内容为空对象，已重置为默认配置");
                    return false;
                }

                // 缺段兜底：手删了某个段时不让后续代码 NRE
                Normalize(loaded);
                settings = loaded;
                return true;
            }
            catch (Exception ex)
            {
                // 文件损坏：备份坏文件 → 重置默认 → 把原因交给上层提示
                string backup = BackupBadFile();
                settings = DefaultSettingsFactory.Create();
                Save(settings);

                string backupNote = backup == null
                    ? ""
                    : LocCore.F("（原文件备份为 {0}）", Path.GetFileName(backup));
                LastWarning = LocCore.F("配置文件解析失败，已重置为默认配置{0}：{1}",
                    backupNote, ex.Message);
                return false;
            }
        }

        /// <summary>保存配置（UTF-8 无 BOM + 缩进 + 中文直出）。</summary>
        public void Save(AppSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            string dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(settings, WriteOptions);

            // 先写临时文件再替换：避免写到一半断电把配置写坏（配置文件坏了最麻烦）
            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));

            if (File.Exists(_path)) File.Delete(_path);
            File.Move(tmp, _path);
        }

        /// <summary>
        /// 深拷贝一份配置（按落盘格式序列化再读回）。
        /// <para>
        /// 【谁用它】通用配置页：界面上的编辑先落在副本上，点"保存并生效"才交给宿主。
        /// 这样边改边试算不会影响正在运行的采集。
        /// </para>
        /// </summary>
        public static AppSettings Clone(AppSettings source)
        {
            if (source == null) return DefaultSettingsFactory.Create();

            string json = JsonSerializer.Serialize(source, WriteOptions);
            AppSettings copy = JsonSerializer.Deserialize<AppSettings>(json, ReadOptions);
            Normalize(copy);
            return copy;
        }

        /// <summary>把坏文件改名备份，返回备份路径（失败返回 null）。</summary>
        private string BackupBadFile()
        {
            try
            {
                if (!File.Exists(_path)) return null;

                string backup = _path + ".bad-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Move(_path, backup);
                return backup;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 补全缺失的段与集合（手删段/空数组兜底）。
        /// </summary>
        private static void Normalize(AppSettings s)
        {
            if (s.Reader == null) s.Reader = new ReaderSettings();
            if (s.Mes == null) s.Mes = new MesSettings();
            if (s.Business == null) s.Business = new BusinessSettings();
            if (s.Feedback == null) s.Feedback = new FeedbackSettings();
            if (s.Queue == null) s.Queue = new QueueSettings();
            if (s.Logging == null) s.Logging = new LoggingSettings();
            if (s.Ui == null) s.Ui = new UiSettings();
            if (s.Stations == null) s.Stations = new List<Domain.Entities.Station>();

            // 读写器段的三个子对象：手删或写成 null 时补回默认，协议默认值都在它们的构造函数里
            if (s.Reader.Frame == null) s.Reader.Frame = new Domain.Configuration.FrameFormatSettings();
            if (s.Reader.Commands == null) s.Reader.Commands = new Domain.Configuration.ReaderCommandSet();
            if (s.Reader.TagReply == null) s.Reader.TagReply = new Domain.Configuration.TagReplyFormat();

            if (s.Reader.Devices == null) s.Reader.Devices = new List<Domain.Entities.ReaderConfig>();

            for (int i = 0; i < s.Reader.Devices.Count; i++)
            {
                Domain.Entities.ReaderConfig d = s.Reader.Devices[i];
                if (d == null)
                {
                    s.Reader.Devices.RemoveAt(i);
                    i--;
                    continue;
                }
                if (d.Antennas == null) d.Antennas = new List<Domain.Entities.AntennaMapping>();
            }
        }
    }
}
