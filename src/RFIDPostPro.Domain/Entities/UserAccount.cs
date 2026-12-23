namespace RFIDPostPro.Domain.Entities
{
    /// <summary>
    /// 账号角色（权限从低到高）。
    ///
    /// <para>
    /// 【为什么只有三档】本项目是产线单机上位机，权限只需要区分：
    /// ① 普通账号——能登录、能改自己的密码，不能动别人的账号；
    /// ② 管理员（admin）——客户现场负责人，登录后是"正式身份"；
    /// ③ 开发者（dev）——实施/售后最高权限，唯一能增删账号、重置任何账号密码的角色。
    /// 档位再多现场也记不住，反而容易点错。
    /// </para>
    /// </summary>
    public enum UserRole
    {
        /// <summary>普通账号（用户管理里新增的账号一律这一档）。</summary>
        User = 0,

        /// <summary>管理员（客户现场使用，出厂内置 admin）。</summary>
        Admin = 1,

        /// <summary>开发者/最高权限（出厂内置 dev，不可删除）。</summary>
        Developer = 2
    }

    /// <summary>
    /// 一条账号记录（落盘到 <c>data/users.json</c>）。
    ///
    /// <para>
    /// 【为什么只存哈希】密码明文落盘等于把现场所有账号送给任何能打开 data 目录的人。
    /// 这里只存 SHA-256（64 位小写 hex，与 HJVision 同一套口径），登录时把输入做同样
    /// 哈希再比对；配置被拷走也反推不出明文。
    /// </para>
    ///
    /// <para>
    /// 【为什么没有"记住密码"字段】记住密码必须可逆存储（DPAPI），属于"方便"而非
    /// "必需"。本项目首版先不做，避免把明文凭据落到任何地方；现场要省事可以
    /// 改登录框的默认账号提示（不显示密码）。
    /// </para>
    /// </summary>
    public class UserAccount
    {
        /// <summary>账号名（登录时大小写不敏感；1~32 位字母/数字/_-.）。</summary>
        public string Name { get; set; }

        /// <summary>密码 SHA-256 哈希（64 位小写 hex；空串=坏数据，永远登不进去）。</summary>
        public string PasswordHash { get; set; }

        /// <summary>角色。</summary>
        public UserRole Role { get; set; }

        /// <summary>
        /// 是否内置账号（dev 为 true）。内置账号不允许删除——dev 是售后最高权限，
        /// 删掉现场就再也进不了用户管理，属于不可恢复事故。
        /// </summary>
        public bool BuiltIn { get; set; }
    }

    /// <summary>
    /// 角色 → 功能页权限（纯判定，无 UI 依赖：MainViewModel 与回归用例共用同一口径）。
    ///
    /// <para>
    /// 【为什么调试助手放开给 admin】现场负责人（admin）也要用「通信体检 / 报文抓包 /
    /// MES 手动上报」排查通讯问题；只给 dev 会让每次排查都要等厂商到场。
    /// </para>
    /// <para>
    /// 【工位映射 / 通用配置 / 项目档案仍只给 dev】这些是「建线改配置」：
    /// 改错映射会让整线读点错位、导入档案会整份覆盖配置，不属于现场临时排障动作。
    /// </para>
    /// </summary>
    public static class UserRolePolicy
    {
        /// <summary>调试助手（通信体检 / 报文抓包 / MES 手动上报）：dev 与 admin 可用。</summary>
        public static bool CanUseDiagnostics(UserRole role)
        {
            return role == UserRole.Developer || role == UserRole.Admin;
        }

        /// <summary>开发者工具（工位映射 / 通用配置 / 项目档案导入导出）：仅 dev。</summary>
        public static bool CanUseDeveloperTools(UserRole role)
        {
            return role == UserRole.Developer;
        }
    }
}
