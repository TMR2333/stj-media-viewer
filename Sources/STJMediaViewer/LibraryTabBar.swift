import AppKit
import STJCore
import SwiftUI

/// 浏览器式标签条：一个窗口里切换多套筛选状态（同一目录也可以有多个标签）。
///
/// 交互：
/// - 单击切换；双击标签名称就地改名；悬停/激活时显示关闭按钮；
/// - 「+」新建标签页（沿用当前目录、清空筛选）；
/// - 右键：关闭标签页 / 关闭其他标签页 / 新建标签页；
/// - 键盘快捷键由 `AppCommands` 提供：⌘T、⇧⌘W、⌃Tab、⌘1…⌘9。
struct LibraryTabBar: View {
    @EnvironmentObject private var model: LibraryModel

    @State private var renamingTabID: String?
    @State private var draftTitle = ""
    @State private var hoveredTabID: String?
    @FocusState private var renameFocused: Bool

    var body: some View {
        HStack(spacing: 8) {
            ScrollView(.horizontal, showsIndicators: false) {
                GlassCluster(spacing: 6) {
                    HStack(spacing: 6) {
                        ForEach(model.tabs) { tab in
                            tabItem(tab)
                        }
                        newTabButton
                    }
                    .padding(.vertical, 4)
                }
            }
            Spacer(minLength: 0)
            if model.tabs.count > 1 {
                Text("⌘1–\(min(model.tabs.count, 9)) · ⌃Tab 切换")
                    .font(.system(size: 10))
                    .foregroundStyle(.tertiary)
                    .lineLimit(1)
                    .padding(.trailing, 4)
            }
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 4)
        .background(Color(nsColor: .windowBackgroundColor))
        .overlay(alignment: .bottom) { Divider() }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("素材标签页")
    }

    // MARK: 单个标签

    @ViewBuilder
    private func tabItem(_ tab: LibraryTab) -> some View {
        if renamingTabID == tab.id {
            renameField(for: tab)
        } else {
            tabButton(tab)
        }
    }

    private func tabButton(_ tab: LibraryTab) -> some View {
        let isActive = tab.id == model.activeTabID
        let isHovered = hoveredTabID == tab.id

        return HStack(spacing: 6) {
            Button {
                if model.activeTabID != tab.id {
                    model.activateTab(tab.id)
                }
            } label: {
                HStack(spacing: 5) {
                    Image(systemName: tabSymbol(tab))
                        .font(.system(size: 10, weight: .semibold))
                        .foregroundStyle(isActive ? Color.primary.opacity(0.75) : Color.secondary)
                    Text(tab.displayTitle)
                        .font(.system(size: 12, weight: isActive ? .semibold : .regular))
                        .lineLimit(1)
                        .truncationMode(.middle)
                        .foregroundStyle(isActive ? Color.primary : Color.secondary)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .simultaneousGesture(
                TapGesture(count: 2).onEnded { beginRename(tab) }
            )
            .help("\(tab.displayTitle) · 双击改名，右键更多操作")

            // 关闭按钮固定在右侧，标题只占剩余宽度。
            Button {
                model.closeTab(tab.id)
            } label: {
                Image(systemName: "xmark")
                    .font(.system(size: 8, weight: .bold))
                    .foregroundStyle(isActive || isHovered ? Color.secondary : Color.secondary.opacity(0.55))
                    .frame(width: 14, height: 14)
                    .background(Color.primary.opacity(0.08), in: Circle())
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .help("关闭标签页（⇧⌘W）")
            .accessibilityLabel("关闭 \(tab.displayTitle)")
        }
        .padding(.leading, 10)
        .padding(.trailing, 7)
        .padding(.vertical, 5)
        .frame(minWidth: 106, maxWidth: 220)
        .background(
            Capsule(style: .continuous)
                .fill(tab.isTemporary
                      ? Color.orange.opacity(isActive ? 0.22 : 0.12)
                      : Color.primary.opacity(isActive ? 0.13 : (isHovered ? 0.09 : 0.06)))
        )
        .overlay(
            Capsule(style: .continuous)
                .strokeBorder(tab.isTemporary
                              ? Color.orange.opacity(isActive ? 0.65 : 0.35)
                              : Color.primary.opacity(isActive ? 0.20 : 0.10),
                              lineWidth: 0.8)
        )
        .contentShape(Capsule())
        .onHover { hovering in
            if hovering {
                hoveredTabID = tab.id
            } else if hoveredTabID == tab.id {
                hoveredTabID = nil
            }
        }
        .contextMenu {
            Button("新建标签页") { model.newTab() }
            Divider()
            Button("关闭标签页") { model.closeTab(tab.id) }
                .disabled(model.tabs.count <= 1)
            Button("关闭其他标签页") { model.closeOtherTabs(keeping: tab.id) }
                .disabled(model.tabs.count <= 1)
            Divider()
            Button("重命名…") { beginRename(tab) }
        }
    }

    private func tabSymbol(_ tab: LibraryTab) -> String {
        if tab.isTemporary { return "sdcard" }
        if tab.hasActiveFilter { return "line.3.horizontal.decrease.circle.fill" }
        return tab.directoryPath == nil ? "rectangle.stack" : "folder"
    }

    // MARK: 新建

    private var newTabButton: some View {
        Button {
            model.newTab()
        } label: {
            Image(systemName: "plus")
                .font(.system(size: 10, weight: .semibold))
                .foregroundStyle(.secondary)
                .frame(width: 24, height: 22)
                .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .stjGlassCapsule(tint: hoveredTabID == "__new__" ? Color.primary.opacity(0.08) : nil)
        .onHover { hovering in
            if hovering {
                hoveredTabID = "__new__"
            } else if hoveredTabID == "__new__" {
                hoveredTabID = nil
            }
        }
        .help("新建标签页（⌘T）")
        .accessibilityLabel("新建标签页")
    }

    // MARK: 双击改名

    private func beginRename(_ tab: LibraryTab) {
        draftTitle = tab.title
        renamingTabID = tab.id
        renameFocused = true
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) {
            renameFocused = true
        }
    }

    private func renameField(for tab: LibraryTab) -> some View {
        HStack(spacing: 5) {
            Image(systemName: tabSymbol(tab))
                .font(.system(size: 10, weight: .semibold))
                .foregroundStyle(Color.accentColor)
            TextField("标签名称", text: $draftTitle)
                .textFieldStyle(.plain)
                .font(.system(size: 12))
                .frame(width: 112)
                .focused($renameFocused)
                .onSubmit { commitRename(tab) }
                .onExitCommand { renamingTabID = nil }
                .onChange(of: renameFocused) { _, focused in
                    if !focused, renamingTabID == tab.id {
                        commitRename(tab)
                    }
                }
        }
        .padding(.horizontal, 9)
        .padding(.vertical, 5)
        .frame(minWidth: 106, maxWidth: 220, alignment: .leading)
        .background(Capsule(style: .continuous).fill(Color.primary.opacity(0.10)))
        .overlay(Capsule(style: .continuous).strokeBorder(Color.accentColor.opacity(0.55), lineWidth: 0.8))
    }

    private func commitRename(_ tab: LibraryTab) {
        guard renamingTabID == tab.id else { return }
        model.renameTab(tab.id, to: draftTitle)
        renamingTabID = nil
        renameFocused = false
    }
}