# 更新发布工具（DevTools）

`make-update-package.ps1` 的 WPF 前端：不用记命令行参数，`notes` 可以直接多行编辑。

## 运行

```powershell
dotnet run --project .\TheGuideToTheNewEden\TheGuideToTheNewEden.DevTools.UpdatePublisher\TheGuideToTheNewEden.DevTools.UpdatePublisher.csproj
```

或在 Visual Studio 里把 `TheGuideToTheNewEden.DevTools.UpdatePublisher` 设为启动项目。

工具会从自身所在目录向上查找 `tools\packaging\make-update-package.ps1`；找不到时窗口顶部会提示。

## 界面

- **版本**：留空 = 读取 csproj 的 `VersionPrefix` / `VersionSuffix`；
- **Tag**：留空 = `v版本号`；
- **输出目录**：留空 = `<仓库根>\update-package`；
- **分片大小**：默认 90 MB（Gitee 单附件上限 100 MB）；
- **Gitee 地址前缀**：留空 = `https://gitee.com/<Gitee 仓库>/releases/download/<Tag>`；
- **更新内容 notes**：多行文本，生成时写入 `update.json` 的 `notes`；
- **指定 exe**：填写后自动跳过编译；
- **ESI 应用凭据**：Client ID / Callback URL / Client Secret。只保存在本机配置里，发布时自动编译进 exe，**不用再改 `EsiLicenseRelease.cs`**。三项必须同时填写；全部留空则本次不内置（运行时回退 `Configs\ESILicense.txt`）；
- 按钮：
  - 一键发布并生成：`dotnet publish` + 完整 exe + Gitee 分片 + `update.json`；
  - 仅生成：跳过编译，直接用已有 exe；
  - 停止：结束整个脚本进程树；
  - 打开发布目录 / 打开 update.json。

参数会保存到：

```
%LocalAppData%\TheGuideToTheNewEden\DevTools\update-publisher.json
```

ESI 凭据也保存在同一个 JSON 里（`EsiClientId` / `EsiCallback` / `EsiClientSecret`，明文）。它是本机开发配置：
不要提交到仓库或发给别人；发布后的 exe 也能被提取出这三项，这是客户端内置凭据的固有限制。

## 说明

- notes 通过临时 `.md`（UTF-8 无 BOM）传给脚本的 `-NotesFile`，因此可以正常换行，不受命令行引号限制。
- 脚本输出以 UTF-8 实时显示在下方日志区。
- ESI 凭据的传递链路：更新发布工具把三项写入临时三行文件 → 脚本 `-EsiLicenseFile` → 进程环境变量（Base64）→ WPF 工程的 `GenerateEsiLicenseRelease` 目标生成 `obj\...\EsiLicenseRelease.g.cs` → 编译进本次 exe。源码和命令行里都没有真实凭据。
- 只有真正执行 `dotnet publish` 时才会注入凭据；**仅生成**、**指定 exe**、`-SkipPublish` 都不会重新编译，因此不会修改已有 exe（工具会给出提示）。
- 不经过界面手动发布时，可用 `make-update-package.ps1 -EsiLicenseFile <三行 UTF-8 文件>`，文件顺序为 ClientId / Callback / ClientSecret。
- 本工具不替代发布：生成后的 exe/分片/`update.json` 仍需按文档上传到 GitHub / Gitee。
