# IntegrityKey — RFIDPostPro 专属完整性清单签发密钥（厂商内部，严禁入库/随包分发）

> 与 `tools/LicenseIssuer/`（激活码签发私钥）**分离**的独立密钥，且按项目专属（库 V2.11.7 起
> 完整性校验按项目隔离）：`integrity-signing.key` 只用于签本项目的 `integrity.dat`，不签激活码；
> 激活码私钥泄露、其他项目的完整性私钥泄露都不影响本项目。
> 私钥是 `KXLSK2:`（DPAPI CurrentUser）保护格式，换用户/换机器解不开。

## 文件

| 文件 | 是否入库 | 说明 |
| --- | --- | --- |
| `integrity-signing.key` | **否**（.gitignore 已忽略） | 本项目专属完整性清单签发私钥（DPAPI 保护）；丢失=无法再签新版本清单，务必离线备份 |
| `integrity-pubkey.txt` | 是 | 对应公钥 Base64（CNG EccPublicBlob，单行 ASCII）。**单一事实源**：`Directory.Build.props` 的 `KxIntegrityPubKeyB64` 从它读并注入托管 `Kaleidoscope`（生成 `KxIntegrityConfig.cs` 编进 `Kaleidoscope.dll`，`IntegrityGuard` 直接读它）；各工程 `BuildNativeSecurity` 与 `scripts\build-release.ps1` 把同值传给 `build-native.ps1 -IntegrityPubKeyB64`，发布链还传给 `harden-release.ps1 -PubKeyB64` |
| `README.md` | 是 | 本说明 |

清单首行 header 同样按项目注入：`Directory.Build.props` 的 `KxIntegrityHeader`（当前
`RFIDPOSTPRO-INTEGRITY-V1`），构建期编进托管 `IntegrityGuard`，发布链读取后传给
`build-native.ps1 -IntegrityHeader` / `harden-release.ps1 -Header`。发布链会断言
`native\KxSecurityNative\obj\obj-Release-guard\kx_integrity_build.h` 与 `integrity.dat` 首行都等于该 header，
且 `kx_integrity_build.h` 里的公钥等于 `integrity-pubkey.txt`（防止"清单写新 header、native 认旧 header"错配）。

## 首次生成 / 换机重装

```powershell
# 1) 构建签名工具（make-integrity.ps1 也会自动构建）
dotnet build ThirdParty\Kaleidoscope\Tools\IntegritySigner\IntegritySigner.csproj -c Release

# 2) 生成密钥对（keygen 拒绝覆盖已有私钥：先备份旧 key 并确认影响，再删除旧文件）
Remove-Item tools\IntegrityKey\integrity-signing.key -ErrorAction SilentlyContinue
ThirdParty\Kaleidoscope\Tools\IntegritySigner\bin\Release\IntegritySigner.exe keygen `
    "$PWD\tools\IntegrityKey\integrity-signing.key" | Out-File -Encoding ASCII tools\IntegrityKey\integrity-pubkey.txt
```

生成后检查 `integrity-signing.key` 不被 git 跟踪（`git status --short` 不应出现）。

## 换钥 / 换 header 的影响（库 V2.11.7 硬规矩）

- ⚠ 已有 `integrity-pubkey.txt` 且已发布过版本时，重新生成密钥对或修改 `KxIntegrityHeader` 会让
  **旧发布包无法通过新程序校验**（新程序内嵌新公钥/header，验旧 `integrity.dat` 会失败）。
  旧包自带旧程序则自洽（旧程序内嵌旧公钥）。
- 换钥后**必须整体重跑 `scripts\build-release.ps1`**（新 native + 新托管 DLL + 新清单），
  不能只手改产物目录；现场必须**整包替换**（"只替换 exe"会因公钥/清单不配而失败）。
- 不再需要手改 `ThirdParty\Kaleidoscope\Kaleidoscope\Security\IntegrityGuard.cs` 的 `PubKeyB64`/`Header`
  常量——那是库的 `#else` 未注入回落值（给没传注入属性的其它宿主用），**不要动库回落值**；
  本项目走 `Directory.Build.props` 注入路径，改公钥文件/`KxIntegrityHeader` 即自动同源到托管与 native。
- 改完必须跑发布链并确认：构建输出里 `native 注入断言 PASS`、`integrity.dat 首行 header 断言`通过、
  golden 375/0、冒烟正常。
