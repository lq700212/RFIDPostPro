# IntegrityKey — 完整性清单签发密钥（厂商内部，严禁入库/随包分发）

> 与 `tools/LicenseIssuer/`（激活码签发私钥）**分离**的独立密钥：
> `integrity-signing.key` 只用于签 `integrity.dat`，不签激活码；激活码私钥泄露也不影响完整性校验，
> 反之亦然。私钥是 `KXLSK2:`（DPAPI CurrentUser）保护格式，换用户/换机器解不开。

## 文件

| 文件 | 是否入库 | 说明 |
| --- | --- | --- |
| `integrity-signing.key` | **否**（.gitignore 已忽略） | 完整性清单签发私钥（DPAPI 保护）；丢失=无法再签新版本清单，务必离线备份 |
| `integrity-pubkey.txt` | 是 | 对应公钥 Base64（CNG EccPublicBlob）；`scripts/build-release.ps1` 读取并分别传给 `build-native.ps1 -IntegrityPubKeyB64` 与 `make-integrity.ps1 -PubKeyB64`；**托管侧 `ThirdParty\Kaleidoscope\Kaleidoscope\Security\IntegrityGuard.cs` 的 `PubKeyB64` 常量须与它同值**（源码常量，不自动读文件） |
| `README.md` | 是 | 本说明 |

## 首次生成（换机/重装时）

```powershell
# 1) 构建签名工具（make-integrity.ps1 也会自动构建）
dotnet build ThirdParty\Kaleidoscope\Tools\IntegritySigner\IntegritySigner.csproj -c Release

# 2) 生成密钥对：私钥写进 tools\IntegrityKey\integrity-signing.key，stdout 打印公钥 Base64
ThirdParty\Kaleidoscope\Tools\IntegritySigner\bin\Release\IntegritySigner.exe keygen `
    "$PWD\tools\IntegrityKey\integrity-signing.key" | Out-File -Encoding ASCII tools\IntegrityKey\integrity-pubkey.txt
```

⚠ 已有 `integrity-pubkey.txt` 且 native/托管已内置旧公钥时，重新生成密钥对会让**已发布版本无法通过新清单校验**
（必须同时重新发布 native/客户端），不要随意重生成；备份私钥文件即可。换钥时必须同步三处：① `tools\IntegrityKey\integrity-pubkey.txt`；
② 重新构建注入新公钥的 native（`build-release.ps1` 自动传 `-IntegrityPubKeyB64`）；③ 更新
`ThirdParty\Kaleidoscope\Kaleidoscope\Security\IntegrityGuard.cs` 的 `PubKeyB64` 常量并重编译托管库（否则托管侧
`IntegrityGuard` 验签全部失败、Release 直接判未授权）。
生成后检查 `integrity-signing.key` 不被 git 跟踪（`git status --short` 不应出现）。
