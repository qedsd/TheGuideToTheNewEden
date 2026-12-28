# 角色资产 · WPF 界面设计

## ESI 能提供什么

可以列出当前服务器上各个已授权角色的个人资产，按物品统计和搜索，并在父记录完整时定位到具体箱子或舰船舱位。资产接口有缓存，玩家建筑还受访问权限限制，因此需要在界面中明确区分「最后同步时间」「位置未解析」和「角色未同步」。

已核对[国际服 OpenAPI（2026-11-19 兼容日期）](https://esi.evetech.net/meta/openapi.json?compatibility_date=2026-11-19) 与[国服 Swagger](https://ali-esi.evepc.163.com/latest/swagger.json) 的公开定义。下表省略服务器、版本前缀和路径末尾的斜杠。设计使用模拟数据，未访问用户的角色令牌。

| 需要回答的问题 | 数据来源 | 处理方式 |
| --- | --- | --- |
| 谁持有、是什么、有多少 | [GET /characters/{character_id}/assets](https://developers.eveonline.com/api-explorer#/operations/GetCharactersCharacterIdAssets) | 每个角色单独授权 `esi-assets.read_assets.v1`。归属来自请求角色。逐页保留 `item_id`、`type_id`、`quantity`、`location_id`、`location_type`、`location_flag`、`is_singleton` 和可选的 `is_blueprint_copy`。 |
| 在哪条船、哪个箱子、哪个舱位 | [资产层级说明](https://docs.esi.evetech.net/docs/asset_location_id.html) 和 [POST …/assets/names](https://developers.eveonline.com/api-explorer#/operations/PostCharactersCharacterIdAssetsNames) | 同一角色所有页取齐后，沿子物品的 `location_id` 逐级匹配父物品的 `item_id`。每一层的 `location_flag` 可表示机库、货柜舱、无人机舱、装配槽等。对能自定义名称的舰船、箱子按实例 ID 去重，每批最多 1,000 个。缺名字时显示类型与实例 ID。 |
| 哪个星域、星系、NPC 空间站 | [本地 SDE](https://developers.eveonline.com/docs/services/static-data/) | 用项目的 `stations.SolarSystemID` 和 `mapSolarSystems.RegionID` 关联星系和星域。用 `types` 及本地化库查物品中英文名。国际服[新版静态数据说明](https://developers.eveonline.com/blog/the-sde-over-http-static-data-dynamically)也建议走 SDE。 |
| 哪座玩家建筑 | [GET /universe/structures/{structure_id}](https://developers.eveonline.com/api-explorer#/operations/GetUniverseStructuresStructureId) | 需要 `esi-universe.read_structures.v1` 及建筑访问权限。成功时返回名称和星系 ID，无权访问时保留位置 ID 及已知路径，仍计入数量。未知的大整数也可能是物品 ID，不能直接认定为建筑。 |

**会影响统计的边界**

- 「全部」表示当前服务器、所选角色的 ESI 个人资产清单。不合并现有手工库存、军团资产、挂单、合同或工业任务的数量。位置不明的资产照常计数，未授权或拉取失败的角色不能视为持有量为零。
- [分页与缓存](https://developers.eveonline.com/docs/services/esi/pagination/x-pages/)按角色处理。读取 `X-Pages`，按 `item_id` 去重，检查各页 `Last-Modified` 是否一致。缺页或跨缓存周期时保留上一份完整结果并标为过期，没有完整结果时明确标记未计入。不同角色之间没有同一时点的原子快照。
- 两服公开规范中清单缓存均为 3,600 秒，实际按[响应缓存头](https://developers.eveonline.com/docs/services/esi/best-practices/)决定下一次查询时间。位置、名字可分批补充，搜索及切换视图无需重拉清单。
- 资产安全单列。遇到缺失父记录或循环时停止回溯，保留已知路径。太空中当前驾驶的船可能只返回子物品，可选用同一角色的 `/ship` 和 `/location` 按舰船 ID 补充位置并标明时间，避免重复计数。[POST …/assets/locations](https://developers.eveonline.com/api-explorer#/operations/PostCharactersCharacterIdAssetsLocations) 返回坐标，站内通常为零，无法据此推断箱子或机库。

## 两个入口，共用一个资产视图

打开 [交互设计稿](index.html)，在左侧「角色」和「工业 → 资产」之间切换。右上角可切换深浅主题。搜索可用“三钛合金”、Tritanium 或 34。角色、持有量和市场订单均为模拟数据。示例头像与物品图标来自 [EVE Image Server](https://developers.eveonline.com/docs/services/image-server/)，导航沿用项目品牌资源。

| 场景 | 设计 |
| --- | --- |
| [工业 → 资产](industry.png) | 与「库存」并列。角色选择框支持按姓名搜索、跨页勾选、全选、清空，点击「应用」后更新数据。 |
| [搜索物品](search.png) | 物品名称、英文名、自定义名或类型 ID 与角色、位置和类别筛选取交集。只匹配一种物品时顶部直接给出数量、估值。 |
| [按物品汇总](summary.png) | 每种类型显示一行，列出合计数量、卖单价、估值、原始记录数、持有角色与站点数。多角色用头像和剩余人数表示。 |
| [同类资产明细弹窗](records.png) | 点击汇总行，独立窗口逐条列出所选角色在全部位置的同类型记录，并显示角色分布。如主表应用了位置或自定义名筛选，可切换到「仅当前筛选」。 |
| [存放位置弹窗](location.png) | 点击主表明细行任意位置，或点击同类明细弹窗中的任一条记录。按层级显示完整路径和关键实例 ID，支持复制路径。多角色模式可点弹窗内的角色名打开该角色资产。 |
| [角色详情 → 资产](character.png) | 固定当前角色，主表与两个弹窗均隐藏角色归属与分布。窄窗口合并显示数量和估值，位置列保留星域和舱位。 |

### 分页和快照

- ESI 的分页负责获取完整快照。界面分页在本地完成。先按角色获取全量明细并构建父子索引，再统一筛选、按类型合计、取价、排序，最后切分显示页。父容器和内容物可在不同页。排序相同时用稳定的实例键或类型 ID 确定顺序。
- 角色选择、主表、同类记录弹窗分别维护页码。主表和同类弹窗可选每页 10、20、50、100 条，支持输入页码并回车跳转。修改筛选、排序或每页条数回到第一页。切换页码只替换显示的数据，不重新访问 ESI 或估价。
- 多层窗口可按 Esc 逐层返回，保留原列表的筛选、排序、页码和滚动位置。角色详情始终限定当前角色，即使弹窗选择「全部位置」也不会显示其他角色。
- 示例共 24 个角色、1,232 条明细，按 20 条每页共 62 页。默认合计 24,402,346 件、21 种、3,282,094,265.82 ISK。搜索三钛合金得到 28 条、12,658,500 件，按 4.32 ISK 估值 54,684,720.00 ISK，含位置未解析的 496,000 件。

### 统计和卖单估值

顶部三项统计覆盖当前筛选结果的所有页。明细与汇总共用这份统计。总数量为各条 `quantity` 之和，类型数按 `type_id` 去重。容器和舰船只计自身数量，内容物各自计数。站点数按最外层位置 ID 去重，同站不同箱子分别列出。

以 [AppraisalService.cs](../../TheGuideToTheNewEden/TheGuideToTheNewEden.WPF/Services/Business/AppraisalService.cs) 的 `CalUnitPrice`、`CalOrderPrice` 和 `TotalSellPrice` 为准。按类型先合并数量，每种物品只算一次单价。单价乘卖出百分比后乘该类型的总量，再对各类型求和。明细行使用同一分组单价计算小计，显示两位小数，合计前保留原始精度。

| 卖单方式 | 单价计算 |
| --- | --- |
| 最低价 | 取指定市场最低一笔卖单单价。设计稿采用商业估价默认值，伏尔戈星域、100%。 |
| 前 5% 均价 | 按单价从低到高排列，取卖单条数的 5% 向下取整，至少一条，计算单价算术平均。 |
| 按量加权价 | 用该类型的跨页总数量，按卖单从低到高逐档取量，以实际能覆盖的数量加权求均价。 |
| 无可用卖单 | 沿用估价页的星域历史均价、统计天数和去极值规则。仍无报价的类型保留数量，估值计 0，单独提示。 |

点击统计区右侧可试算三种卖单方式和百分比。设计稿只演示伏尔戈的模拟行情，不读取或写入用户设置。实际接入时复用 [AppraisalSettingService.cs](../../TheGuideToTheNewEden/TheGuideToTheNewEden.WPF/Services/Business/AppraisalSettingService.cs) 的市场、卖单方式和百分比。如果原设置使用买单或纯历史价格，资产页默认采用卖单最低价，避免误用买单。建筑市场请求失败应明确提示，不能直接标作无报价。

## WPF 接入建议

以下路径相对 [WPF 项目](../../TheGuideToTheNewEden/TheGuideToTheNewEden.WPF/)。

1. 在 `Views/MainWindow.xaml` 的工业菜单增加资产入口，在 `Views/Pages/Characters/CharacterWorkspacePage.xaml.cs` 的 `BuildSubTabs` 追加同一资产视图的单角色宿主，沿用 `ICharacterSubPage.RefreshAsync`。两处共享数据，搜索、排序、展开状态按页面独立保存。
2. `Services/Industry/CharacterIndustryDataService.cs` 的 `GetAssetQuantitiesAsync` 已分页取数，但只留下类型合计。提取按服务器和角色缓存的完整明细服务，再让原数量接口从快照投影，避免两处重复请求。现有导入仓库的逻辑保持独立。
3. `Services/Characters/CharacterStructureService.cs` 的 `IsStructureLocation` 不能直接作为资产树根判断。角色资产的 `location_type` 只有 `station / solar_system / item / other`，没有 `structure`。先找父物品，再识别已知静态位置、特殊位置和建筑候选，复用 `Services/StructureService.cs` 的缓存和星系查询。
4. `Resources/Configs/ESIScopes.txt` 已包含相关权限。仍应检查每个已授权角色的实际 scope。缺资产权限时提示重新授权，缺建筑权限时只影响位置解析。大列表按页绑定到可虚拟化的 DataGrid，路径在弹窗中按需解析。
5. 从商业估价服务抽出接受类型 ID 和数量的公共计算入口。资产无需重新拼接物品名称和解析文本。复用行情缓存及批量查询，限制并发并支持取消。切换筛选时复用已有行情，按新数量重算。价格未取齐时显示进度或标为部分估值，旧请求不得覆盖新筛选结果。
