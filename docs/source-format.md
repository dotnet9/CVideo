# 源清单格式

包场不内置任何站点或直播源。应用只定义这一份清单格式:按格式写一个 JSON 文件,在应用里导入。
可以直接照着改的样板是 [source-format.example.json](source-format.example.json)——
单元测试保证这份样板随时能原样导入(`SourcesFormatTests`)。

## 在哪里导入

- **网络资源 → 清单导入**:收 CMS 接口源(进网络资源)和网页源(进网络影院)。
- **电视 → 清单导入**:收直播列表(逐条下载 M3U 后入库)。

两处认的是同一种文件,条目各归各位;轮不到当前页面的条目会在状态行提示去哪个页面导入。
同一份清单重复导入不会翻倍:地址相同的条目算「已在库中」,不会被再建一份。

## 文件结构

```json
{
  "format": "cvideo.sources",
  "version": 1,
  "scope": "networkCinema",
  "exportedAt": "2026-01-01T00:00:00Z",
  "items": []
}
```

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `format` | 是 | 规范值 `cvideo.sources`。兼容其他应用的导出:以 `.sources` 结尾就认;否则整个文件按「不是资源清单」拒绝 |
| `items` | 是 | 条目数组;不是对象的元素直接跳过 |
| `version` | 否 | 目前只有 `1`,缺省按 1;遇到更大的版本号仍按 1 解析 |
| `scope` | 否 | 仅提示:`catalogResource` / `networkCinema` / `television`。导入逐条分类,不看它 |
| `exportedAt` | 否 | 导出时间,仅信息 |

## 条目字段

| 字段 | 用于 | 说明 |
| --- | --- | --- |
| `kind` | 全部 | 站点类型,决定条目去哪,见下一节 |
| `name` | 全部 | 显示名。缺省时用页面给的通用名,再没有就用地址 |
| `baseURL` | 影视源 | 站点地址。CMS 写接口地址或站点根;网页源写站点根 |
| `apiBase` | CMS 接口源 | 接口地址,写了就以它为准(适合站点根和接口不在同一台机器上的站) |
| `userAgent` / `referer` | 网页源 | 请求头。缺省用适配器的通用值(referer = 站点根 + `/`) |
| `urlString` | 电视源 | M3U 播放列表地址(HTTP) |
| `epgURLString` | 电视源 | XMLTV 节目单地址。只在 M3U 自己没声明 `url-tvg` 时生效 |
| `region` | — | 保留字段,导入时不使用 |

没列出的字段一律忽略(其他应用的清单里常见的 `id`、`categories`、`configURL`、`isEnabled`、
`createdAt` 等),留着不影响导入。

## kind 与去向

| kind | 去向 | 必须给 |
| --- | --- | --- |
| `maccms` 或 `cms` | 网络资源(苹果 CMS V10 JSON 接口) | `baseURL` |
| `fofo` / `ikanpp` / `iyf` | 网络影院(网页源) | `baseURL` |
| `iptv`,或任何带 `urlString` 的条目 | 电视 | `urlString` |
| 其他 | 跳过,状态行计数 | — |

网页源支持哪些 kind 以代码里的注册表为准(`WebCatalogProviders.SupportedKinds`),新增适配器后这张表自动跟上;
CMS 类的 kind 不会被当成网页源。

判定顺序,命中即停:

1. 有 `urlString`,不是 CMS 源,且满足任一:带 `epgURLString`、地址含 `.m3u`、`kind` 含 `iptv` → 电视源
2. `kind` 含 `maccms` 或 `cms` → CMS 接口源
3. `kind` 是注册表里的网页源 kind → 网页源
4. `baseURL` 含 `api.php` → CMS 接口源
5. 其余跳过

认得出 kind 但没给地址的条目按跳过处理。

CMS 接口地址这样定:`apiBase` → `baseURL`(本身含 `api.php` 时原样用)→ `baseURL` + `/api.php/provide/vod/`。

## 写清单时的几点

- 站点地址会变。地址变了就改清单再导一次:新地址作为新源加入,旧地址不会自动删除,需要在应用里手动删。
- 电视条目导入时要从网络下载 M3U;单条失败只计数,不影响其余条目。
- 应用里的「清单导出」产出的也是这种文件,可以当作自己清单的起点。

## 在线体检(可选)

清单也是在线体检的被测对象:设环境变量 `CVIDEO_SOURCES_MANIFEST` 指向清单文件后运行

```sh
dotnet test src/CVideo.Content.Tests --filter WebCatalogLiveSourceTests
```

会真实访问清单里的每个源,走「分类 → 列表 → 详情分集」(电视源则下载并解析 M3U)。不设该变量时用例自动跳过。
