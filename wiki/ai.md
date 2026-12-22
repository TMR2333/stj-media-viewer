# AI 分类

## 接入 OpenAI 兼容模型

设置页支持任意 OpenAI 兼容接口：

- BaseUrl
- 模型名
- API Key（使用 Windows DPAPI 加密保存）
- 最大图片尺寸等参数

支持 OpenAI、Azure OpenAI、Ollama、vLLM 或自建网关。填好后点「测试连接」，会返回延迟、模型回显或错误原因。

![设置页](assets/final-settings.png)

## 批量分类队列

![AI 队列](assets/final-aiqueue.png)

AI 队列可以：

- 选择要分类的素材范围
- 调整并发度和重试策略
- 查看进度、耗时与成功率
- 一键把结果写回索引和 XMP

没有 API Key 时，可以用仓库内的 `tools/MockAiServer` 验证全链路：

```text
BaseUrl: http://127.0.0.1:8787/v1
```

## 单条分类

在检视面板选中素材后，可以点「AI 分类此条」只处理当前素材。

## AI 整理建议

![AI 整理](assets/final-ai-organize.png)

AI 可以辅助判断主题、影调、Log 等分类，但不会覆盖已有的人工分类结果。

## 常见问题

- **连接失败**：先检查 BaseUrl 是否包含 `/v1`，以及本机网络是否能访问该地址
- **返回格式不是 JSON**：应用会按 json_schema → json_object → 纯文本解析逐级回退
- **模型不支持图片**：请换用支持视觉输入的模型
- **结果不准**：可以在提示词或设置中调整分类定义，也可以手工修正后重新写入 XMP

更多问题见 [常见问题](faq.md)。
