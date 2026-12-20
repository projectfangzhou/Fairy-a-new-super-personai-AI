# WebChat 协议

本机自建的对话服务：一个回环 WebSocket，连上就能和助手聊天，回复按模型输出流式到达。不需要任何外部账号——它用你自己配置的模型和密钥。

> **默认不启用，只能通过 `config.json` 开启，没有任何界面/API 入口。**
>
> 浏览器对话页（原来的 `/chat`）、控制中心里的 WebChat 卡片和 `/api/webchat` 系列接口
> （`GET /api/webchat`、`POST /api/webchat/start|stop`）都已移除。控制中心的「消息平台账号」
> 下拉来自 `/api/platforms`，里面不会出现「网页内嵌对话」；`/api/accounts` 也不会列出
> WebChat 账号，对 WebChat 账号 id 的检测、启用、停用、删除请求一律被拒绝。设置向导的
> 平台选择器和账号列表同样不含 WebChat。
>
> 要开启它，手动编辑应用 exe 同目录下的 `config.json`：
>
> 1. 在 `MessagingAccounts` 里加一条 WebChat 账号，并把 `Enabled` 设为 `true`。`Platform`
>    用的是枚举数值（`PlatformKind.WebChat = 16`）：
>
>    ```json
>    {
>      "WebChat": { "Port": 9881 },
>      "MessagingAccounts": [
>        {
>          "Id": "wc1",
>          "Platform": 16,
>          "DisplayName": "本机网页",
>          "Enabled": true
>        }
>      ]
>    }
>    ```
>
> 2. `WebChat.Port` 是希望它监听的回环端口（默认 9881）。
>
> 下次启动时，`WebChatLaunch.StartIfEnabled` 读到启用的 WebChat 账号才会打开端口；没有启用的
> 账号时端口保持关闭。应用之后保存配置时会把这条账号原样写回，不需要在界面上维护它；要关闭
> 或删除它，改 `config.json` 即可。
>
> 之所以不在界面上留入口：一个没有随产品发布的客户端、也不能从产品里打开的服务，摆在
> 下拉里只会让人以为「这里能聊天」，而实际上哪里都聊不了。宁可它安静地待在配置里。

- 地址：`ws://127.0.0.1:9881/`（端口可在 `config.json` 里改）
- 传输：WebSocket，**文本帧**，每帧一个 JSON 对象
- 鉴权：无。它只绑回环地址；能连上就意味着进程能访问本机，这与本机任何本地服务的信任模型一致

## 为什么要一个自定义协议

WebSocket 本身只给帧，不给语义。每帧放一个 JSON 对象，客户端不必在帧之上再造一层分帧约定：读到一帧就是一个完整消息，流式回复就是一串 `delta` 帧。

## 客户端 → 服务端

| type | 字段 | 说明 |
| --- | --- | --- |
| `message` | `text`（必填，去首尾空格后非空，≤ 4000 字符） | 一次对话回合。服务端回若干 `delta`，最后以 `done` 结束，或回一帧 `error` |
| `ping` | — | 存活检查，立刻回 `pong`，不碰模型 |
| `reset` | — | 清空**本连接**的历史，回一帧 `reset` 确认 |

任何其他情况都不是静默失败：未知 `type` 回 `error`，空文本、超长文本、非法 JSON、非对象 JSON 一律回 `error` 并说明原因。

```json
{"type":"message","text":"用一句话解释什么是 WebSocket"}
```

## 服务端 → 客户端

| type | 字段 | 说明 |
| --- | --- | --- |
| `welcome` | `protocol`（当前 1）、`maxPromptChars` | 连接建立后的第一帧，客户端据此判断版本 |
| `delta` | `text` | 回复的一个片段，可能只有一两个字 |
| `done` | `chars` | 本回合结束，附带整段回复的字符数 |
| `pong` | — | `ping` 的应答 |
| `reset` | — | `reset` 的确认 |
| `error` | `message` | 可读的原因；模型故障时只给异常类型名，不带请求 URL 或密钥 |

## 会话语义

- **历史按连接隔离**：每个连接维护自己的最近 20 条消息（10 轮），两个客户端互相看不见。
- **回合有序**：同一连接上的消息按顺序处理，上一条答完才处理下一条。
- **断线即遗忘**：历史只存在内存里，断开连接就没了；想保留请自己在客户端存。
- **reset 只清自己**，不影响其他连接。

## 一份最小客户端

```js
const socket = new WebSocket('ws://127.0.0.1:9881/');
let reply = '';

socket.onmessage = (event) => {
  const frame = JSON.parse(event.data);
  if (frame.type === 'delta') reply += frame.text;
  if (frame.type === 'done') console.log('完整回复：', reply, `(${frame.chars} 字)`);
  if (frame.type === 'error') console.error('失败：', frame.message);
};

socket.onopen = () => socket.send(JSON.stringify({ type: 'message', text: '你好' }));
```

这里没有随产品发布的客户端页面可以照着抄——上面的片段就是全部约定。要自己写一个，按它来即可。

要在自己机器上真正跑一遍（而不只是读文档）：

```
dotnet run --project PC/Tools/WebChatHarness -- 9882 8901 gemma2:2b
```

它会按给出的端口起 WebChat 服务（`ws://127.0.0.1:<端口>/`，用上面的最小客户端或自己的客户端连）和独立的控制中心仪表盘（里面没有网页对话卡片，也不再有 `/api/webchat*` 或 `/chat`），打印控制令牌，然后等你 Ctrl+C。第三个参数可选，给了就把这份 harness 自己的配置指向本机 Ollama 模型（写的是 harness 自己 exe 旁的 config.json，不碰应用的配置）。不带参数执行 `--check` 则只打印本机实况：守护进程是否在跑、能读到哪些模型、当前配置用的是哪个。

## 边界与已知取舍

- **不支持**：二进制帧、分片（continuation）帧、压缩扩展、64 位长度帧。超过 64 KB 的帧直接拒绝，而不是截断后当成正常消息。
- **没有心跳超时**：服务端不会主动断开空闲连接。
- **不做 Origin 校验**：本地页面与脚本都要用，加校验只会误伤。真正的边界是回环绑定——局域网内其它机器连不上。
- **回复质量取决于模型**：这里的实现只负责把历史与提示词交给对话管线，不做额外的提示词加工。
