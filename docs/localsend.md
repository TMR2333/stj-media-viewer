# 局域网互传（LocalSend 兼容）

macOS 版内置「局域网互传」：与手机、平板、其他电脑上的 [LocalSend](https://localsend.org) 应用互通，可互发素材，
接收到的文件可以自动并入当前素材库，或放进临时素材库先预览、再决定去留。

> 只按 [LocalSend Protocol v2.2 文档](https://github.com/localsend/protocol) 独立实现，没有复制 LocalSend 源码。
> LocalSend 是 Tien Nam Do 的项目，名称与标志归其作者所有；本应用与 LocalSend 官方无隶属关系。

## 用法

- 菜单「文件 → 局域网互传…」（⌃⌘L），或顶部工具栏「+ → 局域网导入…」
- 「发送」页列出同一 Wi-Fi 下正在运行的 LocalSend 设备；选中设备后发送当前选中的素材
  - 自动带上素材旁的同名 `.xmp` 附属文件；RAW+JPG 配对时连同 `.jpg` 一起发送
- 「设置」页：设备名称、端口（默认 53317）、是否使用 HTTPS、启动时自动接收、自动接收、接收后放入（当前素材库 / 临时素材库）、PIN 码
- 对方发来文件时，若没开「自动接收」，会弹出确认浮窗：选择接收去向 →「接收」或「拒绝」（60 秒无操作视为拒绝）
- 接收目录：当前素材库 `<当前目录>/局域网导入/<设备名>-<时间>/`；临时素材库则新建「局域网 · <设备名>」临时库

## 协议实现范围

| 能力 | 路由 | 说明 |
| --- | --- | --- |
| 发现（发送方） | 组播 UDP `224.0.0.167:53317` + `POST /api/localsend/v2/register` | 双方互发 announce/register，5 秒刷新一次，60 秒未见即从列表移除 |
| 接收准备 | `POST /api/localsend/v2/prepare-upload` | 支持 PIN（`?pin=`），返回 sessionId + 每个文件的 token；拒绝/超时返回 403 |
| 接收文件 | `POST /api/localsend/v2/upload?sessionId&fileId&token` | 校验 token 与 sha256（不一致返回 422），落盘到暂存目录，全部完成后入库 |
| 取消 | `POST /api/localsend/v2/cancel?sessionId` | 清理暂存文件 |
| 设备信息 | `GET /api/localsend/v2/info` | 调试用 |
| 发送（发送方） | prepare-upload / upload / cancel | 复用同一套协议，把本地文件 POST 给对方 |

未实现：反向下载 API（用浏览器打开发送方 URL 下载，第 5 节）——本应用只做「应用对应用」的互传。

## 安全与合规说明

- **协议与代码许可**：LocalSend 项目（`localsend/localsend`）与协议文档仓库均采用 **Apache License 2.0**。
  本项目仅依据协议文档实现客户端/服务端，属于独立实现（未包含或修改 LocalSend 源码），
  因此不产生 GPL 类传染义务；协议属于公开规范，不构成专利/版权障碍。
- **名称与商标**：UI 中的「LocalSend」仅用于说明互操作对象；不冒用其图标、不暗示官方背书。若后续在应用商店宣传，
  建议写成「兼容 LocalSend」。
- **传输加密**：LocalSend 协议在 HTTPS 模式下用自签证书 + 指纹比对（SHA-256 of certificate）防中间人；本应用
  首次开启 HTTPS 时 macOS 可能询问是否允许使用本机生成的私钥，选择「允许」；随后需与对方核对指纹。
  默认使用 HTTP（局域网明文）以降低门槛，公用网络建议开启 HTTPS 或改用 PIN。
- **PIN 码**：4–6 位数字，作为 `?pin=` 查询参数，协议本身为明文（HTTPS 下加密），仅用于防误接收，不是强口令。
- **端口**：默认 53317（协议默认值，可改）；该端口被其他 LocalSend 客户端占用时可在设置中更换。
- **接收目录**：只在用户选定的素材目录下创建「局域网导入」子目录，或在临时素材库目录下创建文件；
  不写入素材原目录以外的位置（临时库位于工作区 `Temporary/`）。