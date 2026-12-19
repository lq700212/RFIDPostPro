using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Infrastructure.Storage
{
    /// <summary>
    /// 项目配置档案（<c>.rfidproj</c>）：把一整套 project 配置打包成一个 JSON 文件，
    /// 换客户/换线时整份搬走，不用再逐项抄。
    ///
    /// <para>
    /// 【为什么不直接复拷 appsettings.json】<br/>
    /// ① 需要元信息（格式标识、导出时间、软件版本、公司/产线名），否则导入时
    /// 无法判断"这是本软件的配置"还是别的 JSON，也没法在界面上告诉工程师
    /// "这份档案是哪条线导出的"；<br/>
    /// ② 导入要走"解析 → 规范化 → 校验"，坏档案不能把现场配置冲了。
    /// 拷 appsettings.json 只能靠人手判断，且导入后缺段会 NRE。
    /// </para>
    ///
    /// <para>
    /// 【纪律】本类只做文件读写与格式校验，<b>不应用配置</b>。
    /// 真正生效必须走 <c>AppHost.TryApplySettings</c>（它会校验、热更、落盘）。
    /// </para>
    /// </summary>
    public class ProjectArchive
    {
        /// <summary>格式标识（导入时先认它，认不出直接拒绝）。</summary>
        public const string FormatId = "RFIDPostPro.ProjectArchive";

        /// <summary>档案格式版本。字段只增不减时不用升；含义变了才升。</summary>
        public const int FormatVersion = 1;

        /// <summary>文件扩展名（对话框过滤器用）。</summary>
        public const string FileExtension = ".rfidproj";

        public string Format { get; set; }
        public int Version { get; set; }
        public string AppVersion { get; set; }
        public string ExportedAt { get; set; }
        public string CompanyName { get; set; }
        public string LineName { get; set; }

        /// <summary>配置摘要（导入后给用户看的"这份档案里有什么"）。</summary>
        public string Summary { get; set; }

        /// <summary>全量配置。</summary>
        public AppSettings Settings { get; set; }

        private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };

        /// <summary>导出：把当前配置写成档案文件（覆盖写，UTF-8 无 BOM）。</summary>
        public static void Save(AppSettings settings, string path, string appVersion)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException(LocCore.T("导出路径为空"), nameof(path));

            AppSettings copy = JsonConfigRepository.Clone(settings);

            ProjectArchive archive = new ProjectArchive
            {
                Format = FormatId,
                Version = FormatVersion,
                AppVersion = appVersion ?? "",
                ExportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                CompanyName = copy.Ui != null ? copy.Ui.CompanyName : "",
                LineName = copy.Ui != null ? copy.Ui.LineName : "",
                Summary = Describe(copy),
                Settings = copy
            };

            string json = JsonSerializer.Serialize(archive, WriteOptions);

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // 与配置落盘同一口径：先写临时文件再替换，避免写一半断电留下坏档案
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        /// <summary>
        /// 导入：读取档案并做格式/内容校验。
        /// 成功返回 true 并给出已规范化的配置副本（<paramref name="summary"/> 是给界面看的摘要）；
        /// 失败返回 false，<paramref name="error"/> 是原因，调用方<b>不要</b>应用任何配置。
        /// </summary>
        public static bool TryLoad(string path, out AppSettings settings, out string summary, out string error)
        {
            settings = null;
            summary = null;
            error = null;

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                error = LocCore.F("文件不存在：{0}", path);
                return false;
            }

            ProjectArchive archive;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    error = LocCore.T("档案文件是空的");
                    return false;
                }

                archive = JsonSerializer.Deserialize<ProjectArchive>(json, ReadOptions);
            }
            catch (Exception ex)
            {
                error = LocCore.F("档案解析失败：{0}", ex.Message);
                return false;
            }

            if (archive == null || archive.Settings == null)
            {
                error = LocCore.T("档案里没有配置内容（不是本软件导出的项目档案？）");
                return false;
            }

            if (!string.Equals(archive.Format, FormatId, StringComparison.Ordinal))
            {
                error = LocCore.F("不是本软件的项目档案（缺少格式标识 {0}）", FormatId);
                return false;
            }

            if (archive.Version > FormatVersion)
            {
                error = LocCore.F("档案版本 {0} 高于当前软件支持的 {1}，请升级软件后再导入",
                    archive.Version, FormatVersion);
                return false;
            }

            AppSettings loaded = JsonConfigRepository.Clone(archive.Settings);

            string validateError = loaded.Validate();
            if (validateError != null)
            {
                error = LocCore.F("档案内容校验未通过：{0}", validateError);
                return false;
            }

            settings = loaded;
            string summaryText = Describe(loaded);
            if (!string.IsNullOrWhiteSpace(archive.ExportedAt))
                summaryText = LocCore.F("{0}；导出于 {1}", summaryText, archive.ExportedAt);
            if (!string.IsNullOrWhiteSpace(archive.AppVersion))
                summaryText = LocCore.F("{0}（软件 v{1}）", summaryText, archive.AppVersion);
            summary = summaryText;
            return true;
        }

        /// <summary>一句话说清这套配置里有什么（导出/导入界面都用它）。</summary>
        public static string Describe(AppSettings settings)
        {
            if (settings == null) return "";

            int devices = 0;
            int antennas = 0;
            int mapped = 0;

            if (settings.Reader != null && settings.Reader.Devices != null)
            {
                devices = settings.Reader.Devices.Count;

                for (int i = 0; i < settings.Reader.Devices.Count; i++)
                {
                    var d = settings.Reader.Devices[i];
                    if (d == null) continue;

                    antennas += d.EffectiveAntennaCount;

                    if (d.Antennas == null) continue;
                    for (int a = 0; a < d.Antennas.Count; a++)
                    {
                        if (d.Antennas[a] != null && d.Antennas[a].IsMapped) mapped++;
                    }
                }
            }

            int stations = settings.Stations == null ? 0 : settings.Stations.Count;

            string mes = settings.Mes == null || string.IsNullOrWhiteSpace(settings.Mes.Transport)
                ? LocCore.T("不上报")
                : settings.Mes.Transport;

            return LocCore.F("{0} 台设备 / {1} 个天线口 / {2} 个工位 / {3} 个已映射 · MES {4}",
                devices, antennas, stations, mapped, mes);
        }
    }
}
