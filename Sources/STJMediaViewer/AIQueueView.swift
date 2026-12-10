import STJCore
import SwiftUI

/// AI 打标队列面板：列出每批素材的状态、进度与错误，可暂停/继续/重试/清空。
struct AIQueueView: View {
    @EnvironmentObject private var model: LibraryModel
    @Environment(\.dismiss) private var dismiss

    private var waitingCount: Int { model.aiQueue.filter { $0.status == .waiting }.count }
    private var failedCount: Int { model.aiQueue.filter { $0.status == .failed }.count }

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            if model.aiQueue.isEmpty {
                ContentUnavailableView {
                    Label("队列是空的", systemImage: "tray")
                } description: {
                    Text("在素材上执行「AI 打标所选…」（⌥⌘A）后，任务会排在这里，按顺序依次执行。")
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                ScrollView {
                    LazyVStack(spacing: 8) {
                        ForEach(model.aiQueue) { item in
                            row(item)
                        }
                    }
                    .padding(14)
                }
            }
            Divider()
            footer
        }
        .frame(width: 560, height: 480)
        .background(.regularMaterial)
    }

    private var header: some View {
        HStack(spacing: 10) {
            Image(systemName: "sparkles")
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(.tint)
            Text("AI 队列")
                .font(.system(size: 14, weight: .semibold))
            Spacer()
            Text(summary)
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
            if model.isAITagging {
                ProgressView()
                    .controlSize(.small)
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
    }

    private var summary: String {
        var parts: [String] = []
        if waitingCount > 0 { parts.append("等待 \(waitingCount)") }
        if failedCount > 0 { parts.append("失败 \(failedCount)") }
        if let progress = model.aiTagProgress {
            parts.append("当前 \(progress.done)/\(progress.total)")
        }
        if model.isAIQueuePaused { parts.append("已暂停") }
        return parts.isEmpty ? "空闲" : parts.joined(separator: " · ")
    }

    private func row(_ item: LibraryModel.AIQueueItem) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 8) {
                Image(systemName: item.status.symbol)
                    .foregroundStyle(color(for: item.status))
                    .font(.system(size: 12, weight: .semibold))
                    .rotationEffect(item.status == .running ? .degrees(model.isAIQueuePaused ? 0 : 0) : .zero)
                Text(item.title)
                    .font(.system(size: 12, weight: .medium))
                    .lineLimit(1)
                Spacer()
                Text(item.status.rawValue)
                    .font(.system(size: 11, weight: .medium))
                    .foregroundStyle(color(for: item.status))
                if item.total > 1 {
                    Text("\(item.done)/\(item.total)")
                        .font(.system(size: 11, weight: .regular).monospacedDigit())
                        .foregroundStyle(.secondary)
                }
            }
            if item.total > 1 {
                ProgressView(value: Double(item.done), total: Double(max(item.total, 1)))
                    .progressViewStyle(.linear)
                    .tint(color(for: item.status))
            }
            if let error = item.error, !error.isEmpty {
                Text(error)
                    .font(.system(size: 10.5))
                    .foregroundStyle(.orange)
                    .lineLimit(2)
                    .textSelection(.enabled)
            }
            if let finishedAt = item.finishedAt {
                Text("完成于 " + Self.timeText.string(from: finishedAt))
                    .font(.system(size: 10))
                    .foregroundStyle(.tertiary)
            }
        }
        .padding(10)
        .background {
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(Color.primary.opacity(0.04))
        }
        .overlay {
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.06), lineWidth: 1)
        }
    }

    private func color(for status: LibraryModel.AIQueueItem.Status) -> Color {
        switch status {
        case .waiting: return .secondary
        case .running: return .accentColor
        case .failed: return .orange
        case .done: return .green
        case .cancelled: return .secondary
        }
    }

    private var footer: some View {
        HStack(spacing: 10) {
            Button(model.isAIQueuePaused ? "继续" : "暂停") {
                model.toggleAIQueuePause()
            }
            .disabled(waitingCount == 0)

            Button("重试失败") { model.retryFailedAIQueue() }
                .disabled(failedCount == 0)

            Button("清空已结束") { model.clearFinishedAIQueue() }
                .disabled(!model.aiQueue.contains { $0.status.isFinished })

            if model.isAITagging {
                Button("取消全部", role: .destructive) { model.cancelAIQueue() }
            }

            Spacer()

            Button("关闭") { dismiss() }
                .keyboardShortcut(.cancelAction)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
    }

    private static let timeText: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm:ss"
        return formatter
    }()
}