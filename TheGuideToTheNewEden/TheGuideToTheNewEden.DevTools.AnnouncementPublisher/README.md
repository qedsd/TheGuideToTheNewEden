# 公告发布工具（DevTools）

启动公告文件 `announcements.json` 的 WPF 生成器，支持多条公告、多语言文字/图片、外链、版本范围、有效期和弹出频率。

## 运行

```powershell
dotnet run --project .\TheGuideToTheNewEden\TheGuideToTheNewEden.DevTools.AnnouncementPublisher\TheGuideToTheNewEden.DevTools.AnnouncementPublisher.csproj
```

或在 Visual Studio 里把 `TheGuideToTheNewEden.DevTools.AnnouncementPublisher` 设为启动项目。

默认输出到仓库根目录的 `announcements.json`，输出路径可修改。

## 界面

- **公告列表**：新增 / 复制 / 删除 / 上移 / 下移；上移下移也用于同优先级公告的展示顺序。
- **基本信息**：ID、修订号、优先级、启用开关、允许用户勾选不再显示。
  - ID 必须唯一；修改同一条公告的内容时递增修订号，可让此前关闭过的公告重新生效。
- **语言内容**：语言代码是任意字符串，与软件当前语言字符串匹配（例如 `zh-CN`、`en-US`）。可为同一条公告添加多种语言；没有匹配时依次回退 `en-US`、`zh-CN`。后续软件新增语言时只需在公告里增加对应语言代码。
- **标签 / 标题 / 正文 / 图片 / 外链按钮文字**：属于当前选中的语言内容。
  - 正文每行一段。
  - 图片填写完整的 `http/https` 地址；图片放在同一 Gitee 仓库时，清单里保存完整 URL。
  - **主题图片**：`imageLight` / `imageDark` 分别用于浅色/深色主题；未填写时回退到通用 `image`。
  - **多链接回退**：每个图片字段都可以填写多个 URL（每行一个），按顺序尝试，加载失败自动尝试下一个；某个主题的图片全部失败后再尝试通用图片列表。
  - **图片比例**：图片区域固定为 `16:9`（标准宽度下约 `516×290`），建议海报按 `16:9` 制作。
  - **显示方式**：`cover` 裁切铺满（默认，不留空边）；`contain` 完整显示并在比例不一致时留白。
- **外链按钮**：按钮文字 + 完整链接；链接留空则是纯通知型公告。
- **生效版本**：精确版本、大版本、之后版本、之前版本；多个条件取交集。
  - 只匹配文件版本号（例如 `4.0.0.0`），不比较 `beta.1` 等预发布后缀。
  - “之后/之前”默认不包含边界，勾选对应复选框后包含。
- **有效期**：勾选后可设置截止日期和截止时刻；超过截止时间后不再展示，无论剩余次数多少。不设置表示长期有效。
- **弹出频率**：最多展示 N 次（N=1 即只展示一次）、每 N 次启动展示一次。
- **不再显示选项**：默认不显示。勾选“允许勾选不再显示此公告”后，弹窗底部会出现复选框；用户勾选并关闭后，即使次数与截止时间均未到，下一次也不再展示。
- **效果预览**：点击“效果预览”按当前公告字段打开客户端同款弹窗预览；勾选“深色预览”可按深色主题检查图片与外观。
- **发布时间**：弹窗在正文末尾显示公告清单的 `updatedAt`（发布时间 / 更新时间），格式为 `yyyy-MM-dd HH:mm`。

## 输出结构

```json
{
  "schema": 1,
  "updatedAt": "2026-12-16T18:00:00+08:00",
  "items": [
    {
      "id": "release-4-0",
      "revision": 1,
      "enabled": true,
      "priority": 0,
      "languages": {
        "zh-CN": {
          "tag": "版本公告",
          "title": "公告标题",
          "body": ["第一段", "第二段"],
          "image": ["https://gitee.com/.../banner.png"],
          "imageLight": ["https://gitee.com/.../banner-light.png"],
          "imageDark": ["https://gitee.com/.../banner-dark.png"],
          "linkText": "查看详情"
        },
        "en-US": {
          "tag": "Release",
          "title": "Announcement title",
          "body": ["First paragraph", "Second paragraph"],
          "image": ["https://gitee.com/.../banner-en.png"]
        }
      },
      "imageFit": "cover",
      "linkUrl": "https://...",
      "allowDontShowAgain": true,
      "expiresAt": "2026-12-31T23:59:59+08:00",
      "version": { "major": 4 },
      "frequency": { "mode": "maxShows", "count": 1 }
    }
  ]
}
```

生成前会做基础校验：ID 唯一、语言代码非空且不重复、ID/修订号/优先级/版本格式、图片与外链 URL、每种启用语言至少有标题/正文/图片之一、外链按钮与链接配套、截止时间格式、频率次数等。

参数会保存到：

```text
%LocalAppData%\TheGuideToTheNewEden\DevTools\announcement-publisher.json
```
