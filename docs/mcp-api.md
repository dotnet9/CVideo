# 包场 CVideo MCP 服务接口

包场内置 MCP(Model Context Protocol)服务端,把影视助手工具开放给本机 AI 客户端
(Claude Desktop、Cursor 等)。与 Vex 同构:进程内 Kestrel 承载官方 SDK
(`ModelContextProtocol.AspNetCore` 2.4.0)的 **Streamable HTTP** 传输,
Bearer 令牌鉴权,只监听本机回环地址。

## 开关与配置

设置页 →「MCP 服务(Model Context Protocol)」卡片:

| 项 | 说明 | 默认 |
| --- | --- | --- |
| 启用 | 开关;保存后即(重)启服务 | 关 |
| 端口 | 1024–65535 | 17910 |
| 令牌 | 64 位 hex;「重新生成令牌」换新 | 首次启动自动生成 |
| 写操作弹窗确认 | 收藏/删除/播放等写操作先弹窗问用户 | 开 |

配置持久化在 `%LOCALAPPDATA%\CVideo\settings.cvideo.json` 的
`McpEnabled / McpPort / McpToken / McpRequireConfirmation` 字段。

## 端点

```
http://127.0.0.1:<端口>/mcp/
```

- 传输:MCP Streamable HTTP(Stateful 会话,服务端分配 `Mcp-Session-Id`)
- 鉴权:`Authorization: Bearer <令牌>`;缺令牌/错令牌回 401
- 协议:POST 必须带双 `Accept: application/json` 与 `text/event-stream`,缺者 406(规范行为)
- 握手后 `serverInfo.name = "cvideo"`

## 客户端配置

### HTTP 直连(Claude Desktop / Cursor)

```json
{
  "mcpServers": {
    "cvideo": {
      "url": "http://127.0.0.1:17910/mcp/",
      "headers": { "Authorization": "Bearer <你的令牌>" }
    }
  }
}
```

### stdio 桥(只讲 stdio 的客户端)

应用输出目录带 `Vendor/mcp/mcp_stdio_bridge.py`,把 JSON-RPC stdio 行协议桥到本机 HTTP:

```json
{
  "mcpServers": {
    "cvideo": {
      "command": "python",
      "args": ["<应用目录>/Vendor/mcp/mcp_stdio_bridge.py"],
      "env": { "CVIDEO_MCP_TOKEN": "<你的令牌>" }
    }
  }
}
```

设置页的「复制 HTTP 配置 / 复制 stdio 配置」直接生成以上片段;「测试连接」发一次
真实 initialize 验证 200/401/406。

## 工具(75 件)

助手目录 `AiToolCatalog` 的 **73 件工具**原样暴露(名字、描述、JSON Schema 与 AI 助手
一致):照片搜索/列表/收藏/关键词/相簿、影院、电视、网络资源、网盘等五大模块,
分 Read / Write 两类。另加两件管理工具:

| 工具 | 说明 |
| --- | --- |
| `cvideo_get_app_status` | 库路径、是否打开、工具数、确认策略 |
| `cvideo_get_operation_audit` | 回查最近 MCP 操作审计(默认 20 条,limit 1–100) |

业务工具要求 CVideo 已打开图库,否则回错误「图库未打开」。旧式点分名
(`cvideo.get.app.status`)自动归一为下划线。

## 资源

| URI | 说明 |
| --- | --- |
| `cvideo://library/status` | 库状态 JSON(路径/开关/工具数) |

## 安全模型

1. **只许回环**:host 白名单 127.0.0.1 / localhost / ::1,图库数据不出机;
2. **Bearer 令牌**:32 字节随机 hex,路由前中间件校验;
3. **写操作确认**:Write 类工具在「弹窗确认」开启时先弹窗(允许/拒绝,
   可按工具「本次运行不再询问」;保存设置即重置记忆);
4. **全量审计**:每次调用(含拒绝与失败)写入 `%LOCALAPPDATA%\CVideo\mcp-audit.jsonl`
   (超 1MB 轮转 `.1.jsonl`),内存环留最近 100 条,`cvideo_get_operation_audit` 可回查。

## 状态机

`Stopped`(开关关) / `Running · http://…`(监听中) / `Faulted`(令牌缺失 /
端口被占用 / host 非回环),设置页状态行实时显示。

## 测试

`tests/CVideo.Checks` 的 `RunMcpChecks` 覆盖:令牌/客户端配置生成、审计环与 JSONL、
分发器(图库未开/只读直通/确认拒绝/点分名归一)、真 Kestrel 端到端
(initialize/tools 列表与调用/resources 读写/401/406/停用)。UI 快照见
`tests/CVideo.Snaps`(settings 两尺寸 + 暗色、确认弹窗)。
